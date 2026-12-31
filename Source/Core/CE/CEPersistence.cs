using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using CombatExtended;
using HarmonyLib;
using Verse;

namespace SuperDestroyer
{
    // RimWorld 1.6.4871 already scribes these inherited fields. CE 16.7.4.0
    // scribes them again, registering the same damagedThings reference list twice.
    // Keep the native base serialization and CE post-load cleanup. The wrappers
    // suppress only the redundant second calls for this mod's own payloads.
    [HarmonyPatch(typeof(ExplosionCE), nameof(ExplosionCE.ExposeData))]
    public static class SDExplosionPersistence
    {
        private static bool IsOwned(ExplosionCE explosion)
        {
            string name = explosion.projectile?.defName;
            return name == "SD_PrecisionShell" || name == "SD_GatlingRound" || name == "SD_StrafeRound"
                || MinePayload.IsCharge(name)
                || name == "SD_MortarHE" || name == "SD_SentryAutocannonShell" || name == "SD_SentryRocket" || name == "SD_380Shell" || name == "SD_120Shell" || name == "SD_WalkingShell" || name == EagleRockets.ProjectileDef || name == AirburstStrike.PayloadDef || name == EagleCluster.PayloadDef || name == OrbitalBarrageProfiles.NapalmShell || name == MapComponent_SDNapalm.Bomb || name == "SD_AirstrikeBomb" || name == "SD_Eagle500Bomb";
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> source = instructions.ToList();
            HashSet<string> baseLabels = new HashSet<string>(PatchProcessor.GetOriginalInstructions(
                AccessTools.DeclaredMethod(typeof(Explosion), nameof(Explosion.ExposeData)))
                .Where(i => i.opcode == OpCodes.Ldstr).Select(i => i.operand as string));
            string[] duplicateLabels = { "startTick", "cellsToAffect", "damagedThings", "addedCellsAffectedOnlyByDamage" };
            // Older game versions did not own these fields. Leave their CE path alone.
            if (!duplicateLabels.All(baseLabels.Contains)) return source;
            List<CodeInstruction> output = new List<CodeInstruction>();
            int replacements = 0;
            foreach (CodeInstruction instruction in source)
            {
                MethodInfo original = instruction.operand as MethodInfo;
                string helper = null;
                if (instruction.opcode == OpCodes.Call && original != null && original.IsGenericMethod
                    && original.Name == "Look")
                {
                    Type value = original.GetGenericArguments().Single();
                    int count = original.GetParameters().Length;
                    if (count == 4 && original.DeclaringType == typeof(Scribe_Values) && value == typeof(int)) helper = nameof(LookInt);
                    if (count == 4 && original.DeclaringType == typeof(Scribe_Collections) && value == typeof(IntVec3)) helper = nameof(LookCells);
                    if (count == 4 && original.DeclaringType == typeof(Scribe_Collections) && value == typeof(Thing)) helper = nameof(LookThings);
                    if (count == 3 && original.DeclaringType == typeof(Scribe_Collections) && value == typeof(IntVec3)
                        && original.GetParameters()[0].ParameterType == typeof(HashSet<IntVec3>).MakeByRefType()) helper = nameof(LookAdded);
                }
                if (helper != null)
                {
                    CodeInstruction owner = new CodeInstruction(OpCodes.Ldarg_0);
                    owner.labels.AddRange(instruction.labels); instruction.labels.Clear();
                    owner.blocks.AddRange(instruction.blocks); instruction.blocks.Clear();
                    output.Add(owner);
                    instruction.operand = AccessTools.Method(typeof(SDExplosionPersistence), helper);
                    replacements++;
                }
                output.Add(instruction);
            }
            if (replacements != 4)
                throw new InvalidOperationException("Super Destroyer CE explosion persistence adapter expected four redundant scribes, found " + replacements + ". Reinspect the installed CE/game combination.");
            return output;
        }

        public static void LookInt(ref int value, string label, int defaultValue, bool forceSave, ExplosionCE owner)
        {
            if (!IsOwned(owner) || label != "startTick") Scribe_Values.Look(ref value, label, defaultValue, forceSave);
        }
        public static void LookCells(ref List<IntVec3> value, string label, LookMode mode, object[] args, ExplosionCE owner)
        {
            if (!IsOwned(owner) || (label != "cellsToAffect" && label != "addedCellsAffectedOnlyByDamage"))
                Scribe_Collections.Look(ref value, label, mode, args);
        }
        public static void LookThings(ref List<Thing> value, string label, LookMode mode, object[] args, ExplosionCE owner)
        {
            if (!IsOwned(owner) || label != "damagedThings") Scribe_Collections.Look(ref value, label, mode, args);
        }
        public static void LookAdded(ref HashSet<IntVec3> value, string label, LookMode mode, ExplosionCE owner)
        {
            if (!IsOwned(owner) || label != "addedCellsAffectedOnlyByDamage") Scribe_Collections.Look(ref value, label, mode);
        }
        public static void Postfix(ExplosionCE __instance)
        {
            // Base.ExposeData has resolved projectile before the wrappers run, including
            // LoadingVars. CE does not otherwise preserve its above-ground blast height.
            if (IsOwned(__instance)) Scribe_Values.Look(ref __instance.height, "sdCEHeight", 0f);
            // A merged wave can still be present until its next Tick. Keep it
            // retired if a player saves between the merge and that tick.
            if (MinePayload.IsCharge(__instance.projectile?.defName)
                || __instance.projectile?.defName == "SD_MortarHE" || __instance.projectile?.defName == AirburstStrike.PayloadDef || __instance.projectile?.defName == EagleCluster.PayloadDef
                || __instance.projectile?.defName == OrbitalBarrageProfiles.NapalmShell
                || __instance.projectile?.defName == MapComponent_SDNapalm.Bomb)
                Scribe_Values.Look(ref __instance.toBeMerged, "sdAirburstMerged", false);
        }
    }
}
