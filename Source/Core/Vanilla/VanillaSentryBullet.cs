using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed partial class SDSentryBullet : Bullet
    {
        public int sentryCallId, sentryContractId, sentryId;
        public StratagemKind sentryKind;
        public Vector3 launchedFrom;
        bool emissionCommitted;
        public int emissionIndex = -1;
        bool impactCommitted;
        public bool ImpactCommitted => impactCommitted;
        public Vector3 FlightDirection => (destination - origin).Yto0();
        public int RemainingTicks => Mathf.Max(0, ticksToImpact);
        public int rocketClockVersion, rocketFlightTicks, rocketFuelTicks;
        public float rocketInitialSpeed, rocketAccelerationPerTick, rocketDistance;
        public int RocketAgeTicks => Math.Max(0, rocketFlightTicks - ticksToImpact);
        public int RocketFuelRemaining => Math.Max(0, rocketFuelTicks - RocketAgeTicks);
        public float RocketSpeedTilesPerTick => rocketInitialSpeed + rocketAccelerationPerTick * Math.Min(RocketAgeTicks, rocketFuelTicks);
        protected override int MaxTickIntervalRate => sentryKind == StratagemKind.SentryRocket ? 1 : base.MaxTickIntervalRate;
        public float RocketTravelAtTicks(int ticks)
        {
            int age = Math.Max(0, ticks), burn = Math.Min(age, Math.Max(0, rocketFuelTicks));
            return rocketInitialSpeed * age + rocketAccelerationPerTick
                * (burn * (burn + 1f) * .5f + (age - burn) * rocketFuelTicks);
        }
        public override Vector3 ExactPosition
        {
            get
            {
                if (sentryKind != StratagemKind.SentryRocket || rocketClockVersion != 1) return base.ExactPosition;
                Vector3 direction = (destination - origin).Yto0().normalized;
                return (origin.Yto0() + direction * Mathf.Min(rocketDistance, RocketTravelAtTicks(RocketAgeTicks))).WithY(def.Altitude);
            }
        }
        void InitializeRocketClock()
        {
            // Actual native getter is speed/100. Preserve CE's source80 initial,
            // speedGain60 and30tick burn as an explicit native-unit adaptation:
            // .8tiles/tick, +.01tiles/tick each burn step, then1.1tiles/tick.
            rocketClockVersion = 1; rocketInitialSpeed = def.projectile.SpeedTilesPerTick;
            rocketAccelerationPerTick = 60f / (100f * 60f); rocketFuelTicks = 30;
            rocketDistance = (destination - origin).MagnitudeHorizontal();
            rocketFlightTicks = 1;
            while (rocketFlightTicks < 4096 && RocketTravelAtTicks(rocketFlightTicks) < rocketDistance) rocketFlightTicks++;
            if (RocketTravelAtTicks(rocketFlightTicks) < rocketDistance) throw new InvalidOperationException("Native Rocket flight exceeds its physical clock bound.");
            ticksToImpact = lifetime = rocketFlightTicks;
        }
        public override void Launch(Thing launcher, Vector3 origin, LocalTargetInfo usedTarget, LocalTargetInfo intendedTarget,
            ProjectileHitFlags hitFlags, bool preventFriendlyFire = false, Thing equipment = null, ThingDef targetCoverDef = null)
        {
            Building_SDSentry sentry = launcher as Building_SDSentry;
            Verb_SDSentry verb = sentry?.AttackVerb as Verb_SDSentry;
            if (sentry != null)
            {
                sentryCallId = sentry.callId; sentryContractId = sentry.contractId; sentryId = sentry.thingIDNumber; sentryKind = sentry.kind;
                origin = SentryPresentation.MuzzleFor(sentry, verb?.MuzzleIndex ?? sentry.EmittedShots).Yto0();
                if (sentry.kind == StratagemKind.SentryAutocannon) emissionIndex = sentry.EmittedShots;
                if (sentry.kind == StratagemKind.SentryRocket) emissionIndex = sentry.EmittedShots;
            }
            launchedFrom = origin;
            base.Launch(launcher, origin, usedTarget, intendedTarget, hitFlags, preventFriendlyFire, equipment, targetCoverDef);
            if (sentry?.kind == StratagemKind.SentryAutocannon && intendedTarget.IsValid)
            {
                // Preserve native miss/cover offset relative to the physical
                // head, matching the existing CE owner during traverse. Rotation
                // retains native travel distance and its genuine flight clock.
                float nominal = (intendedTarget.CenterVector3 - origin).Yto0().AngleFlat();
                destination = origin + (destination - origin).RotatedBy(Mathf.DeltaAngle(nominal, sentry.AimAngle));
            }
            if (sentry?.kind == StratagemKind.SentryRocket) InitializeRocketClock();
            if (!emissionCommitted && sentry != null && verb != null && Spawned && !Destroyed)
            { emissionCommitted = true; verb.ProjectileLaunched(this, origin); }
        }
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Values.Look(ref sentryCallId, "sdSentryCall"); Scribe_Values.Look(ref sentryContractId, "sdSentryContract");
            Scribe_Values.Look(ref sentryId, "sdSentryId"); Scribe_Values.Look(ref sentryKind, "sdSentryKind");
            Scribe_Values.Look(ref launchedFrom, "sdSentryOrigin"); Scribe_Values.Look(ref emissionCommitted, "sdNativeSentryEmissionCommitted");
            if (sentryKind == StratagemKind.SentryAutocannon)
            {
                Scribe_Values.Look(ref emissionIndex, "sdNativeAutocannonEmission", -1);
                Scribe_Values.Look(ref impactCommitted, "sdNativeAutocannonImpact");
            }
            if (sentryKind == StratagemKind.SentryRocket)
            {
                Scribe_Values.Look(ref emissionIndex, "sdNativeRocketEmission", -1);
                Scribe_Values.Look(ref impactCommitted, "sdNativeRocketImpact");
                Scribe_Values.Look(ref rocketClockVersion, "sdNativeRocketClockVersion");
                Scribe_Values.Look(ref rocketFlightTicks, "sdNativeRocketFlightTicks");
                Scribe_Values.Look(ref rocketFuelTicks, "sdNativeRocketFuelTicks");
                Scribe_Values.Look(ref rocketInitialSpeed, "sdNativeRocketInitialSpeed");
                Scribe_Values.Look(ref rocketAccelerationPerTick, "sdNativeRocketAcceleration");
                Scribe_Values.Look(ref rocketDistance, "sdNativeRocketDistance");
            }
        }
        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            if (sentryKind == StratagemKind.SentryGatling && !blockedByShield)
            {
                // Free intercepts happen before the projectile updates Position.
                // Use the actual obstacle instead of the shot's destination.
                var point = hitThing == null ? Position.ToVector3Shifted() : ExactPosition;
                var contact = SentryGatlingContact.Capture(Map, point, FlightDirection, thingIDNumber, hitThing);
                base.Impact(hitThing, false);
                contact.Emit();
                return;
            }
            if (sentryKind == StratagemKind.SentryRocket) { ImpactRocket(hitThing, blockedByShield); return; }
            if (sentryKind != StratagemKind.SentryAutocannon) { base.Impact(hitThing, blockedByShield); return; }
            if (impactCommitted) return;
            impactCommitted = true;
            Map map = Map; IntVec3 cell = Position; Thing instigator = launcher; ThingDef projectile = def;
            int originalId = thingIDNumber;
            if (blockedByShield || map == null || !cell.InBounds(map)) { base.Impact(hitThing, blockedByShield); return; }
            // Native Bullet dispatches one actual direct180 hit and destroys its
            // shell; retained locals then own exactly one real native Bomb blast.
            base.Impact(hitThing, false);
            var blast = new MapComponent_SDEagleBlast.AirstrikeImpact(map, this, ThingDefOf.Explosion, FlightDirection);
            using (VanillaBarrageAudio.EnterSentryImpact(sentryCallId, map, originalId, emissionIndex))
                GenExplosion.DoExplosion(cell, map, 2.5f, DamageDefOf.Bomb, instigator, damAmount: 100, armorPenetration: -1f,
                    explosionSound: DefDatabase<SoundDef>.GetNamed("SD_SentryAutocannonImpact"), weapon: null, projectile: projectile,
                    intendedTarget: hitThing, damageFalloff: true, screenShakeFactor: .08f);
            blast.Finish();
        }
        void ImpactRocket(Thing hitThing, bool blockedByShield)
        {
            if (impactCommitted) return;
            impactCommitted = true;
            Map map = Map; IntVec3 cell = Position; Thing instigator = launcher; ThingDef projectile = def;
            int originalId = thingIDNumber;
            if (blockedByShield || map == null || !cell.InBounds(map)) { base.Impact(hitThing, blockedByShield); return; }
            base.Impact(hitThing, false);
            var blast = new MapComponent_SDEagleBlast.AirstrikeImpact(map, this, ThingDefOf.Explosion, FlightDirection);
            using (VanillaBarrageAudio.EnterRocketImpact(sentryCallId, map, originalId, emissionIndex))
                GenExplosion.DoExplosion(cell, map, 1.2f, DamageDefOf.Bomb, instigator, damAmount: 240, armorPenetration: -1f,
                    explosionSound: DefDatabase<SoundDef>.GetNamed("SD_SentryRocketImpact"), weapon: null, projectile: projectile,
                    intendedTarget: hitThing, damageFalloff: true, screenShakeFactor: .2f);
            blast.Finish();
        }
        protected override void TickInterval(int delta)
        {
            // Native Projectile owns timer consumption, old/new virtual-position
            // sweep, interception, physical cell and ImpactSomething dispatch.
            bool burning = sentryKind == StratagemKind.SentryRocket && RocketFuelRemaining > 0;
            Vector3 before = burning ? DrawPos : default;
            base.TickInterval(delta);
            if (burning && Spawned && !Destroyed)
                MapComponent_SDRocketEffects.Track(this, before, DrawPos);
        }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            DrawRound(drawLoc, flip, FlightDirection, RocketFuelRemaining > 0);
        }
    }
}
