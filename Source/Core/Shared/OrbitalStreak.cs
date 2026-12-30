using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Draw-only. The saved compactShell flag selects this effect on both backends.
    // The muzzle limits the illuminated length. Smoke still ages on simulation ticks.
    internal static class OrbitalStreak
    {
        const float Length = 6.4f;
        static Mesh taper;
        static Material glow, filament, tip;

        static Material Layer(string name, Color color, int order)
            => new Material(ShaderDatabase.TransparentPostLight) {
                name = name, mainTexture = ContentFinder<Texture2D>.Get("Effects/Beam"),
                color = color, renderQueue = Effects.SignalRenderQueue + order
            };

        static void Prepare()
        {
            float[] z = { 0f, .055f, .27f, .66f, 1f };
            float[] radius = { .34f, .5f, .38f, .19f, 0f };
            var vertices = new Vector3[2 * z.Length];
            var uv = new Vector2[vertices.Length];
            var indices = new int[6 * (z.Length - 1)];
            for (int row = 0; row < z.Length; row++)
            {
                int i = row * 2;
                vertices[i] = new Vector3(-radius[row], 0f, z[row]);
                vertices[i+1] = new Vector3(radius[row], 0f, z[row]);
                uv[i] = new Vector2(0f, z[row]);
                uv[i+1] = new Vector2(1f, z[row]);
                if (row == 0) continue;
                int n = (row-1) * 6;
                indices[n] = i-2; indices[n+1] = i; indices[n+2] = i-1;
                indices[n+3] = i-1; indices[n+4] = i; indices[n+5] = i+1;
            }
            taper = new Mesh { name = "SD_OrbitalStreak", vertices = vertices, uv = uv, triangles = indices };
            taper.RecalculateNormals();
            taper.RecalculateBounds();
            glow = Layer("SD_StreakAmber", new Color(1f, .35f, .045f, .84f), 1);
            filament = Layer("SD_StreakGold", new Color(1f, .75f, .32f, 1f), 2);
            tip = Layer("SD_StreakWhite", new Color(1f, .99f, .84f, 1f), 3);
        }

        internal static void Draw(Vector3 head, Vector3 aft, float travelled)
        {
            Paint(head, aft, Mathf.Min(Length, travelled), 1f);
        }

        internal static void Gatling(Vector3 head, Vector3 aft, float travelled)
        {
            Paint(head, aft, Mathf.Min(6f, travelled), .68f);
        }

        internal static void Airburst(Vector3 head, Vector3 aft, float travelled)
        {
            Paint(head, aft, Mathf.Min(3.35f, travelled), .54f);
        }

        internal static void Strafe(Vector3 head, Vector3 aft, float travelled)
        {
            Paint(head, aft, Mathf.Min(6f, travelled), .60f);
        }

        static void Paint(Vector3 head, Vector3 aft, float length, float width)
        {
            if (length < .001f) return;
            if (taper == null) Prepare();
            Vector3 point = head.WithY(Effects.SignalDrawAltitude + .004f);
            Quaternion angle = Quaternion.AngleAxis(aft.AngleFlat(), Vector3.up);
            Graphics.DrawMesh(taper, Matrix4x4.TRS(point, angle, new Vector3(.89f * width, 1f, length)), glow, 0);
            Graphics.DrawMesh(taper, Matrix4x4.TRS(point, angle, new Vector3(.35f * width, 1f, length * .87f)), filament, 0);
            Graphics.DrawMesh(taper, Matrix4x4.TRS(point, angle, new Vector3(.21f * width, 1f, length * .41f)), tip, 0);
        }
    }
}
