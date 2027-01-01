using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    internal static class OrbitalFields
    {
        internal static bool IsOrbital(StratagemKind kind) => kind == StratagemKind.OrbitalEMS || kind == StratagemKind.OrbitalGas;
        internal static string Shell(StratagemKind kind) => "SD_" + kind + "Shell";

        internal static bool Open(Map map, IntVec3 cell) =>
            cell.InBounds(map) && !cell.Roofed(map) && map.gasGrid.GasCanMoveTo(cell);

        internal static List<IntVec3> Footprint(Map map, IntVec3 origin, float radius, bool clip)
        {
            if (!clip) return new List<IntVec3>(GenRadial.RadialCellsAround(origin, radius, true));
            var cells = new List<IntVec3>();
            if (Open(map, origin)) Spread(map, origin, radius, cells);
            return cells;
        }

        internal static void Spread(Map map, IntVec3 origin, float radius, List<IntVec3> cells)
        {
            cells.Clear();
            if (!Open(map, origin)) return;
            map.floodFiller.FloodFill(origin,
                c => c.DistanceToSquared(origin) <= radius * radius && Open(map, c), cells.Add);
        }

        internal static bool Release(Map map, IntVec3 cell, int id, ThingDef shell)
        {
            var call = SDService.Registry?.GetCall(id);
            if (call == null || !IsOrbital(call.kind) || call.map != map || shell.defName != Shell(call.kind)) return false;
            if (!map.GetComponent<MapComponent_SDFields>().Emit(cell, call.owner, id,
                StratagemDef.For(call.kind).footprintRadius, 900, call.kind == StratagemKind.OrbitalGas ? shell : null)) return false;
            Effects.NativeImpacts++;
            Effects.RecordPresentationContact(id);
            return true;
        }
    }

    // A field can outlive both its call and its operator. Only the event and
    // pulse clock are saved. Rebuild coverage from current terrain after load.
    public sealed class SDStaticField : IExposable
    {
        public Pawn owner;
        public IntVec3 center;
        public int callId, started, until, next;
        public float radius;
        public ThingDef gasSource;
        internal readonly List<IntVec3> cells = new List<IntVec3>();
        public void ExposeData()
        {
            Scribe_References.Look(ref owner, "owner");
            Scribe_Values.Look(ref center, "center");
            Scribe_Values.Look(ref callId, "callId");
            Scribe_Values.Look(ref started, "started");
            Scribe_Values.Look(ref until, "until");
            Scribe_Values.Look(ref next, "next");
            Scribe_Values.Look(ref radius, "radius");
            Scribe_Defs.Look(ref gasSource, "sdGasSource");
        }
    }

    public sealed class MapComponent_SDFields : MapComponent
    {
        const int PulseTicks = 15;
        List<SDStaticField> active = new List<SDStaticField>();
        public IReadOnlyList<SDStaticField> Active => active;
        public MapComponent_SDFields(Map map) : base(map) { }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref active, "sdStaticFields", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) active ??= new List<SDStaticField>();
        }

        internal bool Emit(IntVec3 center, Pawn owner, int id, float radius, int duration, ThingDef gasSource = null)
        {
            if (!OrbitalFields.Open(map, center) || duration <= 0) return false;
            int now = SDService.Tick;
            var field = new SDStaticField { center = center, owner = owner, callId = id,
                gasSource = gasSource, radius = radius, started = now, until = now + duration };
            active.Add(field);
            Pulse(field, now);
            if (map == Find.CurrentMap && !center.Fogged(map))
            {
                var point = new TargetInfo(center, map);
                if (gasSource == null) DefDatabase<SoundDef>.GetNamed("SD_FieldEMS").PlayOneShot(point);
                else
                {
                    string vent = gasSource.defName switch {
                        "SD_MineGasDevice" => "SD_MineGasVent",
                        "SD_MortarGas" => "SD_MortarGasVent",
                        _ => "SD_FieldGas"
                    };
                    DefDatabase<SoundDef>.GetNamed(vent).PlayOneShot(point);
                    // Only air and orbital calls have a separate first-contact hiss.
                    if ((gasSource.defName == "SD_OrbitalGasShell" || gasSource.defName == EagleGas.Canister) &&
                        SDService.Registry?.GetCall(id)?.presentationFirstContactTick < 0)
                        DefDatabase<SoundDef>.GetNamed("SD_GasRelease").PlayOneShot(point);
                }
                Rand.PushState(unchecked(id * 397 ^ center.GetHashCode()));
                try { FleckMaker.Static(center, map, FleckDefOf.ExplosionFlash, 5f); }
                finally { Rand.PopState(); }
            }
            return true;
        }

        public override void MapComponentTick()
        {
            if (active.Count == 0) return;
            int now = SDService.Tick;
            for (int i = active.Count - 1; i >= 0; i--)
            {
                var field = active[i];
                if (field == null || field.until <= now || !field.center.InBounds(map))
                {
                    active.RemoveAt(i);
                    continue;
                }
                if (now >= field.next) Pulse(field, now);
            }
        }

        void Pulse(SDStaticField field, int now)
        {
            field.next = now + PulseTicks;
            OrbitalFields.Spread(map, field.center, field.radius, field.cells);
            if (field.gasSource != null)
            {
                // Damage callbacks can despawn the target or move its neighbours.
                var exposed = SimplePool<List<Pawn>>.Get();
                try
                {
                    foreach (var cell in field.cells)
                        foreach (var t in map.thingGrid.ThingsListAtFast(cell))
                            if (t is Pawn pawn) exposed.Add(pawn);
                    foreach (var pawn in exposed)
                        if (pawn.Spawned && pawn.Map == map && !pawn.Dead && !pawn.Suspended
                            && !(ModsConfig.AnomalyActive && pawn.IsAwokenCorpse))
                            Hediff_SDGassed.Expose(pawn, field, now);
                }
                finally
                {
                    exposed.Clear();
                    SimplePool<List<Pawn>>.Return(exposed);
                }
                return;
            }
            foreach (var cell in field.cells)
            {
                var things = map.thingGrid.ThingsListAtFast(cell);
                for (int i = things.Count - 1; i >= 0; i--)
                {
                    if (!(things[i] is Pawn p) || !p.Spawned || p.Dead || p.Downed || p.Suspended
                        || (ModsConfig.AnomalyActive && p.IsAwokenCorpse)) continue;
                    var stun = p.stances?.stunner;
                    if (stun == null || stun.Hypnotized) continue;

                    // A real EMP DamageInfo can add electrical wounds in CE. Use the
                    // native movement and burst interruption without dispatching damage.
                    var resist = DamageDefOf.EMP.stunResistStat;
                    float factor = resist == null || resist.Worker.IsDisabledFor(p) ? 1f
                        : Mathf.Clamp01(1f - p.GetStatValue(resist));
                    int ticks = Math.Min(field.until - now, Mathf.RoundToInt((PulseTicks + 1) * factor));
                    if (ticks > stun.StunTicksLeft)
                        stun.StunFor(ticks, field.owner, false, true, stun.DisableRotation);
                }
            }
        }

        public override void MapComponentDraw()
        {
            if (active.Count == 0 || Find.CurrentMap != map || Find.CameraDriver == null) return;
            int now = SDService.Tick;
            foreach (var field in active)
            {
                if (field == null || now >= field.until ||
                    !Find.CameraDriver.CurrentViewRect.ExpandedBy((int)field.radius + 3).Contains(field.center)) continue;
                if (field.cells.Count == 0) OrbitalFields.Spread(map, field.center, field.radius, field.cells);
                SentryPresentation.DrawStaticField(field, map, now);
            }
        }
    }
}
