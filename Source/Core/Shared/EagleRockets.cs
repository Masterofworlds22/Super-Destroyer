using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Use the aircraft, stock, saves and terminal accounting of an Eagle pass.
    // The pilot flies the throw heading. Only the individual aim points move.
    internal static class EagleRockets
    {
        internal const string ProjectileDef = "SD_Eagle110Rocket";
        internal const int FlightTicks = 24, ShotCount = 6;
        // Keep the projected last release behind even a target 12 cells short
        // of a northbound pass. Its rockets must overtake the Eagle.
        const int FastPassVersion = 3;
        const float AircraftSpeed = .9f * (90f / Effects.EagleFlybyTicks);

        internal static int PassTick(CallRecord call)
        {
            var plan = call.airstrike;
            // V2 flights retain both their saved speed and original audio anchor.
            return (plan?.firstReleaseTick ?? call.startTick)
                + (plan != null && plan.version < FastPassVersion ? 68 : 56);
        }

        // New plans fire both wings together. The three attacks in the salvo
        // are about 133 ms apart. Existing saves retain their recorded due ticks.
        internal static int Offset(int i) => i / 2 * 8;
        internal static float SearchRadius => StratagemDef.For(StratagemKind.RocketPods).footprintRadius;
        internal static float HazardRadius => SearchRadius + 1f + 4f;

        internal static void Prepare(CallRecord call, Vector3 heading)
        {
            var plan = call.airstrike = new EagleAirstrikeState
            {
                version = FastPassVersion, aircraftCellsPerTick = AircraftSpeed,
                firstReleaseTick = call.startTick, approachStartTick = Effects.BeaconLandingTick(call),
                flightHeading = heading, throwHeading = heading, flightTicks = FlightTicks,
                frozenCenter = call.beacon.ToVector3Shifted()
            };
            for (int i = 0; i < ShotCount; i++)
            {
                var slot = new EagleAirstrikeShot { index = i, dueTick = call.startTick + Offset(i), destination = plan.frozenCenter };
                if (i < call.emissionCursor) slot.state = EagleAirstrikeShotState.Missing;
                plan.shots.Add(slot);
            }
            if (call.emissionCursor == 0) OrbitalRailcannon.Acquire(call, SearchRadius);
        }

        internal static void Aim(CallRecord call, EagleAirstrikeShot shot)
        {
            var plan = call.airstrike;
            Vector3 forward = plan.flightHeading;
            Vector3 right = new Vector3(forward.z, 0f, -forward.x);
            // The inner pylons are at x=180 and 332 on the 512px painting.
            int i = shot.index;
            // If the initial lock was lost before opening fire, search once
            // more. A committed ripple never jumps to a second victim.
            if (i == 0 && !OrbitalRailcannon.ValidLock(call, SearchRadius))
                OrbitalRailcannon.Acquire(call, SearchRadius);
            if (OrbitalRailcannon.ValidLock(call, SearchRadius))
                call.lastPosition = call.target.Position.ToVector3Shifted();
            else
            {
                call.target = null;
                if (i == 0) call.lastPosition = plan.frozenCenter;
            }

            // Center hits alternating with a tight bracket around the target.
            // No off-map rounds snapped back to the last playable cell.
            IntVec3 center = call.lastPosition.ToIntVec3();
            // Snap one axis, then rotate it. Independent rounding would put
            // the flank on the forward cell at 45 degrees.
            IntVec3 ahead = Mathf.Abs(forward.x) > Mathf.Abs(forward.z)
                ? new IntVec3(forward.x > 0 ? 1 : -1, 0, 0)
                : new IntVec3(0, 0, forward.z > 0 ? 1 : -1);
            IntVec3 bracket = i < 2 ? new IntVec3(ahead.z, 0, -ahead.x)
                : i < 4 ? new IntVec3(-ahead.z, 0, ahead.x) : ahead;
            bool outer = (i & 1) != 0;
            float side = outer ? 1f : -1f;
            // Assign the bracket to the nearer wing so the pair never
            // crosses. Preserve wing order for older staggered flights.
            if (plan.shots[i ^ 1].dueTick == shot.dueTick && right.x * bracket.x + right.z * bracket.z < 0f)
                side = -side;
            // Outer, lower and inner tube centers from the two pod meshes.
            // Record the actual socket so projectile, trail and reload agree.
            float socket = plan.version < FastPassVersion ? 76f : 76f + (1 - i / 2) * 9.19f;
            shot.source += (side * socket * right + 32.18f * forward) * (Effects.EagleSpriteSize / 512f);
            shot.destination = (outer ? center + bracket : center).ToVector3Shifted();
            if (i + 1 == plan.shots.Count) call.target = null;
        }

        internal static void Report(CallRecord call, EagleAirstrikeShot shot, Map map)
        {
            // A successful launch, not a scheduled or failed attempt, owns
            // the pair's report. The persisted flag owns the single fly-in rush.
            EagleAirstrikeState plan = call.airstrike;
            if ((shot.index & 1) != 0)
            {
                EagleAirstrikeShot first = plan.shots[shot.index - 1];
                if (first.launchTick >= 0 && first.result != "native_launch_failed") return;
            }
            bool rush = !plan.releaseAudioIssued;
            plan.releaseAudioIssued = true;
            Vector3 origin = EagleAirstrikes.AircraftGroundPosition(call, shot.launchTick)
                .ToIntVec3().ClampInsideMap(map).ToVector3Shifted();
            Effects.PlayCue("SD_PodsFire", map, origin);
            if (rush) Effects.PlayCue("SD_PodsRush", map, origin);
        }

        static void ReportHit(SDAirstrikeBomb rocket, IntVec3 cell)
        {
            // Both backends call Terminal before Contact. The first real hit
            // from either rail owns this beat, even after a save or interception.
            var plan = SDService.Registry?.GetCall(rocket.Visual?.callId ?? -1)?.airstrike;
            int i = rocket.shotIndex;
            if (plan == null || (uint)i >= ShotCount || plan.shots.Count != ShotCount
                || plan.shots[i].projectileId != rocket.thingIDNumber
                || plan.shots[i].state != EagleAirstrikeShotState.Impacted
                || plan.shots[i ^ 1].state == EagleAirstrikeShotState.Impacted) return;
            string cue = i < 2 ? "SD_PodsHitFirst" : i < 4 ? "SD_PodsHitMiddle" : "SD_PodsHitLast";
            Effects.PlayCue(cue, rocket.Map, cell.ToVector3Shifted());
        }

        // Native overhead interception and roof handling have already run.
        // Resolve the penetrator only in the actual contact cell. Never apply
        // damage to a saved target which has moved away since launch.
        internal static void Contact(SDAirstrikeBomb rocket, IntVec3 cell, Thing owner)
        {
            try { ReportHit(rocket, cell); }
            catch (Exception e) { Log.Error("[SuperDestroyer] Rocket impact audio failed: " + e); }
            Map map = rocket.Map;
            Thing hit = cell.GetEdifice(map);
            if (hit == null)
            {
                foreach (var t in cell.GetThingList(map))
                    if (t is Pawn pawn && !pawn.Dead && (hit == null || pawn.thingIDNumber < hit.thingIDNumber))
                        hit = pawn;
            }
            if (hit == null || hit.Destroyed || (!(hit is Pawn) && (!hit.def.useHitPoints || !hit.def.destroyable))) return;
#if SD_CE
            const float penetration = 700f;
#else
            const float penetration = 6f;
#endif
            var damage = new DamageInfo(DamageDefOf.Bullet, 325, penetration,
                (rocket.Visual.destination - rocket.Visual.source).Yto0().AngleFlat(), owner, null,
                rocket.def, DamageInfo.SourceCategory.ThingOrUnknown, hit);
            var entry = new BattleLogEntry_RangedImpact(owner ?? rocket, hit, hit, rocket.def, rocket.def, null);
            Find.BattleLog.Add(entry);
            hit.TakeDamage(damage).AssociateWithLog(entry);
        }

        // Powered flight from the real wing socket. Preserve the aim point
        // and launch instant in the existing saved ballistic record.
        internal static Vector3 At(EagleBombBallistics path, int tick)
        {
            float t = path.ProgressAt(tick);
            float initial = .56f;
            if (path.cellsPerTick > EagleAirstrikes.AircraftCellsPerTick)
            {
                // The last pair has the shortest run. Carry enough forward
                // velocity to leave the pylon even on a foreshortened pass.
                float along = Vector3.Dot(path.destination - path.source, path.direction);
                float lead = (path.cellsPerTick + .45f) * path.flightTicks;
                initial = Mathf.Clamp(lead / Mathf.Max(1f, along), initial, 1f);
            }
            float eased = t * (initial + (1f - initial) * t);
            Vector3 p = Vector3.Lerp(path.source, path.destination, eased);
            return p.WithY(Effects.SignalDrawAltitude);
        }

        internal static void Draw(SDAirstrikeBomb rocket, EagleBombBallistics path)
        {
            if (path == null || rocket.Map != Find.CurrentMap) return;
            Vector3 axis = (path.destination - path.source).Yto0().normalized;
            if (axis.sqrMagnitude < .5f) axis = path.direction;
            Vector3 p = At(path, SDService.Tick);
            EagleBombPresentation.DrawRocket(p, axis, rocket.Map);
            EagleBlastRenderer.RocketMotor(rocket, p - axis * .81f, axis, 3f);
        }
    }
}
