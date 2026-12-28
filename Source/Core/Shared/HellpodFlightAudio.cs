using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // A pod's map cell is its destination for the entire fall. Move a private
    // source with the visible capsule, independently of the ship and impact cues.
    public static class HellpodFlightAudio
    {
        sealed class Voice
        {
            public Thing pod;
            public AudioSource source;
            public int lastTick, impact;
        }
        const int MaxVoices = 12;
        static readonly List<Voice> active = new List<Voice>(MaxVoices);

        public static void Maintain(Thing pod, int launch, int impact)
        {
            int tick = SDService.Tick, age = tick - launch, left = impact - tick;
            if (launch < 0 || age < 0) return;
            Voice voice = null;
            for (int i = active.Count - 1; i >= 0; i--)
                if (active[i].pod == pod)
                {
                    if (left <= 0) { End(i); return; }
                    voice = active[i];
                    break;
                }
            if (left <= 0 || !TransportAudio.CanHear(pod.Map)) return;
            Vector3 position = pod.DrawPos.Yto0();
            if (voice == null)
            {
                if (active.Count >= MaxVoices) return;
                AudioClip clip = AudioGrain_SDClip.ResidentClip("SuperDestroyer/HellpodFlight");
                GameObject root = new GameObject("SD_HellpodFlight_" + pod.thingIDNumber);
                UnityEngine.Object.DontDestroyOnLoad(root);
                AudioSource source = root.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.loop = true;
                source.pitch = 1;
                source.dopplerLevel = 0;
                source.spatialBlend = 1;
                source.rolloffMode = AudioRolloffMode.Linear;
                source.minDistance = 25;
                source.maxDistance = 250;
                source.clip = clip;
                source.volume = 0;
                root.transform.position = position;
                // Resume inside the rush after a load or map switch. Stagger
                // overlapping drops to keep identical waveforms out of phase.
                float offset = age / 60f + (pod.thingIDNumber & 7) * .083f;
                source.SeekFrame((int)(offset * clip.frequency) % clip.samples);
                source.Play();
                voice = new Voice { pod = pod, source = source };
                active.Add(voice);
            }
            voice.lastTick = tick;
            voice.impact = impact;
            voice.source.transform.position = position;
            // Build under the launch pair. Leave room for the final whistle
            // on delivery pods and hand the last few ticks to the impact.
            float gain = Mathf.Lerp(.08f, .47f, Mathf.SmoothStep(0, 1, age / 37f));
            if (pod is Thing_SDSentryDelivery) gain *= Mathf.Lerp(.78f, 1f, Mathf.InverseLerp(26, 45, left));
            voice.source.volume = gain * Mathf.Clamp01(left / 5f) * Prefs.VolumeGame / Mathf.Sqrt(active.Count);
        }

        static void End(int index)
        {
            AudioSource source = active[index].source;
            active.RemoveAt(index);
            if (source == null) return;
            source.Stop();
            source.clip = null;
            UnityEngine.Object.Destroy(source.gameObject);
        }

        // Also retire a cancelled or despawned pod that will never tick again.
        internal static void Update()
        {
            if (active.Count == 0) return;
            if (Current.Game == null) { Reset(); return; }
            int tick = SDService.Tick;
            for (int i = active.Count - 1; i >= 0; i--)
            {
                Voice v = active[i];
                if (!v.pod.Spawned || !TransportAudio.CanHear(v.pod.Map) || tick >= v.impact
                    || tick < v.lastTick || tick > v.lastTick + 1 || v.source == null)
                    End(i);
            }
        }

        internal static void Reset()
        {
            while (active.Count > 0) End(active.Count - 1);
        }
    }
}
