using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using K = SuperDestroyer.StratagemKind;

namespace SuperDestroyer
{
    // The short is 30 fps. At 0:11 the music is at frame 1434 of the
    // original take. Only the timing and pass directions come from that take.
    // No staged victims, invulnerability, camera cuts or cleared center.
    internal sealed class FleetSchedule
    {
        readonly CallRecord root;
        readonly ContractRecord[] ships;
        readonly List<CallRecord> calls = new List<CallRecord>(51);
        Map Map => root.map;
        IntVec3 Center => root.beacon;
        int At(int frame) => root.startTick + (frame - 1434) * 2;
        FleetSchedule(CallRecord order, ContractRecord[] lineup) { root = order; ships = lineup; }

        internal static List<CallRecord> Plan(CallRecord order, ContractRecord[] lineup)
        {
            var schedule = new FleetSchedule(order, lineup);
            schedule.Compose();
            return schedule.calls;
        }

        CallRecord Cue(int slot, K kind, IntVec3 target, int tick, float x = 1f, float z = 0f)
        {
            var c = new CallRecord { id = root.id + 1 + calls.Count, contractId = ships[slot].id,
                fleetOrderId = root.id, owner = root.owner, map = Map, orbitSlot = slot, kind = kind,
                requested = Center, beacon = target, position = target.ToVector3Shifted(), lastPosition = target.ToVector3Shifted(),
                heading = new Vector3(x, 0, z).normalized, committedTick = root.committedTick,
                seed = unchecked(root.seed + (calls.Count + 1) * 103331), phase = CallPhase.Beacon,
                startTick = tick, landedTick = root.startTick, beaconLandAudioIssued = true };
            calls.Add(c);
            return c;
        }

        // Reflect a point crossing a map boundary inward. This preserves the
        // spread instead of accumulating dozens of impacts on the edge row.
        static float Fold(float n, int length)
        {
            if (length <= 1) return .5f;
            float max = length - 1;
            return .5f + max - Mathf.Abs(Mathf.Repeat(n - .5f, 2 * max) - max);
        }
        static Vector3 OnMap(Map map, Vector3 point) => new Vector3(Fold(point.x, map.Size.x), 0, Fold(point.z, map.Size.z));
        IntVec3 AtPoint(float x, float z) => OnMap(Map, Center.ToVector3Shifted() + new Vector3(x, 0, z)).ToIntVec3();

        void Barrage(int slot, K kind, int first)
        {
            int flight = kind == K.Barrage380 ? OrbitalBarrages.FlightTicks : OrbitalBarrageProfiles.HE120.flightTicks;
            var c = Cue(slot, kind, Center, first - flight);
            OrbitalBarrages.Prepare(c, Map);
            foreach (var shot in c.barrage.shots)
            {
                // Keep the blast radius inside the preview on open ground.
                // An exact center opener makes the one-click mark meaningful.
                float radius = kind == K.Barrage380 ? OrbitalBarrages.ScatterRadius : OrbitalBarrageProfiles.HE120.scatterRadius;
                float reach = FleetAssault.Radius - (kind == K.Barrage380 ? OrbitalBarrages.BlastRadius : OrbitalBarrageProfiles.HE120.blastRadius);
                var offset = (shot.destination - c.position) * (reach / radius);
                shot.destination = slot == 0 && kind == K.Barrage380 && shot.index == 0 ? c.position : OnMap(Map, c.position + offset);
                // Keep the three-round rhythm, but trim the five rests by
                // 18 ticks so the final 380 lands before the 500 kg detonation.
                if (kind == K.Barrage380) shot.dueTick -= 18 * (shot.index / 3);
            }
        }

        // Choose the closest legal pass of the full length to the film's
        // midpoint. Both endpoints and every intermediate aim point stay in
        // the intersection of the target disk and the map, even at a corner.
        IntVec3 Midpoint(float x, float z, Vector3 direction, float half, int margin)
        {
            var want = AtPoint(x, z);
            int dx = Mathf.CeilToInt(Mathf.Abs(direction.x) * half) + margin;
            int dz = Mathf.CeilToInt(Mathf.Abs(direction.z) * half) + margin;
            int Clamp(int v, int d, int length) => d * 2 < length ? Mathf.Clamp(v, d, length - 1 - d) : length / 2;
            int reach = FleetAssault.Radius - margin - 1;
            for (int i = 0; i <= 16; i++)
            {
                float t = i / 16f;
                var p = new IntVec3(Clamp(Mathf.RoundToInt(Mathf.Lerp(want.x, Center.x, t)), dx, Map.Size.x), 0,
                    Clamp(Mathf.RoundToInt(Mathf.Lerp(want.z, Center.z, t)), dz, Map.Size.z));
                Vector3 d = p.ToVector3Shifted() - Center.ToVector3Shifted();
                if ((d + direction * half).sqrMagnitude <= reach * reach && (d - direction * half).sqrMagnitude <= reach * reach) return p;
            }
            return Center;
        }

        void Gatling(int ship, int x, int z, int hit)
        {
            var c = Cue(ship, K.Gatling, Midpoint(x, z, Vector3.zero, 0, 11), At(hit));
#if SD_VANILLA
            c.startTick -= Math.Min(At(hit) - root.startTick - FleetAssault.FirstImpact - 1,
                Effects.GatlingExpectedContactTick(c, Map, 0, 0));
#else
            c.startTick -= Effects.EagleDescentAllowanceTicks;
#endif
        }

        void Strafe(int ship, int x, int z, int hit, float vx, float vz)
        {
            var d = new Vector3(vx, 0, vz).normalized;
            IntVec3 mid = Midpoint(x + d.x * 15f, z + d.z * 15f, d, 15, 3);
            var c = Cue(ship, K.Strafe, (mid.ToVector3Shifted() - d * 15f).ToIntVec3().ClampInsideMap(Map), At(hit), vx, vz);
#if SD_VANILLA
            c.startTick -= Effects.StrafeExpectedContactTick(c, Map, 0, 0);
#else
            c.startTick -= Effects.EagleDescentAllowanceTicks;
#endif
        }

        void BombLine(int ship, int x, int z, int hit, float vx, float vz)
        {
            var d = new Vector3(vx, 0, vz).normalized;
            var mid = Midpoint(x, z, d, EagleAirstrikes.CenterlineSpan * .5f, 1);
            var c = Cue(ship, K.Airstrike, mid, At(hit) - EagleAirstrikes.FlightTicks, -vz, vx);
            EagleAirstrikes.Prepare(c, Map);
        }

        // At a border, fan the four stations across the open half or
        // quarter of the circle. Mirroring paths would stack opposite beams.
        static float Sector(Map map, IntVec3 center, int slot, float t, bool sentry)
        {
            int threshold = sentry ? 42 : 36;
            int x = center.x < threshold ? 1 : center.x >= map.Size.x - threshold ? -1 : 0;
            int z = center.z < threshold ? 1 : center.z >= map.Size.z - threshold ? -1 : 0;
            if (x == 0 && z == 0)
                return sentry ? (1 - slot) * Mathf.PI * .5f
                    : (slot + .5f) * Mathf.PI * .5f + t * 4.25f + Mathf.Sin(t * 15f) * .32f;
            float range = x == 0 || z == 0 ? Mathf.PI : Mathf.PI * .5f;
            float lane = sentry ? slot / 3f : (slot + .5f + Mathf.Sin(t * 16f) * .42f) / 4f;
            return Mathf.Atan2(z, x) + (lane - .5f) * range;
        }

        // The perimeter is tight at map corners. Choose landing positions
        // first, then redirect any overlapping heavy rounds during deployment.
        // Live damage, fragmentation and friendly fire are unchanged.
        bool Exposed(IntVec3 point, int landing)
        {
            foreach (var c in calls)
            {
                if (c.airstrike != null)
                {
                    foreach (var bomb in c.airstrike.shots)
                    {
                        int time = bomb.dueTick + EagleAirstrikes.FlightTicks;
                        if (time >= landing - 15 && time <= landing + 120 &&
                            bomb.destination.ToIntVec3().DistanceToSquared(point) < 10 * 10) return true;
                    }
                }
                else if (c.kind == K.Gatling && c.startTick <= landing + 120 && c.startTick + 1300 >= landing &&
                    c.beacon.DistanceToSquared(point) < 14 * 14) return true;
                else if (c.kind == K.Strafe && c.startTick <= landing + 120 && c.startTick + 100 >= landing)
                    for (int n = 0; n <= 30; n += 5)
                        if ((c.position + c.heading * n).ToIntVec3().DistanceToSquared(point) < 8 * 8) return true;
            }
            return false;
        }

        void Sentries()
        {
            var pods = new List<CallRecord>(4);
            for (int i = 0; i < 4; i++)
            {
                float angle = Sector(Map, Center, i, 0, true);
                var aim = AtPoint(43 * Mathf.Cos(angle), 43 * Mathf.Sin(angle));
                int landing = At(1832 + 13 * i);
                var best = IntVec3.Invalid;
                int cost = int.MaxValue;
                foreach (var cell in GenRadial.RadialCellsAround(aim, FleetAssault.Radius, true))
                {
                    int dist = cell.DistanceToSquared(aim);
                    if (dist >= cost) break;
                    if (!cell.InBounds(Map)) continue;
                    int radius2 = cell.DistanceToSquared(Center);
                    if (radius2 < 18 * 18 || radius2 > FleetAssault.Radius * FleetAssault.Radius) continue;
                    bool close = false;
                    foreach (var prior in pods)
                        if (prior.beacon.DistanceToSquared(cell) < 12 * 12) { close = true; break; }
                    if (close) continue;
                    int score = dist + Math.Max(0, 40 * 40 - radius2);
                    if (score >= cost || !SentrySupport.ValidateLanding(Map, cell, out _)) continue;
                    if (Exposed(cell, landing)) score += 350;
                    if (score < cost) { best = cell; cost = score; }
                }
                if (!best.IsValid) continue;
                var pod = Cue(i, K.SentryGatling, best, landing, Center.x - best.x, Center.z - best.z);
                pod.landedTick = landing - SentrySupport.DeliveryDelayTicks;
                pods.Add(pod);
            }
            foreach (var c in calls)
            {
                if (c.barrage == null) continue;
                int flight = c.kind == K.Barrage380 ? OrbitalBarrages.FlightTicks : OrbitalBarrageProfiles.HE120.flightTicks;
                foreach (var shot in c.barrage.shots)
                {
                    int impact = shot.dueTick + flight;
                    foreach (var pod in pods)
                    {
                        if (impact < pod.startTick - 15 || impact > pod.startTick + SentrySupport.SetupTicks + 90 ||
                            shot.destination.ToIntVec3().DistanceToSquared(pod.beacon) >= 15 * 15) continue;
                        // Shorten only a conflicting shot. Even a fallback pod
                        // on the inner perimeter stays outside the aim point.
                        float radius = Mathf.Max(0, pod.beacon.DistanceTo(Center) - 16);
                        shot.destination = c.position + Vector3.ClampMagnitude(shot.destination - c.position, radius);
                    }
                }
            }
        }

        // New orders trace the globe. Preserve existing orders on their original
        // paths so resuming a save cannot burn a chord from the old position.
        internal static bool Sweep(CallRecord call, int tick)
        {
            if (call.globeRadius > 0f)
            {
                call.target = null;
                return FleetGlobe.Guide(call,tick);
            }
            float t = Mathf.Clamp01((tick - call.startTick) / (float)Math.Max(1, call.endTick - call.startTick));
            float angle = Sector(call.map, call.requested, call.orbitSlot, t, false);
            float r = 36f * (1f - t) + 4f * Mathf.Sin(t * Mathf.PI) * Mathf.Sin(t * Mathf.PI * 6);
            var aim = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * r;
            call.target = null;
            call.position = OnMap(call.map, call.requested.ToVector3Shifted() + aim);
            return true;
        }

        // A normal 500 kg pass releases 112 cells up-range. Keep the usual
        // bearing if it fits. On small maps use the longer diagonal, counting
        // the camera projection as well as the aircraft ground track.
        static Vector3 FinaleHeading(IntVec3 size, IntVec3 target)
        {
            float distance = Eagle500Bombs.AircraftCellsPerTick * Eagle500Bombs.FlightTicks;
            Vector3 heading = new Vector3(1f, 0, .16f).normalized;
            Vector3 lead = heading * distance;
            float east = size.x - 1 - target.x;
            float north = size.z - 1 - target.z - Eagle500Bombs.SkyProjection.z;
            if (target.x < lead.x) heading.x = -heading.x;
            if (target.z < lead.z) heading.z = -heading.z;
            if (Mathf.Max(target.x,east) >= lead.x && Mathf.Max(target.z,north) >= lead.z)
                return heading;
            var longest = new Vector3(target.x >= east ? target.x : -east, 0,
                target.z >= north ? target.z : -north);
            return longest.sqrMagnitude > .01f ? longest.normalized : heading;
        }

        void Compose()
        {
            for (int i = 0; i < 4; i++)
            {
                Barrage(i, K.Barrage380, root.startTick + FleetAssault.FirstImpact + 22 * i);
                Barrage(i, K.Barrage120, At(1682 + 35 * i));
                // The short cuts away before the last 120s resolve. Bring the
                // second battery forward 48 ticks to clear the closing blast.
                Barrage(i, K.Barrage120, At(1966 + 34 * i) - 48);
            }
            Gatling(0,19,-4,1678); Gatling(3,-36,-9,1692);
            Gatling(1,31,10,1777); Gatling(0,-19,-8,1854);
            Gatling(3,21,-11,1990); Gatling(0,-32,-4,2015);
            Gatling(2,14,11,2031); Gatling(1,-18,4,2051);
            Strafe(1,3,-8,1723,1,.13f); Strafe(0,-34,7,2220,1,.06f);
            Strafe(2,33,-14,2390,-1,.07f); Strafe(3,-32,-10,2515,1,-.08f);
            Strafe(3,-12,-4,1752,-1,-.18f); Strafe(1,35,13,1918,-1,.012f);
            Strafe(0,-26,-14,2115,0,1); Strafe(3,37,4,2173,-.43f,-1);
            Strafe(2,-24,16,2437,1,-.05f); Strafe(0,21,-15,2487,0,1);
            BombLine(2,2,17,1833,-1,-.10f); BombLine(3,32,-1,1887,-.18f,-1);
            BombLine(1,-33,-1,2254,.15f,1); BombLine(0,16,-17,2309,1,-.02f);
            BombLine(2,-16,16,2435,1,.03f); BombLine(1,22,11,2542,-1,.04f);
            BombLine(0,-14,-15,1817,-1,-.05f); BombLine(1,22,1,2086,.03f,-1);
            BombLine(3,-18,1,2120,.12f,1); BombLine(2,-24,-9,2344,-1,.12f);
            BombLine(0,30,-3,2455,.22f,1); BombLine(3,-28,5,2495,-.04f,-1);
            float radius = FleetGlobe.Fit(Map.Size, Center);
            int ignition = At(1942);
            for (int i = 0; i < 4; i++)
            {
                var point = radius>0f ? FleetGlobe.Point(Map.Size,Center,radius,i,0) : Center.ToVector3Shifted();
                var laser = Cue(i, K.Laser, point.ToIntVec3(), ignition);
                laser.globeRadius = radius;
                laser.position = laser.lastPosition = point;
            }
            // Work back from detonation, using the regular Eagle's speed and fall.
            int release = root.startTick + FleetAssault.Finale - Eagle500Bombs.FlightTicks - Eagle500Bombs.FuseTicks;
            var heading = FinaleHeading(Map.Size, Center);
            var final = Cue(0, K.Bomb500, Center, release, heading.x, heading.z);
            Eagle500Bombs.Prepare(final, Map);
            Sentries();
        }
    }
}
