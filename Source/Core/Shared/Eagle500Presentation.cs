using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Same native 256 x 1024 projection and nose pivot in both games. The
    // painted facets are independent meshes, like the smaller Eagle payloads.
    internal static class Eagle500Presentation
    {
        public const float SpriteWidth = .45f, SpriteLength = 1.80f, NoseUvV = 19f / 1024f;
        public static int RenderQueue => Effects.SignalRenderQueue + 1;
        public static Color PaintFor(Map map) => EagleBombPresentation.Tint(map);
        static readonly MaterialPropertyBlock paint = new MaterialPropertyBlock();
        static Layer[] layers;

        sealed class Layer
        {
            public readonly Mesh mesh;
            readonly Mesh[] buried = new Mesh[SettleTicks];
            readonly Vector3[][] profile;
            public readonly Material material;
            public readonly Color color;
            public Layer(string name, int depth, Color color, params Vector3[][] strips)
            {
                profile = strips;
                mesh = Cut(name, 0f);
                material = new Material(ShaderDatabase.TransparentPostLight) {
                    name = name, mainTexture = BaseContent.WhiteTex, color = Color.white,
                    renderQueue = RenderQueue + depth
                };
                this.color = color;
            }

            public Mesh Exposed(int step)
            {
                if (step==0) return mesh;
                return buried[step-1] ??= Cut(mesh.name+"_landed", Depth(step));
            }

            Mesh Cut(string name, float depth)
            {
                // A row gives (left edge, right edge, distance from the top)
                // in source pixels. Multiple strips keep seams out of the fill.
                var verts = new List<Vector3>();
                var tris = new List<int>();
                float limit=(1f-NoseUvV-depth)*1024f;
                foreach (Vector3[] strip in profile)
                {
                    if (strip[0].z>=limit) continue;
                    for (int i = 0; i < strip.Length; ++i)
                    {
                        Vector3 row = strip[i];
                        // Interpolate both edges at the ground. The paint bands and
                        // tail keep their original dimensions above the cut.
                        if (row.z>limit)
                        {
                            var prev=strip[i-1];
                            row=Vector3.Lerp(prev,row,(limit-prev.z)/(row.z-prev.z));
                        }
                        float z = (limit-row.z)/1024f;
                        int j = verts.Count;
                        verts.Add(new Vector3(row.x / 256f - .5f, 0, z));
                        verts.Add(new Vector3(row.y / 256f - .5f, 0, z));
                        if (i == 0) continue;
                        tris.Add(j-2); tris.Add(j-1); tris.Add(j);
                        tris.Add(j); tris.Add(j-1); tris.Add(j+1);
                        if (strip[i].z>=limit) break;
                    }
                }
                var cut = new Mesh { name = name, vertices = verts.ToArray(), triangles = tris.ToArray() };
                cut.RecalculateNormals();
                cut.RecalculateBounds();
                return cut;
            }
        }

        static Vector3 Row(float left, float right, float y) => new Vector3(left, right, y);

        static void Prepare()
        {
            // Outline follows the original art's shoulders, tapered nose and tail.
            // Keep the bands wide enough to survive minification on the map.
            layers = new[] {
                new Layer("SD_500Outline", 0, new Color(.105f,.115f,.095f),
                    new[] { Row(35,221,20), Row(21,235,39), Row(21,235,125), Row(31,225,141),
                        Row(31,225,251), Row(11,245,302), Row(11,245,575), Row(31,225,624),
                        Row(31,225,839), Row(43,213,904), Row(90,166,1005) }),
                new Layer("SD_500Olive", 1, new Color(.615f,.665f,.46f),
                    new[] { Row(49,207,140), Row(49,207,252), Row(30,226,306), Row(30,226,570),
                        Row(49,207,620), Row(49,207,834), Row(61,195,899), Row(102,154,982) }),
                new Layer("SD_500Tail", 1, new Color(.31f,.35f,.29f),
                    new[] { Row(48,208,39), Row(40,216,51), Row(40,216,111), Row(48,208,122) }),
                new Layer("SD_500Shade", 2, new Color(.405f,.46f,.32f),
                    new[] { Row(170,207,267), Row(180,226,306), Row(180,226,570), Row(170,212,606) },
                    new[] { Row(169,207,626),
                        Row(169,207,757) },
                    new[] { Row(169,207,830), Row(157,195,899), Row(134,154,982) }),
                new Layer("SD_500Light", 2, new Color(.795f,.815f,.61f),
                    new[] { Row(50,90,303), Row(46,86,319), Row(46,86,536), Row(55,74,565) },
                    new[] { Row(61,94,629), Row(61,94,748) },
                    new[] { Row(49,94,48), Row(49,94,110) }),
                new Layer("SD_500Trim", 2, new Color(.18f,.205f,.15f),
                    new[] { Row(47,208,244), Row(41,215,267) },
                    new[] { Row(43,213,606), Row(49,207,626) }),
                new Layer("SD_500Gold", 2, new Color(1f,.84f,.24f),
                    new[] { Row(49,125,141), Row(49,84,222) },
                    new[] { Row(131,207,141), Row(172,207,222) },
                    new[] { Row(49,207,757), Row(49,207,830) })
            };
        }

        const int SettleTicks=6;
        static float Depth(int step)
        {
            float remaining=1f-step/(float)SettleTicks;
            return .365f*(1f-remaining*remaining);
        }

        public static void Draw(Vector3 nose, Vector3 aft, Map map, int contactTick)
        {
            if (layers == null) Prepare();
            int step=contactTick<0 ? 0 : Mathf.Clamp(SDService.Tick-contactTick+1,0,SettleTicks);
            if (step>0)
            {
                var cell=nose.ToIntVec3();
                if (map==null || !cell.InBounds(map) || !EagleBlastMark.Accepts(cell.GetTerrain(map)) ||
                    cell.GetRoof(map)?.isThickRoof==true) step=0;
                else
                {
                    // Pivot around the entry point as the nose digs in. Retain the
                    // incoming heading, including a head-on or rear approach.
                    float settle=Depth(step)/.365f;
                    aft=(aft+Vector3.forward*(.62f*settle*Mathf.Abs(aft.x))).normalized;
                    if (GroundEffects.Enabled) EagleBlastRenderer.Entry(nose,aft,map,cell.GetTerrain(map).IsFloor,settle);
                }
            }
            var matrix = Matrix4x4.TRS(nose.WithY(Effects.SignalDrawAltitude + .005f),
                Quaternion.AngleAxis(aft.AngleFlat(), Vector3.up), new Vector3(SpriteWidth, 1, SpriteLength));
            Color tint = PaintFor(map);
            foreach (var layer in layers)
            {
                paint.Clear();
                paint.SetColor("_Color", layer.color * tint);
                Graphics.DrawMesh(layer.Exposed(step), matrix, layer.material, 0, null, 0, paint);
            }
        }
    }
}
