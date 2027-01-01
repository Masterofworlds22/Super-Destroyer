using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // Impact inputs overlap in an owned resident clip.
    // Native SoundStarter still selects grains, admits the first source, and
    // applies the ordinary map, volume and spatial policies. Subsequent actual
    // CE contacts reuse that sample instead of consuming hundreds of sources.
    public static class StratagemImpactAudio
    {
        public const int SampleRate = 48000, CapacitySeconds = 48, MaxVoices = 16, MaxVoicesPerCall = 2;
        public const int TerminalReserveSamples = SampleRate;
        public const float InputGain = .25f;
        public const float GatlingPostSalvoSeconds = 2.5f, GatlingFinalBangHoldSeconds = .25f;
        public const float EagleInputGain = 1f;
        public const float AutocannonInputGain = 1f;
        const int EvidenceLimit = 8192, GroupLimit = 64, InputLimit = 180;
        internal sealed class Group
        {
            public int call, key, generation, inputs, safetySamples;
            public bool sealedInputs;
            public float rawPeak;
            public string role;
            public readonly Dictionary<string, int> variants = new Dictionary<string, int>();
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
            public int lastInputEnd, lastCursor, inputs, lastEvidenceFrame = -1, safetySamples;
            public float rawPeak, outputPeak, lastEvidenceAt = -1f;
            public bool retired;
            internal int generation;
            internal readonly List<Owned120Input> owned120Inputs = new List<Owned120Input>();
            internal int postSalvoFirst = -1, postSalvoEnd = -1;
            internal int eagle500StopFirst = -1, eagle500StopEnd = -1;
            public Input pending;
            internal EagleAirstrikeFlybyClock.State flyby;
        }
        internal sealed class Input
        {
            public string variant;
            public int samples, offset;
            public int shell = -1, projectile = -1;
        }
        internal sealed class Owned120Input
        {
            public int call, shell, projectile, generation, offset;
            public float[] pcm;
            public float gain;
            public int stopFirst = -1, stopEnd = -1;
        }
        sealed class Context
        {
            public int call, key;
            public string role;
            public Map map;
            public float[] completePcm;
            public string variant;
            public int shell = -1, projectile = -1;
        }
        internal sealed class Incoming
        {
            public int call;
            public Game game;
            public Map map;
            public AudioClip clip;
            public SampleOneShot sample;
            public AudioSource source;
            public int start, end, lastTick, seek, recordingSamples, lastEvidenceFrame = -1;
            public bool ownsClip;
            public float lastEvidenceAt = -1f;
        }
        public sealed class Observation
        {
            public string stage { get; set; }
            public int call { get; set; }
            public string role { get; set; }
            public int source { get; set; }
            public string clip { get; set; }
            public string variant { get; set; }
            public int sampleRate { get; set; } = SampleRate;
            public int inputSamples { get; set; }
            public int inputOffsetSample { get; set; }
            public float inputSeconds { get; set; }
            public float clipSeconds { get; set; }
            public int tick { get; set; }
            public int frame { get; set; }
            public float realtime { get; set; }
            public int timeSamples { get; set; }
            public int postSalvoFirstSample { get; set; } = -1;
            public int postSalvoEndSample { get; set; } = -1;
            public int eagle500StopFirstSample { get; set; } = -1;
            public int eagle500StopEndSample { get; set; } = -1;
            public int lastInputEndSample { get; set; }
            public float mixedPeak { get; set; }
            public float outputPeak { get; set; }
            public int safetySamples { get; set; }
            public int inputs { get; set; }
            public bool playing { get; set; }
            public string endReason { get; set; }
            public int shell { get; set; } = -1;
            public int projectile { get; set; } = -1;
            public int inputStopFirstSample { get; set; } = -1;
            public int inputStopEndSample { get; set; } = -1;
            public int faultSourcesStopped { get; set; }
            public int faultForeignSources { get; set; }
            public bool faultClipDestroyed { get; set; }
        }
        public sealed class AdmissionState
        {
            internal Voice voice;
            internal Incoming incoming;
            internal EagleImpactAudio.Admission eagle;
            internal GatlingMuzzleAudio.Admission muzzle;
            internal bool protectedBarrage, faultedBarrage;
            internal Game protectedGame;
            internal Map protectedMap;
            internal Voice faultVoice;
            internal AdmissionState previousBarrage;
            internal List<AudioSource> factorySources;
            internal SampleOneShot factorySample;
            internal int faultSourcesStopped, faultForeignSources;
            internal bool faultClipDestroyed;
        }
        sealed class ImpactScope : IDisposable
        {
            readonly Context previous;
            public ImpactScope(Context previous) { this.previous = previous; }
            public void Dispose() { context = previous; }
        }
        static readonly Dictionary<int, Group> groups = new Dictionary<int, Group>();
        static readonly List<Voice> voices = new List<Voice>();
        static readonly Dictionary<AudioClip, float[]> sourcePcm = new Dictionary<AudioClip, float[]>();
        static readonly Dictionary<int, Incoming> incoming = new Dictionary<int, Incoming>();
        static readonly Dictionary<int, int> incomingAttempts = new Dictionary<int, int>();
        static readonly List<Observation> evidence = new List<Observation>();
        static readonly float[] output = new float[256];
        static readonly System.Reflection.FieldInfo NativeSamples = AccessTools.Field(typeof(SampleOneShotManager), "samples");
        [ThreadStatic] static Context context;
        [ThreadStatic] static Incoming incomingAdmission;
        [ThreadStatic] static AdmissionState activeBarrageFactory;
        public static int ActiveCount => voices.Count;
        public static bool IncomingPlaying(int callId) => incoming.TryGetValue(callId, out Incoming item)
            && item.source != null && item.sample?.source == item.source && item.source.clip == item.clip && item.source.isPlaying;
        public static IReadOnlyList<Observation> Events => evidence;
        public static object SourceSnapshot() => new {
            impactSources = voices.Select(v => new { call = v.group.call, role = v.group.role,
                source = v.source == null ? -1 : v.source.GetInstanceID(), clip = v.clip?.name,
                timeSamples = v.source == null ? v.lastCursor : v.source.PlaybackFrame(),
                lastInputEndSample = v.lastInputEnd, inputs = v.inputs, rawMixedPeak = v.rawPeak,
                safetySamples = v.safetySamples, owned = Owned(v), playing = v.source != null && v.source.isPlaying }).ToArray(),
            owned120Inputs = voices.Where(v => v.group.role == "Orbital120Incoming").SelectMany(v => v.owned120Inputs.Select(i => new {
                call = i.call, shell = i.shell, projectile = i.projectile, generation = i.generation,
                offsetSample = i.offset, samples = i.pcm.Length, stopFirstSample = i.stopFirst, stopEndSample = i.stopEnd,
                owned = Owned(v) && v.generation == i.generation, clip = v.clip?.name })).ToArray(),
            incomingSources = incoming.Values.Select(v => new { call = v.call,
                source = v.source == null ? -1 : v.source.GetInstanceID(), clip = v.clip?.name,
                start = v.start, end = v.end, initialSeekSamples = v.seek,
                recordingSeconds = v.recordingSamples / (float)SampleRate,
                timeSamples = v.source == null ? 0 : v.source.PlaybackFrame() }).ToArray()
        };
        public static object Snapshot() => new {
            sampleRate = SampleRate, capacitySeconds = CapacitySeconds, inputGain = InputGain,
            eagleInputGain = EagleInputGain, eaglePolicy = "four recorded native-event branches per actual contact with3/2/3/4 admission limits",
            eagleBranches = EagleImpactAudio.Snapshot(),
            gatlingMuzzle = GatlingMuzzleAudio.Snapshot(),
            airstrike = EagleAirstrikeAudio.Snapshot(),
            eagle500 = Eagle500Audio.Snapshot(),
            orbital120 = Orbital120Audio.Snapshot(),
            eagle500ContactStop = new { nativeEvent = 679241348, nativeAction = 216804396,
                nativeTargetContainer = 963510495, bodyRole = "Eagle500Contact", untouchedTailRole = "Eagle500ContactTail",
                linearFadeSamples = SampleRate / 20, policy = "50ms linear transient-PCM fade after bounded native DSP write lead; only exact owned contact body; complete WAV assets retained" },
            gatlingPostSalvoSeconds = GatlingPostSalvoSeconds, gatlingFinalBangHoldSeconds = GatlingFinalBangHoldSeconds,
            terminalReserveSamples = TerminalReserveSamples,
            safety = "linear through absolute0.9; tanh knee approaches0.999 above0.9; no temporal crop",
            maxVoices = MaxVoices, maxVoicesPerCall = MaxVoicesPerCall, activeCount = voices.Count,
            incomingCount = incoming.Count,
            calls = groups.Values.Select(g => new { call = g.call, role = g.role, inputs = g.inputs,
                variants = g.variants, generations = g.generation, activeVoices = g.voices.Count,
                rawMixedPeak = g.rawPeak, safetySamples = g.safetySamples }).ToArray(),
            sources = SourceSnapshot(),
            orbital380Diagnostics = Orbital380AudioDiagnostics.Snapshot(),
            events = NativeRun.Active ? evidence.ToArray() : Array.Empty<Observation>()
        };

        public static IDisposable EnterImpact(CombatExtended.ProjectileCE projectile)
        {
            Context previous = context;
            SDProjectileVisual visual = (projectile as ISDOrbitalVisual)?.Visual;
            string name = projectile?.def?.defName;
            string role = name == "SD_GatlingRound" ? "GatlingImpact"
                : name == "SD_StrafeRound" ? "EagleImpact"
                : name == "SD_AirstrikeBomb" || name == MapComponent_SDNapalm.Bomb ? "AirstrikeImpact"
                : name == "SD_Eagle500Bomb" ? "Eagle500Impact"
                : name == "SD_120Shell" || name == OrbitalBarrageProfiles.NapalmShell ? "Orbital120Impact"
                : name == "SD_WalkingShell" ? "OrbitalWalkingImpact"
                : name == "SD_380Shell" ? "Orbital380Impact" : null;
            context = visual != null && visual.callId > 0 && projectile.Map != null && role != null
                ? new Context { call = visual.callId, map = projectile.Map, role = role } : null;
            if (context != null && projectile is SDAirstrikeBomb bomb)
            {
                context.shell = bomb.shotIndex;
                context.projectile = bomb.thingIDNumber;
            }
            else if (context != null && name == OrbitalBarrageProfiles.NapalmShell && projectile is SD380Shell shell)
            {
                context.shell = shell.shotIndex;
                context.projectile = shell.thingIDNumber;
            }
            return new ImpactScope(previous);
        }

        // New Airstrike cues own distinct keys from impact/380/sentry groups.
        internal static IDisposable EnterAirstrikeCue(int callId, Map map, string role)
        {
            Context previous = context;
            if (role != "AirstrikeIncoming" && role != "AirstrikeFlyby")
                throw new InvalidOperationException("Unknown finite Airstrike cue role.");
            context = callId > 0 && map != null
                ? new Context { call = callId, key = unchecked(int.MinValue + callId * 2 + (role == "AirstrikeFlyby" ? 1 : 0)),
                    map = map, role = role } : null;
            return new ImpactScope(previous);
        }

        // Each 500kg cue has a separate key from its pressure-impact voice.
        internal static IDisposable EnterEagle500Cue(int callId, Map map, string role)
        {
            Context previous = context;
            int index = role == "Eagle500Incoming" ? 0 : role == "Eagle500Flyby" ? 1 : role == "Eagle500Contact" ? 2 : -1;
            if (index < 0) throw new InvalidOperationException("Unknown finite Eagle500 cue role.");
            context = callId > 0 && map != null
                ? new Context { call = callId, key = unchecked(int.MinValue / 8 + callId * 4 + index), map = map, role = role }
                : null;
            return new ImpactScope(previous);
        }

        // Independent transient key: incoming never appends into its impact voice.
        public static IDisposable EnterOrbital380Incoming(int callId, Map map)
            => EnterOrbital380Incoming(callId, map, null, null);

        // The three incoming families are composed on one sample origin before
        // admission. Native SoundStarter still applies the SoundDef's volume,
        // map and positional policy. Only complete finite PCM is copied into
        // the owned voice; there is no generated AudioClip/cache to retain.
        internal static IDisposable EnterOrbital380Incoming(int callId, Map map, float[] completePcm, string variant)
        {
            Context previous = context;
            context = callId > 0 && map != null
                ? new Context { call = callId, key = unchecked(int.MinValue / 2 + callId), map = map, role = "Orbital380Incoming",
                    completePcm = completePcm, variant = variant }
                : null;
            return new ImpactScope(previous);
        }

        // New barrage roles have their own native SoundDefs and call groups.
        // Only the finite qualified incoming composer may supply complete PCM.
        internal static IDisposable EnterNewBarrageIncoming(int callId, Map map, string role, float[] completePcm, string variant)
        {
            if (role != "Orbital120Incoming" && role != "OrbitalWalkingIncoming")
                throw new InvalidOperationException("Unknown new barrage incoming role.");
            Context previous = context;
            context = callId > 0 && map != null
                ? new Context { call = callId, key = unchecked(int.MinValue / 2 + callId), map = map, role = role,
                    completePcm = completePcm, variant = variant } : null;
            return new ImpactScope(previous);
        }

        static bool NewBarrageRole(string role) => role == "Orbital120Incoming" || role == "Orbital120Impact"
            || role == "Orbital120Fire"
            || role == "OrbitalWalkingIncoming" || role == "OrbitalWalkingImpact";

        internal static IDisposable EnterOrbital120Cue(int callId, Map map, string role, int shell, int projectile)
        {
            if ((role != "Orbital120Fire" && role != "Orbital120Incoming") || shell < 0 || projectile <= 0)
                throw new InvalidOperationException("Unknown finite120 cue identity.");
            Context previous = context;
            context = callId > 0 && map != null ? new Context {
                call = callId, key = role == "Orbital120Fire" ? unchecked(int.MinValue / 4 + callId)
                    : unchecked(int.MinValue / 2 + callId),
                role = role, map = map, shell = shell, projectile = projectile } : null;
            return new ImpactScope(previous);
        }

        // Only actual emitted AC shells enter this scope. A negative Thing ID
        // keeps each sentry independent from positive orbital/Eagle call keys.
        public static IDisposable EnterSentryShot(Building_SDSentry sentry)
        {
            Context previous = context;
            context = sentry?.kind == StratagemKind.SentryAutocannon && sentry.Spawned && sentry.callId > 0
                ? new Context { call = sentry.callId, key = -sentry.thingIDNumber, map = sentry.Map, role = "SentryAutocannonShot" }
                : null;
            return new ImpactScope(previous);
        }
        public static void SealSentryShots(Building_SDSentry sentry)
        {
            if (sentry == null || sentry.kind != StratagemKind.SentryAutocannon) return;
            int key = -sentry.thingIDNumber;
            if (!groups.TryGetValue(key, out Group group)) return;
            // Retraction/despawn forbids future posts; existing complete shot
            // tails drain normally instead of being chopped at turret removal.
            group.sealedInputs = true;
            if (group.voices.Count == 0) groups.Remove(key);
        }

        // A ref-clip override occurs BEFORE native source allocation and Play.
        // Returning the existing sample preserves native grain-history updates.
        internal static bool BeforeAdmission(SubSoundDef definition, ref AudioClip clip,
            ref SampleOneShot result, out AdmissionState state, AdmissionState protectedBarrage = null)
        {
            state = protectedBarrage;
            if (GatlingMuzzleAudio.BeforeAdmission(definition, ref clip, out GatlingMuzzleAudio.Admission muzzle))
            { state = new AdmissionState { muzzle = muzzle }; return true; }
            if (incomingAdmission != null && definition?.parentDef?.defName == "SD_GatlingIncomingEvent")
            {
                Incoming flight = incomingAdmission;
                float[] recording = clip == null ? null : Pcm(clip);
                if (recording == null) { result = null; return false; }
                // Native one-shot lifetime is source.isPlaying, not age. Under
                // load a20s source can reachEOF before the next clock correction
                // and be removed by native Update. An owned silent guard region
                // prevents that race without looping/replaying the event head.
                // Only the approved20s recording is ever selected by the clock.
                AudioClip holder = OwnedMixClip.Mono(clip.name, SampleRate * CapacitySeconds, SampleRate);
                if (!holder.SetData(recording, 0)) { UnityEngine.Object.Destroy(holder); throw new InvalidOperationException("Cannot write owned incoming clock holder."); }
                flight.clip = holder; flight.ownsClip = true; flight.recordingSamples = recording.Length;
                clip = holder;
                state = new AdmissionState { incoming = flight };
                return true;
            }
            Context hit = context;
            if (hit == null || definition?.parentDef?.defName != "SD_" + hit.role) return true;
            if (Current.Game == null || hit.map != Find.CurrentMap || clip == null) { result = null; return false; }
            // The native contact event has an independently owned delayed layer.
            // Its body-only stop must never fade this full source tail with it.
            if (hit.role == "Eagle500Contact" && clip.name == "Eagle500ContactTail01")
                hit = new Context { call = hit.call, map = hit.map, role = "Eagle500ContactTail",
                    key = unchecked(int.MinValue / 8 + hit.call * 4 + 3) };
            if (hit.role == "EagleImpact")
            {
                bool proceed = EagleImpactAudio.BeforeAdmission(hit.call, hit.map, ref clip, ref result, out EagleImpactAudio.Admission eagle);
                if (eagle != null) state = new AdmissionState { eagle = eagle };
                return proceed;
            }
            // A native eviction/Stop can occur between the regular sweep and a
            // CE contact. Never return that dead sample or let it consume a slot.
            HashSet<SampleOneShot> playing = new HashSet<SampleOneShot>(Find.SoundRoot.oneShotManager.PlayingOneShots);
            foreach (Voice stale in voices.Where(v => !Owned(v) || !v.source.isPlaying || !playing.Contains(v.sample)
                || v.game != Current.Game || v.map != Find.CurrentMap).ToArray())
                Retire(stale, "stale_before_contact", false);
            int groupKey = hit.key != 0 ? hit.key : hit.call;
            if (!groups.TryGetValue(groupKey, out Group group))
            {
                if (groups.Count >= GroupLimit)
                {
                    int[] remove = groups.Where(pair => pair.Value.voices.Count == 0).Select(pair => pair.Key).Take(GroupLimit / 2).ToArray();
                    foreach (int id in remove) groups.Remove(id);
                }
                if (groups.Count >= GroupLimit) { result = null; return false; }
                groups[groupKey] = group = new Group { call = hit.call, key = groupKey, role = hit.role };
            }
            if (group.role != hit.role) throw new InvalidOperationException("Owned effect audio group role collision.");
            if (group.sealedInputs) { result = null; return false; }
            if (hit.role == "Orbital120Incoming" && (hit.shell < 0 || hit.projectile <= 0
                || group.voices.Any(v => v.owned120Inputs.Any(i => i.shell == hit.shell && i.projectile == hit.projectile))))
            { result = null; return false; }
            int limit = hit.role == "AirstrikeImpact" ? EagleAirstrikeAudio.ImpactInputLimit
                : hit.role == "Eagle500Impact" ? Eagle500Audio.ImpactInputLimit
                : hit.role == "GatlingImpact" || hit.role == "SentryAutocannonShot"
                || hit.role == "Orbital380Impact" || hit.role == "Orbital380Incoming" || NewBarrageRole(hit.role) ? InputLimit : 1;
            if (group.inputs >= limit) { result = null; return false; }
            AudioClip selectedClip = AirstrikeImpactMix.Select(hit.call, hit.shell, hit.role, clip, out int take);
            float[] input = hit.completePcm ?? Pcm(selectedClip);
            if (take >= 0) input = AirstrikeImpactMix.Prepare(take, input, group.inputs);
            if (input == null) { result = null; return false; }
            if (hit.completePcm != null && ((hit.role != "Orbital380Incoming" && hit.role != "Orbital120Incoming" && hit.role != "OrbitalWalkingIncoming") || input.Length <= 0 || input.Length > SampleRate * 20))
                throw new InvalidOperationException("Owned incoming PCM is outside the finite source contract.");
            string variant = hit.variant ?? selectedClip.name;
            Voice target = group.voices.LastOrDefault(v => Owned(v) && v.source.isPlaying && playing.Contains(v.sample));
            int offset = target == null ? 0 : target.source.PlaybackFrame() + WriteLeadSamples();
            // Keep a full second of silent guard after the final complete input
            // so the native cursor cannot wrap atEOF before tail_complete is
            // observed. Rollover retains the former voice's complete tail.
            if (target != null && offset + input.Length > target.mixed.Length - TerminalReserveSamples) target = null;
            if (target != null)
            {
                if (protectedBarrage != null) protectedBarrage.faultVoice = target;
                Append(target, input, variant, offset, hit);
                Observe("input", target, new Input { variant = variant, samples = input.Length, offset = offset,
                    shell = hit.shell, projectile = hit.projectile });
                // Native IL: TryAddPlayingOneShot occurs INSIDE the skipped
                // factory (TryMakeAndPlay IL_02c7), never in its caller.
                // SubSoundDef.TryPlay only notifies slot/grain history after
                // the returned nonnull sample (IL_00ca/00d1). No double insert.
                result = target.sample;
                return false;
            }
            if (voices.Count >= MaxVoices || group.voices.Count >= MaxVoicesPerCall)
            {
                Observe("capacity_denied", null, new Input { variant = variant, samples = input.Length }, group);
                result = null; return false;
            }
            target = new Voice { group = group, game = Current.Game, map = hit.map,
                mixed = new float[SampleRate * CapacitySeconds], generation = ++group.generation };
            if (protectedBarrage != null) { protectedBarrage.faultVoice = target; protectedBarrage.voice = target; }
            target.clip = OwnedMixClip.Mono(hit.role + "Mix_" + hit.call + "_" + target.generation,
                target.mixed.Length, SampleRate);
            target.pending = new Input { variant = variant, samples = input.Length, shell = hit.shell, projectile = hit.projectile };
            Append(target, input, variant, 0, hit);
            voices.Add(target); group.voices.Add(target);
            clip = target.clip;
            state = protectedBarrage ?? new AdmissionState { voice = target };
            return true;
        }

        internal static bool ProtectedBeforeAdmission(SubSoundDef definition, ref AudioClip clip,
            ref SampleOneShot result, out AdmissionState state)
        {
            Context hit = context;
            if (hit == null || !NewBarrageRole(hit.role) || definition?.parentDef?.defName != "SD_" + hit.role)
                return BeforeAdmission(definition, ref clip, ref result, out state);
            // Publish the guard before PCM reads, creation, appends or the
            // original native factory can fail. Only the five new barrage roles enter this scope.
            state = new AdmissionState { protectedBarrage = true, protectedGame = Current.Game, protectedMap = hit.map,
                previousBarrage = activeBarrageFactory, factorySources = new List<AudioSource>(2) };
            activeBarrageFactory = state;
            try
            {
                AdmissionState selected;
                return BeforeAdmission(definition, ref clip, ref result, out selected, state);
            }
            catch (Exception error)
            {
                RejectNewBarrageAdmission(state, result, error, "prefix");
                result = null; return false;
            }
        }
        internal static void ProtectedAfterAdmission(AdmissionState state, ref SampleOneShot sample)
        {
            if (state?.protectedBarrage != true) { AfterAdmission(state, sample); return; }
            if (state.faultedBarrage) { sample = null; return; }
            try { AfterAdmission(state, sample); }
            catch (Exception error) { RejectNewBarrageAdmission(state, sample, error, "postfix"); sample = null; }
        }
        internal static Exception ProtectedAdmissionFinalizer(Exception error, AdmissionState state, ref SampleOneShot sample)
        {
            if (state?.protectedBarrage != true) return error;
            try
            {
                if (error != null) { RejectNewBarrageAdmission(state, sample, error, "native_factory"); sample = null; }
                else if (state.faultedBarrage) sample = null;
                return null;
            }
            finally
            {
                if (ReferenceEquals(activeBarrageFactory, state)) activeBarrageFactory = state.previousBarrage;
            }
        }
        internal static void CaptureNewBarrageFactorySource(AudioSource source)
        {
            AdmissionState state = activeBarrageFactory;
            if (state?.protectedBarrage != true || state.faultedBarrage || state.faultVoice == null || source == null) return;
            // Passive source-return evidence only. A legacy/reentrant checkout
            // is never mutated unless its current clip is this exact frame's
            // unique generated new-barrage clip. Native32/16 source caps stay untouched.
            if (state.factorySources.Count < 48 && !state.factorySources.Any(item => ReferenceEquals(item, source)))
                state.factorySources.Add(source);
        }
        internal static void CaptureNewBarrageFactorySample(SampleOneShot sample, SubSoundDef definition)
        {
            AdmissionState state = activeBarrageFactory;
            if (state?.protectedBarrage != true || state.faultedBarrage || state.faultVoice == null || sample == null
                || definition?.parentDef?.defName != "SD_" + state.faultVoice.group.role) return;
            // Native construction precedes source checkout and unique clip
            // assignment. Preserve exact sample identity even when the factory
            // throws afterPlay but before registration/return.
            if (state.factorySample == null) state.factorySample = sample;
        }
        static void RejectNewBarrageAdmission(AdmissionState state, SampleOneShot returned, Exception error, string stage)
        {
            if (state == null || !state.protectedBarrage) return;
            bool first = !state.faultedBarrage;
            state.faultedBarrage = true;
            Exception cleanupFailure = null;
            try { CleanupNewBarrageAdmission(state, returned); }
            catch (Exception failure) { cleanupFailure = failure; }
            if (first) try
            {
                Voice voice = state.faultVoice ?? state.voice;
                if (NativeRun.Active && evidence.Count < EvidenceLimit) evidence.Add(new Observation {
                    stage = "new_barrage_audio_fault_" + stage, call = voice?.group?.call ?? -1, role = voice?.group?.role,
                    clip = voice?.clip?.name, tick = SDService.Tick, frame = Time.frameCount, realtime = Time.realtimeSinceStartup,
                    faultSourcesStopped = state.faultSourcesStopped, faultForeignSources = state.faultForeignSources,
                    faultClipDestroyed = state.faultClipDestroyed, endReason = cleanupFailure?.GetType().FullName ?? error.GetType().FullName });
            } catch { }
            // Neither logging nor cleanup is allowed to rethrow into CE's
            // explosion sound call, Impact or projectile destruction.
            if (first) try { Log.Error("[SuperDestroyer] New barrage audio " + stage + " denied; native effect continues: " + error
                + (cleanupFailure == null ? "" : " | owned cleanup failed: " + cleanupFailure)); } catch { }
        }
        static void CleanupNewBarrageAdmission(AdmissionState state, SampleOneShot returned)
        {
            Voice voice = state.faultVoice ?? state.voice;
            if (voice == null || voice.retired || !NewBarrageRole(voice.group?.role)) return;
            AudioClip clip = voice.clip;
            bool sameContext = state.protectedGame == Current.Game && voice.game == Current.Game
                && state.protectedMap == Find.CurrentMap && voice.map == Find.CurrentMap;
            bool foreignClipUse = false;
            bool cleanupComplete = false;
            try
            {
                var manager = Find.SoundRoot?.oneShotManager;
                var native = manager == null ? null : NativeSamples.GetValue(manager) as List<SampleOneShot>;
                var candidates = new List<AudioSource>(state.factorySources);
                if (voice.source != null && !candidates.Any(item => ReferenceEquals(item, voice.source))) candidates.Add(voice.source);
                if (state.factorySample?.source != null && !candidates.Any(item => ReferenceEquals(item, state.factorySample.source)))
                    candidates.Add(state.factorySample.source);
                if (sameContext && clip != null)
                foreach (AudioSource source in candidates)
                {
                    if (source == null || source.clip != clip) continue;
                    var registered = native?.Where(item => item?.source == source).ToArray() ?? Array.Empty<SampleOneShot>();
                    SampleOneShot owned = null;
                    if (voice.sample != null && voice.source == source && voice.sample.source == source) owned = voice.sample;
                    else if (state.factorySample?.source == source) owned = state.factorySample;
                    if (registered.Any(item => !ReferenceEquals(item, owned)))
                    { foreignClipUse = true; state.faultForeignSources++; continue; }
                    if (owned == null)
                    { foreignClipUse = true; state.faultForeignSources++; continue; }
                    // Revalidate exact source/clip and sample identity before
                    // each mutation. An unregistered failed factory is allowed
                    // only with its exact captured sample and unique clip.
                    if (source.clip != clip || (owned != null && owned.source != source)) continue;
                    source.Stop();
                    state.faultSourcesStopped++;
                    if (owned != null && native != null && owned.source == source && source.clip == clip && native.Remove(owned))
                        try { owned.SampleCleanup(); } catch { }
                    if (source.clip == clip && (owned == null || owned.source == source)) source.clip = null;
                }
                cleanupComplete = true;
            }
            finally
            {
                voice.retired = true; voices.Remove(voice); voice.group.voices.Remove(voice);
                voice.mixed = null; voice.writes.Clear(); voice.owned120Inputs.Clear();
                // A failed Unity cleanup does not authorize destroying a clip
                // before all potential foreign owners have been inspected.
                if (cleanupComplete && sameContext && clip != null && !foreignClipUse)
                { UnityEngine.Object.Destroy(clip); state.faultClipDestroyed = true; }
            }
        }

        internal static void AfterAdmission(AdmissionState state, SampleOneShot sample)
        {
            Orbital380AudioDiagnostics.Admission(sample, voices);
            EagleImpactAudio.AfterAdmission(state?.eagle, sample);
            GatlingMuzzleAudio.AfterAdmission(state?.muzzle, sample);
            // Every native one-shot passes here. A reused pooled source may be
            // assigned the SAME incoming asset, so clip identity alone is not
            // enough to authorize stopping a former owner's source.
            if (sample?.source != null)
            {
                foreach (Voice former in voices.Where(v => v.source == sample.source && v.sample != sample).ToArray())
                    Retire(former, "source_reassigned", false);
                foreach (Incoming former in incoming.Values.Where(v => v.source == sample.source && v.sample != sample).ToArray())
                    DetachIncoming(former, false);
            }
            if (state?.incoming != null)
            {
                Incoming flight = state.incoming;
                if (sample?.source == null) { DetachIncoming(flight, false); return; }
                if (flight.clip == null || sample.source.clip != flight.clip) { DetachIncoming(flight, false); return; }
                flight.sample = sample; flight.source = sample.source;
                if (flight.clip != null)
                    flight.source.SeekFrame(Mathf.Clamp(flight.seek, 0, flight.recordingSamples - 1));
                ObserveIncoming("admitted", flight);
                return;
            }
            Voice voice = state?.voice;
            if (voice == null) return;
            voice.sample = sample; voice.source = sample?.source;
            if (!Owned(voice)) { Retire(voice, "admission_denied", false); return; }
            EagleAirstrikeFlybyClock.Attach(voice);
            Observe("admitted", voice);
            Observe("input", voice, voice.pending); voice.pending = null;
        }

        static int WriteLeadSamples()
        {
            AudioSettings.GetDSPBufferSize(out int size, out int count);
            // Write ahead of the already queued DSP block, never modify a past
            // onset. This adds at most a small explicit output-buffer latency.
            return Mathf.Clamp(size * 2, 256, SampleRate / 10);
        }
        static float[] Pcm(AudioClip clip)
        {
            if (sourcePcm.TryGetValue(clip, out float[] mono)) return mono;
            if (clip.frequency != SampleRate || clip.samples <= 0 || clip.length > 20f || clip.channels < 1 || clip.channels > 2)
            { Log.ErrorOnce("[SuperDestroyer] Impact recording is outside the finite48kHz source contract.", 813073); return null; }
            float[] raw = new float[clip.samples * clip.channels];
            if (!clip.GetData(raw, 0)) { Log.ErrorOnce("[SuperDestroyer] Cannot read approved resident impact PCM.", 813074); return null; }
            mono = new float[clip.samples];
            for (int i = 0; i < mono.Length; i++)
            {
                float sum = 0;
                for (int c = 0; c < clip.channels; c++) sum += raw[i * clip.channels + c];
                mono[i] = sum / clip.channels;
            }
            sourcePcm.Add(clip, mono); return mono;
        }

        internal static float[] ResidentMono(AudioClip clip) => Pcm(clip);
        static void Append(Voice voice, float[] input, string variant, int offset, Context hit)
        {
            if (!voice.writes.TryGetValue(input.Length, out float[] write))
                voice.writes[input.Length] = write = new float[input.Length];
            // These complete recordings contain hundreds of thousands of PCM
            // samples. Keep the hot loop on local arrays/scalars; changing its
            // arithmetic order or reducing the source would change the mix.
            float[] mixed = voice.mixed;
            float inputGain = voice.group.role == "EagleImpact" ? EagleInputGain
                : voice.group.role == "AirstrikeImpact" || voice.group.role == "AirstrikeIncoming" || voice.group.role == "AirstrikeFlyby" ? EagleAirstrikeAudio.InputGain
                : voice.group.role == "Eagle500Impact" || voice.group.role == "Eagle500Incoming" || voice.group.role == "Eagle500Flyby" || voice.group.role == "Eagle500Contact" || voice.group.role == "Eagle500ContactTail" ? Eagle500Audio.InputGain
                : voice.group.role == "SentryAutocannonShot" ? AutocannonInputGain
                : voice.group.role == "Orbital120Fire" || voice.group.role == "Orbital120Incoming" || voice.group.role == "Orbital120Impact" ? Orbital120Audio.InputGain
                : voice.group.role == "Orbital380Impact" || voice.group.role == "Orbital380Incoming" || NewBarrageRole(voice.group.role) ? OrbitalBarrageAudio.InputGain : InputGain;
            if (voice.group.role == "AirstrikeImpact" && voice.group.inputs == 0)
                inputGain = AirstrikeImpactMix.BedGain;
            float rawPeak = voice.rawPeak;
            int addedSafetySamples = 0, inputLength = input.Length;
            bool heavyBomb = voice.group.role == "Eagle500Impact";
            for (int i = 0; i < inputLength; i++)
            {
                float value = mixed[offset + i] + input[i] * (heavyBomb ? EagleBlastMix.Gain(i) : inputGain);
                mixed[offset + i] = value;
                float absolute = value < 0f ? -value : value;
                if (absolute > rawPeak) rawPeak = absolute;
                // A smooth, memoryless safety knee is inactive below0.9. It is
                // not an extra impact body, a per-contact normalization or crop.
                if (absolute > .9f)
                {
                    addedSafetySamples++;
                    value = (value < 0f ? -1f : 1f) * (.9f + .099f * (float)Math.Tanh((absolute - .9f) / .099f));
                }
                write[i] = value;
            }
            voice.rawPeak = rawPeak;
            voice.safetySamples += addedSafetySamples;
            voice.group.safetySamples += addedSafetySamples;
            Orbital380AudioDiagnostics.State diagnosticBefore = Orbital380AudioDiagnostics.BeforeAppend(voice);
            bool written = voice.clip.SetData(write, offset);
            Orbital380AudioDiagnostics.AfterAppend(voice, diagnosticBefore, written);
            if (!written) throw new InvalidOperationException("Cannot write owned impact composite PCM.");
            if (hit.role == "Orbital120Incoming")
            {
                if (voice.owned120Inputs.Count >= InputLimit) throw new InvalidOperationException("Owned120 input-tag limit exceeded.");
                voice.owned120Inputs.Add(new Owned120Input { call = hit.call, shell = hit.shell, projectile = hit.projectile,
                    generation = voice.generation, pcm = input, offset = offset, gain = inputGain });
            }
            voice.lastInputEnd = Math.Max(voice.lastInputEnd, offset + input.Length);
            voice.group.rawPeak = Mathf.Max(voice.group.rawPeak, voice.rawPeak);
            voice.inputs++; voice.group.inputs++;
            if (!voice.group.variants.ContainsKey(variant)) voice.group.variants[variant] = 0;
            voice.group.variants[variant]++;
        }
        static bool Owned(Voice voice) => !voice.retired && voice.sample != null && voice.source != null
            && voice.sample.source == voice.source && voice.clip != null && voice.source.clip == voice.clip;

        public static void ObserveFrame()
        {
            HashSet<SampleOneShot> admitted = Find.SoundRoot?.oneShotManager?.PlayingOneShots != null
                ? new HashSet<SampleOneShot>(Find.SoundRoot.oneShotManager.PlayingOneShots) : new HashSet<SampleOneShot>();
            EagleImpactAudio.ObserveFrame(admitted);
            GatlingMuzzleAudio.Sweep(admitted);
            foreach (Voice voice in voices.ToArray())
            {
                if (voice.game != Current.Game || voice.map != Find.CurrentMap)
                { Retire(voice, "map_or_game_exit", true); continue; }
                if (!Owned(voice) || !admitted.Contains(voice.sample))
                { Retire(voice, "ownership_lost", false); continue; }
                if (voice.group.role == "Orbital120Fire" || voice.group.role == "Orbital120Incoming"
                    || voice.group.role == "Orbital380Incoming" || voice.group.role == "OrbitalWalkingIncoming")
                {
                    CallRecord sourceCall = SDService.Registry?.GetCall(voice.group.call);
                    if (sourceCall != null && sourceCall.map == voice.map)
                        voice.source.transform.position = Effects.CallSkySource(sourceCall, voice.map).Yto0();
                }
                EagleAirstrikeFlybyClock.Update(voice);
                int cursor = voice.source.PlaybackFrame();
                bool paused = Find.TickManager?.Paused == true;
                if (voice.eagle500StopEnd >= 0 && voice.source.isPlaying && cursor >= voice.eagle500StopEnd)
                {
                    voice.lastCursor = cursor; Observe("native_stop_complete", voice);
                    Retire(voice, "native_500_body_stop_consumed", true); continue;
                }
                if (!paused && voice.group.role == "GatlingImpact" && voice.postSalvoEnd < 0)
                {
                    CallRecord call = SDService.Registry?.GetCall(voice.group.call);
                    // Emission completion alone is insufficient: the final real
                    // CE rounds can still be descending after call.endTick.
                    if (call != null && (call.phase == CallPhase.Complete || call.phase == CallPhase.Cancelled)
                        && !Effects.HasLiveProjectiles(call, voice.map)) ApplyGatlingRelease(voice);
                }
                if (voice.postSalvoEnd >= 0 && voice.source.isPlaying && cursor >= voice.postSalvoEnd)
                {
                    voice.lastCursor = cursor; Observe("post_salvo_tail_complete", voice);
                    Retire(voice, "bounded_post_salvo_tail_consumed", true); continue;
                }
                if (voice.source.isPlaying && cursor >= voice.lastInputEnd)
                { voice.lastCursor = cursor; Observe("tail_complete", voice); Retire(voice, "full_tail_consumed", true); continue; }
                if (!voice.source.isPlaying && !paused)
                { Retire(voice, "native_stop", false); continue; }
                if (cursor + SampleRate / 4 < voice.lastCursor)
                { Retire(voice, "unexpected_cursor_reset", true); continue; }
                voice.lastCursor = cursor;
                if (NativeRun.Active && Time.frameCount % 3 == 0 && voice.lastEvidenceFrame != Time.frameCount
                    && Time.realtimeSinceStartup >= voice.lastEvidenceAt + .1f)
                {
                    voice.lastEvidenceFrame = Time.frameCount;
                    voice.lastEvidenceAt = Time.realtimeSinceStartup;
                    voice.source.GetOutputData(output, 0);
                    float peak = 0; foreach (float value in output) peak = Mathf.Max(peak, Mathf.Abs(value));
                    voice.outputPeak = peak; Observe("progress", voice);
                }
            }
            SweepIncoming(admitted);
        }
        internal static void DiagnosticBeforeManager(SampleOneShotManager manager) => Orbital380AudioDiagnostics.BeforeManager(manager, voices);
        internal static void DiagnosticAfterManager(SampleOneShotManager manager) => Orbital380AudioDiagnostics.AfterManager(manager, voices);
        // Re-render the raw sum after changing only one physical shell's B
        // contribution. Never fade/stop its coalesced voice or another shell.
        internal static void StopOrbital120Input(int callId, int shell, int projectile, Map map)
        {
            if (callId <= 0 || shell < 0 || projectile <= 0 || map == null || map != Find.CurrentMap || Current.Game == null) return;
            var manager = Find.SoundRoot?.oneShotManager;
            if (manager == null) return;
            var admitted = new HashSet<SampleOneShot>(manager.PlayingOneShots);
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
                    // Consume this transient stop even if its recorded tail is
                    // already pastEOF/inside the queued DSP lead.
                    input.stopFirst = first; input.stopEnd = end;
                    if (end <= first)
                    { Observe120Stop("120_stop_input_already_consumed", voice, input); continue; }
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
            if (!NativeRun.Active || evidence.Count >= EvidenceLimit) return;
            evidence.Add(new Observation { stage = stage, call = input.call, role = "Orbital120Incoming",
                shell = input.shell, projectile = input.projectile, inputOffsetSample = input.offset,
                inputSamples = input.pcm.Length, inputStopFirstSample = input.stopFirst, inputStopEndSample = input.stopEnd,
                source = voice.source == null ? -1 : voice.source.GetInstanceID(), clip = voice.clip?.name,
                timeSamples = voice.source == null ? 0 : voice.source.PlaybackFrame(),
                tick = SDService.Tick, frame = Time.frameCount, realtime = Time.realtimeSinceStartup,
                playing = voice.source != null && voice.source.isPlaying });
        }
        // Current HD2 main event679241348 action216804396 stops ONLY contact
        // body container963510495 with a50ms linear fade. Use the existing
        // bounded DSP write lead; preserve the WAV and independent delayed tail.
        internal static void StopEagle500ContactBody(int callId, Map map)
        {
            if (callId <= 0 || map == null) return;
            Voice[] targets = voices.Where(v => v.game == Current.Game && v.map == map
                && v.group.call == callId && v.group.role == "Eagle500Contact" && Owned(v) && v.source.isPlaying).ToArray();
            if (targets.Length == 0)
            {
                if (NativeRun.Active && evidence.Count < EvidenceLimit)
                    evidence.Add(new Observation { stage = "native_stop_no_live_body", call = callId, role = "Eagle500Contact",
                        tick = SDService.Tick, frame = Time.frameCount, realtime = Time.realtimeSinceStartup });
                return;
            }
            foreach (Voice voice in targets)
            {
                if (voice.eagle500StopEnd >= 0) continue;
                int first = Math.Min(voice.lastInputEnd, voice.source.PlaybackFrame() + WriteLeadSamples());
                int end = Math.Min(voice.lastInputEnd, first + SampleRate / 20);
                if (end <= first)
                {
                    Observe(voice.source.PlaybackFrame() >= voice.lastInputEnd ? "native_stop_body_already_at_eof"
                        : "native_stop_body_end_within_dsp_lead", voice);
                    continue;
                }
                float[] write = new float[voice.lastInputEnd - first];
                for (int i = 0; i < write.Length; i++)
                {
                    float value = voice.mixed[first + i], absolute = Mathf.Abs(value);
                    if (absolute > .9f) value = (value < 0 ? -1f : 1f)
                        * (.9f + .099f * (float)Math.Tanh((absolute - .9f) / .099f));
                    float gain = i >= end - first ? 0f : 1f - i / (float)Math.Max(1, end - first - 1);
                    write[i] = value * gain;
                }
                if (!voice.clip.SetData(write, first)) throw new InvalidOperationException("Cannot write owned500kg native contact-stop envelope.");
                voice.eagle500StopFirst = first; voice.eagle500StopEnd = end; voice.group.sealedInputs = true;
                voice.source.GetOutputData(output, 0);
                voice.outputPeak = 0; foreach (float value in output) voice.outputPeak = Mathf.Max(voice.outputPeak, Mathf.Abs(value));
                Observe("native_stop_requested", voice);
            }
        }
        // The approved transient/continuous-barrage mix is untouched. Only
        // this call's future resident PCM is tapered after its final physical
        // projectile has gone. The source WAVs and other call owners stay intact.
        static void ApplyGatlingRelease(Voice voice)
        {
            int first = Math.Min(voice.lastInputEnd, voice.source.PlaybackFrame() + WriteLeadSamples());
            int end = Math.Min(voice.lastInputEnd, first + Mathf.RoundToInt(GatlingPostSalvoSeconds * SampleRate));
            if (end <= first) return;
            int hold = Math.Min(end - first - 1, Mathf.RoundToInt(GatlingFinalBangHoldSeconds * SampleRate));
            float[] write = new float[voice.lastInputEnd - first];
            for (int i = 0; i < write.Length; i++)
            {
                // Zero the remaining resident tail as well as the envelope end,
                // so a queued DSP block cannot expose it again before cleanup.
                float gain = i <= hold ? 1f : i >= end - first ? 0f
                    : 1f - Mathf.SmoothStep(0f, 1f, (i - hold) / (float)(end - first - hold));
                float value = voice.mixed[first + i];
                float absolute = value < 0f ? -value : value;
                if (absolute > .9f) value = (value < 0f ? -1f : 1f)
                    * (.9f + .099f * (float)Math.Tanh((absolute - .9f) / .099f));
                write[i] = value * gain;
            }
            if (!voice.clip.SetData(write, first)) throw new InvalidOperationException("Cannot write owned Gatling post-salvo envelope.");
            voice.postSalvoFirst = first; voice.postSalvoEnd = end;
            voice.group.sealedInputs = true;
            Observe("post_salvo_envelope", voice);
        }

        static void Retire(Voice voice, string reason, bool stop)
        {
            if (voice.retired) return;
            bool owned = Owned(voice);
            EagleAirstrikeFlybyClock.Retire(voice, reason);
            Observe(reason == "admission_denied" ? reason : owned ? "cancelled" : "ownership_lost", voice, null, null, reason);
            if (stop && owned) voice.source.Stop();
            voice.retired = true; voices.Remove(voice); voice.group.voices.Remove(voice);
            if (voice.group.sealedInputs && voice.group.voices.Count == 0) groups.Remove(voice.group.key);
            // Remove only this exact owned sample before its free source can
            // be admitted again. Otherwise a stale native list entry could
            // survive by observing the newly reused source as still playing.
            var native = NativeSamples.GetValue(Find.SoundRoot.oneShotManager) as List<SampleOneShot>;
            if (voice.sample != null && native != null && native.Remove(voice.sample)) voice.sample.SampleCleanup();
            // Detach only our exact clip, never another sound's reused source.
            OwnedMixClip.Retire(voice.clip, voice.source, voice.sample);
            voice.mixed = null; voice.writes.Clear(); voice.owned120Inputs.Clear();
        }
        static void Observe(string stage, Voice voice, Input input = null, Group group = null, string reason = null)
        {
            if (!NativeRun.Active || evidence.Count >= EvidenceLimit) return;
            group = group ?? voice?.group;
            evidence.Add(new Observation { stage = stage, call = group?.call ?? -1, role = group?.role,
                source = voice?.source == null ? -1 : voice.source.GetInstanceID(), clip = voice?.clip?.name,
                variant = input?.variant, inputSamples = input?.samples ?? 0, inputOffsetSample = input?.offset ?? 0,
                shell = input?.shell ?? -1, projectile = input?.projectile ?? -1,
                inputSeconds = (input?.samples ?? 0) / (float)SampleRate,
                clipSeconds = voice?.clip?.length ?? 0f, tick = SDService.Tick, frame = Time.frameCount, realtime = Time.realtimeSinceStartup,
                timeSamples = voice?.source == null ? voice?.lastCursor ?? 0 : voice.source.PlaybackFrame(),
                postSalvoFirstSample = voice?.postSalvoFirst ?? -1, postSalvoEndSample = voice?.postSalvoEnd ?? -1,
                eagle500StopFirstSample = voice?.eagle500StopFirst ?? -1, eagle500StopEndSample = voice?.eagle500StopEnd ?? -1,
                lastInputEndSample = voice?.lastInputEnd ?? 0, mixedPeak = voice?.rawPeak ?? 0f,
                outputPeak = voice?.outputPeak ?? 0f, safetySamples = voice?.safetySamples ?? 0,
                inputs = group?.inputs ?? 0, playing = voice?.source != null && voice.source.isPlaying, endReason = reason });
        }

        public static void MaintainIncoming(CallRecord call, Map map)
        {
            if (call.kind != StratagemKind.Gatling || map != Find.CurrentMap || call.map != map || call.startTick < 0) return;
            int now = SDService.Tick, start = call.startTick - Effects.OrbitalFireLeadTicks, end = Effects.GatlingGunEndTick(call);
            if ((call.phase != CallPhase.Beacon && call.phase != CallPhase.Effect) || now < start || now >= end)
            {
                if (incoming.TryGetValue(call.id, out Incoming ended)) DetachIncoming(ended, true);
                return;
            }
            if (incoming.ContainsKey(call.id)) return;
            if (incomingAttempts.TryGetValue(call.id, out int attempted) && now < attempted + 60) return;
            incomingAttempts[call.id] = now;
            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail("SD_GatlingIncomingEvent");
            if (sound == null) return;
            // Saved flags are consumed once. Transient voices may be recreated
            // after load/map return by seeking to the saved event timeline.
            call.firingAnnounced = call.incomingAnnounced = true;
            Incoming item = new Incoming { call = call.id, game = Current.Game, map = map, start = start, end = end,
                seek = Math.Max(0, Mathf.RoundToInt((now - start) / 60f * SampleRate)), lastTick = now };
            incoming[call.id] = item;
            Incoming previous = incomingAdmission; incomingAdmission = item;
            try { Effects.PlayOrbitalCue("SD_GatlingIncomingEvent", call, map); }
            finally { incomingAdmission = previous; if (item.sample == null) incoming.Remove(call.id); }
        }
        static void SweepIncoming(HashSet<SampleOneShot> admitted)
        {
            foreach (Incoming item in incoming.Values.ToArray())
            {
                bool owned = item.source != null && item.sample?.source == item.source && item.source.clip == item.clip;
                CallRecord call = SDService.Registry?.GetCall(item.call);
                bool done = item.game != Current.Game || item.map != Find.CurrentMap || call == null
                    || call.phase == CallPhase.Cancelled || call.phase == CallPhase.Complete || SDService.Tick >= item.end;
                if (!owned || !admitted.Contains(item.sample) || done)
                {
                    ObserveIncoming("cancelled", item, done ? "saved_window_or_context_end" : "ownership_lost");
                    DetachIncoming(item, true); continue;
                }
                // Keep this one event aligned with the saved firing window at
                // accelerated speed; seek only on a material clock divergence.
                int expected = Mathf.RoundToInt((SDService.Tick - item.start) / 60f * SampleRate);
                if (item.clip != null && Math.Abs(item.source.PlaybackFrame() - expected) > SampleRate / 4)
                    item.source.SeekFrame(Mathf.Clamp(expected, 0, item.recordingSamples - 1));
                item.source.transform.position = Effects.CallSkySource(call, item.map).Yto0();
                item.lastTick = SDService.Tick;
                if (NativeRun.Active && Time.frameCount % 3 == 0 && item.lastEvidenceFrame != Time.frameCount
                    && Time.realtimeSinceStartup >= item.lastEvidenceAt + .1f)
                {
                    item.lastEvidenceFrame = Time.frameCount;
                    item.lastEvidenceAt = Time.realtimeSinceStartup;
                    ObserveIncoming("progress", item);
                }
            }
            foreach (int id in incomingAttempts.Keys.Where(id => SDService.Registry?.GetCall(id) == null).ToArray()) incomingAttempts.Remove(id);
        }
        static void DetachIncoming(Incoming item, bool stopOwned)
        {
            var native = NativeSamples.GetValue(Find.SoundRoot.oneShotManager) as List<SampleOneShot>;
            bool registered = item.sample != null && native != null && native.Contains(item.sample);
            bool owned = item.source != null && item.sample?.source == item.source && item.source.clip == item.clip;
            if (stopOwned && registered && owned && item.source.isPlaying) item.source.Stop();
            // A new owner may already be playing on this pooled source. Remove
            // only the old sample entry so its native Update cannot change the
            // new owner's pitch or volume; never stop or clear that new clip.
            if (registered && native.Remove(item.sample)) item.sample.SampleCleanup();
            if (item.ownsClip && item.clip != null)
            {
                OwnedMixClip.Retire(item.clip, item.source, item.sample); item.ownsClip = false;
            }
            if (incoming.TryGetValue(item.call, out Incoming current) && ReferenceEquals(current, item)) incoming.Remove(item.call);
        }
        static void ObserveIncoming(string stage, Incoming item, string reason = null)
        {
            if (!NativeRun.Active || evidence.Count >= EvidenceLimit) return;
            float peak = 0;
            if (item.source != null && item.source.isPlaying)
            {
                item.source.GetOutputData(output, 0);
                foreach (float value in output) peak = Mathf.Max(peak, Mathf.Abs(value));
            }
            evidence.Add(new Observation { stage = stage, call = item.call, role = "GatlingIncomingEvent",
                source = item.source == null ? -1 : item.source.GetInstanceID(), clip = item.clip?.name,
                clipSeconds = item.clip?.length ?? 0, inputSamples = item.recordingSamples,
                inputSeconds = item.recordingSamples / (float)SampleRate, tick = SDService.Tick, frame = Time.frameCount,
                realtime = Time.realtimeSinceStartup, timeSamples = item.source == null ? 0 : item.source.PlaybackFrame(),
                outputPeak = peak, playing = item.source != null && item.source.isPlaying, endReason = reason });
        }
        public static void Reset()
        {
            OrbitalBarrageAudio.Reset();
            Orbital120Audio.Reset();
            EagleAirstrikeAudio.Reset();
            Eagle500Audio.Reset();
            EagleImpactAudio.Reset();
            GatlingMuzzleAudio.Reset();
            foreach (Voice voice in voices.ToArray()) Retire(voice, "reset", true);
            foreach (Incoming item in incoming.Values.ToArray()) DetachIncoming(item, true);
            EagleAirstrikeFlybyClock.Reset();
            incoming.Clear(); incomingAttempts.Clear(); groups.Clear(); evidence.Clear();
            sourcePcm.Clear(); context = null; incomingAdmission = null; activeBarrageFactory = null;
        }
    }

    [HarmonyPatch(typeof(SampleOneShot), nameof(SampleOneShot.TryMakeAndPlay))]
    public static class StratagemImpactAudio_NativeAdmission
    {
        public static bool Prefix(SubSoundDef __0, ref AudioClip __1, ref SampleOneShot __result,
            out StratagemImpactAudio.AdmissionState __state)
            => StratagemImpactAudio.ProtectedBeforeAdmission(__0, ref __1, ref __result, out __state);
        public static void Postfix(StratagemImpactAudio.AdmissionState __state, ref SampleOneShot __result)
            => StratagemImpactAudio.ProtectedAfterAdmission(__state, ref __result);
        public static Exception Finalizer(Exception __exception, StratagemImpactAudio.AdmissionState __state, ref SampleOneShot __result)
            => StratagemImpactAudio.ProtectedAdmissionFinalizer(__exception, __state, ref __result);
    }
    [HarmonyPatch(typeof(AudioSourcePoolWorld), nameof(AudioSourcePoolWorld.GetSourceWorld))]
    public static class StratagemImpactAudio_NewBarrageWorldSourceCapture
    {
        public static void Postfix(AudioSource __result) => StratagemImpactAudio.CaptureNewBarrageFactorySource(__result);
    }
    [HarmonyPatch(typeof(AudioSourcePoolCamera), nameof(AudioSourcePoolCamera.GetSourceCamera))]
    public static class StratagemImpactAudio_NewBarrageCameraSourceCapture
    {
        public static void Postfix(AudioSource __result) => StratagemImpactAudio.CaptureNewBarrageFactorySource(__result);
    }
    [HarmonyPatch(typeof(SampleOneShot), MethodType.Constructor, new[] { typeof(SubSoundDef) })]
    public static class StratagemImpactAudio_NewBarrageSampleCapture
    {
        public static void Postfix(SampleOneShot __instance, SubSoundDef __0)
            => StratagemImpactAudio.CaptureNewBarrageFactorySample(__instance, __0);
    }
    [HarmonyPatch(typeof(SampleOneShotManager), nameof(SampleOneShotManager.SampleOneShotManagerUpdate))]
    public static class StratagemImpactAudio_NativeSweep
    {
        public static void Prefix(SampleOneShotManager __instance) => StratagemImpactAudio.DiagnosticBeforeManager(__instance);
        public static void Postfix(SampleOneShotManager __instance)
        { StratagemImpactAudio.DiagnosticAfterManager(__instance); StratagemImpactAudio.ObserveFrame(); }
    }
}
