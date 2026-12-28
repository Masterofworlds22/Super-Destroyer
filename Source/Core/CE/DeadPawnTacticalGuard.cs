using CombatExtended;
using HarmonyLib;
using Verse;

namespace SuperDestroyer
{
    // CE 1.7 checks IsHunkering before its Spawned and Downed early exits.
    // AddSuppression can clear isSuppressed on a downed pawn before the
    // interval tick clears ticksHunkered. Avoid that side-effecting getter
    // for exactly the pawns CE already excludes from tactical jobs.
    [HarmonyPatch(typeof(CompTacticalManager), "TryGiveTacticalJobs")]
    internal static class DeadPawnTacticalGuard
    {
        static bool Prepare() =>
            AccessTools.DeclaredMethod(typeof(CompTacticalManager), "TryGiveTacticalJobs", System.Type.EmptyTypes) != null;

        static bool Prefix(CompTacticalManager __instance) =>
            !(__instance.parent is Pawn pawn && (!pawn.Spawned || pawn.Downed));
    }
}
