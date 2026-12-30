using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Verse;
using Verse.Sound;
using Waylith.Audio;

namespace SuperDestroyer
{
    // Waylith exposes a frame-backed time in seconds. Convert using the playing
    // clip's actual frequency, keeping all existing mix and flight clocks in frames.
    internal static class AudioFrameClock
    {
        internal static int PlaybackFrame(this AudioSource source)
            => source.clip == null ? 0 : Mathf.RoundToInt(source.time * source.clip.frequency);

        internal static void SeekFrame(this AudioSource source, int frame)
            => source.time = frame / (float)source.clip.frequency;
    }

    // AudioClip.Create allocates a native PCM handle on Waylith. The stock
    // clip has no finalizer, and Object.Destroy calls Dispose only on assets
    // implementing IDisposable. Give only our transient mono mixes an owner.
    internal sealed class OwnedMixClip : AudioClip, IDisposable
    {
        IAudioSound handle;
        OwnedMixClip(IAudioSound handle) : base(handle) { this.handle = handle; }

        internal static OwnedMixClip Mono(string name, int frames, int rate)
        {
            var pcm = AudioBackend.Current.LoadSoundFromPcm16(new byte[checked(frames * 2)], 1, rate);
            return new OwnedMixClip(pcm) { name = name };
        }

        public void Dispose()
        {
            var sound = handle;
            handle = null;
            sound?.Release();
        }

        // Stop also detaches a paused voice. Setting clip = null alone leaves
        // the backend voice holding its sound. Never stop a recycled source.
        internal static void Retire(AudioClip clip, AudioSource source, SampleOneShot sample)
        {
            if (!(clip is OwnedMixClip) || clip == null) return;
            if (source != null && source.clip == clip)
            {
                if (sample?.source != source) return;
                var playing = Find.SoundRoot?.oneShotManager?.PlayingOneShots;
                if (playing != null)
                    foreach (var other in playing)
                        if (other != sample && other.source == source) return;
                source.Stop();
                source.clip = null;
            }
            UnityEngine.Object.Destroy(clip);
        }
    }

    // The composers read complete resident PCM. Load only the explicit owned
    // WAVs without streaming, preserving channel count and native playback.
    public sealed class AudioGrain_SDClip : AudioGrain_Clip
    {
        static readonly Dictionary<string, AudioClip> Clips = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> Roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "FTLArrival", "FTLArrival02", "FTLArrival03", "FTLArrival04", "PrecisionFire", "PrecisionIncoming", "PrecisionImpact",
            "FTLArrivalPitchLow", "FTLArrivalPitchLowMid", "FTLArrivalPitchHighMid", "FTLArrivalPitchHigh",
            "GatlingFire", "GatlingIncoming", "GatlingIncomingEvent", "GatlingMuzzleEvent", "GatlingImpact", "GatlingImpact02", "GatlingSustain",
            "Orbital380Incoming",
            "Orbital380IncomingG1_01", "Orbital380IncomingG1_02", "Orbital380IncomingG1_03", "Orbital380IncomingG1_04",
            "Orbital380IncomingG2_01", "Orbital380IncomingG2_02", "Orbital380IncomingG2_03", "Orbital380IncomingG2_04", "Orbital380IncomingG2_05", "Orbital380IncomingG2_06",
            "Orbital380IncomingG3_01", "Orbital380IncomingG3_02", "Orbital380IncomingG3_03", "Orbital380IncomingG3_04", "Orbital380IncomingG3_05", "Orbital380IncomingG3_06",
            "Orbital380Impact01", "Orbital380Impact02", "Orbital380Impact03", "Orbital380Impact04", "Orbital380Impact05", "Orbital380Impact06",
            "Orbital380Impact07", "Orbital380Impact08", "Orbital380Impact09", "Orbital380Impact10", "Orbital380Impact11", "Orbital380Impact12",
            "Orbital380Impact13", "Orbital380Impact14", "Orbital380Impact15", "Orbital380Impact16", "Orbital380Impact17", "Orbital380Impact18",
            "Orbital120Fire01", "Orbital120Fire02", "Orbital120Fire03", "Orbital120Fire04", "Orbital120Fire05",
            "Orbital120Incoming01", "Orbital120Incoming02", "Orbital120Incoming03", "Orbital120Incoming04", "Orbital120Incoming05",
            "Orbital120Impact01", "Orbital120Impact02", "Orbital120Impact03", "Orbital120Impact04", "Orbital120Impact05",
            "Orbital120Impact06", "Orbital120Impact07", "Orbital120Impact08", "Orbital120Impact09", "Orbital120Impact10",
            "Orbital120Impact11", "Orbital120Impact12", "Orbital120Impact13",
            "LaserStart", "LaserSustain", "LaserEnd", "EagleGun", "EagleGun02", "EagleGun03", "EagleGun04", "EagleImpact", "EagleFlyby",
            "AirstrikeImpact01", "AirstrikeImpact02", "AirstrikeImpact03", "AirstrikeImpact04", "AirstrikeImpact05", "AirstrikeImpact06", "AirstrikeImpact07",
            "AirstrikeIncoming01", "AirstrikeIncoming02", "AirstrikeIncoming03", "AirstrikeFlyby01", "AirstrikeFlyby02", "AirstrikeFlyby03",
            "Eagle500Flyby01", "Eagle500Flyby02", "Eagle500Flyby03",
            "Eagle500Incoming01", "Eagle500Incoming02", "Eagle500Incoming03", "Eagle500Incoming04",
            "Eagle500Contact01", "Eagle500Contact02", "Eagle500Contact03", "Eagle500Contact04",
            "Eagle500ContactTail01", "Eagle500Impact01", "Eagle500Impact02", "Eagle500Impact03", "Eagle500Impact04",
            "CodeTick", "CodeUp", "CodeDown", "CodeLeft", "CodeRight", "CodeComplete",
            "CodeIncorrect", "BallThrow", "CodeStart", "BeaconLand", "Beacon",
            "SentryPodLaunch", "SentryPodLaunch02", "SentryPodLaunch03", "SentryPodLaunch04", "HellpodFlight",
            "SentryDropIncoming", "SentryDropImpact", "SentryDeploy", "SentryGatlingDeploy", "SentryRetract",
            "RelayStart", "RelayStop", "RelayBreak",
            "SentryGatlingSpinUp", "SentryGatlingSustain", "SentryGatlingSpinDown",
            "SentryMachineGunShotA", "SentryMachineGunShotB", "SentryMachineGunShotC", "SentryMachineGunShotD",
            "SentryMachineGunReleaseA", "SentryMachineGunReleaseB", "SentryMachineGunReleaseC", "SentryMachineGunReleaseD",
            "SentryAutocannonShot", "SentryAutocannonShot02", "SentryAutocannonShot03", "SentryAutocannonShot04",
            "SentryRocketShot", "SentryRocketShot02", "SentryRocketShot03", "SentryRocketShot04", "SentryRocketShot05",
            "SentryAutocannonImpact", "SentryAutocannonImpact02", "SentryAutocannonImpact03", "SentryAutocannonImpact04",
            "SentryRocketImpact", "SentryLidEject"
        };
        static readonly HashSet<string> EquipmentRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "EquipmentExtend01", "EquipmentExtend02", "EquipmentExtend03", "EquipmentExtend04",
            "EquipmentRetract01", "EquipmentRetract02", "EquipmentRetract03", "EquipmentRetract04",
            "ResupplyExtend01", "ResupplyExtend02", "ResupplyExtend03", "ResupplyExtend04",
            "ResupplyRetract01", "ResupplyRetract02", "ResupplyRetract03", "ResupplyRetract04",
            "ResupplyPickup01", "ResupplyPickup02", "ResupplyPickup03", "ResupplyPickup04"
        };

        public override IEnumerable<ResolvedGrain> GetResolvedGrains()
        {
            yield return new ResolvedGrain_Clip(ResidentClip(clipPath));
        }

        // Shared with the finite 380 source-pool composer. Only explicit owned
        // roles pass OwnedPath; generated cues never enter this resident cache.
        internal static AudioClip ResidentClip(string relative)
        {
            string path = OwnedPath(relative);
            if (!Clips.TryGetValue(path, out AudioClip clip) || clip == null)
            {
                clip = AudioClip.LoadFromMemory(File.ReadAllBytes(path), Path.GetFileNameWithoutExtension(path));
                if (clip == null) throw new InvalidOperationException("Cannot resolve resident Super Destroyer clip: " + relative);
                Clips[path] = clip;
            }
            return clip;
        }

        public static string OwnedPath(string relative)
        {
            string normalized = relative?.Replace('\\', '/');
            bool equipment = normalized != null && normalized.StartsWith("Equipment/", StringComparison.Ordinal);
            string prefix = equipment ? "Equipment/" : "SuperDestroyer/";
            var roles = equipment ? EquipmentRoles : Roles;
            if (SDMod.Content == null || normalized == null || !normalized.StartsWith(prefix, StringComparison.Ordinal)
                || !roles.Contains(normalized.Substring(prefix.Length)))
                throw new InvalidOperationException("Resident effect grain is outside the finite project clip set: " + relative);
            return OwnedContent.PathFor("Sounds/" + normalized + ".wav");
        }
    }
}
