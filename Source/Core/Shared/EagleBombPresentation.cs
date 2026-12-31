using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    internal static class EagleBombPresentation
    {
        // RimWorld 1.7's compatibility mesh rebuild can discard all but the
        // first submesh. These three tiny, cached layers are independent.
        static Mesh silhouette, casing, stripe, rocket;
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

        internal static void DrawRocket(Vector3 nose, Vector3 axis, Map map)
        {
            if (silhouette == null) Prepare();
            if (rocket == null)
                rocket = Polygon("SD_110mm", new Vector2(0, 0), new Vector2(-.11f, .30f),
                    new Vector2(-.11f, .87f), new Vector2(-.22f, 1.12f), new Vector2(.22f, 1.12f),
                    new Vector2(.11f, .87f), new Vector2(.11f, .30f));
            var facing = Quaternion.AngleAxis((-axis).AngleFlat(), Vector3.up);
            var at = nose.WithY(Effects.SignalDrawAltitude + .004f);
            var tint = Tint(map);
            DrawLayer(rocket, Matrix4x4.TRS(at, facing, Vector3.one), outline, new Color(.08f, .09f, .10f) * tint);
            DrawLayer(rocket, Matrix4x4.TRS(at - axis * .08f, facing, new Vector3(.67f, 1, .89f)),
                body, new Color(.84f, .85f, .80f) * tint);
            DrawLayer(stripe, Matrix4x4.TRS(at, facing, new Vector3(.31f, 1, 1.13f)), band, goldStripe * tint);
        }

        static readonly Color goldStripe = new Color(1f, .71f, .14f);
        internal static void Draw(Vector3 nose, Vector3 aft, Map map, bool smoke = false, bool cluster = false, bool gas = false, bool napalm = false)
        {
            if (silhouette == null) Prepare();
            var matrix = Matrix4x4.TRS(nose.WithY(Effects.SignalDrawAltitude + .004f),
                Quaternion.AngleAxis(aft.AngleFlat(), Vector3.up), cluster ? new Vector3(.65f, 1f, 1.38f) : smoke ? new Vector3(.63f, 1f, 1.24f) : new Vector3(.75f, 1f, 1.45f));
            Color tint = Tint(map);
            DrawLayer(silhouette, matrix, outline, new Color(.13f, .14f, .12f) * tint);
            DrawLayer(casing, matrix, body, (napalm ? new Color(.35f, .38f, .33f) : gas ? new Color(.37f, .44f, .25f) : cluster ? new Color(.43f, .46f, .49f) : smoke ? new Color(.56f, .63f, .71f) : new Color(.62f, .66f, .46f)) * tint);
            DrawLayer(stripe, matrix, band, (napalm ? new Color(1f, .31f, .08f) : gas ? new Color(.84f, 1f, .21f) : cluster ? new Color(1f, .59f, .1f) : smoke ? Color.white : new Color(1f, .84f, .24f)) * tint);
        }
    }
}
