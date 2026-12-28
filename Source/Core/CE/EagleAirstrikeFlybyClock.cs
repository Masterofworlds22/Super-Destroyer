using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // Only the Airstrike and 500kg aircraft events own this phase adaptation. Native
    // grain selection and complete source WAVs are retained. Its unavailable
    // distant approach is skipped so the measured roar meets the physical pass.
    // Once that pass is reached, every remaining sample drains at original pitch.
    public static class EagleAirstrikeFlybyClock
    {
        public const int SampleRate = 48000, PassOffsetTicks = 15, PhaseToleranceSamples = 4800;
        public const int OnsetFadeSamples = 240;
        const int EvidenceLimit = 4096;
        internal sealed class State
        {
            public StratagemImpactAudio.Voice voice;
            public CallRecord call;
            public int anchorTick, landmarkSample, initialSeekSample, corrections;
            public bool passLatched, holding;
            public string variant;
            public float lastEvidenceAt = -1;
            public Observation latest;
        }
        public sealed class Observation
        {
            public string stage, reason, variant;
            public int call, tick, frame, sourceId, clipId, anchorTick, landmarkSample,
                expectedSample, timeSamples, initialSeekSample, recordingSamples, corrections;
            public float pitch, outputPeak;
            public bool paused, playing, registered, owned, passLatched, holding;
            public Vector3 sourcePosition, expectedPosition;
            public IntVec3 infoCell;
        }
        static readonly Dictionary<int, State> active = new Dictionary<int, State>();
        static readonly Dictionary<int, Observation> terminal = new Dictionary<int, Observation>();
        static readonly List<Observation> evidence = new List<Observation>();
        static readonly float[] output = new float[256];
        public static IReadOnlyList<Observation> Events => evidence;
        public static int ActiveCount => active.Count;
        public static object Snapshot() => new {
            policy = "Airstrike and500kg centered100ms RMS pass alignment; unavailable distant approach skipped; five-ms owned onset; forward phase corrections only through physical pass; then original-pitch DSP tail; native pause/resume; moving ground source and importance cell",
            passOffsetTicks = PassOffsetTicks, phaseToleranceSamples = PhaseToleranceSamples,
            airstrikeLegacyPassOffsetTicks = PassOffsetTicks,
            airstrikeBallisticPassOffsetTicks = EagleAirstrikes.FlightTicks + PassOffsetTicks,
            airstrikePassOffsetPolicy = "v1:firstRelease+15;v2:firstRelease+savedFlightTicks+15",
            eagle500PassOffsetTicks = Eagle500Bombs.FlightTicks,
            onsetFadeSamples = OnsetFadeSamples,
            landmarks = new[] { 230573, 227742, 235637 }, sourceWavsModified = false,
            fullEventFromSampleZeroPlayed = false, postPassTailTrimmed = false,
            activeCount = active.Count, events = NativeRun.Active ? evidence.ToArray() : Array.Empty<Observation>()
        };

        // Centered100ms RMS maxima measured independently from unchanged WAVs.
        // Variant02 already includes its native300ms leaf delay.
        public static int LandmarkSamples(string nativeVariant)
        {
            if (nativeVariant == "AirstrikeFlyby01") return 230573;
            if (nativeVariant == "AirstrikeFlyby02") return 227742;
            if (nativeVariant == "AirstrikeFlyby03") return 235637;
            return Eagle500Audio.LandmarkSamples(nativeVariant);
        }
        public static int ExpectedSample(int landmark, int anchorTick, int tick)
        {
            long value = landmark + ((long)tick - anchorTick) * (SampleRate / 60);
            return (int)Math.Max(0, Math.Min(int.MaxValue, value));
        }
        public static Observation Inspect(int callId)
            => active.TryGetValue(callId, out State state) ? state.latest ?? Capture(state, "inspect")
                : terminal.TryGetValue(callId, out Observation previous) ? previous : null;

        internal static void Attach(StratagemImpactAudio.Voice voice)
        {
            if (voice.group.role != "AirstrikeFlyby" && voice.group.role != "Eagle500Flyby") return;
            CallRecord call = SDService.Registry?.GetCall(voice.group.call);
            bool heavy = voice.group.role == "Eagle500Flyby";
            if (call == null || (heavy ? call.bomb500 == null : call.airstrike == null))
                throw new InvalidOperationException("Eagle bomb flyby requires its saved physical route.");
            string variant = voice.pending?.variant;
            var state = new State { voice = voice, call = call, variant = variant,
                anchorTick = heavy ? Eagle500Bombs.PassTick(call) : EagleAirstrikes.PassTick(call),
                landmarkSample = LandmarkSamples(variant) };
            voice.flyby = state; active[call.id] = state; terminal.Remove(call.id);
            state.initialSeekSample = Math.Min(voice.lastInputEnd, ExpectedSample(state.landmarkSample, state.anchorTick, SDService.Tick));
            // A five-millisecond ramp affects only this owned onset, well before
            // the pass. The untouched WAV and all post-pass PCM remain intact.
            if (state.initialSeekSample > 0 && state.initialSeekSample < voice.lastInputEnd)
            {
                int count = Math.Min(OnsetFadeSamples, voice.lastInputEnd - state.initialSeekSample);
                var onset = new float[count];
                for (int i = 0; i < count; i++) onset[i] = voice.mixed[state.initialSeekSample + i] * i / Math.Max(1f, count - 1f);
                if (!voice.clip.SetData(onset, state.initialSeekSample)) throw new InvalidOperationException("Cannot ramp the owned Airstrike flyby onset.");
            }
            voice.source.SeekFrame(state.initialSeekSample);
            voice.lastCursor = voice.source.PlaybackFrame();
            Move(state);
            // The native tempo flag owns pause/resume and manager retention.
            // The event itself stays at original pitch, even during fast play.
            voice.source.pitch = 1f;
            Record(state, "attached");
            Update(voice);
        }
        internal static void Update(StratagemImpactAudio.Voice voice)
        {
            State state = voice.flyby;
            if (state == null || !Owned(state)) return;
            Move(state);
            bool paused = Find.TickManager?.Paused == true;
            int now = SDService.Tick, cursor = voice.source.PlaybackFrame();
            voice.source.pitch = 1f;
            int expected = Math.Min(voice.lastInputEnd, ExpectedSample(state.landmarkSample, state.anchorTick, now));
            if (!paused && !state.passLatched)
            {
                if (now >= state.anchorTick)
                {
                    if (cursor < expected) SeekForward(state, expected);
                    state.passLatched = true; state.holding = false;
                    Record(state, "pass_latched");
                }
                else
                {
                    if (expected - cursor > PhaseToleranceSamples) SeekForward(state, expected);
                    cursor = voice.source.PlaybackFrame();
                    // Slow simulation can otherwise let real-time sound pass the
                    // aircraft early. Hold its cursor without rewinding/replay.
                    if (cursor - expected > PhaseToleranceSamples) state.holding = true;
                    else if (cursor - expected < PhaseToleranceSamples / 2) state.holding = false;
                }
            }
            voice.source.pitch = !paused && state.holding ? 0f : 1f;
            // Fixture inspection uses one coherent after-manager observation,
            // rather than comparing last frame's source to next frame's route.
            if (NativeRun.Active) state.latest = Capture(state, "inspect");
            if (NativeRun.Active && Time.realtimeSinceStartup >= state.lastEvidenceAt + .05f)
            { state.lastEvidenceAt = Time.realtimeSinceStartup; Record(state, "progress"); }
        }
        static void SeekForward(State state, int target)
        {
            if (target <= state.voice.source.PlaybackFrame()) return;
            state.voice.source.SeekFrame(target); state.corrections++;
            Record(state, "forward_phase_correction");
        }
        static bool Owned(State state)
        {
            var voice = state.voice;
            return voice != null && !voice.retired && voice.source != null && voice.sample != null
                && voice.sample.source == voice.source && voice.clip != null && voice.source.clip == voice.clip;
        }
        static void Move(State state)
        {
            if (!Owned(state)) return;
            var voice = state.voice;
            Vector3 ground = GroundPosition(state.call, SDService.Tick);
            IntVec3 wanted = ground.ToIntVec3();
            IntVec3 cell = new IntVec3(Mathf.Clamp(wanted.x, 0, voice.map.Size.x - 1), 0,
                Mathf.Clamp(wanted.z, 0, voice.map.Size.z - 1));
            // Native distance/importance also reads Info.Maker, not Transform.
            // Preserve every public SoundInfo modifier when moving that anchor.
            var previous = voice.sample.info;
            if (previous.Maker.Cell != cell)
            {
                var moved = SoundInfo.InMap(new TargetInfo(cell, voice.map), previous.Maintenance);
                moved.volumeFactor = previous.volumeFactor; moved.pitchFactor = previous.pitchFactor;
                moved.testPlay = previous.testPlay; moved.forcedPlayOnCamera = previous.forcedPlayOnCamera;
                if (previous.DefinedParameters != null)
                    foreach (var parameter in previous.DefinedParameters) moved.SetParameter(parameter.Key, parameter.Value);
                voice.sample.info = moved;
            }
            voice.source.transform.position = ground;
        }
        static Observation Capture(State state, string stage, string reason = null)
        {
            var voice = state.voice;
            bool owned = Owned(state), playing = owned && voice.source.isPlaying;
            float peak = 0;
            if (NativeRun.Active && playing)
            { voice.source.GetOutputData(output, 0); foreach (float sample in output) peak = Mathf.Max(peak, Mathf.Abs(sample)); }
            return new Observation { stage = stage, reason = reason, variant = state.variant,
                call = state.call.id, tick = SDService.Tick, frame = Time.frameCount,
                sourceId = owned ? voice.source.GetInstanceID() : -1, clipId = owned ? voice.clip.GetInstanceID() : -1,
                anchorTick = state.anchorTick, landmarkSample = state.landmarkSample,
                expectedSample = ExpectedSample(state.landmarkSample, state.anchorTick, SDService.Tick),
                timeSamples = owned ? voice.source.PlaybackFrame() : voice?.lastCursor ?? 0,
                initialSeekSample = state.initialSeekSample, recordingSamples = voice?.lastInputEnd ?? 0,
                corrections = state.corrections, pitch = owned ? voice.source.pitch : 0, outputPeak = peak,
                paused = Find.TickManager?.Paused == true, playing = playing,
                registered = voice?.sample != null && Find.SoundRoot?.oneShotManager?.PlayingOneShots?.Contains(voice.sample) == true,
                owned = owned, passLatched = state.passLatched, holding = state.holding,
                sourcePosition = owned ? voice.source.transform.position : Vector3.zero,
                expectedPosition = GroundPosition(state.call, SDService.Tick),
                infoCell = voice?.sample == null ? IntVec3.Invalid : voice.sample.info.Maker.Cell };
        }
        static void Record(State state, string stage, string reason = null)
        {
            if (!NativeRun.Active) return;
            if (evidence.Count >= EvidenceLimit) evidence.RemoveRange(0, EvidenceLimit / 4);
            evidence.Add(Capture(state, stage, reason));
        }
        static Vector3 GroundPosition(CallRecord call, int tick)
            => call.kind == StratagemKind.Bomb500 ? Eagle500Bombs.AircraftGroundPosition(call, tick)
                : EagleAirstrikes.AircraftGroundPosition(call, tick);
        internal static void Retire(StratagemImpactAudio.Voice voice, string reason)
        {
            State state = voice.flyby;
            if (state == null) return;
            Record(state, "retired", reason);
            terminal[state.call.id] = Capture(state, "retired", reason);
            terminal[state.call.id].playing = terminal[state.call.id].owned = terminal[state.call.id].registered = false;
            if (active.TryGetValue(state.call.id, out State current) && ReferenceEquals(current, state)) active.Remove(state.call.id);
            if (terminal.Count > 128) terminal.Remove(terminal.Keys.First());
            voice.flyby = null; state.voice = null;
        }
        internal static void Reset()
        { active.Clear(); terminal.Clear(); evidence.Clear(); }
    }
}
