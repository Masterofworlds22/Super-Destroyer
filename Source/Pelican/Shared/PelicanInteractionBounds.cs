using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    // Alpha >=32 bounds of the accepted PNGs, excluding near-transparent stray
    // pixels. Apply the exact renderer matrices so bank, nacelle tilt, ramp,
    // mirroring and projected flight height all move the native click rectangle.
    // This affects selection only. Occupied cells and landing clearance stay as
    // authored; a large selectable aircraft does not become a solid building.
    public static class ConceptPelicanInteractionBounds
    {
        public static CellRect Cells(PelicanFrame frame)
        {
            Rect bounds = ProjectedBounds(frame);
            int x = Mathf.FloorToInt(bounds.xMin - .15f), z = Mathf.FloorToInt(bounds.yMin - .15f);
            return new CellRect(x, z, Mathf.FloorToInt(bounds.xMax + .15f) - x + 1,
                Mathf.FloorToInt(bounds.yMax + .15f) - z + 1);
        }

        public static Rect ProjectedBounds(PelicanFrame frame)
        {
            float minX = float.PositiveInfinity, minZ = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
            Include(PelicanRendering.BodyMatrix(frame), new Rect(31, 501, 1193, 344), 1254, 1254, ref minX, ref minZ, ref maxX, ref maxZ);
            Include(PelicanRendering.EngineMatrix(frame), new Rect(255, 464, 779, 412), 1254, 1254, ref minX, ref minZ, ref maxX, ref maxZ);
            Include(PelicanRendering.RampMatrix(frame), new Rect(89, 322, 1621, 416), 1774, 887, ref minX, ref minZ, ref maxX, ref maxZ);
            return Rect.MinMaxRect(minX, minZ, maxX, maxZ);
        }

        static void Include(Matrix4x4 matrix, Rect pixels, float width, float height,
            ref float minX, ref float minZ, ref float maxX, ref float maxZ)
        {
            for (int corner = 0; corner < 4; corner++)
            {
                float px = (corner & 1) == 0 ? pixels.xMin : pixels.xMax;
                float py = (corner & 2) == 0 ? pixels.yMin : pixels.yMax;
                Vector3 point = matrix.MultiplyPoint3x4(new Vector3(px / width - .5f, 0, .5f - py / height));
                minX = Mathf.Min(minX, point.x); minZ = Mathf.Min(minZ, point.z);
                maxX = Mathf.Max(maxX, point.x); maxZ = Mathf.Max(maxZ, point.z);
            }
        }
    }

    // RimWorld 1.6 can append the same Thing from both its occupied cell and
    // CustomRectForSelector before combining the hit lists. Keep the aircraft
    // once so native providers generate one action per actual clicked Pelican.
    [HarmonyPatch(typeof(GenUI), nameof(GenUI.ThingsUnderMouse))]
    public static class ConceptPelicanUniqueHit
    {
        public static void Postfix(List<Thing> __result)
        {
            if (__result == null) return;
            for (int i = __result.Count - 1; i > 0; i--)
            {
                if (!(__result[i] is Thing_ConceptPelican)) continue;
                for (int j = 0; j < i; j++)
                    if (ReferenceEquals(__result[i], __result[j]))
                    {
                        __result.RemoveAt(i);
                        break;
                    }
            }
        }
    }
}
