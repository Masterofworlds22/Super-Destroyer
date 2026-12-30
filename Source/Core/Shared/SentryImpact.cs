using RimWorld;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentrySupport
    {
        // Plant.Kill can spawn a smashed stump synchronously. It was absent
        // from the pod's damage snapshot but would block the turret spawn.
        internal static void ApplyPodCrush(Thing_SDSentryDelivery pod, Map map, Thing victim)
        {
            IntVec3 cell = pod.anchor;
            ThingDef expected = victim is Plant tree && IsDefensePod(pod.kind)
                ? ExpectedStump(tree, map, cell) : null;

            victim.TakeDamage(new DamageInfo(DamageDefOf.Blunt, CrushDamage, CrushPenetration,
                -1, pod.owner ?? (Thing)pod, null, null, DamageInfo.SourceCategory.ThingOrUnknown));

            if (expected == null || !victim.Destroyed) return;
            Plant stump = null;
            foreach (Thing item in cell.GetThingList(map))
            {
                if (item.def != expected || item.Destroyed) continue;
                // One tree can produce one stump. Ambiguous or occupied debris
                // stays subject to the normal surviving-blocker check.
                if (stump != null || !(item is Plant plant) || !plant.Spawned ||
                    plant.Map != map || plant.Position != cell || plant is IThingHolder) return;
                stump = plant;
            }
            if (stump == null) return;
            if (stump.AllComps != null)
                foreach (var comp in stump.AllComps)
                    if (comp is IThingHolder) return;
            // Avoid a second damage event, wood harvest or recursive stump creation.
            stump.Destroy(DestroyMode.Vanish);
        }

        static ThingDef ExpectedStump(Plant tree, Map map, IntVec3 cell)
        {
            var plant = tree.def.plant;
            if (!tree.Spawned || tree.Map != map || tree.Position != cell ||
                plant == null || !plant.IsTree || plant.isStump) return null;
            ThingDef expected = plant.smashedThingDef;
            if (expected?.plant?.isStump != true || !expected.destroyable ||
                expected.size.x != 1 || expected.size.z != 1) return null;
            // Test immediately before this tree's own hit, including objects
            // with no hit points that the original victim list would omit.
            foreach (Thing item in cell.GetThingList(map))
                if (item.def == expected) return null;
            return expected;
        }
    }
}
