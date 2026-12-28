using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    public enum DestroyerAudioMotion { Idle, Departing, Cruising, Arriving }

    public struct TransportShipAudioPose
    {
        public ContractRecord contract;
        public Vector3 position;
        public bool moving;
        // Explicit conventional flight. A normal FTL arrival remains Idle;
        // its independent jump event is not a takeoff-engine admission.
        public DestroyerAudioMotion motion;
        public int motionStartTick;
        public bool expeditionDeparture, expeditionArrival;
        public int? jumpStartTick;
    }

    public sealed class TransportAudioSnapshot
    {
        public string key, role;
        public int owner, map;
        public float gain;
        public Vector3 position;
        public Sustainer sustainer;
    }

    // The optional expedition addon contributes presentation poses, never a
    // second entitlement or passenger owner. All sources remain native sounds.
    public static class TransportAudio
    {
        public const int MaximumLoops = 8;
        // Candidate adaptation: simulation ticks, conservative longest full grain.
        public const int LongestCreakTicks = 562;
        public static Func<Map, IEnumerable<TransportShipAudioPose>> ExtraShips;
        public static Func<IEnumerable<TransportShipAudioPose>> ExtraWorldShips;
        public static Action<Map> ExtraMapUpdate;
        public static event Action<string, TransportAudioSnapshot> Observed;
        static readonly Dictionary<string, TransportAudioSnapshot> loops = new Dictionary<string, TransportAudioSnapshot>();
        static readonly Dictionary<string, float> nearSince = new Dictionary<string, float>();
        static readonly HashSet<string> wanted = new HashSet<string>();
        static readonly AccessTools.FieldRef<Sustainer, GameObject> RootObject = AccessTools.FieldRefAccess<Sustainer, GameObject>("worldRootObject");
        static Game observedGame;
        static Map updatedMap;
        static int updatedFrame = -1, creakSequence;
        static float nextAnyCreak;
        static bool creakWasLive;
        public static int LiveLoops => loops.Count;
        public static int MaximumObservedLoops { get; private set; }
        public static TransportAudioSnapshot[] DebugSnapshot() => loops.Values.ToArray();

        public static bool CanHear(Map map) => Current.ProgramState == ProgramState.Playing
            && Current.Game != null && map != null && map == Find.CurrentMap
            && WorldRendererUtility.DrawingMap && Find.TickManager != null && !Find.TickManager.Paused;

        public static IntVec3 SoundCell(Map map, Vector3 position) => new IntVec3(
            Mathf.Clamp(Mathf.FloorToInt(position.x), 0, map.Size.x - 1), 0,
            Mathf.Clamp(Mathf.FloorToInt(position.z), 0, map.Size.z - 1));

        public static float CloseGain(Map map, Vector3 position, float hullHalfExtent)
        {
            if (map != Find.CurrentMap || Find.CameraDriver == null) return 0;
            Vector3 camera = Find.CameraDriver.MapPosition.ToVector3Shifted();
            float dx = Mathf.Max(0, Mathf.Abs(position.x - camera.x) - hullHalfExtent);
            float dz = Mathf.Max(0, Mathf.Abs(position.z - camera.z) - hullHalfExtent);
            float nearby = Mathf.InverseLerp(48f, 0f, Mathf.Sqrt(dx * dx + dz * dz));
            return nearby * Mathf.InverseLerp(64f, 28f, Find.CameraDriver.RootSize);
        }

        static void Notify(string stage, TransportAudioSnapshot row)
        {
            // Native fixtures can observe the real native owner/cursor/output.
            // Ordinary gameplay has no journal or per-frame reflection walk.
            if (Observed != null) Observed(stage, row);
        }

        public static void Maintain(string family, int owner, Map map, Vector3 position, string role, float gain)
        {
            if (!CanHear(map)) return;
            string key = family + ":" + map.uniqueID + ":" + owner;
            gain = Mathf.Clamp01(gain);
            if (gain <= .01f || string.IsNullOrEmpty(role)) return;
            SoundDef definition = DefDatabase<SoundDef>.GetNamedSilentFail(role);
            if (definition == null || !definition.sustain) return;
            wanted.Add(key);
            if (loops.TryGetValue(key, out TransportAudioSnapshot row)
                && (row.role != role || row.sustainer == null || row.sustainer.Ended))
            { Stop(key); row = null; }
            if (row == null)
            {
                if (loops.Count >= MaximumLoops) return;
                SoundInfo initial = SoundInfo.InMap(new TargetInfo(SoundCell(map, position), map), MaintenanceType.PerFrame);
                initial.volumeFactor = gain;
                Sustainer sound = definition.TrySpawnSustainer(initial);
                if (sound == null || sound.Ended) return;
                row = new TransportAudioSnapshot { key = key, role = role, owner = owner, map = map.uniqueID,
                    position = position, gain = gain, sustainer = sound };
                loops[key] = row;
                MaximumObservedLoops = Mathf.Max(MaximumObservedLoops, loops.Count);
                Notify("started", row);
            }
            SoundInfo info = SoundInfo.InMap(new TargetInfo(SoundCell(map, position), map), MaintenanceType.PerFrame);
            info.volumeFactor = gain;
            row.sustainer.info = info;
            // Cell-only native sustainers do not move their root automatically.
            // Update only this owned sustainer's root, not a pooled AudioSource.
            GameObject root = RootObject(row.sustainer);
            if (root != null) root.transform.position = position.WithY(0);
            row.position = position; row.gain = gain;
            row.sustainer.Maintain();
        }

        public static void Play(string role, Map map, Vector3 position, float gain = 1f, int owner = -1)
        {
            if (!CanHear(map) || gain <= .01f) return;
            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail(role);
            if (sound == null || sound.sustain) return;
            SoundInfo info = SoundInfo.InMap(new TargetInfo(SoundCell(map, position), map));
            info.volumeFactor = Mathf.Clamp01(gain);
            if (role == "SD_DestroyerCreak") HullCreakVoice.Begin(map, owner, position);
            try { sound.PlayOneShot(info); }
            finally { if (role == "SD_DestroyerCreak") HullCreakVoice.EndAdmission(); }
            Notify("one_shot", new TransportAudioSnapshot { key = "event:" + owner, role = role,
                owner = owner, map = map.uniqueID, position = position, gain = gain });
        }

        static void Stop(string key)
        {
            if (!loops.TryGetValue(key, out TransportAudioSnapshot row)) return;
            if (row.sustainer != null && !row.sustainer.Ended) row.sustainer.End();
            loops.Remove(key); Notify("ended", row);
        }

        public static void Reset()
        {
            HullCreakVoice.Reset("transport_reset");
            foreach (string key in loops.Keys.ToArray()) Stop(key);
            wanted.Clear(); nearSince.Clear(); observedGame = Current.Game;
            updatedFrame = -1; updatedMap = null; nextAnyCreak = 0;
            creakWasLive = false; creakSequence = 0;
        }

        public static void Update(Map map)
        {
            if (map != Find.CurrentMap) return;
            if (observedGame != Current.Game) { Reset(); MaximumObservedLoops = 0; }
            if (!CanHear(map)) { Reset(); return; }
            if (updatedMap != map)
            {
                foreach (string key in loops.Keys.ToArray()) Stop(key);
                HullCreakVoice.Reset("map_changed");
                nearSince.Clear(); nextAnyCreak = 0; creakWasLive = false;
                updatedMap = map; updatedFrame = -1;
            }
            if (updatedFrame == Time.frameCount) return;
            updatedFrame = Time.frameCount; wanted.Clear();
            var ships = ShipPoses(map);

            int now = SDService.Tick;
            float realtime = Time.realtimeSinceStartup;
            bool creakLive = HullCreakVoice.LiveCount != 0;
            if (creakWasLive && !creakLive)
            {
                // A complete finite recording supplies its own duration. Begin
                // the small quiet gap only when its real native voice finishes.
                creakSequence++;
                nextAnyCreak = realtime + .4f + ((creakSequence * 379 & int.MaxValue) % 801) / 1000f;
            }
            creakWasLive = creakLive;
            var closeShips = new List<TransportShipAudioPose>();
            var shipKeys = new HashSet<string>();
            foreach (TransportShipAudioPose pose in ships.Values.OrderBy(p => p.contract.id))
            {
                ContractRecord contract = pose.contract;
                float close = CloseGain(map, pose.position, ShipPresentation.HullSize * .5f);
                bool moving = pose.moving || pose.motion != DestroyerAudioMotion.Idle
                    || (contract.operationalTick >= 0 && now - contract.operationalTick < Effects.ArrivalShadowTicks);
                string key = map.uniqueID + ":" + contract.id;
                shipKeys.Add(key);
                if (close > .2f && !moving)
                {
                    closeShips.Add(pose);
                    if (!nearSince.ContainsKey(key)) nearSince[key] = realtime;
                }
                else nearSince.Remove(key);
            }
            foreach (string key in nearSince.Keys.ToArray()) if (!shipKeys.Contains(key)) nearSince.Remove(key);
            if (realtime >= nextAnyCreak && !creakLive)
                foreach (TransportShipAudioPose pose in closeShips.OrderByDescending(p => CloseGain(map, p.position, ShipPresentation.HullSize * .5f)))
                {
                    string key = map.uniqueID + ":" + pose.contract.id;
                    if (realtime - nearSince[key] < .4f) continue;
                    float gain = .65f * CloseGain(map, pose.position, ShipPresentation.HullSize * .5f);
                    Play("SD_DestroyerCreak", map, pose.position, gain, pose.contract.id);
                    creakWasLive = HullCreakVoice.LiveCount != 0;
                    // A missing/denied grain retries at a bounded rate.
                    nextAnyCreak = realtime + .4f;
                    break;
                }
            ExtraMapUpdate?.Invoke(map);
            foreach (string key in loops.Keys.ToArray()) if (!wanted.Contains(key)) Stop(key);
        }

        internal static Dictionary<int, TransportShipAudioPose> ShipPoses(Map map)
        {
            var ships = new Dictionary<int, TransportShipAudioPose>();
            if (SDService.Registry != null)
                foreach (ContractRecord contract in SDService.Registry.contracts)
                    if (contract.map == map && Effects.ShipVisible(contract))
                        ships[contract.id] = new TransportShipAudioPose { contract = contract,
                            position = ShipPresentation.RenderCenter(contract, map), moving = contract.state == ContractState.Withdrawing,
                            motion = contract.state == ContractState.Withdrawing ? DestroyerAudioMotion.Departing : DestroyerAudioMotion.Idle,
                            motionStartTick = contract.departureTick };
            if (ExtraShips != null)
                foreach (TransportShipAudioPose pose in ExtraShips(map))
                    if (pose.contract != null) ships[pose.contract.id] = pose;

            return ships;
        }
    }

    public sealed class MapComponent_SDTransportAudio : MapComponent
    {
        public MapComponent_SDTransportAudio(Map map) : base(map) { }
        public override void MapComponentUpdate() => TransportAudio.Update(map);
        public override void MapRemoved() { if (map == Find.CurrentMap) TransportAudio.Reset(); }
    }
    [HarmonyPatch(typeof(Effects), nameof(Effects.ResetAudio))]
    static class SDTransportAudioResetPatch { static void Postfix() { TransportAudio.Reset(); EngineVoice.Reset(); HellpodFlightAudio.Reset(); } }
    [HarmonyPatch(typeof(SoundRoot), nameof(SoundRoot.Update))]
    static class SDTransportAudioContextPatch
    {
        static void Postfix()
        {
            EngineVoice.Update();
            HellpodFlightAudio.Update();
            if ((TransportAudio.LiveLoops != 0 || HullCreakVoice.LiveCount != 0) && !TransportAudio.CanHear(Find.CurrentMap)) TransportAudio.Reset();
        }
    }

    // Independent finite loader: no extension of the existing approved combat
    // clip set and no fallback to unqualified streamed imports.
    public sealed class AudioGrain_SDTransport : AudioGrain_Clip
    {
        static readonly Dictionary<string, AudioClip> clips = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> roles = new HashSet<string>(new[] {
            "PelicanEngineMain", "PelicanEngineDetail", "PelicanLanding", "PelicanRampOpen", "PelicanTakeoffShort",
            "DestroyerMotionStart", "DestroyerMotionSustain", "DestroyerMotionStop", "DestroyerIdle",
            "DestroyerHull01", "DestroyerHull02", "DestroyerHull03", "DestroyerHull04", "DestroyerHull05",
            "DestroyerHull06", "DestroyerHull07", "DestroyerHull08", "DestroyerHull09", "DestroyerHull10",
            "DestroyerHull11", "DestroyerHull12", "DestroyerHull13", "DestroyerHull14", "DestroyerHull15", "DestroyerHull16"
        }.Concat(Enumerable.Range(1, 17).Select(i => "PelicanJetA" + i.ToString("00")))
            .Concat(Enumerable.Range(1, 9).Select(i => "PelicanJetB" + i.ToString("00"))), StringComparer.Ordinal);
        public static string OwnedPath(string relative)
        {
            const string prefix = "Transport/";
            if (SDMod.Content == null || relative == null || !relative.StartsWith(prefix, StringComparison.Ordinal)
                || !roles.Contains(relative.Substring(prefix.Length))) throw new InvalidOperationException("Unqualified transport clip: " + relative);
            return OwnedContent.PathFor("Sounds/" + relative + ".wav");
        }
        public static AudioClip LoadOwned(string relative)
        {
            string path = OwnedPath(relative);
            if (!clips.TryGetValue(path, out AudioClip clip) || clip == null)
            {
                clip = AudioClip.LoadFromMemory(File.ReadAllBytes(path), "SDTransport_" + Path.GetFileNameWithoutExtension(path));
                if (clip == null) throw new InvalidOperationException("Transport clip failed to decode: " + relative);
                clips[path] = clip;
            }
            return clip;
        }
        public override IEnumerable<ResolvedGrain> GetResolvedGrains()
        { yield return new ResolvedGrain_Clip(LoadOwned(clipPath)); }
    }
}
