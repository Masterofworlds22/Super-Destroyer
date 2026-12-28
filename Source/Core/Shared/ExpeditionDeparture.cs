using UnityEngine;

namespace SuperDestroyer
{
    // New fleets share one ignition. Saved 0.4.84 flights can still carry
    // an offset for individual escorts, including a delayed engine start.
    public static class ExpeditionDeparture
    {
        public const int EscortSpacing = 11;
        const int RunUp = 102;

        // Twice-integrated smoothstep thrust. Both speed and acceleration
        // match at full power. There is no braking at the edge of the map.
        static float Distance(float u)
        {
            if (u < 1f) return u * u * u * u * (.25f - .1f * u);
            float v = u - 1f;
            return .15f + .5f * v + .5f * v * v;
        }

        public static float Progress(int age, int delay)
        {
            if (age <= delay) return 0f;
            float duration = ShipThrust.DepartureTicks - delay;
            // Continue into the off-map clearance interval so the exhaust
            // clears the frame before the world view opens.
            int elapsed = Mathf.Min(age, ShipThrust.DepartureTicks + 60) - delay;
            return Distance(elapsed / (float)RunUp) / Distance(duration / RunUp);
        }

        public static float Throttle(int sinceIgnition)
            => Mathf.SmoothStep(0f, 1f, sinceIgnition / (float)RunUp);

        public static float Ignition(int sinceIgnition)
            => Mathf.SmoothStep(0f, 1f, sinceIgnition / 11f)
             * (1f - Mathf.SmoothStep(0f, 1f, (sinceIgnition - 11) / 46f));
    }
}
