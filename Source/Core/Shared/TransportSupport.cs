using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Optional transport addon bridge. No paid slot, new entitlement owner or
    // reference from the core assembly into an optional addon is introduced.
    public static class TransportSupport
    {
        public static Func<Pawn, ContractRecord, string> UnavailableReason;
        public static Func<Map, IntVec3, string> LandingFailure;
        public static Func<CallRecord, string> BeginDelivery;
        public static Func<CallRecord, bool> DeliveryFinished;
        public static Func<CallRecord, SDStratagemPresentation> PickupPresentation;
        public static Func<Pawn, IEnumerable<Gizmo>> PawnCommands;
        public static Func<Map, bool> FleetTransferPending;
        public static Action<Map, int, int> FleetExtension;

        public static bool Available(Pawn pawn, ContractRecord contract, bool ownPreparation, out string reason)
        {
            reason = null;
            if (!SDService.Capable(pawn) || contract == null)
                reason = "The Pelican requester is unavailable.";
            else if (contract.fleetOrderId != 0 || contract.Legendary) reason = FleetAssault.Busy;
            else if (contract.reservation && !ownPreparation) reason = "This operator is already preparing a call.";
            else if (UnavailableReason == null || BeginDelivery == null || DeliveryFinished == null)
                reason = "Physical Pelican support requires the expedition addon.";
            else try { reason = UnavailableReason(pawn, contract); }
                catch (Exception e) { reason = "Pelican availability could not be validated: " + e.Message; }
            return reason == null;
        }
        public static bool ValidateLanding(Map map, IntVec3 cell, out string reason)
        {
            reason = null;
            if (LandingFailure == null) reason = "Physical Pelican landing support is unavailable.";
            else try { reason = LandingFailure(map, cell); }
                catch (Exception e) { reason = "Pelican landing could not be validated: " + e.Message; }
            return reason == null;
        }
        public static void Begin(CallRecord call)
        {
            string reason;
            try { reason = BeginDelivery == null ? "Physical Pelican support is unavailable." : BeginDelivery(call); }
            catch (Exception e) { reason = "Pelican dispatch failed: " + e.Message; }
            if (reason == null) return;
            call.phase = CallPhase.Cancelled; call.result = reason;
            SDService.Reject(reason);
        }
        public static bool Complete(CallRecord call)
        {
            try { return DeliveryFinished == null || DeliveryFinished(call); }
            catch (Exception e)
            {
                call.phase = CallPhase.Cancelled; call.result = "Pelican delivery recovery needed: " + e.Message;
                SDService.Reject(call.result); return false;
            }
        }
    }
}
