using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // One positional voice per firing ship. The 20-second waveform uses the
    // same six/seven tick intervals as the launcher. Incoming has its own lead.
    public static class GatlingMuzzleAudio
    {
        const string Cue = "SD_GatlingMuzzleEvent";
        const int Rate = 48000, FramesPerTick = Rate / 60, Frames = Rate * 20;

        internal sealed class Admission
        {
            public int call, start;
            public Vector3 origin;
            public Game game;
            public Map map;
            public AudioClip clip;
            public SampleOneShot sample;
            public AudioSource source;
        }

        static readonly Dictionary<int, Admission> active = new Dictionary<int, Admission>();
        static readonly Dictionary<int, int> retry = new Dictionary<int, int>();
        static readonly System.Reflection.FieldInfo NativeSamples = AccessTools.Field(typeof(SampleOneShotManager), "samples");
        [ThreadStatic] static Admission pending;
        public static int ActiveCount => active.Count;
        public static object Snapshot() => new {
            role = "GatlingMuzzleEvent", sequenceRounds = 180, sequenceCadence = 9,
            active = active.Values.Select(v => new { v.call, v.start, recordingSamples = Frames,
                source = v.source == null ? -1 : v.source.GetInstanceID(),
                cursor = v.source == null ? 0 : v.source.PlaybackFrame(), owned = Owned(v) }).ToArray()
        };

        // Called by the physical emission loop, including after load or map return.
        public static void Maintain(CallRecord call, Map map)
        {
            int now = SDService.Tick;
            if (map != Find.CurrentMap || call.map != map || call.kind != StratagemKind.Gatling ||
                call.phase != CallPhase.Effect || call.startTick < 0 || now < call.startTick ||
                now >= call.endTick || active.ContainsKey(call.id)) return;
            if (retry.TryGetValue(call.id, out int next) && now < next) return;
            retry[call.id] = now + 60;
            Admission item = new Admission { call = call.id, start = call.startTick, game = Current.Game, map = map,
                origin = Effects.CallSkySource(call, map).Yto0() };
            Admission prior = pending;
            pending = item;
            try { Effects.PlayOrbitalCue(Cue, call, map); }
            finally
            {
                pending = prior;
                // Includes native voice denial or an exception during admission.
                if (item.sample == null) Retire(item);
                else retry.Remove(call.id);
            }
        }

        internal static bool BeforeAdmission(SubSoundDef definition, ref AudioClip clip, out Admission state)
        {
            state = null;
            if (pending == null || definition?.parentDef?.defName != Cue) return false;
            if (clip == null || clip.frequency != Rate || clip.channels != 1 || clip.samples != Frames)
                throw new InvalidOperationException("Invalid Gatling firing sequence.");
            // The native manager releases a sample at EOF, possibly before our
            // simulation clock catches up. Pad with silence, never loop the attack.
            float[] data = new float[Frames];
            if (!clip.GetData(data, 0)) throw new InvalidOperationException("Cannot read Gatling firing sequence.");
            pending.clip = OwnedMixClip.Mono("GatlingMuzzleEvent_" + pending.call, Rate * 24, Rate);
            if (!pending.clip.SetData(data, 0)) throw new InvalidOperationException("Cannot stage Gatling firing sequence.");
            clip = pending.clip;
            state = pending;
            return true;
        }

        internal static void AfterAdmission(Admission state, SampleOneShot sample)
        {
            if (active.Count != 0 && sample?.source != null)
                foreach (var previous in active.Values.Where(v => v.source == sample.source && v.sample != sample).ToArray())
                    Retire(previous);
            if (state == null || sample?.source == null || sample.source.clip != state.clip) return;
            state.sample = sample;
            state.source = sample.source;
            active[state.call] = state;
            state.source.transform.position = state.origin;
            int offset = (SDService.Tick - state.start) * FramesPerTick;
            if (offset > 0) state.source.SeekFrame(Math.Min(offset, Frames - 1));
        }

        static bool Owned(Admission item) => item.source != null && item.sample?.source == item.source &&
            item.clip != null && item.source.clip == item.clip;

        internal static void Sweep(HashSet<SampleOneShot> native)
        {
            if (active.Count == 0 && retry.Count == 0) return;
            foreach (int id in retry.Keys.ToArray())
                if (SDService.Tick >= retry[id] || SDService.Registry?.GetCall(id)?.phase != CallPhase.Effect)
                    retry.Remove(id);
            foreach (var item in active.Values.ToArray())
            {
                CallRecord call = SDService.Registry?.GetCall(item.call);
                int elapsed = SDService.Tick - item.start;
                if (!Owned(item) || !native.Contains(item.sample) || item.game != Current.Game ||
                    item.map != Find.CurrentMap || call?.phase != CallPhase.Effect || call.map != item.map ||
                    elapsed < 0 || elapsed >= Frames / FramesPerTick)
                {
                    Retire(item);
                    continue;
                }
                int expected = elapsed * FramesPerTick;
                if (Math.Abs(item.source.PlaybackFrame() - expected) > Rate / 20)
                    item.source.SeekFrame(expected);
                item.source.transform.position = Effects.CallSkySource(call, item.map).Yto0();
            }
        }

        static void Retire(Admission item)
        {
            if (active.TryGetValue(item.call, out var owner) && ReferenceEquals(owner, item))
                active.Remove(item.call);
            if (Owned(item))
            {
                var manager = Find.SoundRoot?.oneShotManager;
                var samples = manager == null ? null : NativeSamples.GetValue(manager) as List<SampleOneShot>;
                if (samples != null && samples.Remove(item.sample))
                {
                    item.source.Stop();
                    item.sample.SampleCleanup();
                }
            }
            OwnedMixClip.Retire(item.clip, item.source, item.sample);
            item.clip = null;
        }

        public static void Reset()
        {
            foreach (var item in active.Values.ToArray()) Retire(item);
            retry.Clear();
            pending = null;
        }
    }
}
