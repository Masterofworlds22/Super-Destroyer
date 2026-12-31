using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // The injury clock belongs to the exposed pawn. A second cloud can refresh
    // disorientation, but cannot inflict another wound during the same second.
    public sealed class Hediff_SDGassed : HediffWithComps
    {
        public int nextInjuryTick;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref nextInjuryTick, "sdNextInjuryTick");
        }

        internal static void Expose(Pawn victim, SDStaticField field, int tick)
        {
            bool mech = victim.RaceProps.IsMechanoid;
            float strength = 1f;
            if (!mech)
            {
                if (victim.RaceProps.Humanlike && !GasUtility.IsAffectedByExposure(victim)) return;
                strength = Mathf.Clamp01(1f - victim.GetStatValue(StatDefOf.ToxicResistance))
                         * Mathf.Clamp01(1f - victim.GetStatValue(StatDefOf.ToxicEnvironmentResistance));
                if (strength <= 0f) return;
            }
            var status = victim.health.GetOrAddHediff(DefDatabase<HediffDef>.GetNamed("SD_GasDisorientation")) as Hediff_SDGassed;
            if (status == null) return;
            status.TryGetComp<HediffComp_Disappears>().ResetElapsedTicks();
            if (tick < status.nextInjuryTick) return;
            status.nextInjuryTick = tick + 60;

            // Use the same injury in both combat modes. Protection is evaluated
            // above, independently of the sharp/heat armour rules for acid shots.
            var damage = new DamageInfo(DefDatabase<DamageDef>.GetNamed("SD_GasCorrosion"), (mech ? 2.5f : 3.5f) * strength,
                instigator: field.owner?.Destroyed == false ? field.owner : null,
                weapon: field.gasSource, instigatorGuilty: false,
                spawnFilth: false, checkForJobOverride: false, preventCascade: true);
            damage.SetAllowDamagePropagation(false);
            victim.TakeDamage(damage);
        }
    }
}
