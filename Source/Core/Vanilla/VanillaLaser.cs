using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    public static partial class Effects
    {
        static readonly HashSet<int> PulseHits = new HashSet<int>();
        static readonly Dictionary<int, Sustainer> LaserSustains = new Dictionary<int, Sustainer>();
        static readonly Dictionary<int, Map> LaserSustainMaps = new Dictionary<int, Map>();
        static readonly MethodInfo SetLaserSustainMaker = AccessTools.PropertySetter(typeof(SoundInfo), "Maker");
        static readonly MethodInfo UpdateLaserSustainRoot = AccessTools.Method(typeof(Sustainer), "UpdateRootObjectPosition");
        public const float PawnHeatPerPulse = 6f, StructureHeatPerPulse = 80f, MechanicalCoreHeatPerPulse = 6f;
        public const int LaserPulseTicks = 12;
        public static int LaserPulses, HeatContacts, HeatInjuries, ShieldOrRoofStops, GroundFiresStarted;
        public static float ObservedHeatDamage;

        internal static void StartLaser(CallRecord call, Map map)
        {
            call.lastPulseTick = call.startTick - LaserPulseTicks;
            if (!call.firingAnnounced)
            { call.firingAnnounced = true; PlayOrbitalCue("SD_LaserStart", call, map); }
        }

        internal static void TickLaser(CallRecord call, Map map)
        {
            if (call.fleetOrderId != 0)
            {
                if (!FleetSchedule.Sweep(call, Tick)) return;
            }
            else
            {
                if ((Tick - call.startTick) % LaserPulseTicks == 0 || !LaserEligible(call.target, call, map))
                    call.target = map.mapPawns.AllPawnsSpawned.Cast<Thing>()
                        .Concat(map.listerBuildings.allBuildingsColonist.Cast<Thing>())
                        .Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial).Where(t => t is Building_Turret))
                        .Where(t => LaserEligible(t, call, map))
                        .OrderByDescending(t => t is Building_Turret ? 3f : ((Pawn)t).BodySize)
                        .ThenBy(t => (t.TrueCenter() - call.position).MagnitudeHorizontalSquared())
                        .ThenBy(t => t.thingIDNumber).FirstOrDefault();
                if (call.target != null)
                    call.position = Vector3.MoveTowards(call.position.Yto0(), call.target.TrueCenter().Yto0(), .1f);
            }
            var laser = map.GetComponent<MapComponent_SDLaser>();
            laser.Observe(call, Tick);
            if (Tick - call.lastPulseTick >= LaserPulseTicks && Tick < call.endTick)
            {
                Vector3 begin = call.lastPosition, end = call.position;
                // Consume the saved atomic pulse before native damage callbacks.
                call.lastPulseTick = Tick; call.lastPosition = call.position; call.emissionCursor++;
                LaserPulses++;
                int before = HeatContacts;
                laser.BeginPulse(call);
                PulseHits.Clear();
                try
                {
                    foreach (IntVec3 cell in LaserCells(begin, end, map))
                    {
                        if (cell.GetRoof(map)?.isThickRoof == true) { ShieldOrRoofStops++; continue; }
                        var probe = (SDHeatProbe)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_LaserProbe"));
                        GenSpawn.Spawn(probe, cell, map);
                        probe.callId = call.id;
                        probe.Trace(call);
                        NativeProjectiles++;
                    }
                }
                finally { PulseHits.Clear(); }
                laser.CommitPulse(call, Tick);
                if (map == Find.CurrentMap && call.emissionCursor % 3 == 0)
                {
                    FleckMaker.Static(call.position, map, FleckDefOf.ShotHit_Dirt, 1.4f);
                    if (GroundEffects.Enabled && HeatContacts > before)
                        FleckMaker.Static(call.position, map, DefDatabase<FleckDef>.GetNamed("SD_LaserScorch"), 3f);
                }
            }
            if (Tick >= call.endTick)
            {
                // Laser uses this existing saved completion-cue marker; no new key.
                if (!call.flybyAnnounced)
                { call.flybyAnnounced = true; PlayOrbitalCue("SD_LaserEnd", call, map); }
                EndLaserAudio(call.id);
            }
        }

        static bool LaserEligible(Thing thing, CallRecord call, Map map)
        {
            if (thing == null || thing.Destroyed || !thing.Spawned || thing.Map != map) return false;
            if (thing is Pawn pawn && (pawn.Dead || pawn.Downed && pawn.RaceProps.IsFlesh)) return false;
            if (!(thing is Pawn) && !(thing is Building_Turret)) return false;
            if (!thing.HostileTo(call.owner?.Faction ?? Faction.OfPlayer)) return false;
            if ((thing.TrueCenter() - call.beacon.ToVector3Shifted()).MagnitudeHorizontalSquared() > 625f) return false;
            return thing.Position.GetRoof(map)?.isThickRoof != true;
        }

        public static IEnumerable<IntVec3> LaserCells(Vector3 begin, Vector3 end, Map map)
        {
            var cells = new HashSet<IntVec3>();
            int samples = Mathf.Max(1, Mathf.CeilToInt((end - begin).MagnitudeHorizontal() * 2f));
            for (int step = 0; step <= samples; step++)
            {
                IntVec3 center = Vector3.Lerp(begin, end, step / (float)samples).ToIntVec3();
                for (int x = -2; x <= 2; x++) for (int z = -2; z <= 2; z++)
                {
                    IntVec3 cell = center + new IntVec3(x, 0, z);
                    if (cell.InBounds(map) && cells.Add(cell)) yield return cell;
                }
            }
        }

        internal static bool OverheadIntercepted(Projectile probe, CallRecord call, Map map, IntVec3 cell)
        {
            Vector3 endpoint = cell.ToVector3Shifted();
            foreach (Thing shield in map.listerThings.ThingsInGroup(ThingRequestGroup.ProjectileInterceptor).OrderBy(t => t.thingIDNumber))
            {
                CompProjectileInterceptor interceptor = shield.TryGetComp<CompProjectileInterceptor>();
                if (interceptor == null) continue;
                // Native interception is two-dimensional. Each covered ground
                // column projects an incoming segment from outside this native
                // ring toward the contact, rather than pretending to trace CE's
                // three-dimensional vertical ray. Native faction, active/air,
                // geometry, charge and hit-point rules remain authoritative.
                Vector3 center = shield.Position.ToVector3Shifted();
                float radius = interceptor.Props.radius;
                if ((endpoint - center).MagnitudeHorizontalSquared() > radius * radius) continue;
                Vector3 direction = (CallSkySource(call, map) - center).Yto0().normalized;
                if (direction.sqrMagnitude < .5f) direction = Vector3.forward;
                Vector3 outside = center + direction * (radius + probe.def.projectile.SpeedTilesPerTick + 1f);
                if (interceptor.CheckIntercept(probe, outside, endpoint)) return true;
            }
            return false;
        }

        internal static Thing LaserPhysicalContact(IntVec3 cell, Map map)
        {
            Thing edifice = cell.GetEdifice(map);
            if (edifice != null) return edifice;
            foreach (Thing thing in cell.GetThingList(map).OrderBy(t => t.thingIDNumber))
                if (thing is Pawn pawn && pawn.Spawned && !CoverUtility.ThingCovered(pawn, map)) return pawn;
            return cell.GetThingList(map).Where(t => !t.Destroyed && t.def.fillPercent > 0f && (t is Plant || t is Building))
                .OrderByDescending(t => t.def.fillPercent).ThenBy(t => t.thingIDNumber).FirstOrDefault();
        }

        internal static void HeatContact(SDHeatProbe probe, Thing hit)
        {
            if (hit == null || hit.Destroyed || !PulseHits.Add(hit.thingIDNumber)) return;
            HeatContacts++;
            DamageDef heat = DefDatabase<DamageDef>.GetNamed("SD_OrbitalHeat");
            // AP0 is the native Heat baseline, not a conversion of CE ambient AP.
            DamageInfo info = new DamageInfo(heat, hit is Pawn ? PawnHeatPerPulse : StructureHeatPerPulse,
                0f, -1f, probe.Launcher, null, probe.def, DamageInfo.SourceCategory.ThingOrUnknown, hit);
            DamageWorker.DamageResult result = hit.TakeDamage(info);
            ObservedHeatDamage += result.totalDamageDealt;
            if (result.totalDamageDealt > 0) HeatInjuries++;
            if (hit is Pawn mechanical && !mechanical.RaceProps.IsFlesh && !mechanical.Dead)
            {
                DamageInfo core = info; core.SetAmount(MechanicalCoreHeatPerPulse); core.SetHitPart(mechanical.RaceProps.body.corePart);
                DamageWorker.DamageResult conducted = mechanical.TakeDamage(core);
                ObservedHeatDamage += conducted.totalDamageDealt;
                if (conducted.totalDamageDealt > 0) HeatInjuries++;
            }
            if (!hit.Destroyed) hit.TryAttachFire(.18f, probe.Launcher);
        }

        internal static void IgniteGround(IntVec3 cell, Map map, Thing source, bool fleetStroke)
        {
            if (!cell.InBounds(map) || cell.GetTerrain(map).extinguishesFire || cell.GetRoof(map)?.isThickRoof == true) return;
            if (cell.GetThingList(map).Any(t => t is Fire)) return;
            ThingDef embers = DefDatabase<ThingDef>.GetNamed("SD_LaserEmbers");
            // Native load spawns filth before buildings; non-standable
            // buildings then wipe underlying filth. Never author that invalid
            // overlap, including walkable PassThroughOnly turret footprints.
            if ((!fleetStroke || FleetGlobe.LeaveDebris(cell)) && !cell.GetThingList(map).Any(t => t.def == embers) && map.listerThings.ThingsOfDef(embers).Count < 512
                && !cell.GetThingList(map).Any(t => t is Building && GenSpawn.SpawningWipes(t.def, embers, false)))
                FilthMaker.TryMakeFilth(cell, map, embers, 1, (FilthSourceFlags)0, false);
            if (FireUtility.TryStartFireIn(cell, map, .45f, source)) GroundFiresStarted++;
        }

        internal static void MaintainLaserAudio(CallRecord call, Map map)
        {
            if (call.kind != StratagemKind.Laser) return;
            if (map == null || map != Find.CurrentMap || call.map != map || call.phase != CallPhase.Effect || Tick >= call.endTick || !FleetGlobe.Lit(call, Tick))
            { EndLaserAudio(call.id); return; }
            if (!LaserSustains.TryGetValue(call.id, out Sustainer sustain) || sustain == null || sustain.Ended)
            {
                SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail("SD_LaserSustain");
                if (sound == null) return;
                sustain = sound.TrySpawnSustainer(SoundInfo.InMap(new TargetInfo(CallSkySource(call, map).Yto0().ToIntVec3(), map), MaintenanceType.PerTick));
                LaserSustains[call.id] = sustain; LaserSustainMaps[call.id] = map;
            }
            if (sustain != null && !sustain.Ended && LaserSustainMaps.TryGetValue(call.id, out Map ownerMap) && ownerMap == map)
            {
                object info = sustain.info;
                SetLaserSustainMaker.Invoke(info, new object[] { new TargetInfo(CallSkySource(call, map).Yto0().ToIntVec3(), map) });
                sustain.info = (SoundInfo)info; UpdateLaserSustainRoot.Invoke(sustain, null); sustain.Maintain();
            }
        }
        static void EndLaserAudio(int id)
        {
            if (LaserSustains.TryGetValue(id, out Sustainer sound)) sound?.End();
            LaserSustains.Remove(id); LaserSustainMaps.Remove(id);
        }
        internal static void ResetLaserAudio()
        { foreach (Sustainer sound in LaserSustains.Values) sound?.End(); LaserSustains.Clear(); LaserSustainMaps.Clear(); }
        internal static void PruneLaserAudio(IEnumerable<CallRecord> calls)
        {
            var active = new HashSet<int>(calls.Where(c => c.kind == StratagemKind.Laser && c.map == Find.CurrentMap && c.phase == CallPhase.Effect && Tick < c.endTick).Select(c => c.id));
            foreach (int id in LaserSustains.Keys.ToArray()) if (!active.Contains(id)) EndLaserAudio(id);
        }
        internal static void DrawLaser(CallRecord call, Map map)
        {
            if (call.kind != StratagemKind.Laser || call.phase != CallPhase.Effect) return;
            map.GetComponent<MapComponent_SDLaser>().DrawBeam(call, Tick);
        }
    }

    // Atomic native projectile identity for interceptor admission. No flight or
    // pending probe survives this pulse; CallRecord is the sole saved scheduler.
    public sealed class SDHeatProbe : Projectile
    {
        public int callId;
        public override void ExposeData() { base.ExposeData(); Scribe_Values.Look(ref callId, "sdCallId"); }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false) { }
        public void Trace(CallRecord call)
        {
            Map map = Map; IntVec3 cell = Position;
            try
            {
                if (map == null || !cell.InBounds(map) || cell.GetRoof(map)?.isThickRoof == true)
                { Effects.ShieldOrRoofStops++; return; }
                Launch(call.owner ?? (Thing)this, cell.ToVector3Shifted(), new LocalTargetInfo(cell), new LocalTargetInfo(cell), ProjectileHitFlags.All, false, null, null);
                if (Effects.OverheadIntercepted(this, call, map, cell)) { Effects.ShieldOrRoofStops++; return; }
                Effects.DestroyRoofs(map, cell, 0f);
                Effects.RecordPresentationContact(callId);
                Thing contact = Effects.LaserPhysicalContact(cell, map);
                if (contact != null) Effects.HeatContact(this, contact);
                map.GetComponent<MapComponent_SDLaser>().Reach(callId, cell);
                Effects.IgniteGround(cell, map, Launcher, call.globeRadius>0f);
            }
            finally { if (!Destroyed) Destroy(); }
        }
    }

    public sealed class Thing_SDLaserEmbers : Filth
    {
        // The flammable thing and its expiry are gameplay, even with stock visuals.
        public override Graphic Graphic => GroundEffects.Enabled ? base.Graphic : ThingDefOf.Filth_Ash.graphicData.Graphic;
        int expires = -1;
        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        { base.SpawnSetup(map, respawningAfterLoad); if (!respawningAfterLoad) expires = SDService.Tick + 600; }
        protected override void Tick() { base.Tick(); if (SDService.Tick >= expires) Destroy(); }
        public override void ExposeData() { base.ExposeData(); Scribe_Values.Look(ref expires, "sdEmberExpiry", -1); }
    }
}
