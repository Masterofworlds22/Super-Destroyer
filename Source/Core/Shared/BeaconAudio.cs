using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // Native admission and resident grain selection stay with SoundStarter. We
    // own only the admitted samples for this one ball, never a global sound slot.
    public static class BeaconAudio
    {
        public const float CancellationFadeSeconds = .2f;
        const int EvidenceLimit = 2048;
        sealed class Flight
        {
            public Game game;
            public Map map;
            public Thing_SDSignalBall ball;
            public int callId;
            public bool contactCommitted;
            public Vector3 contactPosition;
            public readonly List<Voice> voices = new List<Voice>();
        }
        sealed class Voice
        {
            public Flight flight;
            public SampleOneShot sample;
            public AudioSource source;
            public AudioClip clip;
            public Vector3 position;
            public float fadeStarted = -1f;
            public string endReason;
            public int lastEvidenceFrame = -1;
        }
        public sealed class Observation
        {
            public string stage { get; set; }
            public int call { get; set; }
            public int ball { get; set; }
            public int source { get; set; }
            public string clip { get; set; }
            public int tick { get; set; }
            public int frame { get; set; }
            public float realtime { get; set; }
            public int timeSamples { get; set; }
            public Vector3 position { get; set; }
            public float peak { get; set; }
            public bool playing { get; set; }
            public float volume { get; set; }
            public float fade { get; set; }
            public string endReason { get; set; }
        }
        static readonly Dictionary<int, Flight> flights = new Dictionary<int, Flight>();
        static readonly Dictionary<Sample, Voice> samples = new Dictionary<Sample, Voice>();
        static readonly Dictionary<AudioSource, Voice> sources = new Dictionary<AudioSource, Voice>();
        static readonly List<Voice> sweep = new List<Voice>();
        static bool sweeping;
#if SD_VANILLA
        static readonly bool CaptureEvidence = false;
#else
        static readonly bool CaptureEvidence = NativeRun.Active;
#endif
        [ThreadStatic] static Flight admission;
        static List<Observation> evidence;
        static float[] outputBuffer;
        public static int ActiveCount => samples.Count;
        public static IReadOnlyList<Observation> Events => evidence ?? (IReadOnlyList<Observation>)Array.Empty<Observation>();
        public static int LiveVoiceCount(int callId) => flights.TryGetValue(callId, out Flight flight) ? flight.voices.Count : 0;
        public static object Snapshot() => new { activeCount = ActiveCount, cancellationFadeSeconds = CancellationFadeSeconds,
            successfulContactPolicy = "natural_completion", landingCue = "Beacon_temporary_procedural_fallback",
            events = CaptureEvidence && evidence != null ? evidence.ToArray() : Array.Empty<Observation>() };

        public static void Activation(Pawn pawn)
        {
            if (pawn == null) return;
            // The job's saved entryAudioCompleted flag is consumed before here.
            Effects.PlayCue("CodeComplete", pawn.Map, pawn.DrawPos);
            Observe("activation", null, -1, pawn.thingIDNumber, pawn.DrawPos);
        }

        public static void StartFlight(Thing_SDSignalBall ball)
        {
            if (ball == null || ball.flightAudioIssued) return;
            // Consume before dispatch, including a denied/off-map admission. An
            // already airborne loaded ball never replays the throw's onset.
            ball.flightAudioIssued = true;
            Observe("release", null, ball.callId, ball.thingIDNumber, ball.DrawPos);
            if (!ball.Spawned || ball.Map != Find.CurrentMap || Current.Game == null) return;
            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail("SD_BallThrow");
            if (sound == null) return;
            Flight flight = new Flight { game = Current.Game, map = ball.Map, ball = ball, callId = ball.callId };
            if (flights.ContainsKey(ball.callId)) return;
            flights.Add(ball.callId, flight);
            Flight previous = admission;
            admission = flight;
            try
            {
                // A cell maker survives ball destruction for a natural tail.
                // Sample.Update's postfix supplies the exact moving position.
                sound.PlayOneShot(SoundInfo.InMap(new TargetInfo(ball.Position, ball.Map), MaintenanceType.None));
            }
            finally
            {
                admission = previous;
                if (flight.voices.Count == 0) flights.Remove(flight.callId);
            }
        }

        public static void EndFlight(int callId, string reason)
        {
            if (!flights.TryGetValue(callId, out Flight flight)) return;
            // Successful contact removes the moving ball, not its recorded tail.
            // Invalid contact never commits and still follows cancellation cleanup.
            if (reason == "contact" && flight.contactCommitted) return;
            foreach (Voice voice in flight.voices)
            {
                if (voice.fadeStarted >= 0f) continue;
                voice.fadeStarted = Time.realtimeSinceStartup;
                voice.endReason = reason;
                Observe("end_requested", voice);
            }
        }

        public static void Landing(CallRecord call)
        {
            if (call == null) return;
            if (flights.TryGetValue(call.id, out Flight flight) && !flight.contactCommitted)
            {
                flight.contactCommitted = true;
                flight.contactPosition = call.position.Yto0();
                foreach (Voice voice in flight.voices)
                {
                    if (!Owned(voice)) continue;
                    voice.position = flight.contactPosition;
                    voice.source.transform.position = voice.position;
                    Observe("contact_natural", voice);
                }
            }
            if (call.beaconLandAudioIssued) return;
            call.beaconLandAudioIssued = true;
            // The user approved completion/throw and declined a contact sound.
            // Keep the saved contact flag and natural pinned tail without a cue.
            Observe("landing", null, call.id, -1, call.position);
        }

        // All one-shot admissions pass here, so reassignment of a pooled source
        // detaches its previous ownership before we can fade a different sound.
        internal static void Admitted(SubSoundDef definition, SampleOneShot sample)
        {
            if (sample?.source == null) return;
            if (sources.TryGetValue(sample.source, out Voice former) && former.sample != sample)
                Forget(former, "source_reassigned");
            Flight flight = admission;
            if (flight == null || definition?.parentDef?.defName != "SD_BallThrow") return;
            Voice voice = new Voice { flight = flight, sample = sample, source = sample.source,
                clip = sample.source.clip, position = flight.ball.DrawPos.Yto0() };
            flight.voices.Add(voice); samples.Add(sample, voice); sources[voice.source] = voice;
            voice.source.transform.position = voice.position;
            Observe("admitted", voice);
        }

        static bool Owned(Voice voice) => voice.source != null && voice.sample.source == voice.source
            && voice.source.clip == voice.clip && sources.TryGetValue(voice.source, out Voice current) && current == voice;

        // Native Sample.Update recomputes its own volume first. Applying our
        // envelope afterward avoids exponential fading or fighting user volume.
        internal static void Updated(Sample sample)
        {
            if (!samples.TryGetValue(sample, out Voice voice)) return;
            if (!Owned(voice)) { Forget(voice, "ownership_lost"); return; }
            Flight flight = voice.flight;
            if (Current.Game != flight.game) EndFlight(flight.callId, "game_changed");
            else if (flight.map == null || flight.map != Find.CurrentMap) EndFlight(flight.callId, "map_exit");
            else if (voice.fadeStarted < 0f)
            {
                CallRecord call = SDService.Registry?.GetCall(flight.callId);
                if (call == null || call.phase == CallPhase.Cancelled) EndFlight(flight.callId, "call_ended");
                else if (flight.contactCommitted) voice.position = flight.contactPosition;
                else if (flight.ball == null || !flight.ball.Spawned || flight.ball.Destroyed) EndFlight(flight.callId, "ball_removed");
                else if (call.phase != CallPhase.Flight) EndFlight(flight.callId, "call_ended");
                else voice.position = flight.ball.DrawPos.Yto0();
            }
            voice.source.transform.position = voice.position;
            float fade = voice.fadeStarted < 0f ? 1f
                : 1f - Mathf.Clamp01((Time.realtimeSinceStartup - voice.fadeStarted) / CancellationFadeSeconds);
            voice.source.volume *= fade;
            if (CaptureEvidence && Time.frameCount % 3 == 0 && voice.lastEvidenceFrame != Time.frameCount)
            {
                voice.lastEvidenceFrame = Time.frameCount; Observe("moving", voice, fade: fade);
            }
            if (fade <= 0f)
            {
                // Detach first: native source pooling must never inherit control.
                AudioSource source = voice.source;
                Forget(voice, "fade_complete");
                source.Stop();
                Observe("stopped", voice, fade: 0f);
            }
        }

        internal static void Cleanup(Sample sample)
        {
            if (samples.TryGetValue(sample, out Voice voice)) Forget(voice,
                voice.fadeStarted < 0f ? "native_finished" : "native_cleanup_during_fade");
        }

        // Native max-voice eviction stops/removes a sample without calling its
        // SampleCleanup. This frame callback also runs while simulation is paused.
        // Inspect only our handles; missing native membership never stops a pool
        // source, which may already belong to another sound.
        internal static void SweepOwned(SampleOneShotManager manager)
        {
            if (samples.Count == 0 || sweeping) return;
            sweeping = true;
            try
            {
                sweep.Clear(); sweep.AddRange(samples.Values);
                foreach (Voice voice in sweep)
                {
                    if (!samples.ContainsKey(voice.sample)) continue;
                    if (!Owned(voice)) Forget(voice, "ownership_lost");
                    else if (!manager.PlayingOneShots.Contains(voice.sample)) Forget(voice, "native_manager_removed");
                    else if (!voice.source.isPlaying && !(voice.sample.subDef.tempoAffectedByGameSpeed
                        && Find.TickManager != null && Find.TickManager.Paused)) Forget(voice, "native_stopped");
                }
            }
            finally { sweep.Clear(); sweeping = false; }
        }

        static void Forget(Voice voice, string reason)
        {
            float fade = voice.fadeStarted < 0f ? 1f
                : 1f - Mathf.Clamp01((Time.realtimeSinceStartup - voice.fadeStarted) / CancellationFadeSeconds);
            Observe(reason, voice, fade: fade);
            samples.Remove(voice.sample);
            if (voice.source != null && sources.TryGetValue(voice.source, out Voice current) && current == voice)
                sources.Remove(voice.source);
            voice.flight.voices.Remove(voice);
            if (voice.flight.voices.Count == 0) flights.Remove(voice.flight.callId);
        }

        public static void Reset()
        {
            foreach (Voice voice in samples.Values)
                if (Owned(voice)) { Observe("reset", voice); voice.source.Stop(); }
            samples.Clear(); sources.Clear(); flights.Clear(); admission = null;
            // Keep a native run's bounded evidence across its real save/load.
            if (!CaptureEvidence) { evidence = null; outputBuffer = null; }
        }

        static void Observe(string stage, Voice voice, int call = -1, int ball = -1,
            Vector3 position = default, float fade = 1f)
        {
            if (!CaptureEvidence) return;
            if (evidence == null) evidence = new List<Observation>();
            if (evidence.Count >= EvidenceLimit) return;
            float peak = 0f;
            if (voice?.source != null && voice.source.isPlaying)
            {
                if (outputBuffer == null) outputBuffer = new float[128];
                voice.source.GetOutputData(outputBuffer, 0);
                for (int i = 0; i < outputBuffer.Length; i++) peak = Mathf.Max(peak, Mathf.Abs(outputBuffer[i]));
            }
            evidence.Add(new Observation { stage = stage, call = voice?.flight.callId ?? call,
                ball = voice?.flight.ball?.thingIDNumber ?? ball, source = voice?.source == null ? -1 : voice.source.GetInstanceID(),
                clip = voice?.clip?.name, tick = SDService.Tick, frame = Time.frameCount, realtime = Time.realtimeSinceStartup,
                timeSamples = voice?.source == null ? -1 : voice.source.PlaybackFrame(),
                position = voice?.source == null ? position : voice.source.transform.position,
                peak = peak, fade = fade, endReason = voice?.endReason,
                playing = voice?.source != null && voice.source.isPlaying, volume = voice?.source == null ? 0f : voice.source.volume });
        }
    }

    [HarmonyPatch(typeof(SampleOneShot), nameof(SampleOneShot.TryMakeAndPlay),
        new[] { typeof(SubSoundDef), typeof(AudioClip), typeof(SoundInfo) })]
    public static class BeaconAudio_Admission
    { public static void Postfix(SubSoundDef __0, SampleOneShot __result) => BeaconAudio.Admitted(__0, __result); }

    [HarmonyPatch(typeof(Sample), nameof(Sample.Update))]
    public static class BeaconAudio_Update
    { public static void Postfix(Sample __instance) => BeaconAudio.Updated(__instance); }

    [HarmonyPatch(typeof(Sample), nameof(Sample.SampleCleanup))]
    public static class BeaconAudio_Cleanup
    { public static void Prefix(Sample __instance) => BeaconAudio.Cleanup(__instance); }

    [HarmonyPatch(typeof(SampleOneShotManager), nameof(SampleOneShotManager.SampleOneShotManagerUpdate))]
    public static class BeaconAudio_OwnedSweep
    { public static void Postfix(SampleOneShotManager __instance) => BeaconAudio.SweepOwned(__instance); }
}
