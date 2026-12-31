using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // Current native hash_lookup binds A/B/stop/impact independently. A at
    // launch and B at this saved delayed request are RimWorld presentation,
    // not a claim about the unknown native1000-unit context field.
    public static class Orbital120Audio
    {
        public const int ApproachRequestDelayTicks = 45;
        public const int NativeBLeadSamples = 9600, StopFadeSamples = 4800;
        public const float InputGain = 1f;
        const int EvidenceLimit = 2048;
        public sealed class Observation
        {
            public string stage, reason;
            public int call, shell, projectile, tick;
        }
        static readonly List<Observation> evidence = new List<Observation>();
        public static IReadOnlyList<Observation> Events => evidence;
        public static object Snapshot() => new {
            nativeStartA = 717195759, nativeStartB = 1951566948,
            nativeStopB = 3195816067, nativeImpact = 3606156217,
            approachRequestDelayTicks = ApproachRequestDelayTicks,
            bEmbeddedLeadSamples = NativeBLeadSamples, stopFadeSamples = StopFadeSamples,
            clockPolicy = "new120v4 plan snapshots authored B request45ticks after actual successful launch; B asset already includes200ms; saved flags consumed before any admission",
            ownership = "one shell projectile identity per B contribution; stop rerenders only that contribution with100ms linear fade after bounded DSP write lead",
            nativeContextThresholdRecovered = false, inputGain = InputGain,
            events = SDArgs.Native ? evidence.ToArray() : Array.Empty<Observation>()
        };

        internal static void Fire(CallRecord call, int index, Map map)
        {
            OrbitalBarrageShot shot = call?.barrage?.shots.FirstOrDefault(item => item.index == index);
            if (!OrbitalBarrageProfiles.LightBattery(call?.kind) || shot == null || shot.fire120Issued) return;
            shot.fire120Issued = true; shot.fire120Tick = SDService.Tick;
            Observe("A_consumed", call, shot);
            if (!Live(call, shot, map) || !Audible(map, shot)) { Observe("A_context_denied", call, shot); return; }
            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail("SD_Orbital120Fire");
            if (sound == null) { Observe("A_def_missing", call, shot); return; }
            using (VanillaBarrageAudio.EnterOrbital120Cue(call.id, map, "Orbital120Fire", shot.index, shot.projectileId))
                Effects.PlayOrbitalCue("SD_Orbital120Fire", call, map);
        }

        internal static void Tick(CallRecord call, Map map)
        {
            if (!OrbitalBarrageProfiles.LightBattery(call?.kind) || call.barrage?.version != 4
                || call.barrage.approachDelayTicks < 0 || !OrbitalBarrages.ValidProfile(call)) return;
            foreach (OrbitalBarrageShot shot in call.barrage.shots)
            {
                if (shot.state != OrbitalBarrageShotState.InFlight || shot.approach120Issued || shot.stop120Issued || shot.launchTick < 0) continue;
                int due = shot.launchTick + call.barrage.approachDelayTicks;
                if (SDService.Tick < due) continue;
                // A late load/map return or denied context consumes the onset;
                // it never starts an already elapsed presentation cue.
                shot.approach120Issued = true; shot.approach120Tick = SDService.Tick;
                Observe("B_consumed", call, shot);
                if (SDService.Tick != due || !Live(call, shot, map) || !Audible(map, shot))
                { Observe("B_context_or_elapsed_denied", call, shot); continue; }
                SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail("SD_Orbital120Incoming");
                if (sound == null) { Observe("B_def_missing", call, shot); continue; }
                try
                {
                    using (VanillaBarrageAudio.EnterOrbital120Cue(call.id, map, "Orbital120Incoming", shot.index, shot.projectileId))
                        Effects.PlayOrbitalCue("SD_Orbital120Incoming", call, map);
                }
                catch (Exception error) { Log.Error("[SuperDestroyer]120 approach audio failed: " + error); }
            }
        }

        internal static void Terminal(CallRecord call, OrbitalBarrageShot shot, Map map, string reason)
        {
            if (!OrbitalBarrageProfiles.LightBattery(call?.kind) || shot == null || shot.stop120Issued) return;
            shot.stop120Issued = true; shot.stop120Tick = SDService.Tick;
            // An early physical intercept also permanently consumes the later B.
            shot.approach120Issued = true;
            // This boundary runs before native Impact/Destroy finishes. A
            // transient PCM/ownership failure must never suppress the physical
            // explosion, projectile cleanup or saved terminal reconciliation.
            try
            {
                Observe("B_stop_consumed", call, shot, reason);
                VanillaBarrageAudio.StopOrbital120Input(call.id, shot.index, shot.projectileId, map);
            }
            catch (Exception error) { Log.Error("[SuperDestroyer]120 terminal audio failed; physical terminal continues: " + error); }
        }

        static bool Live(CallRecord call, OrbitalBarrageShot shot, Map map)
        {
            SD380Shell projectile = shot.projectile as SD380Shell;
            return Current.Game != null && map != null && call.map == map && projectile != null
                && !projectile.Destroyed && projectile.Spawned && projectile.Map == map && projectile.scheduled
                && shot.state == OrbitalBarrageShotState.InFlight && projectile.thingIDNumber == shot.projectileId
                && projectile.shotIndex == shot.index && projectile.Visual?.callId == call.id;
        }
        static bool Audible(Map map, OrbitalBarrageShot shot) => map == Find.CurrentMap
            && Find.TickManager?.Paused != true && shot.destination.ToIntVec3().InBounds(map);
        static void Observe(string stage, CallRecord call, OrbitalBarrageShot shot, string reason = null)
        {
            if (SDArgs.Native && evidence.Count < EvidenceLimit) evidence.Add(new Observation {
                stage = stage, reason = reason, call = call.id, shell = shot.index,
                projectile = shot.projectileId, tick = SDService.Tick });
        }
        internal static void Reset() => evidence.Clear();
    }

    // Pure sample math shared by the owned runtime edit and offline controls.
    // Input arrays remain immutable. Raw sums retain all other contributions.
    internal static class Orbital120InputStopMath
    {
        internal static float Knee(float value)
        {
            float absolute = value < 0 ? -value : value;
            return absolute <= .9f ? value : (value < 0 ? -1f : 1f)
                * (.9f + .099f * (float)Math.Tanh((absolute - .9f) / .099f));
        }
        internal static float Fade(int sample, int first, int end) => sample < first ? 1f : sample >= end || end - first <= 1 ? 0f
            : 1f - (sample - first) / (float)Math.Max(1, end - first - 1);
        internal static float[] RemoveContribution(float[] rawSum, float[] input, int offset, float inputGain, int first, int end)
        {
            if (rawSum == null || input == null || offset < 0 || first < offset || end < first
                || first > offset + input.Length || end > offset + input.Length || offset + input.Length > rawSum.Length
                || float.IsNaN(inputGain) || float.IsInfinity(inputGain))
                throw new ArgumentException("Invalid owned120 stop extent.");
            int last = offset + input.Length;
            float[] write = new float[last - first];
            for (int sample = first; sample < last; sample++)
            {
                rawSum[sample] -= input[sample-offset] * inputGain * (1f - Fade(sample, first, end));
                write[sample-first] = Knee(rawSum[sample]);
            }
            return write;
        }
    }
}
