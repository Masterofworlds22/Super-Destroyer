using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    [StaticConstructorOnStartup]
    public static class PhysicalTransportBridge
    {
        static PhysicalTransportBridge()
        {
            TransportSupport.UnavailableReason = ConceptPelicanService.UnavailableReason;
            TransportSupport.LandingFailure = ConceptPelicanService.LandingFailure;
            TransportSupport.BeginDelivery = ConceptPelicanService.BeginDelivery;
            TransportSupport.DeliveryFinished = ConceptPelicanService.DeliveryFinished;
            TransportSupport.PickupPresentation = PickupPresentation;
            TransportSupport.PawnCommands = Commands;
            TransportSupport.FleetTransferPending = map =>
            {
                var flight = ExpeditionFlight.Current;
                return flight != null && !flight.IsTerminal && flight.DestinationMap == map &&
                    (flight.Phase != ExpeditionPhase.OnExpedition || !ConceptContracts.ArrivalGranted || flight.ReturnPickupReserved);
            };
            TransportSupport.FleetExtension = (map, order, ticks) =>
            {
                var s = ConceptContracts.State;
                if (s?.destination != map || !s.missionOpen || !s.arrivalGranted || s.returning) return;
                bool Borrowed(int id) => SDService.Registry.GetContract(id)?.fleetOrderId == order;
                if (Borrowed(s.mainId) || s.escortIds.Any(Borrowed)) s.supportDeadline += ticks;
            };
        }
        // The beacon precedes the physical aircraft. Use its saved leg clocks
        // so a reload or retarget keeps the icon in step with the descent.
        static SDStratagemPresentation PickupPresentation(CallRecord call)
        {
            int approach = Thing_ConceptPelican.ApproachTicks, landing = Thing_ConceptPelican.LandingTicks;
            int touchdown = call.startTick + approach + landing;
            int start = call.landedTick;
            if (call.phase == CallPhase.Effect)
            {
                var plane = ConceptPelicanService.Current;
                if (plane == null || plane.CallId != call.id || plane.Phase == ConceptPelicanPhase.RecoveryHold)
                    return new SDStratagemPresentation(SDStratagemPhase.Unavailable, 0, 0, 0, call.id);
                if (plane.Phase == ConceptPelicanPhase.Opening)
                {
                    int left = plane.PhaseStartedAt + Thing_ConceptPelican.OpeningTicks - SDService.Tick;
                    return new SDStratagemPresentation(SDStratagemPhase.Ongoing, 1, left, Thing_ConceptPelican.OpeningTicks, call.id);
                }
                if (plane.Phase != ConceptPelicanPhase.Approach && plane.Phase != ConceptPelicanPhase.Landing)
                    return new SDStratagemPresentation(SDStratagemPhase.Ready, 1, 0, 0, call.id);
                int departure = plane.PhaseStartedAt - (plane.Phase == ConceptPelicanPhase.Landing ? approach : 0);
                touchdown = departure + approach + landing;
                if (departure > call.startTick + 1) start = departure;
            }
            int duration = System.Math.Max(1, touchdown - start);
            int remaining = System.Math.Max(0, touchdown - SDService.Tick);
            return new SDStratagemPresentation(SDStratagemPhase.Inbound, 1f - remaining / (float)duration, remaining, duration, call.id);
        }

        static IEnumerable<Gizmo> Commands(Pawn pawn)
        {
            if (pawn?.Spawned != true || pawn.Faction != Faction.OfPlayer) yield break;
            var registry = SDService.Registry;
            ContractRecord contract = registry?.Active(pawn);
            ExpeditionFlight flight = ExpeditionFlight.Current;
            if (flight?.Phase == ExpeditionPhase.OnExpedition && flight.Crew.Contains(pawn))
                contract = registry?.GetContract(flight.ContractId);
            if (contract == null) yield break;
            ContractRecord captured = contract;
            const StratagemKind kind = StratagemKind.Pelican;
            var command = PelicanPresentation.Command("Call Pelican",
                "Call a Pelican to a clear nine-by-three landing zone. Seats the caller and up to three companions. Uses no loadout slot.",
                SDCommands.Icon(kind), () => SDCommands.BeginTarget(pawn, captured, kind));
            command.whiteIcon = SDCommands.WhiteIcon(kind);
            command.status = () =>
            {
                var status = SDCommands.SupportStatusFor(pawn, captured, kind);
                if (status.presentation.Phase == SDStratagemPhase.Unavailable)
                {
                    status.ready = false;
                    status.badge = status.presentation.CallId >= 0 ? "HOLD" : "BLOCKED";
                }
                return status;
            };
            if (!SDSequencer.CanQueue(pawn, captured, kind, out string reason)) command.Disable(reason);
            else if (pawn.Position.Roofed(pawn.Map)) command.Disable("Move the operator outside before throwing a signal ball.");
            yield return command;
        }
    }
}
