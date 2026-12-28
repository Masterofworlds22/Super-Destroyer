using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed class EngineVoiceSnapshot
    {
        public int owner, map, phaseStartTick, cursor, clipSamples;
        public string role;
        public DestroyerAudioMotion phase;
        public AudioSource source;
        public AudioClip clip;
        public float gain, elapsed, outputPeak;
        public bool paused, playing, world;
        public Vector3 position;
    }

    // These sources belong exclusively to this controller. They never enter a
    // native shared pool, so pausing or retiring one cannot stop another sound.
    // The steady bed is present once: start/stop WAVs contain only the I5 layer.
    public static class EngineVoice
    {
        public const float StopSeconds = 6f;
        // Reduce I5 departure by 3 dB while retaining the running bed's gain.
        const float DepartureLayerGain = .7079458f;
        public const float HandoffGraceSeconds = .5f;
        // Four active home contracts plus the explicitly permitted central
        // returning transport may be visible together.
        public const int MaximumShips = 5;
        public const int MaximumSources = MaximumShips * 3;
        sealed class Ship
        {
            public int id, map, epoch, lastTick, completedArrival = int.MinValue;
            public DestroyerAudioMotion phase, input;
            public float elapsed, absent, gain, idleGain;
            public bool world, present, launching;
            public Vector3 position;
            public readonly Dictionary<string, Voice> voices = new Dictionary<string, Voice>();
        }
        sealed class Voice
        {
            public GameObject root;
            public AudioSource source;
            public string role;
            public bool paused;
            public float createdElapsed;
            public bool attack;
        }
        static readonly Dictionary<int, Ship> ships = new Dictionary<int, Ship>();
        static readonly float[] output = new float[256];
        static Game observedGame;
        static int lastFrame = -1, lastTick = -1;
        static float lastAt = -1, nextObservation, motionScale = 1;
        public static event Action<string, EngineVoiceSnapshot> Observed;
        public static int LiveCount => ships.Values.Sum(s => s.voices.Count);
        public static EngineVoiceSnapshot[] DebugSnapshot() => ships.Values
            .SelectMany(s => s.voices.Values.Select(v => Snapshot(s, v, false))).ToArray();

        static EngineVoiceSnapshot Snapshot(Ship ship, Voice voice, bool measure)
        {
            AudioSource source = voice.source;
            float peak = 0;
            if (measure && source != null && source.isPlaying && source.volume > 0)
            {
                source.GetOutputData(output, 0);
                foreach (float sample in output) peak = Mathf.Max(peak, Mathf.Abs(sample));
            }
            return new EngineVoiceSnapshot { owner = ship.id, map = ship.map, role = voice.role,
                phase = ship.phase, phaseStartTick = ship.epoch, source = source,
                clip = source == null ? null : source.clip, cursor = source == null ? -1 : source.PlaybackFrame(),
                clipSamples = source?.clip == null ? 0 : source.clip.samples,
                gain = source == null ? 0 : source.volume, elapsed = ship.elapsed, outputPeak = peak,
                paused = voice.paused, playing = source != null && source.isPlaying,
                world = ship.world, position = ship.position };
        }
        static void Notify(string stage, Ship ship, Voice voice, bool measure = false)
        { Observed?.Invoke(stage, Snapshot(ship, voice, measure)); }

        public static void Reset()
        {
            foreach (Ship ship in ships.Values.ToArray()) Clear(ship);
            ships.Clear(); observedGame = Current.Game;
            lastFrame = lastTick = -1; lastAt = -1; nextObservation = 0; motionScale = 1;
        }
        static void Clear(Ship ship)
        { foreach (string role in ship.voices.Keys.ToArray()) End(ship, role); }
        static void End(Ship ship, string role)
        {
            if (!ship.voices.TryGetValue(role, out Voice voice)) return;
            Notify("ended", ship, voice);
            if (voice.source != null) { voice.source.Stop(); voice.source.clip = null; }
            if (voice.root != null) UnityEngine.Object.Destroy(voice.root);
            ship.voices.Remove(role);
        }
        static Voice Ensure(Ship ship, string role, bool loop, float offset)
        {
            if (ship.voices.TryGetValue(role, out Voice voice) && voice.source != null) return voice;
            if (ship.voices.Count == 0)
                while (ships.Values.Count(s => s.voices.Count != 0) >= MaximumShips)
                {
                    Ship absent = ships.Values.Where(s => !s.present && s.voices.Count != 0)
                        .OrderByDescending(s => s.absent).FirstOrDefault();
                    if (absent == null) return null;
                    Clear(absent);
                }
            if (LiveCount >= MaximumSources) return null;
            AudioClip clip = AudioGrain_SDTransport.LoadOwned("Transport/" + role);
            GameObject root = new GameObject("SD_Engine_" + ship.id + "_" + role);
            UnityEngine.Object.DontDestroyOnLoad(root);
            AudioSource source = root.AddComponent<AudioSource>();
            source.playOnAwake = false; source.loop = loop; source.pitch = 1;
            // Preserve the audition's stereo image. Positional attenuation and
            // camera zoom are applied explicitly in Gain(), before game prefs.
            source.spatialBlend = 0; source.dopplerLevel = 0; source.priority = 160;
            source.clip = clip; source.volume = 0;
            float seconds = loop ? Mathf.Repeat(Mathf.Max(0, offset), clip.length)
                : Mathf.Clamp(offset, 0, Mathf.Max(0, clip.length - 1f / clip.frequency));
            source.SeekFrame(Mathf.Clamp(Mathf.RoundToInt(seconds * clip.frequency), 0, clip.samples - 1));
            root.transform.position = ship.position.Yto0(); source.Play();
            voice = new Voice { root = root, source = source, role = role, createdElapsed = ship.elapsed,
                attack = loop || offset > .05f };
            ship.voices[role] = voice; Notify("started", ship, voice);
            return voice;
        }
        static void Set(Ship ship, string role, bool loop, float offset, float gain, bool paused)
        {
            Voice voice = Ensure(ship, role, loop, offset);
            if (voice == null) return;
            voice.source.transform.position = ship.position.Yto0();
            float attack = voice.attack ? Mathf.Clamp01((ship.elapsed - voice.createdElapsed) / .12f) : 1;
            voice.source.volume = Mathf.Clamp01(gain * Prefs.VolumeGame * attack);
            if (paused && !voice.paused)
            { voice.source.Pause(); voice.paused = true; Notify("paused", ship, voice); }
            else if (!paused && voice.paused)
            { voice.source.UnPause(); voice.paused = false; Notify("resumed", ship, voice); }
        }
        static float Gain(TransportShipAudioPose pose, Map map, bool world)
        {
            // Preserve the conventional-flight cursor through world travel,
            // but the globe is silent. Arrival resumes the same running bed.
            if (world) return 0f;
            float close = TransportAudio.CloseGain(map, pose.position, ShipPresentation.HullSize * .5f);
            float distance = (pose.position.Yto0() - Find.CameraDriver.MapPosition.ToVector3Shifted()).magnitude;
            return Mathf.Lerp(.24f, .68f, close) * Mathf.InverseLerp(180f, 55f, distance);
        }
        static void Enter(Ship ship, DestroyerAudioMotion phase, int epoch, float age)
        {
            if (phase == DestroyerAudioMotion.Arriving && epoch == ship.completedArrival)
                phase = DestroyerAudioMotion.Idle;
            // Departure -> globe cruising carries the same running engine and
            // cursor. It must not re-admit the takeoff layer at the map edge.
            if (phase == DestroyerAudioMotion.Cruising
                && (ship.phase == DestroyerAudioMotion.Departing || ship.phase == DestroyerAudioMotion.Cruising))
            { ship.phase = phase; return; }
            if (phase == DestroyerAudioMotion.Idle && ship.phase == DestroyerAudioMotion.Arriving
                && ship.elapsed < StopSeconds) return;
            if (ship.epoch != int.MinValue && phase == ship.phase
                && (phase == DestroyerAudioMotion.Idle || epoch == ship.epoch)) return;
            if (phase == DestroyerAudioMotion.Arriving)
            {
                // The admitted bed keeps its exact source/cursor through a
                // stopping edge. Only the independent rundown layer is new.
                End(ship, "DestroyerMotionStart"); End(ship, "DestroyerIdle");
                if (ship.voices.TryGetValue("DestroyerMotionSustain", out Voice bed)) bed.createdElapsed = -1;
            }
            else Clear(ship);
            ship.phase = phase; ship.epoch = epoch;
            ship.elapsed = Mathf.Max(0, age); ship.launching = phase == DestroyerAudioMotion.Departing;
            foreach (Voice voice in ship.voices.Values) Notify("phase", ship, voice);
        }
        static void Present(TransportShipAudioPose pose, Map map, bool world, bool paused, float gain)
        {
            if (pose.contract == null) return;
            if (!ships.TryGetValue(pose.contract.id, out Ship ship))
            {
                ship = new Ship { id = pose.contract.id, epoch = int.MinValue,
                    phase = DestroyerAudioMotion.Idle, input = DestroyerAudioMotion.Idle };
                ships[ship.id] = ship;
            }
            ship.present = true; ship.absent = 0; ship.world = world;
            ship.map = world ? -1 : map.uniqueID; ship.position = pose.position;
            ship.gain = gain * motionScale;
            ship.idleGain = world ? 0 : .2f * TransportAudio.CloseGain(map, pose.position, ShipPresentation.HullSize * .5f);
            DestroyerAudioMotion phase = pose.motion;
            float age = pose.motionStartTick >= 0 ? Mathf.Max(0, SDService.Tick - pose.motionStartTick) / 60f : 0;
            if (pose.expeditionDeparture)
            {
                // A saved 0.4.84 escort can still be waiting for ignition.
                if (SDService.Tick < pose.motionStartTick) phase = DestroyerAudioMotion.Idle;
                int fleetAge = SDService.Tick - pose.contract.departureTick;
                ship.gain *= 1f - Mathf.SmoothStep(0f, 1f, (fleetAge - ShipThrust.DepartureTicks) / 55f);
            }
            else if (!pose.expeditionArrival && ship.epoch != int.MinValue && ship.input != phase) age = 0;
            Enter(ship, phase, pose.motionStartTick, age);
            ship.input = phase; ship.lastTick = SDService.Tick;
            Render(ship, paused, pose.expeditionDeparture);
        }
        static void Render(Ship ship, bool paused, bool outbound)
        {
            float t = ship.elapsed;
            if (ship.phase == DestroyerAudioMotion.Arriving && t >= StopSeconds)
            {
                ship.completedArrival = ship.epoch;
                Clear(ship); ship.phase = DestroyerAudioMotion.Idle; ship.launching = false;
            }
            if (ship.phase == DestroyerAudioMotion.Idle)
            {
                End(ship, "DestroyerMotionStart"); End(ship, "DestroyerMotionSustain"); End(ship, "DestroyerMotionStop");
                Set(ship, "DestroyerIdle", true, t, ship.idleGain, paused);
                return;
            }
            End(ship, "DestroyerIdle");
            if (ship.phase == DestroyerAudioMotion.Arriving)
            {
                End(ship, "DestroyerMotionStart");
                float fade = t <= .75f ? 1 : Mathf.Pow(Mathf.Cos(Mathf.Clamp01((t - .75f) / 4.25f) * Mathf.PI * .5f), 2);
                Set(ship, "DestroyerMotionSustain", true, 5.25f + t, ship.gain * fade, paused);
                Set(ship, "DestroyerMotionStop", false, t, ship.gain, paused);
                return;
            }
            End(ship, "DestroyerMotionStop");
            float bed = ship.launching ? Mathf.Sin(Mathf.Clamp01((t - 2) / 4) * Mathf.PI * .5f) : 1;
            // Introduce the bass underneath ignition, then build into the
            // existing full running level. Keep the approved -3 dB attack.
            if (outbound) bed = .42f * ExpeditionDeparture.Throttle(Mathf.RoundToInt(t * 60f))
                + .58f * Mathf.SmoothStep(0f, 1f, (t - 1.5f) / 3.5f);
            Set(ship, "DestroyerMotionSustain", true, t, ship.gain * bed, paused);
            if (ship.launching && t < 6)
                Set(ship, "DestroyerMotionStart", false, t, ship.gain * DepartureLayerGain, paused);
            else End(ship, "DestroyerMotionStart");
        }
        public static void Update()
        {
            // SoundRoot also updates while quicktest creates its world. Find's
            // TickManager getter requires a live Game, so guard lifecycle state
            // before reading SDService.Tick or touching the native manager.
            if (Current.Game == null || Current.ProgramState != ProgramState.Playing || Find.TickManager == null)
            { if (ships.Count > 0) Reset(); return; }
            if (lastFrame == Time.frameCount) return;
            int tick = SDService.Tick;
            if (observedGame != Current.Game || (lastTick >= 0 && tick < lastTick)) Reset();
            lastFrame = Time.frameCount; lastTick = tick;
            float now = Time.realtimeSinceStartup;
            float delta = lastAt < 0 ? 0 : Mathf.Max(0, now - lastAt); lastAt = now;
            bool paused = Find.TickManager.Paused;
            foreach (Ship ship in ships.Values)
            { ship.present = false; if (!paused) ship.elapsed += delta; ship.absent += delta; }
            bool world = !WorldRendererUtility.DrawingMap;
            Map map = Find.CurrentMap;
            IEnumerable<TransportShipAudioPose> poses = world
                ? TransportAudio.ExtraWorldShips?.Invoke() ?? Enumerable.Empty<TransportShipAudioPose>()
                : map == null ? Enumerable.Empty<TransportShipAudioPose>() : TransportAudio.ShipPoses(map).Values;
            var selected = poses.Where(p => p.contract != null).Take(MaximumShips).ToArray();
            // Mark the complete current selection before any new voice is
            // allocated. Handoff-grace voices may yield only to an absent hull,
            // never to a current hull which happens to be processed later.
            foreach (TransportShipAudioPose pose in selected)
                if (ships.TryGetValue(pose.contract.id, out Ship visible)) visible.present = true;
            int moving = selected.Count(p => p.motion != DestroyerAudioMotion.Idle
                || (ships.TryGetValue(p.contract.id, out Ship retained)
                    && retained.phase == DestroyerAudioMotion.Arriving && retained.elapsed < StopSeconds));
            // Keep the existing headroom for independent moving ships.
            float targetScale = 1f / Mathf.Sqrt(Mathf.Max(1, moving));
            motionScale = targetScale < motionScale ? targetScale : Mathf.MoveTowards(motionScale, targetScale, delta * 2);
            // Identical in-phase recordings add as amplitudes. Match the
            // power of the previous independent voices at this camera instead.
            // Only one expedition is possible. A saved staggered escort has
            // its own epoch and must not reduce the lead's level.
            Span<float> gains = stackalloc float[MaximumShips];
            float sum = 0f, squares = 0f;
            int fleet = 0;
            for (int i = 0; i < selected.Length; i++)
            {
                var pose = selected[i];
                float gain = gains[i] = Gain(pose, map, world);
                if (!(pose.expeditionDeparture && pose.motionStartTick == pose.contract.departureTick)
                    && !pose.expeditionArrival) continue;
                fleet |= 1 << i;
                sum += gain;
                squares += gain * gain;
            }
            float trim = sum > 0f ? Mathf.Sqrt(squares) / sum : 1f;
            for (int i = 0; i < selected.Length; i++)
                Present(selected[i], map, world, paused, gains[i] * ((fleet & (1 << i)) != 0 ? trim : 1f));
            foreach (Ship ship in ships.Values.Where(s => !s.present).ToArray())
            {
                bool handoff = ship.phase == DestroyerAudioMotion.Departing
                    || ship.phase == DestroyerAudioMotion.Cruising;
                if (handoff && ship.absent <= HandoffGraceSeconds)
                {
                    // Local departure and world travel can publish their poses
                    // on adjacent frames. Keep this exact running source/cursor
                    // across that bounded gap, but make absence inaudible.
                    foreach (Voice voice in ship.voices.Values)
                    {
                        voice.source.volume = 0;
                        if (paused && !voice.paused)
                        { voice.source.Pause(); voice.paused = true; Notify("paused", ship, voice); }
                        else if (!paused && voice.paused)
                        { voice.source.UnPause(); voice.paused = false; Notify("resumed", ship, voice); }
                    }
                }
                else Clear(ship);
                // Retain a bounded phase witness while the camera is elsewhere,
                // and no pooled handles. Private flight sources survive at most
                // the half-second muted handoff grace above.
                if (ship.absent > 30) ships.Remove(ship.id);
            }
            while (ships.Count > 16)
            {
                Ship oldest = ships.Values.Where(s => !s.present).OrderByDescending(s => s.absent).FirstOrDefault();
                if (oldest == null) break;
                Clear(oldest); ships.Remove(oldest.id);
            }
            if (Observed != null && now >= nextObservation)
            {
                nextObservation = now + .1f;
                foreach (Ship ship in ships.Values)
                    foreach (Voice voice in ship.voices.Values) Notify("native_output", ship, voice, true);
            }
        }
    }
}
