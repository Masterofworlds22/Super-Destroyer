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
        const string AT = "SD_MineATCharge";
        internal const string Incendiary = "SD_MineFireCharge";
        internal static bool IsCharge(string name) => name == AP || name == AT || name == Incendiary;

        internal static void Detonate(Map map, SDMineBlast b)
        {
            // The operator and field ID survive independently of the original call.
            // The plate is the corrosion source. No explosive secondary payload.
            if (b.kind == StratagemKind.MineGas)
            {
                map.GetComponent<MapComponent_SDFields>().Emit(b.cell, b.owner?.Destroyed == false ? b.owner : null,
                    b.callId, 6f, 900, Building_SDMine.Device(b.kind));
                return;
            }

            var charge = ThingDef.Named(b.kind switch {
                StratagemKind.MineAT => AT,
                StratagemKind.MineFire => Incendiary,
                _ => AP
            });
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
            if (b.kind != StratagemKind.MineAP) return;
            // Complete the small burst in this tick. No unrecorded coroutine
            // remains at save time. CE owns all subsequent collisions.
            var frags = new ThingDefCountClass(ThingDef.Named("SD_BarrageFragment_Small"), 4);
            var burst = CompFragments.FragRoutine(b.cell.ToVector3Shifted().Yto0(), map, .16f, operatorPawn, frags,
                1f, 0f, new FloatRange(2f, 12f), new FloatRange(0f, 360f), 0f, true);
            while (burst.MoveNext()) { }
#endif
        }
    }

    public sealed class DamageWorker_SDMineAT : DamageWorker_AddInjury
    {
        public override DamageResult Apply(DamageInfo dinfo, Thing victim)
        {
            // Focus the strong part of this single blast on heavy mech chassis.
            // The ordinary injury pipeline still handles armor and survival.
            if (dinfo.HitPart == null && dinfo.Amount >= def.defaultDamage * .7f &&
                victim is Pawn mech && mech.RaceProps.IsMechanoid &&
                Building_SDMine.Heavy(mech.RaceProps.mechWeightClass) &&
                mech.RaceProps.body?.corePart is BodyPartRecord core)
            {
                dinfo.SetHitPart(core);
                dinfo.SetAllowDamagePropagation(false);
            }
            return base.Apply(dinfo, victim);
        }
    }
}
