using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // A patch records one actual impact. The field can outlive the aircraft,
    // the call and the operator. Never replay a blast or ignition on load.
    public sealed class SDNapalmPatch : IExposable
    {
        public int started, until, projectile;
        public IntVec3 center;
        public ThingDef payload;
        public Pawn owner;
        public List<IntVec3> cells = new List<IntVec3>();

        // Most strikes never see rain. Only wet cells need an adjustment to
        // the dry deadline, so a changing roof or a cleared center is harmless.
        Dictionary<IntVec3, int> rainLoss;
        public int Until(IntVec3 cell) =>
            rainLoss != null && rainLoss.TryGetValue(cell, out var loss) ? until - loss : until;
        internal void Weather(IntVec3 cell, int amount)
        {
            rainLoss ??= new Dictionary<IntVec3, int>();
            rainLoss.TryGetValue(cell, out int loss);
            rainLoss[cell] = loss + amount;
        }
        internal void Forget(IntVec3 cell) => rainLoss?.Remove(cell);

        public void ExposeData()
        {
            Scribe_Values.Look(ref started, "started");
            Scribe_Values.Look(ref until, "until");
            Scribe_Values.Look(ref projectile, "projectile");
            Scribe_Values.Look(ref center, "center");
            Scribe_Defs.Look(ref payload, "payload");
            Scribe_References.Look(ref owner, "owner");
            Scribe_Collections.Look(ref cells, "cells", LookMode.Value);
            Scribe_Collections.Look(ref rainLoss, "rainLoss", LookMode.Value, LookMode.Value);
        }
    }

    public sealed class MapComponent_SDNapalm : MapComponent
    {
        public const string Bomb = "SD_EagleNapalmBomb";
        public const int EagleDuration = 2400, OrbitalDuration = 2700, MineDuration = 900, Interval = 30;
        const float Radius = 5f, MineRadius = 2.8f;
        List<SDNapalmPatch> patches = new List<SDNapalmPatch>();
        public IReadOnlyList<SDNapalmPatch> Active => patches;
        readonly Dictionary<IntVec3, SDNapalmPatch> covered = new Dictionary<IntVec3, SDNapalmPatch>();
        readonly Dictionary<Pawn, SDNapalmPatch> contacts = new Dictionary<Pawn, SDNapalmPatch>();
        public int FuelCells => covered.Count;
        public bool Burning(IntVec3 cell) => covered.ContainsKey(cell);
        int next;

        public MapComponent_SDNapalm(Map map) : base(map) { }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref patches, "sdNapalm", LookMode.Deep);
            Scribe_Values.Look(ref next, "sdNapalmNext");
            if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
            patches ??= new List<SDNapalmPatch>();
            covered.Clear();
            patches.RemoveAll(p => p?.cells == null || p.payload == null || !p.center.InBounds(map));
            foreach (var patch in patches)
                foreach (var cell in patch.cells)
                    if (cell.InBounds(map)) covered[cell] = patch;
        }

        // Used for the targeting overlay only. Explosions resolve terrain,
        // interception and real contact cells through the native backend.
        internal static List<IntVec3> Preview(Map map, IntVec3 target, Vector3 heading, bool clip)
        {
            var cells = new HashSet<IntVec3>();
            foreach (var point in EagleAirstrikes.PlannedCenters(target, heading))
            {
                if (clip && !point.InBounds(map)) continue;
                foreach (var cell in GenRadial.RadialCellsAround(point.ToIntVec3(), Radius, true))
                    if (!clip || cell.InBounds(map)) cells.Add(cell);
            }
            return new List<IntVec3>(cells);
        }

        bool Dry(IntVec3 c)
        {
            var terrain = c.GetTerrain(map);
            if (terrain == null || terrain.IsWater || terrain.extinguishesFire || c.GetRoof(map)?.isThickRoof == true ||
                c.GetEdifice(map)?.def.Fillage == FillCategory.Full ||
                (ModsConfig.OdysseyActive && FireUtility.GetEffectiveVacuumForFire(c, map) >= .5f)) return false;
            foreach (Thing thing in map.thingGrid.ThingsListAtFast(c))
                if (thing.def.filth?.allowsFire == false) return false;
            return true;
        }

        internal void Deposit(IntVec3 center, int id, ThingDef payload, Pawn source, int duration)
        {
            if (!center.InBounds(map) || !Dry(center)) return;
            int now = SDService.Tick;
            var patch = new SDNapalmPatch {
                started = now, until = now + duration, payload = payload,
                owner = source?.Destroyed == false ? source : null, center = center, projectile = id
            };
            bool mine = payload.defName == MinePayload.Incendiary;
            int sparks = 0;
            foreach (IntVec3 c in GenRadial.RadialCellsAround(center, mine ? MineRadius : Radius, true))
            {
                if (!c.InBounds(map) || !Dry(c) || !GenSight.LineOfSight(center, c, map, true)) continue;
                if (covered.TryGetValue(c, out var earlier))
                {
                    if (earlier.Until(c) >= patch.until) continue;
                    earlier.Forget(c);
                    earlier.cells.Remove(c);
                }
                covered[c] = patch;
                patch.cells.Add(c);

                // RimWorld owns spread and firefighting for secondary fires.
                // Only try once, on a few combustible cells near the edge.
                if (sparks >= (mine ? 1 : 2) || c.DistanceToSquared(center) < (mine ? 2 : 13) || c.GetFirstPawn(map) != null ||
                    (mine && c.GetEdifice(map) is Building_SDMine) ||
                    ((c.x * 13 ^ c.z * 7 ^ id) & 3) != 0 || FireUtility.ContainsStaticFire(c, map)) continue;
                if (FireUtility.TryStartFireIn(c, map, .54f, patch.owner)) sparks++;
            }
            if (patch.cells.Count == 0) return;
            if (patches.Count == 0) next = now + Interval;
            patches.Add(patch);
        }

        public override void MapComponentTick()
        {
            if (patches.Count == 0) return;
            int now = SDService.Tick;
            bool pulse = now >= next;
            float rain = pulse ? Mathf.Clamp01(map.weatherManager.RainRate) : 0f;
            for (int i = patches.Count - 1; i >= 0; i--)
            {
                var patch = patches[i];
                if (patch.owner?.Destroyed == true) patch.owner = null;
                int wet = rain > .01f ? Mathf.RoundToInt(rain * Math.Min(Interval, now - patch.started)) : 0;
                if (pulse || now >= patch.until)
                {
                    for (int j = patch.cells.Count - 1; j >= 0; j--)
                    {
                        var cell = patch.cells[j];
                        if (!covered.TryGetValue(cell, out var current) || current != patch)
                        {
                            patch.cells.RemoveAt(j);
                            continue;
                        }
                        if (wet > 0 && !cell.Roofed(map)) patch.Weather(cell, wet);
                        if (now >= patch.Until(cell) || !Dry(cell))
                        {
                            patch.Forget(cell);
                            covered.Remove(cell);
                            patch.cells.RemoveAt(j);
                            continue;
                        }
                        foreach (Thing thing in map.thingGrid.ThingsListAtFast(cell))
                            if (thing is Pawn victim) contacts[victim] = patch;
                    }
                }
                if (patch.cells.Count == 0) patches.RemoveAt(i);
            }
            if (!pulse) return;
            next = now + Interval;
            // Never enumerate a live cell list across a damage callback.
            try
            {
                foreach (var hit in contacts)
                {
                    var pawn = hit.Key;
                    if (!pawn.Spawned || pawn.Map != map || pawn.Dead || pawn.Suspended || pawn.Flying ||
                        !covered.TryGetValue(pawn.Position, out var patch) || patch != hit.Value ||
                        (ModsConfig.AnomalyActive && pawn.IsAwokenCorpse) ||
                        pawn.health.hediffSet.HasHediff(HediffDefOf.CoveredInFirefoam)) continue;
                    DamageDef heat = DefDatabase<DamageDef>.GetNamed("SD_NapalmHeat");
                    var injury = new DamageInfo(heat, heat.defaultDamage, heat.defaultArmorPenetration,
                        instigator: patch.owner?.Destroyed == false ? patch.owner : null, weapon: patch.payload,
                        instigatorGuilty: false, spawnFilth: false, checkForJobOverride: false, preventCascade: true);
                    injury.SetBodyRegion(BodyPartHeight.Undefined, BodyPartDepth.Outside);
                    injury.SetAllowDamagePropagation(false);
                    var result = pawn.TakeDamage(injury);
                    // Only incendiary mine fuel can catch on clothing. Keep the
                    // normal fire chance per second across the shared heat pulses.
                    if (patch.payload.defName == MinePayload.Incendiary && !result.deflected &&
                        pawn.Spawned && !pawn.Dead && pawn.Map == map &&
                        Rand.Chance(FireUtility.ChanceToAttachFireCumulative(pawn, Interval)))
                        pawn.TryAttachFire(.2f, patch.owner);
                }
            }
            finally { contacts.Clear(); }
        }

        public override void MapComponentDraw()
        {
            if (patches.Count == 0 || Find.CurrentMap != map || !WorldRendererUtility.DrawingMap || Find.CameraDriver == null) return;
            EagleBlastRenderer.DrawFuel(map, covered, SDService.Tick);
        }
    }
}
