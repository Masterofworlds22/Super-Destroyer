using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // The aircraft owns nine inert canisters. At the fuse each one relinquishes
    // its saved shot slot to eight independently saved explosive projectiles.
    internal static class EagleCluster
    {
        internal const string CarrierDef = "SD_ClusterCanister", PayloadDef = "SD_ClusterRound";
        internal const int Count = 9, Rounds = 8, FuseTicks = 21, FirstHit = FuseTicks + 19;
        const int Interval = EagleAirstrikes.ReleaseIntervalTicks, Carry = 9, PairGap = 4;
        const int LastPair = PairGap * (Rounds / 2 - 1);
        internal const int PassDelay = Interval * (Count / 2) + FuseTicks + Carry;
        const float Step = Interval * EagleAirstrikes.AircraftCellsPerTick;
        internal const float HalfSpan = (Count / 2) * Step;
        const float Lift = 8.6f;

        internal static void Prepare(CallRecord call, Vector3 heading)
        {
            var plan = call.airstrike = new EagleAirstrikeState {
                firstReleaseTick = call.startTick, approachStartTick = Effects.BeaconLandingTick(call),
                frozenCenter = call.beacon.ToVector3Shifted(), throwHeading = heading,
                flightHeading = EagleAirstrikes.FlightDirection(heading), flightTicks = FuseTicks
            };
            for (int i = 0; i < Count; i++)
            {
                var slot = new EagleAirstrikeShot {
                    index = i, dueTick = call.startTick + i * Interval,
                    destination = plan.frozenCenter + plan.flightHeading * ((i - Count / 2) * Step)
                };
                if (i < call.emissionCursor) slot.state = EagleAirstrikeShotState.Missing;
                plan.shots.Add(slot);
            }
        }

        // An overhead approach can begin beyond the edge. Only the in-map part
        // of that path can own native collision. Never move an impact back in.
        internal static Vector3 FuseGround(EagleAirstrikeState plan, Vector3 center)
            => center - plan.flightHeading * (Carry * plan.aircraftCellsPerTick);

        internal static IntVec3 Column(EagleAirstrikeState plan, Vector3 center, Map map)
            => FuseGround(plan, center).ToIntVec3().ClampInsideMap(map);

        // The normal Eagle trajectory reaches the ground. These canisters open
        // in the air. Only part of the projected height is lost before release.
        static Vector3 Nose(EagleBombBallistics path, float t)
            => (path.source + path.direction * (path.cellsPerTick * path.flightTicks * t)
                + (Vector3.forward * Lift - path.skyProjection) * (t * t)).WithY(Effects.SignalDrawAltitude);

        internal static void Draw(EagleBombBallistics path, Map map)
        {
            float t = path.ProgressAt(SDService.Tick);
            Vector3 head = Nose(path, t);
            Vector3 axis = (Nose(path, t - 1f / path.flightTicks) - head).Yto0().normalized;
            EagleBombPresentation.Draw(head, axis, map, cluster: true);
        }

        // Drop the leading column first. Later pairs fall behind it, so the
        // next carrier's leading pair never catches them in CE's merge window.
        internal static IntVec3 Target(EagleAirstrikeShot slot, Vector3 forward, int seed, int index)
        {
            int key = slot.index * Rounds + index;
            Vector3 right = new Vector3(forward.z, 0, -forward.x);
            float along = (index < 4 ? 1.4f : -1.4f) + (Effects.Hash01(seed, key, 207) - .5f) * .8f;
            float across = ((index & 1) == 0 ? -1.5f : 4.5f) - ((index & 2) == 0 ? 0f : 3f);
            if (Effects.Hash01(seed, slot.index, 211) < .5f) across = -across;
            across += (Effects.Hash01(seed, key, 223) - .5f) * .84f;
            if (slot.index == Count / 2 && index == 0)
            {
                // The upgraded center canister always covers the signal.
                along = 1.23f;
                across = Mathf.Sign(across) * 1.23f;
            }
            Vector3 p = slot.destination + forward * along + right * across;
            return new IntVec3(Mathf.FloorToInt(p.x), 0, Mathf.FloorToInt(p.z));
        }

        static int Travel(int index) => FirstHit - FuseTicks + index / 2 * PairGap;

        internal static void Open(SDAirstrikeBomb canister)
        {
            Map map = canister.Map;
            CallRecord call = SDService.Registry?.GetCall(canister.Visual?.callId ?? -1);
            EagleAirstrikeState plan = call?.airstrike;
            if (plan == null || call.kind != StratagemKind.ClusterBomb || call.phase != CallPhase.Effect
                || call.map != map || (uint)canister.shotIndex >= (uint)plan.shots.Count) return;
            EagleAirstrikeShot slot = plan.shots[canister.shotIndex];
            if (slot.state != EagleAirstrikeShotState.InFlight || slot.projectileId != canister.thingIDNumber) return;
            slot.projectile = null;
            slot.terminalTick = SDService.Tick;
            slot.state = EagleAirstrikeShotState.Dispersed;
            slot.result = "canister_opened";
            // Use the saved point. The presentation-only arc is not required to split.
            Vector3 split = (FuseGround(plan, slot.destination) + Vector3.forward * Lift).WithY(Effects.SignalDrawAltitude);
            IntVec3 from = Column(plan, slot.destination, map);
            for (int i = 0; i < Rounds; i++)
            {
                IntVec3 cell = Target(slot, plan.flightHeading, call.seed, i);
                if (cell.InBounds(map))
                    AirburstStrike.Spawn(call, map, from, cell, split, slot.index, i, Travel(i));
            }
            map.GetComponent<MapComponent_SDStrafe>()?.Airburst(canister.thingIDNumber, split);
            Effects.PlayCue("SD_ClusterSplit", map, from.ToVector3Shifted());
        }

        internal static void Contacts(CallRecord call, Map map, int start, out int first, out int last)
        {
            int low = int.MaxValue, high = -1;
            var plan = call.airstrike;
            if (call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect)
            {
                if (plan == null)
                {
                    low = start + FirstHit;
                    high = low + Interval * (Count - 1) + LastPair;
                }
                else foreach (var slot in plan.shots)
                {
                    if (slot.state != EagleAirstrikeShotState.Scheduled && slot.state != EagleAirstrikeShotState.InFlight) continue;
                    if (!slot.destination.InBounds(map)) continue;
                    // The fan extends up to 5.24 cells from its center.
                    // Only edge slots need the individual clipping calculation.
                    if (slot.destination.ToIntVec3().InBounds(map, 6))
                    {
                        low = Math.Min(low, slot.dueTick + FirstHit);
                        high = Math.Max(high, slot.dueTick + FirstHit + LastPair);
                        continue;
                    }
                    for (int i = 0; i < Rounds; i++)
                    {
                        if (!Target(slot, plan.flightHeading, call.seed, i).InBounds(map)) continue;
                        int tick = slot.dueTick + FuseTicks + Travel(i);
                        low = Math.Min(low, tick);
                        high = Math.Max(high, tick);
                    }
                }
                if (plan != null && call.emissionCursor > 0)
                    foreach (var t in map.listerThings.ThingsOfDef(ThingDef.Named(PayloadDef)))
                        if (t is SDAirburstShell q && q.Visual?.callId == call.id && (uint)q.Salvo < (uint)plan.shots.Count)
                        {
                            int tick = plan.shots[q.Salvo].terminalTick + Travel(q.Round);
                            low = Math.Min(low, tick);
                            high = Math.Max(high, tick);
                        }
            }
            first = low == int.MaxValue ? -1 : low;
            last = high;
        }

        internal static List<IntVec3> Preview(Map map, IntVec3 target, Vector3 heading, bool clip)
        {
            Vector3 forward = EagleAirstrikes.FlightDirection(heading);
            Vector3 side = new Vector3(forward.z, 0, -forward.x);
            // Include jitter, half a diagonal of grid rounding and the blast.
            const float length = HalfSpan + 5.2f, width = 8.35f;
            int dx = Mathf.CeilToInt(Mathf.Abs(forward.x) * length + Mathf.Abs(side.x) * width);
            int dz = Mathf.CeilToInt(Mathf.Abs(forward.z) * length + Mathf.Abs(side.z) * width);
            var result = new List<IntVec3>(960);
            for (int x = -dx; x <= dx; x++)
                for (int z = -dz; z <= dz; z++)
                {
                    if (Mathf.Abs(x * forward.x + z * forward.z) > length ||
                        Mathf.Abs(x * side.x + z * side.z) > width) continue;
                    IntVec3 cell = target + new IntVec3(x, 0, z);
                    if (!clip || cell.InBounds(map)) result.Add(cell);
                }
            return result;
        }
    }
}
