using RimWorld;
using UnityEngine;
using Verse;
#if SD_CE
using CombatExtended;
#endif

namespace SuperDestroyer
{
    internal static class MinePayload
    {
        const string AP = "SD_MineAPCharge";
        internal static bool IsCharge(string name) => name == AP;

        internal static void Detonate(Map map, SDMineBlast b)
        {
            var charge = ThingDef.Named(AP);
            var props = charge.projectile;
            var weapon = Building_SDMine.Device(b.kind);
            Thing operatorPawn = b.owner != null && !b.owner.Destroyed ? b.owner : null;
#if SD_CE
            var explosionDef = CE_ThingDefOf.ExplosionCE;
#else
            var explosionDef = ThingDefOf.Explosion;
#endif
            var plume = new MapComponent_SDEagleBlast.AirstrikeImpact(map, charge, b.id, explosionDef, Vector3.forward, b.kind);
#if SD_CE
            var ce = (ProjectilePropertiesCE)props;
            GenExplosionCE.DoExplosion(b.cell, map, ce.explosionRadius, ce.damageDef, operatorPawn,
                damAmount: ce.GetDamageAmount(1f, null, null), armorPenetration: ce.armorPenetrationBlunt,
                explosionSound: ce.soundExplode, weapon: weapon, projectile: charge, damageFalloff: true,
                screenShakeFactor: ce.screenShakeFactor, preExplosionSpawnSingleThingDef: ThingDefOf.Filth_BlastMark,
                falloffCurve: ce.explosionFalloffCurve);
#else
            GenExplosion.DoExplosion(b.cell, map, props.explosionRadius, props.damageDef, operatorPawn,
                damAmount: props.GetDamageAmount(1f, null, null), armorPenetration: -1f, explosionSound: props.soundExplode,
                weapon: weapon, projectile: charge, damageFalloff: true, screenShakeFactor: props.screenShakeFactor,
                preExplosionSpawnSingleThingDef: ThingDefOf.Filth_BlastMark);
#endif
            plume.Finish(operatorPawn);
#if SD_CE
            // Complete the small burst in this tick. No unrecorded coroutine
            // remains at save time. CE owns all subsequent collisions.
            var frags = new ThingDefCountClass(ThingDef.Named("SD_BarrageFragment_Small"), 4);
            var burst = CompFragments.FragRoutine(b.cell.ToVector3Shifted().Yto0(), map, .16f, operatorPawn, frags,
                1f, 0f, new FloatRange(2f, 12f), new FloatRange(0f, 360f), 0f, true);
            while (burst.MoveNext()) { }
#endif
        }
    }
}
