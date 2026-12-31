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
        int DirectRange => kind == StratagemKind.SentryTesla ? TeslaRadius
            : kind == StratagemKind.SentryLaser ? LaserReach : SDFlameJet.Reach;
        int Warmup => kind == StratagemKind.SentryLaser ? 12 : 60;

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
            if (d <= 0 || d > DirectRange * DirectRange || kind == StratagemKind.SentryFlame && target is Pawn flyer && flyer.Flying) return false;
            // Native acquisition permits leaning out. A fixed nozzle cannot lean.
            return GenSight.LineOfSight(Position, target.Position, Map, true)
                && SentrySmokeVisibility.CanTrack(this, target);
        }

        LocalTargetInfo DirectTarget()
        {
            if (!IsOperational || SentryStunned) return LocalTargetInfo.Invalid;
            Thing best = null;
            int closest = int.MaxValue;
            foreach (IAttackTarget contact in Map.attackTargetsCache.GetPotentialTargetsFor(this))
            {
                Thing t = contact.Thing;
                if (t == null || !t.Spawned || t.Map != Map) continue;
                int d = Position.DistanceToSquared(t.Position);
                if (d > DirectRange * DirectRange || d > closest) continue;
                if (kind == StratagemKind.SentryLaser && (!(t is Pawn pawn) || pawn.BodySize >= 2.5f))
                    d += LaserReach * LaserReach + 1;
                if (d > closest || d == closest && best != null && best.thingIDNumber <= t.thingIDNumber || !Eligible(t)) continue;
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
                    tracking = DirectTarget().Thing;
                    trackingNext = tracking == null ? now + StreamPoll : now;
                }
                if (tracking == null) { SetControlledBearing(SentryIdleScan.NextAim(idleScan, bearing)); return; }
            }
            // Bound distant scans and sightline checks while winding up. Always
            // recheck immediately before emitting, including after a load.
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
            if (primedTicks < Warmup)
            {
                ++primedTicks;
                if (now >= trackingNext) trackingNext = now + Mathf.Min(6, Warmup + 1 - primedTicks);
            }
            else if (now >= trackingNext)
            {
                Vector3 source = SentryPresentation.MuzzleFor(this, 0);
                var target = tracking;
                var aimCell = target.Position;
                Thing packet = null;
                try
                {
                    packet = ThingMaker.MakeThing(AttackVerb.verbProps.defaultProjectile);
                    GenSpawn.Spawn(packet, source.ToIntVec3(), Map);
                    if (kind == StratagemKind.SentryLaser)
                    {
                        laserContact = ((SDLaserRay)packet).Trace(this, source, target);
                        laserHeat += LaserPulseHeat;
                    }
                    else
                    {
                        ((SDFlameJet)packet).Spray(this, source, target);
                        ammo--;
                    }
                }
                catch
                {
                    if (packet?.Destroyed == false) packet.Destroy();
                    StopStream();
                    throw;
                }
                if (streamShots == 0) streamSeries++;
                streamShots++;
                emittedShots++;
                lastEmissionTick = now;
                lastEmissionSource = source;
                trackingNext = now + SentrySupport.CycleTicks(kind);
                SentrySupport.ObserveEmission(this, new SentryEmission {
                    tick = now, sentryId = thingIDNumber, callId = callId, kind = kind, projectileId = packet.thingIDNumber,
                    targetId = target.thingIDNumber, engagementTargetId = target.thingIDNumber, ammoRemaining = ammo,
                    source = source, shotHeight = ShotHeight, aimCell = aimCell, headAngle = AimAngle,
                    shotRotation = desired, volleySerial = streamSeries, volleyShot = streamShots
                });
                if (!Spawned || kind == StratagemKind.SentryLaser && UpdateLaserHeat(now)) return;
            }
            // Reacquisition can begin just a few ticks after a kill. A recent
            // packet from the previous burst must not restart the loop.
            if (streamShots == 0 || Map != Find.CurrentMap || now - lastEmissionTick > 9)
            {
                EndFiringSound();
                return;
            }
            if (firingSustain == null || firingSustain.Ended)
                firingSustain = SoundDef.Named(kind == StratagemKind.SentryLaser ? "SD_SentryLaserLoop" : "Flamethrower_Firing").TrySpawnSustainer(
                    SoundInfo.InMap(new TargetInfo(Position, Map), MaintenanceType.PerTick));
            firingSustain?.Maintain();
        }
    }
}
