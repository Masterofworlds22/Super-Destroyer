using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static class FtlArrival
    {
        // At 60 Hz the reference crosses the frame in two samples. The ship
        // is already braking when the engines brighten. No pre-service shadow.
        public const int TravelTicks = 6;
        public const int GlowTicks = 25;

        public static Vector3 Center(Map map, int slot, int age)
        {
            Vector3 station = Effects.OrbitSource(map, slot);
            if (age >= TravelTicks) return station;
            Vector3 forward = Effects.OrbitForward(slot);
            float offMap = (Mathf.Abs(forward.x) > .5f ? map.Size.x : map.Size.z) * .5f + 40f;
            // Keep the visible pass independent of map size. Only the first,
            // off-map position changes. Freeze the same pose on interruption.
            float distance = age <= 0 ? offMap : age == 1 ? 46f : age == 2 ? 17f
                : age == 3 ? 1.45f : age == 4 ? .45f : .10f;
            return station - forward * distance;
        }

        public static float Bloom(int age)
        {
            if (age < 2 || age >= GlowTicks) return 0f;
            float rise = Mathf.InverseLerp(2f, 5f, age);
            float decay = Mathf.InverseLerp(GlowTicks, 5f, age);
            return rise * decay * decay;
        }
    }
}
