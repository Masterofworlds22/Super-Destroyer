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
            var command = new Command_Action {
                defaultLabel = "Call Pelican",
                defaultDesc = "Call a Pelican to a clear nine-by-three landing zone. Seats the caller and up to three companions; uses no loadout slot.",
                icon = PelicanPresentation.Extraction,
                action = () => SDCommands.BeginTarget(pawn, captured, StratagemKind.Pelican)
            };
            if (!registry.AvailableForQueue(pawn, captured, StratagemKind.Pelican, out string reason)) command.Disable(reason);
            yield return command;
        }
    }
}
