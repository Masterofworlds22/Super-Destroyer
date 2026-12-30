using UnityEngine;

namespace SuperDestroyer
{
    internal static partial class EagleBlastRenderer
    {
        // A bright suspended core and a hollow collar of smoke. The descending
        // trails belong to the actual rounds, including the empty sectors at edges.
        internal static void Airburst(Vector3 point, int seed, int age)
        {
            if (glow == null) Prepare();
            float flash = Bell(age / 4.2f);
            float open = Growth(age / 6f);
            float fade = 1f - Ease(age / 34f);
            try
            {
                float diameter = 1.6f + 6.2f * Growth(age / 8f);
                Sheet(shock, point, diameter, diameter * .56f, 0f, warm, .58f * Bell(age / 7f));
                for (int i = 0; i < 8; i++)
                {
                    int key = seed + 141 * i;
                    Vector3 dir = Dir((i + Unit(key) * .48f) * Tau / 8f);
                    float radius = (.25f + 1.45f * open + .021f * age) * (.65f + .52f * Unit(key + 5));
                    Vector3 p = point + new Vector3(dir.x * radius, 0, dir.z * radius * .56f + .017f * age);
                    float size = (.55f + 1.65f * open) * (.75f + .57f * Unit(key + 2));
                    float angle = Unit(key + 9) * 360f + (i % 2 == 0 ? age : -age);
                    Sheet(smoke, p, size, size, angle, Color.Lerp(new Color(.23f,.21f,.2f), warm, flash), .78f * fade);
                    Sheet(flame, p, size * .68f, size, angle, gold, .94f * Bell(age / 7.5f));
                }
                Sheet(glow, point, 10f, 7f, 0, ember, 1.8f * flash);
                Sheet(glow, point, 4.5f, 3.7f, 0, warm, 3f * flash);
                Sheet(glow, point, 8f, .32f, 0, Color.white, 1.85f * Bell(age / 2.4f));
                Sheet(glow, point, 2.4f, 2.7f, 0, Color.white, 2.5f * flash);
            }
            finally { light.Flush(); }
        }
    }
}