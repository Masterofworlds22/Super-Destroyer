using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using CombatExtended;
using HarmonyLib;
using Verse;

namespace SuperDestroyer
{
    // CE assumes every adjacent Building_TurretGunCE in this computed reload
    // list has a CompAmmoUser, then dereferences it without a null guard. Its
    // reverse turret-initiated path makes the same assumption. These sealed
    // support turrets deliberately have no external ammunition interface.
    public static class SentryAutoloaderFence
    {
        static bool scheduled;
        public static bool Installed { get; private set; }
        public static bool InstalledOnMainThread { get; private set; }
        public static int ReverseReloadsBlocked { get; private set; }

        public static void InstallDeferred()
        {
            if (scheduled) return;
            scheduled = true;
            // Harmony preparing this CE method also runs its declaring type's
            // static initializer, which creates two Unity materials. PatchAll in
            // the Mod constructor runs on the loading thread, so this one target
            // must be initialized and patched after loading on the main thread.
            LongEventHandler.ExecuteWhenFinished(() => {
                if (Installed) return;
                InstalledOnMainThread = UnityData.IsInMainThread;
                if (!InstalledOnMainThread) throw new InvalidOperationException("Sentry autoloader adapter must initialize on the Unity main thread.");
                RuntimeHelpers.RunClassConstructor(typeof(Building_AutoloaderCE).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(Building_TurretGunCE).TypeHandle);
                Harmony harmony = new Harmony("superdestroyer.prototype.sentry-autoloader");
                harmony.Patch(
                    AccessTools.Method(typeof(Building_AutoloaderCE), "TurretsToReload"),
                    postfix: new HarmonyMethod(typeof(SentryAutoloaderFence), nameof(Postfix)));
                harmony.Patch(
                    AccessTools.Method(typeof(Building_TurretGunCE), nameof(Building_TurretGunCE.TryReloadViaAutoLoader)),
                    prefix: new HarmonyMethod(typeof(SentryAutoloaderFence), nameof(TurretReloadPrefix)));
                Installed = true;
            });
        }

        public static void Postfix(ref List<Thing> __result)
        {
            if (__result != null && __result.Any(t => t is Building_SDSentry))
                __result = __result.Where(t => !(t is Building_SDSentry)).ToList();
        }

        public static bool TurretReloadPrefix(Building_TurretGunCE __instance, ref bool __result)
        {
            if (!(__instance is Building_SDSentry)) return true;
            // This public non-virtual CE method is also called internally by its
            // Tick. Declaring a new C# method on our subclass would not intercept
            // that call. Only owned sealed sentries skip the native reload search.
            ReverseReloadsBlocked++; __result = false; return false;
        }
    }
}
