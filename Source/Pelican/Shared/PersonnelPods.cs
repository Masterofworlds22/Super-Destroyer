using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
#if !SD_VANILLA
using CombatExtended;
#endif
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace SuperDestroyer.PelicanConcept
{
    // Concept only: the native-derived expedition remains the single physical
    // passenger owner until release. A visual pod never owns/copies a pawn.
    public static class PersonnelPods
    {
        public const int DescentTicks = 132, StaggerTicks = 12, ReleaseDelayTicks = 28, EmergenceTicks = 36, StepOutTicks = 18;
        public const int ShellHoldTicks = 180, ShellFadeTicks = 120;
        public const float DropRadius = PersonnelLanding.Radius, MinimumPodSpacing = 2f;
        static readonly ConcurrentDictionary<Pawn, Thing_SDPersonnelHellpod> emerging = new ConcurrentDictionary<Pawn, Thing_SDPersonnelHellpod>();

        public static IEnumerable<Thing_SDPersonnelHellpod> LiveFor(ExpeditionFlight flight)
            => Find.Maps.SelectMany(SentrySupport.PersonnelOn).OfType<Thing_SDPersonnelHellpod>()
                .Where(p => !p.Destroyed && p.Flight == flight);

        public static bool TryDeploy(ExpeditionFlight flight, List<ActiveTransporterInfo> payloads,
            Map map, IntVec3 center, out string reason)
            => TryDeploy(flight, payloads, map, center, null, out reason);

        public static bool TryDeploy(ExpeditionFlight flight, List<ActiveTransporterInfo> payloads,
            Map map, IntVec3 center, List<IntVec3> exactCells, out string reason)
        {
            reason = null;
            if (flight == null || map == null || !center.InBounds(map))
            { reason = "Deployment map or flight is unavailable."; return false; }
            if (LiveFor(flight).Any(p => !p.Released) && flight.Phase != ExpeditionPhase.RecoveryHold)
            { reason = "This flight already has incoming personnel pods."; return false; }
            Pawn[] crew = flight.Passengers.Where(p => p != null && !p.Destroyed && !p.Spawned).ToArray();
            if (crew.Length < 1 || crew.Length > 4)
            { reason = "Deployment requires one to four passengers aboard."; return false; }
            ThingDef podDef = DefDatabase<ThingDef>.GetNamedSilentFail("SDPC_PersonnelHellpod");
            if (podDef == null || Art == null || !Art.GroundRegistered)
            { reason = "Personnel pod definition or accepted Hellpod artwork is unavailable."; return false; }
            List<IntVec3> cells;
            if (exactCells == null)
            {
                if (!TryPlanDrop(map, center, crew.Length, out cells, out reason)) return false;
            }
            else
            {
                cells = exactCells.ToList();
                if (!ValidateChosenCells(map, center, cells, crew.Length, out reason)) return false;
            }
            // Replacing blocked visual pods is safe only after the entire new
            // plan validates. Their real passengers still belong to the native
            // flight. Completed/released shells are never removed here.
            if (flight.Phase == ExpeditionPhase.RecoveryHold) CancelUnreleasedVisuals(flight);
            // Preflight all cells before creating any visual. Native transport
            // custody is unchanged if this transaction cannot begin.
            var created = new List<Thing_SDPersonnelHellpod>();
            try
            {
                int now = Find.TickManager.TicksGame;
                for (int i = 0; i < crew.Length; i++)
                {
                    var pod = (Thing_SDPersonnelHellpod)ThingMaker.MakeThing(podDef);
                    pod.Initialize(flight, crew[i], map, cells[i], now + 24 + i * StaggerTicks);
                    GenSpawn.Spawn(pod, cells[i], map, Rot4.North, WipeMode.Vanish);
                    created.Add(pod);
                }
                return true;
            }
            catch (Exception error)
            {
                foreach (Thing_SDPersonnelHellpod pod in created) if (!pod.Destroyed) pod.Destroy();
                reason = "Hellpods could not be created; passengers remain aboard: " + error.Message;
                return false;
            }
        }

        public static HellpodArtExtension Art => DefDatabase<ThingDef>.GetNamedSilentFail("SD_SentryDelivery")?.GetModExtension<HellpodArtExtension>();

        public static bool CanTargetLanding(Map map, IntVec3 cell, out string reason)
            => PersonnelLanding.CanTarget(map, cell, out reason);
        public static bool CanPlanDrop(Map map, IntVec3 center, int pawnCount, out string reason)
            => PersonnelLanding.CanPlan(map, center, pawnCount, out reason);
        public static bool TryPlanDrop(Map map, IntVec3 center, int pawnCount, out List<IntVec3> cells, out string reason)
            => PersonnelLanding.TryRandomPlan(map, center, pawnCount, out cells, out reason);
        public static bool ValidateChosenCells(Map map, IntVec3 center, IReadOnlyList<IntVec3> cells, int pawnCount, out string reason)
            => PersonnelLanding.ValidateChosen(map, center, cells, pawnCount, out reason);

        public static void CancelUnreleasedVisuals(ExpeditionFlight flight)
        {
            foreach (Thing_SDPersonnelHellpod pod in LiveFor(flight).Where(p => !p.Released).ToArray()) pod.Destroy();
        }

        public static bool IsSafeLanding(Map map, IntVec3 cell)
            => CanTargetLanding(map, cell, out _) && cell.Standable(map) && !cell.Roofed(map)
                && cell.GetFirstPawn(map) == null && !cell.GetThingList(map).Any(t => t is Building || t.def.passability == Traversability.Impassable);

        public static bool TryFindLanding(Map map, IntVec3 center, HashSet<IntVec3> reserved, out IntVec3 cell)
        {
            cell = IntVec3.Invalid;
            List<IntVec3> candidates = PersonnelLanding.Candidates(map, center).Where(candidate => IsSafeLanding(map, candidate)
                && (reserved == null || reserved.All(p => (p - candidate).LengthHorizontalSquared >= 4))).ToList();
            if (candidates.Count == 0) return false;
            cell = candidates[Rand.Range(0, candidates.Count)]; return true;
        }

        internal static void RegisterEmergence(Thing_SDPersonnelHellpod pod)
        {
            if (pod.Passenger != null && pod.Released && !pod.Complete) emerging[pod.Passenger] = pod;
        }
        internal static void UnregisterEmergence(Thing_SDPersonnelHellpod pod)
        {
            pod.Lift.Release();
            if (pod.Passenger != null && emerging.TryGetValue(pod.Passenger, out Thing_SDPersonnelHellpod current) && current == pod)
                emerging.TryRemove(pod.Passenger, out _);
        }
        internal static bool TryGetLift(Pawn pawn, out Thing_SDPersonnelHellpod pod)
        {
            return emerging.TryGetValue(pawn, out pod) && pod.Spawned && !pod.Complete
                && pawn.Spawned && pawn.Map == pod.Map && pawn.Position == pod.LandingCell;
        }

        internal static void ClearLifts()
        {
            foreach (var pair in emerging) pair.Value.Lift.Release();
            emerging.Clear();
        }
    }

    public enum PersonnelPodPhase { Waiting, Descending, Retrobraking, Landed, Emerging, Complete, Held }

    public sealed class Thing_SDPersonnelHellpod : Thing, IPersonnelHellpod
    {
        public ExpeditionFlight Flight;
        public Pawn Passenger;
        public IntVec3 LandingCell;
        public Vector3 LaunchSource;
        public int LaunchTick = -1, ImpactTick = -1, ReleaseTick = -1, EndTick = -1;
        public bool Impacted, ImpactDamageCommitted, ImpactCleared, Released, LidEjected, Complete, LaunchIssued, CompletionNotified;
        public FlagDesecrationRecord FlagDesecration;
        FlagDesecrationRecord IPersonnelHellpod.FlagJournal => FlagDesecration;
        public List<int> CrushedThingIds = new List<int>();
        public List<int> PreImpactThingIds = new List<int>(), ImpactNewBlockingItemIds = new List<int>(), RelocatedDebrisIds = new List<int>();
        public List<int> ImpactNewStumpIds = new List<int>(), ClearedImpactStumpIds = new List<int>();
        public bool ImpactDebrisAttempted;
        public string DebrisRelocationFailure;
        public string HeldReason;
        public int ReleaseAttempts;
        Thing_SDSentryDelivery visual;
        internal readonly PersonnelLift Lift = new PersonnelLift();
        static int Now => Find.TickManager.TicksGame;
        public float DescentProgress => Mathf.InverseLerp(LaunchTick, ImpactTick, Now);
        public float RetroIntensity => !Impacted && Now >= ImpactTick - SentrySupport.BrakingTicks && Now >= LaunchTick ? 1f : 0f;
        public float FieldEmergence => ReleaseTick < 0 ? 0 : Mathf.Clamp01((Now - ReleaseTick) / (float)PersonnelPods.EmergenceTicks);
        public float StepOutProgress => ReleaseTick < 0 ? 0 : Mathf.Clamp01((Now - ReleaseTick - PersonnelPods.EmergenceTicks) / (float)PersonnelPods.StepOutTicks);
        public float Opacity => EndTick < 0 ? 1 : Mathf.Clamp01((EndTick - Now) / (float)PersonnelPods.ShellFadeTicks);
        public PersonnelPodPhase Phase => !string.IsNullOrEmpty(HeldReason) && !Released ? PersonnelPodPhase.Held
            : Complete ? PersonnelPodPhase.Complete : Released ? PersonnelPodPhase.Emerging : Impacted ? PersonnelPodPhase.Landed
            : Now < LaunchTick ? PersonnelPodPhase.Waiting : RetroIntensity > 0 ? PersonnelPodPhase.Retrobraking : PersonnelPodPhase.Descending;
        public Vector3 CurrentPosition => Impacted ? LandingCell.ToVector3Shifted() : Visual.PositionAtTick(Now);
        public override Vector3 DrawPos => CurrentPosition.WithY(Impacted ? AltitudeLayer.Building.AltitudeFor() : AltitudeLayer.MoteOverhead.AltitudeFor());
        public override bool BlocksPawn(Pawn pawn) => false;

        Thing_SDSentryDelivery Visual
        {
            get
            {
                if (visual == null)
                {
                    // Unspawned, empty, non-ticking presentation adapter. None
                    // of sentry impact/crush/spawn/cargo behavior can run here.
                    visual = new Thing_SDSentryDelivery {
                        def = DefDatabase<ThingDef>.GetNamed("SD_SentryDelivery"), callId = -thingIDNumber,
                        contractId = Flight?.ContractId ?? 0, anchor = LandingCell, kind = StratagemKind.SentryGatling,
                        flightStartTick = LaunchTick, impactTick = ImpactTick, queueStartTick = LaunchTick - 24,
                        launchSource = LaunchSource, launchSourceLatched = true
                    };
                    visual.InitializeFlightPath();
                }
                return visual;
            }
        }

        public void Initialize(ExpeditionFlight flight, Pawn passenger, Map map, IntVec3 cell, int launchTick)
        {
            Flight = flight; Passenger = passenger; LandingCell = cell;
            LaunchTick = launchTick; ImpactTick = launchTick + PersonnelPods.DescentTicks;
            LaunchSource = flight.PodLaunchSource(map);
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            if (Released && !Complete)
            {
                if (respawningAfterLoad) Lift.Restored();
                PersonnelPods.RegisterEmergence(this);
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref Flight, "sdpcFlight"); Scribe_References.Look(ref Passenger, "sdpcPassenger");
            Scribe_Values.Look(ref LandingCell, "sdpcLandingCell"); Scribe_Values.Look(ref LaunchSource, "sdpcLaunchSource");
            Scribe_Values.Look(ref LaunchTick, "sdpcLaunchTick", -1); Scribe_Values.Look(ref ImpactTick, "sdpcImpactTick", -1);
            Scribe_Values.Look(ref ReleaseTick, "sdpcReleaseTick", -1); Scribe_Values.Look(ref EndTick, "sdpcEndTick", -1);
            Scribe_Values.Look(ref Impacted, "sdpcImpacted"); Scribe_Values.Look(ref Released, "sdpcReleased");
            Scribe_Values.Look(ref ImpactDamageCommitted, "sdpcImpactDamageCommitted"); Scribe_Values.Look(ref ImpactCleared, "sdpcImpactCleared");
            Scribe_Deep.Look(ref FlagDesecration, "sdpcFlagDesecration");
            Scribe_Collections.Look(ref CrushedThingIds, "sdpcCrushedThingIds", LookMode.Value);
            Scribe_Collections.Look(ref PreImpactThingIds, "sdpcPreImpactThingIds", LookMode.Value);
            Scribe_Collections.Look(ref ImpactNewBlockingItemIds, "sdpcImpactNewBlockingItemIds", LookMode.Value);
            Scribe_Collections.Look(ref RelocatedDebrisIds, "sdpcRelocatedDebrisIds", LookMode.Value);
            Scribe_Collections.Look(ref ImpactNewStumpIds, "sdpcImpactNewStumpIds", LookMode.Value);
            Scribe_Collections.Look(ref ClearedImpactStumpIds, "sdpcClearedImpactStumpIds", LookMode.Value);
            Scribe_Values.Look(ref ImpactDebrisAttempted, "sdpcImpactDebrisAttempted");
            Scribe_Values.Look(ref DebrisRelocationFailure, "sdpcDebrisRelocationFailure");
            Scribe_Values.Look(ref LidEjected, "sdpcLidEjected"); Scribe_Values.Look(ref Complete, "sdpcComplete");
            Scribe_Values.Look(ref LaunchIssued, "sdpcLaunchIssued"); Scribe_Values.Look(ref CompletionNotified, "sdpcCompletionNotified");
            Scribe_Values.Look(ref HeldReason, "sdpcHeldReason"); Scribe_Values.Look(ref ReleaseAttempts, "sdpcReleaseAttempts");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                visual = null; CrushedThingIds = CrushedThingIds ?? new List<int>();
                PreImpactThingIds = PreImpactThingIds ?? new List<int>();
                ImpactNewBlockingItemIds = ImpactNewBlockingItemIds ?? new List<int>();
                RelocatedDebrisIds = RelocatedDebrisIds ?? new List<int>();
                ImpactNewStumpIds = ImpactNewStumpIds ?? new List<int>();
                ClearedImpactStumpIds = ClearedImpactStumpIds ?? new List<int>();
            }
        }

        protected override void Tick()
        {
            // Resume only an unissued saved offense. The original passenger
            // remains in native flight custody until the ordinary release.
            OneTrueFlagSupport.FlushPersonnelRetaliation(SDService.Registry, FlagDesecration);
            if (Now < LaunchTick) return;
            if (!LaunchIssued)
            {
                LaunchIssued = true;
                // Late latch once at the actual underside launch, then preserve
                // the path even if the hull subsequently moves or departs.
                if (Flight != null) LaunchSource = Flight.PodLaunchSource(Map);
                visual = null;
                SentrySupport.Cue("SD_SentryPodLaunch", Map, LaunchSource);
            }
            if (!Impacted && Now <= ImpactTick) HellpodFlightAudio.Maintain(this, LaunchTick, ImpactTick);
            if (!Impacted && Now >= ImpactTick)
            {
                // A newly built thick roof or changed terrain must not receive
                // even a committed impact. Keep the real passenger aboard and
                // permit the player to select a corrected region/cell.
                if (!PersonnelPods.CanTargetLanding(Map, LandingCell, out string invalid))
                { Hold("Landing invalid before impact: " + invalid); return; }
                Impacted = true;
                SentrySupport.Cue("SD_SentryDropImpact", Map, LandingCell.ToVector3Shifted());
                if (Map == Find.CurrentMap && Find.CameraDriver != null && Find.CameraDriver.CurrentViewRect.Contains(LandingCell))
                    Find.CameraDriver.shaker.DoShake(.12f);
                ApplyLandingImpact();
            }
            if (!Impacted) return;
            if (!LidEjected && Now >= ImpactTick + SentrySupport.LidEjectionDelayTicks) EjectLid();
            if (!Released && Now >= ImpactTick + PersonnelPods.ReleaseDelayTicks && (ReleaseAttempts == 0 || Now % 60 == 0)) ReleasePassenger();
            if (Released && !Complete) Lift.Resume(Passenger);
            if (Released && !Complete && Now >= ReleaseTick + PersonnelPods.EmergenceTicks) Lift.Release();
            if (Released && !Complete && Now >= ReleaseTick + PersonnelPods.EmergenceTicks + PersonnelPods.StepOutTicks)
            {
                Complete = true;
                PersonnelPods.UnregisterEmergence(this);
                if (!CompletionNotified)
                { CompletionNotified = true; Flight?.NotifyPawnLanded(Passenger); }
                EndTick = Now + PersonnelPods.ShellHoldTicks + PersonnelPods.ShellFadeTicks;
            }
            if (Complete && EndTick >= 0 && Now >= EndTick) Destroy();
        }

        void ReleasePassenger()
        {
            ReleaseAttempts++;
            if (Passenger == null || Passenger.Destroyed)
            { Hold("Passenger unavailable; the flight is held for recovery."); return; }
            if (Passenger.Spawned && Passenger.Map == Map)
            {
                // Recovery fence if a save or external actor already completed
                // this exact native transfer; do not spawn another pawn.
                Released = true; ReleaseTick = Now; PersonnelPods.RegisterEmergence(this); return;
            }
            if (Flight == null)
            { Hold("Flight unavailable; deployment is held for recovery."); return; }
            if (!PersonnelPods.IsSafeLanding(Map, LandingCell))
            { Hold("Landing cell became blocked; passenger remains aboard and deployment retries."); return; }
            if (!Flight.TryReleasePawn(Passenger, Map, LandingCell, out string reason))
            { Hold(reason ?? "Passenger transfer did not complete."); return; }
            Released = true; HeldReason = null; ReleaseTick = Now;
            Passenger.Rotation = Rot4.South;
            Passenger.pather?.StopDead();
            if (!Passenger.Downed && !Passenger.Dead && Passenger.jobs != null)
            {
                Job emerge = JobMaker.MakeJob(JobDefOf.Wait);
                emerge.expiryInterval = PersonnelPods.EmergenceTicks + PersonnelPods.StepOutTicks;
                Passenger.jobs.StartJob(emerge, JobCondition.InterruptForced);
            }
            PersonnelPods.RegisterEmergence(this);
        }

        void Hold(string reason)
        {
            bool changed = HeldReason != reason; HeldReason = reason;
            if (changed) Flight?.NotifyDeploymentFailed(reason);
        }

        void ApplyLandingImpact()
        {
            if (ImpactDamageCommitted) return;
            // The same bounded one-cell crush used by the accepted sentry pod:
            // no blast radius, fragments, or damage to a held passenger. Commit
            // before TakeDamage so an exception/save never repeats this strike.
            PreImpactThingIds = LandingCell.GetThingList(Map).Select(t => t.thingIDNumber).Distinct().ToList();
            ImpactDamageCommitted = true;
            try
            {
                OneTrueFlagSupport.ImpactContext flagImpact = OneTrueFlagSupport.CapturePersonnelImpact(
                    Passenger, Map, LandingCell, Flight?.ContractId ?? -1);
                Thing[] victims = LandingCell.GetThingList(Map).Where(t => t != this && t != Passenger && !t.Destroyed
                    && (t is Pawn || t.def.useHitPoints) && !(t is Projectile)
#if !SD_VANILLA
                    && !(t is ProjectileCE)
#endif
                    )
                    .Distinct().OrderBy(t => t.thingIDNumber).ToArray();
                foreach (Thing victim in victims)
                {
                    if (victim.Destroyed || CrushedThingIds.Contains(victim.thingIDNumber)) continue;
                    CrushedThingIds.Add(victim.thingIDNumber);
                    if (OneTrueFlagSupport.TryCrushPersonnelFlag(victim, this, Map, LandingCell, flagImpact, ref FlagDesecration)
                        || victim.Destroyed) continue;
                    // A pod crushes its occupant's body, rather than spending
                    // the whole single hit on a random expendable limb. Use the
                    // actual race's present core; native/CE damage still owns
                    // armor, injury, death and corpse creation at unchanged AP.
                    BodyPartRecord hitPart = null;
                    if (victim is Pawn pawn && !pawn.Dead && pawn.health?.hediffSet != null)
                    {
                        BodyPartRecord core = pawn.RaceProps?.body?.corePart;
                        if (core != null && !pawn.health.hediffSet.PartIsMissing(core)) hitPart = core;
                    }
                    victim.TakeDamage(new DamageInfo(DamageDefOf.Blunt, SentrySupport.CrushDamage, SentrySupport.CrushPenetration,
                        -1, Passenger ?? (Thing)this, hitPart, null, DamageInfo.SourceCategory.ThingOrUnknown));
                }
                RoofDef roof = LandingCell.GetRoof(Map);
                if (roof != null && !roof.isThickRoof) Map.roofGrid.SetRoof(LandingCell, null);
                if (!ClearFreshImpactStumps(victims)) return;
                RelocateNewImpactDebris();
                ImpactCleared = PersonnelPods.IsSafeLanding(Map, LandingCell);
                if (!ImpactCleared) Hold("The physical pod impact did not clear a safe emergence cell; passenger remains aboard. Clear it or select another drop.");
            }
            catch (Exception error)
            {
                Hold("Personnel impact failed after its once-only commit; passenger remains aboard for recovery.");
                Log.Error("[SuperDestroyer.PelicanConcept] Personnel impact failed after commit: " + error);
            }
            finally
            {
                // Personnel Thing ticks are outside the core calls enumeration.
                // Commit its actual strike even if later impact cleanup held.
                OneTrueFlagSupport.FlushPersonnelRetaliation(SDService.Registry, FlagDesecration);
            }
        }

        bool ClearFreshImpactStumps(Thing[] victims)
        {
            // Native Plant.Kill(Blunt) creates smashedThingDef before removing
            // its tree. That new PassThroughOnly Plant is absent from the
            // original damage snapshot and cannot use the Item-debris move.
            // Crush only the verified fresh stump of a plant killed by this
            // exact impact; later retries must not sweep unrelated vegetation.
            HashSet<ThingDef> expected = new HashSet<ThingDef>(victims.OfType<Plant>()
                .Where(p => p.Destroyed && CrushedThingIds.Contains(p.thingIDNumber))
                .Select(p => p.def.plant?.smashedThingDef).Where(def => def != null));
            if (expected.Count == 0) return true;
            HashSet<int> before = new HashSet<int>(PreImpactThingIds);
            Plant[] fresh = LandingCell.GetThingList(Map).OfType<Plant>().Where(p => !p.Destroyed && p.Spawned
                && p.Map == Map && p.Position == LandingCell && !before.Contains(p.thingIDNumber)
                && expected.Contains(p.def) && p.def.plant?.isStump == true && !(p is IThingHolder)
                && !(p.AllComps?.Any(comp => comp is IThingHolder) ?? false)
                && p.def.size.x == 1 && p.def.size.z == 1).OrderBy(p => p.thingIDNumber).ToArray();
            ImpactNewStumpIds = fresh.Select(p => p.thingIDNumber).ToList();
            if (fresh.Length > 16)
            {
                Hold("Impact produced too much debris; passenger remains aboard for recovery.");
                return false;
            }
            foreach (Plant stump in fresh)
            {
                // Vanish does not run Plant.Kill again, create another stump,
                // harvest wood, or damage any pawn, building or held contents.
                stump.Destroy(DestroyMode.Vanish);
                if (!stump.Destroyed || stump.Spawned)
                {
                    Hold("A fresh impact stump could not be cleared; passenger remains aboard for recovery.");
                    return false;
                }
                ClearedImpactStumpIds.Add(stump.thingIDNumber);
            }
            return true;
        }

        void RelocateNewImpactDebris()
        {
            if (ImpactDebrisAttempted) return;
            HashSet<int> before = new HashSet<int>(PreImpactThingIds);
            Thing[] fresh = LandingCell.GetThingList(Map).Where(t => !t.Destroyed && t.Spawned && t.Map == Map
                && t.Position == LandingCell && t.def.category == ThingCategory.Item && t.def.passability != Traversability.Standable
                && !before.Contains(t.thingIDNumber)).OrderBy(t => t.thingIDNumber).ToArray();
            ImpactNewBlockingItemIds = fresh.Select(t => t.thingIDNumber).ToList();
            // The journal precedes all moves. Rendering, retries and reloads do
            // not run another sweep or move unrelated later-arriving objects.
            ImpactDebrisAttempted = true;
            if (fresh.Length > 16)
            { DebrisRelocationFailure = "Impact produced more than sixteen blocking items; no automatic relocation was attempted."; Hold(DebrisRelocationFailure); return; }
            ThingDef podDef = DefDatabase<ThingDef>.GetNamed("SDPC_PersonnelHellpod");
            HashSet<IntVec3> reserved = new HashSet<IntVec3>(Map.listerThings.ThingsOfDef(podDef)
                .OfType<Thing_SDPersonnelHellpod>().Where(p => p.Spawned && !p.Destroyed).Select(p => p.LandingCell));
            foreach (Thing item in fresh)
            {
                if (PersonnelLanding.TryRelocateImpactDebris(item, Map, LandingCell, reserved, out string reason))
                    RelocatedDebrisIds.Add(item.thingIDNumber);
                else
                { DebrisRelocationFailure = reason; Hold(reason); return; }
            }
        }

        void EjectLid()
        {
            LidEjected = true;
            int lidCall = -thingIDNumber;
            if (SentrySupport.LidFor(Map, lidCall) != null) return;
            var lid = (Thing_SDHellpodLid)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_HellpodLid"));
            lid.callId = lidCall; lid.launchTick = Now; lid.landTick = Now + Thing_SDHellpodLid.FlightTicks;
            lid.fadeStartTick = lid.landTick + Thing_SDHellpodLid.HoldTicks; lid.endTick = lid.fadeStartTick + Thing_SDHellpodLid.FadeTicks;
            lid.launchPosition = LandingCell.ToVector3Shifted() + PersonnelPods.Art.GroundWellOffset;
            lid.yaw = Rand.Range(0f, 360f); lid.spin = (Rand.Bool ? 1 : -1) * Rand.Range(11f, 17f);
            lid.landingPosition = lid.launchPosition + Vector3.forward.RotatedBy(lid.yaw) * Rand.Range(2.4f, 4.8f);
            lid.landingPosition.x = Mathf.Clamp(lid.landingPosition.x, .1f, Map.Size.x - .1f);
            lid.landingPosition.z = Mathf.Clamp(lid.landingPosition.z, .1f, Map.Size.z - .1f);
            GenSpawn.Spawn(lid, LandingCell, Map);
            SentrySupport.Cue("SD_SentryLidEject", Map, LandingCell.ToVector3Shifted());
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (Now < LaunchTick) return;
            if (!Impacted) SentryPresentation.DrawHellpod(Visual);
            else PersonnelPodPresentation.DrawGround(this);
        }
        public override string GetInspectString() => "Personnel Hellpod: " + (Passenger?.LabelShort ?? "passenger unavailable")
            + "\n" + Phase + (string.IsNullOrEmpty(HeldReason) ? "" : "\n" + HeldReason);
        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            PersonnelPods.UnregisterEmergence(this);
            base.DeSpawn(mode);
        }
        public override void Notify_MyMapRemoved()
        {
            PersonnelPods.UnregisterEmergence(this);
            base.Notify_MyMapRemoved();
        }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (!Released && Flight != null) Flight.NotifyDeploymentFailed("Hellpod was removed; passenger remains aboard.");
            base.Destroy(mode);
        }
    }

    // The deck and passenger are both cut against the actual painted well.
    // One stationary collar is enough, even during the first few frames.
    static class PersonnelPodPresentation
    {
        static readonly Func<string, int, Material> BorrowMaterial = (Func<string, int, Material>)Delegate.CreateDelegate(
            typeof(Func<string, int, Material>), typeof(SentryPresentation).GetMethod("MaterialFor", BindingFlags.Static | BindingFlags.NonPublic));
        static readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        static void Plane(string path, int queue, Vector3 center, float size, float opacity)
        {
            Material material = BorrowMaterial(path, queue);
            if (material == null || opacity <= .001f) return;
            properties.Clear(); properties.SetColor("_Color", new Color(1, 1, 1, opacity));
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(center, Quaternion.identity, new Vector3(size, 1, size)), material, 0, null, 0, properties);
        }
        public static void DrawGround(Thing_SDPersonnelHellpod pod)
        {
            HellpodArtExtension art = PersonnelPods.Art;
            if (art?.GroundRegistered != true) return;
            SentryPresentation.DrawPersonnelLanding(pod.Map, pod.LandingCell, art, pod.ImpactTick,
                pod.thingIDNumber, pod.LidEjected, pod.Opacity);
            Vector3 anchor = pod.LandingCell.ToVector3Shifted().WithY(AltitudeLayer.Building.AltitudeFor()) + art.GroundMountOffset;
            SentryPresentation.DrawGroundFeet(art, anchor, pod.ImpactTick, pod.Opacity, true, out _);
            Vector3 center = anchor + new Vector3((.5f-art.groundTopOriginUV.x)*art.groundTopDrawSize,0,(art.groundTopOriginUV.y-.5f)*art.groundTopDrawSize);
            Plane(art.groundTopPath, 2790, center, art.groundTopDrawSize, pod.Opacity);
            if (!pod.LidEjected)
                Plane(art.lidPath, 2991, pod.LandingCell.ToVector3Shifted() + art.GroundWellOffset, art.lidDrawSize, pod.Opacity);
            if (pod.Released && pod.LidEjected)
            {
                Material deck = BorrowMaterial("Things/Sentries/PersonnelDeck", 2791);
                Vector3 well = pod.LandingCell.ToVector3Shifted().WithY(anchor.y + .0001f) + art.GroundWellOffset;
                properties.Clear(); properties.SetColor("_Color", new Color(1, 1, 1, pod.Opacity));
                PersonnelLift.DrawDeck(pod, art, well, deck, properties);
            }
        }
    }
}
