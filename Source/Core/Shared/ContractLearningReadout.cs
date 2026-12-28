using HarmonyLib;
using RimWorld;
using Verse;

namespace SuperDestroyer
{
    // The stock Super-layer readout overlaps the fourth loadout card. Keep
    // tutorial updates/state intact and omit only its GUI while this dialog
    // is open. The stock readout resumes as soon as the last dialog closes.
    [HarmonyPatch(typeof(LearningReadout), nameof(LearningReadout.LearningReadoutOnGUI))]
    internal static class ContractLoadoutLearningReadout
    {
        public static bool Prefix() => Find.WindowStack?.IsOpen<Dialog_SDContract>() != true;
    }
}
