using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    // Preserve the native settlement/site entry path. The one substituted
    // arrival worker stops only the final pawn insertion; the original native
    // flight remains the physical owner until our personnel pods release it.
    public static class DestinationAdmission
    {
        static readonly PawnsArrivalModeDef HoldMode = new PawnsArrivalModeDef {
            defName = "SDPC_RetainUntilPersonnelDrop", workerClass = typeof(PawnsArrivalModeWorker_ConceptHold)
        };

        public static bool CanLaunch(MapParent parent, IEnumerable<Pawn> crew, out string reason)
        {
            reason = null;
            if (!ValidParent(parent, out reason)) return false;
            // Before boarding there is deliberately no borrowed/fake owner.
            // These are the native CanAttack/CanVisit preconditions, followed
            // by the real StillValid check against actual payloads on arrival.
            if (crew == null || !crew.Any(p => p != null && !p.Dead && !p.Downed && p.IsColonist))
            { reason = "Landing requires at least one colonist who is not downed."; return false; }
            if (EnterCooldownCompUtility.EnterCooldownBlocksEntering(parent))
            { reason = "The destination's entry cooldown has not elapsed."; return false; }
            if (parent is Settlement settlement && !parent.HasMap && !settlement.Attackable)
            { reason = "This settlement cannot be attacked."; return false; }
            if (!parent.HasMap && !(parent is Settlement) && !(parent is Site))
            { reason = "This destination cannot be entered by Pelican."; return false; }
            return true;
        }

        public static bool CanAdmit(ExpeditionFlight flight, out string reason)
        {
            reason = null;
            MapParent parent = flight?.PendingDropParent;
            if (!ValidParent(parent, out reason)) return false;
            List<ActiveTransporterInfo> payloads = flight.Payloads;
            if (payloads.Count == 0 || !flight.Passengers.Any())
            { reason = "The flight has no passengers aboard."; return false; }
            if (flight.IsReturning || !flight.UseNativeDestinationEntry || flight.NativeDestinationEntryComplete)
            {
                if (!TransportersArrivalAction_LandInSpecificCell.CanLandInSpecificCell(payloads, parent))
                { reason = "Landing at this destination is unavailable or on cooldown."; return false; }
                return true;
            }
            TransportersArrivalAction action = NativeAction(parent);
            if (action == null)
            {
                if (parent.HasMap && TransportersArrivalAction_LandInSpecificCell.CanLandInSpecificCell(payloads, parent)) return true;
                reason = "This destination cannot be entered by Pelican."; return false;
            }
            FloatMenuAcceptanceReport report = action.StillValid(payloads, parent.Tile);
            if (report.Accepted) return true;
            reason = report.FailMessage ?? report.FailReason ?? "This destination does not allow landing.";
            return false;
        }

        public static bool TryAdmit(ExpeditionFlight flight, out Map map, out string reason)
        {
            map = null;
            if (!CanAdmit(flight, out reason)) return false;
            MapParent parent = flight.PendingDropParent;
            try
            {
                if (!flight.IsReturning && flight.UseNativeDestinationEntry && !flight.NativeDestinationEntryComplete)
                {
                    TransportersArrivalAction action = NativeAction(parent);
                    if (action != null)
                    {
                        Pawn[] held = flight.Passengers.ToArray();
                        // Native Arrived owns PreferredMapSize, map generator,
                        // SitePart/PostMapGenerate, relation changes and letters.
                        // This mode cannot spawn a vanilla pod or take a pawn.
                        action.Arrived(flight.Payloads, parent.Tile);
                        if (held.Any(p => p.Spawned || !flight.Passengers.Contains(p)))
                            throw new InvalidOperationException("Native entry unexpectedly changed original passenger custody.");
                    }
                }
                map = parent.Map;
                if (map == null || !Find.Maps.Contains(map) || map.Parent != parent)
                { reason = "The destination map could not be opened; passengers remain aboard."; return false; }
                if (!flight.IsReturning) flight.CompleteDestinationEntry(map);
                return true;
            }
            catch (Exception error)
            {
                reason = "Destination entry failed; passengers remain aboard: " + error.Message;
                return false;
            }
        }

        static bool ValidParent(MapParent parent, out string reason)
        {
            reason = null;
            if (parent == null || parent.Destroyed || !parent.Spawned || !parent.Tile.Valid)
            { reason = "The destination is no longer available."; return false; }
            if (parent.Tile.Layer != Find.WorldGrid.Surface)
            { reason = "This expedition currently supports ordinary surface destinations only."; return false; }
            return true;
        }

        static TransportersArrivalAction NativeAction(MapParent parent)
        {
            if (parent is Site site) return new TransportersArrivalAction_VisitSite(site, HoldMode);
            if (parent is Settlement settlement && settlement.Attackable)
                return new TransportersArrivalAction_AttackSettlement(settlement, HoldMode);
            return null;
        }

        public static bool Pins(MapParent parent)
            => parent != null && Find.WorldObjects.AllWorldObjects.OfType<ExpeditionFlight>().Any(f => f.PinsMap(parent));
    }

    public sealed class PawnsArrivalModeWorker_ConceptHold : PawnsArrivalModeWorker
    {
        public override void TravellingTransportersArrived(List<ActiveTransporterInfo> transporters, Map map)
        {
            if (map == null || transporters == null) throw new InvalidOperationException("Native entry produced no map or custody.");
            // Intentionally keep all actual pawns in the recognized flight.
        }
        public override void Arrive(List<Pawn> pawns, IncidentParms parms)
            => throw new InvalidOperationException("The concept hold mode is not an incident arrival mode.");
        public override bool TryResolveRaidSpawnCenter(IncidentParms parms) => false;
    }

    [HarmonyPatch(typeof(MapParent), nameof(MapParent.CheckRemoveMapNow))]
    public static class ConceptPendingDropMapPin
    {
        // Exact parent and actual held cargo only. Do not postpone unrelated
        // map cleanup, quest deadlines, or explicit world-object destruction.
        public static bool Prefix(MapParent __instance) => !DestinationAdmission.Pins(__instance);
    }
}
