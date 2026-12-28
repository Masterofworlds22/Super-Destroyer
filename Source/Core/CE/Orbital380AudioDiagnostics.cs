using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // Native-run observations only. Never changes admission, source state or PCM.
    internal static class Orbital380AudioDiagnostics
    {
        const int Limit = 256;
        static readonly List<object> events = new List<object>();
        static readonly List<string> observerErrors = new List<string>();
        static readonly Dictionary<int, State> before = new Dictionary<int, State>();
        static readonly Dictionary<int, State> previous = new Dictionary<int, State>();
        static readonly Dictionary<int, object> lastAppend = new Dictionary<int, object>();
        static readonly Dictionary<int, string> peerSignatures = new Dictionary<int, string>();
        static readonly MethodInfo MapGetter = AccessTools.PropertyGetter(typeof(Sample), "Map");
        static readonly MethodInfo ContextCheck = AccessTools.Method(typeof(SoundDefHelper), "CorrectContextNow", new[] { typeof(SoundDef), typeof(Map) });
        static readonly MethodInfo LeastImportant = AccessTools.Method(typeof(SampleOneShotManager), "LeastImportantOf", new[] { typeof(SubSoundDef) });
        static object configuration;
        static int serial, dropped, sourceCountFrame = -1, sourceCount;
        internal sealed class State
        {
            public int call, sample, source, clip, tick, frame, cursor;
            public string role, clipName;
            public bool playing, registered, paused;
            public bool? contextValid;
            public double dspTime;
            public float realtime;
            public object[] nativePeers;
        }
        static bool Eligible(StratagemImpactAudio.Voice v) => v?.group != null
            && (v.group.role == "Orbital380Incoming" || v.group.role == "Orbital380Impact");
        static bool Eligible(SampleOneShot s) => s?.subDef?.parentDef?.defName == "SD_Orbital380Incoming"
            || s?.subDef?.parentDef?.defName == "SD_Orbital380Impact";
        static int Id(UnityEngine.Object o) => o == null ? 0 : o.GetInstanceID();
        static int Ref(object o) => o == null ? 0 : RuntimeHelpers.GetHashCode(o);
        static void ObserverError(string stage, Exception error)
        {
            string message = stage + ": " + error.GetType().Name + ": " + error.Message;
            if (observerErrors.Count < 16 && !observerErrors.Contains(message)) observerErrors.Add(message);
        }
        static bool? Context(Sample s)
        {
            if (s?.subDef?.parentDef == null) return null;
            try
            {
                if (MapGetter == null || ContextCheck == null) throw new MissingMethodException("Native Map getter or exact CorrectContextNow(SoundDef,Map) is absent.");
                Map map = MapGetter.Invoke(s, null) as Map;
                return (bool)ContextCheck.Invoke(null, new object[] { s.subDef.parentDef, map });
            }
            catch (Exception error) { ObserverError("native_context_read", error); return null; }
        }
        static int MapId(Sample s)
        {
            try { return (MapGetter?.Invoke(s, null) as Map)?.uniqueID ?? -1; }
            catch (Exception error) { ObserverError("native_map_read", error); return -2; }
        }
        static SampleOneShot[] Samples(SampleOneShotManager manager) => manager?.PlayingOneShots?.ToArray() ?? Array.Empty<SampleOneShot>();
        static State Capture(StratagemImpactAudio.Voice v, SampleOneShot[] native)
        {
            AudioSource source = v.source;
            return new State { call = v.group.call, role = v.group.role, sample = Ref(v.sample), source = Id(source),
                clip = Id(source?.clip), clipName = source?.clip?.name, tick = SDService.Tick, frame = Time.frameCount,
                realtime = Time.realtimeSinceStartup, dspTime = AudioSettings.dspTime,
                cursor = source == null ? -1 : source.PlaybackFrame(), playing = source != null && source.isPlaying,
                registered = native.Contains(v.sample),
                contextValid = Context(v.sample), paused = Find.TickManager?.Paused == true,
                nativePeers = source == null ? Array.Empty<object>() : native.Where(s => s.source == source).Select(s => (object)new {
                    sample = Ref(s), def = s.subDef?.parentDef?.defName, subDef = s.subDef?.name,
                    contextValid = Context(s), source = Id(s.source), playing = s.source != null && s.source.isPlaying,
                    map = MapId(s)
                }).ToArray() };
        }
        static void Configure()
        {
            if (configuration != null) return;
            AudioConfiguration c = AudioSettings.GetConfiguration();
            configuration = new { c.numRealVoices, c.numVirtualVoices, c.sampleRate, c.dspBufferSize,
                unitySourceCount = UnityEngine.Object.FindObjectsOfType<AudioSource>().Length,
                frame = Time.frameCount, dspTime = AudioSettings.dspTime };
        }
        static void Record(string stage, object detail)
        {
            if (!NativeRun.Active) return;
            Configure();
            if (events.Count >= Limit) { dropped++; return; }
            if (sourceCountFrame != Time.frameCount)
            { sourceCountFrame = Time.frameCount; sourceCount = UnityEngine.Object.FindObjectsOfType<AudioSource>().Length; }
            events.Add(new { sequence = ++serial, stage, tick = SDService.Tick, frame = Time.frameCount,
                realtime = Time.realtimeSinceStartup, dspTime = AudioSettings.dspTime, unitySourceCount = sourceCount, detail });
        }
        internal static object Snapshot() => NativeRun.Active ? (object)new { enabled = true, limit = Limit, dropped,
            configuration, observerErrors = observerErrors.ToArray(), events = events.ToArray(), lastManagerStates = previous.Values.ToArray(),
            lastAppendStates = lastAppend.Values.ToArray() } : new { enabled = false };
        internal static void BeforeManager(SampleOneShotManager manager, IEnumerable<StratagemImpactAudio.Voice> voices)
        {
            if (!NativeRun.Active) return;
            Configure(); before.Clear(); SampleOneShot[] native = Samples(manager);
            foreach (var v in voices.Where(Eligible))
            {
                State s = Capture(v, native); before[s.source] = s;
                previous.TryGetValue(s.source, out State prior);
                if ((!s.playing && !s.paused) || !s.registered || s.clip != Id(v.clip) || s.contextValid == false)
                    Record("anomaly_before_native_manager", new { prior, current = s, nativeSamples = native.Length,
                        nativeSources = native.Where(x => x.source != null).Select(x => Id(x.source)).Distinct().Count() });
                string peers = string.Join(",", native.Where(x => x.source == v.source).Select(x => Ref(x).ToString()).OrderBy(x => x));
                if (s.nativePeers.Length > 1 && (!peerSignatures.TryGetValue(s.source, out string old) || old != peers))
                    Record("multiple_native_samples_share_owned_source", new { current = s, prior });
                peerSignatures[s.source] = peers;
            }
        }
        internal static void AfterManager(SampleOneShotManager manager, IEnumerable<StratagemImpactAudio.Voice> voices)
        {
            if (!NativeRun.Active) return;
            SampleOneShot[] native = Samples(manager);
            foreach (var v in voices.Where(Eligible))
            {
                State s = Capture(v, native);
                if (before.TryGetValue(s.source, out State pre)
                    && (s.playing != pre.playing || s.registered != pre.registered || s.clip != pre.clip || s.cursor + 12000 < pre.cursor))
                    Record("state_changed_in_native_manager", new { before = pre, after = s });
                previous[s.source] = s;
            }
            if (previous.Count > 32)
                foreach (int key in previous.Keys.Where(k => !before.ContainsKey(k)).Take(previous.Count - 32).ToArray()) previous.Remove(key);
        }
        internal static State BeforeAppend(StratagemImpactAudio.Voice voice)
            => NativeRun.Active && Eligible(voice) && voice.sample != null ? Capture(voice, Samples(Find.SoundRoot?.oneShotManager)) : null;
        internal static void AfterAppend(StratagemImpactAudio.Voice voice, State pre, bool success)
        {
            if (pre == null) return;
            State post = Capture(voice, Samples(Find.SoundRoot?.oneShotManager));
            object pair = new { before = pre, after = post, success, lastInputEnd = voice.lastInputEnd };
            lastAppend[post.source] = pair;
            if (!success || pre.playing != post.playing || pre.registered != post.registered || pre.clip != post.clip || post.cursor + 12000 < pre.cursor)
                Record("state_changed_across_set_data", pair);
            if (lastAppend.Count > 32) lastAppend.Remove(lastAppend.Keys.First());
        }
        internal static void Admission(SampleOneShot sample, IEnumerable<StratagemImpactAudio.Voice> voices)
        {
            if (!NativeRun.Active || sample?.source == null) return;
            if (Eligible(sample) && !voices.Any(v => v.sample == sample))
                Record("after_new_native_380_admission", new { sample = Ref(sample), def = sample.subDef?.parentDef?.defName,
                    source = Id(sample.source), clip = sample.source.clip?.name, playing = sample.source.isPlaying,
                    peers = Samples(Find.SoundRoot?.oneShotManager).Where(s => s.source == sample.source).Select(s => new {
                        sample = Ref(s), def = s.subDef?.parentDef?.defName, contextValid = Context(s), source = Id(s.source) }).ToArray() });
            foreach (var former in voices.Where(v => Eligible(v) && v.source == sample.source && v.sample != sample))
                Record("native_source_reassigned", new { former = Capture(former, Samples(Find.SoundRoot?.oneShotManager)),
                    replacementSample = Ref(sample), replacementDef = sample.subDef?.parentDef?.defName,
                    replacementClip = sample.source.clip?.name, replacementClipId = Id(sample.source.clip),
                    lastKnown = previous.TryGetValue(Id(sample.source), out State last) ? last : null });
        }
        internal static void BeforeNativeAdd(SampleOneShotManager manager, SampleOneShot sample)
        {
            if (!NativeRun.Active || sample?.subDef?.parentDef == null) return;
            SampleOneShot[] native = Samples(manager); SubSoundDef def = sample.subDef;
            var same = native.Where(s => s.subDef == def || (!string.IsNullOrEmpty(s.subDef?.tag)
                && !string.IsNullOrEmpty(def.tag) && s.subDef.tag == def.tag)).ToArray();
            int max = def.parentDef.maxVoices;
            SampleOneShot evicted = null;
            if (same.Length >= max)
                try { evicted = LeastImportant?.Invoke(manager, new object[] { def }) as SampleOneShot; }
                catch (Exception error) { ObserverError("native_eviction_candidate_read", error); }
            if (!Eligible(sample) && !Eligible(evicted)) return;
            Record("before_native_voice_admission", new { sample = Ref(sample), def = def.parentDef.defName,
                source = Id(sample.source), clip = sample.source?.clip?.name, sameDefOrTag = same.Length, maxVoices = max,
                wouldEvict = same.Length >= max, candidateReadAvailable = evicted != null, candidateSample = Ref(evicted), candidateDef = evicted?.subDef?.parentDef?.defName,
                candidateSource = Id(evicted?.source), candidateClip = evicted?.source?.clip?.name,
                existing = same.Select(s => new { sample = Ref(s), def = s.subDef?.parentDef?.defName, source = Id(s.source), contextValid = Context(s) }).ToArray() });
        }
    }
    [HarmonyPatch(typeof(SampleOneShotManager), nameof(SampleOneShotManager.TryAddPlayingOneShot))]
    internal static class Orbital380NativeAddDiagnostics
    {
        static void Prefix(SampleOneShotManager __instance, SampleOneShot __0) => Orbital380AudioDiagnostics.BeforeNativeAdd(__instance, __0);
    }
}
