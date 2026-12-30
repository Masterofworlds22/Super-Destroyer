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
        internal const int FlightTicks = 24, ShotCount = 6, PassDelay = 68;
        // A short ripple between rails keeps each CE explosion independent.
        internal static int Offset(int i) => i / 2 * 14 + i % 2 * 5;
        internal static float SearchRadius => StratagemDef.For(StratagemKind.RocketPods).footprintRadius;
        internal static float HazardRadius => SearchRadius + 1f + 4f;

        internal static void Prepare(CallRecord call, Vector3 heading)
        {
            var plan = call.airstrike = new EagleAirstrikeState
            {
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
            float side = (i & 1) == 0 ? -1f : 1f;
            shot.source += right * (side * (76f / 512f) * Effects.EagleSpriteSize) + forward * .44f;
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
            if ((i & 1) != 0)
            {
                // Snap one axis, then rotate it. Independent rounding would
                // put a side round on top of the forward round at 45 degrees.
                IntVec3 ahead = Mathf.Abs(forward.x) > Mathf.Abs(forward.z)
                    ? new IntVec3(forward.x > 0 ? 1 : -1, 0, 0)
                    : new IntVec3(0, 0, forward.z > 0 ? 1 : -1);
                IntVec3 flank = new IntVec3(ahead.z, 0, -ahead.x);
                center += i == 1 ? flank : i == 3 ? new IntVec3(-flank.x, 0, -flank.z) : ahead;
            }
            shot.destination = center.ToVector3Shifted();
            if (i + 1 == plan.shots.Count) call.target = null;
        }

        internal static void Report(CallRecord call, EagleAirstrikeShot shot, Map map)
        {
            // One report per pair, including the case where only the second
            // missile is valid. Earlier launch ticks survive a save/reload.
            if ((shot.index & 1) != 0 && call.airstrike.shots[shot.index - 1].launchTick >= 0) return;
            call.airstrike.releaseAudioIssued = true;
            Vector3 origin = EagleAirstrikes.AircraftGroundPosition(call, shot.launchTick);
            Effects.PlayCue("SD_PodsFire", map, origin.ToIntVec3().ClampInsideMap(map).ToVector3Shifted());
        }

        // Native overhead interception and roof handling have already run.
        // Resolve the penetrator only in the actual contact cell. Never apply
        // damage to a saved target which has moved away since launch.
        internal static void Contact(SDAirstrikeBomb rocket, IntVec3 cell, Thing owner)
        {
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
            float eased = t * (.56f + .44f * t);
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
            EagleBlastRenderer.RocketMotor(rocket, p - axis * .74f, axis, 3f);
        }
    }
}
