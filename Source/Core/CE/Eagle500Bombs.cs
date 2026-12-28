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
    public enum Eagle500Phase { Scheduled, InFlight, Fusing, Detonated, Stopped, OutsideMap, Missing }

    public sealed class Eagle500State : IExposable
    {
        public int version = 2, firstReleaseTick = -1, approachStartTick = -1, flightTicks = Eagle500Bombs.FlightTicks,
            fuseTicks = Eagle500Bombs.FuseTicks, launchTick = -1, contactTick = -1, detonationTick = -1, terminalTick = -1,
            projectileId = -1, explosionId = -1;
        public float launchHeight = Eagle500Bombs.BaseLaunchHeight, gravityPerHeight = 5.6f,
            aircraftCellsPerTick = Eagle500Bombs.AircraftCellsPerTick, approachDistance;
        public Vector3 frozenCenter, throwHeading, flightHeading, releaseSource, contactPosition;
        public bool approachAudioIssued, releaseAudioIssued, contactAudioIssued, detonationCommitted;
        public Eagle500Phase phase;
        public string result;
        public Thing projectile, explosion;
        public void ExposeData()
        {
            Scribe_Values.Look(ref version, "version", 1);
            Scribe_Values.Look(ref firstReleaseTick, "firstReleaseTick", -1); Scribe_Values.Look(ref approachStartTick, "approachStartTick", -1);
            Scribe_Values.Look(ref flightTicks, "flightTicks", Eagle500Bombs.FlightTicks); Scribe_Values.Look(ref fuseTicks, "fuseTicks", Eagle500Bombs.FuseTicks);
            Scribe_Values.Look(ref launchTick, "launchTick", -1); Scribe_Values.Look(ref contactTick, "contactTick", -1);
            Scribe_Values.Look(ref detonationTick, "detonationTick", -1); Scribe_Values.Look(ref terminalTick, "terminalTick", -1);
            Scribe_Values.Look(ref projectileId, "projectileId", -1); Scribe_Values.Look(ref explosionId, "explosionId", -1);
            Scribe_Values.Look(ref launchHeight, "launchHeight", Eagle500Bombs.BaseLaunchHeight); Scribe_Values.Look(ref gravityPerHeight, "gravityPerHeight", 5.6f);
            Scribe_Values.Look(ref aircraftCellsPerTick, "aircraftCellsPerTick", Eagle500Bombs.AircraftCellsPerTick); Scribe_Values.Look(ref approachDistance, "approachDistance");
            Scribe_Values.Look(ref frozenCenter, "frozenCenter"); Scribe_Values.Look(ref throwHeading, "throwHeading");
            Scribe_Values.Look(ref flightHeading, "flightHeading"); Scribe_Values.Look(ref releaseSource, "releaseSource");
            Scribe_Values.Look(ref contactPosition, "contactPosition"); Scribe_Values.Look(ref phase, "phase"); Scribe_Values.Look(ref result, "result");
            Scribe_Values.Look(ref approachAudioIssued, "approachAudioIssued"); Scribe_Values.Look(ref releaseAudioIssued, "releaseAudioIssued");
            Scribe_Values.Look(ref contactAudioIssued, "contactAudioIssued"); Scribe_Values.Look(ref detonationCommitted, "detonationCommitted");
            Scribe_References.Look(ref projectile, "projectile"); Scribe_References.Look(ref explosion, "explosion");
        }
    }

    public static class Eagle500Bombs
    {
        // Descent is an audio-coherent RimWorld conversion, not HD2 physics.
        // Fuse maps current native ProjectileInfo's0.8s delay to60Hz ticks.
        public const int FlightTicks = 120, FuseTicks = 48;
        public const float BaseLaunchHeight = 38f, BlastRadius = 12f, AircraftCellsPerTick = 28f / 30f;
        public const string ProjectileDef = "SD_Eagle500Bomb";
        internal static readonly Vector3 SkyProjection = new Vector3(0, 0, 12f);
        public sealed class Observation
        {
            public int call, contract, tick, projectile, explosion, deadline;
            public string stage, result;
            public Vector3 source, position;
        }
        static readonly List<Observation> evidence = new List<Observation>();
        public static IReadOnlyList<Observation> Events => evidence;
        public static void ResetEvidence() { evidence.Clear(); Eagle500Audio.Reset(); }
        public static bool IsBomb500(StratagemKind kind) => kind == StratagemKind.Bomb500;
        public static IEnumerable<IntVec3> PreviewCells(Map map, IntVec3 target, Vector3 heading)
            => map == null ? Enumerable.Empty<IntVec3>() : GenRadial.RadialCellsAround(target, BlastRadius, true).Where(c => c.InBounds(map));
        public static void Prepare(CallRecord call, Map map)
        {
            if (call == null || !IsBomb500(call.kind) || call.bomb500 != null || call.startTick < 0) return;
            Vector3 heading = call.heading.Yto0().normalized; if (heading.sqrMagnitude < .5f) heading = Vector3.forward;
            var plan = new Eagle500State { frozenCenter = call.beacon.ToVector3Shifted(), throwHeading = heading,
                flightHeading = heading, firstReleaseTick = call.startTick, approachStartTick = Effects.BeaconLandingTick(call) };
            plan.approachDistance = EntryDistance(map, plan.frozenCenter, heading);
            if (call.emissionCursor > 0) { plan.phase = Eagle500Phase.Missing; plan.terminalTick = SDService.Tick; plan.result = "prior_cursor_without_manifest"; }
            call.bomb500 = plan;
        }
        static float EntryDistance(Map map, Vector3 center, Vector3 heading)
        {
            if (map == null) return 128f;
            float distance = float.PositiveInfinity; const float margin = 8f;
            if (heading.x > .0001f) distance = Mathf.Min(distance, (center.x + margin) / heading.x);
            else if (heading.x < -.0001f) distance = Mathf.Min(distance, (map.Size.x + margin - center.x) / -heading.x);
            if (heading.z > .0001f) distance = Mathf.Min(distance, (center.z + margin) / heading.z);
            else if (heading.z < -.0001f) distance = Mathf.Min(distance, (map.Size.z + margin - center.z) / -heading.z);
            return float.IsInfinity(distance) ? 128f : Mathf.Max(0, distance) + margin;
        }
        public static Vector3 AircraftDirection(CallRecord call)
        {
            Vector3 heading = call?.bomb500?.flightHeading ?? call?.heading ?? Vector3.forward;
            heading = heading.Yto0().normalized; return heading.sqrMagnitude < .5f ? Vector3.forward : heading;
        }
        public static Vector3 AircraftGroundPosition(CallRecord call, int tick)
        {
            Eagle500State plan = call.bomb500; int first = plan?.firstReleaseTick ?? call.startTick;
            float along = (tick - first) * (plan?.aircraftCellsPerTick ?? AircraftCellsPerTick);
            if (plan != null && plan.version >= 2)
                along -= Math.Max(1, plan.flightTicks) * plan.aircraftCellsPerTick;
            else if (plan != null && tick < first && plan.approachStartTick >= 0)
            {
                float progress = Mathf.Clamp01((tick - plan.approachStartTick) / (float)Math.Max(1, first - plan.approachStartTick));
                along = -plan.approachDistance * (1f - progress);
            }
            return ((plan?.frozenCenter ?? call.beacon.ToVector3Shifted()) + AircraftDirection(call) * along).WithY(0);
        }
        public static Vector3 AircraftPosition(CallRecord call, int tick)
            => (AircraftGroundPosition(call, tick) + SkyProjection).WithY(Effects.SignalDrawAltitude);
        public static int PassTick(CallRecord call)
            => (call.bomb500?.firstReleaseTick ?? call.startTick)
                + (call.bomb500?.version >= 2 ? Math.Max(1, call.bomb500.flightTicks) : 0);
        public static Vector3 ReleasePosition(CallRecord call, int tick) => AircraftPosition(call, tick) + Vector3.up * .001f;
        public static bool AircraftInFlight(CallRecord call, Map map)
        {
            if (call == null || !IsBomb500(call.kind) || map == null || call.startTick < 0 || call.phase == CallPhase.Cancelled
                || call.phase == CallPhase.Flight || SDService.Tick < Effects.BeaconLandingTick(call)) return false;
            Vector3 p = AircraftGroundPosition(call, SDService.Tick), d = AircraftDirection(call); const float m = 8f;
            return !(d.x > .0001f && p.x > map.Size.x + m || d.x < -.0001f && p.x < -m || d.z > .0001f && p.z > map.Size.z + m || d.z < -.0001f && p.z < -m);
        }
        public static bool AircraftIngressEligible(CallRecord call, Map map, int tick)
        {
            if (call == null || map == null || call.startTick < 0 || call.phase == CallPhase.Cancelled || call.phase == CallPhase.Flight
                || tick < Effects.BeaconLandingTick(call)) return false;
            Vector3 p = AircraftGroundPosition(call, tick); const float m = 8f;
            return p.x >= -m && p.z >= -m && p.x <= map.Size.x + m && p.z <= map.Size.z + m;
        }
        public static void TickPending(CallRecord call, Map map)
        {
            Prepare(call, map); var plan = call?.bomb500;
            if (plan == null || map == null || plan.approachAudioIssued || !AircraftInFlight(call, map)
                || !AircraftIngressEligible(call, map, SDService.Tick)) return;
            plan.approachAudioIssued = true;
            try { Eagle500Audio.Approach(call, map, AircraftPosition(call, SDService.Tick)); }
            catch (Exception error) { Log.Error("[SuperDestroyer]500kg approach audio failed: " + error); }
        }
        public static void Tick(CallRecord call, Map map)
        {
            TickPending(call, map); Eagle500State plan = call?.bomb500;
            if (plan == null || map == null) return;
            Reconcile(call, map);
            if (call.emissionCursor >= 1 || SDService.Tick < plan.firstReleaseTick) return;
            call.emissionCursor = 1; // Commit custody before entering CE or audio.
            if (plan.phase != Eagle500Phase.Scheduled) return;
            if (!plan.frozenCenter.ToIntVec3().InBounds(map))
            { plan.phase = Eagle500Phase.OutsideMap; plan.terminalTick = SDService.Tick; plan.result = "bomb_center_outside_map"; Record("skipped", call, plan.frozenCenter); return; }
            if (plan.version >= 2 && SDService.Tick >= PassTick(call))
            { plan.phase = Eagle500Phase.Stopped; plan.terminalTick = SDService.Tick; plan.result = "ballistic_release_window_missed"; Record("skipped", call, plan.frozenCenter); return; }
            plan.launchTick = SDService.Tick; plan.releaseSource = ReleasePosition(call, SDService.Tick); plan.phase = Eagle500Phase.InFlight;
            try
            {
                SDEagle500Bomb bomb = Launch(call, map, true); plan.projectile = bomb; plan.projectileId = bomb.thingIDNumber;
                Record("release", call, bomb.ExactPosition);
            }
            catch (Exception error)
            {
                plan.phase = Eagle500Phase.Stopped; plan.terminalTick = SDService.Tick; plan.result = "native_launch_failed";
                if (plan.projectile != null && !plan.projectile.Destroyed) plan.projectile.Destroy(); plan.projectile = null;
                Record("terminal", call, plan.frozenCenter); Log.Error("[SuperDestroyer]500kg launch failed after committed cursor: " + error);
            }
            if (plan.phase == Eagle500Phase.InFlight && !plan.releaseAudioIssued)
            {
                plan.releaseAudioIssued = true;
                try { Eagle500Audio.Release(call, map, plan.releaseSource); }
                catch (Exception error) { Log.Error("[SuperDestroyer]500kg release audio failed: " + error); }
            }
        }
        public static SDEagle500Bomb LaunchForAcceptance(CallRecord call, Map map)
        { Prepare(call, map); return call?.bomb500 != null && call.bomb500.frozenCenter.ToIntVec3().InBounds(map) ? Launch(call, map, false) : null; }
        static SDEagle500Bomb Launch(CallRecord call, Map map, bool scheduled)
        {
            Eagle500State plan = call.bomb500; float height = Mathf.Max(plan.launchHeight, Effects.SkyHeight(map));
            // An overdue scheduler may still release before the saved pass.
            // Shorten only this flight, retaining source, target and momentum;
            // never move an already visible aircraft backwards to catch up.
            int flight = plan.version >= 2 ? Math.Max(1, PassTick(call) - SDService.Tick) : Math.Max(1, plan.flightTicks);
            float gravity = plan.gravityPerHeight;
            float speed = Mathf.Max(1f, (height + .01f - gravity * flight * (flight + 1f) / 7200f) * 60f / flight);
            var bomb = (SDEagle500Bomb)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(ProjectileDef));
            bomb.contractId = call.contractId; bomb.scheduled = scheduled; bomb.fuseTicks = Math.Max(1, plan.fuseTicks);
            bomb.Visual = new SDProjectileVisual { callId = call.id, source = scheduled ? plan.releaseSource : ReleasePosition(call, SDService.Tick), destination = plan.frozenCenter, initialHeight = height };
            if (plan.version >= 2) bomb.ballistics = EagleBombBallistics.Create(SDService.Tick, flight,
                plan.aircraftCellsPerTick, AircraftDirection(call), plan.frozenCenter, bomb.Visual.source);
            if (scheduled) { plan.projectile = bomb; plan.projectileId = bomb.thingIDNumber; }
            GenSpawn.Spawn(bomb, plan.frozenCenter.ToIntVec3(), map);
            bomb.canTargetSelf = true; bomb.minCollisionDistance = 0; bomb.logMisses = false;
            bomb.Launch(call.owner ?? (Thing)bomb, new Vector2(plan.frozenCenter.x, plan.frozenCenter.z), -Mathf.PI * .4999f, 0, height, speed, null);
            bomb.GravityPerHeight = gravity; Effects.NativeProjectiles++; return bomb;
        }
        static void Reconcile(CallRecord call, Map map)
        {
            Eagle500State plan = call.bomb500;
            if (plan.phase != Eagle500Phase.InFlight && plan.phase != Eagle500Phase.Fusing) return;
            var bomb = plan.projectile as SDEagle500Bomb;
            if (bomb == null || bomb.Destroyed || !bomb.Spawned)
                bomb = map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<SDEagle500Bomb>()
                    .FirstOrDefault(p => p.scheduled && !p.Destroyed && p.thingIDNumber == plan.projectileId && p.Visual?.callId == call.id);
            if (bomb != null && bomb.Spawned && !bomb.Destroyed) { plan.projectile = bomb; return; }
            plan.phase = Eagle500Phase.Missing; plan.terminalTick = SDService.Tick; plan.result = "native_projectile_missing"; plan.projectile = null;
            Record("terminal", call, plan.contactTick >= 0 ? plan.contactPosition : plan.frozenCenter);
        }
        public static bool DeliveryComplete(CallRecord call)
        {
            Eagle500State p = call?.bomb500;
            return p != null && call.emissionCursor >= 1 && p.phase != Eagle500Phase.Scheduled && p.phase != Eagle500Phase.InFlight
                && p.phase != Eagle500Phase.Fusing && !Effects.HasLiveProjectiles(call, call.map)
                && (p.explosion == null || p.explosion.Destroyed || !p.explosion.Spawned);
        }
        public static bool HasLivePayloadForContract(int contractId) => HasLivePayloadForContract(contractId, false);
        internal static bool HasLivePayloadForContract(int contractId, bool hiredOnly)
        {
            var registry = SDService.Registry; if (registry == null) return false;
            if (registry.calls.Any(c => c.contractId == contractId && (!hiredOnly || c.fleetOrderId == 0) && IsBomb500(c.kind) && c.phase != CallPhase.Cancelled
                && (c.phase == CallPhase.Flight || c.phase == CallPhase.Beacon || c.phase == CallPhase.Effect || AircraftInFlight(c, c.map)
                    || Effects.HasLiveProjectiles(c, c.map) || c.bomb500?.explosion != null && !c.bomb500.explosion.Destroyed && c.bomb500.explosion.Spawned))) return true;
            return Find.Maps.Any(m => m.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<SDEagle500Bomb>().Any(p => !p.Destroyed && p.contractId == contractId
                    && (!hiredOnly || !(registry.GetCall(p.Visual?.callId ?? -1)?.fleetOrderId > 0))));
        }
        static CallRecord CallFor(SDEagle500Bomb bomb) => bomb.scheduled && bomb.Visual != null ? SDService.Registry?.GetCall(bomb.Visual.callId) : null;
        internal static void Contact(SDEagle500Bomb bomb)
        {
            CallRecord call = CallFor(bomb); Eagle500State p = call?.bomb500; if (p == null || p.projectileId != bomb.thingIDNumber) return;
            p.phase = Eagle500Phase.Fusing; p.contactTick = bomb.contactTick; p.detonationTick = bomb.detonationTick; p.contactPosition = bomb.contactPosition;
            Record("contact", call, p.contactPosition);
            bomb.Map?.GetComponent<MapComponent_SDEagleBlast>()?.Land(call, p);
            if (!p.contactAudioIssued)
            {
                p.contactAudioIssued = true;
                try { Eagle500Audio.Contact(call, bomb.Map, p.contactPosition); }
                catch (Exception error) { Log.Error("[SuperDestroyer]500kg contact audio failed: " + error); }
            }
        }
        internal static void CommitDetonation(SDEagle500Bomb bomb)
        {
            CallRecord call = CallFor(bomb); Eagle500State p = call?.bomb500; if (p == null) return;
            p.detonationCommitted = true; p.phase = Eagle500Phase.Detonated; p.terminalTick = SDService.Tick; p.result = "native_ce_detonation_committed"; p.projectile = null;
            Record("detonation_committed", call, bomb.contactPosition);
        }
        internal static void Detonated(SDEagle500Bomb bomb, ExplosionCE explosion)
        {
            CallRecord call = CallFor(bomb); Eagle500State p = call?.bomb500; if (p == null) return;
            p.explosion = explosion; p.explosionId = explosion?.thingIDNumber ?? -1; p.result = explosion == null ? "native_detonation_no_live_explosion" : "native_ce_explosion";
            Record("detonated", call, bomb.contactPosition);
            call.map?.GetComponent<MapComponent_SDEagleBlast>()?.Blast(call, p);
        }
        internal static void Stopped(SDEagle500Bomb bomb, string reason)
        {
            CallRecord call = CallFor(bomb); Eagle500State p = call?.bomb500;
            if (p == null || p.detonationCommitted || p.phase == Eagle500Phase.Stopped || p.phase == Eagle500Phase.Missing) return;
            p.phase = Eagle500Phase.Stopped; p.terminalTick = SDService.Tick; p.result = reason; p.projectile = null;
            Record("terminal", call, bomb.contactPosition);
        }
        static void Record(string stage, CallRecord call, Vector3 position)
        {
            if (evidence.Count >= 2048) evidence.RemoveRange(0, 512); Eagle500State p = call.bomb500;
            evidence.Add(new Observation { stage = stage, call = call.id, contract = call.contractId, tick = SDService.Tick,
                projectile = p.projectileId, explosion = p.explosionId, deadline = p.detonationTick, source = p.releaseSource, position = position, result = p.result });
        }
    }

    public sealed class SDEagle500Bomb : ProjectileCE_Explosive, ISDOrbitalVisual
    {
        SDProjectileVisual visual;
        public EagleBombBallistics ballistics;
        public int contractId, fuseTicks = Eagle500Bombs.FuseTicks, contactTick = -1, detonationTick = -1;
        public bool scheduled, contactCommitted, detonationCommitted;
        public bool contactCrushCommitted;
        public int contactCrushTick=-1,contactCrushFailures;
        public List<int> contactCrushedPawnIds=new List<int>(),contactCrushedBuildingIds=new List<int>();
        public Vector3 contactPosition;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        public override float DamageAmount { get => base.DamageAmount / Mathf.Max(.0001f, RemainingKineticEnergyPct); set => base.DamageAmount = value; }
        public override float PenetrationAmount => base.PenetrationAmount / Mathf.Max(.0001f, RemainingKineticEnergyPct);
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Deep.Look(ref visual, "sdOrbitalVisual"); Scribe_Deep.Look(ref ballistics, "sd500Ballistics"); Scribe_Values.Look(ref contractId, "sd500ContractId");
            Scribe_Values.Look(ref scheduled, "sd500Scheduled"); Scribe_Values.Look(ref fuseTicks, "sd500FuseTicks", Eagle500Bombs.FuseTicks);
            Scribe_Values.Look(ref contactTick, "sd500ContactTick", -1); Scribe_Values.Look(ref detonationTick, "sd500DetonationTick", -1);
            Scribe_Values.Look(ref contactCommitted, "sd500ContactCommitted"); Scribe_Values.Look(ref detonationCommitted, "sd500DetonationCommitted");
            Scribe_Values.Look(ref contactPosition, "sd500ContactPosition");
            Scribe_Values.Look(ref contactCrushCommitted,"sd500ContactCrushCommitted"); Scribe_Values.Look(ref contactCrushTick,"sd500ContactCrushTick",-1);
            Scribe_Values.Look(ref contactCrushFailures,"sd500ContactCrushFailures");
            Scribe_Collections.Look(ref contactCrushedPawnIds,"sd500ContactCrushedPawnIds",LookMode.Value);
            Scribe_Collections.Look(ref contactCrushedBuildingIds,"sd500ContactCrushedBuildingIds",LookMode.Value);
            if(Scribe.mode==LoadSaveMode.PostLoadInit){contactCrushedPawnIds=contactCrushedPawnIds??new List<int>();contactCrushedBuildingIds=contactCrushedBuildingIds??new List<int>();}
            Scribe_Values.Look(ref GravityPerHeight, "sd500GravityPerHeight", 5.6f); Scribe_Values.Look(ref GravityPerWidth, "sd500GravityPerWidth", 1.96f);
        }
        public override void Launch(Thing launcher, Vector2 origin, float shotAngle, float shotRotation, float shotHeight = 0, float shotSpeed = -1, Thing equipment = null, float distance = -1)
        { base.Launch(launcher, origin, shotAngle, shotRotation, shotHeight, shotSpeed, equipment, distance); ignoreRoof = false; }
        public override void Tick()
        {
            if (!contactCommitted) { base.Tick(); return; }
            if (detonationCommitted) { if (!Destroyed) Destroy(); return; }
            int remaining = detonationTick - SDService.Tick;
            // Native CE decrements after its landed tick. The absolute saved
            // deadline owns the boundary, including native load's first tick.
            ticksToDetonation = Mathf.Max(1, remaining + 1);
            if (remaining > 0) { base.Tick(); return; }
            Map map = Map; if (map == null || Destroyed) return;
            detonationCommitted = true; Eagle500Bombs.CommitDetonation(this); Effects.NativeImpacts++;
            var before = new HashSet<int>(map.listerThings.AllThings.OfType<ExplosionCE>().Select(e => e.thingIDNumber));
            // The qualified main event stops only its contact BODY container,
            // with a50ms native linear fade. Separate contact tail and incoming
            // events retain their complete recordings. Audio cannot veto custody.
            try { StratagemImpactAudio.StopEagle500ContactBody(visual?.callId ?? 0, map); }
            catch (Exception error) { Log.Error("[SuperDestroyer]500kg contact-body stop failed: " + error); }
            using (StratagemImpactAudio.EnterImpact(this)) base.Tick();
            ExplosionCE explosion = map.listerThings.AllThings.OfType<ExplosionCE>().FirstOrDefault(e => !before.Contains(e.thingIDNumber) && e.projectile == def);
            Eagle500Bombs.Detonated(this, explosion);
        }
        protected override bool CheckForCollisionBetween()
        { if (base.CheckForCollisionBetween()) return true; if (Destroyed || Map == null) return true; IntVec3 c = ExactPosition.ToIntVec3(); return c.InBounds(Map) && CheckCellForCollision(c); }
        protected override bool TryCollideWithRoof(IntVec3 cell)
        {
            // Ordinary roofs do not catch this heavy bomb. Keep the installed
            // native ray/roof intersection and mountain stop for thick roofs.
            return cell.GetRoof(Map)?.isThickRoof==true&&base.TryCollideWithRoof(cell);
        }
        protected override bool CanCollideWith(Thing thing,out float collisionDistance)
        {
            // V2's native payload remains centered on the beacon. Its visible
            // ballistic body reaches that endpoint on this saved arrival tick;
            // do not let a tall pawn/wall arm it visibly upstream. Shield and
            // roof paths execute separately before this entity candidate hook.
            if(ballistics!=null&&SDService.Tick<ballistics.releaseTick+ballistics.flightTicks&&(thing is Pawn||thing is Building))
            {collisionDistance=0f;return false;}
            return base.CanCollideWith(thing,out collisionDistance);
        }
        public override void Impact(Thing hitThing)
        {
            if (contactCommitted || detonationCommitted || Destroyed || Map == null) return;
            IntVec3 cell = ExactPosition.ToIntVec3(); if (!cell.InBounds(Map)) { Destroy(); return; }
            if (ExactPosition.y > CollisionVertical.WallCollisionHeight + .1f && (hitThing == null || hitThing.TryGetComp<CompProjectileInterceptor>() != null))
            { Effects.ShieldOrRoofStops++; Eagle500Bombs.Stopped(this, "native_high_interception"); Destroy(); return; }
            if (cell.GetRoof(Map)?.isThickRoof == true)
            { def.projectile.soundHitThickRoof?.PlayOneShot(new TargetInfo(cell, Map)); Effects.ShieldOrRoofStops++; Eagle500Bombs.Stopped(this, "native_thick_roof"); Destroy(); return; }
            contactCommitted = true; contactTick = SDService.Tick; detonationTick = contactTick + Math.Max(1, fuseTicks);
            // Capture physical contact before native death can create corpses,
            // dropped gear or roof-collapse side effects. Those new things are
            // deliberately outside this once-only direct-contact transaction.
            contactPosition=ExactPosition;
            CrushContactCell(cell,hitThing);
            base.Impact(null); // Preserve the physical contact point after native Kill; arm only the existing CE fuse.
            contactPosition = ExactPosition; ticksToDetonation = Math.Max(1, fuseTicks) + 1;
            Eagle500Bombs.Contact(this);
        }
        void CrushContactCell(IntVec3 cell,Thing hitThing)
        {
            if(contactCrushCommitted)return;contactCrushCommitted=true;contactCrushTick=SDService.Tick;
            OneTrueFlagSupport.ImpactContext flagImpact=OneTrueFlagSupport.CaptureEagle500Impact(this,Map);
            var victims=cell.GetThingList(Map).Where(t=>t is Pawn||t is Building||OneTrueFlagSupport.IsFlag(t)).ToList();
            if((hitThing is Pawn||hitThing is Building)&&!victims.Contains(hitThing))victims.Add(hitThing);
            foreach(Thing victim in victims.Distinct().OrderBy(t=>t is Pawn?0:1).ThenBy(t=>t.thingIDNumber))
            {
                if(victim==null||victim.Destroyed||!victim.Spawned||victim.Map!=Map||victim is Pawn dead&&dead.Dead)continue;
                // Only the actual contact cell receives LITE's scoped physical
                // loss permit. Explosion and fragments never enter this path.
                if(OneTrueFlagSupport.IsFlag(victim)&&OneTrueFlagSupport.TryCrushEagle500Flag(victim,this,Map,cell,flagImpact))
                {
                    if(victim is Building&&!contactCrushedBuildingIds.Contains(victim.thingIDNumber))contactCrushedBuildingIds.Add(victim.thingIDNumber);
                    continue;
                }
                if(!(victim is Pawn)&&!(victim is Building))
                {contactCrushFailures++;Log.Error("[SuperDestroyer]500kg Flag contact did not destroy original "+victim.thingIDNumber);continue;}
                List<int> journal=victim is Pawn?contactCrushedPawnIds:contactCrushedBuildingIds;
                if(journal.Contains(victim.thingIDNumber))continue;journal.Add(victim.thingIDNumber);
                try
                {
                    // Kill is the requested unconditional direct-hit policy;
                    // the zero amount carries Crush/launcher attribution only.
                    // No additional radial or randomized damage packet is added.
                    victim.Kill(new DamageInfo(DamageDefOf.Crush,0f,0f,-1f,launcher,null,def));
                    if(victim is Pawn pawn ? !pawn.Dead : !victim.Destroyed)
                    {contactCrushFailures++;Log.Error("[SuperDestroyer]500kg native contact Kill did not finish victim "+victim.thingIDNumber);}
                }
                catch(Exception error){contactCrushFailures++;Log.Error("[SuperDestroyer]500kg native contact Kill failed for "+victim.thingIDNumber+": "+error);}
            }
        }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        { if (!detonationCommitted) Eagle500Bombs.Stopped(this, "native_destroyed_without_detonation"); base.Destroy(mode); }
        public override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (visual == null) { base.DrawAt(drawLoc, flip); return; }
            Vector3 aft = (visual.source - visual.destination).Yto0().normalized; if (aft.sqrMagnitude < .5f) aft = Vector3.forward;
            if (ballistics != null) aft = ballistics.AftAt(contactCommitted ? contactTick : SDService.Tick);
            Vector3 nose = contactCommitted ? contactPosition.WithY(Effects.SignalDrawAltitude)
                : ballistics != null ? ballistics.PositionAt(SDService.Tick) : visual.Position(this);
            Eagle500Presentation.Draw(nose, aft, Map, contactCommitted ? contactTick : -1);
        }
    }
}
