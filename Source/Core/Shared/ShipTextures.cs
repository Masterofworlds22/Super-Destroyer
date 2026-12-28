using System;
using System.IO;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Three owned lossless copies bypass native optional DXT compression and
    // its sampler replacement. PNG pixels and the shared content stay intact.
    public static class ShipTextures
    {
        public const int TextureCount = 3, AnisotropicLevel = 2;
        public const float MipBias = 0f;
        static readonly string[] Views = { "East", "BowSouth", "SternNorth" };
        static readonly Texture2D[] Textures = new Texture2D[TextureCount];
        static readonly bool[] Attempted = new bool[TextureCount];

        public static Texture2D HullFor(ContractRecord contract)
        {
            int view = ShipPresentation.ViewIndex(contract);
            if (Attempted[view]) return Textures[view];
            Attempted[view] = true;
            Texture2D decoded = null, owned = null;
            try
            {
                string path = OwnedContent.PathFor("Textures/Effects/Destroyer" + Views[view] + ".png");
                decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
                if (!ImageConversion.LoadImage(decoded, File.ReadAllBytes(path), false))
                    throw new InvalidDataException("PNG decoding failed.");
                // Explicit conversion keeps the final format RGBA32 regardless
                // of the platform's PNG decoder output format. Full mip levels
                // are generated from original lossless colors/alpha exactly once.
                owned = new Texture2D(decoded.width, decoded.height, TextureFormat.RGBA32, true, false) {
                    name = "SuperDestroyerLosslessHull_" + Views[view],
                    filterMode = FilterMode.Trilinear, anisoLevel = AnisotropicLevel,
                    wrapMode = TextureWrapMode.Clamp, mipMapBias = MipBias
                };
                owned.SetPixels32(decoded.GetPixels32());
                owned.Apply(true, true);
                Textures[view] = owned;
            }
            catch (Exception error)
            {
                if (owned != null) UnityEngine.Object.Destroy(owned);
                Log.ErrorOnce("[SuperDestroyer] Lossless hull texture unavailable: " + Views[view] + ": " + error.Message,
                    813040 + view);
            }
            finally { if (decoded != null) UnityEngine.Object.Destroy(decoded); }
            return Textures[view];
        }
    }
}
