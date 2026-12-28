using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace SuperDestroyer.PelicanConcept
{
    public enum ExpeditionPhase
    {
        OutboundFlight, AwaitingDrop, Descending, OnExpedition,
        ReturnFlight, Complete, RecoveryHold, Lost,
        PelicanTransit, AwaitingDestination, LocalDeparture
    }

    // The native base owns/scribes the real ActiveTransporterInfo containers and
    // participates in GameEnder/PawnsFinder. Its unsafe terminal-arrival routine
    // is deliberately never called. WorldPawns alone ticks the passengers.
    public sealed partial class ExpeditionFlight : TravellingTransporters
    {
        Pawn caller;
        List<Pawn> crew = new List<Pawn>();
        List<int> landedPawnIds = new List<int>();
        Map sourceMap, destinationMap, deploymentMap;
        MapParent destinationParent;
        PlanetTile fromTile = new PlanetTile(-1), toTile = new PlanetTile(-1);
        ExpeditionPhase phase;
        bool returning, arrivalNotified, useNativeDestinationEntry, destinationEntryComplete, hostileExpedition;
        bool admissionQueued;
        int contractId = -1, flightStartedAt, travelTicks = 480, completedAt = -1;
        float progress;
        string lastReason;

        public static ExpeditionFlight Current => ExpeditionService.Current;
        public Pawn Caller => caller;
        public IReadOnlyList<Pawn> Crew => crew;
        public IEnumerable<Pawn> Passengers => Pawns.Where(p => p != null).ToArray();
        public Map SourceMap => sourceMap;
        public Map DestinationMap => destinationMap;
        public Map DeploymentMap => deploymentMap;
        public MapParent DestinationParent => destinationParent ?? destinationMap?.Parent;
        public MapParent PendingDropParent => returning ? sourceMap?.Parent : DestinationParent;
        public Map PendingDropMap => returning ? sourceMap : destinationMap ?? DestinationParent?.Map;
        public bool UseNativeDestinationEntry => useNativeDestinationEntry;
        public bool NativeDestinationEntryComplete => destinationEntryComplete;
        public bool HostileExpedition => hostileExpedition;
        public ExpeditionPhase Phase => phase;
        public bool IsTerminal => phase == ExpeditionPhase.Complete || phase == ExpeditionPhase.Lost;
        public bool IsReturning => returning;
        public bool HomeDrop => returning;
        public int ContractId => contractId;
        public float TravelProgress => progress;
        public int FlightStartedAt => flightStartedAt;
        public int TravelDuration => travelTicks;
        public string Status => "Expedition: " + PelicanPresentation.PhaseLabel(phase) + (string.IsNullOrEmpty(lastReason) ? "" : " — " + lastReason);
        public List<ActiveTransporterInfo> Payloads
        {
            get
            {
                var children = new List<IThingHolder>();
                base.GetChildHolders(children);
                return children.OfType<ActiveTransporterInfo>().ToList();
            }
        }
        public bool HasTransitCargo => Payloads.Any(p => p.innerContainer.Count > 0);
        IEnumerable<Pawn> LivingCrew => crew.Where(p => p != null && !p.Dead && !p.Destroyed);
        static int Now => Find.TickManager.TicksGame;

        internal void Initialize(Pawn operatorPawn, List<Pawn> group, Map source, MapParent destination, bool nativeEntry)
        {
            caller = operatorPawn; crew = group.ToList(); sourceMap = source;
            destinationParent = destination; destinationMap = destination.Map;
            hostileExpedition = destination.Faction?.HostileTo(Faction.OfPlayer) == true;
            useNativeDestinationEntry = nativeEntry; destinationEntryComplete = false;
            contractId = ConceptContracts.MainContractId;
            Tile = source.Tile;
            SetFaction(Faction.OfPlayer);
            BeginLeg(source.Tile, destination.Tile, false);
        }

        internal void CompleteDestinationEntry(Map map)
        { destinationMap = map; destinationEntryComplete = true; }

        public bool PinsMap(MapParent parent)
            => PinsPhysicalMap(parent) || (Spawned && parent == PendingDropParent && HasTransitCargo
               && (phase == ExpeditionPhase.AwaitingDrop || phase == ExpeditionPhase.Descending
                   || phase == ExpeditionPhase.RecoveryHold || progress >= 1f));

        void BeginLeg(PlanetTile from, PlanetTile to, bool home)
        {
            fromTile = from; toTile = to; destinationTile = to;
            returning = home; arrivalNotified = false; progress = 0;
            flightStartedAt = Now; travelTicks = 480;
            phase = home ? ExpeditionPhase.ReturnFlight : ExpeditionPhase.OutboundFlight;
            deploymentMap = null; landedPawnIds.Clear(); lastReason = null;
        }

        public override Vector3 DrawPos
        {
            get
            {
                if (!fromTile.Valid || !toTile.Valid || Find.WorldGrid == null) return base.DrawPos;
                return Vector3.Slerp(Find.WorldGrid.GetTileCenter(fromTile), Find.WorldGrid.GetTileCenter(toTile), progress);
            }
        }

        public override bool ExpandingIconFlipHorizontal => fromTile.Valid && toTile.Valid
            && GenWorldUI.WorldToUIPosition(Find.WorldGrid.GetTileCenter(fromTile)).x
               > GenWorldUI.WorldToUIPosition(Find.WorldGrid.GetTileCenter(toTile)).x;

        public override string GetInspectString()
            => Status + "\nCrew: " + LivingCrew.Count() + "; passengers aboard: " + Passengers.Count()
               + ((phase == ExpeditionPhase.OutboundFlight || phase == ExpeditionPhase.ReturnFlight)
                   ? "\nFlight: " + Mathf.RoundToInt(progress * 100) + "%" : "");

        protected override void TickInterval(int delta)
        {
            // Do not invoke TravellingTransporters.TickInterval: its private
            // Arrived/DoArrivalAction destroys custody even if arrival throws.
            ExpeditionLoss.Check(this);
            TickPhysicalJourney();
            if (phase == ExpeditionPhase.OutboundFlight || phase == ExpeditionPhase.ReturnFlight)
            {
                progress = Mathf.Max(progress, Mathf.Clamp01((Now - flightStartedAt) / (float)travelTicks));
                if (progress < 1f) return;
                Tile = toTile;
                if (PendingDropMap == null && !admissionQueued)
                {
                    admissionQueued = true;
                    // Match the native transport map-generation long event,
                    // while retaining our own safe/retryable custody owner.
                    LongEventHandler.QueueLongEvent(() => {
                        admissionQueued = false;
                        if (Spawned) TryAdmitArrival(out string ignored);
                    }, "GeneratingMapForNewEncounter", false, error => {
                        admissionQueued = false;
                        HoldRecovery("Destination generation failed; passengers remain aboard: " + error.Message);
                    });
                }
                else if (!admissionQueued) TryAdmitArrival(out string ignored);
            }
            if (IsTerminal && completedAt >= 0 && Now - completedAt >= 600 && !HasTransitCargo)
                Destroy();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref caller, "pcCaller");
            Scribe_Collections.Look(ref crew, "pcCrew", LookMode.Reference);
            Scribe_Collections.Look(ref landedPawnIds, "pcLanded", LookMode.Value);
            Scribe_References.Look(ref sourceMap, "pcSourceMap");
            Scribe_References.Look(ref destinationMap, "pcDestinationMap");
            Scribe_References.Look(ref destinationParent, "pcDestinationParent");
            Scribe_References.Look(ref deploymentMap, "pcDeploymentMap");
            Scribe_Values.Look(ref fromTile, "pcFromTile", new PlanetTile(-1));
            Scribe_Values.Look(ref toTile, "pcToTile", new PlanetTile(-1));
            Scribe_Values.Look(ref phase, "pcPhase");
            Scribe_Values.Look(ref returning, "pcReturning");
            Scribe_Values.Look(ref arrivalNotified, "pcArrivalNotified");
            Scribe_Values.Look(ref useNativeDestinationEntry, "pcNativeDestinationEntry");
            Scribe_Values.Look(ref destinationEntryComplete, "pcDestinationEntryComplete");
            Scribe_Values.Look(ref hostileExpedition, "pcHostileExpedition");
            Scribe_Values.Look(ref contractId, "pcContractId", -1);
            Scribe_Values.Look(ref flightStartedAt, "pcFlightStartedAt");
            Scribe_Values.Look(ref travelTicks, "pcTravelTicks", 480);
            Scribe_Values.Look(ref progress, "pcProgress");
            Scribe_Values.Look(ref completedAt, "pcCompletedAt", -1);
            Scribe_Values.Look(ref lastReason, "pcLastReason");
            ExposePhysicalJourney();
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                crew = crew ?? new List<Pawn>(); landedPawnIds = landedPawnIds ?? new List<int>();
                travelTicks = Mathf.Clamp(travelTicks, 360, 720);
                if (destinationParent == null) destinationParent = destinationMap?.Parent;
                // Old concept saves predate this snapshot. Native cleanup can
                // later destroy/replace the parent; retain the encounter's
                // original hostile identity independently of that lifetime.
                if (!hostileExpedition && destinationParent?.Faction?.HostileTo(Faction.OfPlayer) == true)
                    hostileExpedition = true;
                if ((phase == ExpeditionPhase.OnExpedition || IsTerminal) && !HasTransitCargo)
                    destinationTile = new PlanetTile(-1);
                admissionQueued = false;
            }
        }

        public Vector3 PodLaunchSource(Map map)
        {
            ContractRecord contract = returning && map == sourceMap
                ? ConceptContracts.State?.HomeVisual : SDService.Registry?.GetContract(contractId);
            return contract != null ? ShipPresentation.FiringPoint(contract, map) : Effects.OrbitSource(map, 0);
        }

        bool TryAdmitArrival(out string reason)
        {
            reason = null;
            if (arrivalNotified) return true;
            if (progress < 1f || Tile != toTile)
            { reason = "The transport has not completed its world flight."; return false; }
            try
            {
                // The bridge validates capacity/owner/map before granting its
                // once-only support epoch. Do not permit pods until it succeeds.
                if (!DestinationAdmission.TryAdmit(this, out Map admitted, out reason))
                { HoldRecovery(reason); return false; }
                ConceptContracts.ArriveDestination(this);
                arrivalNotified = true; phase = ExpeditionPhase.AwaitingDrop; lastReason = null;
                ConceptUI.NotifyAwaitingDrop(this);
                return true;
            }
            catch (Exception error)
            {
                reason = "Arrival admission failed; passengers remain aboard: " + error.Message;
                HoldRecovery(reason);
                return false;
            }
        }

        internal void HoldRecovery(string reason)
        { phase = ExpeditionPhase.RecoveryHold; lastReason = reason; }

        internal void MarkLost(string reason)
        {
            // This is bookkeeping for a fully released expedition, never a
            // pawn transfer or a reason to destroy a populated native holder.
            if (IsTerminal || HasTransitCargo || returning) return;
            phase = ExpeditionPhase.Lost; completedAt = Now; lastReason = reason;
            destinationTile = new PlanetTile(-1);
            ExpeditionLoss.Remember(this);
            ConceptContracts.TerminateLost(this);
            Messages.Message("Expedition lost. " + reason, MessageTypeDefOf.NegativeEvent, false);
        }

        public bool ChooseDrop(IntVec3 cell, out string reason)
            => ChooseDrop(cell, null, out reason);

        public bool ChooseDrop(IntVec3 cell, List<IntVec3> landingCells, out string reason)
        {
            reason = null;
            if (phase != ExpeditionPhase.AwaitingDrop && phase != ExpeditionPhase.RecoveryHold)
            { reason = "The transport has not reached its drop phase."; return false; }
            if (!TryAdmitArrival(out reason)) return false;
            Map map = PendingDropMap;
            if (map == null || !Find.Maps.Contains(map))
            { reason = "The existing destination map is unavailable; passengers remain aboard."; return false; }
            if (!Passengers.Any()) { reason = "There are no passengers awaiting insertion."; return false; }
            if (!ConceptContracts.PresentationReadyForDrop(this, out reason)) return false;
            if (deploymentMap != map) landedPawnIds.Clear();
            deploymentMap = map;
            // The pod module validates the entire replacement plan before it
            // removes old, unreleased visuals during a recovery re-selection.
            if (PersonnelPods.TryDeploy(this, Payloads, map, cell, landingCells, out reason))
            { phase = ExpeditionPhase.Descending; lastReason = null; return true; }
            lastReason = reason;
            return false;
        }

        public bool TryReleasePawn(Pawn pawn, Map map, IntVec3 cell, out string reason)
        {
            reason = null;
            if (pawn == null || !crew.Contains(pawn) || pawn.Dead || pawn.Destroyed)
            { reason = "The original living passenger is unavailable."; return false; }
            if (map == null || map != deploymentMap || !Find.Maps.Contains(map))
            { reason = "The insertion map is unavailable; the passenger remains aboard."; return false; }
            if (pawn.Spawned)
            {
                if (pawn.Map == map) return true;
                reason = "The passenger is already spawned on another map."; return false;
            }
            if (phase != ExpeditionPhase.Descending && phase != ExpeditionPhase.RecoveryHold)
            { reason = "This transport is not performing an insertion."; return false; }
            if (!cell.InBounds(map) || !cell.Standable(map) || cell.GetThingList(map).OfType<Pawn>().Any())
            { reason = "The emergence cell is blocked; the passenger remains aboard."; return false; }
            ActiveTransporterInfo payload = Payloads.FirstOrDefault(p => p.innerContainer.Contains(pawn));
            if (payload == null)
            { reason = "The passenger is not aboard this transport."; return false; }
            if (!TryPlaceOwnedPawn(payload.innerContainer, pawn, cell, map, ThingPlaceMode.Direct, out reason)) return false;
            if (pawn.drafter != null) pawn.drafter.Drafted = true;
            lastReason = null;
            return true;
        }

        static bool TryPlaceOwnedPawn(ThingOwner owner, Pawn pawn, IntVec3 cell, Map map, ThingPlaceMode mode, out string reason)
        {
            reason = null;
            // Native Pawn.SpawnSetup removes WorldPawns after its base SpawnSetup.
            // Remove before that handoff, as native active-pod insertion does,
            // and restore registered transport custody if placement is refused.
            if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn);
            try
            {
                bool placed = owner.TryDrop(pawn, cell, map, mode, out Thing released, playDropSound: false);
                if (placed && ReferenceEquals(released, pawn) && pawn.Spawned && pawn.Map == map) return true;
                reason = "The passenger could not land and remains aboard. Try another landing cell.";
            }
            catch (Exception error)
            { reason = "Native passenger placement failed: " + error.Message; }
            finally
            {
                if (pawn.Spawned)
                {
                    // An exception late in SpawnSetup may precede TryDrop's
                    // owner.Remove; never leave both a map and container owner.
                    if (owner.Contains(pawn)) owner.Remove(pawn);
                    if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn);
                }
                else if (!pawn.Destroyed)
                {
                    if (pawn.ParentHolder == null) owner.TryAdd(pawn, false);
                    if (!Find.WorldPawns.Contains(pawn)) Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Decide);
                }
            }
            return pawn.Spawned && pawn.Map == map;
        }

        public void NotifyPawnLanded(Pawn pawn)
        {
            if (pawn == null || !crew.Contains(pawn) || !pawn.Spawned || pawn.Map != deploymentMap) return;
            if (!landedPawnIds.Contains(pawn.thingIDNumber)) landedPawnIds.Add(pawn.thingIDNumber);
            if (phase != ExpeditionPhase.Descending && phase != ExpeditionPhase.RecoveryHold) return;
            Pawn[] expected = LivingCrew.ToArray();
            if (expected.Length == 0 || expected.Any(p => !p.Spawned || p.Map != deploymentMap || !landedPawnIds.Contains(p.thingIDNumber))) return;
            lastReason = null;
            // Native map cleanup classifies every TravellingTransporters with
            // a matching destinationTile as still incoming, even if empty.
            // Our persistent logistics record must stop pinning this map once
            // all actual pods finish. BeginLeg restores it for a real flight.
            destinationTile = new PlanetTile(-1);
            if (!returning) phase = ExpeditionPhase.OnExpedition;
            else
            {
                phase = ExpeditionPhase.Complete; completedAt = Now;
                ConceptContracts.FinishReturn(this);
            }
        }

        public void NotifyDeploymentFailed(string reason)
        {
            // Personnel pods retry; a visual failure never destroys real cargo.
            lastReason = reason;
            if (phase == ExpeditionPhase.Descending) phase = ExpeditionPhase.RecoveryHold;
        }

        public bool TryReturn(out string reason)
        {
            reason = null;
            ExpeditionLoss.Check(this);
            if (phase != ExpeditionPhase.OnExpedition) { reason = IsTerminal ? Status : "The crew has not finished inserting."; return false; }
            if (sourceMap == null || !Find.Maps.Contains(sourceMap)) { reason = "The home map is unavailable."; return false; }
            Pawn[] living = LivingCrew.ToArray();
            if (living.Length == 0 || living.Any(p => !p.Spawned || p.Map != destinationMap))
            { reason = "Every surviving crew member must be present on the destination map."; return false; }
            if (living.Any(p => p.Faction != Faction.OfPlayer || p.IsPrisoner || p.HostFaction != null))
            { reason = "Crew held by another transport cannot be extracted."; return false; }
            if (!ConceptContracts.CanReturn(out reason)) return false;
            if (!TryBoard(living.ToList(), destinationMap, out reason)) return false;
            BeginLeg(destinationMap.Tile, sourceMap.Tile, true);
            ConceptContracts.BeginReturn(this);
            return true;
        }

        internal bool TryBoard(List<Pawn> group, Map map, out string reason)
        {
            reason = null;
            var starts = group.ToDictionary(p => p, p => p.Position);
            var payload = new ActiveTransporterInfo(this);
            try
            {
                foreach (Pawn pawn in group)
                {
                    pawn.jobs?.StopAll();
                    pawn.DeSpawn();
                    if (!payload.innerContainer.TryAdd(pawn, false)) throw new InvalidOperationException("Native container refused " + pawn.LabelShort + ".");
                }
                // Spawned world owner and populated list precede WorldPawns
                // registration, exactly as in the native transport flow.
                AddTransporter(payload, true);
                return true;
            }
            catch (Exception error)
            {
                // Retain a recognized owner if any rollback placement fails.
                string rollbackFailure = null;
                try
                { if (!Payloads.Contains(payload) && payload.innerContainer.Count > 0) AddTransporter(payload, false); }
                catch (Exception registrationError) { rollbackFailure = registrationError.Message; }
                foreach (Pawn pawn in group.Where(p => !p.Spawned))
                {
                    try
                    {
                        ActiveTransporterInfo owner = Payloads.FirstOrDefault(p => p.innerContainer.Contains(pawn));
                        if (owner == null && pawn.ParentHolder == null)
                        {
                            if (!Payloads.Contains(payload)) AddTransporter(payload, false);
                            payload.innerContainer.TryAdd(pawn, false); owner = payload;
                        }
                        if (owner != null) TryPlaceOwnedPawn(owner.innerContainer, pawn, starts[pawn], map, ThingPlaceMode.Near, out rollbackFailure);
                    }
                    catch (Exception placementError) { rollbackFailure = placementError.Message; }
                }
                reason = "Boarding failed: " + error.Message;
                if (group.Any(p => !p.Spawned)) HoldRecovery(reason + " Passengers remain aboard. " + rollbackFailure);
                return false;
            }
        }
    }

    public static partial class ExpeditionService
    {
        public static ExpeditionFlight Current
        {
            get
            {
                if (Verse.Current.Game == null || Find.World == null) return null;
                ExpeditionFlight[] flights = Find.WorldObjects.AllWorldObjects.OfType<ExpeditionFlight>().ToArray();
                return flights.FirstOrDefault(f => !f.IsTerminal) ?? flights.LastOrDefault();
            }
        }

        public static bool TryLaunch(Pawn caller, List<Pawn> crew, Map destination, out string reason)
        {
            reason = null;
            if (destination == null || !Find.Maps.Contains(destination))
            { reason = "The existing destination map is unavailable."; return false; }
            return TryLaunchInternal(caller, crew, destination.Parent, false, out reason);
        }

        public static bool TryLaunch(Pawn caller, List<Pawn> crew, MapParent destination, out string reason)
            => TryLaunchInternal(caller, crew, destination, true, out reason);

        static bool TryLaunchInternal(Pawn caller, List<Pawn> crew, MapParent destination, bool nativeEntry, out string reason)
        {
            reason = null;
            if (Current != null && !Current.IsTerminal) { reason = "An expedition is already active."; return false; }
            Map source = caller?.Map;
            if (source == null || destination == null || destination == source.Parent)
            { reason = "Choose another destination world object."; return false; }
            if (crew == null || crew.Count < 1 || crew.Count > 4 || crew.Distinct().Count() != crew.Count || !crew.Contains(caller)
                || crew.Any(p => p == null || p.Dead || p.Destroyed || !p.Spawned || p.Map != source || p.Faction != Faction.OfPlayer))
            { reason = "Select the caller and up to three other living player pawns on this map."; return false; }
            if (!source.Tile.Valid || !destination.Tile.Valid) { reason = "Both existing maps require valid world tiles."; return false; }
            if (!DestinationAdmission.CanLaunch(destination, crew, out reason)) return false;
            if (!ConceptContracts.PrepareOutbound(caller, crew, source, destination, out reason)) return false;
            ExpeditionFlight flight = null;
            try
            {
                flight = (ExpeditionFlight)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("SD_ConceptExpedition"));
                flight.Initialize(caller, crew, source, destination, nativeEntry);
                Find.WorldObjects.Add(flight);
                if (flight.TryBoard(crew, source, out reason)) return true;
                if (!flight.HasTransitCargo && crew.All(p => p.Spawned && p.Map == source))
                { flight.Destroy(); ConceptContracts.CancelOutbound(); }
                return false;
            }
            catch (Exception error)
            {
                reason = "Could not prepare the transport: " + error.Message;
                if (flight == null || (!flight.HasTransitCargo && crew.All(p => p.Spawned && p.Map == source)))
                { if (flight?.Spawned == true) flight.Destroy(); ConceptContracts.CancelOutbound(); }
                else flight.HoldRecovery(reason + " Passengers remain aboard.");
                return false;
            }
        }
    }
}
