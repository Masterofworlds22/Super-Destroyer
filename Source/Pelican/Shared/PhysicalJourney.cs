using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    // A transport presentation is not a second contract or passenger owner.
    // Only these small pose/name snapshots are saved, never paid resources.
    public sealed class ConceptTransportShip : IExposable
    {
        public int id, slot, operationalTick, departureTick = -1, arrivalTick = -1;
        // Legacy saves, return trips and home presentations retain their original path.
        public int outboundDelay = -1;
        public Pawn owner;
        public string shipName;
        public Map map;
        public Vector3 start, forward;
        ContractRecord visual;
        public ContractRecord Visual {
            get {
                if (visual == null) visual = new ContractRecord();
                visual.id = id; visual.owner = owner; visual.shipName = shipName;
                visual.map = map; visual.tile = map?.Tile ?? -1; visual.orbitSlot = slot;
                visual.operationalTick = operationalTick; visual.departureTick = departureTick;
                visual.state = departureTick < 0 ? ContractState.Operational : ContractState.Withdrawing;
                return visual;
            }
        }
        public Vector3 Center {
            get {
                Vector3 center=start;
                if(arrivalTick>=0) {
                    float t=Mathf.Clamp01((SDService.Tick-arrivalTick)/(float)ConceptContracts.IngressTicks);
                    float distance=Mathf.Max(map.Size.x,map.Size.z)*.5f+40f;
                    center-=forward*(distance*(1f-Mathf.SmoothStep(0,1,t)));
                }
                if (departureTick >= 0) {
                    int age = SDService.Tick - departureTick;
                    float progress = outboundDelay >= 0 ? ExpeditionDeparture.Progress(age, outboundDelay)
                        : Mathf.Pow(Mathf.Clamp01(age / (float)ShipThrust.DepartureTicks), 1.35f);
                    center += forward * (Effects.DepartureDistance(map, start, forward) * progress);
                }
                return center;
            }
        }
        public bool Cleared {
            get {
                if (map == null || !Find.Maps.Contains(map)) return true;
                // Preserve the one-second clearance interval after exit.
                if (departureTick < 0 || SDService.Tick < departureTick + ShipThrust.DepartureTicks + 60) return false;
                Vector3 p = Center; float half = ShipPresentation.HullSize * .5f + 3f;
                if (Mathf.Abs(forward.x) >= Mathf.Abs(forward.z)) return forward.x >= 0 ? p.x - half >= map.Size.x : p.x + half <= 0;
                return forward.z >= 0 ? p.z - half >= map.Size.z : p.z + half <= 0;
            }
        }
        public void ExposeData() {
            Scribe_Values.Look(ref id, "id"); Scribe_Values.Look(ref slot, "slot");
            Scribe_Values.Look(ref operationalTick, "operationalTick"); Scribe_Values.Look(ref departureTick, "departureTick", -1);
            Scribe_Values.Look(ref outboundDelay, "outboundDelay", -1);
            Scribe_Values.Look(ref arrivalTick, "arrivalTick", -1);
            Scribe_References.Look(ref owner, "owner"); Scribe_Values.Look(ref shipName, "shipName");
            Scribe_References.Look(ref map, "map"); Scribe_Values.Look(ref start, "start"); Scribe_Values.Look(ref forward, "forward");
            if (Scribe.mode == LoadSaveMode.PostLoadInit) {
                if (outboundDelay > 3 * ExpeditionDeparture.EscortSpacing) outboundDelay = -1;
                visual = null;
            }
        }
    }

    public sealed partial class GameComponent_ConceptContracts
    {
        public bool physicalMission;
        public List<ConceptTransportShip> transportShips = new List<ConceptTransportShip>();
        void ExposePhysicalPresentation() {
            Scribe_Values.Look(ref physicalMission, "physicalMission");
            Scribe_Collections.Look(ref transportShips, "physicalTransportShips", LookMode.Deep);
            ExposeActiveFleet();
            if (Scribe.mode == LoadSaveMode.PostLoadInit) transportShips = transportShips ?? new List<ConceptTransportShip>();
        }
    }

    public static partial class ConceptContracts
    {
        static List<int> PhysicalEscortIds(Pawn caller, IEnumerable<Pawn> crew, out string reason)
            => SelectEscortIds(caller,crew,caller.MapHeld,out List<int> ignored,out reason);
        public static bool CanCommitPhysicalOutbound(Pawn caller, IReadOnlyList<Pawn> crew, Map source, out string reason) {
            reason = null; var main = SDService.Registry?.Active(caller);
            if (State == null || SDService.Registry == null) reason = "Expedition components are unavailable.";
            else if (State.missionOpen) reason = "Finish the current expedition first.";
            else if (source == null || !Find.Maps.Contains(source) || !source.IsPlayerHome || !source.Tile.Valid || source.Tile.Layer != Find.WorldGrid.Surface)
                reason = "Outbound pickup requires a retained player home on the surface.";
            else if (main == null || main.state != ContractState.Operational || main.map != source || SDService.Tick >= main.expiryTick)
                reason = "The requesting pawn's source destroyer is no longer operational; disembark or cancel the pickup.";
            else if (crew == null || crew.Count < 1 || crew.Count > 4 || !crew.Contains(caller)) reason = "The requesting contract owner must be aboard with at most three companions.";
            else if (LiveCall(main.id)) reason = "Wait for the requesting pawn's committed support to finish before launching.";
            if (reason != null) return false;
            return PhysicalEscortIds(caller, crew, out reason) != null;
        }
        internal static bool CommitPhysicalOutbound(Pawn caller, List<Pawn> crew, Map source, out string reason) {
            if (!CanCommitPhysicalOutbound(caller, crew, source, out reason)) return false;
            var s = State; var main = SDService.Registry.Active(caller);
            List<int> escorts = SelectEscortIds(caller, crew, source, out List<int> activeIds, out reason);
            if (escorts == null) return false;
            s.mainId = main.id; s.originalExpiry = main.expiryTick; s.originalOperational = main.operationalTick;
            s.originalState = main.state; s.originalSlot = main.orbitSlot; s.originalTile = main.tile;
            s.home = source; s.destination = null; s.destinationParent = null; s.destinationTile = -1;
            s.escortIds = escorts; s.entryTick = s.supportDeadline = s.returnEntryTick = s.returnDepartureTick = -1;
            s.missionOpen = s.physicalMission = true; s.arrivalGranted = s.returning = s.homePresentation = false;
            s.pendingEscortArrivalIds.Clear(); s.unpresentedShipIds.Clear(); s.mainArrivalMessagePending = false;
            s.arrivalPresentationSchema = 1; s.arrivalDelayRemaining = ArrivalDelayTicks; s.arrivalVisualTick = -1; s.legacyArrivalPresented = false;
            s.dropDraft = null; s.transportShips.Clear(); CaptureActiveFleet(main,activeIds);
            foreach(int id in new[]{main.id}.Concat(activeIds))SnapshotPhysicalShip(SDService.Registry.GetContract(id),source);
            // Existing hire clocks/resources are untouched. Incoming prevents
            // combat while the visible transport rendezvous stays available.
            SuspendActiveFleet();
            return true;
        }
        internal static bool SelectPhysicalDestination(ExpeditionFlight flight, MapParent destination, out string reason) {
            reason = null; var s = State; var registry = SDService.Registry;
            if (s?.physicalMission != true || flight == null || flight.ContractId != s.mainId || !s.missionOpen || s.arrivalGranted)
            { reason = "The outbound transport is not awaiting its first destination."; return false; }
            if (destination == null || destination == s.home?.Parent || !destination.Spawned || !destination.Tile.Valid)
            { reason = "Choose another available surface settlement, quest site or loaded map."; return false; }
            if (!DestinationAdmission.CanLaunch(destination, flight.Passengers, out reason)) return false;
            var selected=s.escortIds.Select(registry.GetContract).Where(c=>c!=null&&c.owner!=null&&!c.owner.Dead
                &&(c.state==ContractState.Queued||s.activeEscortIds.Contains(c.id)&&c.state==ContractState.Incoming)).ToList();
            var own=new HashSet<int>(selected.Select(c=>c.id).Concat(new[]{s.mainId}));
            int others=registry.contracts.Count(c=>!own.Contains(c.id)&&c.tile==destination.Tile&&c.HoldsCapacity);
            if(others+own.Count>4)
            {reason="The destination has insufficient destroyer capacity.";return false;}
            ContractRecord main = registry.GetContract(s.mainId);
            if (main == null || main.owner == null || main.owner.Dead)
            { reason = "The requesting contract owner is unavailable; return to the pickup map."; return false; }
            s.escortIds = selected.Select(c=>c.id).ToList();
            s.destination = destination.Map; s.destinationParent = destination; s.destinationTile = destination.Tile;
            RouteActiveFleet(destination.Tile);
            return true;
        }
        static void SnapshotPhysicalShip(ContractRecord contract, Map map) {
            if (contract == null || map == null || State.transportShips.Any(v => v.id == contract.id && v.map == map)) return;
            State.transportShips.Add(new ConceptTransportShip {
                id = contract.id, owner = contract.owner, shipName = contract.shipName, map = map,
                slot = contract.orbitSlot, operationalTick = contract.operationalTick,
                start = Effects.ShipCenter(contract, map), forward = Effects.OrbitForward(contract.orbitSlot)
            });
        }
        internal static void CommitPhysicalReturn(ExpeditionFlight flight, Map pickup) {
            var s = State; SnapshotHomeFleet(pickup); s.returning = true; s.transportShips.Clear();
            foreach (int id in new[] { s.mainId }.Concat(s.escortIds)) {
                ContractRecord c = SDService.Registry.GetContract(id); if (c == null) continue;
                // Already expired/withdrawing ships keep their native exit;
                // they are never resurrected as an operational transport hull.
                if (c.map == pickup && c.state == ContractState.Operational && Effects.ShipVisible(c)) SnapshotPhysicalShip(c, pickup);
                if (c.state == ContractState.Operational || c.state == ContractState.Incoming) {
                    c.state = ContractState.Terminated; c.reservation = false; c.result = "physical_pelican_return_transport";
                }
            }
        }
        internal static void StartPhysicalDeparture(ExpeditionFlight flight, Map pickup) {
            int ignition = SDService.Tick;
            foreach (ConceptTransportShip visual in State.transportShips.Where(v => v.map == pickup))
            {
                if (visual.departureTick >= 0) continue;
                visual.departureTick = ignition;
                // Keep positive offsets already written into in-flight 0.4.84 saves.
                if (!flight.IsReturning) visual.outboundDelay = 0;
            }
        }
        public static bool PhysicalDepartureComplete(Map map) {
            var s = State; if (s == null) return false;
            if (s.transportShips.Any(v => v.map == map && !v.Cleared)) return false;
            return !new[] { s.mainId }.Concat(s.escortIds).Select(id => SDService.Registry.GetContract(id))
                .Any(c => c?.map == map && c.state == ContractState.Withdrawing && SDService.Tick < c.departureTick + 480);
        }
        internal static void ClearPhysicalShips() => State?.transportShips.Clear();
        internal static bool HasPhysicalProxy(ContractRecord c, Map map)
            => c != null && State?.transportShips.Any(v => v.id == c.id && v.map == map) == true;
        internal static bool TryPhysicalShipCenter(ContractRecord c, Map map, out Vector3 center) {
            ConceptTransportShip ship = State?.transportShips.FirstOrDefault(v => v.id == c.id && v.map == map);
            center = ship?.Center ?? Vector3.zero; return ship != null;
        }
        public static ContractRecord PhysicalShip(Map map, int contractId) {
            ConceptTransportShip ship = State?.transportShips.FirstOrDefault(v => v.id == contractId && v.map == map);
            return ship?.Visual ?? SDService.Registry?.GetContract(contractId);
        }
        public static void DrawPhysicalShips(Map map) {
            if (State == null) return;
            foreach (ConceptTransportShip ship in State.transportShips.Where(v => v.map == map && !v.Cleared)) ShipPresentation.Draw(ship.Visual, map);
        }
    }

    public sealed partial class ExpeditionFlight
    {
        bool physicalMission, physicalWorldTravelStarted, physicalReturnReserved;
        Map physicalPickupMap;
        public bool IsPhysicalMission => physicalMission;
        public Map PhysicalPickupMap => physicalPickupMap;
        public bool ReturnPickupReserved => physicalReturnReserved;
        Thing_ConceptPelican IncompletePhysicalAircraft => Find.Maps
            .SelectMany(ConceptPelicanService.AircraftOn)
            .FirstOrDefault(p => p.Flight == this && !p.HandoffCommitted && !p.Complete);
        public bool CanRecoverToPickup => physicalMission && HasTransitCargo && sourceMap != null && Find.Maps.Contains(sourceMap)
            && IncompletePhysicalAircraft == null
            && (phase == ExpeditionPhase.AwaitingDestination || (phase == ExpeditionPhase.RecoveryHold && !ConceptContracts.ArrivalGranted));
        public bool WorldVisible => !physicalMission || (physicalWorldTravelStarted &&
            (phase == ExpeditionPhase.OutboundFlight || phase == ExpeditionPhase.ReturnFlight ||
                (phase == ExpeditionPhase.RecoveryHold && PendingDropParent != null && progress >= 1f && HasTransitCargo)));
        public override bool SelectableNow => WorldVisible && base.SelectableNow;
        public override void Draw() { if (WorldVisible) base.Draw(); }
        bool PinsPhysicalMap(MapParent parent) => physicalMission && Spawned && HasTransitCargo && physicalPickupMap?.Parent == parent
            && (phase == ExpeditionPhase.PelicanTransit || phase == ExpeditionPhase.AwaitingDestination || phase == ExpeditionPhase.LocalDeparture
                || phase == ExpeditionPhase.RecoveryHold);
        void ExposePhysicalJourney() {
            Scribe_Values.Look(ref physicalMission, "pcPhysicalMission");
            Scribe_Values.Look(ref physicalWorldTravelStarted, "pcPhysicalWorldTravelStarted");
            Scribe_Values.Look(ref physicalReturnReserved, "pcPhysicalReturnReserved");
            Scribe_References.Look(ref physicalPickupMap, "pcPhysicalPickupMap");
        }
        internal void InitializePhysical(Pawn operatorPawn, List<Pawn> group, Map pickup) {
            caller = operatorPawn; crew = group.ToList(); sourceMap = pickup; physicalPickupMap = pickup;
            physicalMission = true; physicalWorldTravelStarted = false; contractId = ConceptContracts.MainContractId;
            Tile = pickup.Tile; fromTile = toTile = pickup.Tile; destinationTile = new PlanetTile(-1);
            SetFaction(Faction.OfPlayer); phase = ExpeditionPhase.PelicanTransit; progress = 0;
        }
        public ContractRecord TransportShip(Map map) => ConceptContracts.PhysicalShip(map, contractId);
        public bool ReservePhysicalReturnPickup(int requestTick, out string reason) {
            reason = null;
            if (phase != ExpeditionPhase.OnExpedition || !ConceptContracts.ArrivalGranted || sourceMap == null || !Find.Maps.Contains(sourceMap))
                reason = "No deployed squad with a retained home is available for extraction.";
            else if (requestTick < 0 || requestTick > Now || requestTick >= ConceptContracts.GraceDeadline)
                reason = "The two-hour Pelican request window has closed.";
            if (reason != null) return false;
            physicalReturnReserved = true; return true;
        }
        public void CancelPhysicalReturnReservation() { if (phase == ExpeditionPhase.OnExpedition) physicalReturnReserved = false; }
        public bool TryAcceptPhysicalReturn(List<Pawn> group, Map pickup, ThingOwner owner, out string reason) {
            reason = null;
            if (phase != ExpeditionPhase.OnExpedition || pickup != destinationMap || !physicalReturnReserved)
            { reason = "This extraction has no admitted Pelican pickup."; return false; }
            if (sourceMap == null || !Find.Maps.Contains(sourceMap)) { reason = "The saved home map is unavailable."; return false; }
            if (!ValidateHeldCrew(group, owner, out reason) || group.Any(p => !crew.Contains(p))) {
                reason = reason ?? "Only the original expedition crew can join this return."; return false;
            }
            if (!TryTakeHeldCrew(group, owner, out reason)) return false;
            crew = group.ToList(); physicalPickupMap = pickup; returning = true; physicalMission = true;
            physicalWorldTravelStarted = false; physicalReturnReserved = false; phase = ExpeditionPhase.PelicanTransit;
            destinationTile = new PlanetTile(-1); ConceptContracts.CommitPhysicalReturn(this, pickup);
            return true;
        }
        public void NotifyPhysicalDocked() {
            if (!physicalMission || phase != ExpeditionPhase.PelicanTransit || !HasTransitCargo) return;
            if (returning) { ConceptContracts.StartPhysicalDeparture(this, physicalPickupMap); phase = ExpeditionPhase.LocalDeparture; ConceptUI.ShowDeparture(this); }
            else { phase = ExpeditionPhase.AwaitingDestination; ConceptUI.NotifyDocked(this); }
        }
        public bool TrySelectPhysicalDestination(MapParent parent, out string reason) {
            reason = null;
            if (phase != ExpeditionPhase.AwaitingDestination || !HasTransitCargo) { reason = "The squad has not docked for destination selection."; return false; }
            if (!ConceptContracts.SelectPhysicalDestination(this, parent, out reason)) return false;
            destinationParent = parent; destinationMap = parent.Map; useNativeDestinationEntry = true; destinationEntryComplete = false;
            hostileExpedition = parent.Faction?.HostileTo(Faction.OfPlayer) == true;
            ConceptContracts.StartPhysicalDeparture(this, physicalPickupMap); phase = ExpeditionPhase.LocalDeparture;
            ConceptUI.ShowDeparture(this); return true;
        }
        public bool TryReturnToPickupMap(out string reason) {
            reason = null;
            if (!CanRecoverToPickup)
            { reason = "No safely docked outbound squad is awaiting recovery."; return false; }
            crew = Passengers.Where(p => !p.Dead && !p.Destroyed).ToList();
            if (crew.Count == 0) { reason = "No living passengers can deploy; the flight is held for recovery."; return false; }
            returning = true; ConceptContracts.State.returning = true;
            foreach(int id in new[]{contractId}.Concat(ConceptContracts.EscortContractIds)) {
                ContractRecord member=SDService.Registry.GetContract(id);
                if(member!=null&&member.state!=ContractState.Queued){member.state=ContractState.Terminated;member.reservation=false;}
            }
            ConceptContracts.StartPhysicalDeparture(this, physicalPickupMap); phase = ExpeditionPhase.LocalDeparture;
            ConceptUI.ShowDeparture(this); return true;
        }
        void TickPhysicalJourney() {
            if (!physicalMission || phase != ExpeditionPhase.LocalDeparture || !ConceptContracts.PhysicalDepartureComplete(physicalPickupMap)) return;
            if (!returning && (destinationParent == null || destinationParent.Destroyed || !destinationParent.Spawned
                || !destinationParent.Tile.Valid)) {
                HoldRecovery("The destination disappeared. Passengers remain aboard; return to the pickup map.");
                return;
            }
            PlanetTile target = returning ? sourceMap.Tile : destinationParent.Tile;
            physicalWorldTravelStarted = true; ConceptContracts.ClearPhysicalShips();
            BeginLeg(physicalPickupMap.Tile, target, returning);
            ConceptUI.Defer(() => { if (Spawned && WorldVisible) CameraJumper.TryJump(new GlobalTargetInfo(this)); });
        }
        internal static bool ValidateHeldCrew(List<Pawn> group, ThingOwner owner, out string reason) {
            reason = null;
            if (owner == null || group == null || group.Count < 1 || group.Count > 4 || group.Distinct().Count() != group.Count)
                reason = "Launch requires one to four passengers aboard the landed Pelican.";
            else if (group.Any(p => p == null || p.Destroyed || p.Dead || p.Spawned || !owner.Contains(p) || p.Faction != Faction.OfPlayer || p.IsPrisoner || p.HostFaction != null))
                reason = "Every passenger must be living, free and aboard this Pelican.";
            else if (!group.Any(p => !p.Downed && !p.InMentalState)) reason = "At least one conscious passenger is required.";
            return reason == null;
        }
        internal bool TryTakeHeldCrew(List<Pawn> group, ThingOwner previous, out string reason) {
            reason = null;
            if (HasTransitCargo) { reason = "This flight already owns a passenger payload."; return false; }
            var payload = new ActiveTransporterInfo(this);
            try {
                foreach (Pawn pawn in group)
                    if (!previous.TryTransferToContainer(pawn, payload.innerContainer, false)) throw new InvalidOperationException("Native transfer refused " + pawn.LabelShort + ".");
                AddTransporter(payload, true);
                return true;
            } catch (Exception error) {
                if (payload.innerContainer.Count > 0 && !Payloads.Contains(payload)) AddTransporter(payload, false);
                foreach (Pawn pawn in group.Where(p => payload.innerContainer.Contains(p)).ToArray()) {
                    try {
                        if (payload.innerContainer.TryTransferToContainer(pawn, previous, false) && Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn);
                    } catch (Exception rollbackError) { Log.Warning("[PelicanConcept] Original holder retained for retry: " + rollbackError.Message); }
                }
                reason = "Pelican takeoff failed: " + error.Message;
                foreach (Pawn pawn in payload.innerContainer.OfType<Pawn>())
                    if (!Find.WorldPawns.Contains(pawn)) Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Decide);
                if (HasTransitCargo) HoldRecovery(reason + " Original passengers remain with recognized owners for recovery.");
                return false;
            }
        }
        public bool TryRestorePhysicalCargo(ThingOwner landedOwner, out string reason) {
            reason = null;
            Thing_ConceptPelican retained = IncompletePhysicalAircraft;
            if (landedOwner == null || phase != ExpeditionPhase.RecoveryHold || retained?.BoardingOpen != true
                || retained.PassengerOwner != landedOwner) {
                reason = "Passenger recovery requires the grounded Pelican. No passenger was moved.";
                return false;
            }
            foreach (ActiveTransporterInfo payload in Payloads)
                foreach (Pawn pawn in payload.innerContainer.OfType<Pawn>().ToArray())
                    if (payload.innerContainer.TryTransferToContainer(pawn, landedOwner, false) && Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn);
            if (HasTransitCargo) { reason = "Some passengers are still in flight; recovery is incomplete."; return false; }
            if (!ConceptContracts.ArrivalGranted) {
                ConceptContracts.CancelOutbound(); ConceptContracts.ClearPhysicalShips(); phase = ExpeditionPhase.Complete; completedAt = Now;
            } else { phase = ExpeditionPhase.OnExpedition; returning = false; }
            return true;
        }
    }

    public static partial class ExpeditionService
    {
        public static bool TryCreatePhysicalOutbound(Pawn caller, List<Pawn> crew, Map source, ThingOwner landedOwner,
            out ExpeditionFlight flight, out string reason) {
            flight = null; reason = null;
            if (Current != null && !Current.IsTerminal) { reason = "An expedition is already active."; return false; }
            if (!ExpeditionFlight.ValidateHeldCrew(crew, landedOwner, out reason)) return false;
            if (!ConceptContracts.CommitPhysicalOutbound(caller, crew, source, out reason)) return false;
            try {
                flight = (ExpeditionFlight)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("SD_ConceptExpedition"));
                flight.InitializePhysical(caller, crew, source); Find.WorldObjects.Add(flight);
                if (flight.TryTakeHeldCrew(crew, landedOwner, out reason)) return true;
                if (!flight.HasTransitCargo) { flight.Destroy(); flight = null; ConceptContracts.CancelOutbound(); ConceptContracts.ClearPhysicalShips(); }
                return false;
            } catch (Exception error) {
                reason = "Physical expedition preparation failed: " + error.Message;
                if (flight == null || !flight.HasTransitCargo) {
                    if (flight?.Spawned == true) flight.Destroy(); flight = null;
                    ConceptContracts.CancelOutbound(); ConceptContracts.ClearPhysicalShips();
                } else flight.HoldRecovery(reason + " Passengers remain aboard.");
                return false;
            }
        }
    }

    // Expanded GUI icons do not call WorldObject.Draw. The native shared
    // terrain/selection admission gate hides only this owned local-phase icon.
    [HarmonyPatch(typeof(WorldObjectSelectionUtility), nameof(WorldObjectSelectionUtility.HiddenBehindTerrainNow))]
    public static class PhysicalFlightExpandedVisibilityPatch
    {
        public static bool Prefix(WorldObject o, ref bool __result) {
            if (!(o is ExpeditionFlight flight) || flight.WorldVisible) return true;
            __result = true; return false;
        }
    }
}
