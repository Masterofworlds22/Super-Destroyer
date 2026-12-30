using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using CombatExtended;
using HarmonyLib;
using Verse;

namespace SuperDestroyer
{
    // CE spreads its single-player fragment iterator over end-of-frame callbacks.
    // A queued game load disposes the old map before those callbacks stop seeing
    // it in Find.Maps. Owned Rocket/Airstrike/500kg payloads take CE's existing
    // synchronous iterator path, completing native fragment launches atomically
    // before a save can dispose that map. Other CE fragment sources are untouched.
    public static class SentryFragments
    {
        static bool scheduled;
        public static bool Installed { get; private set; }
        public static bool InstalledOnMainThread { get; private set; }
        public static int SynchronousSelections { get; private set; }
        public static int AtomicThrowCount { get; private set; }
        public static int ActivePending { get; private set; }
        public static int FaultedAtomicThrows { get; private set; }
        public static int ActiveSourceProjectileId { get; private set; }
        public static int ActiveCallId { get; private set; }
        public struct ThrowObservation
        {
            public bool owned;
            public int previousSource, previousCall;
        }

        public static void InstallDeferred()
        {
            if (scheduled) return;
            scheduled = true;
            LongEventHandler.ExecuteWhenFinished(() => {
                if (Installed) return;
                InstalledOnMainThread = UnityData.IsInMainThread;
                if (!InstalledOnMainThread) throw new InvalidOperationException("Sentry fragment adapter must initialize on the Unity main thread.");
                // This CE initializer creates its persistent MonoDummy GameObject.
                RuntimeHelpers.RunClassConstructor(typeof(CompFragments).TypeHandle);
                new Harmony("superdestroyer.prototype.sentry-fragments").Patch(
                    AccessTools.Method(typeof(CompFragments), nameof(CompFragments.Throw)),
                    prefix: new HarmonyMethod(typeof(SentryFragments), nameof(BeginThrow)),
                    transpiler: new HarmonyMethod(typeof(SentryFragments), nameof(Transpiler)),
                    finalizer: new HarmonyMethod(typeof(SentryFragments), nameof(EndThrow)));
                Installed = true;
            });
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> output = new List<CodeInstruction>();
            int branches = 0, iterators = 0, drains = 0, coroutines = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                output.Add(instruction);
                MethodInfo called = instruction.operand as MethodInfo;
                if (called != null)
                {
                    if (called.DeclaringType == typeof(CompFragments) && called.Name == nameof(CompFragments.FragRoutine)) iterators++;
                    if (called.DeclaringType == typeof(System.Collections.IEnumerator) && called.Name == "MoveNext") drains++;
                    if (called.DeclaringType == typeof(UnityEngine.MonoBehaviour) && called.Name == "StartCoroutine"
                        && called.GetParameters().Length == 1 && called.GetParameters()[0].ParameterType == typeof(System.Collections.IEnumerator)) coroutines++;
                }
                if (instruction.opcode != OpCodes.Call || called == null || called.Name != "get_InMultiplayer"
                    || called.DeclaringType?.FullName != "CombatExtended.Compatibility.Multiplayer"
                    || !called.IsStatic || called.ReturnType != typeof(bool) || called.GetParameters().Length != 0) continue;
                // Keep the original result on the stack, then scope the existing
                // local branch by this CompFragments owner's exact projectile def.
                output.Add(new CodeInstruction(OpCodes.Ldarg_0));
                output.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SentryFragments), nameof(UseNativeSynchronousBranch))));
                branches++;
            }
            if (branches != 1 || iterators != 1 || drains != 1 || coroutines != 1)
                throw new InvalidOperationException("Sentry fragment adapter expected one native branch/iterator/drain/coroutine, found "
                    + branches + "/" + iterators + "/" + drains + "/" + coroutines + ". Reinspect installed CE before enabling it.");
            return output;
        }

        static bool Owned(CompFragments owner)
        {
            string def = owner?.parent?.def?.defName;
            return def == "SD_SentryRocket" || def == EagleRockets.ProjectileDef || def == "SD_AirstrikeBomb" || def == "SD_Eagle500Bomb";
        }
        public static void BeginThrow(CompFragments __instance, out ThrowObservation __state)
        {
            __state = new ThrowObservation { owned = Owned(__instance), previousSource = ActiveSourceProjectileId, previousCall = ActiveCallId };
            if (!__state.owned) return;
            ActivePending++;
            ActiveSourceProjectileId = __instance.parent.thingIDNumber;
            ActiveCallId = (__instance.parent as SDSentryBullet)?.sentryCallId
                ?? (__instance.parent as ISDOrbitalVisual)?.Visual?.callId ?? 0;
        }
        public static Exception EndThrow(Exception __exception, ThrowObservation __state)
        {
            if (__state.owned)
            {
                ActivePending--;
                ActiveSourceProjectileId = __state.previousSource; ActiveCallId = __state.previousCall;
                if (__exception == null) AtomicThrowCount++; else FaultedAtomicThrows++;
            }
            // Observational only: never swallow a native fragment exception.
            return __exception;
        }

        public static bool UseNativeSynchronousBranch(bool originalChoice, CompFragments owner)
        {
            if (!Owned(owner)) return originalChoice;
            SynchronousSelections++;
            return true;
        }
    }
}
