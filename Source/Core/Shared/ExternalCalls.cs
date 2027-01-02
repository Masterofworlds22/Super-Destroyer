using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    internal static class ExternalCalls
    {
        // The contract survives its calls. Stock, queued orders and live calls all
        // share the identity of the purchased slot, including during expeditions.
        internal static void Bind(ContractRecord c, bool loading = false)
        {
            if (c.loadout == null) return;
            foreach (var k in c.loadout)
            {
                string key = loading ? StratagemRegistryV1.LegacyKey(k) : StratagemRegistryV1.Key(k);
                if (key == null) continue;
                c.externalOwners ??= new Dictionary<int, string>();
                c.externalOwners.TryAdd((int)k, key);
            }
        }

        internal static bool Bound(ContractRecord c, StratagemKind kind)
        {
            if (c == null) return false;
            string expected = c.externalOwners != null && c.externalOwners.TryGetValue((int)kind, out var key)
                ? key : StratagemRegistryV1.LegacyKey(kind);
            return expected != null && expected == StratagemRegistryV1.Key(kind) &&
                (StratagemRegistryV1.HasProvider(kind) || SDService.NewPurchaseAllowed(kind));
        }

        internal static string Missing(ContractRecord c, StratagemKind kind)
        {
            string key = null;
            c?.externalOwners?.TryGetValue((int)kind, out key);
            return $"Stratagem {(int)kind} unavailable. Expected {key ?? "the original companion"}, found {StratagemRegistryV1.Key(kind) ?? "no unique registration"}. Restore the correct companion and reload.";
        }

        internal static void Restore(GameComponent_SD registry)
        {
            foreach (var c in registry.contracts)
            {
                // Only the four permanent vehicle slots can be recovered from a bare ID.
                Bind(c, loading: true);
                foreach (var k in c.loadout)
                    if (StratagemRegistryV1.External(k) && !Bound(c, k))
                        Log.Warning($"[SuperDestroyer] Contract {c.id}: " + Missing(c, k));
                if (c.reservation && !Valid(c, c.preparedKind)) registry.ReleaseReservation(c, c.ReservationOwner);
            }
            SDSequencer.RemoveUnavailable(registry);
            foreach (var call in registry.calls)
                if (call.phase is not (CallPhase.Cancelled or CallPhase.Complete) && StratagemRegistryV1.External(call.kind)
                    && !Valid(registry.GetContract(call.contractId), call.kind))
                    Cancel(call, "external_registration_unavailable");
        }

        internal static bool Valid(ContractRecord c, StratagemKind kind)
            => !StratagemRegistryV1.External(kind) || (c?.loadout?.Contains(kind) == true && Bound(c, kind));

        // Provider durations are data, not authored constants. Do not allow
        // an extreme delay to wrap into the past, even late in a campaign.
        internal static int Deadline(int now, int ticks) => (int)Math.Min(int.MaxValue, (long)now + ticks);

        internal static bool Spent(ContractRecord c, StratagemKind kind)
            => StratagemRegistryV1.Provider(kind)?.oncePerHire == true && c.sentryReadyTicks.ContainsKey(kind);

        internal static string Unavailable(Pawn pawn, ContractRecord c, StratagemKind kind)
        {
            try { return StratagemRegistryV1.Provider(kind)?.Unavailable(pawn, c); }
            catch (Exception e) { return Failure(kind, "availability", e); }
        }

        internal static bool Allowed(Pawn pawn, ContractRecord c, StratagemKind kind, out string reason)
        {
            if (!Bound(c, kind)) reason = Missing(c, kind);
            else if (Spent(c, kind)) reason = SDCommands.ShortLabel(kind) + " has already been used for this hire.";
            else reason = Unavailable(pawn, c, kind);
            return reason == null;
        }

        internal static string InvalidTarget(StratagemKind kind, Map map, IntVec3 cell, Vector3 heading, int id)
        {
            try { return StratagemRegistryV1.Provider(kind)?.InvalidTarget(map, cell, heading, id); }
            catch (Exception e) { return Failure(kind, "target", e); }
        }

        internal static List<IntVec3> Footprint(StratagemKind kind, Map map, IntVec3 cell, Vector3 heading)
        {
            try
            {
                var cells = StratagemRegistryV1.Provider(kind).Footprint(map, cell, heading)
                    ?? GenRadial.RadialCellsAround(cell, StratagemDef.For(kind).footprintRadius, true);
                return cells.ToList();
            }
            catch (Exception e) { Failure(kind, "footprint", e); return new List<IntVec3>(); }
        }

        internal static bool CanLand(ContractRecord c, CallRecord call, IntVec3 actual)
        {
            if (!Valid(c, call.kind)) return Cancel(call, "external_registration_unavailable");
            string error = InvalidTarget(call.kind, call.map, actual, call.heading, call.id);
            return error == null || Cancel(call, error);
        }

        internal static void Landed(CallRecord call)
        {
            try { StratagemRegistryV1.Provider(call.kind).OnBeacon(call); }
            catch (Exception e) { Cancel(call, Failure(call.kind, "beacon", e)); }
        }

        internal static void Tick(CallRecord call, int now)
        {
            var provider = StratagemRegistryV1.Provider(call.kind);
            try
            {
                if (call.phase == CallPhase.Beacon && now >= call.startTick)
                {
                    string invalid = InvalidTarget(call.kind, call.map, call.beacon, call.heading, call.id);
                    if (invalid != null) { Cancel(call, invalid); return; }
                    // The saved phase is the one-way gate, even for a mid-effect reload.
                    call.phase = CallPhase.Effect;
                    call.endTick = Deadline(call.startTick, StratagemDef.For(call.kind).effectTicks);
                    if (!provider.Deploy(call, out string error))
                    { Cancel(call, error ?? "external_deployment_rejected"); return; }
                    call.presentationFirstContactTick = call.presentationLastContactTick = now;
                }
                if (call.phase is CallPhase.Beacon or CallPhase.Effect) provider.Tick(call);
                if (call.phase == CallPhase.Effect && now >= call.endTick)
                {
                    call.presentationLastContactTick = now;
                    call.phase = CallPhase.Complete;
                    call.result ??= "external_effect_finished";
                }
            }
            catch (Exception e) { Cancel(call, Failure(call.kind, "delivery", e)); }
        }

        internal static void Draw(CallRecord call)
        {
            if (call.phase is not (CallPhase.Beacon or CallPhase.Effect)) return;
            try { StratagemRegistryV1.Provider(call.kind)?.Draw(call); }
            catch (Exception e) { Failure(call.kind, "draw", e); }
        }

        static bool Cancel(CallRecord call, string reason)
        {
            call.phase = CallPhase.Cancelled;
            call.result = reason;
            return false;
        }

        static string Failure(StratagemKind kind, string stage, Exception error)
        {
            string message = $"{StratagemRegistryV1.Key(kind)} (ID {(int)kind}) failed during {stage}.";
            Log.WarningOnce($"[SuperDestroyer] {message} {error}", message.GetHashCode());
            return message;
        }
    }
}
