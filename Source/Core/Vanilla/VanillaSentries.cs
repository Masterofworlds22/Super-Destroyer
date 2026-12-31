using System;
using System.Collections.Generic;
using System.Linq;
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

    // A temporary native turret. Its sealed supply is owned by this Thing;
    // the native gun never draws ammunition from colony storage.
    public sealed partial class Building_SDSentry : Building_TurretGun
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
        float aimAngle;
        float OwnedAim { get => aimAngle; set { aimAngle = Mathf.Repeat(value, 360f); if (top != null) top.CurRotation = aimAngle; } }
        void ResetCurrentTarget() { currentTargetInt = LocalTargetInfo.Invalid; }
        void ResetForcedTarget() { forcedTarget = LocalTargetInfo.Invalid; }
        public float AimAngle => aimAngle;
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
            OwnedAim = idleScan.forwardAngle;
        }

        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Values.Look(ref aimAngle, "sdNativeSentryAim");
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
            // Native spawning initializes the turret top after
            // delivery captured its heading. Restore only that new-spawn aim;
            // native reloads must retain their saved aim and scan progress.
            OwnedAim = respawningAfterLoad ? aimAngle : idleScan.forwardAngle;
        }

        protected override void Tick()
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
                OwnedAim = Mathf.MoveTowardsAngle(OwnedAim, 0, 6f);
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
            // Native turret stun skips VerbsTick. Keep building/comps ticking so
            // EMP can expire and shift only the owned absolute firing deadline.
            ownedVerb?.GateStunnedBurst();
            if (!stunned) ownedVerb?.ResolveBurstTarget();
            if (!stunned) ownedVerb?.GateSmokeBurst();
            float previousAim = OwnedAim;
            bool hasTarget = currentTargetInt.IsValid && (Eligible(currentTargetInt.Thing) || ownedVerb?.HasBurstAim == true);
            if (!stunned && AttackVerb?.state == VerbState.Bursting && hasTarget)
            {
                // The native top update runs between finite bursts. The Gatling
                // has one continuous burst, so keep its bounded physical head
                // traverse alive while the native verb tracks its moving target.
                float wanted = (currentTargetInt.CenterVector3 - DrawPos).Yto0().AngleFlat();
                OwnedAim = Mathf.MoveTowardsAngle(OwnedAim, wanted, SentrySupport.TurnSpeed(kind));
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
            // countdown before native VerbsTick while traversing a replacement;
            // returning false from TryCastShot would cancel the remaining volley.
            if (!stunned) ownedVerb?.GateBurstAim();
            base.Tick();
            CheckMachineGunRelease(now);
            // If a burst ended inside VerbsTick, native code updates its idle top in
            // this same tick. Keep that combined traverse within the same limit.
            OwnedAim = Mathf.MoveTowardsAngle(previousAim, top.CurRotation, SentrySupport.TurnSpeed(kind));
            if (!currentTargetInt.IsValid && AttackVerb?.state != VerbState.Bursting && !IsStunned)
            {
                // Scan calmly while unengaged. Native acquisition still checks
                // the whole legal area and takes over this head in the same tick.
                OwnedAim = SentryIdleScan.NextAim(idleScan, previousAim);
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
            AttackVerb?.Reset(); ResetCurrentTarget(); ResetForcedTarget();
            if (kind == StratagemKind.SentryGatling && spinFraction > 0 && !spinDownAnnounced)
            {
                GatlingSpinDown();
                spinDownAnnounced = true; spinUpAnnounced = false;
            }
            VanillaBarrageAudio.SealSentryShots(this);
            EndFiringSound(); SentrySupport.Cue("SD_SentryRetract", Map, DrawPos);
        }

        protected override bool CanSetForcedTarget => false;
        public override void OrderAttack(LocalTargetInfo target) { }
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
            // states. Native range/cover/line eligibility is checked before rank.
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

        protected override void BeginBurst()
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
            if (Mathf.Abs(Mathf.DeltaAngle(OwnedAim, wanted)) > SentrySupport.TurnSpeed(kind)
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

        internal void RecordEmission(Verb_SDSentry verb, Projectile projectile, Vector3 source)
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
                using (VanillaBarrageAudio.EnterSentryShot(this, projectile?.thingIDNumber ?? -1, emittedShots - 1))
                SentrySupport.Cue("SD_SentryAutocannonShot", Map, source);
            }
            else
            {
                using (VanillaBarrageAudio.EnterRocketShot(this, projectile?.thingIDNumber ?? -1, emittedShots - 1))
                    SentrySupport.Cue("SD_SentryRocketShot", Map, source);
            }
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
        { VanillaBarrageAudio.SealSentryShots(this); EndFiringSound(); base.DeSpawn(mode); }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (!Destroyed && state == SentryState.Deploying)
                SentrySupport.FailCall(callId, "destroyed_during_setup");
            VanillaBarrageAudio.SealSentryShots(this); EndFiringSound();
            // Authored shutdown leaves no loot or usable permanent building.
            base.Destroy(mode);
        }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false) => SentryPresentation.Draw(this, drawLoc);
    }

}
