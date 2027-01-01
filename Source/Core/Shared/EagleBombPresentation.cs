using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    internal static class EagleBombPresentation
    {
        // RimWorld 1.7's compatibility mesh rebuild can discard all but the
        // first submesh. These three tiny, cached layers are independent.
        static Mesh silhouette, casing, stripe;
        static Material outline, body, band;
        static readonly MaterialPropertyBlock paint = new MaterialPropertyBlock();

        // Keep changes in sky color and time of day visible on small airborne
        // details. The Eagle, its exhaust and the rest of the map are untouched.
        internal static Color Tint(Map map)
            => Color.Lerp(SDMapLighting.AmbientTintFor(map), Color.white, .18f);

        static Material Layer(string name, int order) => new Material(ShaderDatabase.TransparentPostLight)
        {
            name = name, mainTexture = BaseContent.WhiteTex,
            color = Color.white, renderQueue = Effects.SignalRenderQueue + order
        };

        static Mesh Polygon(string name, params Vector2[] points)
        {
            var vertices = new Vector3[points.Length + 1];
            var triangles = new int[points.Length * 3];
            for (int i = 0; i < points.Length; i++)
            {
                vertices[i+1] = new Vector3(points[i].x, 0, points[i].y);
                vertices[0] += vertices[i+1];
                triangles[3*i] = 0;
                triangles[3*i+1] = i + 1;
                triangles[3*i+2] = (i + 1) % points.Length + 1;
            }
            vertices[0] /= points.Length;
            var mesh = new Mesh { name = name, vertices = vertices, triangles = triangles };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        static void Prepare()
        {
            silhouette = Polygon("SD_AirstrikeShell",
                new Vector2(0, 0), new Vector2(-.32f, .15f), new Vector2(-.38f, .56f),
                new Vector2(-.24f, .8f), new Vector2(-.5f, 1f), new Vector2(.5f, 1f),
                new Vector2(.24f, .8f), new Vector2(.38f, .56f), new Vector2(.32f, .15f));
            casing = Polygon("SD_AirstrikePaint",
                new Vector2(0, .055f), new Vector2(-.255f, .18f), new Vector2(-.30f, .55f),
                new Vector2(-.16f, .79f), new Vector2(.16f, .79f), new Vector2(.30f, .55f), new Vector2(.255f, .18f));
            stripe = Polygon("SD_AirstrikeStripe",
                new Vector2(-.273f, .30f), new Vector2(-.29f, .43f), new Vector2(.29f, .43f), new Vector2(.273f, .30f));
            outline = Layer("SD_AirstrikeBombOutline", 1);
            body = Layer("SD_AirstrikeBombBody", 2);
            band = Layer("SD_AirstrikeBombBand", 3);
        }

        static void DrawLayer(Mesh mesh, Matrix4x4 matrix, Material mat, Color color)
        {
            paint.Clear();
            paint.SetColor("_Color", color);
            Graphics.DrawMesh(mesh, matrix, mat, 0, null, 0, paint);
        }

        [StaticConstructorOnStartup]
        static class Ordnance
        {
            internal static readonly Material rocket = Scan("110"), cluster = Scan("ClusterCase"),
                gas = Scan("GasCase"), smoke = Scan("SmokeCase"), napalm = Scan("NapalmCase");

            static Material Scan(string type)
            {
                Material m = Layer("SD_Eagle" + type, 2);
                m.mainTexture = ContentFinder<Texture2D>.Get("Effects/Eagle" + type);
                return m;
            }
        }

        // Scans face up and have transparent margins. Register the tip,
        // preserving the projectile's flight path, depth and lighting.
        static void DrawRound(Vector3 nose, Vector3 forward, float length, float coverage, Material image, Map map)
        {
            Vector3 center = (nose - forward * (length * .5f)).WithY(Effects.SignalDrawAltitude + .004f);
            float size = length / coverage;
            DrawLayer(MeshPool.plane10, Matrix4x4.TRS(center, Quaternion.AngleAxis(forward.AngleFlat(), Vector3.up),
                new Vector3(size, 1, size)), image, Tint(map));
        }

        internal static void DrawRocket(Vector3 nose, Vector3 axis, Map map)
            => DrawRound(nose, axis, 1.12f, 456f / 512f, Ordnance.rocket, map);

        internal static void Draw(Vector3 nose, Vector3 aft, Map map, bool smoke = false, bool cluster = false, bool gas = false, bool napalm = false)
        {
            if (gas || napalm || smoke || cluster)
            {
                var image = gas ? Ordnance.gas : napalm ? Ordnance.napalm : cluster ? Ordnance.cluster : Ordnance.smoke;
                DrawRound(nose, -aft, cluster ? 1.38f : napalm ? 1.45f : 1.24f, 449f / 512f, image, map);
                return;
            }
            if (silhouette == null) Prepare();
            var matrix = Matrix4x4.TRS(nose.WithY(Effects.SignalDrawAltitude + .004f),
                Quaternion.AngleAxis(aft.AngleFlat(), Vector3.up), new Vector3(.75f, 1f, 1.45f));
            Color tint = Tint(map);
            DrawLayer(silhouette, matrix, outline, new Color(.13f, .14f, .12f) * tint);
            DrawLayer(casing, matrix, body, new Color(.62f, .66f, .46f) * tint);
            DrawLayer(stripe, matrix, band, new Color(1f, .84f, .24f) * tint);
        }
    }
}
