using System;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // This is presentation state only. Native CE acquisition and shooting keep
    // their complete legal target area; the idle sector never filters targets.
    public sealed class SentryIdleScanState : IExposable
    {
        public bool initialized;
        public float forwardAngle;
        public int direction = 1;
        public int pauseRemaining;
        public bool wasIdle, returning;

        public void ExposeData()
        {
            Scribe_Values.Look(ref initialized, "initialized");
            Scribe_Values.Look(ref forwardAngle, "forwardAngle");
            Scribe_Values.Look(ref direction, "direction", 1);
            Scribe_Values.Look(ref pauseRemaining, "pauseRemaining");
            Scribe_Values.Look(ref wasIdle, "wasIdle");
            Scribe_Values.Look(ref returning, "returning");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (float.IsNaN(forwardAngle) || float.IsInfinity(forwardAngle))
                { initialized = false; forwardAngle = 0; }
                else forwardAngle = Mathf.Repeat(forwardAngle, 360f);
                direction = direction < 0 ? -1 : 1;
                pauseRemaining = Mathf.Clamp(pauseRemaining, 0, SentryIdleScan.PauseTicks);
            }
        }
    }

    public static class SentryIdleScan
    {
        // Forty-five degrees total, centered on the original throw heading.
        // Retain the old calm idle turn rate and hold each endpoint for1second.
        public const float HalfArc = 22.5f;
        public const float DegreesPerTick = .35f;
        public const int PauseTicks = 60;
        const float Epsilon = .001f;

        public static SentryIdleScanState Create(Vector3 heading, float fallbackAim)
        {
            var state = new SentryIdleScanState();
            Ensure(ref state, heading, fallbackAim);
            return state;
        }

        // Called once at delivery/spawn. Missing legacy state can recover its
        // original call heading; when that history is gone, use the saved aim
        // once. Existing saved forward/scan progress is never reinitialized.
        public static void Ensure(ref SentryIdleScanState state, Vector3 heading, float fallbackAim)
        {
            if (state == null) state = new SentryIdleScanState();
            if (state.initialized) return;
            heading.y = 0;
            float forward = heading.sqrMagnitude > .000001f && Finite(heading.x) && Finite(heading.z)
                ? heading.AngleFlat() : Finite(fallbackAim) ? fallbackAim : 0f;
            state.forwardAngle = Mathf.Repeat(forward, 360f);
            state.direction = 1;
            state.pauseRemaining = 0;
            state.wasIdle = false;
            state.returning = false;
            state.initialized = true;
        }

        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        public static void NotifyBusy(SentryIdleScanState state)
        {
            if (state != null) state.wasIdle = false;
        }

        // One bounded visual turn per actual idle tick; no target queries,
        // new objects, clock changes, ammo changes, or per-tick collections.
        public static float NextAim(SentryIdleScanState state, float currentAim)
        {
            if (state == null || !state.initialized)
                throw new InvalidOperationException("Sentry idle scan must be initialized at delivery/spawn.");
            currentAim = Finite(currentAim) ? Mathf.Repeat(currentAim, 360f) : state.forwardAngle;
            if (!state.wasIdle)
            {
                state.wasIdle = true;
                state.returning = true;
                state.pauseRemaining = 0;
            }
            float offset = Mathf.DeltaAngle(state.forwardAngle, currentAim);
            if (state.returning || Mathf.Abs(offset) > HalfArc + Epsilon)
            {
                float nearestOffset = Mathf.Clamp(offset, -HalfArc, HalfArc);
                float nearest = state.forwardAngle + nearestOffset;
                float returned = Mathf.MoveTowardsAngle(currentAim, nearest, DegreesPerTick);
                state.returning = Mathf.Abs(Mathf.DeltaAngle(returned, nearest)) > Epsilon;
                if (!state.returning && Mathf.Abs(nearestOffset) >= HalfArc - Epsilon)
                {
                    state.direction = nearestOffset > 0 ? -1 : 1;
                    state.pauseRemaining = PauseTicks;
                }
                return Mathf.Repeat(returned, 360f);
            }
            if (state.pauseRemaining > 0)
            {
                state.pauseRemaining--;
                return currentAim;
            }
            float endpoint = state.forwardAngle + state.direction * HalfArc;
            float next = Mathf.MoveTowardsAngle(currentAim, endpoint, DegreesPerTick);
            if (Mathf.Abs(Mathf.DeltaAngle(next, endpoint)) <= Epsilon)
            {
                state.direction = -state.direction;
                state.pauseRemaining = PauseTicks;
            }
            return Mathf.Repeat(next, 360f);
        }
    }
}
