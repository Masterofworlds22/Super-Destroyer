using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // Candidate-only ownership for this finite role. Every native admission,
    // including unrelated sounds, invalidates a reused source generation.
    public static class HullCreakVoice
    {
        sealed class Voice
        {
            public SampleOneShot sample;
            public AudioSource source;
            public AudioClip clip;
            public Game game;
            public Map map;
            public Vector3 position;
            public int owner, generation;
        }
        static readonly Dictionary<int, int> generations = new Dictionary<int, int>();
        static Voice voice;
        static int generation;
        [ThreadStatic] static Map admittingMap;
        [ThreadStatic] static int admittingOwner;
        [ThreadStatic] static Vector3 admittingPosition;
        public static event Action<string, string, int> Observed;
        public static int LiveCount => Owned() && voice.source.isPlaying ? 1 : 0;
        public static AudioSource DebugSource => Owned() ? voice.source : null;
        public static int DebugGeneration => Owned() ? voice.generation : -1;
        public static void Begin(Map map, int owner, Vector3 position)
        { admittingMap = map; admittingOwner = owner; admittingPosition = position.Yto0(); }
        public static void EndAdmission() => admittingMap = null;
        static bool Owned() => voice != null && voice.source != null && voice.sample.source == voice.source
            && voice.source.clip == voice.clip
            && generations.TryGetValue(voice.source.GetInstanceID(), out int current) && current == voice.generation;
        static void Event(string stage) => Observed?.Invoke(stage, voice?.clip?.name,
            voice?.source == null ? 0 : voice.source.GetInstanceID());
        internal static void Admission(SubSoundDef definition, SampleOneShot sample)
        {
            AudioSource source = sample?.source;
            if (source != null) generations[source.GetInstanceID()] = ++generation;
            if (admittingMap == null || definition?.parentDef?.defName != "SD_DestroyerCreak"
                || source?.clip == null) return;
            if (!source.clip.name.StartsWith("SDTransport_DestroyerHull", StringComparison.Ordinal))
                throw new InvalidOperationException("Unqualified hull clip admitted: " + source.clip.name);
            voice = new Voice { sample = sample, source = source, clip = source.clip, game = Current.Game,
                map = admittingMap, owner = admittingOwner, position = admittingPosition, generation = generation };
            Event("admitted");
        }
        internal static void UpdateSample(Sample sample)
        {
            if (voice == null || voice.sample != sample) return;
            if (!Owned()) { Event("ownership_lost"); voice = null; return; }
            if (!TransportAudio.CanHear(voice.map) || Current.Game != voice.game)
            { Reset("context_exit"); return; }
            if (TransportAudio.CloseGain(voice.map, voice.position, ShipPresentation.HullSize * .5f) <= .2f)
            { Reset("close_gate_exit"); return; }
            voice.source.transform.position = voice.position;
        }
        internal static void Cleanup(Sample sample)
        {
            if (voice == null || voice.sample != sample) return;
            Event("native_finished"); voice = null;
        }
        internal static void Sweep(SampleOneShotManager manager)
        {
            if (voice == null) return;
            if (!Owned()) { Event("ownership_lost"); voice = null; return; }
            if (!manager.PlayingOneShots.Contains(voice.sample))
            { Event("native_manager_removed"); voice = null; return; }
            UpdateSample(voice.sample);
        }
        public static void Reset(string reason)
        {
            if (voice == null) return;
            bool owned = Owned(); AudioSource source = voice.source;
            Event(reason); voice = null;
            if (owned) source.Stop();
        }
    }
    [HarmonyPatch(typeof(SampleOneShot), nameof(SampleOneShot.TryMakeAndPlay),
        new[] { typeof(SubSoundDef), typeof(AudioClip), typeof(SoundInfo) })]
    static class HullCreakAdmissionPatch
    { static void Postfix(SubSoundDef __0, SampleOneShot __result) => HullCreakVoice.Admission(__0, __result); }
    [HarmonyPatch(typeof(Sample), nameof(Sample.Update))]
    static class HullCreakSamplePatch
    { static void Postfix(Sample __instance) => HullCreakVoice.UpdateSample(__instance); }
    [HarmonyPatch(typeof(Sample), nameof(Sample.SampleCleanup))]
    static class HullCreakCleanupPatch
    { static void Prefix(Sample __instance) => HullCreakVoice.Cleanup(__instance); }
    [HarmonyPatch(typeof(SampleOneShotManager), nameof(SampleOneShotManager.SampleOneShotManagerUpdate))]
    static class HullCreakSweepPatch
    { static void Postfix(SampleOneShotManager __instance) => HullCreakVoice.Sweep(__instance); }
}
