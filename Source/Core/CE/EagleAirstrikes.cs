using System;
using System.Collections.Generic;
using System.Linq;
using CombatExtended;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    public enum EagleAirstrikeShotState { Scheduled, InFlight, Impacted, Stopped, OutsideMap, Missing, Dispersed }

    // The physical ball's landed center and the committed throw direction own
    // this immutable manifest. Neither a definition edit nor pawn motion can
    // translate, rotate, reroll or replenish already purchased ordnance.
    public sealed class EagleAirstrikeState : IExposable
    {
        public int version = 2, firstReleaseTick = -1, approachStartTick = -1, flightTicks = EagleAirstrikes.FlightTicks;
        public float launchHeight = EagleAirstrikes.BaseLaunchHeight, gravityPerHeight = 5.6f;
        public float aircraftCellsPerTick = EagleAirstrikes.AircraftCellsPerTick, approachDistance;
        public Vector3 frozenCenter, throwHeading, flightHeading;
        public bool approachAudioIssued, releaseAudioIssued;
        public List<EagleAirstrikeShot> shots = new List<EagleAirstrikeShot>();
        public void ExposeData()
        {
            Scribe_Values.Look(ref version, "version", 1);
            Scribe_Values.Look(ref firstReleaseTick, "firstReleaseTick", -1);
            Scribe_Values.Look(ref approachStartTick, "approachStartTick", -1);
            Scribe_Values.Look(ref flightTicks, "flightTicks", EagleAirstrikes.FlightTicks);
            Scribe_Values.Look(ref launchHeight, "launchHeight", EagleAirstrikes.BaseLaunchHeight);
            Scribe_Values.Look(ref gravityPerHeight, "gravityPerHeight", 5.6f);
            Scribe_Values.Look(ref aircraftCellsPerTick, "aircraftCellsPerTick", EagleAirstrikes.AircraftCellsPerTick);
            Scribe_Values.Look(ref approachDistance, "approachDistance");
            Scribe_Values.Look(ref frozenCenter, "frozenCenter");
            Scribe_Values.Look(ref throwHeading, "throwHeading");
            Scribe_Values.Look(ref flightHeading, "flightHeading");
            Scribe_Values.Look(ref releaseAudioIssued, "releaseAudioIssued");
            Scribe_Values.Look(ref approachAudioIssued, "approachAudioIssued");
            Scribe_Collections.Look(ref shots, "shots", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && shots == null) shots = new List<EagleAirstrikeShot>();
        }
    }

    public sealed class EagleAirstrikeShot : IExposable
    {
        public int index, dueTick, launchTick = -1, terminalTick = -1, projectileId = -1;
        public Vector3 source, destination;
        public float initialHeight, initialSpeed;
        public Thing projectile;
        public EagleAirstrikeShotState state;
        public string result;
        public void ExposeData()
        {
            Scribe_Values.Look(ref index, "index"); Scribe_Values.Look(ref dueTick, "dueTick");
            Scribe_Values.Look(ref launchTick, "launchTick", -1); Scribe_Values.Look(ref terminalTick, "terminalTick", -1);
            Scribe_Values.Look(ref projectileId, "projectileId", -1);
            Scribe_Values.Look(ref source, "source"); Scribe_Values.Look(ref destination, "destination");
            Scribe_Values.Look(ref initialHeight, "initialHeight"); Scribe_Values.Look(ref initialSpeed, "initialSpeed");
            Scribe_References.Look(ref projectile, "projectile"); Scribe_Values.Look(ref state, "state");
            Scribe_Values.Look(ref result, "result");
        }
    }

    public static class EagleAirstrikes
    {
        // Authored RimWorld candidate, not measured HD2 bomb count, spread,
        // descent, damage or timing. 28 is first-to-last bomb-center distance.
        public const int ShotCount = 6, ReleaseIntervalTicks = 6, FlightTicks = 42;
        public const float CenterlineSpan = 28f, BlastRadius = 6f, BaseLaunchHeight = 38f;
        public const float AircraftCellsPerTick = CenterlineSpan / ((ShotCount - 1) * ReleaseIntervalTicks);
        public static readonly Vector2 BombSocketUV = new Vector2(.5f, .5f);
        const int EvidenceLimit = 4096;
        static readonly Vector3 SkyProjection = new Vector3(0, 0, 12f);

        public sealed class Observation
        {
            public string stage, result;
            public int call, contract, bombIndex, dueTick, actualTick, projectileId;
            public Vector3 source, destination, actualPosition;
        }
        static readonly List<Observation> evidence = new List<Observation>();
        public static IReadOnlyList<Observation> Events => evidence;
        public static void ResetEvidence() => evidence.Clear();
        public static bool IsAirstrike(StratagemKind kind) => kind == StratagemKind.Airstrike || kind == StratagemKind.EagleNapalm || kind == StratagemKind.EagleGas || kind == StratagemKind.EagleSmoke || kind == StratagemKind.RocketPods || kind == StratagemKind.ClusterBomb;
        public static int EmissionOffset(int index) => index * ReleaseIntervalTicks;
        // New passes cross the midpoint after the original42-tick bomb flight.
        // Missing-version saves retain the old release-centered aircraft route.
        public static int PassTick(CallRecord call)
            => call?.kind == StratagemKind.EagleGas ? (call.airstrike?.firstReleaseTick ?? call.startTick) + EagleGas.PassDelay
                : call?.kind == StratagemKind.RocketPods ? (call.airstrike?.firstReleaseTick ?? call.startTick) + EagleRockets.PassDelay
                : call?.kind == StratagemKind.ClusterBomb ? (call.airstrike?.firstReleaseTick ?? call.startTick) + EagleCluster.PassDelay
                : (call?.airstrike?.firstReleaseTick ?? call?.startTick ?? 0) + (ShotCount-1)*ReleaseIntervalTicks/2
                + (call?.airstrike?.version>=2 ? Math.Max(1,call.airstrike.flightTicks) : 0);

        public static Vector3 FlightDirection(Vector3 throwHeading)
        {
            Vector3 forward = throwHeading.Yto0().normalized;
            if (forward.sqrMagnitude < .5f) forward = Vector3.forward;
            return new Vector3(forward.z, 0, -forward.x);
        }
        public static Vector3[] PlannedCenters(IntVec3 target, Vector3 heading)
        {
            Vector3 center = target.ToVector3Shifted(), side = FlightDirection(heading);
            return Enumerable.Range(0, ShotCount).Select(n => center + side * (-CenterlineSpan * .5f + n * CenterlineSpan / (ShotCount - 1))).ToArray();
        }
        public static IEnumerable<IntVec3> PreviewCells(Map map, IntVec3 target, Vector3 heading)
        {
            if (map == null) yield break;
            HashSet<IntVec3> emitted = new HashSet<IntVec3>();
            foreach (Vector3 destination in PlannedCenters(target, heading))
            {
                IntVec3 center = destination.ToIntVec3();
                // Native bombs outside the map are skipped, not redirected.
                if (!center.InBounds(map)) continue;
                foreach (IntVec3 cell in GenRadial.RadialCellsAround(center, BlastRadius, true))
                    if (cell.InBounds(map) && emitted.Add(cell)) yield return cell;
            }
        }

        public static void Prepare(CallRecord call, Map map)
        {
            if (call == null || !IsAirstrike(call.kind) || call.airstrike != null || call.startTick < 0) return;
            Vector3 heading = call.heading.Yto0().normalized;
            if (heading.sqrMagnitude < .5f) heading = Vector3.forward;
            if (call.kind == StratagemKind.EagleGas) { EagleGas.Prepare(call, heading); return; }
            if (call.kind == StratagemKind.ClusterBomb) { EagleCluster.Prepare(call, heading); return; }
            if (call.kind == StratagemKind.RocketPods) { EagleRockets.Prepare(call, heading); return; }
            call.airstrike = new EagleAirstrikeState { firstReleaseTick = call.startTick,
                frozenCenter = call.beacon.ToVector3Shifted(), throwHeading = heading, flightHeading = FlightDirection(heading) };
            call.airstrike.approachStartTick = Effects.BeaconLandingTick(call);
            Vector3 firstPosition = call.airstrike.frozenCenter - call.airstrike.flightHeading * (CenterlineSpan * .5f);
            call.airstrike.approachDistance = BackwardEntryDistance(map, firstPosition, call.airstrike.flightHeading);
            Vector3[] destinations = PlannedCenters(call.beacon, heading);
            for (int n = 0; n < ShotCount; n++)
            {
                var shot = new EagleAirstrikeShot { index = n, dueTick = call.startTick + EmissionOffset(n), destination = destinations[n] };
                // An intermediate save with a consumed cursor cannot replay it
                // merely because its development manifest was absent.
                if (n < call.emissionCursor)
                { shot.state = EagleAirstrikeShotState.Missing; shot.terminalTick = SDService.Tick; shot.result = "prior_cursor_without_manifest"; }
                call.airstrike.shots.Add(shot);
            }
        }

        public static Vector3 AircraftDirection(CallRecord call)
            => call?.airstrike != null ? call.airstrike.flightHeading : FlightDirection(call?.heading ?? Vector3.forward);
        public static Vector3 AircraftPosition(CallRecord call, int tick)
        {
            EagleAirstrikeState plan = call.airstrike;
            Vector3 center = plan?.frozenCenter ?? call.beacon.ToVector3Shifted();
            int first = plan?.firstReleaseTick ?? call.startTick;
            float speed = plan?.aircraftCellsPerTick ?? AircraftCellsPerTick;
            float along = -CenterlineSpan * .5f + (tick - first) * speed;
            if (call.kind == StratagemKind.RocketPods || call.kind == StratagemKind.ClusterBomb || call.kind == StratagemKind.EagleGas) along = (tick - PassTick(call)) * speed;
            else if (plan != null && plan.version >= 2) along -= Math.Max(1,plan.flightTicks)*speed;
            else if (plan != null && tick < first && plan.approachStartTick >= 0)
            {
                float progress = Mathf.Clamp01((tick - plan.approachStartTick) / (float)Math.Max(1, first - plan.approachStartTick));
                along = -CenterlineSpan * .5f - plan.approachDistance * (1f - progress);
            }
            return (center + AircraftDirection(call) * along + SkyProjection)
                .WithY(Effects.SignalDrawAltitude);
        }
        static float BackwardEntryDistance(Map map, Vector3 firstPosition, Vector3 direction)
        {
            if (map == null) return 128f;
            const float margin = 8f;
            float distance = float.PositiveInfinity;
            if (direction.x > .0001f) distance = Mathf.Min(distance, (firstPosition.x + margin) / direction.x);
            else if (direction.x < -.0001f) distance = Mathf.Min(distance, (map.Size.x + margin - firstPosition.x) / -direction.x);
            if (direction.z > .0001f) distance = Mathf.Min(distance, (firstPosition.z + margin) / direction.z);
            else if (direction.z < -.0001f) distance = Mathf.Min(distance, (map.Size.z + margin - firstPosition.z) / -direction.z);
            return float.IsInfinity(distance) ? 128f : Mathf.Max(0, distance) + margin;
        }
        public static Vector3 AircraftGroundPosition(CallRecord call, int tick)
            => (AircraftPosition(call, tick) - SkyProjection).WithY(0);
        public static Vector3 ReleasePosition(CallRecord call, int tick)
        {
            Quaternion facing = Quaternion.AngleAxis(AircraftDirection(call).AngleFlat(), Vector3.up);
            return AircraftPosition(call, tick) + facing * new Vector3((BombSocketUV.x - .5f) * Effects.EagleSpriteSize,
                .001f, (.5f - BombSocketUV.y) * Effects.EagleSpriteSize);
        }
        public static bool AircraftInFlight(CallRecord call, Map map)
        {
            if (call == null || !IsAirstrike(call.kind) || map == null || call.startTick < 0
                || call.phase == CallPhase.Cancelled || call.phase == CallPhase.Flight
                || SDService.Tick < Effects.BeaconLandingTick(call)) return false;
            Vector3 position = AircraftPosition(call, SDService.Tick), direction = AircraftDirection(call);
            const float margin = 8f;
            if (direction.x > .0001f && position.x > map.Size.x + margin || direction.x < -.0001f && position.x < -margin) return false;
            if (direction.z > .0001f && position.z > map.Size.z + margin || direction.z < -.0001f && position.z < -margin) return false;
            return true;
        }

        public static void Tick(CallRecord call, Map map)
        {
            Prepare(call, map);
            EagleAirstrikeState plan = call.airstrike;
            if (plan == null || map == null) return;
            TryApproachAudio(call, map);
            Reconcile(call, map);
            while (call.emissionCursor < plan.shots.Count)
            {
                EagleAirstrikeShot shot = plan.shots[call.emissionCursor];
                if (SDService.Tick < shot.dueTick) break;
                // Persist the cursor before handing custody to native CE/audio.
                // This intentionally does not consult the expired contract.
                call.emissionCursor++;
                if (shot.state != EagleAirstrikeShotState.Scheduled) continue;
                shot.source = ReleasePosition(call, SDService.Tick);
                if (call.kind == StratagemKind.RocketPods) EagleRockets.Aim(call, shot);
                if (call.kind != StratagemKind.Airstrike ? !shot.destination.InBounds(map) : !shot.destination.ToIntVec3().InBounds(map))
                {
                    shot.state = EagleAirstrikeShotState.OutsideMap; shot.terminalTick = SDService.Tick;
                    shot.result = "bomb_center_outside_map"; Record("skipped", call, shot, shot.destination); continue;
                }
                if (plan.version>=2 && SDService.Tick>=shot.dueTick+Math.Max(1,plan.flightTicks))
                {
                    shot.state=EagleAirstrikeShotState.Stopped;shot.terminalTick=SDService.Tick;
                    shot.result="ballistic_release_window_missed";Record("skipped",call,shot,shot.destination);continue;
                }
                shot.launchTick = SDService.Tick; shot.state = EagleAirstrikeShotState.InFlight;
                try
                {
                    SDAirstrikeBomb bomb = Launch(call, shot.index, shot.destination, map, true, shot);
                    shot.projectile = bomb; shot.projectileId = bomb.thingIDNumber;
                    Record("emission", call, shot, bomb.ExactPosition);
                    if (call.kind == StratagemKind.RocketPods)
                    {
                        try { EagleRockets.Report(call, shot, map); }
                        catch (Exception e) { Log.Error("[SuperDestroyer] Rocket launch audio failed: " + e); }
                    }
                    else if (!plan.releaseAudioIssued)
                    {
                        plan.releaseAudioIssued = true;
                        try { EagleAirstrikeAudio.Release(call, map, shot.source); }
                        catch (Exception error) { Log.Error("[SuperDestroyer] Airstrike release audio failed: " + error); }
                    }
                }
                catch (Exception error)
                {
                    shot.state = EagleAirstrikeShotState.Stopped; shot.terminalTick = SDService.Tick;
                    if (shot.projectile != null && !shot.projectile.Destroyed) shot.projectile.Destroy();
                    shot.result = "native_launch_failed"; shot.projectile = null; Record("terminal", call, shot, shot.destination);
                    Log.Error("[SuperDestroyer] Airstrike bomb launch failed for call " + call.id + ", bomb " + shot.index + ": " + error);
                }
            }
        }
        public static void TickPending(CallRecord call, Map map)
        {
            Prepare(call, map);
            if (call?.airstrike != null && map != null) TryApproachAudio(call, map);
        }
        public static bool AircraftIngressEligible(CallRecord call, Map map, int tick)
        {
            if (call == null || map == null || call.startTick < 0 || call.phase == CallPhase.Cancelled || call.phase == CallPhase.Flight
                || tick < Effects.BeaconLandingTick(call)) return false;
            // Projection is a map-camera height offset, not an aircraft outside
            // the playable world. North-edge horizontal passes still have an
            // ingress even while their drawn hull sits above the map border.
            Vector3 ground = AircraftGroundPosition(call, tick);
            const float margin = 8f;
            return ground.x >= -margin && ground.z >= -margin && ground.x <= map.Size.x + margin && ground.z <= map.Size.z + margin;
        }
        static void TryApproachAudio(CallRecord call, Map map)
        {
            if (call.airstrike.approachAudioIssued || !AircraftInFlight(call, map) || !AircraftIngressEligible(call, map, SDService.Tick)) return;
            Vector3 source = AircraftPosition(call, SDService.Tick);
            call.airstrike.approachAudioIssued = true;
            try { EagleAirstrikeAudio.Approach(call, map, source); }
            catch (Exception error) { Log.Error("[SuperDestroyer] Airstrike approach audio failed: " + error); }
        }

        public static SDAirstrikeBomb LaunchForAcceptance(CallRecord call, int index, Vector3 destination, Map map)
        {
            if (call == null || map == null || !destination.ToIntVec3().InBounds(map)) return null;
            // A split requires a real saved slot and a release cursor.
            if (call.kind == StratagemKind.ClusterBomb) return null;
            return Launch(call, index, destination, map, false, null);
        }
        static SDAirstrikeBomb Launch(CallRecord call, int index, Vector3 destination, Map map, bool scheduled, EagleAirstrikeShot shot)
        {
            EagleAirstrikeState plan = call.airstrike;
            bool cluster = call.kind == StratagemKind.ClusterBomb;
            Vector3 fuse = cluster ? EagleCluster.FuseGround(plan, destination) : destination;
            float height = Mathf.Max(plan?.launchHeight ?? BaseLaunchHeight, Effects.SkyHeight(map));
            int flight = Math.Max(1, plan?.flightTicks ?? FlightTicks);
            // A delayed v2 emission keeps its original arrival and momentum;
            // the caller consumes already missed windows before native custody.
            if(plan?.version>=2 && shot!=null)flight=Math.Max(1,shot.dueTick+flight-SDService.Tick);
            float gravity = plan?.gravityPerHeight ?? 5.6f;
            // Installed CE's semi-implicit vertical acceleration is g/3600.
            // Aim just beyond the ground or fuse on the scheduled tick to
            // avoid rounding into a spurious additional tick of flight.
            float speed = Mathf.Max(1f, (height - (cluster ? AirburstStrike.FuseHeight : 0f) + .01f - gravity * flight * (flight + 1f) / 7200f) * 60f / flight);
            var bomb = (SDAirstrikeBomb)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(
                cluster ? EagleCluster.CarrierDef :
                call.kind == StratagemKind.RocketPods ? EagleRockets.ProjectileDef :
                call.kind == StratagemKind.EagleNapalm ? MapComponent_SDNapalm.Bomb :
                call.kind == StratagemKind.EagleGas ? EagleGas.Canister :
                call.kind == StratagemKind.EagleSmoke ? SmokeStrike.EagleDef : "SD_AirstrikeBomb"));
            bomb.shotIndex = index; bomb.contractId = call.contractId; bomb.scheduled = scheduled;
            if (shot != null) { shot.projectile = bomb; shot.projectileId = bomb.thingIDNumber; }
            Vector3 source = shot?.source ?? ReleasePosition(call, SDService.Tick);
            bomb.Visual = new SDProjectileVisual { callId = call.id, source = source, destination = destination, initialHeight = height };
            if(plan?.version>=2)bomb.ballistics=EagleBombBallistics.Create(SDService.Tick,flight,plan.aircraftCellsPerTick,
                plan.flightHeading,fuse,source);
            if (shot != null) { shot.initialHeight = height; shot.initialSpeed = speed; }
            IntVec3 landing = cluster ? EagleCluster.Column(plan, destination, map) : destination.ToIntVec3();
            GenSpawn.Spawn(bomb, landing, map);
            bomb.canTargetSelf = true; bomb.minCollisionDistance = 0; bomb.logMisses = false;
            // Keep the tiny CE horizontal component inside the selected border cell.
            Vector3 column = call.kind != StratagemKind.Airstrike ? landing.ToVector3Shifted() : destination;
            bomb.Launch(call.owner ?? (Thing)bomb, new Vector2(column.x, column.z), -Mathf.PI * .4999f, 0, height, speed, null);
            bomb.GravityPerHeight = gravity;
            Effects.NativeProjectiles++;
            return bomb;
        }

        static void Reconcile(CallRecord call, Map map)
        {
            List<SDAirstrikeBomb> live = null;
            foreach (EagleAirstrikeShot shot in call.airstrike.shots)
            {
                if (shot.state != EagleAirstrikeShotState.InFlight) continue;
                SDAirstrikeBomb projectile = shot.projectile as SDAirstrikeBomb;
                if (projectile == null || projectile.Destroyed || !projectile.Spawned)
                    projectile = (live ??= map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<SDAirstrikeBomb>()
                        .Where(p => !p.Destroyed && p.scheduled && p.Visual?.callId == call.id).ToList())
                        .FirstOrDefault(p => p.thingIDNumber == shot.projectileId && p.shotIndex == shot.index);
                if (projectile != null && !projectile.Destroyed && projectile.Spawned)
                {
                    shot.projectile = projectile;
                    if (projectile.Rocket) MapComponent_SDRocketEffects.AirTrail(projectile);
                    continue;
                }
                shot.state = EagleAirstrikeShotState.Missing; shot.terminalTick = SDService.Tick;
                shot.result = "native_projectile_missing"; shot.projectile = null; Record("terminal", call, shot, shot.destination);
            }
        }
        public static bool DeliveryComplete(CallRecord call)
        {
            if (call?.airstrike == null || call.emissionCursor < call.airstrike.shots.Count) return false;
            if (call.airstrike.shots.Any(s => s.state == EagleAirstrikeShotState.Scheduled || s.state == EagleAirstrikeShotState.InFlight)) return false;
            return !Effects.HasLiveProjectiles(call, call.map);
        }
        public static bool HasLivePayloadForContract(int contractId) => HasLivePayloadForContract(contractId, false);
        internal static bool HasLivePayloadForContract(int contractId, bool hiredOnly)
        {
            GameComponent_SD registry = SDService.Registry;
            if (registry == null) return false;
            foreach (CallRecord call in registry.calls.Where(c => c.contractId == contractId && (!hiredOnly || c.fleetOrderId == 0) && IsAirstrike(c.kind) && c.phase != CallPhase.Cancelled))
            {
                if (call.phase == CallPhase.Flight || call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect
                    || AircraftInFlight(call, call.map) || Effects.HasLiveProjectiles(call, call.map)) return true;
            }
            // An actual native owner remains authoritative even if another mod
            // pruned the corresponding presentation record.
            return Find.Maps.Any(m => m.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<SDAirstrikeBomb>()
                .Any(p => !p.Destroyed && p.contractId == contractId
                    && (!hiredOnly || !(registry.GetCall(p.Visual?.callId ?? -1)?.fleetOrderId > 0))));
        }
        internal static void Terminal(SDAirstrikeBomb projectile, bool impacted, string reason)
        {
            if (!projectile.scheduled || projectile.Visual == null) return;
            CallRecord call = SDService.Registry?.GetCall(projectile.Visual.callId);
            EagleAirstrikeShot shot = call?.airstrike?.shots.FirstOrDefault(s => s.index == projectile.shotIndex && s.projectileId == projectile.thingIDNumber);
            if (shot == null || shot.state != EagleAirstrikeShotState.InFlight) return;
            shot.state = impacted ? EagleAirstrikeShotState.Impacted : EagleAirstrikeShotState.Stopped;
            shot.terminalTick = SDService.Tick; shot.result = reason; shot.projectile = null;
            Record(impacted ? "impact" : "terminal", call, shot, projectile.ExactPosition);
        }
        static void Record(string stage, CallRecord call, EagleAirstrikeShot shot, Vector3 actualPosition)
        {
            if (evidence.Count >= EvidenceLimit) evidence.RemoveRange(0, EvidenceLimit / 4);
            evidence.Add(new Observation { stage = stage, call = call.id, contract = call.contractId, bombIndex = shot.index,
                dueTick = shot.dueTick, actualTick = SDService.Tick, projectileId = shot.projectileId,
                source = shot.source, destination = shot.destination, actualPosition = actualPosition, result = shot.result });
        }
    }

    public sealed class SDAirstrikeBomb : ProjectileCE_Explosive, ISDOrbitalVisual
    {
        SDProjectileVisual visual;
        public int shotIndex, contractId;
        public EagleBombBallistics ballistics;
        public bool scheduled;
        bool impactEntered;
        bool Canister => def.defName == SmokeStrike.EagleDef || def.defName == EagleGas.Canister;
        bool Cluster => def.defName == EagleCluster.CarrierDef;

        void Disperse()
        {
            if (impactEntered || Destroyed || Map == null) return;
            impactEntered = true;
            try { EagleCluster.Open(this); }
            finally { if (!Destroyed) Destroy(); }
        }

        internal bool Rocket => def.defName == EagleRockets.ProjectileDef;
        void Vent()
        {
            impactEntered = true;
            if (def.defName == EagleGas.Canister) EagleGas.Vent(this);
            else SmokeStrike.Vent(this);
        }
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        // Bomb pressure/AP are the fixed explosive candidate, independent of
        // the authored descent speed; there is no added direct kinetic packet.
        public override float DamageAmount { get => base.DamageAmount / Mathf.Max(.0001f, RemainingKineticEnergyPct); set => base.DamageAmount = value; }
        public override float PenetrationAmount => base.PenetrationAmount / Mathf.Max(.0001f, RemainingKineticEnergyPct);
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Deep.Look(ref visual, "sdOrbitalVisual");
            Scribe_Deep.Look(ref ballistics,"sdAirstrikeBallistics");
            Scribe_Values.Look(ref shotIndex, "sdAirstrikeShotIndex"); Scribe_Values.Look(ref contractId, "sdAirstrikeContractId");
            Scribe_Values.Look(ref scheduled, "sdAirstrikeScheduled"); Scribe_Values.Look(ref impactEntered, "sdAirstrikeImpactEntered");
            Scribe_Values.Look(ref GravityPerHeight, "sdAirstrikeGravityPerHeight", 5.6f);
            Scribe_Values.Look(ref GravityPerWidth, "sdAirstrikeGravityPerWidth", 1.96f);
        }
        public override void Launch(Thing launcher, Vector2 origin, float shotAngle, float shotRotation,
            float shotHeight = 0, float shotSpeed = -1, Thing equipment = null, float distance = -1)
        {
            base.Launch(launcher, origin, shotAngle, shotRotation, shotHeight, shotSpeed, equipment, distance);
            ignoreRoof = false;
        }
        public override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (visual == null) { base.DrawAt(drawLoc, flip); return; }
            if (Rocket) { EagleRockets.Draw(this, ballistics); return; }
            if (Cluster && ballistics != null) { EagleCluster.Draw(ballistics, Map); return; }
            Vector3 head = ballistics!=null?ballistics.PositionAt(SDService.Tick):visual.Position(this);
            Vector3 aft = ballistics!=null?ballistics.AftAt(SDService.Tick):(visual.source - visual.destination).Yto0().normalized;
            if (aft.sqrMagnitude < .5f) aft = Vector3.forward;
            EagleBombPresentation.Draw(head, aft, Map, Canister, gas: def.defName == EagleGas.Canister, napalm: def.defName == MapComponent_SDNapalm.Bomb);
        }
        protected override bool CheckForCollisionBetween()
        {
            // Native CE first owns overhead/interceptor classification; then
            // its normal per-cell trace owns actual entity and roof contacts.
            if (base.CheckForCollisionBetween()) return true;
            if (Destroyed || Map == null) return true;
            if (Cluster)
            {
                if (ExactPosition.y > AirburstStrike.FuseHeight) return false;
                if (!CombatExtended.Compatibility.BlockerRegistry.ImpactSomethingCallback(this, launcher)) Disperse();
                return true;
            }
            // Let native overhead ImpactSomething handle CE blockers and
            // ordinary roof collapse before the kinetic hit and pressure wave.
            if (Rocket || def.defName == MapComponent_SDNapalm.Bomb) return false;
            if (Canister)
            {
                // Shields have already run. Vent at the normal arrival tick,
                // before the native overhead path can collapse a thin roof.
                if (!ShouldCollideWithSomething) return false;
                if (CombatExtended.Compatibility.BlockerRegistry.ImpactSomethingCallback(this, launcher)) return true;
                Vent();
                return true;
            }
            IntVec3 cell = ExactPosition.ToIntVec3();
            return cell.InBounds(Map) && CheckCellForCollision(cell);
        }
        public override void Impact(Thing hitThing)
        {
            if (impactEntered || Destroyed || Map == null) return;
            // Canister vents and cluster splits happen above the contact path.
            if (Canister || Cluster) { Effects.ShieldOrRoofStops++; Destroy(); return; }
            IntVec3 cell = ExactPosition.ToIntVec3();
            if (!cell.InBounds(Map)) { Destroy(); return; }
            if (ExactPosition.y > CollisionVertical.WallCollisionHeight + .1f
                && (hitThing == null || hitThing.TryGetComp<CompProjectileInterceptor>() != null))
            { Effects.ShieldOrRoofStops++; Destroy(); return; }
            if (cell.GetRoof(Map)?.isThickRoof == true)
            {
                def.projectile.soundHitThickRoof?.PlayOneShot(new TargetInfo(cell, Map));
                Effects.ShieldOrRoofStops++; Destroy(); return;
            }
            impactEntered = true; Effects.NativeImpacts++;
            EagleAirstrikes.Terminal(this, true, "native_ce_impact");
            var blast = new MapComponent_SDEagleBlast.AirstrikeImpact(this, CE_ThingDefOf.ExplosionCE);
            var source = launcher;
            if (Rocket)
            {
                Effects.RecordPresentationContact(visual?.callId ?? -1);
                EagleRockets.Contact(this, cell, launcher);
                base.Impact(null);
            }
            else using (StratagemImpactAudio.EnterImpact(this)) base.Impact(hitThing);
            if (def.defName == MapComponent_SDNapalm.Bomb) Effects.RecordPresentationContact(visual?.callId ?? -1);
            blast.Finish(source);
        }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (!impactEntered) EagleAirstrikes.Terminal(this, false, "native_destroyed_without_impact");
            base.Destroy(mode);
        }
    }
}
