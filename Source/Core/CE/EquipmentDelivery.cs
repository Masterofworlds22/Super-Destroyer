using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using CombatExtended;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace SuperDestroyer
{
    // Equipment uses the same saved flight, impact and lid owner as sentries.
    // This class owns physical cargo only; it never recreates cargo on loading.
    public static class EquipmentSupport
    {
        public static bool PairRackCapacityActive(Thing_SDSentryDelivery pod) => pod?.Spawned == true && !pod.Destroyed
            && pod.kind == StratagemKind.SupportEAT17 && pod.equipmentManifest?.kind == StratagemKind.SupportEAT17
            && pod.equipmentManifest.bundleRevision == 3 && pod.equipmentManifest.deliveryCount == 2
            && pod.equipmentCargoPrepared && !pod.equipmentCargoUnavailable && pod.equipmentPreparedCount == 2
            && pod.impactSucceeded && pod.equipmentRetractTick < 0
            && pod.EquipmentPayloads.Count() == 2
            && pod.EquipmentPayloads.All(item => item.def.defName == pod.equipmentManifest.weaponDefName);
        public static int RackItemCapacity(Map map, IntVec3 cell, int nativeCapacity)
        {
            if (nativeCapacity >= 2 || map == null || !cell.InBounds(map)) return nativeCapacity;
            foreach (Thing thing in map.thingGrid.ThingsListAtFast(cell))
                if (thing is Thing_SDSentryDelivery pod && pod.anchor == cell && PairRackCapacityActive(pod)) return 2;
            return nativeCapacity;
        }
        public static CellRect Footprint(IntVec3 anchor) => SentrySupport.Footprint(anchor);
        public static bool ValidateLanding(Map map, IntVec3 anchor, out string reason)
        {
            bool valid = SentrySupport.ValidateLanding(map, anchor, out reason);
            if (reason != null) reason = reason.Replace("sentry", "equipment").Replace("Sentry", "Equipment");
            return valid;
        }
        public static Thing_SDSentryDelivery DeliveryFor(CallRecord call) => SentrySupport.DeliveryFor(call);
        public static bool Terminal(CallRecord call) => call != null && (call.result == "equipment_deployed"
            || (call.result ?? "").StartsWith("equipment_failed:", StringComparison.Ordinal));

        public static void BeginDelivery(CallRecord call)
        {
            if (call == null || !EquipmentCatalogue.IsEquipment(call.kind) || Terminal(call)) return;
            if (DeliveryFor(call) != null) return;
            // A saved emission cursor represents a created pod, even if it was
            // subsequently destroyed. It is never permission to make a second.
            if (call.emissionCursor > 0) { FailCall(call.id, "delivery_entity_missing"); return; }
            if (call.map == null || call.startTick < 0 || call.equipment == null)
            { FailCall(call.id, "delivery_context_missing"); return; }
            Thing_SDSentryDelivery pod = (Thing_SDSentryDelivery)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_SentryDelivery"));
            pod.callId = call.id; pod.contractId = call.contractId; pod.impactTick = call.startTick;
            pod.kind = call.kind; pod.owner = call.owner; pod.anchor = call.beacon;
            pod.equipmentManifest = call.equipment.Clone();
            pod.queueStartTick = call.landedTick >= 0 ? call.landedTick : call.startTick - SentrySupport.DeliveryDelayTicks;
            pod.flightStartTick = call.startTick - SentrySupport.VisibleDescentTicks;
            pod.launchSource = Effects.CallSkySource(call, call.map);
            pod.InitializeFlightPath(); pod.lidEjectTick = call.startTick + SentrySupport.LidEjectionDelayTicks;
            GenSpawn.Spawn(pod, call.beacon, call.map);
            call.emissionCursor = 1; call.result = "equipment_delivering";
            // Initialize once after the pod has a real map owner. Missing or
            // changed definitions retain the paid manifest in this saved pod.
            PrepareCargo(pod);
            pod.EnsureLaunchSourceLatched();
            if (SDService.Tick >= pod.impactTick) pod.ImpactNow();
        }

        public static void TickDelivery(CallRecord call)
        {
            if (call == null || Terminal(call)) return;
            BeginDelivery(call);
            Thing_SDSentryDelivery pod = DeliveryFor(call);
            if (pod?.EquipmentCargoReleased == true) Complete(call.id);
        }
        public static bool DeliveryComplete(CallRecord call) => Terminal(call) || DeliveryFor(call)?.EquipmentCargoReleased == true;
        public static void Complete(int id)
        {
            CallRecord call = SDService.Registry?.GetCall(id);
            if (call != null) call.result = "equipment_deployed";
        }
        public static void FailCall(int id, string reason)
        {
            CallRecord call = SDService.Registry?.GetCall(id);
            if (call == null || Terminal(call)) return;
            call.result = "equipment_failed:" + reason;
            if (call != null && call.map != null && call.map == Find.CurrentMap)
                Messages.Message("Equipment delivery unavailable: " + reason.Replace('_', ' ') + ". The saved bundle has been preserved.", MessageTypeDefOf.NeutralEvent, false);
        }

        public static bool PrepareCargo(Thing_SDSentryDelivery pod)
        {
            if (pod == null || pod.equipmentCargoPrepared) return pod?.equipmentCargoPrepared == true;
            if (pod.EquipmentCargo.Count > 0)
            {
                // Existing saved physical objects are the authority. Do not
                // generate a replacement because a version flag was absent.
                foreach (Thing existing in pod.EquipmentCargo) pod.RememberEquipmentPayload(existing);
                pod.equipmentPreparedCount = pod.EquipmentCargo.Count;
                pod.equipmentCargoPrepared = true; return true;
            }
            if (!EquipmentCatalogue.ValidateManifest(pod.equipmentManifest, out string invalid))
            { pod.failureReason = invalid; FailCall(pod.callId, "saved_manifest_unavailable"); return false; }
            var created = new List<Thing>();
            try
            {
                EquipmentManifest manifest = pod.equipmentManifest;
                if (EquipmentCatalogue.IsWeapon(pod.kind))
                {
                    if (manifest.kind != pod.kind) throw new InvalidOperationException("The saved weapon kind differs from its delivery manifest.");
                    for (int i = 0; i < manifest.deliveryCount; i++)
                    {
                        Thing weapon = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(manifest.weaponDefName));
                        created.Add(weapon);
                        weapon.TryGetComp<CompQuality>()?.SetQuality(manifest.quality, ArtGenerationContext.Colony);
                        if (weapon.def.useHitPoints) weapon.HitPoints = weapon.MaxHitPoints;
                        // Generation-only initialization. Pickup, reload and save
                        // restoration never invoke ResetAmmoCount.
                        if (!EquipmentCatalogue.InitializeNewWeapon(weapon, manifest, out invalid)) throw new InvalidOperationException(invalid);
                    }
                }
                else
                {
                    if (!EquipmentCatalogue.IsResupply(pod.kind) || (pod.kind != StratagemKind.Resupply
                        && EquipmentCatalogue.WeaponForResupply(pod.kind) != manifest.kind))
                        throw new InvalidOperationException("The saved resupply kind differs from its purchased weapon manifest.");
                    Thing_SDSupplyPack pack = (Thing_SDSupplyPack)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_SupplyPack"));
                    created.Add(pack);
                    if (!pack.Initialize(manifest)) throw new InvalidOperationException("Supply pack could not own its physical ammunition.");
                }
                // Construct and validate the whole bundle before transferring
                // any item to the paid pod. A later saved owner is never filled
                // from its nominal count or recreated after a partial pickup.
                foreach (Thing payload in created)
                {
                    if (!pod.EquipmentCargo.TryAdd(payload, false)) throw new InvalidOperationException("Pod could not own its generated payload.");
                    pod.RememberEquipmentPayload(payload);
                }
                pod.equipmentPreparedCount = created.Count;
                pod.equipmentCargoPrepared = true; pod.failureReason = null;
                return true;
            }
            catch (Exception error)
            {
                // A failed transient generation has not reached the paid owner.
                // Once accepted, the owner remains intact and is never cleared.
                foreach (Thing payload in created.Where(item => !item.Destroyed && !pod.EquipmentCargo.Contains(item)))
                {
                    if (payload is Thing_SDSupplyPack transientPack)
                        foreach (Thing supply in transientPack.Contents.ToArray())
                        { transientPack.Contents.Remove(supply); supply.Destroy(DestroyMode.Vanish); }
                    payload.Destroy(DestroyMode.Vanish);
                }
                if (pod.EquipmentCargo.Count > 0)
                {
                    pod.equipmentCargoPrepared = true; pod.equipmentCargoUnavailable = true;
                    pod.equipmentPreparedCount = created.Count;
                }
                pod.failureReason = error.Message; FailCall(pod.callId, "payload_initialization_failed");
                Log.Error("[SuperDestroyer] Equipment payload preparation failed: " + error);
                return false;
            }
        }

        public static bool ReleaseCargo(Thing_SDSentryDelivery pod)
        {
            if (pod == null || !pod.Spawned || !pod.equipmentCargoPrepared || pod.equipmentCargoUnavailable) return false;
            if (pod.equipmentCargoReleased) return true;
            foreach (Thing item in pod.EquipmentCargo.ToArray())
            {
                if (item.Destroyed) { pod.EquipmentCargo.Remove(item); continue; }
                if (FlagSocket.TryDeploy(pod, item)) continue;
                // Direct placement preserves the authored rack registration.
                // Near placement is used only if the anchor became impassable.
                ThingPlaceMode mode = pod.anchor.Standable(pod.Map) ? ThingPlaceMode.Direct : ThingPlaceMode.Near;
                if (!pod.EquipmentCargo.TryDrop(item, pod.anchor, pod.Map, mode, out Thing placed)) return false;
                if (placed != null) pod.RememberEquipmentPayload(placed);
            }
            if (pod.EquipmentCargo.Count == 0 && !pod.EquipmentPayloadOutsidePod)
            {
                pod.equipmentCargoUnavailable = true;
                pod.failureReason = "The original prepared payload is unavailable. Its paid manifest was preserved; no replacement was generated.";
                FailCall(pod.callId, "prepared_payload_missing"); return false;
            }
            pod.equipmentCargoReleased = pod.EquipmentCargo.Count == 0;
            if (pod.equipmentCargoReleased)
            {
                pod.failureReason = null; Complete(pod.callId);
                pod.Map.mapDrawer.MapMeshDirty(pod.anchor, MapMeshFlagDefOf.Things);
            }
            return pod.equipmentCargoReleased;
        }

        // A saved ground pod remains the presentation owner while its exact
        // payload is still in the rack. Moving/equipping it immediately detaches
        // the visual relationship; no Thing is moved or destroyed by rendering.
        public static Thing_SDSentryDelivery PresentationPodFor(Thing payload)
        {
            if (payload?.Spawned != true || payload.Map == null) return null;
            return payload.Map.thingGrid.ThingsListAtFast(payload.Position).OfType<Thing_SDSentryDelivery>()
                .FirstOrDefault(pod => pod.IsEquipmentPod && pod.PayloadInRack(payload) && pod.EquipmentPayloads.Contains(payload) && pod.anchor == payload.Position
                    && pod.impactSucceeded && pod.lidEjected && pod.ShellOpacity > .001f);
        }
    }

    // Native Spawn relocates an existing item when a new one exceeds the cell's
    // ordinary capacity (one on bare ground). The real two-slot EAT rack needs
    // capacity two during ordinary TryDrop, otherwise launcher two pushes the
    // first away before either is picked up. No other cell or legacy rack is
    // changed, and an edifice's larger native capacity is never reduced.
    [HarmonyPatch(typeof(GridsUtility), nameof(GridsUtility.GetMaxItemsAllowedInCell))]
    public static class EquipmentPairRackCapacity
    {
        static void Postfix(IntVec3 __0, Map __1, ref int __result)
            => __result = EquipmentSupport.RackItemCapacity(__1, __0, __result);
    }

    // Thing.ExposeData assumes its ThingDef exists. Letting the engine read a
    // missing optional child first would lose that child before PostLoadInit.
    // Preserve the complete original owner node without instantiating it, then
    // feed that same XML back to native Scribe on a later load with its defs.
    public static class EquipmentCargoPersistence
    {
        public static bool MissingThingDefs(XmlNode owner)
        {
            if (owner == null) return false;
            foreach (XmlNode node in owner.SelectNodes(".//def"))
                if (!string.IsNullOrEmpty(node.InnerText) && DefDatabase<ThingDef>.GetNamedSilentFail(node.InnerText) == null) return true;
            return false;
        }
        public static void Look(ref ThingOwner<Thing> owner, ref string rawXml, string label, string rawLabel,
            IThingHolder holder, bool sourceMissing, ref bool unavailable)
        {
            Scribe_Values.Look(ref rawXml, rawLabel);
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                XmlNode source = Scribe.loader.curXmlParent[label];
                XmlDocument preserved = null;
                if (!string.IsNullOrEmpty(rawXml))
                {
                    preserved = new XmlDocument { XmlResolver = null };
                    try { preserved.LoadXml("<root>" + rawXml + "</root>"); }
                    catch (XmlException)
                    {
                        unavailable = true; owner = new ThingOwner<Thing>(holder);
                        Log.Warning("[SuperDestroyer] Stored equipment XML is malformed; it remains preserved for recovery."); return;
                    }
                    source = preserved.DocumentElement[label];
                    if (source == null) { unavailable = true; owner = new ThingOwner<Thing>(holder); return; }
                }
                if (source != null && (sourceMissing || MissingThingDefs(source)))
                {
                    rawXml = source.OuterXml; unavailable = true;
                    owner = new ThingOwner<Thing>(holder);
                    return;
                }
                if (preserved != null)
                {
                    XmlNode original = Scribe.loader.curXmlParent;
                    try
                    {
                        Scribe.loader.curXmlParent = preserved.DocumentElement;
                        Scribe_Deep.Look(ref owner, label, holder);
                    }
                    finally { Scribe.loader.curXmlParent = original; }
                    // The original native objects and IDs were loaded. No
                    // constructor/generation path or refill runs on restoration.
                    rawXml = null; unavailable = false;
                    return;
                }
            }
            if (!string.IsNullOrEmpty(rawXml)) return;
            Scribe_Deep.Look(ref owner, label, holder);
        }
        public static int JournalCount(string rawXml)
        {
            if (string.IsNullOrEmpty(rawXml)) return -1;
            XmlDocument document = new XmlDocument { XmlResolver = null };
            try { document.LoadXml(rawXml); } catch (XmlException) { return -1; }
            int count = 0;
            foreach (XmlNode item in document.DocumentElement.SelectNodes("innerList/li"))
            {
                if (item["def"] == null) continue;
                count += int.TryParse(item["stackCount"]?.InnerText, out int stack) ? Math.Max(0, stack) : 1;
            }
            return count;
        }
    }

    // The yellow case contains actual CE ammunition. Its contents persist as
    // physical objects through opening, partial inventory acceptance and saves.
    public sealed partial class Thing_SDSupplyPack : ThingWithComps, IThingHolder
    {
        ThingOwner<Thing> contents;
        public EquipmentManifest manifest;
        public bool initialized, opened, spent;
        public int expectedRemainingAmmo = -1;
        public bool contentsUnavailable;
        public string quarantinedContentsXml;
        public Thing_SDSupplyPack() { contents = new ThingOwner<Thing>(this); }
        public ThingOwner<Thing> Contents => contents;
        int ActualRemainingAmmo => contents?.Where(t => !t.Destroyed).Sum(t => t.stackCount) ?? 0;
        public int RemainingAmmoCount => contentsUnavailable ? Math.Max(0, expectedRemainingAmmo) : ActualRemainingAmmo;
        public ThingOwner GetDirectlyHeldThings() => contents;
        public void GetChildHolders(List<IThingHolder> outChildren) => ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, contents);
        public override bool CanStackWith(Thing other) => false;
        public bool Initialize(EquipmentManifest paid)
        {
            if (initialized || contents.Count != 0 || paid == null) return false;
            manifest = paid.Clone();
            if (!EquipmentCatalogue.ValidateManifest(manifest, out _)) return false;
            List<KeyValuePair<ThingDef, int>> supplies = EquipmentCatalogue.SupplyItems(manifest)
                .GroupBy(item => item.Key).Select(group => new KeyValuePair<ThingDef, int>(DefDatabase<ThingDef>.GetNamedSilentFail(group.Key), group.Sum(item => item.Value))).ToList();
            if (supplies.Count == 0 || supplies.Any(item => item.Key == null || item.Key.stackLimit < 1 || item.Value <= 0)) return false;
            foreach (KeyValuePair<ThingDef, int> supply in supplies)
            {
                int left = supply.Value;
                while (left > 0)
                {
                    Thing stack = ThingMaker.MakeThing(supply.Key);
                    int added = Math.Min(left, supply.Key.stackLimit); stack.stackCount = added;
                    if (!contents.TryAdd(stack, false)) { stack.Destroy(DestroyMode.Vanish); return false; }
                    left -= added;
                }
            }
            expectedRemainingAmmo = supplies.Sum(item => item.Value);
            initialized = true; return true;
        }
        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref manifest, "sdSupplyManifest");
            Scribe_Values.Look(ref initialized, "sdSupplyInitialized");
            Scribe_Values.Look(ref opened, "sdSupplyOpened"); Scribe_Values.Look(ref spent, "sdSupplySpent");
            Scribe_Values.Look(ref expectedRemainingAmmo, "sdSupplyRemainingJournal", -1);
            Scribe_Values.Look(ref contentsUnavailable, "sdSupplyUnavailable");
            bool missing = manifest != null && EquipmentCatalogue.SupplyItems(manifest).Any(item => DefDatabase<ThingDef>.GetNamedSilentFail(item.Key) == null);
            EquipmentCargoPersistence.Look(ref contents, ref quarantinedContentsXml, "sdSupplyContents", "sdSupplyRawContentsXml", this, missing, ref contentsUnavailable);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                contents = contents ?? new ThingOwner<Thing>(this);
                if (expectedRemainingAmmo < 0)
                    expectedRemainingAmmo = contentsUnavailable ? Math.Max(0, EquipmentCargoPersistence.JournalCount(quarantinedContentsXml)) : ActualRemainingAmmo;
                if (!contentsUnavailable && initialized && !spent && expectedRemainingAmmo != ActualRemainingAmmo)
                    contentsUnavailable = true;
            }
        }
        public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Pawn pawn)
        {
            foreach (FloatMenuOption option in base.GetFloatMenuOptions(pawn)) yield return option;
            if (contentsUnavailable)
            {
                yield return new FloatMenuOption("Resupply unavailable: restore its ammunition mod and reload this save", null); yield break;
            }
            if (spent || !initialized || contents.Count == 0 || pawn?.Faction != Faction.OfPlayer) yield break;
            string unavailable = pawn.inventory == null ? "No inventory" : !pawn.CanReach(this, PathEndMode.Touch, Danger.Deadly)
                ? "No path" : !pawn.CanReserve(this) ? "Reserved" : null;
            yield return new FloatMenuOption(unavailable == null ? "Take resupply (" + RemainingAmmoCount + " supply units)"
                : "Take resupply (" + unavailable + ")", unavailable != null ? null : (Action)(() => pawn.jobs.TryTakeOrderedJob(
                    JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed("SD_TakeSupplyPack"), this), JobTag.Misc)));
        }
        public int TakeToInventory(Pawn pawn)
        {
            if (contentsUnavailable || spent || !initialized || !Spawned || pawn?.Spawned != true || pawn.Map != Map || pawn.inventory == null
                || !pawn.Position.AdjacentTo8WayOrInside(Position)) return 0;
            opened = true;
            int moved = 0;
            CompInventory inventory = pawn.TryGetComp<CompInventory>();
            foreach (Thing stack in contents.ToArray())
            {
                if (stack.Destroyed) { contents.Remove(stack); continue; }
                int fit = stack.stackCount;
                if (inventory != null && !inventory.CanFitInInventory(stack, out fit)) continue;
                fit = Math.Min(fit, stack.stackCount);
                if (fit <= 0) continue;
                moved += contents.TryTransferToContainer(stack, pawn.inventory.innerContainer, fit, true);
                inventory?.UpdateInventory();
            }
            expectedRemainingAmmo = ActualRemainingAmmo;
            if (moved > 0) SentrySupport.Cue("SD_ResupplyPickup", Map, Position.ToVector3Shifted());
            if (contents.Count == 0)
            {
                spent = true; // Persisted before the case vanishes.
                Destroy(DestroyMode.Vanish);
            }
            else if (Map == Find.CurrentMap)
                Messages.Message(moved > 0 ? "Some resupply remains in the case: inventory capacity reached."
                    : "No room for this resupply in " + pawn.LabelShort + "'s inventory.", pawn, MessageTypeDefOf.RejectInput, false);
            return moved;
        }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            // Opening consumes only the empty shell. If damage destroys a case,
            // drop its actual remaining ammunition instead of deleting it.
            if (contents?.Count > 0)
            {
                if (!Spawned || !contents.TryDropAll(Position, Map, ThingPlaceMode.Near))
                { Log.Warning("[SuperDestroyer] Supply case destruction deferred to preserve held ammunition."); return; }
            }
            if (contentsUnavailable || !string.IsNullOrEmpty(quarantinedContentsXml))
            { Log.Warning("[SuperDestroyer] Supply case cleanup deferred: its original ammunition is quarantined until the source definitions are restored."); return; }
            base.Destroy(mode);
        }
    }

    public sealed class JobDriver_SDTakeSupplyPack : JobDriver
    {
        bool committed;
        public override bool TryMakePreToilReservations(bool errorOnFailed) => pawn.Reserve(job.targetA, job, 1, -1, null, errorOnFailed);
        public override void ExposeData() { base.ExposeData(); Scribe_Values.Look(ref committed, "sdSupplyTakeCommitted"); }
        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedNullOrForbidden(TargetIndex.A);
            this.FailOn(() => pawn.inventory == null || pawn.Dead || pawn.Downed);
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
            yield return Toils_General.Wait(30, TargetIndex.A).WithProgressBarToilDelay(TargetIndex.A);
            yield return Toils_General.DoAtomic(() =>
            {
                if (committed) return;
                Thing_SDSupplyPack pack = job.targetA.Thing as Thing_SDSupplyPack;
                if (pack == null || pack.Destroyed || !pack.Spawned) return;
                committed = true;
                pack.TakeToInventory(pawn);
            });
        }
    }

    public sealed class StatPart_SDSupplyContents : StatPart
    {
        float ContentsValue(StatRequest req) => req.HasThing && req.Thing is Thing_SDSupplyPack pack
            ? pack.Contents.Where(t => !t.Destroyed).Sum(t => t.GetStatValue(parentStat) * t.stackCount) : 0;
        public override void TransformValue(StatRequest req, ref float val) { val += ContentsValue(req); }
        public override string ExplanationPart(StatRequest req)
        {
            float value = ContentsValue(req);
            return value == 0 ? null : "Contained ammunition: " + parentStat.ValueToString(value);
        }
    }
}
