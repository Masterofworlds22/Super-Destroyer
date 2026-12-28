using System;
using HarmonyLib;
using Verse;
using Verse.AI;

namespace SuperDestroyer
{
    // Native automated turrets use LOSBlockableByGas in addition to their
    // weapon's physical hit test. CE's CanHitTargetFrom does not include that
    // acquisition rule: BlindSmoke otherwise only worsens its firing solution.
    public static class SentrySmokeVisibility
    {
        static readonly Func<Thing, Thing, Func<IntVec3, bool>, bool> NativeCanSee =
            (Func<Thing, Thing, Func<IntVec3, bool>, bool>)Delegate.CreateDelegate(
                typeof(Func<Thing, Thing, Func<IntVec3, bool>, bool>),
                AccessTools.Method(typeof(AttackTargetFinder), "CanSee",
                    new[] { typeof(Thing), typeof(Thing), typeof(Func<IntVec3, bool>) }));

        public static bool CanTrack(Thing source, LocalTargetInfo target)
        {
            if (source == null || !source.Spawned || !target.IsValid) return false;
            Map map = source.Map;
            if (!source.Position.InBounds(map) || !target.Cell.InBounds(map)) return false;
            if (target.HasThing && (!target.Thing.Spawned || target.Thing.Map != map)) return false;
            // BestAttackTarget checks the two occupied endpoints separately;
            // the native sightline routine intentionally skips those cells.
            Func<IntVec3, bool> clear = cell => !GasUtility.AnyGas(cell, map, GasType.BlindSmoke);
            if (!clear(source.Position) || !clear(target.Cell)) return false;
            // Preserve native multi-cell/lean visibility for Thing targets.
            if (target.HasThing) return NativeCanSee(source, target.Thing, clear);
            // Existing last-known-point shots deliberately let CE collide with
            // intervening cover. Add only the native gas predicate on that
            // native raster path, rather than turning this into a new wall gate.
            foreach (IntVec3 cell in GenSight.PointsOnLineOfSight(source.Position, target.Cell))
                if (!clear(cell)) return false;
            return true;
        }
    }
}
