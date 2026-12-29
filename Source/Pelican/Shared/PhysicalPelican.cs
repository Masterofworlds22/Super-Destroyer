using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace SuperDestroyer.PelicanConcept
{
    public enum ConceptPelicanPhase
    {
        Approach, Landing, Opening, Boarding, Closing, Takeoff,
        ReturnApproach, Docking, RecoveryHold, Complete
    }

    public sealed class CompProperties_ConceptPelicanTransporter : CompProperties_Transporter
    {
        public CompProperties_ConceptPelicanTransporter()
        {
            compClass = typeof(CompConceptPelicanTransporter);
            shouldTickContents = true;
            max1PerGroup = true;
            massCapacity = 1000000f;
            showMassInInspectString = false;
        }
    }

    // Retain native transporter containment/selection/save semantics. The
    // ordinary CancelLoad/PostDeSpawn path ignores failed drops, so removal is
    // guarded by the parent instead. This comp never grants world ownership.
    public sealed class CompConceptPelicanTransporter : CompTransporter
    {
        public override void CompTick() => innerContainer?.DoTick();
        public override void PostDeSpawn(Map map, DestroyMode mode = DestroyMode.Vanish) { }
        public override IEnumerable<Gizmo> CompGetGizmosExtra() { yield break; }
        public override string CompInspectStringExtra() => null;
    }

    public sealed class ConceptPelicanSeatClaim : IExposable
    {
        public Pawn boarder, passenger;
        public void ExposeData()
        {
            Scribe_References.Look(ref boarder, "boarder");
            Scribe_References.Look(ref passenger, "passenger");
        }
    }

    // A one-cell native selectable holder; the separately validated 9x3
    // clearance describes aircraft space, not a destructive building footprint.
    public sealed class Thing_ConceptPelican : Building
    {
        public const int Capacity = 4;
        // Full hatch mechanism has active transients through roughly3.4s.
        // Let its opening finish with the artwork rather than sounding after
        // a one-second ramp snap. The reciprocal closing uses the same travel.
        public const int ApproachTicks = 180, LandingTicks = 120, OpeningTicks = 210,
            ClosingTicks = 210, TakeoffTicks = 90, ReturnApproachTicks = 180, DockingTicks = 60;

        Pawn caller;
        ExpeditionFlight flight;
        int contractId = -1, callId = -1, requestTick = -1, phaseStartedAt;
        int seed, lastMissionTick = -1, lastEffectsTick = -1;
        IntVec3 landingCell = IntVec3.Invalid;
        Vector3 launchSource, dockingSource;
        ConceptPelicanPhase phase;
        bool returnPickup, launchLocked, handoffCommitted, dockingLatched, dockNotified, recoveryGrounded;
        string lastReason;
        List<ConceptPelicanSeatClaim> seatClaims = new List<ConceptPelicanSeatClaim>();

        static int Now => Find.TickManager.TicksGame;
        public Pawn Caller => caller;
        public ExpeditionFlight Flight => flight;
        public int ContractId => contractId;
        public int CallId => callId;
        public int RequestTick => requestTick;
        public bool ReturnPickup => returnPickup;
        public ConceptPelicanPhase Phase => phase;
        public int PhaseStartedAt => phaseStartedAt;
        public IntVec3 LandingCell => landingCell;
        public IntVec3 EntranceCell => landingCell + new IntVec3(-2, 0, 0);
        public CompConceptPelicanTransporter Transporter => GetComp<CompConceptPelicanTransporter>();
        public ThingOwner PassengerOwner => Transporter?.innerContainer;
        public Pawn[] Aboard => PassengerOwner?.OfType<Pawn>().ToArray() ?? Array.Empty<Pawn>();
        public Pawn[] Manifest => handoffCommitted && flight != null ? flight.Passengers.ToArray() : Aboard;
        public int AboardCount => PassengerOwner?.Count ?? 0;
        public bool LaunchLocked => launchLocked;
        public bool HandoffCommitted => handoffCommitted;
        public bool Complete => phase == ConceptPelicanPhase.Complete;
        public string LastReason => lastReason;
        public bool BoardingOpen => Spawned && !launchLocked
            && (phase == ConceptPelicanPhase.Boarding || phase == ConceptPelicanPhase.RecoveryHold && recoveryGrounded);
        public int PendingBoarders { get { PruneClaims(); return seatClaims.Count; } }
        public Pawn[] ClaimedPassengers { get { PruneClaims(); return seatClaims.Select(c => c.passenger).Distinct().ToArray(); } }
        public float PhaseProgress => Mathf.Clamp01((Now - phaseStartedAt) / (float)Mathf.Max(1, PhaseDuration(phase)));
        public override Vector3 DrawPos => Spawned && !Complete ? VisualFrame.VisualPosition : base.DrawPos;
        public override CellRect? CustomRectForSelector => Spawned && !Complete
            ? ConceptPelicanInteractionBounds.Cells(VisualFrame) : (CellRect?)null;

        static int PhaseDuration(ConceptPelicanPhase value)
        {
            switch (value)
            {
                case ConceptPelicanPhase.Approach: return ApproachTicks;
                case ConceptPelicanPhase.Landing: return LandingTicks;
                case ConceptPelicanPhase.Opening: return OpeningTicks;
                case ConceptPelicanPhase.Closing: return ClosingTicks;
                case ConceptPelicanPhase.Takeoff: return TakeoffTicks;
                case ConceptPelicanPhase.ReturnApproach: return ReturnApproachTicks;
                case ConceptPelicanPhase.Docking: return DockingTicks;
                default: return 1;
            }
        }

        internal void Initialize(Pawn requester, ContractRecord contract, IntVec3 cell, int originatingCall, int admittedTick, ExpeditionFlight returningFlight)
        {
            caller = requester; contractId = contract.id; callId = originatingCall; requestTick = admittedTick;
            landingCell = cell; returnPickup = returningFlight != null; flight = returningFlight;
            seed = originatingCall >= 0 ? originatingCall * 397 ^ requester.thingIDNumber : requester.thingIDNumber ^ Now;
            phase = ConceptPelicanPhase.Approach; phaseStartedAt = Now;
            launchSource = ConceptPelicanService.ShipAnchor(contract, requester.Map);
            dockingSource = launchSource;
            SetFaction(Faction.OfPlayer);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref caller, "physicalCaller"); Scribe_References.Look(ref flight, "physicalFlight");
            Scribe_Values.Look(ref contractId, "physicalContractId", -1); Scribe_Values.Look(ref callId, "physicalCallId", -1);
            Scribe_Values.Look(ref requestTick, "physicalRequestTick", -1); Scribe_Values.Look(ref phaseStartedAt, "physicalPhaseStartedAt");
            Scribe_Values.Look(ref phase, "physicalPhase"); Scribe_Values.Look(ref landingCell, "physicalLandingCell", IntVec3.Invalid);
            Scribe_Values.Look(ref launchSource, "physicalLaunchSource"); Scribe_Values.Look(ref dockingSource, "physicalDockingSource");
            Scribe_Values.Look(ref returnPickup, "physicalReturnPickup"); Scribe_Values.Look(ref launchLocked, "physicalLaunchLocked");
            Scribe_Values.Look(ref handoffCommitted, "physicalHandoffCommitted"); Scribe_Values.Look(ref dockingLatched, "physicalDockingLatched");
            Scribe_Values.Look(ref dockNotified, "physicalDockNotified"); Scribe_Values.Look(ref recoveryGrounded, "physicalRecoveryGrounded");
            Scribe_Values.Look(ref lastReason, "physicalLastReason"); Scribe_Values.Look(ref seed, "physicalSeed");
            Scribe_Values.Look(ref lastMissionTick, "physicalLastMissionTick", -1); Scribe_Values.Look(ref lastEffectsTick, "physicalLastEffectsTick", -1);
            Scribe_Collections.Look(ref seatClaims, "physicalSeatClaims", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) seatClaims = seatClaims ?? new List<ConceptPelicanSeatClaim>();
        }

        public PelicanFrame VisualFrame
        {
            get
            {
                Vector3 dock = dockingLatched ? dockingSource : CurrentDockAnchor();
                PelicanVisualLeg leg;
                switch (phase)
                {
                    case ConceptPelicanPhase.Landing: leg = PelicanVisualLeg.Landing; break;
                    case ConceptPelicanPhase.Opening: leg = PelicanVisualLeg.Opening; break;
                    case ConceptPelicanPhase.Boarding: leg = PelicanVisualLeg.Boarding; break;
                    case ConceptPelicanPhase.Closing: leg = PelicanVisualLeg.Closing; break;
                    case ConceptPelicanPhase.Takeoff: leg = PelicanVisualLeg.Takeoff; break;
                    case ConceptPelicanPhase.ReturnApproach: leg = PelicanVisualLeg.ReturnApproach; break;
                    case ConceptPelicanPhase.Docking: leg = PelicanVisualLeg.Docking; break;
                    case ConceptPelicanPhase.RecoveryHold: leg = recoveryGrounded ? PelicanVisualLeg.Boarding : PelicanVisualLeg.RecoveryHold; break;
                    default: leg = PelicanVisualLeg.Approach; break;
                }
                float ramp = phase == ConceptPelicanPhase.RecoveryHold && recoveryGrounded ? 1f : -1f;
                return PelicanRendering.Sample(Map, leg, PhaseProgress, landingCell.ToVector3Shifted(), launchSource, dock, Now, true, ramp);
            }
        }

        Vector3 CurrentDockAnchor() => ConceptPelicanService.ShipAnchor(SDService.Registry?.GetContract(contractId), Map);

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (Map != null && !Complete) PelicanRendering.Draw(Map, VisualFrame, seed);
        }

        protected override void Tick()
        {
            base.Tick();
            if (!Spawned || Complete || lastMissionTick == Now) return;
            lastMissionTick = Now;
            PruneClaims();
            if (lastEffectsTick != Now)
            {
                lastEffectsTick = Now;
                PelicanRendering.TickEffects(Map, VisualFrame, seed, Now);
            }
            if (Now - phaseStartedAt < PhaseDuration(phase)) return;
            switch (phase)
            {
                case ConceptPelicanPhase.Approach:
                    string blocked = ConceptPelicanService.LandingFailure(Map, landingCell, this);
                    if (blocked != null) Hold(blocked, false);
                    else SetPhase(ConceptPelicanPhase.Landing);
                    break;
                case ConceptPelicanPhase.Landing:
                    // The footprint was checked before descent and is checked
                    // again before actual grounded/ramp admission. No crushing.
                    string occupied = ConceptPelicanService.LandingFailure(Map, landingCell, this);
                    if (occupied != null) Hold(occupied, false);
                    else SetPhase(ConceptPelicanPhase.Opening);
                    break;
                case ConceptPelicanPhase.Opening: SetPhase(ConceptPelicanPhase.Boarding); break;
                case ConceptPelicanPhase.Closing: CommitTakeoff(); break;
                case ConceptPelicanPhase.Takeoff: SetPhase(ConceptPelicanPhase.ReturnApproach); break;
                case ConceptPelicanPhase.ReturnApproach:
                    dockingSource = CurrentDockAnchor(); dockingLatched = true;
                    SetPhase(ConceptPelicanPhase.Docking); break;
                case ConceptPelicanPhase.Docking: CompleteDocking(); break;
            }
        }

        void SetPhase(ConceptPelicanPhase value) { phase = value; phaseStartedAt = Now; }
        void Hold(string reason, bool grounded)
        {
            recoveryGrounded = grounded; launchLocked = false; lastReason = reason;
            SetPhase(ConceptPelicanPhase.RecoveryHold);
            Messages.Message("Pelican holding: " + reason, this, MessageTypeDefOf.CautionInput, false);
        }

        public bool CanBoard(Pawn pawn, out string reason)
        {
            reason = null;
            if (!BoardingOpen) reason = "The Pelican's ramp is not open for boarding.";
            else if (flight != null && !handoffCommitted && flight.HasTransitCargo)
                reason = "Transport transfer is incomplete. Disembark the remaining passengers first.";
            else if (pawn == null || !pawn.Spawned || pawn.Map != Map || pawn.Dead || pawn.Destroyed || pawn.Downed)
                reason = "A conscious pawn on this map must walk aboard; carry downed passengers to the ramp.";
            else if (!FreePlayerPawn(pawn)) reason = "Only free player pawns may board this Pelican.";
            else if (returnPickup && (flight == null || !flight.Crew.Contains(pawn))) reason = "This pickup is for the expedition's own crew.";
            else if (!HasSeatFor(pawn)) reason = "The Pelican's four seats are occupied or reserved.";
            else if (!pawn.CanReach(EntranceCell, PathEndMode.OnCell, Danger.Deadly)) reason = "The pawn cannot reach the rear ramp.";
            return reason == null;
        }

        internal static bool FreePlayerPawn(Pawn pawn) => pawn != null && !pawn.Dead && !pawn.Destroyed
            && pawn.Faction == Faction.OfPlayer && !pawn.IsPrisoner && pawn.HostFaction == null;

        bool HasSeatFor(Pawn passenger)
        {
            PruneClaims();
            return AboardCount < Capacity && (seatClaims.Any(c => c.passenger == passenger)
                || AboardCount + seatClaims.Count < Capacity);
        }

        internal bool CanReserveSeat(Pawn boarder, Pawn passenger, out string reason)
        {
            reason = null;
            PruneClaims();
            if (!BoardingOpen || !FreePlayerPawn(passenger)) reason = "The passenger or ramp is no longer eligible.";
            else if (returnPickup && (flight == null || !flight.Crew.Contains(passenger))) reason = "That pawn is not part of this expedition.";
            else if (seatClaims.Any(c => c.passenger == passenger && c.boarder != boarder)) reason = "Another pawn has reserved this passenger's seat.";
            else if (!HasSeatFor(passenger)) reason = "The Pelican's four seats are occupied or reserved.";
            return reason == null;
        }

        internal bool TryReserveSeat(Pawn boarder, Pawn passenger, out string reason)
        {
            if (!CanReserveSeat(boarder, passenger, out reason)) return false;
            if (!seatClaims.Any(c => c.boarder == boarder && c.passenger == passenger))
                seatClaims.Add(new ConceptPelicanSeatClaim { boarder = boarder, passenger = passenger });
            return true;
        }

        internal void ReleaseSeat(Pawn boarder) => seatClaims.RemoveAll(c => c == null || c.boarder == boarder);

        void PruneClaims()
        {
            seatClaims.RemoveAll(c => c?.boarder == null || c.passenger == null || !c.boarder.Spawned || c.boarder.Map != Map
                || c.boarder.CurJob == null || !ConceptPelicanBoarding.IsBoardingJob(c.boarder.CurJob, this, c.passenger));
        }

        internal bool TryBoardAtRamp(Pawn boarder, Pawn passenger, bool carried, out string reason)
        {
            reason = null;
            if (!BoardingOpen || !boarder.Spawned || boarder.Map != Map || boarder.Position != EntranceCell)
                reason = "Reach the open rear ramp before boarding.";
            else if (!FreePlayerPawn(passenger) || (returnPickup && (flight == null || !flight.Crew.Contains(passenger)))) reason = "The passenger is no longer eligible.";
            else if (PassengerOwner == null || AboardCount >= Capacity) reason = "The Pelican has no free seat.";
            else if (!seatClaims.Any(c => c.boarder == boarder && c.passenger == passenger)) reason = "The seat reservation is no longer valid.";
            else if (carried && boarder.carryTracker?.CarriedThing != passenger) reason = "The passenger is no longer being carried.";
            else if (!carried && (passenger != boarder || passenger.Downed || !passenger.Spawned || passenger.Map != Map)) reason = "This pawn cannot walk aboard.";
            else if (Find.WorldPawns.Contains(passenger)) reason = "The passenger is already travelling with another transport.";
            if (reason != null) return false;
            bool selected = Find.Selector.IsSelected(passenger);
            try
            {
                if (carried)
                {
                    ThingOwner source = boarder.carryTracker.GetDirectlyHeldThings();
                    if (!source.TryTransferToContainer(passenger, PassengerOwner, false))
                        throw new InvalidOperationException("The carry holder refused its passenger transfer.");
                }
                else
                {
                    passenger.DeSpawnOrDeselect();
                    if (!PassengerOwner.TryAdd(passenger, false))
                        throw new InvalidOperationException("The map-rooted transporter refused the passenger.");
                }
                if (!PassengerOwner.Contains(passenger) || passenger.Spawned || Find.WorldPawns.Contains(passenger))
                    throw new InvalidOperationException("Passenger custody did not settle in the landed transporter.");
                ReleaseSeat(boarder);
                if (selected) Find.Selector.Select(passenger, false, false);
                lastReason = null;
                return true;
            }
            catch (Exception error)
            {
                // Transfer failure leaves the original carry holder intact;
                // self boarding needs an explicit safe rollback owner.
                if (!passenger.Spawned && passenger.ParentHolder == null && !passenger.Destroyed)
                    PassengerOwner.TryAdd(passenger, false);
                if (PassengerOwner.Contains(passenger)) TryDisembark(passenger, out string ignored);
                reason = "Boarding failed; the passenger was retained safely: " + error.Message;
                lastReason = reason;
                return false;
            }
        }

        public bool OrderBoard(Pawn pawn, out string reason) => ConceptPelicanBoarding.OrderBoard(this, pawn, out reason);
        public bool OrderCarry(Pawn carrier, Pawn passenger, out string reason) => ConceptPelicanBoarding.OrderCarry(this, carrier, passenger, out reason);

        public bool TryLaunch(out string reason)
        {
            reason = null;
            if (!BoardingOpen) reason = "Wait for an open, grounded Pelican before launching.";
            else if (flight != null && (!returnPickup || flight.HasTransitCargo)) reason = "A transport transfer is awaiting recovery. Cancel this pickup before launching again.";
            else if (!Aboard.Contains(caller)) reason = "The requesting pawn must be aboard before the Pelican launches.";
            else if (PassengerOwner.Any(t => !(t is Pawn p) || !FreePlayerPawn(p))) reason = "Remove deceased or ineligible passenger remains before launch.";
            else if (!returnPickup && (SDService.Registry?.GetContract(contractId) is not ContractRecord c
                || c.state != ContractState.Operational || c.map != Map || SDService.Tick >= c.expiryTick))
                reason = "The source destroyer's support has expired; disembark or cancel this pickup.";
            if (reason != null) return false;
            launchLocked = true;
            CancelPendingBoarding();
            // The explicit launch is the service/custody commit. Closing is
            // presentation time, not a second opportunity for the old hire to
            // expire after the player has already committed a valid launch.
            if (!CommitManifest(out reason)) return false;
            if (Find.CurrentMap == Map)
            { Find.Selector.ClearSelection(); Find.Selector.Select(this, false, false); }
            SetPhase(ConceptPelicanPhase.Closing);
            return true;
        }

        void CancelPendingBoarding()
        {
            foreach (ConceptPelicanSeatClaim claim in seatClaims.ToArray())
                if (claim?.boarder?.Spawned == true && ConceptPelicanBoarding.IsBoardingJob(claim.boarder.CurJob, this, claim.passenger))
                    claim.boarder.jobs.EndCurrentJob(JobCondition.InterruptForced);
            seatClaims.Clear();
        }

        void CommitTakeoff()
        {
            if (handoffCommitted) { SetPhase(ConceptPelicanPhase.Takeoff); return; }
            if (CommitManifest(out string ignored)) SetPhase(ConceptPelicanPhase.Takeoff);
        }

        bool CommitManifest(out string reason)
        {
            reason = null;
            if (handoffCommitted) return true;
            bool success;
            if (!Aboard.Contains(caller) || AboardCount == 0 || Aboard.Any(p => !FreePlayerPawn(p)))
            {
                reason = "The launch manifest changed; passengers remain aboard.";
                Hold(reason, true); return false;
            }
            if (returnPickup) success = flight != null && flight.TryAcceptPhysicalReturn(Aboard.ToList(), Map, PassengerOwner, out reason);
            else
            {
                success = ExpeditionService.TryCreatePhysicalOutbound(caller, Aboard.ToList(), Map, PassengerOwner, out ExpeditionFlight created, out reason);
                if (created != null) flight = created;
            }
            if (!success || PassengerOwner.Count != 0 || flight == null || !flight.HasTransitCargo)
            {
                reason = reason ?? "Passenger transfer failed. Passengers were retained for recovery.";
                Hold(reason, true); return false;
            }
            handoffCommitted = true; launchLocked = true; lastReason = null;
            return true;
        }

        void CompleteDocking()
        {
            if (PassengerOwner.Count != 0) { Hold("The Pelican still has passengers aboard and cannot be dismissed.", true); return; }
            if (flight == null) { Hold("The destination transport is unavailable. The empty Pelican will wait.", false); return; }
            try
            {
                if (!dockNotified) { flight.NotifyPhysicalDocked(); dockNotified = true; }
                SetPhase(ConceptPelicanPhase.Complete);
                Destroy(DestroyMode.Vanish);
            }
            catch (Exception error) { Hold("Docking failed; passengers remain aboard: " + error.Message, false); }
        }

        public bool TryDisembark(Pawn pawn, out string reason)
        {
            if (!BoardingOpen) { reason = "Disembarking is available only while the Pelican is safely grounded with its ramp open."; return false; }
            return TryRelease(pawn, out reason);
        }

        bool TryRelease(Thing thing, out string reason)
        {
            reason = null;
            ThingOwner owner = PassengerOwner;
            if (!Spawned || Map == null || owner == null || thing == null || !owner.Contains(thing))
            { reason = "The passenger is not aboard this Pelican."; return false; }
            foreach (IntVec3 cell in GenRadial.RadialCellsAround(EntranceCell, 8f, true))
            {
                if (!cell.InBounds(Map) || !cell.Standable(Map) || cell.GetFirstPawn(Map) != null) continue;
                try
                {
                    bool placed = owner.TryDrop(thing, cell, Map, ThingPlaceMode.Direct, out Thing released, playDropSound: false);
                    if (placed && ReferenceEquals(released, thing) && thing.Spawned && thing.Map == Map) return true;
                }
                catch (Exception error) { reason = "Safe disembarkation was refused: " + error.Message; }
                finally
                {
                    if (thing.Spawned)
                    {
                        if (owner.Contains(thing)) owner.Remove(thing);
                        if (thing is Pawn p && Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
                    }
                    else if (!thing.Destroyed && thing.ParentHolder == null) owner.TryAdd(thing, false);
                }
                if (thing.Spawned && thing.Map == Map) return true;
                if (!owner.Contains(thing)) break;
            }
            reason = reason ?? "No safe disembarkation cell is available. The passenger remains aboard.";
            lastReason = reason;
            return false;
        }

        bool TryUnloadAll(out string reason)
        {
            reason = null;
            foreach (Thing passenger in PassengerOwner?.ToArray() ?? Array.Empty<Thing>())
                if (!TryRelease(passenger, out reason)) return false;
            return AboardCount == 0;
        }

        public bool TryCancel(out string reason)
        {
            reason = null;
            if (handoffCommitted || launchLocked)
            { reason = "The squad is already in transit. Use the transport's recovery actions."; return false; }
            CancelPendingBoarding();
            // A failed multi-pawn handoff can have two recognized owners. Bring
            // any actual world payload back first, and retain both owners if
            // even that recovery transfer refuses. Never discard either side.
            if (flight?.HasTransitCargo == true && !flight.TryRestorePhysicalCargo(PassengerOwner, out reason)) return false;
            if (!TryUnloadAll(out reason)) return false;
            if (returnPickup) flight?.CancelPhysicalReturnReservation();
            SetPhase(ConceptPelicanPhase.Complete);
            Destroy(DestroyMode.Vanish);
            return true;
        }

        public bool TryRetarget(IntVec3 cell, out string reason)
        {
            reason = null;
            if (phase != ConceptPelicanPhase.RecoveryHold || recoveryGrounded || AboardCount != 0 || launchLocked)
            { reason = "Only an empty aircraft holding above a blocked landing site can be retargeted."; return false; }
            reason = ConceptPelicanService.LandingFailure(Map, cell, this);
            if (reason != null) return false;
            launchSource = VisualFrame.GroundPosition;
            landingCell = cell; Position = cell; lastReason = null;
            // The original throw stays in requested. Both renderers use beacon
            // for the active pickup marker, including after saving and loading.
            var pickup = SDService.Registry?.GetCall(callId);
            if (pickup != null && pickup.kind == StratagemKind.Pelican && pickup.phase == CallPhase.Effect
                && pickup.map == Map && pickup.contractId == contractId)
                pickup.beacon = cell;
            SetPhase(ConceptPelicanPhase.Approach);
            return true;
        }

        public override string GetInspectString()
            => "Pelican: " + PelicanPresentation.PhaseLabel(phase) + "\nAboard " + Manifest.Length + "/4" + (PendingBoarders > 0 ? " — boarding " + PendingBoarders : "")
                + (Manifest.Length > 0 ? "\n" + string.Join(", ", Manifest.Select(p => p.LabelShortCap)) : "")
                + (string.IsNullOrEmpty(lastReason) ? "" : "\n" + lastReason);

        public override IEnumerable<Gizmo> GetGizmos()
        {
            if (BoardingOpen)
            {
                var launch = PelicanPresentation.Command("Launch Pelican",
                    "Launch with the passengers aboard. Pawns still boarding remain outside.\n" + string.Join(", ", Aboard.Select(p => p.LabelShortCap)),
                    PelicanPresentation.Launch, () => { if (!TryLaunch(out string reason)) SDService.Reject(reason); });
                if (!Aboard.Contains(caller)) launch.Disable("The requesting pawn must be aboard.");
                yield return launch;
            }
            foreach (Pawn p in Manifest)
            {
                Pawn passenger = p;
                bool mapHeld = PassengerOwner.Contains(passenger);
                yield return PelicanPresentation.Command((mapHeld ? "Select " : "Info: ") + passenger.LabelShortCap,
                    "Inspect this passenger.", PelicanPresentation.Passenger, () => {
                        if (mapHeld) { Find.Selector.ClearSelection(); Find.Selector.Select(passenger, false, false); }
                        else Find.WindowStack.Add(new Dialog_InfoCard(passenger));
                    });
            }
            if (!launchLocked && !handoffCommitted)
                yield return PelicanPresentation.Command("Cancel pickup", "Unload passengers and dismiss the Pelican. If disembarking is blocked, the Pelican waits.",
                    PelicanPresentation.Cancel, () => { if (!TryCancel(out string reason)) SDService.Reject(reason); });
            if (phase == ConceptPelicanPhase.RecoveryHold && !recoveryGrounded && !handoffCommitted)
                yield return PelicanPresentation.Command("Retarget landing", lastReason, PelicanPresentation.Retarget,
                    () => Find.Targeter.BeginTargeting(new TargetingParameters { canTargetLocations = true, canTargetPawns = false, canTargetBuildings = false, canTargetItems = false }, t => { if (!TryRetarget(t.Cell, out string reason)) SDService.Reject(reason); }));
            if (phase == ConceptPelicanPhase.RecoveryHold && handoffCommitted)
                yield return PelicanPresentation.Command("Retry docking", lastReason, PelicanPresentation.Dock, CompleteDocking);
        }

        public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Pawn selPawn)
        {
            if (CanBoard(selPawn, out string reason))
                yield return new FloatMenuOption("Board Pelican", () => { if (!OrderBoard(selPawn, out string failed)) SDService.Reject(failed); }, PelicanPresentation.Board, Color.white);
            else yield return new FloatMenuOption("Cannot board Pelican: " + reason, null, PelicanPresentation.Board, Color.white);
        }

        public override IEnumerable<FloatMenuOption> GetMultiSelectFloatMenuOptions(IEnumerable<Pawn> selPawns)
        {
            Pawn[] selected = selPawns?.Where(p => p != null).Distinct().ToArray() ?? Array.Empty<Pawn>();
            if (selected.Length < 2) yield break;
            Pawn[] eligible = ConceptPelicanBoarding.GroupCandidates(this, selected);
            if (eligible.Length == 0)
            {
                string reason = !BoardingOpen ? "The rear ramp is not open." : "No selected pawn can board an available seat.";
                yield return new FloatMenuOption("Cannot board Pelican: " + reason, null, PelicanPresentation.Board, Color.white);
                yield break;
            }
            yield return new FloatMenuOption("Board Pelican (" + eligible.Length + " selected)", () => {
                if (!ConceptPelicanBoarding.OrderGroup(this, selected, out string reason)) SDService.Reject(reason);
            }, PelicanPresentation.Board, Color.white);
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            if (AboardCount > 0 && !TryUnloadAll(out string reason)) { lastReason = reason; return; }
            base.DeSpawn(mode);
        }

        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (AboardCount > 0 && !TryUnloadAll(out string reason)) { lastReason = reason; return; }
            base.Destroy(mode);
        }
    }

    public static class ConceptPelicanService
    {
        // The passenger bar and current-aircraft query run on every frame,
        // even on a map with no flights. Only cache defs, never live aircraft.
        static ThingDef[] aircraftDefs;
        static int defCount;
        internal static void RefreshAircraftDefs()
        {
            aircraftDefs = DefDatabase<ThingDef>.AllDefsListForReading
                .Where(d => d.thingClass == typeof(Thing_ConceptPelican)).ToArray();
            defCount = DefDatabase<ThingDef>.DefCount;
        }
        internal static IEnumerable<Thing_ConceptPelican> AircraftOn(Map map)
        {
            if (map?.listerThings == null) yield break;
            if (aircraftDefs == null || defCount != DefDatabase<ThingDef>.DefCount) RefreshAircraftDefs();
            foreach (var def in aircraftDefs)
                foreach (var thing in map.listerThings.ThingsOfDef(def))
                    if (thing is Thing_ConceptPelican plane && !plane.Destroyed) yield return plane;
        }
        public static Thing_ConceptPelican Current => Verse.Current.Game == null ? null : Find.Maps
            .SelectMany(AircraftOn).FirstOrDefault(p => !p.Complete);
        public static Thing_ConceptPelican AircraftFor(Pawn pawn)
            => (pawn?.ParentHolder as CompConceptPelicanTransporter)?.parent as Thing_ConceptPelican;

        public static string UnavailableReason(Pawn pawn, ContractRecord contract)
        {
            if (pawn?.Spawned != true || !Thing_ConceptPelican.FreePlayerPawn(pawn) || pawn.Downed)
                return "A free conscious pawn on the map must request the Pelican.";
            if (Current != null) return "A Pelican pickup is already outstanding.";
            ExpeditionFlight flight = ExpeditionFlight.Current;
            if (flight != null && !flight.IsTerminal)
            {
                if (flight.Phase != ExpeditionPhase.OnExpedition || !flight.Crew.Contains(pawn) || pawn.Map != flight.DestinationMap)
                    return "Finish the current expedition transport before requesting another Pelican.";
                return ConceptContracts.CanReturn(out string reason) ? null : reason;
            }
            if (contract == null || contract.owner != pawn || contract.state != ContractState.Operational || contract.map != pawn.Map || SDService.Tick >= contract.expiryTick)
                return "The requester needs an operational destroyer on this map.";
            if (!pawn.Map.IsPlayerHome) return "Start the expedition from a retained player home map so the return destination stays available.";
            return null;
        }

        public static string LandingFailure(Map map, IntVec3 cell) => LandingFailure(map, cell, null);
        internal static string LandingFailure(Map map, IntVec3 cell, Thing_ConceptPelican self)
        {
            if (map == null || !Find.Maps.Contains(map)) return "The pickup map is unavailable.";
            foreach (IntVec3 c in CellRect.CenteredOn(cell, 9, 3).Cells.Concat(new[] { cell + new IntVec3(-2, 0, 0) }).Distinct())
            {
                if (!c.InBounds(map)) return "The Pelican's nine-by-three landing footprint must fit inside the map.";
                if (c.Roofed(map)) return "The Pelican needs an entirely unroofed landing footprint and rear ramp.";
                TerrainDef terrain = c.GetTerrain(map);
                if (terrain == null || terrain.passability == Traversability.Impassable
                    || terrain.IsWater || !c.Standable(map)) return "The Pelican needs firm, passable ground across its landing footprint.";
                foreach (Thing t in c.GetThingList(map))
                {
                    if (t == self || t is Thing_SDSignalBall || t.def.category == ThingCategory.Filth || t.def.category == ThingCategory.Mote || t.def.category == ThingCategory.Ethereal) continue;
                    if (t is Pawn || t is Building || t.def.passability == Traversability.Impassable || t.def.fillPercent > .15f)
                        return "Clear pawns, buildings and large obstacles from the Pelican's landing footprint.";
                }
            }
            return null;
        }

        public static Vector3 ShipAnchor(ContractRecord contract, Map map)
        {
            if (map == null) return Vector3.zero;
            // Physical journey proxies keep the existing hull on site while
            // the paid record is transport-only Incoming/Terminated. Consult
            // that saved presentation before the ordinary visibility gate.
            if (contract != null)
            {
                ContractRecord transport = ConceptContracts.PhysicalShip(map, contract.id);
                if (transport != null && !ReferenceEquals(transport, contract)) return Effects.ShipCenter(transport, map);
            }
            if (contract != null && Effects.ShipVisible(contract)) return Effects.ShipCenter(contract, map);
            // Expired ships supply the admitted extraction from high orbit.
            // This is an off-map visual anchor, never restored combat support.
            return new Vector3(map.Size.x * .5f, 0f, map.Size.z + 45f);
        }

        public static string BeginDelivery(CallRecord call)
        {
            if (call == null) return "The Pelican call is unavailable.";
            if (Current?.CallId == call.id) return null;
            if (!Request(call.owner, SDService.Registry?.GetContract(call.contractId), call.map, call.beacon, call.id,
                out Thing_ConceptPelican plane, out string reason, call.committedTick)) return reason;
            return null;
        }

        public static bool DeliveryFinished(CallRecord call)
        {
            if (call == null) return true;
            Thing_ConceptPelican plane = Find.Maps.SelectMany(AircraftOn).FirstOrDefault(p => p.CallId == call.id);
            return plane == null || plane.BoardingOpen || plane.LaunchLocked || plane.HandoffCommitted || plane.Complete;
        }

        public static bool Request(Pawn caller, ContractRecord contract, Map map, IntVec3 cell, int callId,
            out Thing_ConceptPelican aircraft, out string reason, int admittedTick = -1)
        {
            aircraft = null;
            ExpeditionFlight existing = ExpeditionFlight.Current;
            ExpeditionFlight returning = existing != null && !existing.IsTerminal ? existing : null;
            int admission = admittedTick >= 0 ? admittedTick : SDService.Tick;
            // Every expedition passenger returns to the main transport ship,
            // even if that passenger also owns an operational escort hire.
            if (returning != null) contract = SDService.Registry?.GetContract(returning.ContractId);
            // The signal's real release tick reserves extraction eligibility;
            // it must not expire again while the admitted ball is in flight.
            if (admittedTick >= 0)
            {
                CallRecord committed = SDService.Registry?.GetCall(callId);
                reason = admission > SDService.Tick || committed == null || committed.kind != StratagemKind.Pelican
                    || committed.owner != caller || committed.map != map || committed.committedTick != admission
                    || committed.phase == CallPhase.Cancelled || committed.phase == CallPhase.Complete
                    ? "The Pelican has no matching committed pickup signal."
                    : caller?.Spawned != true || caller.Map != map || !Thing_ConceptPelican.FreePlayerPawn(caller)
                    ? "The original requester must remain alive, free and on the pickup map."
                    : Current != null ? "A Pelican pickup is already outstanding."
                    : null;
                // Consciousness was required at actual signal release. Being
                // downed during its flight must not cancel a rescue that can
                // still carry the original living requester aboard.
                if (reason == null && returning != null
                    && (returning.Phase != ExpeditionPhase.OnExpedition || !returning.Crew.Contains(caller) || returning.DestinationMap != map))
                    reason = "This squad is not awaiting expedition extraction.";
                if (reason == null && returning == null)
                {
                    if (contract == null || contract.owner != caller || contract.state != ContractState.Operational
                        || contract.map != map || SDService.Tick >= contract.expiryTick)
                        reason = "The requester needs an operational destroyer on this map.";
                    else if (!map.IsPlayerHome)
                        reason = "Start the expedition from a retained player home map so the return destination stays available.";
                }
            }
            else reason = UnavailableReason(caller, contract);
            if (reason == null && caller.Map != map) reason = "The requester must be on the pickup map.";
            reason = reason ?? LandingFailure(map, cell);
            if (contract == null) reason = reason ?? "The pickup's original destroyer contract is unavailable.";
            if (reason != null) return false;
            if (returning != null && !returning.ReservePhysicalReturnPickup(admission, out reason)) return false;
            try
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamed("SDPC_PhysicalPelican");
                aircraft = (Thing_ConceptPelican)ThingMaker.MakeThing(def);
                aircraft.Initialize(caller, contract, cell, callId, admission, returning);
                GenSpawn.Spawn(aircraft, cell, map);
                if (!aircraft.Spawned || aircraft.Map != map) throw new InvalidOperationException("The aircraft did not spawn on its pickup map.");
                return true;
            }
            catch (Exception error)
            {
                if (aircraft?.Spawned == true && aircraft.AboardCount == 0) aircraft.TryCancel(out string ignored);
                else returning?.CancelPhysicalReturnReservation();
                reason = "Could not admit the Pelican: " + error.Message;
                return false;
            }
        }

        public static IEnumerable<Gizmo> ForPawnGizmos(Pawn pawn)
        {
            Thing_ConceptPelican aboard = AircraftFor(pawn);
            if (aboard != null)
            {
                var disembark = PelicanPresentation.Command("Disembark Pelican", "Leave the Pelican through the rear ramp.",
                    PelicanPresentation.Disembark, () => { if (!aboard.TryDisembark(pawn, out string reason)) SDService.Reject(reason); });
                if (!aboard.BoardingOpen) disembark.Disable("Wait for the grounded aircraft's ramp to open.");
                yield return disembark;
                yield return PelicanPresentation.Command("Select Pelican", aboard.GetInspectString(), PelicanPresentation.Aircraft,
                    () => { Find.Selector.ClearSelection(); Find.Selector.Select(aboard, false, false); });
                yield break;
            }
            Thing_ConceptPelican plane = Current;
            if (pawn?.Spawned != true || plane == null || !plane.BoardingOpen || pawn.Map != plane.Map || pawn.Faction != Faction.OfPlayer) yield break;
            var board = PelicanPresentation.Command("Board Pelican", "Board through the rear ramp. Four seats.",
                PelicanPresentation.Board, () => { if (!plane.OrderBoard(pawn, out string reason)) SDService.Reject(reason); });
            if (!plane.CanBoard(pawn, out string blocked)) board.Disable(blocked);
            yield return board;
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    public static class ConceptPelicanAboardCommands
    {
        [HarmonyPriority(Priority.Last)]
        public static void Postfix(Pawn __instance, ref IEnumerable<Gizmo> __result)
        {
            if (ConceptPelicanService.AircraftFor(__instance) != null)
                __result = ConceptPelicanService.ForPawnGizmos(__instance);
        }
    }

    // Native Gear.CanControl does not test Spawned, and CE's inventory tab
    // inherits it. Retain inspection while removing item/equipment actions for
    // this exact map-held context. Also guard already-open menu callbacks.
    public static class ConceptPelicanGearContext
    {
        static readonly Func<ITab_Pawn_Gear, Pawn> SelectedPawn = AccessTools.MethodDelegate<Func<ITab_Pawn_Gear, Pawn>>(
            AccessTools.PropertyGetter(typeof(ITab_Pawn_Gear), "SelPawnForGear"));
        public static bool Held(ITab_Pawn_Gear tab)
        {
            Pawn pawn = SelectedPawn(tab);
            return pawn?.Spawned == false && ConceptPelicanService.AircraftFor(pawn) != null;
        }
    }

    [HarmonyPatch(typeof(ITab_Pawn_Gear), "get_CanControl")]
    public static class ConceptPelicanGearReadOnly
    {
        public static bool Prefix(ITab_Pawn_Gear __instance, ref bool __result)
        {
            if (!ConceptPelicanGearContext.Held(__instance)) return true;
            __result = false; return false;
        }
    }

    [HarmonyPatch]
    public static class ConceptPelicanHeldGearActions
    {
        public static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ITab_Pawn_Gear), "InterfaceDrop");
            Type inventory = AccessTools.TypeByName("CombatExtended.ITab_Inventory");
            if (inventory == null) yield break;
            foreach (string name in new[] { "InterfaceDropHaul", "InterfaceIngest", "SyncedTryTransferEquipmentToContainer", "SyncedTrySwitchToWeapon", "SyncedReloadApparel" })
            {
                MethodInfo method = AccessTools.DeclaredMethod(inventory, name);
                if (method != null) yield return method;
            }
        }
        public static bool Prefix(ITab_Pawn_Gear __instance)
        {
            if (!ConceptPelicanGearContext.Held(__instance)) return true;
            SDService.Reject("Disembark before changing or dropping this passenger's carried gear.");
            return false;
        }
    }

    [HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.TryTakeOrderedJob))]
    public static class ConceptPelicanHeldOrders
    {
        public static bool Prefix(Pawn ___pawn, ref bool __result)
        {
            if (___pawn?.Spawned != false || ConceptPelicanService.AircraftFor(___pawn) == null) return true;
            SDService.Reject("Disembark from the Pelican before issuing a map order.");
            __result = false; return false;
        }
    }

    [HarmonyPatch(typeof(MapParent), nameof(MapParent.CheckRemoveMapNow))]
    public static class ConceptPhysicalPickupMapPin
    {
        public static bool Prefix(MapParent __instance)
            => !Find.Maps.SelectMany(ConceptPelicanService.AircraftOn)
                .Any(p => !p.Complete && p.Map?.Parent == __instance);
    }
}
