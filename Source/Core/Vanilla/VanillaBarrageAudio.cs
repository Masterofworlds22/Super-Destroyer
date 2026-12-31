using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // Finite role-specific barrage mixes reuse native-admitted resident voices.
    // Complete recorded inputs survive the native finite world-source pool.
    public static class VanillaBarrageAudio
    {
        public const int SampleRate = 48000, CapacitySeconds = 48, MaxVoices = 16, MaxVoicesPerRole = 2;
        public const float InputGain = 1f;
        const int GroupLimit = 128, InputLimit = 18, EvidenceLimit = 4096, TerminalReserveSamples = SampleRate;
        internal sealed class Group
        {
            public int call, generation, inputs;
            public string role;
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
            public readonly List<Owned120Input> owned120Inputs = new List<Owned120Input>();
            public int lastInputEnd, lastCursor, generation;
            public int eagle500StopFirst = -1, eagle500StopEnd = -1;
            public float rawPeak;
            public bool retired;
            public Input pending;
            public EagleAirstrikeFlybyClock.State flyby;
        }
        internal sealed class Input { public string variant; }
        internal sealed class Owned120Input
        {
            public int call, shell, projectile, generation, offset;
            public float[] pcm;
            public float gain;
            public int stopFirst = -1, stopEnd = -1;
        }
        sealed class Context
        { public int call, projectile, shell; public string role, variant; public Map map; public float[] pcm; }
        sealed class Scope : IDisposable
        {
            readonly Context previous;
            public Scope(Context previous) { this.previous = previous; }
            public void Dispose() { context = previous; }
        }
        public sealed class AdmissionState { internal Voice voice; }
        public sealed class Observation
        {
            public string stage, role, clip, variant, reason;
            public int call, shell, projectile, source, tick, sample, inputs, inputSamples, inputOffset, lastInputEnd, generation;
            public int inputStopFirst = -1, inputStopEnd = -1;
            public float rawPeak;
        }
        static readonly Dictionary<long, Group> groups = new Dictionary<long, Group>();
        static readonly List<Voice> voices = new List<Voice>();
        static readonly Dictionary<AudioClip, float[]> sourcePcm = new Dictionary<AudioClip, float[]>();
        static readonly List<Observation> evidence = new List<Observation>();
        static readonly System.Reflection.FieldInfo NativeSamples = AccessTools.Field(typeof(SampleOneShotManager), "samples");
        [ThreadStatic] static Context context;
        static int lastFrame = -1;
        public static int ActiveCount => voices.Count;
        public static IReadOnlyList<Observation> Events => evidence;
        public static object Snapshot() => voices.Select(v => new { call = v.group.call, v.group.role,
            source = v.source == null ? -1 : v.source.GetInstanceID(), clip = v.clip?.name,
            cursor = v.source == null ? v.lastCursor : v.source.PlaybackFrame(), inputs = v.group.inputs,
            v.lastInputEnd, v.generation, owned = Owned(v), owned120Inputs = v.owned120Inputs.Select(i => new {
                i.call, i.shell, i.projectile, i.generation, i.offset, samples = i.pcm.Length, i.gain, i.stopFirst, i.stopEnd }).ToArray() }).ToArray();
        public static IDisposable EnterImpact(int callId, Map map, int projectileId, int shell, bool is120 = false, bool isWalking = false)
            => Enter(callId, map, projectileId, shell, is120 ? "Orbital120Impact" : isWalking ? "OrbitalWalkingImpact" : "Orbital380Impact", null, null);
        internal static IDisposable EnterIncoming(int callId, Map map, int shell, float[] pcm, string variant, bool isWalking = false)
            => Enter(callId, map, -1, shell, isWalking ? "OrbitalWalkingIncoming" : "Orbital380Incoming", pcm, variant);
        internal static IDisposable EnterOrbital120Cue(int callId, Map map, string role, int shell, int projectile)
        {
            if ((role != "Orbital120Fire" && role != "Orbital120Incoming") || shell < 0 || projectile <= 0)
                throw new ArgumentException("Invalid physical120 audio owner.");
            return Enter(callId, map, projectile, shell, role, null, null);
        }
        internal static IDisposable EnterAirstrikeCue(int callId, Map map, string role)
        {
            if (role != "AirstrikeIncoming" && role != "AirstrikeFlyby") throw new ArgumentException("Unknown Airstrike cue role.");
            return Enter(callId, map, -1, -1, role, null, null);
        }
        internal static IDisposable EnterAirstrikeImpact(int callId, Map map, int projectile, int shell)
            => Enter(callId, map, projectile, shell, "AirstrikeImpact", null, null);
        internal static IDisposable EnterEagle500Cue(int callId, Map map, string role)
        {
            if (role != "Eagle500Incoming" && role != "Eagle500Flyby" && role != "Eagle500Contact")
                throw new ArgumentException("Unknown500kg cue role.");
            return Enter(callId, map, -1, -1, role, null, null);
        }
        internal static IDisposable EnterEagle500Impact(int callId, Map map, int projectile)
            => Enter(callId, map, projectile, -1, "Eagle500Impact", null, null);
        internal static IDisposable EnterSentryShot(Building_SDSentry sentry, int projectile, int emission)
            => Enter(sentry.callId, sentry.Map, projectile, emission, "SentryAutocannonShot", null, null);
        internal static IDisposable EnterSentryImpact(int call, Map map, int projectile, int emission)
            => Enter(call, map, projectile, emission, "SentryAutocannonImpact", null, null);
        internal static IDisposable EnterRocketShot(Building_SDSentry sentry, int projectile, int emission)
            => Enter(sentry.callId, sentry.Map, projectile, emission, "SentryRocketShot", null, null);
        internal static IDisposable EnterRocketImpact(int call, Map map, int projectile, int emission)
            => Enter(call, map, projectile, emission, "SentryRocketImpact", null, null);
        internal static void SealSentryShots(Building_SDSentry sentry)
        {
            if (sentry?.kind != StratagemKind.SentryAutocannon && sentry?.kind != StratagemKind.SentryRocket) return;
            long key = ((long)sentry.callId << 5) | (sentry.kind == StratagemKind.SentryRocket ? 17u : 15u);
            if (groups.TryGetValue(key, out Group group)) group.sealedInputs = true;
        }
        static IDisposable Enter(int call, Map map, int projectile, int shell, string role, float[] pcm, string variant)
        {
            Context previous = context;
            context = call > 0 && map != null ? new Context { call = call, map = map, projectile = projectile, shell = shell,
                role = role, pcm = pcm, variant = variant } : null;
            return new Scope(previous);
        }
        internal static bool BeforeAdmission(SubSoundDef definition, ref AudioClip clip, ref SampleOneShot result, out AdmissionState state)
        {
            state = null;
            Context hit = context;
            if (hit == null || definition?.parentDef?.defName != "SD_" + hit.role) return true;
            if (Current.Game == null || hit.map != Find.CurrentMap || clip == null) { result = null; return false; }
            // The independently delayed contact tail never shares the body stop.
            if (hit.role == "Eagle500Contact" && clip.name == "Eagle500ContactTail01")
                hit = new Context { call = hit.call, map = hit.map, role = "Eagle500ContactTail", shell = -1, projectile = -1 };
            HashSet<SampleOneShot> playing = Playing();
            foreach (Voice stale in voices.Where(v => !Owned(v) || !playing.Contains(v.sample)
                || v.game != Current.Game || v.map != Find.CurrentMap || !v.source.isPlaying && Find.TickManager?.Paused != true).ToArray())
                Retire(stale, "stale_before_input", false);
            int roleId = hit.role == "Orbital380Incoming" ? 0 : hit.role == "Orbital380Impact" ? 1
                : hit.role == "Orbital120Fire" ? 2 : hit.role == "Orbital120Incoming" ? 3 : hit.role == "Orbital120Impact" ? 4
                : hit.role == "OrbitalWalkingIncoming" ? 5 : hit.role == "OrbitalWalkingImpact" ? 6
                : hit.role == "AirstrikeIncoming" ? 7 : hit.role == "AirstrikeFlyby" ? 8 : hit.role == "AirstrikeImpact" ? 9
                : hit.role == "Eagle500Incoming" ? 10 : hit.role == "Eagle500Flyby" ? 11 : hit.role == "Eagle500Contact" ? 12
                : hit.role == "Eagle500ContactTail" ? 13 : hit.role == "Eagle500Impact" ? 14
                : hit.role == "SentryAutocannonShot" ? 15 : hit.role == "SentryAutocannonImpact" ? 16
                : hit.role == "SentryRocketShot" ? 17 : hit.role == "SentryRocketImpact" ? 18
                : throw new InvalidOperationException("Unknown barrage mix role.");
            // Five bits keep all nineteen orbital/aircraft/sentry roles distinct.
            long key = ((long)hit.call << 5) | (uint)roleId;
            if (!groups.TryGetValue(key, out Group group))
            {
                foreach (long old in groups.Where(p => p.Value.voices.Count == 0).Select(p => p.Key).Take(GroupLimit / 2).ToArray())
                    if (groups.Count >= GroupLimit) groups.Remove(old);
                if (groups.Count >= GroupLimit) { result = null; return false; }
                groups[key] = group = new Group { call = hit.call, role = hit.role };
            }
            int inputLimit = hit.role == "SentryRocketShot" || hit.role == "SentryRocketImpact" ? 32
                : hit.role == "SentryAutocannonShot" || hit.role == "SentryAutocannonImpact" ? 36
                // Napalm shares all three 120 mm roles with HE, but fires five rounds per salvo.
                : (hit.role == "Orbital120Fire" || hit.role == "Orbital120Incoming" || hit.role == "Orbital120Impact")
                    && SDService.Registry?.GetCall(hit.call)?.kind == StratagemKind.OrbitalNapalm ? OrbitalBarrageProfiles.Napalm.shots
                : hit.role == "AirstrikeImpact" ? EagleAirstrikeAudio.ImpactInputLimit
                : hit.role == "AirstrikeIncoming" || hit.role == "AirstrikeFlyby" || hit.role.StartsWith("Eagle500", StringComparison.Ordinal) ? 1 : InputLimit;
            if (group.inputs >= inputLimit || group.sealedInputs) { result = null; return false; }
            if (hit.role == "Orbital120Incoming" && group.voices.Any(v => v.owned120Inputs.Any(i => i.shell == hit.shell && i.projectile == hit.projectile)))
            { result = null; return false; }
            int take = -1;
            AudioClip recording = hit.role == "AirstrikeImpact"
                ? AirstrikeImpactMix.Select(hit.call, hit.shell, out take) : clip;
            float[] input = hit.pcm ?? ResidentMono(recording);
            if (take >= 0) input = AirstrikeImpactMix.Prepare(take, input, group.inputs);
            if (input == null || input.Length == 0 || input.Length > SampleRate * 20) { result = null; return false; }
            string variant = hit.variant ?? recording.name;
            Voice target = group.voices.LastOrDefault(v => Owned(v) && v.source.isPlaying && playing.Contains(v.sample));
            int offset = target == null ? 0 : target.source.PlaybackFrame() + WriteLeadSamples();
            if (target != null && offset + input.Length > target.mixed.Length - TerminalReserveSamples) target = null;
            if (target != null)
            {
                Append(target, input, offset, hit);
                Observe("input", target, hit.shell, hit.projectile, variant, input.Length, offset);
                result = target.sample;
                return false;
            }
            if (voices.Count >= MaxVoices || group.voices.Count >= MaxVoicesPerRole) { result = null; return false; }
            target = new Voice { group = group, game = Current.Game, map = hit.map, mixed = new float[SampleRate * CapacitySeconds] };
            target.generation = ++group.generation;
            target.clip = OwnedMixClip.Mono(hit.role + "Mix_" + hit.call + "_" + target.generation, target.mixed.Length, SampleRate);
            target.pending = new Input { variant = variant };
            voices.Add(target); group.voices.Add(target); state = new AdmissionState { voice = target };
            Append(target, input, 0, hit);
            Observe("input", target, hit.shell, hit.projectile, variant, input.Length, 0);
            clip = target.clip;
            return true;
        }
        internal static void AfterAdmission(AdmissionState state, SampleOneShot sample)
        {
            if (sample?.source != null)
                foreach (Voice former in voices.Where(v => v.source == sample.source && v.sample != sample).ToArray())
                    Retire(former, "source_reassigned", false);
            Voice voice = state?.voice;
            if (voice == null) return;
            voice.sample = sample; voice.source = sample?.source;
            if (!Owned(voice)) { Retire(voice, "admission_denied", false); return; }
            EagleAirstrikeFlybyClock.Attach(voice);
            voice.pending = null;
            Observe("admitted", voice);
        }
        internal static Exception AdmissionFailed(Exception error, AdmissionState state, SampleOneShot sample)
        {
            if (error != null && state?.voice != null)
            { state.voice.sample = sample; state.voice.source = sample?.source; Retire(state.voice, "admission_exception", true); }
            return error;
        }
        static int WriteLeadSamples()
        { AudioSettings.GetDSPBufferSize(out int size, out int count); return Mathf.Clamp(size * 2, 256, SampleRate / 10); }
        internal static float[] ResidentMono(AudioClip clip)
        {
            if (sourcePcm.TryGetValue(clip, out float[] mono)) return mono;
            if (clip.frequency != SampleRate || clip.samples <= 0 || clip.length > 20f || clip.channels < 1 || clip.channels > 2)
                throw new InvalidOperationException("Barrage recording violates finite resident48kHz contract.");
            float[] raw = new float[clip.samples * clip.channels];
            if (!clip.GetData(raw, 0)) throw new InvalidOperationException("Cannot read complete barrage PCM.");
            mono = new float[clip.samples];
            for (int i = 0; i < mono.Length; i++)
            { float sum = 0f; for (int c = 0; c < clip.channels; c++) sum += raw[i * clip.channels + c]; mono[i] = sum / clip.channels; }
            sourcePcm.Add(clip, mono); return mono;
        }
        static void Append(Voice voice, float[] input, int offset, Context hit)
        {
            if (!voice.writes.TryGetValue(input.Length, out float[] write)) voice.writes[input.Length] = write = new float[input.Length];
            bool heavyBomb = voice.group.role == "Eagle500Impact";
            float inputGain = voice.group.role == "AirstrikeImpact" && voice.group.inputs == 0
                ? AirstrikeImpactMix.BedGain : InputGain;
            for (int i = 0; i < input.Length; i++)
            {
                float value = voice.mixed[offset + i] + input[i] * (heavyBomb ? EagleBlastMix.Gain(i) : inputGain);
                voice.mixed[offset + i] = value;
                float absolute = Mathf.Abs(value); voice.rawPeak = Mathf.Max(voice.rawPeak, absolute);
                if (absolute > .9f) value = Mathf.Sign(value) * (.9f + .099f * (float)Math.Tanh((absolute - .9f) / .099f));
                write[i] = value;
            }
            if (!voice.clip.SetData(write, offset)) throw new InvalidOperationException("Cannot write owned barrage PCM.");
            if (hit.role == "Orbital120Incoming")
                voice.owned120Inputs.Add(new Owned120Input { call = hit.call, shell = hit.shell, projectile = hit.projectile,
                    generation = voice.generation, pcm = input, offset = offset, gain = InputGain });
            voice.lastInputEnd = Math.Max(voice.lastInputEnd, offset + input.Length); voice.group.inputs++;
        }
        static bool Owned(Voice voice) => !voice.retired && voice.sample != null && voice.source != null
            && voice.sample.source == voice.source && voice.clip != null && voice.source.clip == voice.clip;
        static List<SampleOneShot> NativeList() => Find.SoundRoot?.oneShotManager == null ? null
            : NativeSamples.GetValue(Find.SoundRoot.oneShotManager) as List<SampleOneShot>;
        static HashSet<SampleOneShot> Playing() => Find.SoundRoot?.oneShotManager?.PlayingOneShots != null
            ? new HashSet<SampleOneShot>(Find.SoundRoot.oneShotManager.PlayingOneShots) : new HashSet<SampleOneShot>();
        public static void Tick()
        {
            if (lastFrame == Time.frameCount) return; lastFrame = Time.frameCount;
            HashSet<SampleOneShot> admitted = Playing();
            foreach (Voice voice in voices.ToArray())
            {
                if (voice.game != Current.Game || voice.map != Find.CurrentMap) { Retire(voice, "map_or_game_exit", true); continue; }
                if (!Owned(voice) || !admitted.Contains(voice.sample)) { Retire(voice, "ownership_lost", false); continue; }
                if (voice.group.role == "Orbital380Incoming" || voice.group.role == "OrbitalWalkingIncoming"
                    || voice.group.role == "Orbital120Fire" || voice.group.role == "Orbital120Incoming")
                {
                    CallRecord call = SDService.Registry?.GetCall(voice.group.call);
                    if (call != null && call.map == voice.map)
                        voice.source.transform.position = Effects.CallSkySource(call, voice.map).Yto0();
                }
                EagleAirstrikeFlybyClock.Update(voice);
                int cursor = voice.source.PlaybackFrame();
                bool paused = Find.TickManager?.Paused == true;
                if (voice.eagle500StopEnd >= 0 && voice.source.isPlaying && cursor >= voice.eagle500StopEnd)
                { voice.lastCursor = cursor; Observe("native_stop_complete", voice); Retire(voice, "native_500_body_stop_consumed", true); continue; }
                if (voice.source.isPlaying && cursor >= voice.lastInputEnd)
                { voice.lastCursor = cursor; Retire(voice, "full_tail_consumed", true); continue; }
                if (!voice.source.isPlaying && !paused) { Retire(voice, "native_stop", false); continue; }
                if (cursor + SampleRate / 4 < voice.lastCursor) { Retire(voice, "unexpected_cursor_reset", true); continue; }
                voice.lastCursor = cursor;
            }
        }
        static void Retire(Voice voice, string reason, bool stop)
        {
            if (voice.retired) return;
            bool owned = Owned(voice); EagleAirstrikeFlybyClock.Retire(voice, reason); Observe("retired", voice, reason: reason);
            if (stop && owned) voice.source.Stop();
            voice.retired = true; voices.Remove(voice); voice.group.voices.Remove(voice);
            List<SampleOneShot> native = NativeList();
            // A reassigned source belongs to its new sample; never clean it up
            // through the former sample merely because the object is reused.
            if (voice.sample != null && native != null && native.Remove(voice.sample) && owned) voice.sample.SampleCleanup();
            OwnedMixClip.Retire(voice.clip, voice.source, voice.sample);
            voice.mixed = null; voice.writes.Clear(); voice.owned120Inputs.Clear();
        }
        // Only this physical shell's incoming contribution is faded/removed.
        // The resident voice and overlapping shells retain their original PCM.
        internal static void StopOrbital120Input(int callId, int shell, int projectile, Map map)
        {
            if (callId <= 0 || shell < 0 || projectile <= 0 || map == null || map != Find.CurrentMap || Current.Game == null) return;
            var manager = Find.SoundRoot?.oneShotManager;
            if (manager == null) return;
            HashSet<SampleOneShot> admitted = Playing();
            foreach (Voice voice in voices.Where(v => v.group.call == callId && v.group.role == "Orbital120Incoming"
                && v.game == Current.Game && v.map == map && Owned(v) && admitted.Contains(v.sample) && v.source.isPlaying).ToArray())
            {
                foreach (Owned120Input input in voice.owned120Inputs.Where(i => i.call == callId && i.shell == shell
                    && i.projectile == projectile && i.generation == voice.generation && i.stopFirst < 0))
                {
                    SampleOneShot sample = voice.sample; AudioSource source = voice.source; AudioClip clip = voice.clip;
                    int last = input.offset + input.pcm.Length;
                    int first = Math.Min(last, Math.Max(input.offset, source.PlaybackFrame() + WriteLeadSamples()));
                    int end = Math.Min(last, first + Orbital120Audio.StopFadeSamples);
                    input.stopFirst = first; input.stopEnd = end;
                    if (end <= first) { Observe120Stop("120_stop_input_already_consumed", voice, input); continue; }
                    float[] write = Orbital120InputStopMath.RemoveContribution(voice.mixed, input.pcm, input.offset, input.gain, first, end);
                    if (!Owned(voice) || voice.game != Current.Game || voice.map != Find.CurrentMap
                        || voice.sample != sample || voice.source != source || voice.clip != clip
                        || !manager.PlayingOneShots.Contains(sample) || source.clip != clip)
                    { Observe120Stop("120_stop_identity_changed", voice, input); continue; }
                    if (!clip.SetData(write, first)) throw new InvalidOperationException("Cannot write owned120 per-input native stop.");
                    Observe120Stop("120_stop_input_written", voice, input);
                }
            }
        }
        static void Observe120Stop(string stage, Voice voice, Owned120Input input)
        {
            if (!SDArgs.Native || evidence.Count >= EvidenceLimit) return;
            evidence.Add(new Observation { stage = stage, call = input.call, role = "Orbital120Incoming", shell = input.shell,
                projectile = input.projectile, inputOffset = input.offset, inputSamples = input.pcm.Length,
                inputStopFirst = input.stopFirst, inputStopEnd = input.stopEnd, generation = input.generation,
                source = voice.source == null ? -1 : voice.source.GetInstanceID(), clip = voice.clip?.name,
                sample = voice.source == null ? voice.lastCursor : voice.source.PlaybackFrame(), tick = SDService.Tick,
                inputs = voice.group.inputs, lastInputEnd = voice.lastInputEnd });
        }
        // Current native event stops only contact BODY with50ms linear fade.
        // The separately delayed tail, aircraft cues and impact retain full PCM.
        internal static void StopEagle500ContactBody(int callId, Map map)
        {
            if (callId <= 0 || map == null) return;
            Voice[] targets = voices.Where(v => v.game == Current.Game && v.map == map && v.group.call == callId
                && v.group.role == "Eagle500Contact" && Owned(v) && v.source.isPlaying).ToArray();
            if (targets.Length == 0)
            {
                if (SDArgs.Native && evidence.Count < EvidenceLimit) evidence.Add(new Observation { stage = "native_stop_no_live_body",
                    call = callId, role = "Eagle500Contact", tick = SDService.Tick });
                return;
            }
            foreach (Voice voice in targets)
            {
                if (voice.eagle500StopEnd >= 0) continue;
                int first = Math.Min(voice.lastInputEnd, voice.source.PlaybackFrame() + WriteLeadSamples());
                int end = Math.Min(voice.lastInputEnd, first + SampleRate / 20);
                if (end <= first)
                { Observe(voice.source.PlaybackFrame() >= voice.lastInputEnd ? "native_stop_body_already_at_eof" : "native_stop_body_end_within_dsp_lead", voice); continue; }
                float[] write = new float[voice.lastInputEnd - first];
                for (int i = 0; i < write.Length; i++)
                {
                    float value = voice.mixed[first + i], absolute = Mathf.Abs(value);
                    if (absolute > .9f) value = (value < 0 ? -1f : 1f) * (.9f + .099f * (float)Math.Tanh((absolute - .9f) / .099f));
                    float gain = i >= end - first ? 0f : 1f - i / (float)Math.Max(1, end - first - 1);
                    write[i] = value * gain;
                }
                if (!voice.clip.SetData(write, first)) throw new InvalidOperationException("Cannot write owned500kg native contact-stop envelope.");
                voice.eagle500StopFirst = first; voice.eagle500StopEnd = end; voice.group.sealedInputs = true;
                Observe("native_stop_requested", voice);
            }
        }
        public static void Prune(IEnumerable<CallRecord> calls)
        {
            HashSet<int> ids = new HashSet<int>(calls.Select(c => c.id));
            foreach (long key in groups.Where(p => p.Value.voices.Count == 0 && !ids.Contains(p.Value.call)).Select(p => p.Key).ToArray()) groups.Remove(key);
        }
        public static void Reset()
        {
            foreach (Voice voice in voices.ToArray()) Retire(voice, "reset", true);
            groups.Clear(); sourcePcm.Clear(); evidence.Clear(); context = null; lastFrame = -1; OrbitalBarrageAudio.Reset(); Orbital120Audio.Reset();
            EagleAirstrikeFlybyClock.Reset(); EagleAirstrikeAudio.Reset(); Eagle500Audio.Reset();
        }
        static void Observe(string stage, Voice voice, int shell = -1, int projectile = -1, string variant = null, int inputSamples = 0, int offset = 0, string reason = null)
        {
            if (!SDArgs.Native || evidence.Count >= EvidenceLimit) return;
            evidence.Add(new Observation { stage = stage, call = voice.group.call, role = voice.group.role,
                shell = shell, projectile = projectile, source = voice.source == null ? -1 : voice.source.GetInstanceID(), clip = voice.clip?.name,
                variant = variant, tick = SDService.Tick, sample = voice.source == null ? voice.lastCursor : voice.source.PlaybackFrame(),
                inputs = voice.group.inputs, inputSamples = inputSamples, inputOffset = offset, lastInputEnd = voice.lastInputEnd,
                rawPeak = voice.rawPeak, generation = voice.generation, reason = reason });
        }
    }
    [HarmonyPatch(typeof(SampleOneShot), nameof(SampleOneShot.TryMakeAndPlay))]
    internal static class VanillaBarrageNativeAdmission
    {
        public static bool Prefix(SubSoundDef __0, ref AudioClip __1, ref SampleOneShot __result, out VanillaBarrageAudio.AdmissionState __state)
            => VanillaBarrageAudio.BeforeAdmission(__0, ref __1, ref __result, out __state);
        public static void Postfix(VanillaBarrageAudio.AdmissionState __state, SampleOneShot __result)
            => VanillaBarrageAudio.AfterAdmission(__state, __result);
        public static Exception Finalizer(Exception __exception, VanillaBarrageAudio.AdmissionState __state, SampleOneShot __result)
            => VanillaBarrageAudio.AdmissionFailed(__exception, __state, __result);
    }
    [HarmonyPatch(typeof(SampleOneShotManager), nameof(SampleOneShotManager.SampleOneShotManagerUpdate))]
    internal static class VanillaBarrageNativeSweep { public static void Postfix() => VanillaBarrageAudio.Tick(); }

    public static class OrbitalBarrageAudio
    {
        public const string IncomingDef = "SD_Orbital380Incoming", ImpactDef = "SD_Orbital380Impact";
        public const float InputGain = 1f, IncomingPlaybackGain = .15f, ImpactPlaybackGain = .5f;
        public sealed class Observation
        {
            public int call, shell, tick, pcmFrames;
            public string stage, variant, pcmSha256;
            public Vector3 source, target;
            public int[] media, leadSamples, sourceFrames;
            public string[] families, sourcePcmSha256;
            public float pcmPeak;
        }
        static readonly Dictionary<int, HashSet<int>> issued = new Dictionary<int, HashSet<int>>();
        static readonly List<Observation> evidence = new List<Observation>();
        static Game owner;
        public static IReadOnlyList<Observation> Events => evidence;
        public static void Incoming(CallRecord call, int shell, Map map, Vector3 source, Vector3 target)
        {
            if (OrbitalBarrageProfiles.LightBattery(call?.kind)) { Orbital120Audio.Fire(call, shell, map); return; }
            if (Current.Game == null || call == null || call.kind != StratagemKind.Barrage380 && call.kind != StratagemKind.BarrageWalking
                || shell < 0 || shell >= OrbitalBarrages.PlannedShotCount(call) || map == null) return;
            if (owner != Current.Game) { Reset(); owner = Current.Game; }
            if (issued.Count >= 128)
                foreach (int id in issued.Keys.Where(id => {
                    CallRecord previous = SDService.Registry?.GetCall(id);
                    return previous == null || previous.phase == CallPhase.Complete || previous.phase == CallPhase.Cancelled;
                }).ToArray()) issued.Remove(id);
            if (!issued.TryGetValue(call.id, out HashSet<int> shells)) issued[call.id] = shells = new HashSet<int>();
            if (!shells.Add(shell)) return;
            if (map != Find.CurrentMap || Find.TickManager?.Paused == true || !target.ToIntVec3().InBounds(map)) return;
            int advance = call.barrage?.version >= 3 ? Orbital380IncomingPool.PresentationAdvanceSamples
                : call.barrage?.version >= 2 ? Orbital380IncomingPool.LegacyV2PresentationAdvanceSamples : 0;
            Orbital380IncomingPool.Cue cue = Orbital380IncomingPool.Compose(call.id, shell, source, target, advance);
            if (SDArgs.Native && evidence.Count < 2048) evidence.Add(cue.observation);
            bool walking = call.kind == StratagemKind.BarrageWalking;
            using (VanillaBarrageAudio.EnterIncoming(call.id, map, shell, cue.pcm, cue.observation.variant, walking))
                Effects.PlayOrbitalCue(walking ? "SD_OrbitalWalkingIncoming" : IncomingDef, call, map);
        }
        public static void Reset() { issued.Clear(); evidence.Clear(); owner = null; }
    }
}
