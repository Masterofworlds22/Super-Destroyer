using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CombatExtended;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    public readonly struct SDBeaconLabelLayout
    {
        public Rect Bounds { get; }
        public Rect IconSquare { get; }
        public Rect IconArt { get; }
        public Rect Title { get; }
        public Rect Status { get; }
        public SDBeaconLabelLayout(Rect bounds, Rect iconSquare, Rect iconArt, Rect title, Rect status)
        { Bounds = bounds; IconSquare = iconSquare; IconArt = iconArt; Title = title; Status = status; }
    }

    public static class Effects
    {
        private static readonly Dictionary<int, Sustainer> Sustains = new Dictionary<int, Sustainer>();
        private static readonly Dictionary<int, Map> SustainMaps = new Dictionary<int, Map>();
        private static readonly MethodInfo SetSustainMaker = AccessTools.PropertySetter(typeof(SoundInfo), "Maker");
        private static readonly MethodInfo UpdateSustainRoot = AccessTools.Method(typeof(Sustainer), "UpdateRootObjectPosition");
        private static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
        static readonly MaterialPropertyBlock eaglePaint = new MaterialPropertyBlock();
        internal static readonly HashSet<int> PulseHits = new HashSet<int>();
        public static int NativeProjectiles, NativeImpacts, HeatInjuries, HeatContacts, ShieldOrRoofStops, RoofsMelted, GroundFiresStarted;
        public const float PawnHeatPerPulse = 6f, StructureHeatPerPulse = 80f, MechanicalCoreHeatPerPulse = 6f;
        public const int EagleFlybyOffset = 72, EagleFlybyTicks = 42;
        // The shortest approved gun recording is 1.201 seconds. Reserve sixteen
        // ticks for the native 38m/160m/s descent instead of emitting until its EOF.
        public const int EagleDescentAllowanceTicks = 16;
        public const int OrbitalFireLeadTicks = 120, GatlingLoopLeadTicks = 60, FtlCueLeadTicks = 78;
        public const int ArrivalShadowTicks = FtlArrival.TravelTicks;
        public const float EagleSpriteSize = 7f;
        public static Color EaglePaintFor(Map map) => SDMapLighting.PaintColorFor(map, Color.white);
        // Airstrike bomb outline/body/band occupy Signal + 1/2/3.
        // Keep every bomb layer below the aircraft and its emissive exhaust.
        public static int EagleBodyRenderQueue => SignalRenderQueue + 4;
        public static int EagleExhaustRenderQueue => SignalRenderQueue + 5;
        // Two original engine sockets/rear pods are verified in the source unit.
        // Use the final art's visible mouths rather than the forward socket points:
        // x from left/y from top, bow image-up (+localZ). assets-eagle-stylized.json.
        static readonly Vector2[] EagleEngineOutlets = {
            new Vector2(.4248450966f, .8117680243f), new Vector2(.5749178011f, .8117616924f)
        };
        public static int EagleEngineCount => EagleEngineOutlets.Length;
        public static Vector2 EagleEngineUV(int index) => EagleEngineOutlets[index];
        public static float ObservedHeatDamage;
        public static int Tick => Find.TickManager.TicksGame;

        public static void PlayCue(string name, Map map, Vector3 position)
        {
            if (name == "FTL") name = "SD_FTLArrival";
            else if (!name.StartsWith("SD_", StringComparison.Ordinal)) name = "SD_" + name;
            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail(name);
            if (sound == null) return;
            if (name == "SD_FTLArrival")
                sound.PlayOneShotOnCamera();
            else if (map != null && map == Find.CurrentMap && position.ToIntVec3().InBounds(map))
                sound.PlayOneShot(new TargetInfo(position.ToIntVec3(), map));
        }

        public static void PlayOrbitalCue(string name, CallRecord call, Map map)
        {
            if (call == null || map == null || map != Find.CurrentMap || call.map != map) return;
            if (!name.StartsWith("SD_", StringComparison.Ordinal)) name = "SD_" + name;
            // Visible ship sockets may coast outside the map. Native positional
            // audio still attenuates from their actual firing cell.
            DefDatabase<SoundDef>.GetNamedSilentFail(name)?.PlayOneShot(
                new TargetInfo(CallSkySource(call, map).Yto0().ToIntVec3(), map));
        }

        public static void ResetAudio()
        {
            OrbitalBarrages.ResetEvidence();
            EagleAirstrikes.ResetEvidence();
            Eagle500Bombs.ResetEvidence();
            BeaconAudio.Reset();
            StratagemImpactAudio.Reset();
            foreach (Sustainer sound in Sustains.Values) sound?.End();
            Sustains.Clear(); SustainMaps.Clear();
        }

        public static void MaintainAudio(CallRecord call, Map map)
        {
            StratagemImpactAudio.MaintainIncoming(call, map);
            string name = AudioSustainName(call, map);
            if (name == null) { EndAudio(call.id); return; }
            if (!Sustains.TryGetValue(call.id, out Sustainer sustain) || sustain == null || sustain.Ended)
            {
                SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail(name);
                if (sound == null) return;
                sustain = sound.TrySpawnSustainer(SoundInfo.InMap(new TargetInfo(CallSkySource(call, map).Yto0().ToIntVec3(), map), MaintenanceType.PerTick));
                Sustains[call.id] = sustain; SustainMaps[call.id] = map;
            }
            if (sustain != null && !sustain.Ended && SustainMaps.TryGetValue(call.id, out Map ownerMap) && ownerMap == map)
            {
                // Preserve every native SoundInfo field/parameter while retargeting
                // only this call's owned sustainer. Native cell makers do not
                // automatically refresh their root when info changes.
                object info = sustain.info;
                SetSustainMaker.Invoke(info, new object[] { new TargetInfo(CallSkySource(call, map).Yto0().ToIntVec3(), map) });
                sustain.info = (SoundInfo)info;
                UpdateSustainRoot.Invoke(sustain, null);
                sustain.Maintain();
            }
        }

        private static void EndAudio(int id)
        {
            if (Sustains.TryGetValue(id, out Sustainer sound)) sound?.End();
            Sustains.Remove(id); SustainMaps.Remove(id);
        }

        public static void PruneAudio(IEnumerable<CallRecord> calls)
        {
            HashSet<int> active = new HashSet<int>(calls.Where(c => AudioSustainName(c, c.map) != null).Select(c => c.id));
            foreach (int id in Sustains.Keys.ToArray()) if (!active.Contains(id)) EndAudio(id);
        }

        // Legacy incoming cue starts and ends two seconds ahead of the muzzle track.
        public static int GatlingGunEndTick(CallRecord call) => call.startTick + StratagemDef.For(StratagemKind.Gatling).effectTicks - OrbitalFireLeadTicks;
        public static bool GatlingGunWindow(CallRecord call) => call.kind == StratagemKind.Gatling && call.startTick >= 0
            && (call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect)
            && Tick >= call.startTick - GatlingLoopLeadTicks && Tick < GatlingGunEndTick(call);
        public static bool GatlingIncomingPlaying(int callId) => StratagemImpactAudio.IncomingPlaying(callId);
        private static string AudioSustainName(CallRecord call, Map map)
        {
            if (map == null || map != Find.CurrentMap || call.map != map) return null;
            if (call.kind == StratagemKind.Laser && call.phase == CallPhase.Effect && FleetGlobe.Lit(call, Tick)) return "SD_LaserSustain";
            return null;
        }

        public static void OnCallStart(CallRecord call, Map map)
        {
            call.position = call.lastPosition = call.beacon.ToVector3Shifted();
            call.lastPulseTick = call.startTick - 12;
            if (EagleAirstrikes.IsAirstrike(call.kind)) { EagleAirstrikes.TickPending(call, map); return; }
            if (call.kind == StratagemKind.Bomb500) { Eagle500Bombs.TickPending(call, map); return; }
            if (OrbitalBarrages.IsBarrage(call.kind)) { OrbitalBarrages.Prepare(call, map); return; }
            if (call.kind == StratagemKind.Pelican) { TransportSupport.Begin(call); return; }
            if (EquipmentCatalogue.IsEquipment(call.kind)) { EquipmentSupport.BeginDelivery(call); return; }
            if (SentrySupport.IsDefensePod(call.kind)) { SentrySupport.BeginDelivery(call); return; }
            if (call.kind == StratagemKind.Laser) PlayOrbitalCue("SD_LaserStart", call, map);
            if (call.kind == StratagemKind.Strafe)
            {
                PlayCue("SD_EagleGun", map, call.position);
            }
        }

        public static void TickPendingAudio(CallRecord call, Map map)
        {
            if (EagleAirstrikes.IsAirstrike(call.kind)) { EagleAirstrikes.TickPending(call, map); return; }
            if (call.kind == StratagemKind.Bomb500) { Eagle500Bombs.TickPending(call, map); return; }
            if (OrbitalBarrages.IsBarrage(call.kind)) { OrbitalBarrages.Prepare(call, map); return; }
            if (EquipmentCatalogue.IsEquipment(call.kind)) { EquipmentSupport.BeginDelivery(call); return; }
            if (SentrySupport.IsDefensePod(call.kind))
            {
                // The committed pod is visible from the issuing ship throughout
                // its descent, including the braking interval before impact.
                SentrySupport.BeginDelivery(call);
                return;
            }
            if (call.kind == StratagemKind.Activate)
            {
                ContractRecord hire = SDService.Registry.GetContract(call.contractId);
                if (!call.ftlCueAnnounced && Tick >= call.startTick - FtlCueLeadTicks
                    && hire != null && hire.state == ContractState.Incoming && hire.owner != null && !hire.owner.Dead)
                {
                    call.ftlCueAnnounced = true;
                    PlayCue("FTL", map, call.position);
                }
                return;
            }
            if (call.kind != StratagemKind.Precision && call.kind != StratagemKind.Gatling) return;
            if (call.kind == StratagemKind.Gatling)
            {
                StratagemImpactAudio.MaintainIncoming(call, map);
                    return;
            }
            if (!call.firingAnnounced && Tick >= call.startTick - OrbitalFireLeadTicks)
            {
                call.firingAnnounced = true;
                PlayOrbitalCue("SD_PrecisionFire", call, map);
            }
            if (!call.incomingAnnounced && Tick >= call.startTick - 60)
            {
                call.incomingAnnounced = true;
                PlayOrbitalCue("SD_PrecisionIncoming", call, map);
            }
        }

        public static void TickCall(CallRecord call, Map map)
        {
            if (call.kind == StratagemKind.Airburst) { AirburstStrike.Tick(call, map); return; }
            if (call.kind == StratagemKind.OrbitalSmoke || OrbitalFields.IsOrbital(call.kind)) { SmokeStrike.Tick(call, map); return; }
            if (EagleAirstrikes.IsAirstrike(call.kind)) { EagleAirstrikes.Tick(call, map); return; }
            if (call.kind == StratagemKind.Bomb500) { Eagle500Bombs.Tick(call, map); return; }
            if (OrbitalBarrages.IsBarrage(call.kind)) { OrbitalBarrages.Tick(call, map); return; }
            if (EquipmentCatalogue.IsEquipment(call.kind)) { EquipmentSupport.TickDelivery(call); return; }
            if (SentrySupport.IsDefensePod(call.kind)) { SentrySupport.TickDelivery(call); return; }
            int elapsed = Math.Max(0, Tick - call.startTick);
            if (call.kind == StratagemKind.Precision)
            {
                if (call.emissionCursor == 0)
                {
                    LaunchShell("SD_PrecisionShell", call, call.beacon.ToVector3Shifted(), map);
                    call.emissionCursor = 1;
                }
            }
            else if (call.kind == StratagemKind.Gatling)
            {
                GatlingMuzzleAudio.Maintain(call, map);
                int due = Math.Min(180, (elapsed * 180 / 1200) + 1);
                while (call.emissionCursor < due)
                {
                    Vector3 scatter = SeededScatter(call.seed, call.emissionCursor, 10);
                    LaunchShell("SD_GatlingRound", call, call.beacon.ToVector3Shifted() + scatter, map);
                    call.emissionCursor++;
                }
            }
            else if (call.kind == StratagemKind.Strafe)
            {
                int due = Math.Min(60, (elapsed * 60 / EagleEmissionTicks(call, map)) + 1);
                Vector3 forward = call.heading.Yto0().normalized;
                if (forward.sqrMagnitude < .5f) forward = Vector3.forward;
                Vector3 side = new Vector3(forward.z, 0, -forward.x);
                while (call.emissionCursor < due)
                {
                    int n = call.emissionCursor;
                    float lateral = Hash01(call.seed, n, 17) * 4 - 2;
                    Vector3 dest = call.beacon.ToVector3Shifted() + forward * ((n + .5f) * .5f) + side * lateral;
                    LaunchShell("SD_StrafeRound", call, dest, map);
                    call.emissionCursor++;
                }
                if (Tick >= call.endTick && !call.flybyAnnounced)
                { call.flybyAnnounced = true; PlayCue("SD_EagleFlyby", map, call.beacon.ToVector3Shifted()); }
            }
            else if (call.kind == StratagemKind.Laser)
            {
                TickLaser(call, map);
            }
            if (Tick >= call.endTick)
            {
                if (call.kind == StratagemKind.Laser) PlayOrbitalCue("SD_LaserEnd", call, map);
                EndAudio(call.id);
            }
        }

        private static void LaunchShell(string defName, CallRecord call, Vector3 location, Map map)
        {
            IntVec3 cell = location.ToIntVec3();
            if (!cell.InBounds(map)) return;
            ProjectileCE projectile = (ProjectileCE)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(defName));
            GenSpawn.Spawn(projectile, cell, map);
            if (projectile is ISDOrbitalVisual visual)
            {
                Vector3 source = call.kind == StratagemKind.Strafe
                    ? EagleGunPosition(call, Tick)
                    : CallSkySource(call, map);
                bool precision = projectile is SDPrecisionShell;
                visual.Visual = new SDProjectileVisual { callId = call.id, source = source, destination = location,
                    initialHeight = SkyHeight(map), precision = precision, compactShell = precision };
            }
            projectile.canTargetSelf = true;
            projectile.minCollisionDistance = 0;
            projectile.logMisses = false;
            // A genuinely descending native CE projectile. Shield/roof/collision code still owns the impact.
            // Tiny horizontal component avoids a zero-length XY line in native trajectory prediction.
            projectile.Launch(call.owner ?? (Thing)projectile, new Vector2(location.x, location.z),
                -Mathf.PI * .4999f, 0, SkyHeight(map), defName == "SD_PrecisionShell" ? 100f : 160f, null);
            NativeProjectiles++;
            if (defName == "SD_GatlingRound" && projectile is SDBullet bullet && bullet.Visual != null)
                map.GetComponent<MapComponent_SDStrafe>()?.GatlingLaunch(projectile.thingIDNumber, bullet.Visual.source, location);
        }

        internal static float SkyHeight(Map map)
        {
            // Start above native high shields rather than spawning inside their sphere.
            // Native CE still decides whether the incoming projectile is intercepted.
            float height = 38f;
            foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.ProjectileInterceptor))
            {
                CompProjectileInterceptor interceptor = thing.TryGetComp<CompProjectileInterceptor>();
                if (interceptor != null && interceptor.Props.interceptAirProjectiles)
                    height = Mathf.Max(height, interceptor.Props.radius + 2.5f);
            }
            return height;
        }

        private static void TickLaser(CallRecord call, Map map)
        {
            if (call.fleetOrderId != 0)
            {
                if (!FleetSchedule.Sweep(call, Tick)) return;
            }
            else
            {
                if ((Tick - call.startTick) % 12 == 0 || !Eligible(call.target, call, map))
                {
                    call.target = map.mapPawns.AllPawnsSpawned.Cast<Thing>()
                        .Concat(map.listerBuildings.allBuildingsColonist.Cast<Thing>())
                        .Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial).Where(t => t is Building_Turret))
                        .Where(t => Eligible(t, call, map))
                        .OrderByDescending(t => t is Building_Turret ? 3f : ((Pawn)t).BodySize)
                        .ThenBy(t => (t.TrueCenter() - call.position).MagnitudeHorizontalSquared())
                        .ThenBy(t => t.thingIDNumber).FirstOrDefault();
                }
                if (call.target != null)
                {
                    Vector3 target = call.target.TrueCenter().Yto0();
                    call.position = Vector3.MoveTowards(call.position.Yto0(), target, .1f);
                }
            }
            var laser = map.GetComponent<MapComponent_SDLaser>();
            laser.Observe(call, Tick);
            if (Tick - call.lastPulseTick >= 12 && Tick < call.endTick)
            {
                Vector3 begin = call.lastPosition;
                Vector3 end = call.position;
                int contactsBefore = HeatContacts;
                laser.BeginPulse(call);
                PulseHits.Clear();
                // Sweep the complete five-by-five thermal footprint. Native probes still own
                // shield, roof and entity interception; a multi-cell entity takes one pulse.
                foreach (IntVec3 contact in LaserCells(begin, end, map))
                {
                    RoofDef roof = contact.GetRoof(map);
                    if (roof != null && roof.isThickRoof) continue;
                    // Immediate native vertical collision trace. One short-lived proxy per distinct contacted
                    // entity; no deferred pulse object or coroutine survives this atomic game tick.
                    SDHeatProbe probe = (SDHeatProbe)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_LaserProbe"));
                    GenSpawn.Spawn(probe, contact, map);
                    probe.callId = call.id;
                    probe.fleetStroke = call.globeRadius>0f;
                    probe.canTargetSelf = true;
                    probe.minCollisionDistance = 0;
                    probe.logMisses = false;
                    Vector3 p = contact.ToVector3Shifted();
                    float height = SkyHeight(map);
                    probe.Launch(call.owner ?? (Thing)probe, new Vector2(p.x, p.z), -Mathf.PI * .4999f, 0,
                        height, (height + 2f) * 60f, null);
                    for (int i = 0; i < 3 && !probe.Destroyed; i++) probe.Tick();
                    if (!probe.Destroyed)
                    {
                        probe.Destroy();
                        Log.WarningOnce("[SuperDestroyer] A thermal collision probe exceeded its native trace budget; pulse was stopped.", 813001);
                    }
                }
                PulseHits.Clear();
                call.lastPulseTick = Tick;
                call.lastPosition = call.position;
                call.emissionCursor++;
                laser.CommitPulse(call, Tick);
                if (map == Find.CurrentMap && call.emissionCursor % 3 == 0)
                {
                    FleckMaker.Static(call.position, map, FleckDefOf.ShotHit_Dirt, 1.4f);
                    if (GroundEffects.Enabled && HeatContacts > contactsBefore)
                        FleckMaker.Static(call.position, map, DefDatabase<FleckDef>.GetNamed("SD_LaserScorch"), 3f);
                }
            }
        }

        private static bool Eligible(Thing thing, CallRecord call, Map map)
        {
            if (thing == null || thing.Destroyed || !thing.Spawned || thing.Map != map) return false;
            Pawn pawn = thing as Pawn;
            // A disabled machine can still have a living core. Finish hostile
            // nonflesh targets; preserve the organic downed-target exclusion.
            if (pawn != null && (pawn.Dead || pawn.Downed && pawn.RaceProps.IsFlesh)) return false;
            if (!(thing is Pawn) && !(thing is Building_Turret)) return false;
            if (!(thing.HostileTo(call.owner?.Faction ?? Faction.OfPlayer))) return false;
            if ((thing.TrueCenter() - call.beacon.ToVector3Shifted()).MagnitudeHorizontalSquared() > 625) return false;
            RoofDef roof = thing.Position.GetRoof(map);
            return roof == null || !roof.isThickRoof;
        }

        private static IntVec3 ClosestCell(Thing t, Vector3 p)
        {
            CellRect rect = t.OccupiedRect();
            return new IntVec3(Mathf.Clamp(Mathf.FloorToInt(p.x), rect.minX, rect.maxX), 0,
                Mathf.Clamp(Mathf.FloorToInt(p.z), rect.minZ, rect.maxZ));
        }

        private static bool InSweptCore(Thing t, Vector3 a, Vector3 b, float radius)
        {
            foreach (IntVec3 c in t.OccupiedRect())
            {
                Vector3 p = c.ToVector3Shifted();
                Vector3 d = (b - a).Yto0();
                float f = d.sqrMagnitude < .00001f ? 0 : Mathf.Clamp01(Vector3.Dot((p - a).Yto0(), d) / d.sqrMagnitude);
                if ((p - (a + d * f)).MagnitudeHorizontalSquared() <= radius * radius) return true;
            }
            return false;
        }

        public static void HeatContact(SDHeatProbe probe, Thing hit)
        {
            if (hit == null) { ShieldOrRoofStops++; return; }
            if (hit.Destroyed || !PulseHits.Add(hit.thingIDNumber)) return;
            HeatContacts++;
            DamageDef heat = DefDatabase<DamageDef>.GetNamed("SD_OrbitalHeat");
            DamageInfo info = new DamageInfo(heat, hit is Pawn ? PawnHeatPerPulse : StructureHeatPerPulse, 1f, -1f, probe.launcher, null, probe.def,
                DamageInfo.SourceCategory.ThingOrUnknown, hit);
            DamageWorker.DamageResult result = hit.TakeDamage(info);
            ObservedHeatDamage += result.totalDamageDealt;
            if (result.totalDamageDealt > 0) HeatInjuries++;
            if (hit is Pawn mechanical && !mechanical.RaceProps.IsFlesh && !mechanical.Dead)
            {
                // Authored conducted-heat adaptation: sustained native beam contact
                // heats a machine's structural core as well as its struck surface.
                // This is not an AP fix: CE already lets this ambient Heat packet
                // through a centipede's .25 Heat armor. Keep native injury/armor,
                // per-pulse contact deduplication and every organic pawn's6Heat.
                DamageInfo coreHeat = info;
                coreHeat.SetAmount(MechanicalCoreHeatPerPulse);
                coreHeat.SetHitPart(mechanical.RaceProps.body.corePart);
                DamageWorker.DamageResult coreResult = mechanical.TakeDamage(coreHeat);
                ObservedHeatDamage += coreResult.totalDamageDealt;
                if (coreResult.totalDamageDealt > 0) HeatInjuries++;
            }
            if (!hit.Destroyed) hit.TryAttachFire(.18f, probe.launcher);
        }

        public static IEnumerable<IntVec3> LaserCells(Vector3 begin, Vector3 end, Map map)
        {
            HashSet<IntVec3> cells = new HashSet<IntVec3>();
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

        public static void IgniteGround(IntVec3 cell, Map map, Thing source)
            => IgniteGround(cell,map,source,false);

        internal static void IgniteGround(IntVec3 cell, Map map, Thing source, bool fleetStroke)
        {
            if (!cell.InBounds(map) || cell.GetTerrain(map).extinguishesFire || cell.GetRoof(map)?.isThickRoof == true) return;
            if (cell.GetThingList(map).Any(t => t is Fire)) return;
            ThingDef embers = DefDatabase<ThingDef>.GetNamed("SD_LaserEmbers");
            if ((!fleetStroke || FleetGlobe.LeaveDebris(cell)) && !cell.GetThingList(map).Any(t => t.def == embers) && map.listerThings.ThingsOfDef(embers).Count < 512)
                GenSpawn.Spawn(ThingMaker.MakeThing(embers), cell, map);
            if (FireUtility.TryStartFireIn(cell, map, .45f, source)) GroundFiresStarted++;
        }

        public static int DestroyRoofs(Map map, IntVec3 center, float radius)
        {
            if (map == null) return 0;
            int removed = 0;
            foreach (IntVec3 cell in GenRadial.RadialCellsAround(center, radius, true))
                if (cell.InBounds(map) && cell.GetRoof(map) is RoofDef roof && !roof.isThickRoof)
                { map.roofGrid.SetRoof(cell, null); removed++; }
            RoofsMelted += removed;
            return removed;
        }

        public static int CallSlot(CallRecord call) => call.orbitSlot >= 0 ? call.orbitSlot : (SDService.Registry?.GetContract(call.contractId)?.orbitSlot >= 0
            ? SDService.Registry.GetContract(call.contractId).orbitSlot : ((call.contractId - 1) & 3));
        public static Vector3 OrbitSource(Map map, int slot)
        {
            float inset = Mathf.Min(35f, Mathf.Min(map.Size.x, map.Size.z) * .16f);
            switch (slot & 3)
            {
                case 0: return new Vector3(map.Size.x * .5f, 0, map.Size.z - inset);
                case 1: return new Vector3(map.Size.x - inset, 0, map.Size.z * .5f);
                case 2: return new Vector3(map.Size.x * .5f, 0, inset);
                default: return new Vector3(inset, 0, map.Size.z * .5f);
            }
        }
        public static Vector3 OrbitForward(int slot)
        {
            switch (slot & 3) { case 0: return Vector3.right; case 1: return Vector3.back; case 2: return Vector3.left; default: return Vector3.forward; }
        }
        public static Vector3 OrbitSkySource(Map map, int slot, Vector3 target)
        {
            ContractRecord ship = SDService.Registry?.contracts.FirstOrDefault(c => c.map == map
                && c.orbitSlot == (slot & 3) && ShipVisible(c));
            return ship == null ? OrbitSource(map, slot) : ShipPresentation.FiringPoint(ship, map);
        }
        public static Vector3 CallSkySource(CallRecord call, Map map)
        {
            ContractRecord ship = SDService.Registry?.GetContract(call.contractId);
            // Each new round snapshots the current visible hull pose. This vector
            // is saved on that round; later hovering cannot bend an in-flight shot.
            return ship != null && ship.map == map ? ShipPresentation.FiringPoint(ship, map)
                : OrbitSkySource(map, CallSlot(call), call.position);
        }

        public static Vector3 EagleDirection(CallRecord call)
        {
            if (EagleAirstrikes.IsAirstrike(call.kind)) return EagleAirstrikes.AircraftDirection(call);
            if (call.kind == StratagemKind.Bomb500) return Eagle500Bombs.AircraftDirection(call);
            Vector3 direction = call.heading.Yto0().normalized;
            return direction.sqrMagnitude < .5f ? Vector3.forward : direction;
        }
        public static int EagleAttackTicks(CallRecord call)
            => call.endTick > call.startTick ? call.endTick - call.startTick : EagleFlybyOffset;
        public static int EagleEmissionTicks(CallRecord call, Map map)
        {
            int duration = EagleAttackTicks(call);
            // An already active three-second run retains its saved schedule.
            // New calls use the shorter attack window, with physical travel time.
            return duration == 180 ? 180 : Math.Max(1, duration - EagleDescentAllowanceTicks);
        }
        public static Vector3 EaglePosition(CallRecord call, int tick)
        {
            if (EagleAirstrikes.IsAirstrike(call.kind)) return EagleAirstrikes.AircraftPosition(call, tick);
            if (call.kind == StratagemKind.Bomb500) return Eagle500Bombs.AircraftPosition(call, tick);
            // One continuous visible approach/pass route, including the gun run.
            // Follow this call's saved attack end, retaining the 90-per-42 speed.
            float distance = -28f + (tick - call.startTick - EagleAttackTicks(call)) * (90f / EagleFlybyTicks);
            return (call.beacon.ToVector3Shifted() + EagleDirection(call) * distance + Vector3.forward * 12f)
                .WithY(AltitudeLayer.MoteOverhead.AltitudeFor());
        }
        public static Vector3 EagleGunPosition(CallRecord call, int tick)
            => EaglePosition(call, tick) + EagleDirection(call) * 2.6f;
        public static bool EagleInFlight(CallRecord call, Map map)
        {
            if (EagleAirstrikes.IsAirstrike(call.kind)) return EagleAirstrikes.AircraftInFlight(call, map);
            if (call.kind == StratagemKind.Bomb500) return Eagle500Bombs.AircraftInFlight(call, map);
            if (call.kind != StratagemKind.Strafe || map == null || call.startTick < 0
                || call.phase == CallPhase.Cancelled || Tick < call.startTick) return false;
            Vector3 position = EaglePosition(call, Tick), direction = EagleDirection(call);
            // Allow the whole airframe and aft exhaust to clear the map. Test only
            // the exit-facing boundaries so an off-map entry can still approach.
            const float margin = 8f;
            if (direction.x > .0001f && position.x > map.Size.x + margin || direction.x < -.0001f && position.x < -margin) return false;
            if (direction.z > .0001f && position.z > map.Size.z + margin || direction.z < -.0001f && position.z < -margin) return false;
            return true;
        }
        public static bool HasLiveProjectiles(CallRecord call, Map map)
            => map != null && map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<ProjectileCE>()
                .Any(p => !p.Destroyed && p is ISDOrbitalVisual visual && visual.Visual != null && visual.Visual.callId == call.id);


        private static Vector3 SeededScatter(int seed, int n, float radius)
        {
            float angle = Hash01(seed, n, 31) * Mathf.PI * 2;
            float r = Mathf.Sqrt(Hash01(seed, n, 73)) * radius;
            return new Vector3(Mathf.Cos(angle) * r, 0, Mathf.Sin(angle) * r);
        }
        internal static float Hash01(int seed, int n, int salt)
        {
            unchecked
            {
                uint x = (uint)(seed * 747796405 + n * 289133645 + salt * 1013904223);
                x = (x ^ (x >> 16)) * 2246822519u;
                x = (x ^ (x >> 13)) * 3266489917u;
                return (x ^ (x >> 16)) / (float)uint.MaxValue;
            }
        }

        private static Material Mat(string path, Color color) => MatQueued(path, color, -1);
        private static Material MatQueued(string path, Color color, int queue)
        {
            // Quantize animated opacity so withdrawing ships cannot allocate an unbounded material cache.
            color.a = Mathf.Round(color.a * 128f) / 128f;
            string key = path + color + "@" + queue;
            if (!Materials.TryGetValue(key, out Material mat))
            {
                Texture2D tex = ContentFinder<Texture2D>.Get(path, false) ?? BaseContent.WhiteTex;
                // Emissive beams must retain their color after RimWorld's time-of-day
                // lighting overlay; ordinary Transparent turns yellow orange at dusk.
                Shader shader = path == "Effects/Beam" || path == "Effects/LaserGlow" || path == "Effects/EagleAfterburner" || path == "Things/BallLens"
                    ? ShaderDatabase.TransparentPostLight : ShaderDatabase.Transparent;
                mat = MaterialPool.MatFrom(new MaterialRequest(tex, shader, color));
                if (queue >= 0)
                    mat = new Material(mat) { name = "SD_Effect_" + path + "@" + queue, renderQueue = queue };
                Materials[key] = mat;
            }
            return mat;
        }
        public const int BeaconOpenTicks = 60;
        public const float BeaconSpriteSize = .86f;
        public const float BeaconBeamHeight = 60f;
        // Map fog is an independent mesh/pass, after ordinary transparent
        // effects. These owned presentations clear both its ordering and depth;
        // no fog bit, shared material, physical trajectory or impact is changed.
        public static int SignalRenderQueue => Mathf.Max(3180, (MatBases.FogOfWar?.renderQueue ?? 3175) + 1);
        public static float SignalDrawAltitude => AltitudeLayer.FogOfWar.AltitudeFor() + .01f;
        static Material beaconCoreMaterial;
        static readonly Dictionary<int, Material> queuedBeaconCoreMaterials = new Dictionary<int, Material>();
        static readonly string[] BeaconPoses = { "Things/BallClosed", "Things/BallDeploy01", "Things/BallDeploy02", "Things/BallDeploy03",
            "Things/BallDeploy04", "Things/BallDeploy05", "Things/BallDeploy06", "Things/BallOpen" };
        public static string BeaconPosePath(int index) => BeaconPoses[Mathf.Clamp(index, 0, 7)];
        public static Color BeaconColor(StratagemKind kind) => StratagemRegistryV1.FriendlySignal(kind) || kind == StratagemKind.Activate || kind == StratagemKind.Pelican || SentrySupport.IsDefensePod(kind) || EquipmentCatalogue.IsEquipment(kind)
            ? new Color(.12f, .55f, 1f) : new Color(1f, .08f, .025f);
        // Visible emitter-mask center in the final model-guided BallOpen PNG:
        // normalized x from left, y from top; assets-ball-stylized.json schema3.
        public static readonly Vector2 BeaconEmitterAnchor = new Vector2(.5027103917f, .4560434355f);
        public static int BeaconLandingTick(CallRecord call) => call.landedTick >= 0 ? call.landedTick
            : call.startTick >= 0 ? call.startTick - StratagemDef.For(call.kind).callInTicks : call.committedTick;
        // Linear time samples the source one-second Deploy clip; the saved landing
        // tick resumes the same neighboring poses after load without a render timer.
        public static float BeaconOpening(CallRecord call, int tick) => Mathf.Clamp01((tick - BeaconLandingTick(call)) / (float)BeaconOpenTicks);
        public static Vector3 BeaconEmitter(CallRecord call)
        {
            Vector3 p = call.beacon.ToVector3ShiftedWithAltitude(AltitudeLayer.MoteOverhead);
            return p + new Vector3((BeaconEmitterAnchor.x - .5f) * BeaconSpriteSize, .001f, (.5f - BeaconEmitterAnchor.y) * BeaconSpriteSize);
        }
        public static bool PodBeaconRetired(CallRecord call)
        {
            if (call == null || (!SentrySupport.IsDefensePod(call.kind) && !EquipmentCatalogue.IsEquipment(call.kind))) return false;
            // The actual saved impact transaction buries the ground signal.
            // Retire its complete presentation (ball, lens, glow and column)
            // before the lid opens; transparent rack apertures cannot occlude
            // a still-submitted beam. This changes no physical entity or clock.
            return SentrySupport.DeliveryFor(call)?.impactCommitted == true;
        }
        public static bool BeaconVisible(CallRecord call, Map map)
        {
            if (call.fleetOrderId != 0 || OneTrueFlagSupport.IsRetaliation(call)) return false;
            if (PodBeaconRetired(call)) return false;
            if (EquipmentCatalogue.IsEquipment(call.kind) && EquipmentSupport.DeliveryComplete(call)) return false;
            if (SentrySupport.IsDefensePod(call.kind) && SentrySupport.DeliveryComplete(call)) return false;
            if (call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect) return true;
            // Complete means emission has finished, not necessarily that its last
            // real shell has impacted or the aircraft has left the map.
            return call.phase == CallPhase.Complete && call.kind != StratagemKind.Activate
                && (HasLiveProjectiles(call, map) || EagleInFlight(call, map) || StratagemPhases.ImpactVisible(call, map));
        }
        public const int BeaconTitleFontSize = 18, BeaconStatusFontSize = 17;
        public const float BeaconIconSquareSize = 44f, BeaconIconInset = 2f, BeaconLabelLineHeight = 22f, BeaconLabelOutline = 1f;
        public static Color BeaconStatusColor => SDStratagemButton.Hd2IvoryColor;
        static GUIStyle beaconTitleStyle, beaconStatusStyle;
        static void EnsureBeaconLabelStyles()
        {
            if (beaconTitleStyle != null) return;
            GameFont previousFont = Text.Font;
            try
            {
                Text.Font = GameFont.Small;
                // Ordinary-size copies own all style changes. There are no
                // native Font/material edits or explicit atlas requests.
                beaconTitleStyle = BeaconStyle(Text.CurFontStyle, BeaconTitleFontSize, FontStyle.Bold);
                beaconStatusStyle = BeaconStyle(Text.CurFontStyle, BeaconStatusFontSize, FontStyle.Normal);
            }
            finally { Text.Font = previousFont; }
        }
        static GUIStyle BeaconStyle(GUIStyle native, int size, FontStyle weight)
        {
            GUIStyle style = new GUIStyle(native) { fontSize = size, fontStyle = weight, alignment = TextAnchor.UpperLeft,
                wordWrap = false, clipping = TextClipping.Overflow, fixedWidth = 0f, fixedHeight = 0f,
                padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0), contentOffset = Vector2.zero };
            style.normal.textColor = Color.white;
            return style;
        }
        // Read-only layout shared by the actual OnGUI draw and its native
        // capture observer. Call during OnGUI, where the native font is valid.
        public static SDBeaconLabelLayout BeaconLabelRects(Vector2 beamUi, string title, string status)
        {
            EnsureBeaconLabelStyles();
            Vector2 center = beamUi + new Vector2(0f, -20f);
            Rect square = new Rect(center.x - BeaconIconSquareSize / 2f, center.y - BeaconIconSquareSize / 2f, BeaconIconSquareSize, BeaconIconSquareSize);
            Rect art = square.ContractedBy(BeaconIconInset);
            float x = square.xMax + 10f;
            Rect titleRect = new Rect(x, square.y, beaconTitleStyle.CalcSize(new GUIContent(title ?? "")).x + BeaconLabelOutline * 2f, BeaconLabelLineHeight);
            Rect statusRect = new Rect(x, square.y + BeaconLabelLineHeight, beaconStatusStyle.CalcSize(new GUIContent(status ?? "")).x + BeaconLabelOutline * 2f, BeaconLabelLineHeight);
            Rect bounds = Rect.MinMaxRect(square.x, square.y - BeaconLabelOutline,
                Mathf.Max(square.xMax, Mathf.Max(titleRect.xMax, statusRect.xMax)) + BeaconLabelOutline, square.yMax + BeaconLabelOutline);
            return new SDBeaconLabelLayout(bounds, square, art, titleRect, statusRect);
        }
        static void DrawBeaconText(Rect rect, string text, GUIStyle style, Color color)
        {
            GUI.color = new Color(0f, 0f, 0f, .9f);
            for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
                if (x != 0 || y != 0) GUI.Label(new Rect(rect.x + x * BeaconLabelOutline, rect.y + y * BeaconLabelOutline, rect.width, rect.height), text, style);
            GUI.color = color; GUI.Label(rect, text, style);
        }
        public static void DrawBeaconLabels(Map map)
        {
            if (map == null || map != Find.CurrentMap || Find.Camera == null || SDService.Registry == null || Event.current?.type != EventType.Repaint) return;
            Color previousColor = GUI.color;
            try
            {
                foreach (CallRecord call in SDService.Registry.calls)
                {
                    if (call.map != map || call.fleetOrderId != 0 || call.phase == CallPhase.Flight || call.phase == CallPhase.Cancelled || OneTrueFlagSupport.IsRetaliation(call) || !call.beacon.InBounds(map)) continue;
                    SDStratagemPresentation presentation = StratagemPhases.ForCall(call, map);
                    string status = StratagemPhases.PhaseLabel(presentation);
                    if (status == null || !BeaconVisible(call, map) && presentation.Phase != SDStratagemPhase.Impact) continue;
                    Vector3 screen = Find.Camera.WorldToScreenPoint(call.beacon.ToVector3Shifted() + Vector3.forward * 2f);
                    if (screen.z <= 0 || Screen.width <= 0 || Screen.height <= 0) continue;
                    string name = (StratagemDef.For(call.kind).label ?? SDCommands.ShortLabel(call.kind)).ToUpperInvariant();
                    SDBeaconLabelLayout layout = BeaconLabelRects(new Vector2(screen.x * UI.screenWidth / Screen.width, (Screen.height - screen.y) * UI.screenHeight / Screen.height), name, status);
                    if (layout.Bounds.xMax < 0 || layout.Bounds.x > UI.screenWidth || layout.Bounds.yMax < 0 || layout.Bounds.y > UI.screenHeight) continue;
                    GUI.color = Color.white; Widgets.DrawBoxSolid(layout.IconSquare, new Color(.025f, .03f, .025f, .55f));
                    GUI.color = BeaconStatusColor; Widgets.DrawTextureFitted(layout.IconArt, SDCommands.WhiteIcon(call.kind), 1f);
                    SDStratagemButton.DrawIconFrame(layout.IconArt, BeaconStatusColor);
                    DrawBeaconText(layout.Title, name, beaconTitleStyle, StratagemPhases.PhaseColor(call.kind));
                    DrawBeaconText(layout.Status, status, beaconStatusStyle, BeaconStatusColor);
                }
            }
            finally { GUI.color = previousColor; }
        }
        // Cosmetic history only. Existing CE collision/damage remains the owner
        // of contact; high interception and roof-only callbacks are excluded.
        internal static bool IsPresentationContact(ProjectileCE projectile, Thing hitThing)
        {
            Map map = projectile?.Map; if (map == null) return false;
            IntVec3 cell = projectile.ExactPosition.ToIntVec3();
            if (!cell.InBounds(map) || cell.GetRoof(map)?.isThickRoof == true || hitThing?.TryGetComp<CompProjectileInterceptor>() != null) return false;
            float height = projectile.ExactPosition.y;
            return height <= .15f || hitThing != null && height <= CollisionVertical.WallCollisionHeight + .1f;
        }
        internal static void RecordPresentationContact(int callId)
        {
            CallRecord call = SDService.Registry?.GetCall(callId); if (call == null || call.phase == CallPhase.Cancelled) return;
            if (call.presentationFirstContactTick < 0) call.presentationFirstContactTick = Tick;
            call.presentationLastContactTick = Tick;
        }
        public static void DrawCall(CallRecord call, Map map)
        {
            if (call.map == map && map == Find.CurrentMap && StratagemRegistryV1.HasProvider(call.kind)) ExternalCalls.Draw(call);
            if (call.kind == StratagemKind.Railcannon) RailcannonBeam.Draw(call, map, Tick);
            if (OrbitalBarrages.IsBarrage(call.kind)) OrbitalBarrages.DrawMuzzleFlashes(call, map);
            else if (call.kind==StratagemKind.Precision && call.firingAnnounced && call.phase==CallPhase.Beacon)
                EagleBlastRenderer.PrecisionMuzzle(call,map,Tick-(call.startTick-OrbitalFireLeadTicks));
            if (SentrySupport.IsDefensePod(call.kind)) SentrySupport.DrawDelivery(call);
            if (BeaconVisible(call, map))
            {
                Vector3 p = call.beacon.ToVector3ShiftedWithAltitude(AltitudeLayer.MoteOverhead);
                bool fogged = call.beacon.Fogged(map);
                int baseQueue = fogged ? SignalRenderQueue : -1;
                if (fogged) p.y = SignalDrawAltitude;
                float opening = BeaconOpening(call, Tick);
                float pulse = .9f + .1f * Mathf.Sin(Tick * .15f);
                Color beaconColor = BeaconColor(call.kind);
                float sample = opening * 7f;
                int lower = Mathf.FloorToInt(sample);
                float blend = sample - lower;
                // Eight registered generated sprites follow native Deploy pose
                // references. They approximate the source lid motion, with an
                // upright body and blends only between neighboring pose images.
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p, Quaternion.identity, new Vector3(BeaconSpriteSize, 1, BeaconSpriteSize)),
                    MatQueued(BeaconPosePath(lower), new Color(1, 1, 1, 1f - blend), baseQueue), 0);
                if (blend > 0f)
                {
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p + new Vector3(0, .0005f, 0), Quaternion.identity, new Vector3(BeaconSpriteSize, 1, BeaconSpriteSize)),
                        MatQueued(BeaconPosePath(lower + 1), new Color(1, 1, 1, blend), baseQueue), 0);
                }
                // The single measured emitter mask/anchor belongs to the fully
                // deployed source pose, so no light can float over a moving lid.
                if (opening >= 1f)
                {
                    Vector3 emitter = BeaconEmitter(call), top = emitter + Vector3.forward * BeaconBeamHeight;
                    if (fogged) { emitter.y = SignalDrawAltitude; top.y = SignalDrawAltitude; }
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p + new Vector3(0, .0015f, 0), Quaternion.identity, new Vector3(BeaconSpriteSize, 1, BeaconSpriteSize)),
                        MatQueued("Things/BallLens", new Color(beaconColor.r, beaconColor.g, beaconColor.b, 1f), baseQueue), 0);
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(emitter, Quaternion.identity, new Vector3(1.5f, 1, 1.5f)),
                        MatQueued("Effects/LaserGlow", new Color(beaconColor.r, beaconColor.g, beaconColor.b, .16f * pulse), baseQueue), 0);
                    // One emissive column after map lighting and under the airborne pod.
                    // BeaconVisible retires it on impact before any ground hardware rises.
                    DrawBeaconColumn(emitter, top, pulse, beaconColor, SignalRenderQueue);
                }
                if (call.phase == CallPhase.Beacon && !EagleAirstrikes.IsAirstrike(call.kind) && call.kind != StratagemKind.Bomb500) return;
            }
            if ((call.kind == StratagemKind.Strafe && (call.phase == CallPhase.Effect || call.phase == CallPhase.Complete))
                || ((EagleAirstrikes.IsAirstrike(call.kind) || call.kind == StratagemKind.Bomb500) && (call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect || call.phase == CallPhase.Complete)))
            {
                if (!EagleInFlight(call, map)) return;
                Vector3 d = EagleDirection(call);
                Vector3 p = EaglePosition(call, Tick).WithY(SignalDrawAltitude);
                Quaternion facing = Quaternion.AngleAxis(d.AngleFlat(), Vector3.up);
                // Aircraft paint follows the same map sky tint as destroyers.
                // Keep the independent post-light engine plumes emissive.
                eaglePaint.Clear(); eaglePaint.SetColor("_Color", EaglePaintFor(map));
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p, facing, new Vector3(EagleSpriteSize, 1, EagleSpriteSize)),
                    MatQueued("Effects/Eagle", Color.white, EagleBodyRenderQueue), 0, null, 0, eaglePaint);
                if (call.kind == StratagemKind.RocketPods)
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p + Vector3.up * .001f, facing,
                        new Vector3(EagleSpriteSize, 1, EagleSpriteSize)),
                        MatQueued("Effects/EagleRippleRails", Color.white, EagleBodyRenderQueue + 1), 0, null, 0, eaglePaint);
                for (int engine = 0; engine < EagleEngineCount; engine++)
                {
                    Vector2 uv = EagleEngineUV(engine);
                    Vector3 outlet = p + facing * new Vector3((uv.x - .5f) * EagleSpriteSize, .001f, (.5f - uv.y) * EagleSpriteSize);
                    DrawEagleEngine(outlet, -d, engine);
                }
                return;
            }
            if (call.phase != CallPhase.Effect) return;
            if (call.kind == StratagemKind.Laser)
                map.GetComponent<MapComponent_SDLaser>().DrawBeam(call, Tick);
        }
        static void DrawBeaconColumn(Vector3 emitter, Vector3 top, float pulse, Color color, int queue)
        {
            DrawFlatBeam(emitter, top, 3.6f * pulse, new Color(color.r, color.g, color.b, .28f), queue);
            DrawFlatBeam(emitter, top, 2f * pulse, new Color(color.r, color.g, color.b, .95f), queue);
            DrawBeaconCore(emitter, top, .24f, queue);
        }
        static void DrawBeaconCore(Vector3 a, Vector3 b, float width, int queue = -1)
        {
            // The soft Beam texture's opaque strip is subpixel at ordinary zoom.
            // A solid white center stays legible inside the broad source-textured
            // red/blue column, whose shaded surround is wider than the beacon body.
            if (beaconCoreMaterial == null)
                beaconCoreMaterial = MaterialPool.MatFrom(new MaterialRequest(BaseContent.WhiteTex, ShaderDatabase.TransparentPostLight, Color.white));
            Material material = beaconCoreMaterial;
            if (queue >= 0 && !queuedBeaconCoreMaterials.TryGetValue(queue, out material))
            {
                material = new Material(beaconCoreMaterial) { name = "SD_BeaconWhiteCore@" + queue, renderQueue = queue };
                queuedBeaconCoreMaterials.Add(queue, material);
            }
            if (queue >= SignalRenderQueue) { a.y = SignalDrawAltitude; b.y = SignalDrawAltitude; }
            Vector3 delta = b - a;
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS((a + b) * .5f + Vector3.up * .002f,
                Quaternion.AngleAxis(delta.AngleFlat(), Vector3.up), new Vector3(width, 1, delta.MagnitudeHorizontal())),
                material, 0);
        }
        public static void DrawFlatBeam(Vector3 a, Vector3 b, float width, Color color, int queue = -1)
        {
            if (queue >= SignalRenderQueue) { a.y = SignalDrawAltitude; b.y = SignalDrawAltitude; }
            Vector3 delta = b - a;
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS((a + b) * .5f,
                Quaternion.AngleAxis(delta.AngleFlat(), Vector3.up), new Vector3(width, 1, delta.MagnitudeHorizontal())),
                queue >= 0 ? MatQueued("Effects/Beam", color, queue) : Mat("Effects/Beam", color), 0);
        }
        static void DrawEagleEngine(Vector3 outlet, Vector3 aft, int engine)
        {
            // Measured dense root and alpha>32 bounds in the final512x768 PNG;
            // see assets-eagle-plume.json. Tail runs image-down/local-Z.
            Vector2 rootUV = new Vector2(.5f, .08170572917f);
            Vector4 alphaUV = new Vector4(.1953125f, .04427083333f, .8046875f, .9466145833f);
            float phase = Tick * 1.1f + engine * 1.7f;
            float visibleLength = 3.1f * (.97f + .03f * Mathf.Sin(phase));
            float visibleWidth = 1.4f * (1f + .025f * Mathf.Cos(phase));
            Vector3 size = new Vector3(visibleWidth / (alphaUV.z - alphaUV.x), 1, visibleLength / (alphaUV.w - alphaUV.y));
            Quaternion facing = Quaternion.AngleAxis((-aft).AngleFlat(), Vector3.up);
            Vector3 center = outlet - facing * new Vector3((rootUV.x - .5f) * size.x, 0, (.5f - rootUV.y) * size.z);
            DrawEaglePlumeQuad(center, facing, size);
        }
        public static void DrawShips(Map map)
        {
            GameComponent_SD registry = SDService.Registry;
            if (registry == null) return;
            foreach (ContractRecord contract in registry.contracts.Where(c => c.map == map && ShipVisible(c)))
            {
                ShipPresentation.Draw(contract, map);
            }
        }
        public static Vector3 ShipCenter(ContractRecord contract, Map map)
        {
            int slot = contract.orbitSlot >= 0 ? contract.orbitSlot : ((contract.id - 1) & 3);
            Vector3 p = OrbitSource(map, slot);
            bool departed = contract.departureTick >= 0
                && (contract.state == ContractState.Withdrawing || contract.state == ContractState.Terminated);
            int arrivalPoseTick = departed ? contract.departureTick : Tick;
            if ((contract.state == ContractState.Operational || departed) && contract.operationalTick >= 0
                && arrivalPoseTick < contract.operationalTick + ArrivalShadowTicks)
            {
                // If the hire terminates during ingress, withdraw from the actual
                // arrival pose instead of snapping forward to the station first.
                p = FtlArrival.Center(map, slot, arrivalPoseTick - contract.operationalTick);
            }
            // Already committed support can outlast service expiry. Preserve the
            // clamped departed source instead of snapping it to the empty station
            // when the registry changes Withdrawing to Terminated.
            if (departed)
            {
                Vector3 forward = OrbitForward(slot);
                p += forward * (DepartureDistance(map, p, forward)
                    * Mathf.Pow(Mathf.Clamp01((Tick - contract.departureTick) / 480f), 1.35f));
            }
            return p;
        }
        // Start is the actual frozen ingress/station pose at withdrawal. Travel
        // far enough for the whole authored hull plus bounded hover correction
        // to pass the forward map edge before the existing480-tick termination.
        public static float DepartureDistance(Map map, Vector3 start, Vector3 forward)
        {
            if (map == null) return 0;
            float margin = ShipPresentation.HullSize * .5f + 4f;
            if (Mathf.Abs(forward.x) >= Mathf.Abs(forward.z))
                return Mathf.Max(0f, forward.x >= 0 ? map.Size.x + margin - start.x : start.x + margin);
            return Mathf.Max(0f, forward.z >= 0 ? map.Size.z + margin - start.z : start.z + margin);
        }
        public static bool ShipVisible(ContractRecord contract)
            => contract != null && (contract.state == ContractState.Operational || contract.state == ContractState.Withdrawing);
        static void DrawEaglePlumeQuad(Vector3 center, Quaternion facing, Vector3 size)
        {
            // One filled source-registered raster per engine. Fixed white tint
            // preserves its white-hot/yellow pixels and bounds material caching.
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(center, facing, size),
                MatQueued("Effects/EagleAfterburner", Color.white, EagleExhaustRenderQueue), 0);
        }
    }

    public interface ISDOrbitalVisual { SDProjectileVisual Visual { get; set; } }
    public sealed class SDProjectileVisual : IExposable
    {
        public int callId;
        public Vector3 source, destination;
        public float initialHeight;
        public float tracerLength;
        public float tracerWidth, tracerGlowWidth;
        public bool stationaryTrail, trailHasPrevious, compactShell;
        public Vector3 trailPrevious;
        public int trailSampleTick = -1;
        public bool precision;
        public void ExposeData()
        {
            Scribe_Values.Look(ref callId, "sdCallId", 0);
            Scribe_Values.Look(ref source, "source"); Scribe_Values.Look(ref destination, "destination");
            Scribe_Values.Look(ref initialHeight, "initialHeight"); Scribe_Values.Look(ref precision, "precision");
            Scribe_Values.Look(ref tracerLength, "tracerLength", 0f);
            Scribe_Values.Look(ref tracerWidth, "tracerWidth", 0f);
            Scribe_Values.Look(ref tracerGlowWidth, "tracerGlowWidth", 0f);
            Scribe_Values.Look(ref stationaryTrail, "stationaryTrail", false);
            Scribe_Values.Look(ref compactShell, "compactShell", false);
            Scribe_Values.Look(ref trailHasPrevious, "trailHasPrevious", false);
            Scribe_Values.Look(ref trailPrevious, "trailPrevious");
            Scribe_Values.Look(ref trailSampleTick, "trailSampleTick", -1);
        }
        public Vector3 Position(ProjectileCE projectile)
        {
            float f = Mathf.Clamp01(projectile.ExactPosition.y / Mathf.Max(1f, initialHeight));
            return Vector3.Lerp(destination, source, f).WithY(Effects.SignalDrawAltitude);
        }
        public void Draw(ProjectileCE projectile)
        {
            Vector3 head = Position(projectile), direction = (source - destination).Yto0().normalized;
            if (direction.sqrMagnitude < .5f) direction = Vector3.forward;
            if (compactShell)
            {
                OrbitalStreak.Draw(head, direction, (source - head).MagnitudeHorizontal());
                return;
            }
            if (projectile.def.defName == "SD_GatlingRound")
            {
                OrbitalStreak.Gatling(head, direction, (source - head).MagnitudeHorizontal());
                return;
            }
            if (projectile.def.defName == "SD_StrafeRound")
            {
                OrbitalStreak.Strafe(head, direction, (source - head).MagnitudeHorizontal());
                return;
            }
            // A newly emitted streak begins at the muzzle, rather than extending
            // behind the visible ship while its head is still near that muzzle.
            float length = Mathf.Min(tracerLength > 0f ? tracerLength : precision ? 14f : 6f,
                (source - head).MagnitudeHorizontal());
            Vector3 tail = head + direction * length;
            float coreWidth = tracerWidth > 0 ? tracerWidth : precision ? .26f : .13f;
            float glowWidth = tracerGlowWidth > 0 ? tracerGlowWidth : precision ? .8f : .4f;
            if (stationaryTrail)
            {
                Effects.DrawFlatBeam(head, tail, glowWidth, new Color(1, .27f, .02f, .3f), Effects.SignalRenderQueue);
                Effects.DrawFlatBeam(head, tail, coreWidth, new Color(1, .87f, .5f, .95f), Effects.SignalRenderQueue);
            }
            else
            {
                Effects.DrawFlatBeam(head, tail, coreWidth, new Color(1, .87f, .5f, .95f), Effects.SignalRenderQueue);
                Effects.DrawFlatBeam(head, tail, glowWidth, new Color(1, .27f, .02f, .3f), Effects.SignalRenderQueue);
            }
        }
    }

    public sealed class Thing_SDLaserEmbers : Filth
    {
        // The flammable thing and its expiry are gameplay, even with stock visuals.
        public override Graphic Graphic => GroundEffects.Enabled ? base.Graphic : ThingDefOf.Filth_Ash.graphicData.Graphic;
        private int expires = -1;
        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        { base.SpawnSetup(map, respawningAfterLoad); if (!respawningAfterLoad) expires = SDService.Tick + 600; }
        protected override void Tick() { base.Tick(); if (SDService.Tick >= expires) Destroy(); }
        public override void ExposeData() { base.ExposeData(); Scribe_Values.Look(ref expires, "sdEmberExpiry", -1); }
    }

    public sealed class SDPrecisionShell : ProjectileCE_Explosive, ISDOrbitalVisual
    {
        private SDProjectileVisual visual;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        public override void ExposeData() { base.ExposeData(); Scribe_Deep.Look(ref visual, "sdOrbitalVisual"); }
        public override void DrawAt(Vector3 drawLoc, bool flip = false) { if (visual == null) base.DrawAt(drawLoc, flip); else visual.Draw(this); }
        public override void Launch(Thing launcher, Vector2 origin, float shotAngle, float shotRotation,
            float shotHeight = 0, float shotSpeed = -1, Thing equipment = null, float distance = -1)
        {
            base.Launch(launcher, origin, shotAngle, shotRotation, shotHeight, shotSpeed, equipment, distance);
            ignoreRoof = false;
        }
        public override void Impact(Thing hitThing)
        {
            bool reached=Effects.IsPresentationContact(this, hitThing);
            if (reached) Effects.RecordPresentationContact(visual?.callId ?? -1);
            Effects.NativeImpacts++;
            if (ExactPosition.y <= CollisionVertical.WallCollisionHeight + .1f)
                Effects.DestroyRoofs(Map, ExactPosition.ToIntVec3(), 7f);
            var strike=reached ? new MapComponent_SDEagleBlast.AirstrikeImpact(this, CE_ThingDefOf.ExplosionCE) : default;
            base.Impact(hitThing);
            if (reached) strike.Finish();
        }
    }

    public sealed class SDBullet : BulletCE, ISDOrbitalVisual
    {
        private SDProjectileVisual visual;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        public override void ExposeData() { base.ExposeData(); Scribe_Deep.Look(ref visual, "sdOrbitalVisual"); }
        public override void DrawAt(Vector3 drawLoc, bool flip = false) { if (visual == null) base.DrawAt(drawLoc, flip); else visual.Draw(this); }
        public override void Launch(Thing launcher, Vector2 origin, float shotAngle, float shotRotation,
            float shotHeight = 0, float shotSpeed = -1, Thing equipment = null, float distance = -1)
        {
            base.Launch(launcher, origin, shotAngle, shotRotation, shotHeight, shotSpeed, equipment, distance);
            ignoreRoof = false;
        }
        public override void Impact(Thing hitThing)
        {
            bool reached = Effects.IsPresentationContact(this, hitThing);
            if (reached) Effects.RecordPresentationContact(visual?.callId ?? -1);
            Effects.NativeImpacts++;
            if (ExactPosition.y <= CollisionVertical.WallCollisionHeight + .1f)
                Effects.DestroyRoofs(Map, ExactPosition.ToIntVec3(), def.defName == "SD_GatlingRound" ? 1.5f : 2f);
            // Observe actual CE explosions, including wall-height bursts. Keep shield
            // interceptions separate from the native ground-contact bookkeeping.
            bool observe = def.defName == "SD_GatlingRound"
                ? Map != null && hitThing?.TryGetComp<CompProjectileInterceptor>() == null
                : reached && def.defName == "SD_StrafeRound";
            var strike = observe ? new MapComponent_SDEagleBlast.AirstrikeImpact(Map, this, visual, CE_ThingDefOf.ExplosionCE) : default;
            using (StratagemImpactAudio.EnterImpact(this)) base.Impact(hitThing);
            if (observe) strike.Finish();
        }
        protected override bool CheckForCollisionBetween()
        {
            // These rounds descend from orbit/Eagle altitude. Keep CE's air-shield
            // classification, then use its normal entity/roof collision for direct hits.
            if (base.CheckForCollisionBetween()) return true;
            if (Destroyed || Map == null) return true;
            IntVec3 cell = ExactPosition.ToIntVec3();
            return cell.InBounds(Map) && CheckCellForCollision(cell);
        }
    }

    public sealed class SDHeatProbe : ProjectileCE
    {
        public int callId;
        internal bool fleetStroke; // Synchronous trace, retired before this tick ends.
        public override void ExposeData() { base.ExposeData(); Scribe_Values.Look(ref callId, "sdCallId"); }
        public override void Launch(Thing launcher, Vector2 origin, float shotAngle, float shotRotation,
            float shotHeight = 0, float shotSpeed = -1, Thing equipment = null, float distance = -1)
        {
            base.Launch(launcher, origin, shotAngle, shotRotation, shotHeight, shotSpeed, equipment, distance);
            ignoreRoof = false;
        }
        public override void Impact(Thing hitThing)
        {
            Map map = Map;
            IntVec3 cell = ExactPosition.ToIntVec3();
            bool reached = Effects.IsPresentationContact(this, hitThing);
            if (reached) Effects.RecordPresentationContact(callId);
            if (hitThing != null || ExactPosition.y <= .15f)
            {
                if (hitThing != null) Effects.HeatContact(this, hitThing);
                if (reached) map.GetComponent<MapComponent_SDLaser>().Reach(callId, cell);
                Effects.IgniteGround(cell, map, launcher, fleetStroke);
            }
            else Effects.ShieldOrRoofStops++;
            if (!Destroyed) Destroy();
        }
        protected override bool TryCollideWithRoof(IntVec3 cell)
        {
            RoofDef roof = cell.GetRoof(Map);
            if (roof == null || ignoreRoof) return false;
            if (roof.isThickRoof) return base.TryCollideWithRoof(cell);
            Bounds bounds = CE_Utility.GetBoundsFor(cell, roof);
            if (bounds.IntersectRay(ShotLine, out float distance) && distance * distance <= (ExactPosition - LastPos).sqrMagnitude)
                Effects.DestroyRoofs(Map, cell, 0f);
            return false;
        }
        protected override bool CheckForCollisionBetween()
        {
            // Overhead classification gives native CE its spherical high-shield test.
            // CE normally skips ordinary collisions for overhead shells; this beam also
            // needs the native roof and entity trace before its ground endpoint.
            if (base.CheckForCollisionBetween()) return true;
            if (Destroyed || Map == null) return true;
            IntVec3 cell = ExactPosition.ToIntVec3();
            return cell.InBounds(Map) && CheckCellForCollision(cell);
        }
        public override void DrawAt(Vector3 drawLoc, bool flip = false) { }
    }

    public sealed class MapComponent_SDEffects : MapComponent
    {
        public MapComponent_SDEffects(Map map) : base(map) { }
        public override void MapComponentDraw()
        {
            Effects.DrawShips(map);
            if (SDService.Registry == null) return;
            foreach (CallRecord call in SDService.Registry.calls.Where(c => c.map == map)) Effects.DrawCall(call, map);
        }
        public override void MapComponentUpdate()
        {
            if (SDService.Registry == null) return;
            foreach (CallRecord call in SDService.Registry.calls.Where(c => c.map == map)) Effects.MaintainAudio(call, map);
            Effects.PruneAudio(SDService.Registry.calls);
        }
        public override void MapComponentOnGUI() => Effects.DrawBeaconLabels(map);
        public override void MapRemoved() { Effects.ResetAudio(); }
    }
}

