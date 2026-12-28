using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    public static class Eagle500Audio
    {
        public const string FlybyDef = "SD_Eagle500Flyby", IncomingDef = "SD_Eagle500Incoming",
            ContactDef = "SD_Eagle500Contact", ImpactDef = "SD_Eagle500Impact";
        public const int ImpactInputLimit = 1;
        public const float InputGain = 1f;
        public sealed class Observation
        {
            public int call, tick; public string stage, role;
            public Vector3 physicalSource; public IntVec3 audioCell;
        }
        static readonly List<Observation> evidence = new List<Observation>();
        static readonly HashSet<string> issued = new HashSet<string>();
        static readonly Queue<string> issueOrder = new Queue<string>();
        static Game owner;
        public static IReadOnlyList<Observation> Events => evidence;
        public static void Approach(CallRecord call, Map map, Vector3 source) => Issue(call, map, source, "Eagle500Flyby");
        public static void Release(CallRecord call, Map map, Vector3 source) => Issue(call, map, source, "Eagle500Incoming");
        public static void Contact(CallRecord call, Map map, Vector3 source) => Issue(call, map, source, "Eagle500Contact");
        public static int LandmarkSamples(string nativeVariant)
        {
            // Fresh500bank media and graph/delay are byte-identical to the
            // qualified complete aircraft composites. Centered100ms RMS maxima.
            if (nativeVariant == "Eagle500Flyby01") return 230573;
            if (nativeVariant == "Eagle500Flyby02") return 227742;
            if (nativeVariant == "Eagle500Flyby03") return 235637;
            throw new InvalidOperationException("Unqualified500kg flyby landmark: " + nativeVariant);
        }
        static void Issue(CallRecord call, Map map, Vector3 source, string role)
        {
            if (Current.Game == null || call == null || call.id <= 0 || call.kind != StratagemKind.Bomb500 || map == null) return;
            if (owner != Current.Game) { Reset(); owner = Current.Game; }
            string key = call.id + ":" + role;
            if (!issued.Add(key)) { Record(call, role, "duplicate_ignored", source, IntVec3.Invalid); return; }
            issueOrder.Enqueue(key);
            while (issueOrder.Count > 384) issued.Remove(issueOrder.Dequeue());
            // Release belongs to the aircraft, like its flyby. The contact
            // cue keeps the bomb's actual ground impact position.
            Vector3 ground = role == "Eagle500Flyby" || role == "Eagle500Incoming"
                ? Eagle500Bombs.AircraftGroundPosition(call, SDService.Tick) : source;
            IntVec3 wanted = ground.ToIntVec3();
            IntVec3 cell = new IntVec3(Mathf.Clamp(wanted.x, 0, map.Size.x - 1), 0, Mathf.Clamp(wanted.z, 0, map.Size.z - 1));
            Record(call, role, "issued", source, cell);
            if (map != Find.CurrentMap || Find.TickManager.Paused) { Record(call, role, "presentation_context_skipped", source, cell); return; }
            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail("SD_" + role);
            if (sound == null) { Record(call, role, "missing_qualified_def", source, cell); return; }
            using (VanillaBarrageAudio.EnterEagle500Cue(call.id, map, role)) sound.PlayOneShot(new TargetInfo(cell, map));
            Record(call, role, "dispatched", source, cell);
        }
        static void Record(CallRecord call, string role, string stage, Vector3 source, IntVec3 cell)
        {
            if (!SDArgs.Native) return;
            if (evidence.Count >= 2048) evidence.RemoveRange(0,512);
            evidence.Add(new Observation { call=call.id,tick=SDService.Tick,role=role,stage=stage,physicalSource=source,audioCell=cell });
        }
        public static object Snapshot() => new { flybyDef=FlybyDef,incomingDef=IncomingDef,contactDef=ContactDef,impactDef=ImpactDef,
            impactInputLimit=ImpactInputLimit,inputGain=InputGain,events=SDArgs.Native?evidence.ToArray():Array.Empty<Observation>(),
            contactBodyPolicy="Complete original source media retained; native main-event action stops only contact BODY with50ms linear DSP fade. Separate300ms-delayed contact layer, incoming, flyby and explosion keep their remaining tails.",
            scope="Qualified nonlocalized recorded native events only; contact and delayed explosion remain distinct. No pilot voice. Source qualification and subjective approval are separate." };
        public static void Reset() { evidence.Clear(); issued.Clear(); issueOrder.Clear(); owner=null; }
    }
}
