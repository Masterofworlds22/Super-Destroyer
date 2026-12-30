using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // The targeting interval is the beacon delay. One vertical shot, including
    // interception and contact, is resolved atomically on the discharge tick.
    internal static class OrbitalRailcannon
    {
        static readonly float SearchRadius = StratagemDef.For(StratagemKind.Railcannon).footprintRadius;
        internal static float Radius => SearchRadius;

        static bool Eligible(CallRecord call, Thing t, float limit)
        {
            if (t == null || !t.Spawned || t.Map != call.map || t.Destroyed ||
                t.Position.DistanceToSquared(call.beacon) > limit) return false;
            if (t is Pawn pawn)
            {
                if (pawn.Dead || pawn.Downed || pawn.IsPrisoner || pawn.IsSlaveOfColony || pawn.IsHiddenFromPlayer()) return false;
            }
            else if (!(t is Building_Turret)) return false;
            return !t.Position.Fogged(call.map)
                && SDCommands.BeaconRoofAllowed(call.map, t.Position) && t.HostileTo(Faction.OfPlayer);
        }

        internal static void Acquire(CallRecord call) => Acquire(call, Radius);

        // Both weapons rank the same hostile targets. Only the railcannon
        // owns its charge, designator, impact rules and 30-cell search.
        internal static bool ValidLock(CallRecord call, float radius)
            => Eligible(call, call.target, radius * radius);

        internal static void Acquire(CallRecord call, float radius)
        {
            // Same relative weighting as the orbital laser. A lock stays on
            // its original target while valid, even if two enemies cross.
            Thing chosen = null;
            float size = -1, limit = radius * radius;
            int distance = int.MaxValue;
            void Consider(Thing t)
            {
                if (!Eligible(call, t, limit)) return;
                float score = t is Pawn pawn ? pawn.BodySize : 3f;
                int d = t.Position.DistanceToSquared(call.beacon);
                if (score < size || (score == size && (d > distance ||
                    (d == distance && chosen != null && t.thingIDNumber >= chosen.thingIDNumber)))) return;
                chosen = t; size = score; distance = d;
            }
            foreach (Pawn pawn in call.map.mapPawns.AllPawnsSpawned) Consider(pawn);
            foreach (Thing t in call.map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
                if (t is Building_Turret) Consider(t);
            call.target = chosen;
        }

        internal static void Track(CallRecord call, int now)
        {
            if (call.emissionCursor != 0) { call.phase = CallPhase.Complete; return; }
            float radius = Radius;
            // Full scans occur on landing, a lost lock, and periodic retries
            // while empty. Always recheck an empty beacon on the firing tick.
            bool retry = now >= call.startTick || (now > call.landedTick && (now - call.landedTick) % 12 == 0);
            if (call.target == null ? retry : !Eligible(call, call.target, radius * radius)) Acquire(call);
            if (!call.incomingAnnounced)
            {
                call.incomingAnnounced = true;
                Effects.PlayOrbitalCue("SD_RailCharge", call, call.map);
            }
            if (now < call.startTick) return;

            IntVec3 cell = call.target?.Position ?? call.beacon;
            call.endTick = now;
            if (!SDCommands.BeaconRoofAllowed(call.map, cell))
            {
                call.target = null;
                call.phase = CallPhase.Cancelled;
                call.result = "rail_thick_roof";
                return;
            }
            call.emissionCursor = 1;
            call.firingAnnounced = true;
            call.lastPosition = Effects.CallSkySource(call, call.map);
            call.position = Aim(call);
            Effects.PlayOrbitalCue("SD_RailFire", call, call.map);
            var slug = (SDRailSlug)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_RailSlug"));
            try
            {
                GenSpawn.Spawn(slug, cell, call.map);
                call.result = slug.Trace(call, cell);
            }
            finally
            {
                // A terminal record carries the fixed muzzle and hit coordinates,
                // never a reference to a despawned or destroyed victim.
                if (!slug.Destroyed) slug.Destroy();
                call.target = null;
                call.phase = CallPhase.Complete;
            }
        }

        internal static Vector3 Aim(CallRecord call) =>
            call.target is Pawn p ? p.DrawPos.Yto0() : call.target?.TrueCenter().Yto0() ?? call.beacon.ToVector3Shifted();

        // A missing lock dumbfires at the exact signal. It never selects a
        // replacement pawn from a crowded cell. Only enemy structures take that hit.
        static Thing Contact(CallRecord call, IntVec3 cell)
        {
            Thing target = call.target;
            if (target != null && target.Spawned && target.Map == call.map && target.Position == cell)
                return target;
            Thing building = cell.GetEdifice(call.map);
            return building != null && building.def.useHitPoints && building.def.destroyable &&
                building.HostileTo(Faction.OfPlayer) ? building : null;
        }

        internal static string Resolve(CallRecord call, IntVec3 cell, Thing slug, DamageInfo damage)
        {
            Map map = call.map;
            Effects.DestroyRoofs(map, cell, 0f);
            Thing hit = Contact(call, cell);
            Effects.RecordPresentationContact(call.id);
            if (hit != null)
            {
                // Center-mass targeting matters. High damage on a random finger
                // would leave an otherwise healthy pawn standing. Let the engine
                // resolve penetration, injury, death and any modded protections.
                if (hit is Pawn victim) damage.SetHitPart(victim.RaceProps.body.corePart);
                var entry = new BattleLogEntry_RangedImpact(call.owner ?? slug, hit, hit, slug.def, slug.def, null);
                Find.BattleLog.Add(entry);
                hit.TakeDamage(damage).AssociateWithLog(entry);
            }
            Effects.PlayCue("SD_RailImpact", map, call.position);
            if (GroundEffects.Enabled)
            {
                Vector3 direction = (call.position - call.lastPosition).Yto0().normalized;
                map.GetComponent<MapComponent_SDStrafe>().RailHit(cell, slug.thingIDNumber, direction, call.position);
                if (map == Find.CurrentMap && WorldRendererUtility.DrawingMap && Find.CameraDriver != null && Find.CameraDriver.CurrentViewRect.Contains(cell))
                {
                    var shaker = Find.CameraDriver.shaker;
                    shaker.SetMinShake(shaker.GetMaxShakeMag() * .7f);
                }
            }
            else if (map == Find.CurrentMap && !cell.Fogged(map))
            {
                FleckMaker.Static(call.position, map, FleckDefOf.ShotHit_Dirt, 2.3f);
                FleckMaker.Static(call.position, map, FleckDefOf.ExplosionFlash, 2f);
            }
            return hit != null ? "rail_hit" : "rail_ground";
        }
    }
}
