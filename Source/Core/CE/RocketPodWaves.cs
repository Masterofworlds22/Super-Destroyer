using CombatExtended;
using HarmonyLib;

namespace SuperDestroyer
{
    // CE normally combines nearby waves started within three ticks. A pod
    // salvo has two distinct impact cells on each of three ticks. Keep the
    // radius, damage and instigator of each physical rocket independent.
    [HarmonyPatch(typeof(ExplosionCE), nameof(ExplosionCE.MergeWith))]
    internal static class RocketPodWaves
    {
        static bool Prefix(ExplosionCE __instance, ExplosionCE other, ref ExplosionCE merged,
            ref ExplosionCE nonMerged, ref bool __result)
        {
            // CE also admits candidates with no projectile, in either order.
            if (__instance.projectile?.defName != EagleRockets.ProjectileDef &&
                other?.projectile?.defName != EagleRockets.ProjectileDef) return true;
            merged = nonMerged = null;
            __result = false;
            return false;
        }
    }
}
