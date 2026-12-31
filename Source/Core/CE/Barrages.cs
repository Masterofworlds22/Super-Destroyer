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
    public enum OrbitalBarrageShotState { Scheduled, InFlight, Impacted, Stopped, OutsideMap, Missing }

    // Freeze the paid call's schedule and scatter once. A later definition update,
    // pawn movement, load, or a different ship's hover cannot reroll this attack.
    public sealed class OrbitalBarrageState : IExposable
    {
        public int version = 3, firstLaunchTick = -1, flightTicks = OrbitalBarrages.FlightTicks;
        public int incomingLeadTicks = OrbitalBarrages.IncomingLeadTicks;
        public float scatterRadius = OrbitalBarrages.ScatterRadius;
        public float launchHeight = OrbitalBarrages.BaseLaunchHeight, launchSpeed = OrbitalBarrages.BaseLaunchSpeed;
        public float gravityPerHeight = 5.6f;
        // Version4 belongs only to new120/Walking calls. Existing380 versions
        // keep their original omitted defaults and are never upgraded on load.
        public string projectileDef = "SD_380Shell";
        public string profileId;
        public int lastEmissionTick = -1;
        public float blastRadius = OrbitalBarrages.BlastRadius;
        public Vector3 patternHeading, patternOrigin;
        public float advancePerSecond;
        // Only new120 plans snapshot this authored request clock. The native
        // +220/+224 trigger semantics are unknown; old profiles keep it absent.
        public int approachDelayTicks = -1;
        public List<OrbitalBarrageShot> shots = new List<OrbitalBarrageShot>();
        public void ExposeData()
        {
            Scribe_Values.Look(ref version, "version", 1);
            bool frozenProfile = version >= 4;
            Scribe_Values.Look(ref firstLaunchTick, "firstLaunchTick", -1);
            // Version 1 omitted its then-default 240/100 values from saves.
            Scribe_Values.Look(ref flightTicks, "flightTicks", version < 2 ? 240 : version < 3 ? 120 : OrbitalBarrages.FlightTicks, frozenProfile);
            Scribe_Values.Look(ref incomingLeadTicks, "incomingLeadTicks", version < 2 ? 0 : version < 3 ? 120 : OrbitalBarrages.IncomingLeadTicks, frozenProfile);
            Scribe_Values.Look(ref scatterRadius, "scatterRadius", OrbitalBarrages.ScatterRadius, frozenProfile);
            Scribe_Values.Look(ref launchHeight, "launchHeight", OrbitalBarrages.BaseLaunchHeight, frozenProfile);
            Scribe_Values.Look(ref launchSpeed, "launchSpeed", version < 2 ? 100f : version < 3 ? 216.85f : OrbitalBarrages.BaseLaunchSpeed, frozenProfile);
            Scribe_Values.Look(ref gravityPerHeight, "gravityPerHeight", 5.6f, frozenProfile);
            Scribe_Values.Look(ref projectileDef, "projectileDef", "SD_380Shell", frozenProfile);
            Scribe_Values.Look(ref profileId, "profileId", null, frozenProfile);
            Scribe_Values.Look(ref lastEmissionTick, "lastEmissionTick", -1, frozenProfile);
            Scribe_Values.Look(ref blastRadius, "blastRadius", OrbitalBarrages.BlastRadius, frozenProfile);
            Scribe_Values.Look(ref patternHeading, "patternHeading", default(Vector3), frozenProfile);
            Scribe_Values.Look(ref patternOrigin, "patternOrigin", default(Vector3), frozenProfile);
            Scribe_Values.Look(ref advancePerSecond, "advancePerSecond", 0f, frozenProfile);
            Scribe_Values.Look(ref approachDelayTicks, "approachDelayTicks", -1, frozenProfile);
            Scribe_Collections.Look(ref shots, "shots", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && shots == null) shots = new List<OrbitalBarrageShot>();
        }
    }

    public sealed class OrbitalBarrageShot : IExposable
    {
        public int index, dueTick, launchTick = -1, terminalTick = -1, projectileId = -1, incomingTick = -1;
        public Vector3 source, destination, patternCenter;
        public float initialHeight, initialSpeed;
        public Thing projectile;
        public OrbitalBarrageShotState state;
        public bool incomingIssued;
        public bool fire120Issued, approach120Issued, stop120Issued;
        public int fire120Tick = -1, approach120Tick = -1, stop120Tick = -1;
        public string result;
        public void ExposeData()
        {
            Scribe_Values.Look(ref index, "index"); Scribe_Values.Look(ref dueTick, "dueTick");
            Scribe_Values.Look(ref launchTick, "launchTick", -1); Scribe_Values.Look(ref terminalTick, "terminalTick", -1);
            Scribe_Values.Look(ref projectileId, "projectileId", -1);
            Scribe_Values.Look(ref source, "source"); Scribe_Values.Look(ref destination, "destination");
            Scribe_Values.Look(ref patternCenter, "patternCenter");
            Scribe_Values.Look(ref initialHeight, "initialHeight"); Scribe_Values.Look(ref initialSpeed, "initialSpeed");
            Scribe_References.Look(ref projectile, "projectile"); Scribe_Values.Look(ref state, "state");
            Scribe_Values.Look(ref incomingIssued, "incomingIssued"); Scribe_Values.Look(ref result, "result");
            Scribe_Values.Look(ref incomingTick, "incomingTick", -1);
            Scribe_Values.Look(ref fire120Issued, "fire120Issued");
            Scribe_Values.Look(ref approach120Issued, "approach120Issued");
            Scribe_Values.Look(ref stop120Issued, "stop120Issued");
            Scribe_Values.Look(ref fire120Tick, "fire120Tick", -1);
            Scribe_Values.Look(ref approach120Tick, "approach120Tick", -1);
            Scribe_Values.Look(ref stop120Tick, "stop120Tick", -1);
        }
    }

    public static class OrbitalBarrages
    {
        public const int ShotCount = 18, FlightTicks = 222, FirstImpactTargetTicks = 485;
        public const int FirstLaunchWaitTicks = FirstImpactTargetTicks - FlightTicks;
        public const int IncomingLeadTicks = 0;
        public const int LastEmissionOffsetTicks = 1980;
        public const float ScatterRadius = 36f, BlastRadius = 8f;
        public const float BaseLaunchHeight = 444.95f, BaseLaunchSpeed = 109.861f;
        const int EvidenceLimit = 4096;

        public sealed class Observation
        {
            public string stage, result;
            public int call, shellIndex, dueTick, actualTick, projectileId;
            public Vector3 source, destination;
        }
        static readonly List<Observation> evidence = new List<Observation>();
        public static IReadOnlyList<Observation> Events => evidence;
        public static bool IsBarrage(StratagemKind kind) => kind == StratagemKind.Barrage380 || OrbitalBarrageProfiles.For(kind) != null;
        public static int PlannedShotCount(CallRecord call) => call?.barrage?.shots.Count
            ?? OrbitalBarrageProfiles.For(call?.kind ?? StratagemKind.Barrage380)?.shots ?? ShotCount;
        public static int EmissionOffset(int index) => index / 3 * 360 + index % 3 * 90;
        public static void ResetEvidence() => evidence.Clear();

        public static Vector3 Scatter(CallRecord call, int index)
        {
            float angle = Hash01(call.seed, index, 31) * Mathf.PI * 2;
            float radius = Mathf.Sqrt(Hash01(call.seed, index, 73)) * (call.barrage?.scatterRadius ?? ScatterRadius);
            return new Vector3(Mathf.Cos(angle) * radius, 0, Mathf.Sin(angle) * radius);
        }
        static float Hash01(int seed, int index, int salt)
        {
            unchecked
            {
                uint x = (uint)(seed * 747796405 + index * 289133645 + salt * 1013904223);
                x = (x ^ (x >> 16)) * 2246822519u;
                x = (x ^ (x >> 13)) * 3266489917u;
                return (x ^ (x >> 16)) / (float)uint.MaxValue;
            }
        }

        public static void Prepare(CallRecord call, Map map)
        {
            if (call == null || !IsBarrage(call.kind) || call.barrage != null || call.startTick < 0) return;
            OrbitalBarrageProfile profile = OrbitalBarrageProfiles.For(call.kind);
            call.barrage = new OrbitalBarrageState { firstLaunchTick = call.startTick };
            if (profile != null)
            {
                call.barrage.version = 4;
                call.barrage.profileId = profile.id;
                call.barrage.projectileDef = profile.projectileDef;
                call.barrage.scatterRadius = profile.scatterRadius;
                call.barrage.flightTicks = profile.flightTicks;
                call.barrage.launchSpeed = profile.launchSpeed;
                call.barrage.blastRadius = profile.blastRadius;
                call.barrage.patternHeading = OrbitalBarrageProfiles.Heading(call.heading);
                call.barrage.advancePerSecond = profile.advancePerSecond;
                call.barrage.patternOrigin = call.beacon.ToVector3Shifted();
                call.barrage.lastEmissionTick = call.startTick + profile.LastEmissionOffset;
                if (OrbitalBarrageProfiles.LightBattery(call.kind))
                    call.barrage.approachDelayTicks = Orbital120Audio.ApproachRequestDelayTicks;
            }
            int count = profile?.shots ?? ShotCount;
            for (int n = 0; n < count; n++)
            {
                int offset = profile?.EmissionOffset(n) ?? EmissionOffset(n);
                Vector3 center = call.beacon.ToVector3Shifted()
                    + call.barrage.patternHeading * (call.barrage.advancePerSecond * offset / 60f);
                var shot = new OrbitalBarrageShot {
                    index = n, dueTick = call.startTick + offset,
                    destination = center + Scatter(call, n), patternCenter = profile == null ? Vector3.zero : center
                };
                // An intermediate development save without a manifest must never
                // replay rounds whose existing cursor already committed them.
                if (n < call.emissionCursor)
                { shot.state = OrbitalBarrageShotState.Missing; shot.result = "prior_cursor_without_manifest"; shot.terminalTick = SDService.Tick; }
                call.barrage.shots.Add(shot);
            }
        }

        // Legacy version 2 retains its saved prelaunch cue schedule. New calls
        // issue their firing cue only after a successful physical shell launch.
        public static void TickIncoming(CallRecord call, Map map)
        {
            Prepare(call, map);
            if (OrbitalBarrageProfiles.LightBattery(call?.kind)) Orbital120Audio.Tick(call, map);
            if (call?.barrage == null || call.barrage.incomingLeadTicks <= 0) return;
            foreach (OrbitalBarrageShot shot in call.barrage.shots)
                if (shot.state == OrbitalBarrageShotState.Scheduled && !shot.incomingIssued
                    && SDService.Tick >= shot.dueTick - call.barrage.incomingLeadTicks
                    && DestinationInBounds(call.kind, shot.destination, map))
                    IssueIncoming(call, shot, map, Effects.CallSkySource(call, map));
        }

        static void IssueIncoming(CallRecord call, OrbitalBarrageShot shot, Map map, Vector3 source)
        {
            // Consume before context/admission checks; loading cannot replay it.
            // The future tracer's source is sampled separately at physical launch.
            shot.incomingIssued = true; shot.incomingTick = SDService.Tick;
            try { OrbitalBarrageAudio.Incoming(call, shot.index, map, source, shot.destination); }
            catch (Exception error) { Log.Error("[SuperDestroyer] " + call.kind + " incoming audio failed: " + error); }
        }

        public static void Tick(CallRecord call, Map map)
        {
            Prepare(call, map);
            OrbitalBarrageState plan = call.barrage;
            if (plan == null) return;
            if ((plan.version >= 4 || call.kind != StratagemKind.Barrage380) && !ValidProfile(call))
            {
                call.phase = CallPhase.Cancelled; call.result = "unrecognized_saved_barrage_profile";
                return;
            }
            Reconcile(call, map);
            while (call.emissionCursor < plan.shots.Count)
            {
                OrbitalBarrageShot shot = plan.shots[call.emissionCursor];
                if (SDService.Tick < shot.dueTick) break;
                // Commit the cursor before native launch/audio code can call out.
                // A released barrage survives hire expiry; this loop intentionally
                // does not consult availability, the owner's job, or contract time.
                call.emissionCursor++;
                if (shot.state != OrbitalBarrageShotState.Scheduled) continue;
                shot.source = Effects.CallSkySource(call, map);
                if (!DestinationInBounds(call.kind, shot.destination, map))
                {
                    shot.state = OrbitalBarrageShotState.OutsideMap; shot.terminalTick = SDService.Tick;
                    shot.result = "scatter_outside_map"; Record("skipped", call, shot); continue;
                }
                shot.launchTick = SDService.Tick; shot.state = OrbitalBarrageShotState.InFlight;
                SD380Shell shell;
                try
                {
                    shell = Launch(call, shot.index, shot.destination, map, true, shot);
                }
                catch (Exception error)
                {
                    if (shot.projectile != null && !shot.projectile.Destroyed) shot.projectile.Destroy();
                    shot.state = OrbitalBarrageShotState.Stopped; shot.terminalTick = SDService.Tick;
                    shot.result = "native_launch_failed"; shot.projectile = null; Record("terminal", call, shot);
                    Log.Error("[SuperDestroyer] " + call.kind + " shell launch failed for call " + call.id + ", shot " + shot.index + ": " + error);
                    continue;
                }
                shot.projectile = shell; shot.projectileId = shell.thingIDNumber;
                if (!shot.incomingIssued) IssueIncoming(call, shot, map, shot.source);
                Record("emission", call, shot);
            }
        }

        // This helper performs the exact production native launch without
        // advancing/creating a scheduled manifest. Isolated acceptance controls
        // supply their own fixture CallRecord and never mutate a paid call.
        public static SD380Shell LaunchForAcceptance(CallRecord call, int shellIndex, Vector3 destination, Map map)
        {
            if (call == null || !DestinationInBounds(call.kind, destination, map)) return null;
            return Launch(call, shellIndex, destination, map, false, null);
        }

        public static bool DestinationInBounds(StratagemKind kind, Vector3 destination, Map map)
        {
            if (map == null) return false;
            // CE checks the floating-point position before every move. Cell
            // conversion can admit a negative fractional coordinate as cell0,
            // only for CE to destroy the new shell on its first tick. Match
            // CE's native continuous bounds for the new profiles; never clamp
            // or reroll their saved destinations. Keep legacy380 admission.
            return OrbitalBarrageProfiles.For(kind) != null
                ? destination.InBounds(map)
                : destination.ToIntVec3().InBounds(map);
        }

        static SD380Shell Launch(CallRecord call, int index, Vector3 destination, Map map, bool scheduled, OrbitalBarrageShot shot)
        {
            OrbitalBarrageState plan = call.barrage;
            OrbitalBarrageProfile profile = OrbitalBarrageProfiles.For(call.kind);
            float height = Mathf.Max(plan?.launchHeight ?? BaseLaunchHeight, Effects.SkyHeight(map));
            float speed = plan?.launchSpeed ?? profile?.launchSpeed ?? BaseLaunchSpeed;
            int flight = plan?.flightTicks ?? profile?.flightTicks ?? FlightTicks;
            float gravity = plan?.gravityPerHeight ?? 5.6f;
            // Installed CE uses semi-implicit g/3600 vertical acceleration. The
            // base height/speed target 222 real collision ticks; not an audio EOF.
            // An unusually tall air shield raises both origin and speed, keeping
            // the shell outside its sphere without adding another travel clock.
            if (height > (plan?.launchHeight ?? BaseLaunchHeight))
                speed = Mathf.Max(speed, (height - gravity * flight * (flight + 1f) / 7200f) * 60f / flight);
            string projectileDef = plan?.projectileDef ?? OrbitalBarrageProfiles.For(call.kind)?.projectileDef ?? "SD_380Shell";
            var shell = (SD380Shell)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(projectileDef));
            if (call.kind != StratagemKind.Barrage380)
                shell.roofBreachRadius = plan?.blastRadius ?? OrbitalBarrageProfiles.For(call.kind)?.blastRadius ?? 0f;
            shell.shotIndex = index; shell.scheduled = scheduled;
            if (shot != null) { shot.projectile = shell; shot.projectileId = shell.thingIDNumber; }
            Vector3 source = shot?.source ?? Effects.CallSkySource(call, map);
            shell.Visual = new SDProjectileVisual { callId = call.id, source = source, destination = destination,
                initialHeight = height, precision = true, tracerLength = plan == null || plan.version >= 3 ? 1.1f : 0f,
                tracerWidth = plan == null || plan.version >= 3 ? .65f : 0f,
                tracerGlowWidth = plan == null || plan.version >= 3 ? .85f : 0f,
                stationaryTrail = plan == null || plan.version >= 3, compactShell = plan == null || plan.version >= 3 };
            if (shot != null) { shot.initialHeight = height; shot.initialSpeed = speed; }
            GenSpawn.Spawn(shell, destination.ToIntVec3(), map);
            shell.canTargetSelf = true; shell.minCollisionDistance = 0; shell.logMisses = false;
            shell.Launch(call.owner ?? (Thing)shell, new Vector2(destination.x, destination.z),
                -Mathf.PI * .4999f, 0, height, speed, null);
            shell.GravityPerHeight = gravity;
            Effects.NativeProjectiles++;
            return shell;
        }

        public static bool ValidProfile(CallRecord call)
        {
            OrbitalBarrageState plan = call?.barrage;
            OrbitalBarrageProfile profile = OrbitalBarrageProfiles.For(call?.kind ?? StratagemKind.Barrage380);
            if (plan == null) return false;
            if (plan.version < 4) return call.kind == StratagemKind.Barrage380;
            return plan.version == 4 && plan.firstLaunchTick >= 0 && plan.lastEmissionTick >= plan.firstLaunchTick
                && plan.flightTicks > 0 && plan.shots != null && profile != null && plan.shots.Count == profile.shots
                && !float.IsNaN(plan.launchHeight) && !float.IsInfinity(plan.launchHeight)
                && !float.IsNaN(plan.launchSpeed) && !float.IsInfinity(plan.launchSpeed)
                && plan.launchHeight > 0 && plan.launchSpeed > 0
                && plan.profileId == profile.id && plan.projectileDef == profile.projectileDef
                && (call.kind != StratagemKind.OrbitalNapalm || plan.approachDelayTicks >= 0);
        }

        public static int EffectEndTick(CallRecord call)
            => call.barrage?.version >= 4 ? call.barrage.lastEmissionTick
                : call.startTick + StratagemDef.For(call.kind).effectTicks;

        static void Reconcile(CallRecord call, Map map)
        {
            List<SD380Shell> live = null;
            foreach (OrbitalBarrageShot shot in call.barrage.shots)
            {
                if (shot.state != OrbitalBarrageShotState.InFlight) continue;
                SD380Shell projectile = shot.projectile as SD380Shell;
                if (projectile == null || projectile.Destroyed || !projectile.Spawned)
                    projectile = (live ??= map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<SD380Shell>()
                        .Where(p => !p.Destroyed && p.scheduled && p.Visual?.callId == call.id).ToList())
                        .FirstOrDefault(p => p.thingIDNumber == shot.projectileId && p.shotIndex == shot.index);
                if (projectile != null && !projectile.Destroyed && projectile.Spawned)
                { shot.projectile = projectile; continue; }
                // Null on load/third-party removal is terminal, never an excuse
                // to synthesize a replacement projectile or a free ground blast.
                shot.state = OrbitalBarrageShotState.Missing; shot.terminalTick = SDService.Tick;
                shot.result = "native_projectile_missing"; shot.projectile = null;
                if (OrbitalBarrageProfiles.LightBattery(call.kind)) Orbital120Audio.Terminal(call, shot, map, shot.result);
                Record("terminal", call, shot);
            }
        }

        public static bool DeliveryComplete(CallRecord call)
        {
            if (call?.barrage == null || call.emissionCursor < call.barrage.shots.Count) return false;
            if (call.barrage.shots.Any(s => s.state == OrbitalBarrageShotState.Scheduled || s.state == OrbitalBarrageShotState.InFlight)) return false;
            return !Effects.HasLiveProjectiles(call, call.map);
        }

        public static void DrawMuzzleFlashes(CallRecord call, Map map)
            => EagleBlastRenderer.BarrageMuzzles(call, map);

        internal static void Terminal(SD380Shell projectile, bool impacted, string reason)
        {
            if (!projectile.scheduled || projectile.Visual == null) return;
            CallRecord call = SDService.Registry?.GetCall(projectile.Visual.callId);
            OrbitalBarrageShot shot = call?.barrage?.shots.FirstOrDefault(s => s.index == projectile.shotIndex && s.projectileId == projectile.thingIDNumber);
            if (shot == null || shot.state != OrbitalBarrageShotState.InFlight) return;
            shot.state = impacted ? OrbitalBarrageShotState.Impacted : OrbitalBarrageShotState.Stopped;
            shot.terminalTick = SDService.Tick; shot.result = reason; shot.projectile = null;
            if (OrbitalBarrageProfiles.LightBattery(call.kind)) Orbital120Audio.Terminal(call, shot, projectile.Map, reason);
            Record(impacted ? "impact" : "terminal", call, shot);
        }
        static void Record(string stage, CallRecord call, OrbitalBarrageShot shot)
        {
            if (evidence.Count >= EvidenceLimit) evidence.RemoveRange(0, EvidenceLimit / 4);
            evidence.Add(new Observation { stage = stage, call = call.id, shellIndex = shot.index,
                dueTick = shot.dueTick, actualTick = SDService.Tick, projectileId = shot.projectileId,
                source = shot.source, destination = shot.destination, result = shot.result });
        }
    }

    public sealed class SD380Shell : ProjectileCE_Explosive, ISDOrbitalVisual
    {
        SDProjectileVisual visual;
        public int shotIndex;
        public bool scheduled;
        bool impactEntered;
        public float roofBreachRadius = -1f;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        // The authored explosive payload is fixed. Its authored descent must
        // not increase a Bomb's damage/AP through CE's kinetic-energy multiplier.
        public override float DamageAmount { get => base.DamageAmount / Mathf.Max(.0001f, RemainingKineticEnergyPct); set => base.DamageAmount = value; }
        public override float PenetrationAmount => base.PenetrationAmount / Mathf.Max(.0001f, RemainingKineticEnergyPct);
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Deep.Look(ref visual, "sdOrbitalVisual");
            Scribe_Values.Look(ref shotIndex, "sdBarrageShotIndex"); Scribe_Values.Look(ref scheduled, "sdBarrageScheduled");
            Scribe_Values.Look(ref impactEntered, "sdBarrageImpactEntered");
            Scribe_Values.Look(ref roofBreachRadius, "sdBarrageRoofBreachRadius", -1f);
            // CE saves gravity but not these derived per-instance axes. Preserve
            // the launched adaptation even if an XML profile changes later.
            Scribe_Values.Look(ref GravityPerHeight, "sdBarrageGravityPerHeight", 5.6f);
            Scribe_Values.Look(ref GravityPerWidth, "sdBarrageGravityPerWidth", 1.96f);
        }
        public override void Launch(Thing launcher, Vector2 origin, float shotAngle, float shotRotation,
            float shotHeight = 0, float shotSpeed = -1, Thing equipment = null, float distance = -1)
        {
            base.Launch(launcher, origin, shotAngle, shotRotation, shotHeight, shotSpeed, equipment, distance);
            ignoreRoof = false;
        }
        public override void DrawAt(Vector3 drawLoc, bool flip = false)
        { if (visual == null) base.DrawAt(drawLoc, flip); else visual.Draw(this); }
        public override void Impact(Thing hitThing)
        {
            if (impactEntered || Destroyed || Map == null) return;
            IntVec3 cell = ExactPosition.ToIntVec3();
            if (!cell.InBounds(Map)) { Destroy(); return; }
            if (ExactPosition.y > CollisionVertical.WallCollisionHeight + .1f
                && (hitThing == null || hitThing.TryGetComp<CompProjectileInterceptor>() != null))
            {
                // Core air shields use Destroy directly. A compatibility shield
                // may instead ask for an Impact: do not turn that high stop into
                // an explosion on the ground underneath its protective dome.
                Effects.ShieldOrRoofStops++; Destroy(); return;
            }
            // Native ImpactSomething normally catches this before Impact. Keep
            // the same protection for any compatibility collision callback.
            if (cell.GetRoof(Map)?.isThickRoof == true)
            {
                def.projectile.soundHitThickRoof?.PlayOneShot(new TargetInfo(cell, Map));
                Effects.ShieldOrRoofStops++; Destroy(); return;
            }
            impactEntered = true;
            Effects.NativeImpacts++;
            OrbitalBarrages.Terminal(this, true, "native_ce_impact");
            if (ExactPosition.y <= CollisionVertical.WallCollisionHeight + .1f)
                Effects.DestroyRoofs(Map, cell, roofBreachRadius >= 0f ? roofBreachRadius : OrbitalBarrages.BlastRadius);
            // A wall can detonate a heavy round above ground. Observe the real
            // explosion, then use its CE height to distinguish dust from air.
            bool observeBlast = OrbitalBarrageProfiles.IsHeavyShell(def)
                ? hitThing?.TryGetComp<CompProjectileInterceptor>() == null
                : def.defName == OrbitalBarrageProfiles.NapalmShell ||
                  def.defName == "SD_120Shell" && Effects.IsPresentationContact(this, hitThing);
            Thing source = launcher;
            var blast = observeBlast ? new MapComponent_SDEagleBlast.AirstrikeImpact(this, CE_ThingDefOf.ExplosionCE) : default;
            using (StratagemImpactAudio.EnterImpact(this)) base.Impact(hitThing);
            if (observeBlast) blast.Finish(source);
        }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (!impactEntered) OrbitalBarrages.Terminal(this, false, "native_destroyed_without_impact");
            base.Destroy(mode);
        }
    }
}
