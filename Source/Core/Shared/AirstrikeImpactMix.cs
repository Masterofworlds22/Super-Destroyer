using System;
using UnityEngine;

namespace SuperDestroyer
{
    // One full recording carries the rumble. Later contacts contribute their own
    // transients without restarting another copy of the same distant reflections.
    internal static class AirstrikeImpactMix
    {
        internal const float BedGain = 1.86f;
        const int Takes = 7;
        // Each row describes one of the five follow-up contacts. The last hit
        // gets a lower, longer body. The filter softens alternate sharp cracks.
        static readonly float[] speed = { .95f, 1.06f, .89f, 1.09f, .89f };
        static readonly float[] gain = { 1.18f, 1.42f, 1.50f, .91f, 1.72f };
        static readonly float[] filter = { .20f, 1f, .12f, .28f, 1f };
        static readonly float[,][] accents = new float[Takes * 2, 5][];

        // The seven recordings form a prime-sized pool. A nonzero stride
        // visits each once, even with out-of-order impacts or a mid-pass load.
        // Never draw from the gameplay RNG or move a projectile's audio cue.
        internal static AudioClip Select(int call, int shot, string role, AudioClip fallback, out int take)
        {
            take = -1;
            if (role == "AirstrikeImpact")
                return Contact(call, shot, SDService.Registry?.GetCall(call)?.kind == StratagemKind.EagleNapalm, out take);

            // The same cannon still fires. Only its incoming and impact recordings
            // differ. Keep the mixer's per-projectile fade and 30-input limit.
            if ((role != "Orbital120Incoming" && role != "Orbital120Impact")
                || SDService.Registry?.GetCall(call)?.kind != StratagemKind.OrbitalNapalm) return fallback;
            uint index = unchecked((uint)call * 2654435761u + (uint)shot * 3u) % 5;
            string bank = role == "Orbital120Incoming" ? "NapalmIncoming0" : "NapalmImpact0";
            return AudioGrain_SDClip.ResidentClip("SuperDestroyer/" + bank + (index + 1));
        }

        static AudioClip Contact(int call, int shot, bool incendiary, out int take)
        {
            uint hash = unchecked((uint)call * 2654435761u);
            int start = (int)((hash >> 14) % Takes);
            int step = 1 + (int)(hash % (Takes - 1));
            take = (start + (int)((uint)shot % Takes) * step) % Takes;
            string bank = incendiary ? "EagleNapalmImpact0" : "AirstrikeImpact0";
            int variant = take + 1;
            if (incendiary) take += Takes;
            return AudioGrain_SDClip.ResidentClip("SuperDestroyer/" + bank + variant);
        }

        // Source PCM is shared with the resident cache and must stay immutable.
        // Cache only the short accents, at most 35 mono buffers per bank (2.21 MiB each).
        internal static float[] Prepare(int take, float[] source, int previous)
        {
            if (previous == 0 || source == null || previous > speed.Length) return source;
            int row = previous - 1;
            if (accents[take, row] != null) return accents[take, row];

            // 48 kHz. Smoothly release after 74 ms, reaching silence by
            // 270 ms (640 ms for the final hit). Resample this input only.
            const int hold = 3552;
            int count = previous == 5 ? 30720 : 12960;
            float[] result = new float[count];
            float low = 0f;
            for (int i = 0; i < count; i++)
            {
                float position = i * speed[row];
                int j = (int)position;
                if (j + 1 >= source.Length) break;
                float sample = source[j] + (source[j + 1] - source[j]) * (position - j);
                low += filter[row] * (sample - low);
                float t = Math.Max(0, i - hold) / (float)(count - 1 - hold);
                result[i] = low * gain[row] * (1f - t * t * (3f - 2f * t));
            }
            return accents[take, row] = result;
        }
    }
}
