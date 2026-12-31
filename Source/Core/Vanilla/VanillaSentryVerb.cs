using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Native Verb_Shoot retains its shot report, LOS, miss and cover solution.
    // This owner supplies only the sealed continuous engagement's saved clocks.
    public sealed partial class Verb_SDSentry : Verb_Shoot
    {
        public const int GatlingConfirmationTicks = 12, AutocannonConfirmationTicks = 18;
        public const int ACGapFirst = 22, ACGapSecond = 23;
        public int nextShotTick = -1, cadencePhase, volleyStartTick = -1, volleyShots, volleySerial;
        public int engagementTargetId = -1, targetLostTick = -1, retargetReadyTick = -1, burstTargetReplacements, burstAimWaitTicks;
        public IntVec3 lastAimCell = IntVec3.Invalid;
        public bool firingAtLastCell;
        public int MuzzleIndex { get; private set; }
        public float EmissionShotRotation { get; internal set; }
        public float EmissionShotAngle => 0f;
        public Building_SDSentry Sentry => caster as Building_SDSentry;
        public bool RetargetBlocked => Sentry?.kind == StratagemKind.SentryAutocannon && state != VerbState.Bursting
            && firingAtLastCell && SDService.Tick < retargetReadyTick;
        public bool HasBurstAim => Sentry?.IsOperational == true && (Sentry.CanContinueTarget(currentTarget.Thing)
            || firingAtLastCell && lastAimCell.InBounds(Sentry.Map));
        bool SmokeBlocked => Sentry != null && currentTarget.IsValid && !SentrySmokeVisibility.CanTrack(Sentry, currentTarget);
        protected override int ShotsPerBurst => Sentry?.kind == StratagemKind.SentryRocket ? 1
            : Sentry?.kind == StratagemKind.SentryMachineGun ? verbProps.burstShotCount
            : Sentry?.kind == StratagemKind.SentryAutocannon ? 3 : Math.Max(1, Sentry?.AmmoRemaining ?? 1);
        public override bool Available() => Sentry?.IsOperational == true && !Sentry.SentryStunned && !SentrySupport.OwnsFireControl(Sentry.kind) && base.Available();
        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref nextShotTick, "sdSentryNextShot", -1); Scribe_Values.Look(ref cadencePhase, "sdSentryCadence");
            Scribe_Values.Look(ref volleyStartTick, "sdSentryVolleyStart", -1); Scribe_Values.Look(ref volleyShots, "sdSentryVolleyShots");
            Scribe_Values.Look(ref volleySerial, "sdSentryVolleySerial"); Scribe_Values.Look(ref engagementTargetId, "sdSentryEngagementTarget", -1);
            Scribe_Values.Look(ref targetLostTick, "sdSentryTargetLostTick", -1); Scribe_Values.Look(ref retargetReadyTick, "sdSentryRetargetReadyTick", -1);
            Scribe_Values.Look(ref burstTargetReplacements, "sdSentryBurstTargetReplacements"); Scribe_Values.Look(ref burstAimWaitTicks, "sdSentryBurstAimWaitTicks");
            Scribe_Values.Look(ref lastAimCell, "sdSentryLastAimCell", IntVec3.Invalid); Scribe_Values.Look(ref firingAtLastCell, "sdSentryFiringAtLastCell");
            int muzzle = MuzzleIndex; Scribe_Values.Look(ref muzzle, "sdNativeSentryMuzzle"); MuzzleIndex = muzzle;
            float lastEmissionShotRotation = EmissionShotRotation; Scribe_Values.Look(ref lastEmissionShotRotation, "sdNativeSentryEmissionShotRotation"); EmissionShotRotation = lastEmissionShotRotation;
        }
        public override void WarmupComplete()
        {
            if (Sentry?.IsOperational != true) return;
            volleyShots = 0; volleyStartTick = -1; nextShotTick = -1;
            firingAtLastCell = false; targetLostTick = retargetReadyTick = -1; RememberAim(currentTarget);
            base.WarmupComplete();
        }
        void RememberAim(LocalTargetInfo target)
        { if (!target.IsValid) return; lastAimCell = target.Cell; if (target.HasThing) engagementTargetId = target.Thing.thingIDNumber; }
        internal void ResolveBurstTarget()
        {
            if (ResolveMachineGunBurst()) return;
            if (Sentry?.kind == StratagemKind.SentryRocket)
            {
                if (!Sentry.IsOperational || state != VerbState.Bursting || Sentry.CanContinueTarget(currentTarget.Thing)) return;
                LocalTargetInfo rocketReplacement = Sentry.TryFindNewTarget();
                if (rocketReplacement.IsValid) ReplaceTarget(rocketReplacement);
                return;
            }
            if (Sentry?.kind == StratagemKind.SentryAutocannon) { ResolveAutocannonTarget(); return; }
            if (state != VerbState.Bursting || Sentry?.IsOperational != true || volleyShots <= 0) return;
            if (SmokeBlocked)
            {
                LocalTargetInfo visible = Sentry.TryFindNewTarget();
                if (visible.IsValid) ReplaceTarget(visible);
                return;
            }
            if (!firingAtLastCell && Sentry.CanContinueTarget(currentTarget.Thing)) { RememberAim(currentTarget); return; }
            if (targetLostTick < 0) targetLostTick = SDService.Tick;
            firingAtLastCell = true;
            if (lastAimCell.InBounds(Sentry.Map)) { currentTarget = new LocalTargetInfo(lastAimCell); Sentry.SetBurstTarget(currentTarget); }
            if (retargetReadyTick < 0) retargetReadyTick = targetLostTick + GatlingConfirmationTicks;
            if (SDService.Tick < retargetReadyTick) return;
            LocalTargetInfo replacement = Sentry.TryFindNewTarget();
            if (replacement.IsValid) ReplaceTarget(replacement);
            else { Reset(); Sentry.SetBurstTarget(LocalTargetInfo.Invalid); firingAtLastCell = false; targetLostTick = retargetReadyTick = -1; }
        }
        void ContinueAutocannonAtLastCell()
        {
            if (!lastAimCell.IsValid && currentTarget.IsValid) RememberAim(currentTarget);
            if (targetLostTick < 0) targetLostTick = SDService.Tick;
            firingAtLastCell = true;
            if (lastAimCell.InBounds(Sentry.Map)) { currentTarget = new LocalTargetInfo(lastAimCell); Sentry.SetBurstTarget(currentTarget); }
        }
        void ResolveAutocannonTarget()
        {
            if (Sentry?.IsOperational != true) return;
            if (state == VerbState.Bursting && SmokeBlocked)
            {
                LocalTargetInfo visible = Sentry.TryFindNewTarget();
                if (visible.IsValid) ReplaceTarget(visible);
                return;
            }
            if (volleyShots <= 0) return;
            if (state != VerbState.Bursting)
            {
                if (!firingAtLastCell && currentTarget.HasThing && !Sentry.CanContinueTarget(currentTarget.Thing)) ContinueAutocannonAtLastCell();
                if (firingAtLastCell && retargetReadyTick < 0) retargetReadyTick = SDService.Tick + AutocannonConfirmationTicks;
                if (RetargetBlocked) Sentry.SetBurstTarget(LocalTargetInfo.Invalid);
                return;
            }
            if (!firingAtLastCell && Sentry.CanContinueTarget(currentTarget.Thing)) { RememberAim(currentTarget); return; }
            // Finish the original three-shell volley at the last known cell.
            ContinueAutocannonAtLastCell();
        }
        void ReplaceTarget(LocalTargetInfo replacement)
        {
            currentTarget = replacement; Sentry.SetBurstTarget(replacement); RememberAim(replacement);
            firingAtLastCell = false; targetLostTick = retargetReadyTick = -1; burstTargetReplacements++;
        }
        internal void GateStunnedBurst()
        {
            // Native turret skips VerbsTick while stunned. Preserve its actual
            // countdown rather than applying CE's pre-stun verb decrement fix.
            if (state == VerbState.Bursting && Sentry?.SentryStunned == true && nextShotTick >= 0) nextShotTick++;
        }
        void HoldBurst()
        { if (state == VerbState.Bursting) ticksToNextBurstShot = Math.Max(2, ticksToNextBurstShot + 1); }
        internal void GateSmokeBurst() { if (SmokeBlocked) HoldBurst(); }
        internal void GateBurstAim()
        {
            // CE's AC owner fires through its physical head bearing during a
            // volley. The native shell translates only its emitted trajectory.
            if (Sentry?.kind == StratagemKind.SentryAutocannon) return;
            if (state != VerbState.Bursting || Sentry?.IsOperational != true || !currentTarget.IsValid) return;
            float wanted = (currentTarget.CenterVector3 - Sentry.DrawPos).Yto0().AngleFlat();
            if (Mathf.Abs(Mathf.DeltaAngle(Sentry.AimAngle, wanted)) > SentrySupport.TurnSpeed(Sentry.kind))
            { HoldBurst(); burstAimWaitTicks++; }
        }
        protected override bool TryCastShot()
        {
            if (Sentry?.IsOperational != true || Sentry.SentryStunned || SmokeBlocked) return false;
            if (Sentry.kind == StratagemKind.SentryRocket)
            {
                if (!Sentry.RocketReadyToFire || !Sentry.CanContinueTarget(currentTarget.Thing)) return false;
                float wanted = (currentTarget.CenterVector3 - Sentry.DrawPos).Yto0().AngleFlat();
                if (Mathf.Abs(Mathf.DeltaAngle(Sentry.AimAngle, wanted)) > SentrySupport.TurnSpeed(Sentry.kind)) return false;
            }
            ResolveBurstTarget();
            if (!HasBurstAim) return false;
            MuzzleIndex = Sentry.EmittedShots;
            return base.TryCastShot();
        }
        internal void ProjectileLaunched(SDSentryBullet projectile, Vector3 source)
        {
            if (volleyShots == 0) { volleyStartTick = SDService.Tick; volleySerial++; }
            volleyShots++;
            EmissionShotRotation = projectile.FlightDirection.AngleFlat();
            if (Sentry.kind == StratagemKind.SentryAutocannon && volleyShots >= ShotsPerBurst && firingAtLastCell)
                retargetReadyTick = SDService.Tick + AutocannonConfirmationTicks;
            Sentry.RecordEmission(this, projectile, source);
            if (Sentry.kind == StratagemKind.SentryAutocannon)
            {
                if (volleyShots < ShotsPerBurst) nextShotTick = SDService.Tick + (volleyShots == 1 ? ACGapFirst : ACGapSecond);
                return;
            }
            if (Sentry.kind == StratagemKind.SentryRocket)
            { nextShotTick = SDService.Tick + SentrySupport.RocketShotTicks; return; }
            int interval = Sentry.kind == StratagemKind.SentryMachineGun
                ? verbProps.ticksBetweenBurstShots : (cadencePhase++ & 1) == 0 ? 2 : 3;
            nextShotTick = SDService.Tick + interval;
        }
        public override void BurstingTick()
        {
            base.BurstingTick();
            if (state == VerbState.Bursting && nextShotTick >= 0 && !SmokeBlocked)
                ticksToNextBurstShot = Math.Max(1, nextShotTick - SDService.Tick);
        }
    }
}
