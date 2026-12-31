using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentryPresentation
    {
        [StaticConstructorOnStartup]
        static class StaticArt
        {
            internal static readonly Material vapor = Layer("FieldVapor", 1);
            internal static readonly Material filament = Layer("FieldArc", 2);
            static Material Layer(string texture, int order) => new Material(ShaderDatabase.TransparentPostLight) {
                name = "SD_" + texture,
                mainTexture = ContentFinder<Texture2D>.Get("Effects/" + texture),
                renderQueue = (MatBases.LightOverlay?.renderQueue ?? 3100) + order
            };
        }

        // The footprint is gameplay information. Draw only over accessible cells,
        // with a sparse lattice of drifting wisps and short electrical filaments.
        internal static void DrawStaticField(SDStaticField field, Map map, int now)
        {
            int age = now - field.started;
            float strength = Mathf.Clamp01((field.until - now) / 45f);
            var view = Find.CameraDriver.CurrentViewRect.ExpandedBy(4);
            float altitude = AltitudeLayer.MoteOverhead.AltitudeFor();
            foreach (var cell in field.cells)
            {
                int dx = cell.x - field.center.x, dz = cell.z - field.center.z;
                if ((dx + dz / 3) % 3 != 0 || dz % 3 != 0 || !view.Contains(cell) || cell.Fogged(map)) continue;
                int noise = unchecked((dx * 73856093 ^ dz * 19349663 ^ field.callId * 12347) & 65535);
                float distance = Mathf.Sqrt(dx * dx + dz * dz);
                float front = Mathf.Clamp01(1f + age * 1.3f - distance);
                float flash = Mathf.Clamp01(1f - Mathf.Abs(age - distance * 1.15f) / 14f);
                float t = age * .021f + noise;
                var point = cell.ToVector3Shifted().WithY(altitude);
                point.x += Mathf.Sin(t) * .53f;
                point.z += Mathf.Cos(t * .6f) * .39f;
                float width = Mathf.Min(6f + Mathf.Sin(t * .5f), 3.5f + field.radius - distance);
                if (field.gasSource != null)
                {
                    var gas = Color.Lerp(new Color(.22f, .51f, .055f), new Color(.81f, .88f, .16f), .5f + .48f * Mathf.Sin(t * .59f));
                    gas.a = strength * front * (.275f + .24f * flash);
                    Plane(StaticArt.vapor, point, noise % 360 + age * .13f, new Vector3(width * 1.2f, 1f, width), gas);
                    point.x += .8f * Mathf.Cos(t);
                    point.z += .35f * Mathf.Sin(t) + .6f;
                    Plane(StaticArt.vapor, point, 32f * Mathf.Cos(t * .55f), new Vector3(width * .82f, 1f, width * .42f),
                        new Color(.92f, .96f, .49f, gas.a * .53f));
                    continue;
                }
                var tint = Color.Lerp(new Color(.48f, .35f, .92f), new Color(.54f, .82f, 1f), .5f + .4f * Mathf.Cos(t));
                tint.a = strength * front * (.39f + .23f * flash);
                Plane(StaticArt.vapor, point, noise % 360 + 4f * Mathf.Sin(t), new Vector3(width, 1f, width), tint);
                int phase = (age + noise) % 93;
                if (phase < 8 || (flash > .6f && noise % 3 == 0))
                {
                    float alpha = Mathf.Max(flash, 1f - phase * .125f) * strength * front;
                    Plane(StaticArt.filament, point, noise % 180 + (age + noise) / 93 * 67,
                        new Vector3(width * .74f, 1f, width * .48f), new Color(.87f, .96f, 1f, alpha));
                }
            }
        }
    }
}
