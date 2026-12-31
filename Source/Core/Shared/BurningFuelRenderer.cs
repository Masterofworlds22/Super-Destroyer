using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    [StaticConstructorOnStartup]
    internal static partial class EagleBlastRenderer
    {
        // Use the installed game's flicker frames. Pick by cell and tick instead
        // of rolling for MatSingle or creating a Fire thing on every fuel tile.
        sealed class FuelGraphic : Graphic_Flicker
        {
            public Material Frame(int i) => subGraphics[i % subGraphics.Length].MatSingle;
        }
        static FuelGraphic tongues;
        static Material[] jets;

        // Small continuous tongues over a hot bed. Prepare a handful of reusable
        // variants once, then vary their travel and silhouette by tick and cell.
        static Material Jet(int i)
        {
            if (jets == null)
            {
                jets = new Material[6];
                for (int k = 0; k < jets.Length; k++)
                {
                    int phase = k;
                    jets[k] = Mask("Fuel" + k, 64, 3, false, (x, z) => Tongue(x, z, phase));
                }
            }
            return jets[i % jets.Length];
        }

        static Color Tongue(float x, float z, int phase)
        {
            float lift = Noise(x * 3.2f + phase, z * 2f + phase);
            float h = (z + 1) * .5f - .18f * x * x + .17f * (lift - .5f);
            float curl = Noise(8 * h, phase + 12) - .5f;
            float u = x + h * (.52f * curl - .21f);
            float plume = Noise(u * 6f + phase * 3, h * 2.8f);
            float tongue = (.88f - h) * (.63f + plume * .47f) - Mathf.Abs(u);
            float sparks = Noise(u * 16f, 6 * h + phase * 2);
            float heat = .07f + tongue * .39f + .68f * plume - .58f * h + .17f * sparks;
            heat += .28f * Ease(1 - 3 * h);
            Color color = Color.Lerp(new Color(.46f, .044f, .012f), new Color(1, .275f, .012f), Ease(heat * 2.2f));
            color = Color.Lerp(color, new Color(1, .93f, .39f), Ease((heat - .49f) * 2.25f));
            color.a = Ease(3.4f * h) * Ease(7 * (1 - h)) * Ease((1 - Mathf.Abs(z)) * 4) *
                Ease((1 - Mathf.Abs(x)) * 4) * Ease(4 * heat) * Ease(4.2f * (tongue + .08f + .1f * sparks));
            return color;
        }

        // Sparse at distance, but retain isolated burning cells and borders.
        // A player must still see the last dangerous tile after extinguishing.
        internal static bool DrawCell(Dictionary<IntVec3, SDNapalmPatch> tiles,
            IntVec3 cell, int hash, int detail, IntVec3 center) =>
            cell == center || hash % detail == 0 ||
            !tiles.ContainsKey(cell + IntVec3.North) || !tiles.ContainsKey(cell + IntVec3.South) ||
            !tiles.ContainsKey(cell + IntVec3.East) || !tiles.ContainsKey(cell + IntVec3.West);

        internal static void DrawFuel(Map map, Dictionary<IntVec3, SDNapalmPatch> tiles, int now)
        {
            bool enhanced = GroundEffects.Enabled;
            if (enhanced && glow == null) Prepare();
            if (!enhanced && tongues == null)
            {
                var data = ThingDefOf.Fire.graphicData;
                tongues = (FuelGraphic)GraphicDatabase.Get<FuelGraphic>(data.texPath, data.shaderType.Shader, data.drawSize, Color.white);
            }
            var view = Find.CameraDriver.CurrentViewRect.ExpandedBy(3);
            float y = AltitudeLayer.PawnState.AltitudeFor();
            int detail = view.Width > 130 ? 7 : view.Width > 80 ? 5 : 3;
            try
            {
                foreach (var pair in tiles)
                {
                    IntVec3 c = pair.Key;
                    if (!view.Contains(c) || c.Fogged(map)) continue;
                    int hash = unchecked((c.x * 73856093 ^ c.z * 19349663) & 65535);
                    if (!DrawCell(tiles, c, hash, detail, pair.Value.center)) continue;
                    int age = now - pair.Value.started;
                    int remaining = pair.Value.Until(c) - now;
                    float t = (now % 36000) * .096f + hash;
                    float scale = Sat((age + 12) / 21f) * (.54f + .46f * Sat(remaining / 51f));
                    if (remaining <= 0) continue;
                    float high = (.85f + (hash % 17) * .034f + .22f * Mathf.Sin(t)) * scale;
                    var p = c.ToVector3Shifted().WithY(y);
                    p.x += .11f * Mathf.Sin(t * .37f) + .19f * Mathf.Sin(hash);
                    p.z += .17f * Mathf.Cos(hash);
                    if (!enhanced)
                    {
                        // RimWorld's flicker frames need an unbatched draw in 1.7.
                        p.z += .26f * high;
                        Matrix4x4 pose = Matrix4x4.TRS(p, Quaternion.identity,
                            new Vector3((1.12f + .21f * Mathf.Sin(t * .6f)) * scale, 1, high * 1.08f));
                        Graphics.DrawMesh(MeshPool.plane10, pose, tongues.Frame((now + hash) / 8), 0);
                        continue;
                    }
                    float width = (1.56f + .29f * Mathf.Sin(t * .6f) + .13f * detail) * scale;
                    // A low, narrow band remains beneath the flicker and silhouettes.
                    Sheet(fire, p, width * 1.12f, 1.39f * scale, hash % 42 - 21, new Color(1, .39f, .061f), .55f);
                    p.z += .33f * high;
                    p.x += .12f * high;
                    float lift = Mathf.Sin(t * 1.37f);
                    float opacity = tiles.Count < 8 ? .86f : .61f + .13f * Mathf.Sin(t * .71f);
                    Sheet(Jet((now + hash) / 7), p, width, high * (1.83f + .39f * lift),
                        5 + 12 * Mathf.Sin(t * .65f), new Color(1, .94f, .89f), opacity);
                    if ((hash & 3) != 0) continue;
                    Sheet(glow, p, 5.7f, 4.9f, 0, ember, .38f * scale);
                    if ((hash & 8) != 0) continue;
                    float smokeAge = (now + hash) % 105 / 105f;
                    var plume = p + new Vector3(1.9f * smokeAge, 0f, .64f + 4.7f * smokeAge);
                    Sheet(smoke, plume, 3.2f + 1.8f * smokeAge, 2.7f + 2.8f * smokeAge, hash + smokeAge * 54,
                        new Color(.119f, .101f, .095f), .53f * Mathf.Sin(Mathf.PI * smokeAge) * scale);
                }
            }
            finally
            {
                if (enhanced) light.Flush();
            }
        }
    }
}
