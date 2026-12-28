using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Integers preserve destroyed identities without unresolved Scribe references.
    // The parent call owns this journal independently of its physical payload lifetime.
    public sealed class FlagDesecrationRecord : IExposable
    {
        public int podId, callerId, offenseTick, contractId, orbitSlot = -1;
        public Pawn caller;
        public Map impactMap;
        public IntVec3 callerCell = IntVec3.Invalid;
        public List<int> originalFlagIds = new List<int>(), holderIds = new List<int>();
        public int retaliationCallId = -1;
        public string result = "pending";
        public void ExposeData()
        {
            Scribe_Values.Look(ref podId, "podId"); Scribe_Values.Look(ref callerId, "callerId");
            Scribe_Values.Look(ref offenseTick, "offenseTick");
            Scribe_Values.Look(ref contractId, "contractId"); Scribe_Values.Look(ref orbitSlot, "orbitSlot", -1);
            Scribe_References.Look(ref caller, "caller"); Scribe_References.Look(ref impactMap, "impactMap");
            Scribe_Values.Look(ref callerCell, "callerCell", IntVec3.Invalid);
            Scribe_Collections.Look(ref originalFlagIds, "originalFlagIds", LookMode.Value);
            Scribe_Collections.Look(ref holderIds, "holderIds", LookMode.Value);
            Scribe_Values.Look(ref retaliationCallId, "retaliationCallId", -1);
            Scribe_Values.Look(ref result, "result", "pending");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                originalFlagIds = originalFlagIds ?? new List<int>();
                holderIds = holderIds ?? new List<int>();
            }
        }
    }

    public static class OneTrueFlagSupport
    {
        public const string ItemDefName = "SEAFHD2_Melee_CQC_1_Def";
        public const string PlantedDefName = "SEAFHD2_PlantedOneTrueFlag";
        internal static bool IsFlag(Thing thing) => thing?.def?.defName == ItemDefName || thing?.def?.defName == PlantedDefName;
        public static bool IsRetaliation(CallRecord call) => call != null && call.kind == StratagemKind.Precision
            && (call.flagRetaliation || call.result == "flag_desecration_retaliation");

        // Older completed .22 calls lost their result token. Restore only their
        // presentation marker from the persistent original loss journal; never
        // issue another strike or replay audio while loading.
        public static void RestoreRetaliationMarkers(GameComponent_SD registry)
        {
            if (registry?.calls == null) return;
            foreach (CallRecord parent in registry.calls) RestoreRetaliationMarker(registry, parent.flagDesecration);
            foreach (Map map in Find.Maps)
                foreach (Thing pod in SentrySupport.PersonnelOn(map))
                    if (pod is IPersonnelHellpod personnel) RestoreRetaliationMarker(registry, personnel.FlagJournal);
        }
        static void RestoreRetaliationMarker(GameComponent_SD registry, FlagDesecrationRecord journal)
        {
            if (journal?.result != "issued" || journal.retaliationCallId < 0 || journal.originalFlagIds == null
                || journal.originalFlagIds.Count == 0) return;
            CallRecord child = registry.GetCall(journal.retaliationCallId);
            if (child?.kind == StratagemKind.Precision && child.contractId == journal.contractId && child.map == journal.impactMap)
                child.flagRetaliation = true;
        }
        static MethodInfo destroyFromImpact;
        static bool lookedUp;
        public static bool ProtectionAvailable
        {
            get
            {
                if (!EquipmentCatalogue.LiteActive) return false;
                if (!lookedUp)
                {
                    lookedUp = true;
                    Type type = AccessTools.TypeByName("SEAFHD2.CE.OneTrueFlagProtection");
                    MethodInfo method = type?.GetMethod("TryDestroyFromHellpodImpact", BindingFlags.Public | BindingFlags.Static,
                        null, new[] { typeof(Thing), typeof(Map), typeof(IntVec3) }, null);
                    if (method?.ReturnType == typeof(bool) && type.Assembly.GetName().Name == "SEAFHD2.CE") destroyFromImpact = method;
                }
                return destroyFromImpact != null;
            }
        }
        public sealed class ImpactContext
        {
            internal Pawn caller;
            internal int callerId, offenseTick, contractId, orbitSlot;
            internal Map map;
            internal IntVec3 cell;
            internal string skipped;
        }
        // Capture before any occupant takes damage: the caller may be under the pod.
        internal static ImpactContext CaptureImpact(CallRecord call, Map map)
        {
            Pawn caller = call?.owner;
            bool present = caller != null && !caller.Dead && !caller.Destroyed && caller.Spawned && caller.Map == map
                && caller.Position.InBounds(map);
            return new ImpactContext { caller = caller, callerId = caller?.thingIDNumber ?? -1, offenseTick = SDService.Tick,
                contractId = call?.contractId ?? 0, orbitSlot = call?.orbitSlot ?? -1,
                map = map, cell = present ? caller.Position : IntVec3.Invalid,
                skipped = present ? null : "skipped_original_caller_absent_at_impact" };
        }
        // Personnel are still held by the real flight when impact happens.
        // Their landing cell, rather than an invalid unspawned Pawn.Position,
        // is the explicitly agreed punishment target.
        public static ImpactContext CapturePersonnelImpact(Pawn passenger, Map map, IntVec3 landingCell, int contractId)
        {
            ContractRecord source = SDService.Registry?.GetContract(contractId);
            bool present = passenger != null && !passenger.Dead && !passenger.Destroyed && map != null
                && landingCell.InBounds(map) && (!passenger.Spawned || passenger.Map == map);
            return new ImpactContext { caller = passenger, callerId = passenger?.thingIDNumber ?? -1, offenseTick = SDService.Tick,
                contractId = contractId, orbitSlot = source?.orbitSlot ?? 0,
                map = map, cell = present ? landingCell : IntVec3.Invalid,
                skipped = !present ? "skipped_original_passenger_unavailable_at_impact"
                    : source == null ? "skipped_source_destroyer_unavailable" : null };
        }
        static CallRecord Eagle500Call(SDEagle500Bomb bomb, Map map)
        {
            CallRecord call = bomb?.Visual == null ? null : SDService.Registry?.GetCall(bomb.Visual.callId);
            return call?.kind == StratagemKind.Bomb500 && bomb.scheduled && call.contractId == bomb.contractId && call.map == map
                && call.bomb500?.projectileId == bomb.thingIDNumber
                ? call : null;
        }
        // The actual call owner is captured before contact can kill that pawn.
        // An unrelated projectile/launcher cannot borrow another call's journal.
        internal static ImpactContext CaptureEagle500Impact(SDEagle500Bomb bomb, Map map)
        {
            CallRecord call = Eagle500Call(bomb, map);
            return call == null ? null : CaptureImpact(call, map);
        }
        internal static bool TryCrushEagle500Flag(Thing target, SDEagle500Bomb bomb, Map map, IntVec3 cell, ImpactContext impact)
        {
            CallRecord call = Eagle500Call(bomb, map);
            if (call == null || bomb == null || !bomb.Spawned || bomb.Map != map || !bomb.contactCommitted
                || !bomb.contactCrushCommitted || bomb.contactPosition.ToIntVec3() != cell
                || impact == null || impact.contractId != call.contractId || impact.caller != call.owner) return false;
            FlagDesecrationRecord record = call.flagDesecration;
            // Keep the existing serialized podId key: for this physical-impact
            // source it holds the exact bomb identity, not a fabricated Hellpod.
            bool destroyed = TryCrushTarget(target, bomb, map, cell, impact, ref record);
            call.flagDesecration = record;
            return destroyed;
        }
        internal static bool TryCrushFlag(Thing target, Thing_SDSentryDelivery pod, CallRecord call, Map map, ImpactContext impact)
        {
            if (target == null || pod == null || call == null || !SentrySupport.Footprint(pod.anchor).Contains(target.Position)) return false;
            FlagDesecrationRecord record = call.flagDesecration;
            bool destroyed = TryCrushTarget(target, pod, map, target.Position, impact, ref record);
            call.flagDesecration = record;
            return destroyed;
        }
        public static bool TryCrushPersonnelFlag(Thing target, Thing pod, Map map, IntVec3 landingCell,
            ImpactContext impact, ref FlagDesecrationRecord journal)
        {
            if (pod?.GetType().FullName != "SuperDestroyer.PelicanConcept.Thing_SDPersonnelHellpod"
                || !pod.Spawned || pod.Map != map || pod.Position != landingCell) return false;
            return TryCrushTarget(target, pod, map, landingCell, impact, ref journal);
        }
        static bool TryCrushTarget(Thing target, Thing pod, Map map, IntVec3 cell, ImpactContext impact, ref FlagDesecrationRecord record)
        {
            if (target == null || target.Destroyed || !target.Spawned || target.Map != map || target.Position != cell
                || pod == null || !pod.Spawned || pod.Map != map || impact == null || impact.map != map
                || (record != null && record.podId != pod.thingIDNumber)
                || (target.def.defName != ItemDefName && target.def.defName != PlantedDefName)) return false;
            try
            {
                if (!ProtectionAvailable) return false;
                Thing original = target;
                bool planted = target.def.defName == PlantedDefName;
                if (planted)
                {
                    if (target.GetType().FullName != "SEAFHD2.CE.Building_FullPlantedFlag") return false;
                    original = target.GetType().GetProperty("Original", BindingFlags.Public | BindingFlags.Instance)?.GetValue(target, null) as Thing;
                    // Empty disposable holders are not a lost Flag and earn no punishment.
                    if (original == null || original.Destroyed || original.def.defName != ItemDefName) return false;
                }
                int originalId = original.thingIDNumber, holderId = planted ? target.thingIDNumber : -1;
                bool destroyed = (bool)destroyFromImpact.Invoke(null, new object[] { target, map, target.Position });
                if (!destroyed || !target.Destroyed || !original.Destroyed) return false;
                if (record == null)
                {
                    record = new FlagDesecrationRecord { podId = pod.thingIDNumber, callerId = impact.callerId, caller = impact.caller,
                        impactMap = impact.map, callerCell = impact.cell, offenseTick = impact.offenseTick,
                        contractId = impact.contractId, orbitSlot = impact.orbitSlot,
                        result = impact.skipped ?? "pending" };
                }
                if (!record.originalFlagIds.Contains(originalId)) record.originalFlagIds.Add(originalId);
                if (holderId >= 0 && !record.holderIds.Contains(holderId)) record.holderIds.Add(holderId);
                return true;
            }
            catch (Exception error)
            {
                // An optional incompatible API must not abort all ordinary impact damage.
                Log.Warning("[SuperDestroyer] Flag physical-impact exception failed; ordinary impact continues: " + error.GetBaseException().Message);
                return false;
            }
        }
        public static void FlushRetaliations(GameComponent_SD registry)
        {
            if (registry == null) return;
            foreach (CallRecord parent in registry.calls.Where(c => c.flagDesecration?.result == "pending").ToArray())
            {
                FlagDesecrationRecord record = parent.flagDesecration;
                IssueRetaliation(registry, record, parent.contractId, parent.orbitSlot, parent.heading);
            }
        }
        // Called only by real personnel Thing ticks, outside the registry's
        // active-call enumeration. The pod deep-saves the same small journal.
        public static void FlushPersonnelRetaliation(GameComponent_SD registry, FlagDesecrationRecord journal)
        {
            if (registry != null && journal?.result == "pending")
                IssueRetaliation(registry, journal, journal.contractId, journal.orbitSlot, Vector3.forward);
        }
        static void IssueRetaliation(GameComponent_SD registry, FlagDesecrationRecord record, int contractId, int orbitSlot, Vector3 heading)
        {
                // An issued journal is never retried even if its finished child was pruned.
                if (record.retaliationCallId >= 0) { record.result = "issued"; return; }
                if (record.originalFlagIds == null || record.originalFlagIds.Count == 0)
                { record.result = "skipped_no_flag_loss"; return; }
                if (record.impactMap == null || !Find.Maps.Contains(record.impactMap) || !record.callerCell.InBounds(record.impactMap))
                { record.result = "skipped_impact_map_removed"; return; }
                int id = registry.nextCallId++;
                var strike = new CallRecord { id = id, contractId = contractId, owner = record.caller,
                    map = record.impactMap, kind = StratagemKind.Precision, requested = record.callerCell, beacon = record.callerCell,
                    position = record.callerCell.ToVector3Shifted(), lastPosition = record.callerCell.ToVector3Shifted(),
                    heading = heading, phase = CallPhase.Beacon, committedTick = record.offenseTick, landedTick = record.offenseTick,
                    startTick = record.offenseTick + StratagemDef.For(StratagemKind.Precision).callInTicks,
                    orbitSlot = orbitSlot, seed = Rand.Int, flagRetaliation = true, result = "flag_desecration_retaliation" };
                // No callback or yield between appending the actual call and committing its ID.
                registry.calls.Add(strike);
                record.retaliationCallId = id; record.result = "issued";
                Messages.Message("Desecration of the One True Flag detected. Orbital Precision Strike authorized against "
                    + (record.caller?.LabelShort ?? "the offending Hellpod caller") + ".", MessageTypeDefOf.NegativeEvent, false);
        }
    }

    // LITE's holder prepends a newline even when the native base string is empty.
    // Normalize only that exact optional method's boundary, never other inspect
    // strings, interior content, damage fences or dependency source files.
    [HarmonyPatch]
    internal static class OneTrueFlagInspectBoundary
    {
        static MethodInfo InspectMethod()
        {
            Type type = AccessTools.TypeByName("SEAFHD2.CE.Building_FullPlantedFlag");
            if (type?.Assembly.GetName().Name != "SEAFHD2.CE") return null;
            MethodInfo method = AccessTools.DeclaredMethod(type, nameof(Thing.GetInspectString), Type.EmptyTypes);
            return method?.ReturnType == typeof(string) && method.IsPublic && !method.IsStatic ? method : null;
        }
        static bool Prepare() => InspectMethod() != null;
        static MethodBase TargetMethod() => InspectMethod();
        static void Postfix(Thing __instance, ref string __result)
        {
            if (__instance?.def?.defName == OneTrueFlagSupport.PlantedDefName
                && __instance.GetType().FullName == "SEAFHD2.CE.Building_FullPlantedFlag"
                && __instance.GetType().Assembly.GetName().Name == "SEAFHD2.CE")
                __result = __result?.Trim('\r', '\n');
        }
    }
}
