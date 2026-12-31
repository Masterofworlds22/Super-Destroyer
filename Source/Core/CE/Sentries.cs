using System;
using System.Collections.Generic;
using System.Linq;
using CombatExtended;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace SuperDestroyer
{
    public enum SentryState { Deploying, Operational, Retracting }

    // Image UV registrations are supplied with the authored art. +Y in these
    // normalized image coordinates points down; world +Z points north.
    public sealed class SentryHeadingArt
    {
        public int heading;
        public Vector2 pivot = new Vector2(.5f, .5f);
        public List<Vector2> muzzles = new List<Vector2>();
        public Vector2 headOffset;
        public Vector2 rotorRoot, rotorMuzzle, rotorAxisU, rotorAxisV;
        public int rotorBarrelCount;
        public float rotorBarrelWidth;
    }
    // Projected native rig samples, measured against the same deployed image
    // canvas as the authored layer. Affine projection is an adaptation of those
    // source poses; it cannot reconstruct arbitrary non-rigid mesh deformation.
    public sealed class SentryRigPose
    {
        public float phase;
        public Vector2 headAxisX = Vector2.right, headAxisY = Vector2.up, headOffset;
        public Vector2 baseAxisX = Vector2.right, baseAxisY = Vector2.up, baseOffset;
        public float headOpacity = 1f, baseOpacity = 1f, podOpacity;
        public float headClipTop, headClipBottom = 1f;
    }
    public sealed class SentryArtExtension : DefModExtension
    {
        public string rootPath;
        public string topDownPath;
        public float topDownDrawSize;
        public SentryHeadingArt topDown;
        public float drawSize = 3f, shotHeight = 1.2f, deploymentRise = .4f;
        public List<SentryHeadingArt> headings = new List<SentryHeadingArt>();
        public List<SentryRigPose> deployPoses = new List<SentryRigPose>(), retractPoses = new List<SentryRigPose>();
        public string nativeDeployClip, nativeRetractClip;
    }

    public sealed class SentryEmission
    {
        public int tick, sentryId, callId, projectileId, targetId, ammoRemaining;
        public int engagementTargetId, targetLostTick, retargetReadyTick, volleySerial, volleyShot;
        public StratagemKind kind;
        public Vector3 source;
        public IntVec3 aimCell;
        public float shotHeight, headAngle, shotRotation, shotAngle;
        public bool continuingAtLastCell;
    }

    // A temporary autonomous CE turret. Its supply is sealed inside this Thing,
    // not a colony AmmoDef magazine: CE autoloaders have nothing to replenish.
    public sealed partial class Building_SDSentry : Building_TurretGunCE
    {
        public StratagemKind kind;
        public Pawn owner;
        public int contractId, callId, ammo, emittedShots, initialCapacity;
        public int deployTick = -1, operationalTick = -1, expiryTick = -1, retractTick = -1;
        public int lastEmissionTick = -1000, lastMuzzleIndex;
        public SentryState state;
        public string terminalReason;
        public Vector3 lastEmissionSource;
        public SentryIdleScanState idleScan;
        float spinFraction, rotorAngle;
        bool spinUpAnnounced, spinDownAnnounced;
        Sustainer firingSustain;
        int rocketMagazineRemaining = -1, rocketReloadStartTick = -1, rocketReloadEndTick = -1;

        public int AmmoRemaining => ammo;
        public int EmittedShots => emittedShots;
        public float SpinFraction => spinFraction;
        public float RotorAngle => rotorAngle;
        public float AimAngle => NonSnapTurretRot;
        public float DeploymentForward => idleScan?.forwardAngle ?? AimAngle;
        public bool SentryStunned => IsStunned;
        public bool IsOperational => Spawned && !Destroyed && state == SentryState.Operational
            && (ammo > 0 || SentrySupport.IsEnergy(kind)) && expiryTick >= 0 && SDService.Tick < expiryTick;
        public SentryArtExtension Art => def.GetModExtension<SentryArtExtension>();
        public float ShotHeight => Art?.shotHeight ?? 1.2f;
        public int Capacity => initialCapacity > 0 ? initialCapacity : SentrySupport.Capacity(kind);
        public int RocketMagazineRemaining => kind == StratagemKind.SentryRocket ? Math.Max(0, rocketMagazineRemaining) : 0;
        public int RocketSpareMagazines => kind == StratagemKind.SentryRocket
            ? (Math.Max(0, ammo - RocketMagazineRemaining) + SentrySupport.RocketMagazineSize - 1) / SentrySupport.RocketMagazineSize : 0;
        public int RocketReloadStartTick => rocketReloadStartTick;
        public int RocketReloadEndTick => rocketReloadEndTick;
        public bool RocketReloading => kind == StratagemKind.SentryRocket && rocketReloadEndTick >= 0 && SDService.Tick < rocketReloadEndTick;
        public bool RocketReadyToFire => kind != StratagemKind.SentryRocket || rocketMagazineRemaining > 0
            && !RocketReloading && SDService.Tick >= lastEmissionTick + SentrySupport.RocketShotTicks;

        void InitializeRocketMagazine()
        {
            if (kind != StratagemKind.SentryRocket || rocketMagazineRemaining >= 0) return;
            // Missing fields identify a legacy sealed supply. Retain exactly its
            // saved total; a migration must never grant today's larger reserve.
            rocketMagazineRemaining = Math.Min(SentrySupport.RocketMagazineSize, Math.Max(0, ammo));
            rocketReloadStartTick = rocketReloadEndTick = -1;
        }

        void UpdateRocketReload(int now)
        {
            if (kind != StratagemKind.SentryRocket || state != SentryState.Operational || now >= expiryTick) return;
            if (rocketReloadEndTick < 0 || now < rocketReloadEndTick) return;
            rocketMagazineRemaining = Math.Min(SentrySupport.RocketMagazineSize, Math.Max(0, ammo));
            rocketReloadStartTick = rocketReloadEndTick = -1;
        }

        public void InitializeDelivery(CallRecord call, int impactTick)
        {
            kind = call.kind; owner = call.owner; contractId = call.contractId; callId = call.id;
            initialCapacity = SentrySupport.Capacity(kind); ammo = initialCapacity; emittedShots = 0;
            InitializeRocketMagazine();
            deployTick = impactTick; operationalTick = impactTick + SentrySupport.SetupTicks;
            expiryTick = operationalTick + SentrySupport.LifetimeTicks;
            state = SentryState.Deploying;
            idleScan = SentryIdleScan.Create(call.heading, 0);
            NonSnapTurretRot = idleScan.forwardAngle;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref kind, "sdSentryKind");
            Scribe_References.Look(ref owner, "sdSentryOwner");
            Scribe_Values.Look(ref contractId, "sdSentryContract"); Scribe_Values.Look(ref callId, "sdSentryCall");
            Scribe_Values.Look(ref ammo, "sdSentryReserve"); Scribe_Values.Look(ref emittedShots, "sdSentryEmitted");
            Scribe_Values.Look(ref initialCapacity, "sdSentryInitialCapacity");
            Scribe_Values.Look(ref deployTick, "sdSentryDeployTick", -1);
            Scribe_Values.Look(ref operationalTick, "sdSentryOperationalTick", -1);
            Scribe_Values.Look(ref expiryTick, "sdSentryExpiryTick", -1);
            Scribe_Values.Look(ref retractTick, "sdSentryRetractTick", -1);
            Scribe_Values.Look(ref lastEmissionTick, "sdSentryLastEmission", -1000);
            Scribe_Values.Look(ref lastMuzzleIndex, "sdSentryMuzzleIndex");
            Scribe_Values.Look(ref state, "sdSentryState"); Scribe_Values.Look(ref terminalReason, "sdSentryTerminalReason");
            Scribe_Values.Look(ref lastEmissionSource, "sdSentryLastSource");
            Scribe_Values.Look(ref spinFraction, "sdSentrySpin");
            if (SentrySupport.IsMachineGun(kind)) ExposeGatlingHeat();
            Scribe_Values.Look(ref rotorAngle, "sdSentryRotorAngle");
            Scribe_Values.Look(ref spinUpAnnounced, "sdSentrySpinUpAnnounced");
            Scribe_Values.Look(ref spinDownAnnounced, "sdSentrySpinDownAnnounced");
            Scribe_Deep.Look(ref idleScan, "sdSentryIdleScan");
            if (SentrySupport.IsMortar(kind)) ExposeMortar();
            if (SentrySupport.IsStream(kind)) ExposeStream();
            if (kind == StratagemKind.SentryLaser) ExposeLaser();
            if (kind == StratagemKind.SentryTesla) ExposeTesla();
            Scribe_Values.Look(ref rocketMagazineRemaining, "sdRocketMagazineRemaining", -1);
            Scribe_Values.Look(ref rocketReloadStartTick, "sdRocketReloadStartTick", -1);
            Scribe_Values.Look(ref rocketReloadEndTick, "sdRocketReloadEndTick", -1);
            // Older saves have no capacity field. Their delivered supply is the
            // remaining reserve plus rounds already emitted, never today's new
            // default and never a reason to add ammunition on loading.
            if (Scribe.mode == LoadSaveMode.PostLoadInit && initialCapacity <= 0 && !SentrySupport.IsEnergy(kind))
                initialCapacity = Math.Max(0, ammo + emittedShots);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) InitializeRocketMagazine();
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            // The deployed Thing owns these values, including after the hiring
            // pawn/ship has gone. Loading must never grant fresh ammunition/time.
            if (!respawningAfterLoad && deployTick < 0)
            {
                kind = SentrySupport.KindForDef(def.defName);
                deployTick = SDService.Tick; operationalTick = deployTick + SentrySupport.SetupTicks;
                expiryTick = operationalTick + SentrySupport.LifetimeTicks;
                initialCapacity = SentrySupport.Capacity(kind); ammo = initialCapacity; state = SentryState.Deploying;
                InitializeRocketMagazine();
            }
            SentryIdleScan.Ensure(ref idleScan, SDService.Registry?.GetCall(callId)?.heading ?? Vector3.zero, AimAngle);
            // CE initializes a newly spawned turret to Rotation.AsAngle after
            // delivery captured its heading. Restore only that new-spawn aim;
            // native reloads must retain their saved aim and scan progress.
            if (!respawningAfterLoad) NonSnapTurretRot = idleScan.forwardAngle;
        }

        public override void Tick()
        {
            int now = SDService.Tick;
            if (state == SentryState.Deploying)
            {
                if (now < operationalTick) return;
                state = SentryState.Operational;
                SentrySupport.CompleteDeployment(this);
            }
            if (state == SentryState.Operational)
            {
                if (kind == StratagemKind.SentryLaser && UpdateLaserHeat(now)) return;
                bool spent = !SentrySupport.IsEnergy(kind) && ammo <= 0;
                if (spent || now >= expiryTick) BeginRetraction(spent ? "ammunition_depleted" : "lifetime_expired");
            }
            UpdateRocketReload(now);
            if (state == SentryState.Retracting)
            {
                CheckMachineGunRelease(now);
                EndFiringSound();
                NonSnapTurretRot = Mathf.MoveTowardsAngle(NonSnapTurretRot, 0, 6f);
                spinFraction = Mathf.MoveTowards(spinFraction, 0, 1f / 30f);
                if (kind == StratagemKind.SentryGatling) AdvanceRotor();
                if (now >= retractTick + SentrySupport.RetractionTicks) Destroy(DestroyMode.Vanish);
                return;
            }

            if (SentrySupport.OwnsFireControl(kind))
            {
                // Native comps still tick, including EMP. Only the saved
                // fire controller can commit a round.
                float bearing = AimAngle;
                currentTargetInt = LocalTargetInfo.Invalid;
                suppressAcquisition = true;
                try { base.Tick(); }
                finally { suppressAcquisition = false; }
                if (IsOperational)
                {
                    if (SentrySupport.IsStream(kind)) StreamTick(now, bearing);
                    else if (kind == StratagemKind.SentryTesla) TeslaTick(now);
                    else MortarTick(now, bearing);
                }
                return;
            }

            Verb_SDSentry ownedVerb = AttackVerb as Verb_SDSentry;
            bool stunned = IsStunned;
            // CE ticks an existing verb before its own turret stun check. Keep
            // native building/comps ticking so EMP can expire, but suspend the
            // burst countdown rather than cancelling its saved volley/reserve.
            ownedVerb?.GateStunnedBurst();
            if (!stunned) ownedVerb?.ResolveBurstTarget();
            if (!stunned) ownedVerb?.GateSmokeBurst();
            float previousAim = NonSnapTurretRot;
            bool hasTarget = currentTargetInt.IsValid && (Eligible(currentTargetInt.Thing) || ownedVerb?.HasBurstAim == true);
            if (!stunned && AttackVerb?.state == VerbState.Bursting && hasTarget)
            {
                // CE's stock top update runs between finite bursts. The Gatling
                // has one continuous burst, so keep its bounded physical head
                // traverse alive while CE continues tracking a moving target.
                float wanted = (currentTargetInt.CenterVector3 - DrawPos).Yto0().AngleFlat();
                NonSnapTurretRot = Mathf.MoveTowardsAngle(NonSnapTurretRot, wanted, SentrySupport.TurnSpeed(kind));
            }
            if (kind == StratagemKind.SentryGatling)
            {
                float oldSpin = spinFraction;
                bool wantsSpin = hasTarget && !stunned;
                spinFraction = Mathf.MoveTowards(spinFraction, wantsSpin ? 1f : 0f, wantsSpin ? 1f / 15f : 1f / 30f);
                if (!wantsSpin && oldSpin > 0 && !spinDownAnnounced)
                {
                    GatlingSpinDown();
                    spinDownAnnounced = true; spinUpAnnounced = false;
                }
                AdvanceRotor();
            }
            // Native VerbTick attempts its shot before BurstingTick. Hold its
            // countdown before CE VerbsTick while a replacement is traversed to;
            // returning false from TryCastShot would cancel the remaining volley.
            if (!stunned) ownedVerb?.GateBurstAim();
            base.Tick();
            CheckMachineGunRelease(now);
            // If a burst ended inside VerbsTick, CE also updates its idle top in
            // this same tick. Keep that combined traverse within the same limit.
            NonSnapTurretRot = Mathf.MoveTowardsAngle(previousAim, NonSnapTurretRot, SentrySupport.TurnSpeed(kind));
            if (!currentTargetInt.IsValid && AttackVerb?.state != VerbState.Bursting && !IsStunned)
            {
                // Scan calmly while unengaged. Native acquisition still checks
                // the whole legal area and takes over this head in the same tick.
                NonSnapTurretRot = SentryIdleScan.NextAim(idleScan, previousAim);
            }
            else SentryIdleScan.NotifyBusy(idleScan);
            MaintainFiringSound();
        }

        void AdvanceRotor()
        {
            // The extracted rotor has three barrels. Use the registered source
            // count:24rounds/sec gives eight revolutions/sec for that source.
            int barrels = SentryPresentation.RegistrationFor(this)?.rotorBarrelCount ?? 3;
            if (barrels < 1) barrels = 3;
            rotorAngle = Mathf.Repeat(rotorAngle + spinFraction * (144f / barrels), 360f);
        }

        internal void BeginRetraction(string reason)
        {
            if (state == SentryState.Retracting) return;
            state = SentryState.Retracting; retractTick = SDService.Tick; terminalReason = reason;
            StratagemImpactAudio.SealSentryShots(this);
            AttackVerb?.Reset(); ResetCurrentTarget(); ResetForcedTarget();
            if (kind == StratagemKind.SentryGatling && spinFraction > 0 && !spinDownAnnounced)
            {
                GatlingSpinDown();
                spinDownAnnounced = true; spinUpAnnounced = false;
            }
            EndFiringSound(); SentrySupport.Cue("SD_SentryRetract", Map, DrawPos);
        }

        public override bool Active => IsOperational && base.Active;
        protected override bool CanSetForcedTarget => false;
        public override void OrderAttack(LocalTargetInfo target) { }
        public override void TryOrderAttackWorldTile(RimWorld.Planet.GlobalTargetInfo target, IntVec3? spawnCell = null) { }
        public override AcceptanceReport ClaimableBy(Faction faction) => false;
        public override AcceptanceReport DeconstructibleBy(Faction faction) => false;
        public override IEnumerable<Gizmo> GetGizmos() => Enumerable.Empty<Gizmo>();
        public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Pawn pawn) => Enumerable.Empty<FloatMenuOption>();
        public override IEnumerable<FloatMenuOption> GetMultiSelectFloatMenuOptions(IEnumerable<Pawn> pawns) => Enumerable.Empty<FloatMenuOption>();

        bool Eligible(Thing target)
        {
            if (target == null || target.Destroyed || !target.Spawned || target.Map != Map || target == this) return false;
            if (!target.HostileTo(this)) return false;
            if (!(target is IAttackTarget attack) || attack.ThreatDisabled(this) || !AttackTargetFinder.IsAutoTargetable(attack)) return false;
            if (target is Pawn pawn && (pawn.Dead || pawn.Downed)) return false;
            if (!(target is Pawn) && !(target is Building_Turret)) return false;
            if (SentrySupport.IsMortar(kind)) return MortarReach(target);
            if (kind == StratagemKind.SentryTesla) return TeslaReach(target);
            if (SentrySupport.IsStream(kind)) return StreamReach(target);
            return AttackVerb != null && SentrySmokeVisibility.CanTrack(this, target)
                && AttackVerb.CanHitTargetFrom(Position, target);
        }

        public override LocalTargetInfo TryFindNewTarget()
        {
            if (suppressAcquisition) return LocalTargetInfo.Invalid;
            if (SentrySupport.IsMortar(kind)) return MortarTarget();
            if (SentrySupport.IsStream(kind) || kind == StratagemKind.SentryTesla) return DirectTarget();
            if (!IsOperational || AttackVerb == null || !AttackVerb.Available()) return LocalTargetInfo.Invalid;
            if ((AttackVerb as Verb_SDSentry)?.RetargetBlocked == true) return LocalTargetInfo.Invalid;
            // Cache already includes faction hostility and special hostile mental
            // states. Native CE range/cover/line eligibility is checked before rank.
            List<Thing> eligible = Map.attackTargetsCache.GetPotentialTargetsFor(this)
                .Select(t => t.Thing).Where(Eligible).ToList();
            IEnumerable<Thing> pawns = eligible.Where(t => t is Pawn);
            Thing chosen;
            if (kind == StratagemKind.SentryRocket)
                chosen = pawns.OrderByDescending(t => ((Pawn)t).BodySize)
                    .ThenBy(t => (t.TrueCenter() - this.TrueCenter()).MagnitudeHorizontalSquared())
                    .ThenBy(t => t.thingIDNumber).FirstOrDefault();
            else chosen = pawns.OrderBy(t => (t.TrueCenter() - this.TrueCenter()).MagnitudeHorizontalSquared())
                .ThenBy(t => t.thingIDNumber).FirstOrDefault();
            if (chosen == null) chosen = eligible.Where(t => t is Building_Turret)
                .OrderBy(t => (t.TrueCenter() - this.TrueCenter()).MagnitudeHorizontalSquared())
                .ThenBy(t => t.thingIDNumber).FirstOrDefault();
            return chosen == null ? LocalTargetInfo.Invalid : new LocalTargetInfo(chosen);
        }

        public override void BeginBurst()
        {
            if (IsStunned || SentrySupport.OwnsFireControl(kind)) return;
            if (!IsOperational || !Eligible(currentTargetInt.Thing)) { ResetCurrentTarget(); return; }
            Verb_SDSentry verb = AttackVerb as Verb_SDSentry;
            if (kind == StratagemKind.SentryRocket && !RocketReadyToFire)
            { burstWarmupTicksLeft = 1; return; }
            if (verb != null && verb.Recovering(kind, lastEmissionTick))
            { burstWarmupTicksLeft = 1; return; }
            // Acquire the largest currently legal body at the start of a new
            // rocket volley, rather than locking it early during the recovery.
            if (kind == StratagemKind.SentryRocket)
            {
                LocalTargetInfo best = TryFindNewTarget();
                if (!best.IsValid) { ResetCurrentTarget(); return; }
                currentTargetInt = best;
            }
            float wanted = (currentTargetInt.CenterVector3 - DrawPos).Yto0().AngleFlat();
            if (Mathf.Abs(Mathf.DeltaAngle(NonSnapTurretRot, wanted)) > SentrySupport.TurnSpeed(kind)
                || (kind == StratagemKind.SentryGatling && spinFraction < .999f))
            {
                if (kind == StratagemKind.SentryRocket && verb != null) verb.burstAimWaitTicks++;
                burstWarmupTicksLeft = 1; return;
            }
            base.BeginBurst();
        }

        // A valid volley target stays locked. The owned Rocket verb replaces an
        // invalid one through this same eligibility/ranking policy before firing.
        public bool CanContinueTarget(Thing target) => Eligible(target);
        internal void SetBurstTarget(LocalTargetInfo target) => currentTargetInt = target;

        internal void RecordEmission(Verb_SDSentry verb, ProjectileCE projectile, Vector3 source)
        {
            if (ammo <= 0) throw new InvalidOperationException("Sentry emitted a round after its sealed supply was depleted.");
            if (kind == StratagemKind.SentryRocket && !RocketReadyToFire)
                throw new InvalidOperationException("Rocket Sentry emitted before its loaded magazine or firing clock was ready.");
            if (SentrySupport.IsMachineGun(kind)) HeatBarrels();
            ammo--; emittedShots++; lastEmissionTick = SDService.Tick;
            if (kind == StratagemKind.SentryRocket)
            {
                rocketMagazineRemaining--;
                if (rocketMagazineRemaining == 0 && ammo > 0)
                {
                    rocketReloadStartTick = SDService.Tick;
                    rocketReloadEndTick = SDService.Tick + SentrySupport.RocketReloadTicks;
                }
            }
            lastEmissionSource = source; lastMuzzleIndex = verb.MuzzleIndex;
            SentryEmission observation = new SentryEmission {
                tick = SDService.Tick, sentryId = thingIDNumber, callId = callId, kind = kind,
                projectileId = projectile?.thingIDNumber ?? -1, targetId = verb.CurrentTarget.Thing?.thingIDNumber ?? -1,
                ammoRemaining = ammo, source = source, shotHeight = ShotHeight,
                engagementTargetId = verb.engagementTargetId, targetLostTick = verb.targetLostTick,
                retargetReadyTick = verb.retargetReadyTick, volleySerial = verb.volleySerial, volleyShot = verb.volleyShots,
                aimCell = verb.CurrentTarget.IsValid ? verb.CurrentTarget.Cell : IntVec3.Invalid,
                headAngle = AimAngle, shotRotation = verb.EmissionShotRotation, shotAngle = verb.EmissionShotAngle,
                continuingAtLastCell = verb.firingAtLastCell
            };
            SentrySupport.ObserveEmission(this, observation);
            if (kind == StratagemKind.SentryGatling)
            {
                StartGatlingAudio();
            }
            else if (kind == StratagemKind.SentryMachineGun)
                PlayMachineGunShot(verb);
            else if (kind == StratagemKind.SentryAutocannon)
            {
                using (StratagemImpactAudio.EnterSentryShot(this))
                    SentrySupport.Cue("SD_SentryAutocannonShot", Map, source);
            }
            else SentrySupport.Cue("SD_SentryRocketShot", Map, source);
        }

        public override string GetInspectString()
        {
            string ship = SDService.Registry?.GetContract(contractId)?.ShipLabel;
            string status = state == SentryState.Deploying ? "Deploying: " + SDService.Seconds(operationalTick - SDService.Tick)
                : state == SentryState.Retracting ? "Retracting: " + SDService.Seconds(retractTick + SentrySupport.RetractionTicks - SDService.Tick)
                : "Operational: " + SDService.Seconds(expiryTick - SDService.Tick) + " remaining";
            string ammunition = kind == StratagemKind.SentryRocket
                ? "\nLoaded rockets: " + RocketMagazineRemaining + " / " + SentrySupport.RocketMagazineSize
                    + " · Spare magazines: " + RocketSpareMagazines
                    + (RocketReloading ? "\nReloading: " + SDService.Seconds(rocketReloadEndTick - SDService.Tick) : "")
                    + "\nTotal rockets: " + ammo + " / " + Capacity
                : kind == StratagemKind.SentryTesla ? TeslaStatus
                : kind == StratagemKind.SentryLaser ? LaserStatus
                : kind == StratagemKind.SentryFlame ? "\nFuel: " + ammo + " / " + Capacity
                : "\nSealed ammunition: " + ammo + " / " + Capacity;
            return status + ammunition
                + "\nOperator: " + (owner?.LabelShort ?? "unavailable")
                + (string.IsNullOrEmpty(ship) ? "" : "\n" + ship);
        }

        void MaintainFiringSound()
        {
            bool firing = kind == StratagemKind.SentryGatling && IsOperational && !IsStunned
                && SDService.Tick - lastEmissionTick <= 4 && Map == Find.CurrentMap;
            if (!firing || !spinUpAnnounced || Time.realtimeSinceStartup < gatlingLoopAt)
            { EndFiringSound(); return; }
            if (firingSustain == null || firingSustain.Ended)
            {
                SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail("SD_SentryGatlingSustain");
                firingSustain = sound?.TrySpawnSustainer(SoundInfo.InMap(new TargetInfo(Position, Map), MaintenanceType.PerTick));
            }
            firingSustain?.Maintain();
        }
        void EndFiringSound() { firingSustain?.End(); firingSustain = null; }
        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        { StratagemImpactAudio.SealSentryShots(this); EndFiringSound(); base.DeSpawn(mode); }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (!Destroyed && state == SentryState.Deploying)
                SentrySupport.FailCall(callId, "destroyed_during_setup");
            StratagemImpactAudio.SealSentryShots(this);
            EndFiringSound();
            // Authored shutdown leaves no loot or usable permanent building.
            base.Destroy(mode);
        }
        public override void DrawAt(Vector3 drawLoc, bool flip = false) => SentryPresentation.Draw(this, drawLoc);
    }

    public sealed partial class Verb_SDSentry : Verb_ShootCE
    {
        static readonly AccessTools.FieldRef<Verb_LaunchProjectileCE, float> EstimatedRange =
            AccessTools.FieldRefAccess<Verb_LaunchProjectileCE, float>("estimatedTargDist");
        public const int GatlingConfirmationTicks = 12, AutocannonConfirmationTicks = 18;
        public const int ACGapFirst = 22, ACGapSecond = 23;
        public int nextShotTick = -1, cadencePhase, volleyStartTick = -1;
        public int volleyShots, volleySerial, burstTargetReplacements, burstAimWaitTicks;
        public IntVec3 lastAimCell = IntVec3.Invalid;
        public int engagementTargetId = -1, targetLostTick = -1, retargetReadyTick = -1;
        public bool firingAtLastCell;
        ProjectileCE lastProjectile;
        Vector3 emittedSource;
        bool trackingRangeValid;
        int trackingTargetId = -1, savedGatlingNativeShots = -1;
        float trackingRangeErrorUnit, trackingReportRange = -1, trackingTargetHeight = -1;
        float savedGatlingEstimatedRange = -1;
        public int MuzzleIndex { get; private set; }
        public Building_SDSentry Sentry => caster as Building_SDSentry;
        public override CompAmmoUser CompAmmo => null;
        public override float ShotHeight => Sentry?.ShotHeight ?? base.ShotHeight;
        protected override bool ShouldAim => false;
        // CE otherwise reuses the first shot's cached bearing for an entire
        // native burst. These two roles keep firing while their physical heads
        // traverse, so each real shot needs CE's current target solution before
        // its spread/recoil is translated to the visible barrel bearing.
        protected override bool LockRotationAndAngle => ContinuousOrVolley ? false : base.LockRotationAndAngle;
        public override bool Available() => Sentry?.IsOperational == true && !Sentry.SentryStunned && !SentrySupport.OwnsFireControl(Sentry.kind) && base.Available();
        bool ContinuousOrVolley => Sentry != null && (SentrySupport.IsMachineGun(Sentry.kind) || Sentry.kind == StratagemKind.SentryAutocannon);
        public bool SmokeBlocked => Sentry != null && currentTarget.IsValid
            && !SentrySmokeVisibility.CanTrack(Sentry, currentTarget);
        public bool HasBurstAim => Sentry?.IsOperational == true && state == VerbState.Bursting && currentTarget.IsValid && !SmokeBlocked
            && (Sentry?.CanContinueTarget(currentTarget.Thing) == true
                || ContinuousOrVolley && firingAtLastCell && lastAimCell.InBounds(Sentry.Map));
        public bool RetargetBlocked => Sentry?.kind == StratagemKind.SentryAutocannon && state != VerbState.Bursting
            && firingAtLastCell && SDService.Tick < retargetReadyTick;
        public float EmissionShotRotation => shotRotation;
        public float EmissionShotAngle => shotAngle;
        public float NativeEstimatedRange => EstimatedRange(this);
        public int NativeShotCount => numShotsFired;
        public bool TrackingRangeValid => trackingRangeValid;
        public int TrackingTargetId => trackingTargetId;
        public float TrackingRangeErrorUnit => trackingRangeErrorUnit;
        public float TrackingReportRange => trackingReportRange;
        public float TrackingTargetHeight => trackingTargetHeight;

        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Values.Look(ref nextShotTick, "sdSentryNextShot", -1);
            Scribe_Values.Look(ref cadencePhase, "sdSentryCadence");
            Scribe_Values.Look(ref volleyStartTick, "sdSentryVolleyStart", -1);
            Scribe_Values.Look(ref volleyShots, "sdSentryVolleyShots", -1);
            Scribe_Values.Look(ref volleySerial, "sdSentryVolleySerial");
            Scribe_Values.Look(ref burstTargetReplacements, "sdSentryBurstReplacements");
            Scribe_Values.Look(ref burstAimWaitTicks, "sdSentryBurstAimWait");
            Scribe_Values.Look(ref lastAimCell, "sdSentryLastAimCell", IntVec3.Invalid);
            Scribe_Values.Look(ref engagementTargetId, "sdSentryEngagementTarget", -1);
            Scribe_Values.Look(ref targetLostTick, "sdSentryTargetLostTick", -1);
            Scribe_Values.Look(ref retargetReadyTick, "sdSentryRetargetReadyTick", -1);
            Scribe_Values.Look(ref firingAtLastCell, "sdSentryFiringAtLastCell");
            int muzzle = MuzzleIndex; Scribe_Values.Look(ref muzzle, "sdSentryVerbMuzzle"); MuzzleIndex = muzzle;
            Scribe_Values.Look(ref trackingRangeValid, "sdSentryTrackingRangeValid");
            Scribe_Values.Look(ref trackingTargetId, "sdSentryTrackingRangeTarget", -1);
            Scribe_Values.Look(ref trackingRangeErrorUnit, "sdSentryTrackingRangeError");
            Scribe_Values.Look(ref trackingReportRange, "sdSentryTrackingReportRange", -1);
            Scribe_Values.Look(ref trackingTargetHeight, "sdSentryTrackingTargetHeight", -1);
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                bool machineGun = SentrySupport.IsMachineGun(Sentry?.kind);
                savedGatlingNativeShots = machineGun ? numShotsFired : -1;
                savedGatlingEstimatedRange = machineGun ? EstimatedRange(this) : -1;
            }
            // CE leaves both its range cache and recoil shot counter transient.
            // Restore only the machine gun paths. Other CE verbs retain
            // their native serialization and older saves keep native defaults.
            Scribe_Values.Look(ref savedGatlingNativeShots, "sdSentryGatlingNativeShots", -1);
            Scribe_Values.Look(ref savedGatlingEstimatedRange, "sdSentryGatlingEstimatedRange", -1);
            // The deep-loaded verb can run before CE wires its caster. This
            // nonnegative saved marker is written only for our machine guns.
            if (Scribe.mode == LoadSaveMode.PostLoadInit && savedGatlingNativeShots >= 0)
            {
                numShotsFired = savedGatlingNativeShots;
                if (Finite(savedGatlingEstimatedRange) && savedGatlingEstimatedRange >= 0)
                    EstimatedRange(this) = savedGatlingEstimatedRange;
            }
            if (Scribe.mode == LoadSaveMode.PostLoadInit && volleyShots < 0)
                volleyShots = state == VerbState.Bursting ? Math.Max(0, ShotsPerBurst - burstShotsLeft) : 0;
            if (Scribe.mode == LoadSaveMode.PostLoadInit && !lastAimCell.IsValid && currentTarget.IsValid)
                RememberAim(currentTarget);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && Sentry?.kind == StratagemKind.SentryAutocannon
                && state == VerbState.Bursting && nextShotTick < 0 && volleyStartTick >= 0)
                nextShotTick = volleyStartTick + ACGapFirst + (volleyShots >= 2 ? ACGapSecond : 0);
        }
        public override void WarmupComplete()
        {
            // This callback starts an actual new native burst. The explicit
            // volley clock remains independent of CE's per-target shot counter.
            volleyShots = 0;
            if (SentrySupport.IsMachineGun(Sentry?.kind)) InvalidateTrackingRange();
            if (ContinuousOrVolley)
            {
                RememberAim(currentTarget); firingAtLastCell = false;
                targetLostTick = retargetReadyTick = -1;
            }
            base.WarmupComplete();
        }
        void RememberAim(LocalTargetInfo target)
        {
            if (!target.IsValid) return;
            lastAimCell = target.Cell;
            if (target.HasThing) engagementTargetId = target.Thing.thingIDNumber;
        }
        void ContinueAtLastCell()
        {
            if (!lastAimCell.IsValid && currentTarget.IsValid) RememberAim(currentTarget);
            if (targetLostTick < 0) targetLostTick = SDService.Tick;
            firingAtLastCell = true;
            if (lastAimCell.InBounds(Sentry.Map))
            {
                currentTarget = new LocalTargetInfo(lastAimCell);
                Sentry.SetBurstTarget(currentTarget);
            }
        }
        internal void ResolveBurstTarget()
        {
            if (ResolveMachineGunBurst()) return;
            if (Sentry?.IsOperational != true) return;
            if (state == VerbState.Bursting && SmokeBlocked)
            {
                // Losing visibility is not a dead target: never convert it to
                // a last-cell shot through smoke. Keep the native burst and
                // owned clocks if every candidate is obscured, or redirect the
                // remaining shots using the same legal-target ranking.
                LocalTargetInfo visibleReplacement = Sentry.TryFindNewTarget();
                if (visibleReplacement.IsValid)
                {
                    currentTarget = visibleReplacement; Sentry.SetBurstTarget(visibleReplacement);
                    RememberAim(visibleReplacement); numShotsFired = 0; InvalidateTrackingRange();
                    firingAtLastCell = false; targetLostTick = retargetReadyTick = -1;
                    burstTargetReplacements++;
                }
                return;
            }
            if (Sentry.kind == StratagemKind.SentryRocket)
            {
                if (state != VerbState.Bursting || Sentry.CanContinueTarget(currentTarget.Thing)) return;
                LocalTargetInfo rocketReplacement = Sentry.TryFindNewTarget();
                if (!rocketReplacement.IsValid) return;
                currentTarget = rocketReplacement; Sentry.SetBurstTarget(rocketReplacement);
                burstTargetReplacements++; return;
            }
            if (!ContinuousOrVolley || volleyShots <= 0) return;
            if (state != VerbState.Bursting)
            {
                // A target can fall after the third shell has already left.
                // Confirm that loss once; do not reset the delay on every tick
                // or when the native game is loaded midway through recovery.
                if (Sentry.kind == StratagemKind.SentryAutocannon)
                {
                    if (!firingAtLastCell && currentTarget.HasThing && !Sentry.CanContinueTarget(currentTarget.Thing)) ContinueAtLastCell();
                    if (firingAtLastCell && retargetReadyTick < 0) retargetReadyTick = SDService.Tick + AutocannonConfirmationTicks;
                    if (RetargetBlocked) Sentry.SetBurstTarget(LocalTargetInfo.Invalid);
                }
                return;
            }
            if (!firingAtLastCell && Sentry.CanContinueTarget(currentTarget.Thing))
            { RememberAim(currentTarget); return; }
            ContinueAtLastCell();
            if (Sentry.kind == StratagemKind.SentryAutocannon) return; // Finish this same three-shell volley.
            if (retargetReadyTick < 0) retargetReadyTick = targetLostTick + GatlingConfirmationTicks;
            if (SDService.Tick < retargetReadyTick) return;
            LocalTargetInfo replacement = Sentry.TryFindNewTarget();
            if (replacement.IsValid)
            {
                currentTarget = replacement; Sentry.SetBurstTarget(replacement); RememberAim(replacement);
                // CE samples its estimated range only on the first shot at a
                // target. Refresh that native solution without restarting our
                // saved engagement, reserve accounting or alternating cadence.
                numShotsFired = 0;
                InvalidateTrackingRange();
                firingAtLastCell = false; targetLostTick = retargetReadyTick = -1;
                burstTargetReplacements++;
            }
            else
            {
                // Engagement ended. The gun stops instead of emptying its whole
                // reserve into an abandoned point on the ground.
                Reset(); Sentry.SetBurstTarget(LocalTargetInfo.Invalid);
                firingAtLastCell = false; targetLostTick = retargetReadyTick = -1;
            }
        }
        internal void GateBurstAim()
        {
            if (state != VerbState.Bursting || Sentry?.IsOperational != true) return;
            if (Sentry.kind != StratagemKind.SentryRocket && Sentry.kind != StratagemKind.SentryMachineGun) return;
            // Old saves can resume inside the former two-shot native volley.
            // Protect that path as well as BeginBurst with the owned supply clock.
            if (Sentry.kind == StratagemKind.SentryRocket && !Sentry.RocketReadyToFire)
            { ticksToNextBurstShot = Math.Max(2, ticksToNextBurstShot); return; }
            if (!Sentry.CanContinueTarget(currentTarget.Thing)) return;
            float wanted = (currentTarget.CenterVector3 - Sentry.DrawPos).Yto0().AngleFlat();
            if (Mathf.Abs(Mathf.DeltaAngle(Sentry.AimAngle, wanted)) <= SentrySupport.TurnSpeed(Sentry.kind)) return;
            ticksToNextBurstShot = Math.Max(2, ticksToNextBurstShot);
            burstAimWaitTicks++;
        }
        internal void GateStunnedBurst()
        {
            if (Sentry?.SentryStunned != true || state != VerbState.Bursting) return;
            // Native VerbTick decrements this once before attempting a shot.
            // Counteract only that decrement; normal cadence clocks, remaining
            // volley shots, ammunition and service expiry keep their identity.
            ticksToNextBurstShot = Math.Max(2, ticksToNextBurstShot + 1);
        }
        internal void GateSmokeBurst()
        {
            if (state != VerbState.Bursting || !SmokeBlocked) return;
            // Counter only native VerbTick's impending decrement. Do not reset
            // the volley, magazine, reserve, recovery or service-expiry clocks.
            ticksToNextBurstShot = Math.Max(2, ticksToNextBurstShot + 1);
        }
        public override bool TryCastShot()
        {
            if (Sentry?.IsOperational != true || Sentry.SentryStunned) return false;
            if (SmokeBlocked) return false;
            if (Sentry.kind == StratagemKind.SentryRocket)
            {
                if (!Sentry.RocketReadyToFire) return false;
                if (!Sentry.CanContinueTarget(currentTarget.Thing)) return false;
                float wanted = (currentTarget.CenterVector3 - Sentry.DrawPos).Yto0().AngleFlat();
                if (Mathf.Abs(Mathf.DeltaAngle(Sentry.AimAngle, wanted)) > SentrySupport.TurnSpeed(Sentry.kind)) return false;
            }
            else
            {
                ResolveBurstTarget();
                if (!HasBurstAim) return false;
            }
            // Supplying no CompAmmoUser keeps this native CE shot independent of
            // the user's optional ammo mode and of external colony supplies.
            // Suppress CE's separate vanilla-LOS retarget branch. The owned
            // resolver preserves valid targets and ranks invalid replacements.
            doRetarget = false;
            return base.TryCastShot();
        }
        protected override bool KeepBurstOnNoShootLine(bool suppressiveFire, out ShootLine shootLine)
        {
            if (SmokeBlocked) { shootLine = default(ShootLine); return false; }
            if (ContinuousOrVolley && state == VerbState.Bursting && volleyShots > 0
                && firingAtLastCell && lastAimCell.InBounds(Sentry.Map))
            {
                // This is a real shot into the last known cell. CE still owns
                // collision, including any wall/friendly now in the barrel's way.
                shootLine = new ShootLine(Sentry.Position, lastAimCell);
                lastShootLine = shootLine; lastExactPos = lastAimCell.ToVector3Shifted();
                return true;
            }
            return base.KeepBurstOnNoShootLine(suppressiveFire, out shootLine);
        }
        protected override ProjectileCE SpawnProjectile()
        {
            ProjectileCE projectile = base.SpawnProjectile(); lastProjectile = projectile;
            if (projectile is SDSentryBullet owned)
            {
                owned.sentryCallId = Sentry.callId; owned.sentryContractId = Sentry.contractId;
                owned.sentryId = Sentry.thingIDNumber; owned.sentryKind = Sentry.kind;
            }
            return projectile;
        }
        public override void ShiftTarget(ShiftVecReport report, Vector3 location, out float targetHeight,
            bool calculateMechanicalOnly = false, bool isInstant = false)
        {
            bool trackRange = SentrySupport.IsMachineGun(Sentry?.kind) && !calculateMechanicalOnly
                && !firingAtLastCell && report.target.HasThing;
            int targetId = trackRange ? report.target.Thing.thingIDNumber : -1;
            float rangeShift = trackRange ? report.distShift : 0;
            if (trackRange && numShotsFired > 0)
            {
                // Native CE samples this cache once per burst. A continuous
                // Gatling engagement must carry its sampled error with a live
                // target instead of retaining the target's original distance.
                // Keep the counter intact: CE also uses it to calculate recoil.
                if (trackingRangeValid && trackingTargetId == targetId
                    && Finite(report.shotDist) && Finite(rangeShift))
                    EstimatedRange(this) = report.shotDist + trackingRangeErrorUnit * rangeShift;
                else
                    EstimatedRange(this) = report.GetRandDist();
            }
            base.ShiftTarget(report, location, out targetHeight, calculateMechanicalOnly, isInstant);
            if (trackRange)
            {
                float estimated = EstimatedRange(this);
                if (Finite(estimated) && Finite(report.shotDist) && Finite(rangeShift) && rangeShift >= 0)
                {
                    if (!trackingRangeValid || trackingTargetId != targetId || numShotsFired == 0)
                        trackingRangeErrorUnit = rangeShift > .000001f
                            ? Mathf.Clamp((estimated - report.shotDist) / rangeShift, -1f, 1f) : 0;
                    trackingRangeValid = true; trackingTargetId = targetId;
                    trackingReportRange = report.shotDist; trackingTargetHeight = targetHeight;
                }
                else InvalidateTrackingRange();
            }
            if (Sentry == null) return;
            MuzzleIndex = Sentry.emittedShots;
            Vector3 oldOrigin = new Vector3(sourceLoc.x, ShotHeight, sourceLoc.y);
            emittedSource = SentryPresentation.MuzzleFor(Sentry, MuzzleIndex);
            emittedSource.y = ShotHeight;
            Vector3 newOrigin = new Vector3(emittedSource.x, ShotHeight, emittedSource.z);
            Vector3 destination = new Vector3(newTargetLoc.x, targetHeight, newTargetLoc.y);
            Vector3 elevationDestination = calculateMechanicalOnly ? destination
                : PointBlankElevationDestination(newOrigin, destination);
            // Retain CE's target leading, recoil, spread and height adjustment;
            // only translate its trajectory origin to the registered visible mouth.
            shotAngle += ShotAngle(newOrigin, elevationDestination) - ShotAngle(oldOrigin, destination);
            shotRotation += Mathf.DeltaAngle(ShotRotation(oldOrigin, destination), ShotRotation(newOrigin, destination));
            if (ContinuousOrVolley)
            {
                // Fire in the physical head's direction even during traverse.
                // Preserve CE's leading/spread/recoil relative to that bearing;
                // the current target does not teleport the gun's aim onto it.
                Vector3 barrel = Quaternion.AngleAxis(Sentry.AimAngle, Vector3.up) * Vector3.forward;
                shotRotation += Mathf.DeltaAngle(ShotRotation(newOrigin, location), ShotRotation(newOrigin, newOrigin + barrel));
            }
            sourceLoc = new Vector2(emittedSource.x, emittedSource.z);
            distance = (newTargetLoc - sourceLoc).magnitude;
        }
        Vector3 PointBlankElevationDestination(Vector3 origin, Vector3 destination)
        {
            if (!SentrySupport.IsMachineGun(Sentry?.kind) || firingAtLastCell
                || !(currentTarget.Thing is Pawn pawn) || !pawn.Spawned || pawn.Dead || pawn.Downed
                || pawn.Map != Sentry.Map) return destination;
            Vector3 barrel = Quaternion.AngleAxis(Sentry.AimAngle, Vector3.up) * Vector3.forward;
            if (Vector3.Dot(destination - origin, barrel) >= 0) return destination;
            Bounds bounds = CE_Utility.GetBoundsFor(pawn);
            if (origin.x < bounds.min.x || origin.x > bounds.max.x
                || origin.z < bounds.min.z || origin.z > bounds.max.z) return destination;
            float exit = float.PositiveInfinity;
            if (Mathf.Abs(barrel.x) > .000001f)
                exit = Mathf.Min(exit, ((barrel.x > 0 ? bounds.max.x : bounds.min.x) - origin.x) / barrel.x);
            if (Mathf.Abs(barrel.z) > .000001f)
                exit = Mathf.Min(exit, ((barrel.z > 0 ? bounds.max.z : bounds.min.z) - origin.z) / barrel.z);
            if (!Finite(exit) || exit <= 0) return destination;
            // A long registered mouth can already overhang a tiny adjacent pawn.
            // An unsigned center distance then aims past that pawn when the head
            // keeps its physical bearing. Depress within the remaining forward
            // body footprint; CE still supplies height, error and real collision.
            // Keep this point out of horizontal rebasing, which must retain the
            // original CE destination and the actual traversing head direction.
            Vector3 interior = origin + barrel * (exit * .5f);
            interior.y = destination.y;
            return interior;
        }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        void InvalidateTrackingRange()
        {
            trackingRangeValid = false; trackingTargetId = -1;
            trackingRangeErrorUnit = 0; trackingReportRange = trackingTargetHeight = -1;
        }
        protected override bool OnCastSuccessful()
        {
            bool success = base.OnCastSuccessful();
            if (!success || Sentry == null) return success;
            if (volleyShots == 0) { volleyStartTick = SDService.Tick; volleySerial++; }
            volleyShots++;
            if (Sentry.kind == StratagemKind.SentryAutocannon && volleyShots >= ShotsPerBurst && firingAtLastCell)
                retargetReadyTick = SDService.Tick + AutocannonConfirmationTicks;
            Sentry.RecordEmission(this, lastProjectile, emittedSource);
            if (Sentry.kind == StratagemKind.SentryGatling)
            {
                int interval = (cadencePhase++ & 1) == 0 ? 2 : 3;
                nextShotTick = SDService.Tick + interval;
            }
            else if (Sentry.kind == StratagemKind.SentryMachineGun)
                nextShotTick = SDService.Tick + verbProps.ticksBetweenBurstShots;
            else if (Sentry.kind == StratagemKind.SentryAutocannon && volleyShots < ShotsPerBurst)
                nextShotTick = SDService.Tick + (volleyShots == 1 ? ACGapFirst : ACGapSecond);
            else if (Sentry.kind == StratagemKind.SentryRocket)
                nextShotTick = SDService.Tick + SentrySupport.RocketShotTicks;
            return true;
        }
        public override void BurstingTick()
        {
            base.BurstingTick();
            if (Sentry?.SentryStunned == true || SmokeBlocked) return;
            if (ContinuousOrVolley && state == VerbState.Bursting)
                ticksToNextBurstShot = Math.Max(1, nextShotTick - SDService.Tick);
        }
    }
}
