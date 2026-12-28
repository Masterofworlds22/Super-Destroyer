using System;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Saved presentation trajectory. CE retains the beacon-centered collision
    // and blast solution; this projection carries the aircraft's momentum.
    // A later Airstrike conversion can use the same trajectory per bomb.
    public sealed class EagleBombBallistics : IExposable
    {
        public int releaseTick, flightTicks;
        public float cellsPerTick;
        public Vector3 direction, destination, source, skyProjection;

        public static EagleBombBallistics Create(int tick, int duration, float speed,
            Vector3 heading, Vector3 target, Vector3 release)
        {
            Vector3 forward = heading.Yto0().normalized;
            if (forward.sqrMagnitude < .5f) forward = Vector3.forward;
            int ticks = Math.Max(1, duration);
            float velocity = Mathf.Max(0f, speed);
            Vector3 start = target.Yto0() - forward * velocity * ticks;
            return new EagleBombBallistics { releaseTick = tick, flightTicks = ticks,
                cellsPerTick = velocity, direction = forward, destination = target.Yto0(),
                source = release, skyProjection = (release - start).Yto0() };
        }
        public float ProgressAt(int tick) => Mathf.Clamp01((tick - releaseTick) / (float)Math.Max(1, flightTicks));
        public Vector3 GroundAt(int tick)
            => destination - direction * cellsPerTick * Math.Max(1, flightTicks) * (1f - ProgressAt(tick));
        public Vector3 PositionAt(int tick)
        {
            float progress = ProgressAt(tick);
            // Zero initial downward velocity, constant horizontal momentum,
            // constant projected gravity: z_height(t)=h*(1-t*t).
            return (GroundAt(tick) + skyProjection * (1f - progress * progress)).WithY(Effects.SignalDrawAltitude);
        }
        public Vector3 VelocityAt(int tick)
            => direction * cellsPerTick - skyProjection * (2f * ProgressAt(tick) / Math.Max(1, flightTicks));
        public Vector3 AftAt(int tick)
        {
            Vector3 aft = -VelocityAt(tick).Yto0().normalized;
            return aft.sqrMagnitude < .5f ? -direction : aft;
        }
        public void ExposeData()
        {
            Scribe_Values.Look(ref releaseTick, "releaseTick"); Scribe_Values.Look(ref flightTicks, "flightTicks", 120);
            Scribe_Values.Look(ref cellsPerTick, "cellsPerTick"); Scribe_Values.Look(ref direction, "direction");
            Scribe_Values.Look(ref destination, "destination"); Scribe_Values.Look(ref source, "source");
            Scribe_Values.Look(ref skyProjection, "skyProjection");
        }
    }
}
