using System;
using System.Linq;
using Verse;

namespace SuperDestroyer
{
    // LITE owns the charge, cooldown, projectile and effects. Only inspect the
    // optional runtime when qualifying a purchase or a fresh delivery.
    internal static class QuasarSupport
    {
#if SD_CE
        const float ExpectedRange = 60f;
        const int ExpectedCooldown = 900;
#else
        const float ExpectedRange = 45.9f;
        const int ExpectedCooldown = 600;
#endif
        static bool HasComp(ThingDef def, string name) => def?.comps?.Any(p => p.compClass?.FullName == name) == true;

        internal static bool PresentationAvailable
        {
            get
            {
                ThingDef weapon = DefDatabase<ThingDef>.GetNamedSilentFail("SEAFHD2_Weapon_LAS_99_Gun");
                return string.Equals(weapon?.modContentPack?.PackageIdPlayerFacing, EquipmentCatalogue.LitePackageId, StringComparison.OrdinalIgnoreCase)
                    && HasComp(weapon, "SEAFHD2.CE.CompQuasarHardwarePresentation")
                    && HasComp(weapon.Verbs?.FirstOrDefault()?.defaultProjectile, "SEAFHD2.CE.CompQuasarProjectilePresentation");
            }
        }

        internal static bool MatchesDefinition(ThingDef def)
        {
            string verb = def.Verbs?.FirstOrDefault()?.verbClass?.FullName;
            CompProperties charge = def.comps?.FirstOrDefault(props => props.compClass?.FullName == "SEAFHD2.CE.CompFullEnergyCharge");
            Type type = charge?.GetType();
            return verb == "SEAFHD2.CE.Verb_FullEnergyChargeCE" && def.Verbs.Count == 1
                && def.Verbs[0].burstShotCount == 1 && def.Verbs[0].warmupTime == 3f && def.Verbs[0].range == ExpectedRange
                && def.Verbs[0].defaultProjectile?.defName == "SEAFHD2_Projectile_LAS_99_Mode0_Def"
                && type?.FullName == "SEAFHD2.CE.CompProperties_FullEnergyCharge"
                && def.comps.Count(props => props.compClass?.FullName == "SEAFHD2.CE.CompFullEnergyCharge") == 1
                && !HasComp(def, "CombatExtended.CompAmmoUser") && !HasComp(def, "SEAFHD2.Core.CompThermalWeapon")
                && type.GetField("model")?.GetValue(charge) as string == "quasar"
                && type.GetField("rapidProjectile")?.GetValue(charge) is ThingDef rapid && rapid == def.Verbs[0].defaultProjectile
                && type.GetField("chargedProjectile")?.GetValue(charge) is ThingDef charged && charged == rapid
                && type.GetField("acquisitionTicks")?.GetValue(charge) is int acquisition && acquisition == 180
                && type.GetField("minimumTicks")?.GetValue(charge) is int minimum && minimum == 180
                && type.GetField("releaseTicks")?.GetValue(charge) is int release && release == 180
                && type.GetField("catastrophicTicks")?.GetValue(charge) is int catastrophic && catastrophic == 0
                && type.GetField("cooldownTicks")?.GetValue(charge) is int cooldown && cooldown == ExpectedCooldown
                && type.GetField("chargeIncludesAcquisition")?.GetValue(charge) is bool includes && includes;
        }

        internal static bool FreshWeapon(ThingWithComps equipped)
        {
            ThingComp charge = equipped.AllComps.FirstOrDefault(comp => comp.GetType().FullName == "SEAFHD2.CE.CompFullEnergyCharge");
            var stateField = charge?.GetType().GetField("State");
            object state = stateField?.GetValue(charge);
            Type type = state?.GetType();
            // This branch validates only freshly generated delivery/reference
            // guns. It never rewrites a held or loaded charge/cooldown state.
            return equipped.TryGetComp<CompEquippable>()?.PrimaryVerb?.GetType().FullName == "SEAFHD2.CE.Verb_FullEnergyChargeCE"
                && equipped.AllComps.Count(comp => comp.GetType().FullName == "SEAFHD2.CE.CompFullEnergyCharge") == 1
                && stateField?.IsInitOnly == true && type?.FullName == "SEAFHD2.Core.FullEnergyChargeState"
#if SD_CE
                && charge.GetType().GetField("mode")?.GetValue(charge) is int mode && mode == 0
#endif
                && type.GetField("Generation")?.GetValue(state) is long generation && generation == 0
                && type.GetField("ActiveToken")?.GetValue(state) is long active && active == 0
                && type.GetField("EmissionToken")?.GetValue(state) is long emission && emission == 0
                && type.GetField("StartedTick")?.GetValue(state) is int started && started == -1
                && type.GetField("CooldownUntil")?.GetValue(state) is int cooldown && cooldown == 0
                && type.GetField("Holding")?.GetValue(state) is bool holding && !holding
                && type.GetField("ReleaseRequested")?.GetValue(state) is bool requested && !requested
                && type.GetField("CatastropheCommitted")?.GetValue(state) is bool catastrophic && !catastrophic;
        }
    }
}
