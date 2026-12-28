using System.Collections.Generic;
using UnityEngine;

namespace SuperDestroyer
{
    // Work in well-local (X,Z). Everything above the opening can project
    // across the rear wall. Below that, follow the inner face of the collar.
    public static class HellpodAperture
    {
        // PodGroundCollar, 1024px. Distance from center and source row,
        // from the front midpoint to the right shoulder. The two short
        // recesses trace the painted latches. Mirror for the other side.
        static readonly Vector2[] edge = {
            new Vector2(0f, 615.25f), new Vector2(10f, 614.9f), new Vector2(21.5f, 613.75f),
            new Vector2(22.5f, 607.75f), new Vector2(24f, 605.75f), new Vector2(26f, 604.75f),
            new Vector2(32f, 603.75f), new Vector2(44f, 601f), new Vector2(47.5f, 601.5f),
            new Vector2(49.5f, 602.75f), new Vector2(52.25f, 605.7f), new Vector2(60.5f, 602.5f),
            new Vector2(70.5f, 597.6f), new Vector2(78.5f, 592.75f), new Vector2(83.75f, 588.8f),
            new Vector2(84.5f, 583f), new Vector2(86f, 581f), new Vector2(89f, 578.8f),
            new Vector2(97f, 571.8f), new Vector2(99f, 571.25f), new Vector2(102.5f, 570.95f),
            new Vector2(108.5f, 565.25f), new Vector2(112.5f, 559.65f), new Vector2(116.5f, 553.2f),
            new Vector2(118.5f, 549.3f), new Vector2(120.5f, 542.8f), new Vector2(121.6f, 535.5f),
            new Vector2(122f, 521.5f), new Vector2(122.2f, 509f)
        };
        static int Segments => 2 * (edge.Length - 1);
        static readonly Dictionary<(Vector2 center, Vector2 across, Vector2 up, float left, float bottom, float top), Mesh> meshes = new();
        static readonly Vector2[] front = new Vector2[Segments + 1];
        static HellpodArtExtension registered;

        static void Register(HellpodArtExtension art)
        {
            if (registered == art) return;
            foreach (Mesh mesh in meshes.Values)
                if (mesh != null) Object.Destroy(mesh);
            meshes.Clear();
            registered = art;
            float unit = (art.groundTopDrawSize > 0 ? art.groundTopDrawSize : 3.703703704f) / 1024f;
            for (int i = 0; i <= Segments; i++)
            {
                int column = i - Segments / 2;
                Vector2 point = edge[Mathf.Abs(column)];
                float x = 512f + (column < 0 ? -point.x : point.x);
                float y = point.y;
                front[i] = new Vector2(x - 1024 * art.groundWellOriginUV.x,
                    1024 * art.groundWellOriginUV.y - y) * unit;
            }
        }

        // Enough travel to put the highest painted pixel below the nearest
        // point on the lip, including a small margin for texture filtering.
        public static float StowedDepth(HellpodArtExtension art)
        {
            Register(art);
            return .02f - front[Segments / 2].y;
        }

        // The caller supplies local poses only. The finite lift and lowering
        // ticks share cached geometry across all calls, map cells and zooms.
        public static void Draw(HellpodArtExtension art, Material material, MaterialPropertyBlock paint,
            Vector3 well, Vector2 center, Vector2 across, Vector2 up, float left = 0, float bottom = 0, float top = 1)
        {
            if (material == null || left >= 1f || bottom >= top) return;
            if (art == null) return;
            Register(art);
            var key = (center, across, up, left, bottom, top);
            if (!meshes.TryGetValue(key, out Mesh mesh))
                meshes[key] = mesh = Cut(center, across, up, left, bottom, top);
            if (mesh != null)
                Graphics.DrawMesh(mesh, Matrix4x4.Translate(well), material, 0, null, 0, paint);
        }

        // Clip in UV space so a sideways weapon, the lower tip of the
        // upright flag and an angled sentry base all use the same rim.
        static Mesh Cut(Vector2 center, Vector2 across, Vector2 up, float left, float bottom, float top)
        {
            float det = across.x * up.y - across.y * up.x;
            if (Mathf.Abs(det) < .000001f) return null;
            Vector2 UV(Vector2 p)
            {
                Vector2 d = p - center;
                return new Vector2(.5f + (d.x * up.y - d.y * up.x) / det,
                    .5f + (across.x * d.y - across.y * d.x) / det);
            }
            var vertices = new List<Vector3>(4 * Segments + 8);
            var uv = new List<Vector2>(4 * Segments + 8);
            var triangles = new List<int>(6 * Segments + 12);
            var polygon = new List<Vector2>(8);
            var clipped = new List<Vector2>(8);
            void Clip(Vector2 normal, float offset)
            {
                if (polygon.Count == 0) return;
                clipped.Clear();
                Vector2 a = polygon[polygon.Count - 1];
                float da = Vector2.Dot(a, normal) - offset;
                foreach (Vector2 b in polygon)
                {
                    float db = Vector2.Dot(b, normal) - offset;
                    if ((da < 0) != (db < 0)) clipped.Add(a + (b-a) * (da / (da-db)));
                    if (db >= 0) clipped.Add(b);
                    a = b; da = db;
                }
                var swap = polygon; polygon = clipped; clipped = swap;
            }
            void AddPolygon()
            {
                if (polygon.Count < 3) return;
                int first = vertices.Count;
                foreach (Vector2 tex in polygon)
                {
                    Vector2 v = center + across * (tex.x - .5f) + up * (tex.y - .5f);
                    vertices.Add(new Vector3(v.x, 0, v.y));
                    uv.Add(tex);
                }
                for (int i = 1; i+1 < polygon.Count; ++i)
                {
                    triangles.Add(first);
                    triangles.Add(first + i);
                    triangles.Add(first + i + 1);
                }
            }
            // Preserve overhang above the well without revealing it below the shoulders.
            polygon.Add(new Vector2(left,top)); polygon.Add(new Vector2(1,top));
            polygon.Add(new Vector2(1,bottom)); polygon.Add(new Vector2(left,bottom));
            if (det < 0) polygon.Reverse();
            Clip(new Vector2(across.y,up.y), front[0].y - center.y + .5f * (across.y + up.y));
            AddPolygon();
            // The latches make the boundary concave. Clip narrow convex
            // strips so no triangle can bridge a latch or cover the rim.
            float shoulder = front[0].y;
            for (int i = 0; i < Segments; ++i)
            {
                Vector2 a = front[i], b = front[i + 1];
                polygon.Clear();
                polygon.Add(UV(new Vector2(a.x, shoulder)));
                polygon.Add(UV(new Vector2(b.x, shoulder)));
                polygon.Add(UV(b));
                polygon.Add(UV(a));
                Clip(Vector2.right, left);
                Clip(Vector2.left, -1);
                Clip(Vector2.up, bottom);
                Clip(Vector2.down, -top);
                AddPolygon();
            }
            if (triangles.Count == 0) return null;
            var result = new Mesh { name = "SD_HellpodAperture" };
            result.vertices = vertices.ToArray();
            result.uv = uv.ToArray();
            result.triangles = triangles.ToArray();
            var normals = new Vector3[vertices.Count];
            for (int i = 0; i < normals.Length; i++) normals[i] = Vector3.up;
            result.normals = normals;
            result.RecalculateBounds();
            return result;
        }
    }
}
