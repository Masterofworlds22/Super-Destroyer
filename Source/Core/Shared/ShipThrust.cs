using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public enum ShipThrustMode { Idle, Ftl, Accelerating, Cruising, Braking }

    // Display-only analytic phase envelopes. No observed transform velocity,
    // simulation Rand, audio control or new persistent clock is involved.
    public static class ShipThrust
    {
        public const float IdlePower = .07f, CruisePower = .15f, AccelerationPower = 1f;
        public const int RiseTicks = 18, FallTicks = 30, DepartureTicks = 480;
        // Home arrival and older saves retain the original two-part easing.
        public const int ArrivalTicks = 180, ArrivalAccelerationTicks = ArrivalTicks / 2;
        public readonly struct Pose
        {
            public readonly ShipThrustMode mode;
            public readonly DestroyerAudioMotion motion;
            public readonly int startTick, ageTicks;
            public readonly float power;
            public readonly bool ftlHardIdle, outbound, inbound;
            public Pose(ShipThrustMode mode, DestroyerAudioMotion motion, int startTick, int ageTicks, float power, bool ftlHardIdle, bool outbound = false, bool inbound = false)
            { this.mode = mode; this.motion = motion; this.startTick = startTick; this.ageTicks = ageTicks; this.power = power; this.ftlHardIdle = ftlHardIdle; this.outbound = outbound; this.inbound = inbound; }
        }
        static Game owner;
        static Map cachedMap;
        static int cachedTick = int.MinValue;
        static Dictionary<int, TransportShipAudioPose> cached;
        static bool refreshing;
        readonly struct Identity
        {
            public readonly ContractRecord contract;
            public readonly int operational, departure;
            public readonly ContractState state;
            public Identity(ContractRecord c) { contract = c; operational = c.operationalTick; departure = c.departureTick; state = c.state; }
            public bool Matches(ContractRecord c) => ReferenceEquals(contract, c) && operational == c.operationalTick && departure == c.departureTick && state == c.state;
        }
        static readonly Dictionary<int, Identity> identities = new Dictionary<int, Identity>();

        // This existing bridge is already used by the audio system. Capture
        // its completed dictionary; no extra per-hull iterator/material/cache
        // allocation is added. A first draw or new tick self-refreshes when the
        // audio update has not yet published the current saved phase.
        internal static void ObserveBridge(Map map, Dictionary<int, TransportShipAudioPose> poses)
        {
            owner = Current.Game; cachedMap = map; cachedTick = SDService.Tick; cached = poses;
            identities.Clear();
            foreach (var pair in poses) if (pair.Value.contract != null) identities[pair.Key] = new Identity(pair.Value.contract);
        }
        public static void RefreshBridge(Map map)
        {
            if (refreshing || map == null || Current.Game == null) return;
            refreshing = true;
            try { ObserveBridge(map, TransportAudio.ShipPoses(map)); }
            finally { refreshing = false; }
        }
        public static void Reset()
        { owner = null; cachedMap = null; cachedTick = int.MinValue; cached = null; refreshing = false; identities.Clear(); }
        public static float EvaluatePhase(DestroyerAudioMotion motion, int startTick, int tick)
        {
            if (startTick < 0 || tick < startTick) return IdlePower;
            int age = tick - startTick;
            if (motion == DestroyerAudioMotion.Departing)
            {
                if (age > DepartureTicks)
                    return Mathf.Lerp(AccelerationPower, IdlePower, Ease((age - DepartureTicks) / (float)FallTicks));
                return Mathf.Lerp(IdlePower, AccelerationPower, Ease(age / (float)RiseTicks));
            }
            if (motion == DestroyerAudioMotion.Arriving)
            {
                // The existing180-tick SmoothStep ingress accelerates during
                // its first half and brakes during the second. Main aft thrust
                // tapers at that saved midpoint, rather than following hover.
                float rise = Ease(age / (float)RiseTicks);
                float fall = 1f - Ease((age - ArrivalAccelerationTicks) / (float)FallTicks);
                return Mathf.Lerp(IdlePower, AccelerationPower, rise * fall);
            }
            if (motion == DestroyerAudioMotion.Cruising)
                return Mathf.Lerp(IdlePower, CruisePower, Ease(age / (float)RiseTicks));
            return IdlePower;
        }
        static float Ease(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }
        public static float PowerFor(ContractRecord contract, Map map) => SampleFor(contract, map, SDService.Tick).power;
        public static float PowerFor(ContractRecord contract, Map map, int tick) => SampleFor(contract, map, tick).power;
        public static Pose SampleFor(ContractRecord contract, Map map, int tick)
        {
            if (contract == null) return new Pose(ShipThrustMode.Idle, DestroyerAudioMotion.Idle, -1, 0, IdlePower, false);
            if (owner != Current.Game) Reset();
            bool refreshed = false;
            if (cachedMap != map || cachedTick != SDService.Tick || cached == null)
            { RefreshBridge(map); refreshed = true; }
            if (!refreshed && (!identities.TryGetValue(contract.id, out Identity stamp) || !stamp.Matches(contract))) RefreshBridge(map);
            DestroyerAudioMotion motion = DestroyerAudioMotion.Idle;
            int start = -1, jump = contract.operationalTick;
            // Object identity is mandatory: a former addon proxy's phase must
            // never override a different main contract with the same numericID.
            if (owner == Current.Game && cachedMap == map && cachedTick == SDService.Tick && cached != null
                && identities.TryGetValue(contract.id, out Identity currentStamp) && currentStamp.Matches(contract)
                && cached.TryGetValue(contract.id, out TransportShipAudioPose pose) && ReferenceEquals(pose.contract, contract))
            {
                motion = pose.motion; start = pose.motionStartTick; jump = pose.jumpStartTick ?? jump;
                if (pose.expeditionArrival && motion == DestroyerAudioMotion.Arriving && tick >= start && tick < start + ArrivalTicks)
                {
                    int elapsed = tick - start;
                    return new Pose(elapsed < ExpeditionArrival.CoastTicks ? ShipThrustMode.Cruising : ShipThrustMode.Braking,
                        motion, start, elapsed, Mathf.Lerp(IdlePower, AccelerationPower, ExpeditionArrival.Drive(elapsed)),
                        false, inbound: true);
                }
                // The physical proxy's departureTick is shared by the fleet.
                // Use the individual engine start even on a reloaded flight.
                if (pose.expeditionDeparture && motion == DestroyerAudioMotion.Departing)
                {
                    int elapsed = Mathf.Max(0, tick - start);
                    float power = Mathf.Lerp(IdlePower, AccelerationPower, ExpeditionDeparture.Throttle(elapsed));
                    return new Pose(tick < start ? ShipThrustMode.Idle : ShipThrustMode.Accelerating,
                        motion, start, elapsed, power, false, true);
                }
            }
            if (contract.departureTick >= 0
                && (contract.state == ContractState.Withdrawing || contract.state == ContractState.Terminated))
            { motion = DestroyerAudioMotion.Departing; start = contract.departureTick; }
            if (motion == DestroyerAudioMotion.Idle && jump >= 0 && tick >= jump && tick < jump + FtlArrival.GlowTicks)
                return new Pose(ShipThrustMode.Ftl, motion, jump, tick - jump, IdlePower, true);
            int age = start < 0 ? 0 : Mathf.Max(0, tick - start);
            ShipThrustMode mode = motion == DestroyerAudioMotion.Departing ? ShipThrustMode.Accelerating
                : motion == DestroyerAudioMotion.Arriving ? (age < ArrivalAccelerationTicks ? ShipThrustMode.Accelerating : ShipThrustMode.Braking)
                : motion == DestroyerAudioMotion.Cruising ? ShipThrustMode.Cruising : ShipThrustMode.Idle;
            return new Pose(mode, motion, start, age, EvaluatePhase(motion, start, tick), false);
        }
    }

    [HarmonyPatch(typeof(TransportAudio), "ShipPoses")]
    static class ShipThrust_ExistingMotionBridge
    {
        static void Postfix(Map map, Dictionary<int, TransportShipAudioPose> __result)
            => ShipThrust.ObserveBridge(map, __result);
    }
    [HarmonyPatch(typeof(Effects), nameof(Effects.ResetAudio))]
    static class ShipThrust_ContextCleanup
    {
        static void Postfix() => ShipThrust.Reset();
    }
}
