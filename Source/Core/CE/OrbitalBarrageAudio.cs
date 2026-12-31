using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // Physical-shell admission boundary. The380 and Walking chains share the
    // verified native heavy HE source pool;120 has a distinct qualified owner.
    // Each emitted heavy shell composes a complete
    // varied G1/G2/G3 cue with its versioned presentation leads in the PCM.
    // Scheduler state owns emitted-shot persistence; transient sound voices are
    // intentionally not replayed after loading a save or returning to a map.
    public static class OrbitalBarrageAudio
    {
        public const string IncomingDef = "SD_Orbital380Incoming";
        public const string ImpactDef = "SD_Orbital380Impact";
        public const float EmbeddedIncomingLeadSeconds = 0f;
        public const float InputGain = 1f;
        public const float IncomingPlaybackGain = .15f, ImpactPlaybackGain = .5f;
        const int Limit = 2048;
        public sealed class Observation
        {
            public int call, shell, tick;
            public string stage, variant, pcmSha256;
            public Vector3 source, target;
            public int[] media, leadSamples, sourceFrames;
            public string[] families, sourcePcmSha256;
            public int pcmFrames;
            public float pcmPeak;
        }
        static readonly Dictionary<int, HashSet<int>> issued = new Dictionary<int, HashSet<int>>();
        static readonly List<Observation> evidence = new List<Observation>();
        static Game owner;
        public static IReadOnlyList<Observation> Events => evidence;
        public static object Snapshot() => new {
            incomingDef = IncomingDef, impactDef = ImpactDef,
            incomingPool = Orbital380IncomingPool.Snapshot(), embeddedLeadSeconds = EmbeddedIncomingLeadSeconds,
            nativeEarliestLeadSeconds = .9f, presentationAdvanceSeconds = .9f,
            prelaunchCueTicks = OrbitalBarrages.IncomingLeadTicks,
            extraLeadSeconds = 0f, inputGain = InputGain, impactRecipe = "user-selected capture-fit A; runtime volume acceptance pending",
            incomingPlaybackGain = IncomingPlaybackGain, impactPlaybackGain = ImpactPlaybackGain,
            policy = "one complete varied G1/G2/G3 firing cue after each successful physical launch; separate cue/impact owned mono positional mixes; full tails; no pitch/EQ/reverb or per-cue normalization",
            replayAfterLoad = false,
            issued = issued.Select(x => new { call = x.Key, shells = x.Value.OrderBy(i => i).ToArray() }).ToArray(),
            events = NativeRun.Active ? evidence.ToArray() : Array.Empty<Observation>()
        };

        public static void Incoming(CallRecord call, int shellIndex, Map map, Vector3 source, Vector3 target)
        {
            if (Current.Game == null || call == null || call.id <= 0 || shellIndex < 0 || shellIndex >= OrbitalBarrages.PlannedShotCount(call) || map == null) return;
            if (OrbitalBarrageProfiles.LightBattery(call.kind))
            {
                Orbital120Audio.Fire(call, shellIndex, map);
                return;
            }
            if (owner != Current.Game) { Reset(); owner = Current.Game; }
            if (issued.Count >= 128)
                foreach (int id in issued.Keys.Where(id => {
                    CallRecord previous = SDService.Registry?.GetCall(id);
                    return previous == null || previous.phase == CallPhase.Complete || previous.phase == CallPhase.Cancelled;
                }).ToArray()) issued.Remove(id);
            if (!issued.TryGetValue(call.id, out HashSet<int> shells)) issued.Add(call.id, shells = new HashSet<int>());
            // Consume before any context/voice denial. No retries can replay a
            // shell onset, and the scheduler's saved emission cursor is primary.
            if (!shells.Add(shellIndex)) { Observe("duplicate_ignored", call.id, shellIndex, source, target); return; }
            Observe("emitted", call.id, shellIndex, source, target);
            if (map != Find.CurrentMap || Find.TickManager?.Paused == true || !target.ToIntVec3().InBounds(map)) return;
            bool walking = call.kind == StratagemKind.BarrageWalking;
            string soundName = walking ? "SD_OrbitalWalkingIncoming" : IncomingDef;
            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail(soundName);
            if (sound == null) return;
            int advance = call.barrage?.version >= 3 ? Orbital380IncomingPool.PresentationAdvanceSamples
                : call.barrage?.version >= 2 ? Orbital380IncomingPool.LegacyV2PresentationAdvanceSamples : 0;
            Orbital380IncomingPool.Cue cue = Orbital380IncomingPool.Compose(call.id, shellIndex, source, target, advance);
            if (NativeRun.Active && evidence.Count < Limit) evidence.Add(cue.observation);
            using (walking
                ? StratagemImpactAudio.EnterNewBarrageIncoming(call.id, map, "OrbitalWalkingIncoming", cue.pcm, cue.observation.variant)
                : StratagemImpactAudio.EnterOrbital380Incoming(call.id, map, cue.pcm, cue.observation.variant))
                Effects.PlayOrbitalCue(soundName, call, map);
        }
        public static void Incoming(CallRecord call, int shellIndex, Map map, Vector3 target)
            => Incoming(call, shellIndex, map, target, target);

        static void Observe(string stage, int call, int shell, Vector3 source, Vector3 target)
        {
            if (NativeRun.Active && evidence.Count < Limit)
                evidence.Add(new Observation { stage = stage, call = call, shell = shell,
                    tick = SDService.Tick, source = source, target = target });
        }
        public static void Reset() { issued.Clear(); evidence.Clear(); owner = null; }
    }
}
