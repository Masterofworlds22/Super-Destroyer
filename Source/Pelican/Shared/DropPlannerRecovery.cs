using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    // Uncommitted UI choices only. Passengers remain in native transport
    // containers until the existing validated ChooseDrop transaction runs.
    public sealed class ConceptDropDraft : IExposable
    {
        public int flightId = -1;
        public bool returning;
        public Map map;
        public IntVec3 center = IntVec3.Invalid;
        public List<IntVec3> cells = new List<IntVec3>();
        public List<int> pawnIds = new List<int>();
        public bool readyToConfirm;
        public bool Matches(ExpeditionFlight flight) => flight != null && flight.ID == flightId
            && flight.IsReturning == returning && flight.PendingDropMap == map;
        public void ExposeData()
        {
            Scribe_Values.Look(ref flightId, "flightId", -1);
            Scribe_Values.Look(ref returning, "returning");
            Scribe_References.Look(ref map, "map");
            Scribe_Values.Look(ref center, "center", IntVec3.Invalid);
            Scribe_Collections.Look(ref cells, "cells", LookMode.Value);
            Scribe_Collections.Look(ref pawnIds, "pawnIds", LookMode.Value);
            Scribe_Values.Look(ref readyToConfirm, "readyToConfirm");
            if (Scribe.mode == LoadSaveMode.PostLoadInit) { cells = cells ?? new List<IntVec3>(); pawnIds = pawnIds ?? new List<int>(); }
        }
    }

    // Native AlertsReadout discovers concrete Alert subclasses. Unlike an
    // aboard pawn's map gizmo, this remains reachable after closing the window,
    // changing maps, opening the menu, or loading a pending-insertion save.
    public sealed class Alert_ConceptInsertionPending : Alert
    {
        public Alert_ConceptInsertionPending()
        {
            defaultLabel = "Squad awaits Hellpod insertion";
            defaultPriority = AlertPriority.High;
        }
        public override AlertReport GetReport() => ConceptUI.CanResumeDrop(ExpeditionFlight.Current)
            && !ConceptUI.DropPlannerOpen(ExpeditionFlight.Current);
        public override TaggedString GetExplanation()
        {
            ExpeditionFlight flight = ExpeditionFlight.Current;
            string destination = flight?.PendingDropMap?.Parent?.LabelCap.ToString() ?? "destination";
            int aboard = flight?.Passengers.Count() ?? 0;
            return aboard + " passenger(s) remain aboard over " + destination
                + ". Click to return to that map and resume the saved drop plan. No Hellpods launch until you confirm the landing cells.";
        }
        protected override void OnClick() => ConceptUI.BeginDropTarget(ExpeditionFlight.Current);
    }
    public sealed class Alert_ConceptDestinationPending : Alert
    {
        public Alert_ConceptDestinationPending() { defaultLabel = "Docked squad awaits destination"; defaultPriority = AlertPriority.High; }
        public override AlertReport GetReport() => ExpeditionFlight.Current?.Phase == ExpeditionPhase.AwaitingDestination;
        public override TaggedString GetExplanation() => "The squad is aboard its destroyer. Click to choose a destination. Canceling keeps the squad aboard; returning to the pickup map is also available.";
        protected override void OnClick() => ConceptUI.BeginDestinationTarget(ExpeditionFlight.Current);
    }
    public sealed class Alert_ConceptReturnToPickup : Alert
    {
        public Alert_ConceptReturnToPickup() { defaultLabel = "Return aboard squad to pickup map"; defaultPriority = AlertPriority.Medium; }
        public override AlertReport GetReport() => ExpeditionFlight.Current?.CanRecoverToPickup == true;
        public override TaggedString GetExplanation() => "Click to return the passengers aboard to the pickup map. Paid support time is not renewed.";
        protected override void OnClick() {
            ExpeditionFlight flight = ExpeditionFlight.Current;
            if (flight != null && !flight.TryReturnToPickupMap(out string reason)) SDService.Reject(reason);
        }
    }
}
