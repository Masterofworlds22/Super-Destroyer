using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    internal static class EagleGas
    {
        internal const string Canister = "SD_EagleGasBomb";
        internal const int Count = 4, Interval = 12, LastRelease = (Count - 1) * Interval;
        internal const int PassDelay = EagleAirstrikes.FlightTicks + LastRelease / 2;
        internal const float Radius = 12f;
        internal const float HalfSpan = LastRelease * .5f * EagleAirstrikes.AircraftCellsPerTick;

        // One reference point for the throw preview and the saved pass. Each
        // canister retains the velocity of the Eagle until it reaches ground.
        static Vector3 Destination(Vector3 center, Vector3 side, int i)
            => center + side * ((i * Interval - LastRelease / 2) * EagleAirstrikes.AircraftCellsPerTick);

        internal static void Prepare(CallRecord call, Vector3 heading)
        {
            var plan = call.airstrike = new EagleAirstrikeState {
                firstReleaseTick = call.startTick, approachStartTick = Effects.BeaconLandingTick(call),
                frozenCenter = call.beacon.ToVector3Shifted(), throwHeading = heading,
                flightHeading = EagleAirstrikes.FlightDirection(heading)
            };
            for (int i = 0; i < Count; i++)
            {
                var shot = new EagleAirstrikeShot {
                    index = i, dueTick = call.startTick + i * Interval,
                    destination = Destination(plan.frozenCenter, plan.flightHeading, i)
                };
                if (i < call.emissionCursor) shot.state = EagleAirstrikeShotState.Missing;
                plan.shots.Add(shot);
            }
        }

        static IEnumerable<IntVec3> Centers(Map map, IntVec3 target, Vector3 heading, bool clip)
        {
            var side = EagleAirstrikes.FlightDirection(heading);
            for (int i = 0; i < Count; i++)
            {
                var point = Destination(target.ToVector3Shifted(), side, i);
                if (!clip || point.InBounds(map))
                    yield return new IntVec3(Mathf.FloorToInt(point.x), 0, Mathf.FloorToInt(point.z));
            }
        }

        internal static bool HasLanding(Map map, IntVec3 target, Vector3 heading)
        {
            foreach (var c in Centers(map, target, heading, true))
                if (OrbitalFields.Open(map, c)) return true;
            return false;
        }

        internal static List<IntVec3> Preview(Map map, IntVec3 target, Vector3 heading, bool clip)
        {
            var result = new HashSet<IntVec3>();
            foreach (var c in Centers(map, target, heading, clip))
                result.UnionWith(OrbitalFields.Footprint(map, c, Radius, clip));
            return new List<IntVec3>(result);
        }

        internal static void Vent(SDAirstrikeBomb bomb)
        {
            try
            {
                var map = bomb.Map;
                int id = bomb.Visual.callId;
                var call = SDService.Registry?.GetCall(id);
                bool released = call != null && call.kind == StratagemKind.EagleGas && call.map == map
                    && map.GetComponent<MapComponent_SDFields>().Emit(bomb.Visual.destination.ToIntVec3(),
                        call.owner, id, Radius, 900, bomb.def);
                if (released)
                {
                    Effects.NativeImpacts++;
                    Effects.RecordPresentationContact(id);
                }
                else Effects.ShieldOrRoofStops++;
                EagleAirstrikes.Terminal(bomb, released, released ? "gas_released" : "gas_blocked");
            }
            finally { if (!bomb.Destroyed) bomb.Destroy(); }
        }
    }
}
