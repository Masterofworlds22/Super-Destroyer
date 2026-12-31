using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace SuperDestroyer
{
    public sealed partial class Building_SDSentry
    {
        Thing tracking;
        int trackingNext, primedTicks, streamSeries, streamShots;
        const int StreamPoll = 12;
        public int IgnitionTicks => primedTicks;

        void ExposeStream()
        {
            Scribe_References.Look(ref tracking, "sdStreamTarget");
            Scribe_Values.Look(ref trackingNext, "sdStreamNext");
            Scribe_Values.Look(ref primedTicks, "sdStreamIgnition");
            Scribe_Values.Look(ref streamSeries, "sdStreamSeries");
            Scribe_Values.Look(ref streamShots, "sdStreamShots");
        }

        bool StreamReach(Thing target)
        {
            int d = Position.DistanceToSquared(target.Position);
            if (d <= 0 || d > SDFlameJet.Reach * SDFlameJet.Reach || target is Pawn flyer && flyer.Flying) return false;
            // Native acquisition permits leaning out. A fixed nozzle cannot lean.
            return GenSight.LineOfSight(Position, target.Position, Map, true)
                && SentrySmokeVisibility.CanTrack(this, target);
        }

        LocalTargetInfo StreamTarget()
        {
            if (!IsOperational || SentryStunned) return LocalTargetInfo.Invalid;
            Thing best = null;
            int closest = int.MaxValue;
            foreach (IAttackTarget contact in Map.attackTargetsCache.GetPotentialTargetsFor(this))
            {
                Thing t = contact.Thing;
                if (t == null || !t.Spawned || t.Map != Map) continue;
                int d = Position.DistanceToSquared(t.Position);
                if (d > SDFlameJet.Reach * SDFlameJet.Reach || d > closest ||
                    d == closest && best != null && best.thingIDNumber <= t.thingIDNumber || !Eligible(t)) continue;
                best = t;
                closest = d;
            }
            return best == null ? LocalTargetInfo.Invalid : new LocalTargetInfo(best);
        }

        void StopStream()
        {
            primedTicks = streamShots = 0;
            tracking = null;
            EndFiringSound();
        }

        void StreamTick(int now, float bearing)
        {
            SetControlledBearing(bearing);
            if (SentryStunned) { StopStream(); return; }
            if (tracking != null && (!tracking.Spawned || tracking.Map != Map || tracking is Pawn q && (q.Dead || q.Downed)))
                StopStream();
            if (tracking == null)
            {
                if (now >= trackingNext)
                {
                    tracking = StreamTarget().Thing;
                    trackingNext = tracking == null ? now + StreamPoll : now;
                }
                if (tracking == null) { SetControlledBearing(SentryIdleScan.NextAim(idleScan, bearing)); return; }
            }
            // Bound distant scans and sightline checks while winding up. Always
            // recheck immediately before spending fuel, including after a load.
            if (now >= trackingNext && !Eligible(tracking))
            {
                StopStream();
                trackingNext = now + 1;
                return;
            }
            SentryIdleScan.NotifyBusy(idleScan);
            currentTargetInt = tracking;
            Vector3 pivot = this.TrueCenter();
            pivot.z += Art.topDown.headOffset.y;
            float desired = (tracking.Position.ToVector3Shifted() - pivot).AngleFlat();
            float aim = Mathf.MoveTowardsAngle(bearing, desired, SentrySupport.TurnSpeed(kind));
            SetControlledBearing(aim);
            if (Mathf.Abs(Mathf.DeltaAngle(aim, desired)) > .25f)
            {
                if (now >= trackingNext) trackingNext = now + Mathf.Clamp(Mathf.FloorToInt(Mathf.Abs(Mathf.DeltaAngle(aim, desired)) / SentrySupport.TurnSpeed(kind)), 1, 6);
                if (now - lastEmissionTick > 9 || Map != Find.CurrentMap) EndFiringSound();
                else firingSustain?.Maintain();
                if (now - lastEmissionTick > 30) primedTicks = streamShots = 0;
                return;
            }
            if (primedTicks < 60)
            {
                ++primedTicks;
                if (now >= trackingNext) trackingNext = now + Mathf.Min(6, 61 - primedTicks);
            }
            else if (now >= trackingNext)
            {
                Vector3 source = SentryPresentation.MuzzleFor(this, 0);
                var target = tracking;
                SDFlameJet jet = null;
                try
                {
                    jet = (SDFlameJet)ThingMaker.MakeThing(AttackVerb.verbProps.defaultProjectile);
                    GenSpawn.Spawn(jet, source.ToIntVec3(), Map);
                    jet.Spray(this, source, target);
                }
                catch
                {
                    if (jet?.Destroyed == false) jet.Destroy();
                    StopStream();
                    throw;
                }
                if (streamShots == 0) streamSeries++;
                streamShots++;
                ammo--;
                emittedShots++;
                lastEmissionTick = now;
                lastEmissionSource = source;
                trackingNext = now + SentrySupport.CycleTicks(kind);
                SentrySupport.ObserveEmission(this, new SentryEmission {
                    tick = now, sentryId = thingIDNumber, callId = callId, kind = kind, projectileId = jet.thingIDNumber,
                    targetId = target.thingIDNumber, engagementTargetId = target.thingIDNumber, ammoRemaining = ammo,
                    source = source, shotHeight = ShotHeight, aimCell = target.Position, headAngle = AimAngle,
                    shotRotation = desired, volleySerial = streamSeries, volleyShot = streamShots
                });
            }
            // Reacquisition can begin just a few ticks after a kill. A recent
            // packet from the previous burst must not restart the loop.
            if (streamShots == 0 || Map != Find.CurrentMap || now - lastEmissionTick > 9)
            {
                EndFiringSound();
                return;
            }
            if (firingSustain == null || firingSustain.Ended)
                firingSustain = SoundDef.Named("Flamethrower_Firing").TrySpawnSustainer(
                    SoundInfo.InMap(new TargetInfo(Position, Map), MaintenanceType.PerTick));
            firingSustain?.Maintain();
        }
    }
}
