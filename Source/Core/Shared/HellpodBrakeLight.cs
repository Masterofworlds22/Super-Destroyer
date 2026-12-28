using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentryPresentation
    {
        internal const string BrakingArt = "Things/Sentries/PodBraking";
        static Material brakeLight;

        internal static float BrakePower(Thing_SDSentryDelivery pod, float clipBottom)
        {
            if (!pod.Braking || !(pod.Art?.thrusters?.Count > 0)) return 0f;
            float stop = Mathf.SmoothStep(0, 1, (pod.impactTick - SDService.Tick) * .25f);
            return pod.RetroIntensity * stop * Mathf.SmoothStep(0, 1, (clipBottom - .56f) / .06f);
        }

        // Reflect the firing jets off the recessed side panels. Sample the
        // braking art during its one normal decode, before the CPU copy goes
        // away. Bake a single mipmapped additive pass in the same UV space.
        static void PrepareBrakeLight(Color32[] paint, int width, int height)
        {
            if (brakeLight != null) return;
            const int n = 512;
            var pixels = new Color32[n * n];
            for (int y = 244; y < 368; y++)
            for (int i = 160; i < 244; i++)
            {
                // Top-left design pixels on the 1024 plate, folded at the center.
                float u = i * 2 + 1, v = y * 2 + 1;
                float side = Mathf.Clamp01((v - 500f) / 44f) * Mathf.Clamp01((720f - v) / 42f);
                float bevel = 423f + .14f * (v - 633f);
                // The big front plate is shielded. Pick out its narrow bevel
                // and the lower chamfer facing the exhaust.
                float face = .19f + .81f * Mathf.SmoothStep(0, 1, (bevel + 11f - u) / 12f);
                float edge = Mathf.Max(0, 1f - Mathf.Abs(u - bevel - 7f) / 6f);
                float lip = 591f + 1.38f * (u - 393f);
                float hot = Mathf.Exp(-Mathf.Abs(v - lip) * .14f) * Mathf.Clamp01((417f-u)/15f);
                float x = (u - 389f - .12f * (v - 600f)) / 46f;
                float z = (v - 611f) / 63f;
                float intensity = side * Mathf.Exp(-x*x - z*z) * (.49f * face + .32f * edge + .75f * hot);
                if (intensity < .002f) continue;
                for (int s = 0; s < 2; s++)
                {
                    int col = s == 0 ? i : n - 1 - i;
                    int px = (2 * col + 1) * width / (2 * n);
                    int py = height - 1 - (2 * y + 1) * height / (2 * n);
                    Color32 surface = paint[py * width + px];
                    float light = intensity * (surface.a / 255f) * Mathf.Clamp01(surface.r / 75f);
                    pixels[(n - 1 - y) * n + col] = new Color(light, light * (.37f + .20f * hot), .095f * light, 1f);
                }
            }
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, true, false) {
                name = "SD_HellpodBrakeLight", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear
            };
            tex.SetPixels32(pixels);
            tex.Apply(true, true);
            brakeLight = new Material(ShaderDatabase.MoteGlow) {
                name = tex.name, mainTexture = tex, color = Color.white, renderQueue = ShipPresentation.HullRenderQueue - 9
            };
        }
    }
}
