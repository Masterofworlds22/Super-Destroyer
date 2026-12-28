using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // Gatling-only extraction of the current CE-independent native admission,
    // complete resident PCM mixer and saved incoming clock. Native SoundStarter
    // still chooses grains and owns positional/volume/pause admission policy.
    public static class VanillaGatlingAudio
    {
        public const int SampleRate = 48000, CapacitySeconds = 48, MaxVoices = 16, MaxVoicesPerCall = 2, InputLimit = 180;
        public const float InputGain = .25f, FinalBangHoldSeconds = .25f, PostSalvoSeconds = 2.5f;
        const int GroupLimit = 64, EvidenceLimit = 4096, TerminalReserveSamples = SampleRate;
        internal sealed class Group
        {
            public int call, generation, inputs;
            public bool sealedInputs;
            public readonly List<Voice> voices = new List<Voice>();
        }
        internal sealed class Voice
        {
            public Group group;
            public Game game;
            public Map map;
            public AudioClip clip;
            public SampleOneShot sample;
            public AudioSource source;
            public float[] mixed;
            public readonly Dictionary<int, float[]> writes = new Dictionary<int, float[]>();
            public int lastInputEnd, lastCursor, inputs, postSalvoFirst = -1, postSalvoEnd = -1;
            public float rawPeak;
            public bool retired;
        }
        internal sealed class Incoming
        {
            public int call, start, end, seek, recordingSamples;
            public Game game;
            public Map map;
            public AudioClip clip;
            public SampleOneShot sample;
            public AudioSource source;
            public bool ownsClip;
        }
        sealed class Context { public int call, projectile; public Map map; }
        sealed class Scope : IDisposable
        {
            readonly Context previous;
            public Scope(Context previous) { this.previous = previous; }
            public void Dispose() { context = previous; }
        }
        public sealed class AdmissionState
        {
            internal Voice voice;
            internal Incoming incoming;
            internal GatlingMuzzleAudio.Admission muzzle;
        }
        public sealed class Observation
        {
            public string stage { get; set; }
            public int call { get; set; }
            public int projectile { get; set; }
            public int source { get; set; }
            public string clip { get; set; }
            public string variant { get; set; }
            public int tick { get; set; }
            public int sample { get; set; }
            public int inputs { get; set; }
            public int inputSamples { get; set; }
            public int inputOffset { get; set; }
            public int postSalvoFirst { get; set; }
            public int postSalvoEnd { get; set; }
            public float rawPeak { get; set; }
            public string reason { get; set; }
        }
        static readonly Dictionary<int, Group> groups = new Dictionary<int, Group>();
        static readonly List<Voice> voices = new List<Voice>();
        static readonly Dictionary<AudioClip, float[]> sourcePcm = new Dictionary<AudioClip, float[]>();
        static readonly Dictionary<int, Incoming> incoming = new Dictionary<int, Incoming>();
        static readonly Dictionary<int, int> incomingAttempts = new Dictionary<int, int>();
        static readonly List<Observation> evidence = new List<Observation>();
        static readonly System.Reflection.FieldInfo NativeSamples = AccessTools.Field(typeof(SampleOneShotManager), "samples");
        [ThreadStatic] static Context context;
        [ThreadStatic] static Incoming incomingAdmission;
        static int lastFrame = -1;
        public static int ActiveCount => voices.Count;
        public static IReadOnlyList<Observation> Events => evidence;
        public static bool IncomingPlaying(int callId) => incoming.TryGetValue(callId, out Incoming item)
            && item.source != null && item.sample?.source == item.source && item.source.clip == item.clip && item.source.isPlaying;
        public static object Snapshot() => new {
            impacts = voices.Select(v => new { call = v.group.call, source = v.source == null ? -1 : v.source.GetInstanceID(),
                clip = v.clip?.name, inputs = v.group.inputs, cursor = v.source == null ? v.lastCursor : v.source.PlaybackFrame(),
                v.lastInputEnd, v.postSalvoFirst, v.postSalvoEnd, owned = Owned(v) }).ToArray(),
            incoming = incoming.Values.Select(i => new { i.call, i.start, i.end, i.seek, i.recordingSamples,
                source = i.source == null ? -1 : i.source.GetInstanceID(),
                cursor = i.source == null ? 0 : i.source.PlaybackFrame(),
                position = i.source == null ? Vector3.zero : i.source.transform.position }).ToArray()
        };
        public static IDisposable EnterImpact(int callId, Map map, int projectileId)
        {
            Context previous = context;
            context = callId > 0 && map != null ? new Context { call = callId, map = map, projectile = projectileId } : null;
            return new Scope(previous);
        }
        internal static bool BeforeAdmission(SubSoundDef definition, ref AudioClip clip, ref SampleOneShot result, out AdmissionState state)
        {
            state = null;
            if (GatlingMuzzleAudio.BeforeAdmission(definition, ref clip, out GatlingMuzzleAudio.Admission muzzle))
            { state = new AdmissionState { muzzle = muzzle }; return true; }
            if (incomingAdmission != null && definition?.parentDef?.defName == "SD_GatlingIncomingEvent")
            {
                Incoming flight = incomingAdmission;
                float[] recording = clip == null ? null : Pcm(clip);
                if (recording == null) { result = null; return false; }
                AudioClip holder = OwnedMixClip.Mono(clip.name, SampleRate * CapacitySeconds, SampleRate);
                if (!holder.SetData(recording, 0)) { UnityEngine.Object.Destroy(holder); throw new InvalidOperationException("Cannot write owned Gatling incoming holder."); }
                flight.clip = holder; flight.ownsClip = true; flight.recordingSamples = recording.Length;
                clip = holder; state = new AdmissionState { incoming = flight };
                return true;
            }
            Context hit = context;
            if (hit == null || definition?.parentDef?.defName != "SD_GatlingImpact") return true;
            if (Current.Game == null || hit.map != Find.CurrentMap || clip == null) { result = null; return false; }
            HashSet<SampleOneShot> playing = Playing();
            foreach (Voice stale in voices.Where(v => !Owned(v) || !v.source.isPlaying || !playing.Contains(v.sample)
                || v.game != Current.Game || v.map != Find.CurrentMap).ToArray()) Retire(stale, "stale_before_contact", false);
            if (!groups.TryGetValue(hit.call, out Group group))
            {
                foreach (int key in groups.Where(p => p.Value.voices.Count == 0).Select(p => p.Key).Take(GroupLimit / 2).ToArray())
                    if (groups.Count >= GroupLimit) groups.Remove(key);
                if (groups.Count >= GroupLimit) { result = null; return false; }
                groups[hit.call] = group = new Group { call = hit.call };
            }
            if (group.sealedInputs || group.inputs >= InputLimit) { result = null; return false; }
            float[] input = Pcm(clip);
            if (input == null) { result = null; return false; }
            string variant = clip.name;
            Voice target = group.voices.LastOrDefault(v => Owned(v) && v.source.isPlaying && playing.Contains(v.sample));
            int offset = target == null ? 0 : target.source.PlaybackFrame() + WriteLeadSamples();
            if (target != null && offset + input.Length > target.mixed.Length - TerminalReserveSamples) target = null;
            if (target != null)
            {
                Append(target, input, offset);
                Observe("input", target, hit.projectile, variant, input.Length, offset);
                // The skipped native factory owns TryAddPlayingOneShot. Return
                // its existing admitted sample without inserting it twice.
                result = target.sample;
                return false;
            }
            if (voices.Count >= MaxVoices || group.voices.Count >= MaxVoicesPerCall)
            { result = null; return false; }
            target = new Voice { group = group, game = Current.Game, map = hit.map, mixed = new float[SampleRate * CapacitySeconds] };
            target.clip = OwnedMixClip.Mono("GatlingImpactMix_" + hit.call + "_" + ++group.generation, target.mixed.Length, SampleRate);
            state = new AdmissionState { voice = target };
            voices.Add(target); group.voices.Add(target);
            Append(target, input, 0);
            Observe("input", target, hit.projectile, variant, input.Length, 0);
            clip = target.clip;
            return true;
        }
        internal static void AfterAdmission(AdmissionState state, SampleOneShot sample)
        {
            GatlingMuzzleAudio.AfterAdmission(state?.muzzle, sample);
            // Source-pool reuse changes ownership even if a clip happens to be
            // identical. Never mutate a former owner's newly admitted source.
            if (sample?.source != null)
            {
                foreach (Voice former in voices.Where(v => v.source == sample.source && v.sample != sample).ToArray()) Retire(former, "source_reassigned", false);
                foreach (Incoming former in incoming.Values.Where(v => v.source == sample.source && v.sample != sample).ToArray()) DetachIncoming(former, false);
            }
            if (state?.incoming != null)
            {
                Incoming flight = state.incoming;
                if (sample?.source == null) { DetachIncoming(flight, false); return; }
                if (flight.clip == null || sample.source.clip != flight.clip) { DetachIncoming(flight, false); return; }
                flight.sample = sample; flight.source = sample.source;
                flight.source.SeekFrame(Mathf.Clamp(flight.seek, 0, flight.recordingSamples - 1));
                ObserveIncoming("incoming_admitted", flight);
                return;
            }
            Voice voice = state?.voice;
            if (voice == null) return;
            voice.sample = sample; voice.source = sample?.source;
            if (!Owned(voice)) { Retire(voice, "admission_denied", false); return; }
            Observe("admitted", voice);
        }
        internal static Exception AdmissionFailed(Exception error, AdmissionState state, SampleOneShot sample)
        {
            if (error == null || state == null) return error;
            if (state.voice != null)
            {
                state.voice.sample = sample; state.voice.source = sample?.source;
                Retire(state.voice, "admission_exception", true);
            }
            if (state.incoming != null)
            {
                state.incoming.sample = sample; state.incoming.source = sample?.source;
                DetachIncoming(state.incoming, true);
            }
            return error;
        }
        static int WriteLeadSamples()
        { AudioSettings.GetDSPBufferSize(out int size, out int count); return Mathf.Clamp(size * 2, 256, SampleRate / 10); }
        static float[] Pcm(AudioClip clip)
        {
            if (sourcePcm.TryGetValue(clip, out float[] mono)) return mono;
            if (clip.frequency != SampleRate || clip.samples <= 0 || clip.length > 20f || clip.channels < 1 || clip.channels > 2)
            { Log.ErrorOnce("[SuperDestroyer] Gatling recording violates finite 48kHz source contract.", 813175); return null; }
            float[] raw = new float[clip.samples * clip.channels];
            if (!clip.GetData(raw, 0)) { Log.ErrorOnce("[SuperDestroyer] Cannot read complete Gatling PCM.", 813176); return null; }
            mono = new float[clip.samples];
            for (int i = 0; i < mono.Length; i++)
            { float sum = 0f; for (int c = 0; c < clip.channels; c++) sum += raw[i * clip.channels + c]; mono[i] = sum / clip.channels; }
            sourcePcm.Add(clip, mono); return mono;
        }
        static void Append(Voice voice, float[] input, int offset)
        {
            if (!voice.writes.TryGetValue(input.Length, out float[] write)) voice.writes[input.Length] = write = new float[input.Length];
            for (int i = 0; i < input.Length; i++)
            {
                float value = voice.mixed[offset + i] + input[i] * InputGain;
                voice.mixed[offset + i] = value;
                float absolute = value < 0f ? -value : value;
                if (absolute > voice.rawPeak) voice.rawPeak = absolute;
                if (absolute > .9f) value = (value < 0f ? -1f : 1f) * (.9f + .099f * (float)Math.Tanh((absolute - .9f) / .099f));
                write[i] = value;
            }
            if (!voice.clip.SetData(write, offset)) throw new InvalidOperationException("Cannot write owned Gatling PCM.");
            voice.lastInputEnd = Math.Max(voice.lastInputEnd, offset + input.Length);
            voice.inputs++; voice.group.inputs++;
        }
        static bool Owned(Voice voice) => !voice.retired && voice.sample != null && voice.source != null
            && voice.sample.source == voice.source && voice.clip != null && voice.source.clip == voice.clip;
        static List<SampleOneShot> NativeList() => Find.SoundRoot?.oneShotManager == null ? null
            : NativeSamples.GetValue(Find.SoundRoot.oneShotManager) as List<SampleOneShot>;
        static HashSet<SampleOneShot> Playing() => Find.SoundRoot?.oneShotManager?.PlayingOneShots != null
            ? new HashSet<SampleOneShot>(Find.SoundRoot.oneShotManager.PlayingOneShots) : new HashSet<SampleOneShot>();
        public static void Tick()
        {
            if (lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            HashSet<SampleOneShot> admitted = Playing();
            foreach (Voice voice in voices.ToArray())
            {
                if (voice.game != Current.Game || voice.map != Find.CurrentMap) { Retire(voice, "map_or_game_exit", true); continue; }
                if (!Owned(voice) || !admitted.Contains(voice.sample)) { Retire(voice, "ownership_lost", false); continue; }
                int cursor = voice.source.PlaybackFrame();
                bool paused = Find.TickManager?.Paused == true;
                CallRecord call = SDService.Registry?.GetCall(voice.group.call);
                if (!paused && voice.postSalvoEnd < 0 && call != null && (call.phase == CallPhase.Complete || call.phase == CallPhase.Cancelled)
                    && !Effects.HasLiveProjectiles(call, voice.map)) ApplyRelease(voice);
                if (voice.postSalvoEnd >= 0 && voice.source.isPlaying && cursor >= voice.postSalvoEnd)
                { voice.lastCursor = cursor; Retire(voice, "bounded_post_salvo_tail_consumed", true); continue; }
                if (voice.source.isPlaying && cursor >= voice.lastInputEnd)
                { voice.lastCursor = cursor; Retire(voice, "full_tail_consumed", true); continue; }
                if (!voice.source.isPlaying && !paused) { Retire(voice, "native_stop", false); continue; }
                if (cursor + SampleRate / 4 < voice.lastCursor) { Retire(voice, "unexpected_cursor_reset", true); continue; }
                voice.lastCursor = cursor;
            }
            GatlingMuzzleAudio.Sweep(admitted);
            SweepIncoming(admitted);
        }
        static void ApplyRelease(Voice voice)
        {
            int first = Math.Min(voice.lastInputEnd, voice.source.PlaybackFrame() + WriteLeadSamples());
            int end = Math.Min(voice.lastInputEnd, first + Mathf.RoundToInt(PostSalvoSeconds * SampleRate));
            if (end <= first) return;
            int hold = Math.Min(end - first - 1, Mathf.RoundToInt(FinalBangHoldSeconds * SampleRate));
            float[] write = new float[voice.lastInputEnd - first];
            for (int i = 0; i < write.Length; i++)
            {
                float gain = i <= hold ? 1f : i >= end - first ? 0f : 1f - Mathf.SmoothStep(0f, 1f, (i - hold) / (float)(end - first - hold));
                float value = voice.mixed[first + i], absolute = value < 0f ? -value : value;
                if (absolute > .9f) value = (value < 0f ? -1f : 1f) * (.9f + .099f * (float)Math.Tanh((absolute - .9f) / .099f));
                write[i] = value * gain;
            }
            if (!voice.clip.SetData(write, first)) throw new InvalidOperationException("Cannot write Gatling final envelope.");
            voice.postSalvoFirst = first; voice.postSalvoEnd = end; voice.group.sealedInputs = true;
            Observe("post_salvo_envelope", voice);
        }
        static void Retire(Voice voice, string reason, bool stop)
        {
            if (voice.retired) return;
            bool owned = Owned(voice);
            Observe("retired", voice, reason: reason);
            if (stop && owned) voice.source.Stop();
            voice.retired = true; voices.Remove(voice); voice.group.voices.Remove(voice);
            if (voice.group.sealedInputs && voice.group.voices.Count == 0) groups.Remove(voice.group.call);
            List<SampleOneShot> native = NativeList();
            if (voice.sample != null && native != null && native.Remove(voice.sample)) voice.sample.SampleCleanup();
            OwnedMixClip.Retire(voice.clip, voice.source, voice.sample);
            voice.mixed = null; voice.writes.Clear();
        }
        public static void MaintainIncoming(CallRecord call, Map map)
        {
            if (call.kind != StratagemKind.Gatling || map != Find.CurrentMap || call.map != map || call.startTick < 0) return;
            int now = SDService.Tick, start = call.startTick - Effects.OrbitalFireLeadTicks, end = Effects.GatlingGunEndTick(call);
            if ((call.phase != CallPhase.Beacon && call.phase != CallPhase.Effect) || now < start || now >= end)
            { if (incoming.TryGetValue(call.id, out Incoming ended)) DetachIncoming(ended, true); return; }
            if (incoming.ContainsKey(call.id)) return;
            if (incomingAttempts.TryGetValue(call.id, out int attempted) && now < attempted + 60) return;
            incomingAttempts[call.id] = now;
            if (DefDatabase<SoundDef>.GetNamedSilentFail("SD_GatlingIncomingEvent") == null) return;
            call.firingAnnounced = call.incomingAnnounced = true;
            Incoming item = new Incoming { call = call.id, game = Current.Game, map = map, start = start, end = end,
                seek = Math.Max(0, Mathf.RoundToInt((now - start) / 60f * SampleRate)) };
            incoming[call.id] = item;
            Incoming previous = incomingAdmission; incomingAdmission = item;
            try { Effects.PlayOrbitalCue("SD_GatlingIncomingEvent", call, map); }
            finally { incomingAdmission = previous; if (item.sample == null) DetachIncoming(item, false); }
        }
        static void SweepIncoming(HashSet<SampleOneShot> admitted)
        {
            foreach (Incoming item in incoming.Values.ToArray())
            {
                bool owned = item.source != null && item.sample?.source == item.source && item.source.clip == item.clip;
                CallRecord call = SDService.Registry?.GetCall(item.call);
                bool done = item.game != Current.Game || item.map != Find.CurrentMap || call == null
                    || call.phase == CallPhase.Cancelled || call.phase == CallPhase.Complete || SDService.Tick >= item.end;
                if (!owned || !admitted.Contains(item.sample) || done) { DetachIncoming(item, true); continue; }
                int expected = Mathf.RoundToInt((SDService.Tick - item.start) / 60f * SampleRate);
                if (Math.Abs(item.source.PlaybackFrame() - expected) > SampleRate / 4)
                    item.source.SeekFrame(Mathf.Clamp(expected, 0, item.recordingSamples - 1));
                item.source.transform.position = Effects.CallSkySource(call, item.map).Yto0();
            }
            foreach (int id in incomingAttempts.Keys.Where(id => SDService.Registry?.GetCall(id) == null).ToArray()) incomingAttempts.Remove(id);
        }
        static void DetachIncoming(Incoming item, bool stopOwned)
        {
            List<SampleOneShot> native = NativeList();
            bool registered = item.sample != null && native != null && native.Contains(item.sample);
            bool owned = item.source != null && item.sample?.source == item.source && item.source.clip == item.clip;
            ObserveIncoming("incoming_retired", item);
            if (stopOwned && registered && owned && item.source.isPlaying) item.source.Stop();
            if (registered && native.Remove(item.sample)) item.sample.SampleCleanup();
            if (item.ownsClip && item.clip != null)
            { OwnedMixClip.Retire(item.clip, item.source, item.sample); item.ownsClip = false; }
            if (incoming.TryGetValue(item.call, out Incoming current) && ReferenceEquals(current, item)) incoming.Remove(item.call);
        }
        public static void Prune(IEnumerable<CallRecord> calls)
        {
            HashSet<int> ids = new HashSet<int>(calls.Select(c => c.id));
            foreach (int key in groups.Where(p => p.Value.voices.Count == 0 && !ids.Contains(p.Key)).Select(p => p.Key).ToArray()) groups.Remove(key);
        }
        public static void Reset()
        {
            GatlingMuzzleAudio.Reset();
            foreach (Voice voice in voices.ToArray()) Retire(voice, "reset", true);
            foreach (Incoming item in incoming.Values.ToArray()) DetachIncoming(item, true);
            groups.Clear(); incoming.Clear(); incomingAttempts.Clear(); sourcePcm.Clear(); evidence.Clear();
            context = null; incomingAdmission = null; lastFrame = -1;
        }
        static void Observe(string stage, Voice voice, int projectile = -1, string variant = null, int inputSamples = 0, int offset = 0, string reason = null)
        {
            if (!SDArgs.Native || evidence.Count >= EvidenceLimit) return;
            evidence.Add(new Observation { stage = stage, call = voice.group.call, projectile = projectile,
                source = voice.source == null ? -1 : voice.source.GetInstanceID(), clip = voice.clip?.name, variant = variant,
                tick = SDService.Tick, sample = voice.source == null ? voice.lastCursor : voice.source.PlaybackFrame(),
                inputs = voice.group.inputs, inputSamples = inputSamples, inputOffset = offset,
                postSalvoFirst = voice.postSalvoFirst, postSalvoEnd = voice.postSalvoEnd, rawPeak = voice.rawPeak, reason = reason });
        }
        static void ObserveIncoming(string stage, Incoming item)
        {
            if (!SDArgs.Native || evidence.Count >= EvidenceLimit) return;
            evidence.Add(new Observation { stage = stage, call = item.call, source = item.source == null ? -1 : item.source.GetInstanceID(),
                clip = item.clip?.name, tick = SDService.Tick, sample = item.source == null ? 0 : item.source.PlaybackFrame(), inputSamples = item.recordingSamples });
        }
    }
    [HarmonyPatch(typeof(SampleOneShot), nameof(SampleOneShot.TryMakeAndPlay))]
    internal static class VanillaGatlingNativeAdmission
    {
        public static bool Prefix(SubSoundDef __0, ref AudioClip __1, ref SampleOneShot __result, out VanillaGatlingAudio.AdmissionState __state)
            => VanillaGatlingAudio.BeforeAdmission(__0, ref __1, ref __result, out __state);
        public static void Postfix(VanillaGatlingAudio.AdmissionState __state, SampleOneShot __result)
            => VanillaGatlingAudio.AfterAdmission(__state, __result);
        public static Exception Finalizer(Exception __exception, VanillaGatlingAudio.AdmissionState __state, SampleOneShot __result)
            => VanillaGatlingAudio.AdmissionFailed(__exception, __state, __result);
    }
    [HarmonyPatch(typeof(SampleOneShotManager), nameof(SampleOneShotManager.SampleOneShotManagerUpdate))]
    internal static class VanillaGatlingNativeSweep
    { public static void Postfix() => VanillaGatlingAudio.Tick(); }
}
