using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;

namespace SuperDestroyer
{
    // Finite resident source pool. The common gain is baked into the16 owned
    // WAVs; native delays and the authored new-call advance stay separate.
    // Per-call shuffled variation is authored rather than an HD2 live mixer.
    internal static class Orbital380IncomingPool
    {
        public const double SourceGain = 4.049432992341456;
        public const int LegacyV2PresentationAdvanceSamples = 28800;
        public const int PresentationAdvanceSamples = 43200;
        const int AvoidRepeat = 3;
        static readonly string[] Families = { "G1", "G2", "G3" };
        static readonly int[] Leads = { 57600, 43200, 67200 };
        static readonly int[] GroupIds = { 279902425, 771445237, 1061045286 };
        static readonly int[][] Media = {
            new[] { 876981405, 274833177, 551743021, 415321394 },
            new[] { 703314528, 344911197, 428088150, 119389814, 775406058, 31389174 },
            new[] { 27103544, 415950180, 874953246, 347691022, 447966014, 866012595 }
        };
        static readonly Dictionary<string, string> NativeMonoHashes = new Dictionary<string, string>();

        sealed class ShuffleBag
        {
            readonly System.Random random;
            readonly int size;
            readonly List<int> remaining = new List<int>();
            readonly Queue<int> previous = new Queue<int>();
            public ShuffleBag(int size, int seed) { this.size = size; random = new System.Random(seed); }
            public int Next()
            {
                if (remaining.Count == 0) for (int i = 0; i < size; i++) remaining.Add(i);
                // Exhaust every bag while excluding the preceding3 choices,
                // including choices on the other side of a bag boundary.
                int[] eligible = remaining.Where(i => !previous.Contains(i)).ToArray();
                if (eligible.Length == 0) throw new InvalidOperationException("380 incoming shuffle bag cannot satisfy avoid-repeat3.");
                int selected = eligible[random.Next(eligible.Length)];
                remaining.Remove(selected); previous.Enqueue(selected);
                if (previous.Count > AvoidRepeat) previous.Dequeue();
                return selected;
            }
        }

        public sealed class Cue
        {
            public float[] pcm;
            public OrbitalBarrageAudio.Observation observation;
        }

        static string Role(int group, int index)
            => "Orbital380Incoming" + Families[group] + "_" + (index + 1).ToString("00");

        // Replaying this tiny deterministic selection from0 means the choice
        // is independent of audible admission and of save/load. Neither
        // Verse.Rand nor Unity's global random state is touched.
        static int[] Select(int callId, int shellIndex)
        {
            if (shellIndex < 0 || shellIndex >= OrbitalBarrages.ShotCount)
                throw new ArgumentOutOfRangeException(nameof(shellIndex));
            var bags = Media.Select((pool, group) => new ShuffleBag(pool.Length,
                unchecked(callId * 1103515245 + GroupIds[group] * 397 + 480003803))).ToArray();
            int[] selected = new int[Media.Length];
            for (int shell = 0; shell <= shellIndex; shell++)
                for (int group = 0; group < bags.Length; group++) selected[group] = bags[group].Next();
            return selected;
        }

        public static object Snapshot() => new {
            sourceGain = SourceGain, gainAlreadyInResidentFiles = true, avoidRepeat = AvoidRepeat,
            nativePcmByteOrder = BitConverter.IsLittleEndian ? "little-endianFloat32" : "big-endianFloat32",
            policy = "authored per-call deterministic shuffled bags; no globalRand mutation; recompute by shell index after load",
            exactLiveMixClaimed = false,
            groups = Families.Select((family, index) => new {
                family, group = GroupIds[index], nativeLeadSamples = Leads[index],
                leadSamples = Leads[index] - PresentationAdvanceSamples, media = Media[index],
                roles = Enumerable.Range(0, Media[index].Length).Select(i => Role(index, i)).ToArray()
            }).ToArray()
        };

        static string PcmHash(float[] pcm)
        {
            byte[] bytes = new byte[pcm.Length * sizeof(float)];
            Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
            using (SHA256 hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        public static Cue Compose(int callId, int shellIndex, Vector3 source, Vector3 target, int advanceSamples = 0)
        {
            if (advanceSamples < 0 || advanceSamples > Leads.Min()) throw new ArgumentOutOfRangeException(nameof(advanceSamples));
            int[] leads = Leads.Select(value => value - advanceSamples).ToArray();
            int[] selected = Select(callId, shellIndex);
            float[][] parts = new float[Media.Length][];
            var observation = new OrbitalBarrageAudio.Observation {
                stage = "selected", call = callId, shell = shellIndex, tick = SDService.Tick,
                source = source, target = target, families = (string[])Families.Clone(),
                media = new int[Media.Length], leadSamples = leads, sourceFrames = new int[Media.Length],
                sourcePcmSha256 = NativeRun.Active ? new string[Media.Length] : null
            };
            int frames = 0;
            for (int group = 0; group < selected.Length; group++)
            {
                string role = Role(group, selected[group]);
                AudioClip clip = AudioGrain_SDClip.ResidentClip("SuperDestroyer/" + role);
                parts[group] = StratagemImpactAudio.ResidentMono(clip);
                if (parts[group] == null) throw new InvalidOperationException("Cannot read complete resident380 source: " + role);
                observation.media[group] = Media[group][selected[group]];
                observation.sourceFrames[group] = parts[group].Length;
                if (NativeRun.Active)
                {
                    if (!NativeMonoHashes.TryGetValue(role, out string sourceHash))
                        NativeMonoHashes[role] = sourceHash = PcmHash(parts[group]);
                    observation.sourcePcmSha256[group] = sourceHash;
                }
                frames = Math.Max(frames, leads[group] + parts[group].Length);
            }
            float[] cue = new float[frames];
            for (int group = 0; group < parts.Length; group++)
                for (int i = 0; i < parts[group].Length; i++) cue[leads[group] + i] += parts[group][i];
            observation.variant = "Orbital380Incoming_G1-" + observation.media[0]
                + "_G2-" + observation.media[1] + "_G3-" + observation.media[2];
            observation.pcmFrames = cue.Length;
            if (NativeRun.Active)
            {
                foreach (float value in cue) observation.pcmPeak = Mathf.Max(observation.pcmPeak, Mathf.Abs(value));
                observation.pcmSha256 = PcmHash(cue);
            }
            return new Cue { pcm = cue, observation = observation };
        }
    }
}
