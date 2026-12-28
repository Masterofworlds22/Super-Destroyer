using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // The fleet is already travelling when the destination view opens.
    // Integrate a smooth reduction in speed after the initial coast. Distance,
    // speed and acceleration join continuously at both ends of braking.
    public static class ExpeditionArrival
    {
        public const int CoastTicks = 42;
        const int BrakeTicks = ShipThrust.ArrivalTicks - CoastTicks;

        public static float Remaining(int age)
        {
            const float duration = CoastTicks + BrakeTicks * .5f;
            if (age <= CoastTicks) return 1f - Mathf.Max(0, age) / duration;
            float left = Mathf.Clamp01((ShipThrust.ArrivalTicks - age) / (float)BrakeTicks);
            return BrakeTicks * left * left * left * (1f - .5f * left) / duration;
        }

        public static Vector3 Center(Map map, int slot, int age)
        {
            Vector3 forward = Effects.OrbitForward(slot);
            float span = Mathf.Abs(forward.x) > .5f ? map.Size.x : map.Size.z;
            return Effects.OrbitSource(map, slot) - forward * ((span * .5f + 40f) * Remaining(age));
        }

        // Reduce the long blue plumes into the existing idle bulbs. No
        // ignition or FTL burst on an already active ship.
        public static float Drive(int age)
            => 1f - Mathf.SmoothStep(0f, 1f, (age - CoastTicks) / 100f);
    }
}
