using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    public static class VanillaStrafeAudio
    {
        sealed class Context { public int call; public Map map; }
        [ThreadStatic] static Context context;
        sealed class Scope : IDisposable
        {
            readonly Context previous;
            public Scope(Context previous) { this.previous = previous; }
            public void Dispose() { context = previous; }
        }
        public static IDisposable EnterImpact(int call, Map map)
        {
            Context previous = context; context = call > 0 && map != null ? new Context { call = call, map = map } : null;
            return new Scope(previous);
        }
        internal static bool Before(SubSoundDef definition, ref AudioClip clip, ref SampleOneShot result, out EagleImpactAudio.Admission state)
        {
            state = null;
            return context == null || definition?.parentDef?.defName != "SD_EagleImpact"
                || EagleImpactAudio.BeforeAdmission(context.call, context.map, ref clip, ref result, out state);
        }
        internal static void Tick()
        {
            var playing = Find.SoundRoot?.oneShotManager?.PlayingOneShots;
            EagleImpactAudio.ObserveFrame(playing == null ? new HashSet<SampleOneShot>() : new HashSet<SampleOneShot>(playing));
        }
        public static void Reset() => EagleImpactAudio.Reset();
    }
    [HarmonyPatch(typeof(SampleOneShot), nameof(SampleOneShot.TryMakeAndPlay))]
    static class VanillaStrafeNativeAdmission
    {
        static bool Prefix(SubSoundDef __0, ref AudioClip __1, ref SampleOneShot __result, out EagleImpactAudio.Admission __state)
            => VanillaStrafeAudio.Before(__0, ref __1, ref __result, out __state);
        static void Postfix(EagleImpactAudio.Admission __state, SampleOneShot __result) => EagleImpactAudio.AfterAdmission(__state, __result);
        static Exception Finalizer(Exception __exception, EagleImpactAudio.Admission __state, SampleOneShot __result)
        {
            if (__exception != null) EagleImpactAudio.AfterAdmission(__state, __result);
            return __exception;
        }
    }
    [HarmonyPatch(typeof(SampleOneShotManager), nameof(SampleOneShotManager.SampleOneShotManagerUpdate))]
    static class VanillaStrafeNativeSweep { static void Postfix() => VanillaStrafeAudio.Tick(); }
}
