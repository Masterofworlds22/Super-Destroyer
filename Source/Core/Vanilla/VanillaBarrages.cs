using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // The paid manifest owns schedule, scatter and physical payload identity.
    // The vanilla backend changes the native projectile, not the paid plan.
    public static class OrbitalBarrages
    {
        public const int ShotCount = 18, FlightTicks = 222, FirstImpactTargetTicks = 485;
        public const int FirstLaunchWaitTicks = FirstImpactTargetTicks - FlightTicks, IncomingLeadTicks = 0;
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
            float angle = Hash01(call.seed, index, 31) * Mathf.PI * 2f;
            float radius = Mathf.Sqrt(Hash01(call.seed, index, 73)) * (call.barrage?.scatterRadius ?? ScatterRadius);
            return new Vector3(Mathf.Cos(angle) * radius, 0, Mathf.Sin(angle) * radius);
        }
        internal static float Hash01(int seed, int index, int salt)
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
            if (call == null || call.barrage != null || call.startTick < 0) return;
            if (!IsBarrage(call.kind)) { VanillaSpike.RequireUnsupportedNeverDispatched(); return; }
            OrbitalBarrageProfile profile = OrbitalBarrageProfiles.For(call.kind);
            call.barrage = new OrbitalBarrageState { firstLaunchTick = call.startTick };
            if (profile != null)
            {
                call.barrage.version = 4; call.barrage.profileId = profile.id; call.barrage.projectileDef = profile.projectileDef;
                call.barrage.scatterRadius = profile.scatterRadius; call.barrage.flightTicks = profile.flightTicks;
                call.barrage.launchSpeed = profile.launchSpeed; call.barrage.blastRadius = profile.blastRadius;
                call.barrage.patternHeading = OrbitalBarrageProfiles.Heading(call.heading);
                call.barrage.patternOrigin = call.beacon.ToVector3Shifted();
                call.barrage.advancePerSecond = profile.advancePerSecond;
                call.barrage.lastEmissionTick = call.startTick + profile.LastEmissionOffset;
                if (OrbitalBarrageProfiles.LightBattery(call.kind)) call.barrage.approachDelayTicks = Orbital120Audio.ApproachRequestDelayTicks;
            }
            for (int n = 0; n < (profile?.shots ?? ShotCount); n++)
            {
                int offset = profile?.EmissionOffset(n) ?? EmissionOffset(n);
                Vector3 center = call.beacon.ToVector3Shifted()
                    + call.barrage.patternHeading * (call.barrage.advancePerSecond * offset / 60f);
                var shot = new OrbitalBarrageShot { index = n, dueTick = call.startTick + offset,
                    destination = center + Scatter(call, n), patternCenter = profile == null ? Vector3.zero : center };
                if (n < call.emissionCursor)
                { shot.state = OrbitalBarrageShotState.Missing; shot.result = "prior_cursor_without_manifest"; shot.terminalTick = SDService.Tick; }
                call.barrage.shots.Add(shot);
            }
        }
        public static bool ValidProfile(CallRecord call)
        {
            OrbitalBarrageState plan = call?.barrage;
            OrbitalBarrageProfile profile = OrbitalBarrageProfiles.For(call?.kind ?? StratagemKind.Barrage380);
            if (plan == null || plan.shots == null || plan.shots.Count != (profile?.shots ?? ShotCount) || plan.flightTicks <= 0
                || plan.launchHeight <= 0 || plan.launchSpeed <= 0 || float.IsNaN(plan.launchHeight) || float.IsInfinity(plan.launchHeight)
                || float.IsNaN(plan.launchSpeed) || float.IsInfinity(plan.launchSpeed)) return false;
            if (plan.version < 4) return call.kind == StratagemKind.Barrage380 && plan.version >= 1;
            return plan.version == 4 && plan.firstLaunchTick >= 0 && plan.lastEmissionTick >= plan.firstLaunchTick
                && profile != null && plan.profileId == profile.id && plan.projectileDef == profile.projectileDef
                && (!OrbitalBarrageProfiles.LightBattery(call.kind) || plan.approachDelayTicks >= 0);
        }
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
            shot.incomingIssued = true; shot.incomingTick = SDService.Tick;
            // Audio failure must not remove a successfully launched payload.
            try { OrbitalBarrageAudio.Incoming(call, shot.index, map, source, shot.destination); }
            catch (Exception e) { Log.Error("[SuperDestroyer] " + call.kind + " incoming audio failed: " + e); }
        }
        public static void Tick(CallRecord call, Map map)
        {
            Prepare(call, map);
            if (!ValidProfile(call)) { call.phase = CallPhase.Cancelled; call.result = "unrecognized_saved_barrage_profile"; return; }
            Reconcile(call, map);
            while (call.emissionCursor < call.barrage.shots.Count)
            {
                OrbitalBarrageShot shot = call.barrage.shots[call.emissionCursor];
                if (SDService.Tick < shot.dueTick) break;
                call.emissionCursor++;
                if (shot.state != OrbitalBarrageShotState.Scheduled) continue;
                shot.source = Effects.CallSkySource(call, map);
                if (!DestinationInBounds(call.kind, shot.destination, map))
                { shot.state = OrbitalBarrageShotState.OutsideMap; shot.terminalTick = SDService.Tick; shot.result = "scatter_outside_map"; Record("skipped", call, shot); continue; }
                shot.launchTick = SDService.Tick; shot.state = OrbitalBarrageShotState.InFlight;
                try
                {
                    SD380Shell shell = Launch(call, shot.index, shot.destination, map, true, shot);
                    shot.projectile = shell; shot.projectileId = shell.thingIDNumber;
                    if (!shot.incomingIssued) IssueIncoming(call, shot, map, shot.source);
                    Record("emission", call, shot);
                }
                catch (Exception e)
                {
                    if (shot.projectile != null && !shot.projectile.Destroyed) shot.projectile.Destroy();
                    shot.state = OrbitalBarrageShotState.Stopped; shot.terminalTick = SDService.Tick;
                    shot.result = "native_launch_failed"; shot.projectile = null; Record("terminal", call, shot);
                    if (OrbitalBarrageProfiles.LightBattery(call.kind)) Orbital120Audio.Terminal(call, shot, map, shot.result);
                    Log.Error("[SuperDestroyer] " + call.kind + " shell launch failed: " + e);
                }
            }
        }
        public static bool DestinationInBounds(StratagemKind kind, Vector3 destination, Map map)
            => map != null && (OrbitalBarrageProfiles.For(kind) != null
                ? destination.InBounds(map) : destination.ToIntVec3().InBounds(map));
        public static SD380Shell LaunchForAcceptance(CallRecord call, int index, Vector3 destination, Map map)
            => call == null || !DestinationInBounds(call.kind, destination, map) ? null : Launch(call, index, destination, map, false, null);
        static SD380Shell Launch(CallRecord call, int index, Vector3 destination, Map map, bool scheduled, OrbitalBarrageShot shot)
        {
            OrbitalBarrageState plan = call.barrage;
            OrbitalBarrageProfile profile = OrbitalBarrageProfiles.For(call.kind);
            var shell = (SD380Shell)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(plan?.projectileDef ?? profile?.projectileDef ?? "SD_380Shell"));
            shell.shotIndex = index; shell.scheduled = scheduled; shell.fragmentSeed = call.seed;
            shell.flightTicks = plan?.flightTicks ?? profile?.flightTicks ?? FlightTicks;
            shell.initialSpeed = plan?.launchSpeed ?? profile?.launchSpeed ?? BaseLaunchSpeed;
            shell.gravityPerHeight = plan?.gravityPerHeight ?? 5.6f;
            if (OrbitalBarrageProfiles.LightBattery(call.kind))
            { shell.roofBreachRadius = plan?.blastRadius ?? profile.blastRadius; }
            Vector3 source = shot?.source ?? Effects.CallSkySource(call, map);
            shell.Visual = new SDProjectileVisual { callId = call.id, source = source, destination = destination,
                initialHeight = plan?.launchHeight ?? BaseLaunchHeight, precision = true,
                tracerLength = 1.1f, tracerWidth = .65f, tracerGlowWidth = .85f, stationaryTrail = true, compactShell = true };
            if (shot != null)
            { shot.projectile = shell; shot.projectileId = shell.thingIDNumber; shot.initialHeight = shell.Visual.initialHeight; shot.initialSpeed = shell.initialSpeed; }
            IntVec3 entry = source.ToIntVec3().ClampInsideMap(map);
            GenSpawn.Spawn(shell, entry, map);
            shell.Launch(call.owner ?? (Thing)shell, entry.ToVector3Shifted(), new LocalTargetInfo(destination.ToIntVec3()),
                new LocalTargetInfo(destination.ToIntVec3()), ProjectileHitFlags.None, false, null, null);
            Effects.NativeProjectiles++;
            return shell;
        }
        public static int EffectEndTick(CallRecord call) => call.barrage?.version >= 4 ? call.barrage.lastEmissionTick
            : call.startTick + StratagemDef.For(call.kind).effectTicks;
        static void Reconcile(CallRecord call, Map map)
        {
            List<SD380Shell> live = null;
            foreach (OrbitalBarrageShot shot in call.barrage.shots)
            {
                if (shot.state != OrbitalBarrageShotState.InFlight) continue;
                SD380Shell shell = shot.projectile as SD380Shell;
                if (shell == null || shell.Destroyed || !shell.Spawned)
                    shell = (live ??= map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<SD380Shell>()
                        .Where(p => !p.Destroyed && p.scheduled && p.Visual?.callId == call.id).ToList())
                        .FirstOrDefault(p => p.thingIDNumber == shot.projectileId && p.shotIndex == shot.index);
                if (shell != null && !shell.Destroyed && shell.Spawned) { shot.projectile = shell; continue; }
                shot.state = OrbitalBarrageShotState.Missing; shot.terminalTick = SDService.Tick;
                shot.result = "native_projectile_missing"; shot.projectile = null;
                if (OrbitalBarrageProfiles.LightBattery(call.kind)) Orbital120Audio.Terminal(call, shot, map, shot.result);
                Record("terminal", call, shot);
            }
        }
        public static bool DeliveryComplete(CallRecord call) => call?.barrage != null
            && call.emissionCursor >= call.barrage.shots.Count
            && !call.barrage.shots.Any(s => s.state == OrbitalBarrageShotState.Scheduled || s.state == OrbitalBarrageShotState.InFlight)
            && !Effects.HasLiveProjectiles(call, call.map);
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
            if (!SDArgs.Native) return;
            if (evidence.Count >= EvidenceLimit) evidence.RemoveRange(0, EvidenceLimit / 4);
            evidence.Add(new Observation { stage = stage, call = call.id, shellIndex = shot.index, dueTick = shot.dueTick,
                actualTick = SDService.Tick, projectileId = shot.projectileId, source = shot.source, destination = shot.destination, result = shot.result });
        }
    }
}
