using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // The physical scheduler persists both issue flags before calling here;
    // transient voices never replay across load. New Airstrike events only.
    public static class EagleAirstrikeAudio
    {
        public const string IncomingDef = "SD_AirstrikeIncoming", FlybyDef = "SD_AirstrikeFlyby", ImpactDef = "SD_AirstrikeImpact";
        public const int ImpactInputLimit = 6;
        public const float InputGain = 1f;
        const int Limit = 2048;
        public sealed class Observation
        {
            public int call, tick;
            public string stage, role;
            public Vector3 physicalSource;
            public IntVec3 audioCell;
        }
        static readonly List<Observation> evidence = new List<Observation>();
        static readonly HashSet<int> releases = new HashSet<int>(), approaches = new HashSet<int>();
        static Game owner;
        public static IReadOnlyList<Observation> Events => evidence;
        public static object Snapshot() => new {
            incomingDef = IncomingDef, flybyDef = FlybyDef, impactDef = ImpactDef,
            inputGain = InputGain, impactInputLimit = ImpactInputLimit,
            policy = "Original approach and release. Six distinct contact takes share one decay per uninterrupted pass. No pilot events.",
            sourceBuild = "26088801", sourceReceipt = "data/assets-airstrike-0.4.10-20261023.json",
            nativeProceduralAndBusProcessingReproduced = false, subjectiveApproval = false,
            flybyTiming = EagleAirstrikeFlybyClock.Snapshot(),
            events = SDArgs.Native ? evidence.ToArray() : Array.Empty<Observation>()
        };
        public static void Release(CallRecord call, Map map, Vector3 source)
            => Issue(call, map, source, "AirstrikeIncoming", releases, call?.kind == StratagemKind.EagleGas || call?.kind == StratagemKind.EagleSmoke || call?.kind == StratagemKind.ClusterBomb);
        public static void Approach(CallRecord call, Map map, Vector3 source)
            => Issue(call, map, source, "AirstrikeFlyby", approaches, true);

        static void Issue(CallRecord call, Map map, Vector3 source, string role, HashSet<int> issued, bool useSource)
        {
            if (Current.Game == null || call == null || call.id <= 0 || !EagleAirstrikes.IsAirstrike(call.kind) || map == null) return;
            if (owner != Current.Game) { Reset(); owner = Current.Game; }
            if (issued.Count >= 128) issued.RemoveWhere(id => {
                CallRecord previous = SDService.Registry?.GetCall(id);
                return previous == null || previous.phase == CallPhase.Complete || previous.phase == CallPhase.Cancelled;
            });
            IntVec3 wanted = useSource ? source.ToIntVec3() : call.beacon;
            IntVec3 cell = new IntVec3(Mathf.Clamp(wanted.x, 0, map.Size.x - 1), 0, Mathf.Clamp(wanted.z, 0, map.Size.z - 1));
            if (!issued.Add(call.id)) { Observe("duplicate_ignored", call.id, role, source, cell); return; }
            Observe("issued", call.id, role, source, cell);
            if (map != Find.CurrentMap || Find.TickManager?.Paused == true)
            { Observe("presentation_context_skipped", call.id, role, source, cell); return; }
            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail("SD_" + role);
            if (sound == null) { Observe("missing_def", call.id, role, source, cell); return; }
            using (VanillaBarrageAudio.EnterAirstrikeCue(call.id, map, role))
                sound.PlayOneShot(new TargetInfo(cell, map));
            Observe("dispatched", call.id, role, source, cell);
        }
        static void Observe(string stage, int call, string role, Vector3 source, IntVec3 cell)
        {
            if (SDArgs.Native && evidence.Count < Limit)
                evidence.Add(new Observation { stage = stage, call = call, role = role,
                    tick = SDService.Tick, physicalSource = source, audioCell = cell });
        }
        public static void Reset() { releases.Clear(); approaches.Clear(); evidence.Clear(); owner = null; }
    }
}
