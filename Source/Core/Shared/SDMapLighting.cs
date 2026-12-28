using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // SkyManager writes this same map-local color to the native lighting
    // overlay. Our airborne quads render after that overlay/fog, so their
    // non-emissive paint needs the equivalent tint at submission time.
    public static class SDMapLighting
    {
        // Keep the flying lid below map lighting. Retain the old foreground
        // collar queue for callers built before the curved personnel lift.
        public static int PersonnelLidQueue => (MatBases.LightOverlay?.renderQueue ?? 3100) - 2;
        public static int PersonnelCollarQueue => PersonnelLidQueue + 1;

        public static Color AmbientTintFor(Map map)
        {
            if (map?.skyManager == null || map.Biome?.disableSkyLighting == true) return Color.white;
            Color sky = map.skyManager.CurSky.colors.sky;
            return new Color(sky.r, sky.g, sky.b, 1f);
        }
        public static Color PaintColorFor(Map map, Color paint)
        {
            Color ambient = AmbientTintFor(map);
            return new Color(paint.r * ambient.r, paint.g * ambient.g, paint.b * ambient.b, paint.a);
        }
    }
}
