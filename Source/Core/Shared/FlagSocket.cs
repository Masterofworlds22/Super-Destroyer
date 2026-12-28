using System;
using System.Linq;
using RimWorld;
using Verse;

namespace SuperDestroyer
{
    // The landed pod owns only the socket animation. LITE's planted holder owns
    // the one original item, the aura, protection, saves and recovery job.
    internal static class FlagSocket
    {
        internal static bool Attached(Thing_SDSentryDelivery pod, Thing item)
            => pod.kind == StratagemKind.SupportCQC1 && pod.flagStandId > 0
                && item?.ParentHolder is Building holder && holder.Spawned && holder.Map == pod.Map
                && holder.Position == pod.anchor && holder.thingIDNumber == pod.flagStandId
                && holder.def.defName == OneTrueFlagSupport.PlantedDefName;

        internal static bool RenderedByPod(Thing holder)
        {
            if (holder?.Spawned != true || holder.def.defName != OneTrueFlagSupport.PlantedDefName) return false;
            foreach (Thing t in holder.Map.thingGrid.ThingsListAtFast(holder.Position))
                if (t is Thing_SDSentryDelivery pod && pod.flagStandId == holder.thingIDNumber
                    && pod.equipmentRetractTick < 0 && pod.impactSucceeded && pod.lidEjected
                    && pod.ShellOpacity > .001f && Attached(pod, pod.PayloadThing)) return true;
            return false;
        }

        // Fall back to the existing loose-item delivery when a conflicting
        // structure appeared during extension or a legacy pack lacks the holder.
        internal static bool TryDeploy(Thing_SDSentryDelivery pod, Thing item)
        {
            if (pod.kind != StratagemKind.SupportCQC1 || item.def.defName != OneTrueFlagSupport.ItemDefName
                || !pod.impactSucceeded || !pod.lidEjected || pod.flagStandId > 0) return false;
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(OneTrueFlagSupport.PlantedDefName);
            if (def?.thingClass?.FullName != "SEAFHD2.CE.Building_FullPlantedFlag"
                || def.thingClass.Assembly.GetName().Name != "SEAFHD2.CE"
                || DefDatabase<JobDef>.GetNamedSilentFail("SEAFHD2_MeleeRecoverFlag") == null) return false;
            Map map = pod.Map;
            IntVec3 cell = pod.anchor;
            if (!cell.Standable(map) || cell.GetEdifice(map) != null ||
                cell.GetThingList(map).Any(t => t != pod && !t.Destroyed && !(t is Filth)
                    && GenSpawn.SpawningWipes(def, t.def, false))) return false;

            var stand = (Building)ThingMaker.MakeThing(def);
            stand.SetFaction(pod.owner?.Faction ?? Faction.OfPlayer);
            ThingOwner contents = ((IThingHolder)stand).GetDirectlyHeldThings();
            if (!pod.EquipmentCargo.TryTransferToContainer(item, contents, false))
            {
                stand.Destroy(DestroyMode.Vanish);
                return false;
            }
            // Populate before SpawnSetup so LITE sees the original on the first
            // aura refresh, and register before any map section can print it.
            pod.flagStandId = stand.thingIDNumber;
            try
            {
                GenSpawn.Spawn(stand, cell, map);
                if (Attached(pod, item)) return true;
            }
            catch (Exception e)
            {
                Log.Error("[SuperDestroyer] Could not deploy the Flag holder: " + e);
                if (Attached(pod, item)) return true;
            }
            pod.flagStandId = -1;
            if (!contents.TryTransferToContainer(item, pod.EquipmentCargo, false))
                throw new InvalidOperationException("Unable to return the original Flag to its Hellpod.");
            if (!stand.Destroyed) stand.Destroy(DestroyMode.Vanish);
            return false;
        }
    }
}
