using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace SuperDestroyer
{
    public sealed partial class Building_SDSentry
    {
        public const int TeslaRadius = 12, TeslaLimit = 18;
        const int ArcDelay = 60, MaxContacts = 6, Hop = 6;
        int dischargeAt = -1, nextScan;
        Thing charging;
        List<Vector3> arcEnds;
        public int TeslaFireTick => dischargeAt;
        public int TeslaContacts => arcEnds?.Count ?? 0;
        string TeslaStatus => "\n" + (SentryStunned ? "Disabled" : charging != null ? "Charging"
            : SDService.Tick < lastEmissionTick + SentrySupport.CycleTicks(kind) - ArcDelay ? "Recharging" : "Scanning")
            + " · 12 cell reach · Arcs can reach allies within 18 cells";

        void ExposeTesla()
        {
            if (Scribe.mode == LoadSaveMode.Saving && charging?.Spawned != true) CancelArc();
            Scribe_References.Look(ref charging, "sdArcTarget");
            Scribe_Values.Look(ref dischargeAt, "sdArcDeadline", -1);
            Scribe_Values.Look(ref nextScan, "sdArcNext");
            Scribe_Collections.Look(ref arcEnds, "sdArcEnds", LookMode.Value);
        }

        static bool Upright(Pawn p) => p.Spawned && !p.Dead && !p.Downed && !p.Suspended
            && p.GetPosture() == PawnPosture.Standing;

        bool TeslaReach(Thing target)
        {
            int d = target.Position.DistanceToSquared(Position);
            return d > 0 && d <= TeslaRadius * TeslaRadius
                && (!(target is Pawn p) || Upright(p))
                && GenSight.LineOfSight(Position, target.Position, Map, true)
                && SentrySmokeVisibility.CanTrack(this, target);
        }

        Pawn NextArc(IntVec3 origin, List<Thing> visited)
        {
            // Only scan nearby cells at discharge. Unlike the first lock,
            // secondary conduction makes no distinction between factions.
            Pawn best = null;
            int n = GenRadial.NumCellsInRadius(Hop);
            int shortest = Hop * Hop;
            for (int i = 1; i < n; i++)
            {
                IntVec3 cell = origin + GenRadial.RadialPattern[i];
                int d = origin.DistanceToSquared(cell);
                if (d > shortest) break;
                if (!cell.InBounds(Map) || Position.DistanceToSquared(cell) > TeslaLimit * TeslaLimit) continue;
                foreach (var t in Map.thingGrid.ThingsListAtFast(cell))
                {
                    if (!(t is Pawn candidate) || !Upright(candidate) || visited.Contains(candidate)
                        || d == shortest && best != null && best.thingIDNumber <= candidate.thingIDNumber
                        || !GenSight.LineOfSight(origin, cell, Map, true)) continue;
                    best = candidate;
                    shortest = d;
                }
            }
            return best;
        }

        void CancelArc()
        {
            charging = null;
            dischargeAt = -1;
        }

        void TeslaTick(int now)
        {
            if (SentryStunned || charging != null && !Eligible(charging)) { CancelArc(); return; }
            if (charging == null)
            {
                if (now < nextScan) return;
                charging = DirectTarget().Thing;
                if (charging == null) { nextScan = now + StreamPoll; return; }
                dischargeAt = now + ArcDelay;
                SentrySupport.Cue("SD_TeslaPrime", Map, DrawPos);
            }
            currentTargetInt = charging;
            if (now < dischargeAt) return;

            Thing target = charging;
            CancelArc();
            nextScan = now + SentrySupport.CycleTicks(kind) - ArcDelay;
            currentTargetInt = LocalTargetInfo.Invalid;
            lastEmissionTick = now;
            emittedShots++;
            lastEmissionSource = SentryPresentation.Coil(this);
            SentrySupport.Cue("Explosion_EMP", Map, DrawPos);

            var first = target;
            IntVec3 cell = target.Position;
            Vector3 origin = Position.ToVector3Shifted();
            var visited = new List<Thing>(MaxContacts);
            var projectile = AttackVerb.verbProps.defaultProjectile;
            arcEnds ??= new List<Vector3>(MaxContacts);
            arcEnds.Clear();
            int packet = 0;
            while (target != null && Spawned && origin.ToIntVec3().InBounds(Map))
            {
                var ray = (SDLaserRay)ThingMaker.MakeThing(projectile);
                if (arcEnds.Count == 0) packet = ray.thingIDNumber;
                GenSpawn.Spawn(ray, origin.ToIntVec3(), Map);
                var hit = ray.TraceArc(this, origin, target, visited);
                arcEnds.Add(ray.Conducted ? ray.Junction.Yto0() : hit);
                if (!ray.Conducted || arcEnds.Count >= MaxContacts || !Spawned) break;
                origin = ray.Junction;
                target = NextArc(ray.JunctionCell, visited);
            }
            SentrySupport.ObserveEmission(this, new SentryEmission {
                tick = now, sentryId = thingIDNumber, callId = callId, kind = kind, projectileId = packet,
                targetId = first.thingIDNumber, engagementTargetId = first.thingIDNumber, ammoRemaining = 0,
                source = lastEmissionSource, shotHeight = ShotHeight, aimCell = cell,
                volleySerial = emittedShots, volleyShot = 1
            });
        }

        internal void PaintArcs(int tick, CellRect view)
        {
            if (!IsOperational) return;
            int age = tick - lastEmissionTick;
            if (age >= 0 && age < 18 && TeslaContacts > 0 && view.ExpandedBy(TeslaLimit).Contains(Position))
                OrbitalLaserBeam.Discharge(lastEmissionSource, arcEnds, age, thingIDNumber ^ lastEmissionTick);
            if (!SentryStunned && charging != null && view.Contains(Position))
                OrbitalLaserBeam.Prime(SentryPresentation.Coil(this), 1f - (dischargeAt - tick) / (float)ArcDelay, tick);
        }
    }
}
