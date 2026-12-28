using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Native delivery freezes physical weapons, never CE ammunition allowances.
    // LITE owns firing and the state of each delivered weapon.
    public static class EquipmentCatalogue
    {
        public const string LitePackageId = "seaf.helldivers2.lite";
        public const string WeaponDefName = "SEAFHD2_Weapon_MG_43_Gun", AmmoDefName = "SEAFHD2_Ammo_8x60_AP";
        const int NativeBundleRevision = 4;
        sealed class Profile { public StratagemKind kind; public string weapon; }
        static Profile Gun(StratagemKind kind, string name) => new Profile { kind = kind, weapon = "SEAFHD2_Weapon_" + name + "_Gun" };
        static readonly Profile[] profiles = {
            Gun(StratagemKind.SupportMG43, "MG_43"), Gun(StratagemKind.SupportGR8, "GR_8"),
            Gun(StratagemKind.SupportEAT17, "EAT_17"), Gun(StratagemKind.SupportAC8, "AC_8"),
            Gun(StratagemKind.SupportAPW1, "APW_1"), Gun(StratagemKind.SupportLAS98, "LAS_98"),
            Gun(StratagemKind.SupportGL21, "GL_21"), Gun(StratagemKind.SupportMG206, "MG_206"),
            Gun(StratagemKind.SupportFLAM40, "FLAM_40"), Gun(StratagemKind.SupportARC3, "ARC_3"),
            Gun(StratagemKind.SupportLAS99, "LAS_99"), Gun(StratagemKind.SupportM105, "M_105"),
            new Profile { kind = StratagemKind.SupportCQC1, weapon = "SEAFHD2_Melee_CQC_1_Def" },
            Gun(StratagemKind.SupportMLS4X, "MLS_4X") };
        public static readonly IReadOnlyList<StratagemKind> WeaponKinds = Array.AsReadOnly(profiles.Select(p => p.kind).ToArray());
        static Profile For(StratagemKind kind) => profiles.FirstOrDefault(p => p.kind == kind);
        public static bool LiteActive => LoadedModManager.RunningModsListForReading.Any(m => string.Equals(m.PackageId, LitePackageId, StringComparison.OrdinalIgnoreCase));
        public static bool IsWeapon(StratagemKind kind) => For(kind) != null;
        public static bool IsRepeatableWeapon(StratagemKind kind) => kind == StratagemKind.SupportCQC1;
        public static bool IsResupply(StratagemKind kind) => kind == StratagemKind.Resupply
            || kind >= StratagemKind.ResupplyMG43 && kind <= StratagemKind.ResupplyFLAM40 || kind == StratagemKind.ResupplyM105;
        public static bool IsSupplyCall(StratagemKind kind) => IsResupply(kind);
        public static bool IsEquipment(StratagemKind kind) => IsWeapon(kind) || IsResupply(kind);
        public static bool HasResupply(StratagemKind kind) => false;
        public static bool Eligible(ContractRecord contract) => false;
        public static StratagemKind WeaponForResupply(StratagemKind kind) => StratagemKind.Activate;
        public static StratagemKind ResupplyForWeapon(StratagemKind kind) => StratagemKind.Activate;
        public static IEnumerable<StratagemKind> ResupplyKinds(ContractRecord contract) => Enumerable.Empty<StratagemKind>();
        public static EquipmentManifest CreateResupplyManifest(IEnumerable<EquipmentManifest> paid) => null;
        public static IEnumerable<KeyValuePair<string, int>> SupplyItems(EquipmentManifest manifest) => Enumerable.Empty<KeyValuePair<string, int>>();
        public static EquipmentManifest ManifestFor(ContractRecord contract, StratagemKind kind)
            => contract?.equipmentManifests?.FirstOrDefault(m => m != null && m.kind == kind);
        public static EquipmentManifest ManifestForCall(ContractRecord contract, StratagemKind kind)
            => IsResupply(kind) ? null : ManifestFor(contract, kind);
        public static IEnumerable<StratagemKind> CommandKinds(ContractRecord contract)
            => contract?.loadout?.Where(kind => !IsResupply(kind)) ?? Enumerable.Empty<StratagemKind>();
        public static bool WeaponSpent(ContractRecord contract, StratagemKind kind) => contract != null && !IsRepeatableWeapon(kind)
            && (kind == StratagemKind.SupportMG43 && contract.weaponCallSpent || contract.weaponCallsSpent?.Contains(kind) == true);
        public static void MarkWeaponSpent(ContractRecord contract, StratagemKind kind)
        {
            if (contract == null || !IsWeapon(kind) || IsRepeatableWeapon(kind)) return;
            if (contract.weaponCallsSpent == null) contract.weaponCallsSpent = new List<StratagemKind>();
            if (!contract.weaponCallsSpent.Contains(kind)) contract.weaponCallsSpent.Add(kind);
            if (kind == StratagemKind.SupportMG43) contract.weaponCallSpent = true;
        }
        public static bool ResupplySpent(ContractRecord contract, StratagemKind kind) => true;
        public static void MarkResupplySpent(ContractRecord contract, StratagemKind kind)
            => throw new InvalidOperationException("Native support weapons have no ammunition, fuel or heat-sink resupply allowance.");
        static bool HasComp(ThingDef def, string name) => def.comps?.Any(p => p.compClass?.FullName == name) == true;
        static bool DefinitionMatches(ThingDef def, StratagemKind kind)
        {
            if (def == null || def.equipmentType != EquipmentType.Primary || HasComp(def, "CombatExtended.CompAmmoUser")) return false;
            if (kind == StratagemKind.SupportCQC1)
            {
                CompProperties melee = def.comps?.FirstOrDefault(p => p.compClass?.FullName == "SEAFHD2.CE.CompFullMelee");
                Type type = melee?.GetType();
                return def.IsMeleeWeapon && type?.FullName == "SEAFHD2.CE.CompProperties_FullMelee"
                    && HasComp(def, "SEAFHD2.CE.CompOneTrueFlagProtection")
                    && type.GetField("powered")?.GetValue(melee) is bool powered && !powered
                    && type.GetField("breachingHammer")?.GetValue(melee) is bool breaching && !breaching
                    && type.GetField("canPlantFlag")?.GetValue(melee) is bool plant && plant
                    && type.GetField("chargeDef") != null && type.GetField("chargeDef").GetValue(melee) == null
                    && OneTrueFlagSupport.ProtectionAvailable;
            }
            string verb = def.Verbs?.FirstOrDefault()?.verbClass?.FullName;
            if (kind == StratagemKind.SupportEAT17 || kind == StratagemKind.SupportMLS4X)
            {
                CompProperties sealedTubes = def.comps?.FirstOrDefault(p => p.compClass?.FullName == "SEAFHD2.CE.CompSealedLauncher");
                int tubes = kind == StratagemKind.SupportEAT17 ? 1 : 4;
                return verb == "SEAFHD2.CE.Verb_SealedLauncher" && def.Verbs.Count == 1 && def.Verbs[0].burstShotCount == 1
                    && sealedTubes?.GetType().GetField("tubes")?.GetValue(sealedTubes) is int actual && actual == tubes
                    && (kind != StratagemKind.SupportMLS4X || HasComp(def, "SEAFHD2.CE.CompLaserGuidance"));
            }
            if (kind == StratagemKind.SupportLAS99) return QuasarSupport.MatchesDefinition(def);
            if (kind == StratagemKind.SupportLAS98) return verb == "SEAFHD2.CE.Verb_ThermalCE"
                && HasComp(def, "SEAFHD2.Core.CompThermalWeapon") && HasComp(def, "SEAFHD2.CE.CompSustainedBeam");
            if (kind == StratagemKind.SupportARC3) return verb == "SEAFHD2.CE.Verb_ArcCE" && HasComp(def, "SEAFHD2.CE.CompEnergyDischarge");
            if (kind == StratagemKind.SupportFLAM40) return verb == "SEAFHD2.CE.Verb_FlamethrowerVanilla";
            return def.Verbs?.Count == 1 && def.Verbs[0].verbClass == typeof(Verb_Shoot);
        }
        static bool TryResolve(StratagemKind kind, out ThingDef weapon, out string reason)
        {
            weapon = null; reason = null;
            Profile profile = For(kind);
            if (profile == null) reason = "This support weapon is unavailable in the native backend.";
            else if (!LiteActive) reason = "Support-weapon purchases require optional SEAF Weapons LITE.";
            else
            {
                weapon = DefDatabase<ThingDef>.GetNamedSilentFail(profile.weapon);
                if (weapon == null || !string.Equals(weapon.modContentPack?.PackageIdPlayerFacing, LitePackageId, StringComparison.OrdinalIgnoreCase))
                    reason = "The purchased SEAF Weapons LITE weapon definition is unavailable.";
                else if (!DefinitionMatches(weapon, kind)) reason = "The native weapon definition differs from its delivery profile.";
            }
            return reason == null;
        }
        public static bool Available(out string reason) => Available(StratagemKind.SupportMG43, out reason);
        public static bool Available(StratagemKind kind, out string reason) => TryResolve(kind, out _, out reason);
        public static bool ValidateManifest(EquipmentManifest manifest, out string reason)
        {
            Profile profile = manifest == null ? null : For(manifest.kind);
            reason = null;
            if (manifest == null || profile == null || manifest.bundleRevision != NativeBundleRevision
                || manifest.weaponDefName != profile.weapon || !string.IsNullOrEmpty(manifest.ammoDefName)
                || !string.IsNullOrEmpty(manifest.ammoSetDefName) || !string.IsNullOrEmpty(manifest.supplyDefName)
                || manifest.magazineSize != 0 || manifest.resupplyAmmoCount != 0 || manifest.supplyCount != 0
                || manifest.entries != null || manifest.deliveryCount != (manifest.kind == StratagemKind.SupportEAT17 ? 2 : 1)
                || manifest.quality != QualityCategory.Normal || manifest.condition != 1f || manifest.quotedInclusionCost <= 0)
                reason = "The saved native support bundle is unsupported and remains preserved without spending a charge.";
            else return TryResolve(manifest.kind, out _, out reason);
            return false;
        }
        public static bool MissingDefinitions(EquipmentManifest manifest)
            => manifest != null && DefDatabase<ThingDef>.GetNamedSilentFail(manifest.weaponDefName) == null;
        public static bool ValidateWeapon(Thing weapon, EquipmentManifest manifest, out string reason)
        {
            if (!ValidateManifest(manifest, out reason)) return false;
            if (weapon?.def?.defName != manifest.weaponDefName || !(weapon is ThingWithComps equipped))
            { reason = "The physical weapon differs from its purchased bundle."; return false; }
            if (manifest.kind == StratagemKind.SupportLAS99 && !QuasarSupport.FreshWeapon(equipped))
            { reason = "The new Quasar Cannon is missing its ready charge mechanism."; return false; }
            if (manifest.kind == StratagemKind.SupportEAT17 || manifest.kind == StratagemKind.SupportMLS4X)
            {
                ThingComp tubes = equipped.AllComps.FirstOrDefault(c => c.GetType().FullName == "SEAFHD2.CE.CompSealedLauncher");
                int expected = manifest.kind == StratagemKind.SupportEAT17 ? 1 : 4;
                if (!(tubes?.GetType().GetProperty("RemainingTubes")?.GetValue(tubes, null) is int count) || count != expected)
                { reason = "The new native launcher does not own its complete sealed tubes."; return false; }
            }
            return true;
        }
        public static bool InitializeNewWeapon(Thing weapon, EquipmentManifest manifest, out string reason)
            => ValidateWeapon(weapon, manifest, out reason);
        public static bool TrySnapshot(out EquipmentManifest manifest, out string reason) => TrySnapshot(StratagemKind.SupportMG43, out manifest, out reason);
        public static bool TrySnapshot(StratagemKind kind, out EquipmentManifest manifest, out string reason)
        {
            manifest = null;
            if (!TryResolve(kind, out ThingDef weapon, out reason)) return false;
            Thing reference = null;
            try
            {
                if (kind != StratagemKind.SupportCQC1)
                {
                    reference = ThingMaker.MakeThing(weapon);
                    reference.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
                    if (reference.def.useHitPoints) reference.HitPoints = reference.MaxHitPoints;
                }
                var candidate = new EquipmentManifest { bundleRevision = NativeBundleRevision, kind = kind,
                    weaponDefName = weapon.defName, ammoDefName = null, ammoSetDefName = null, supplyDefName = null,
                    magazineSize = 0, resupplyAmmoCount = 0, supplyCount = 0,
                    deliveryCount = kind == StratagemKind.SupportEAT17 ? 2 : 1, quotedInclusionCost = 1 };
                if (reference != null && !ValidateWeapon(reference, candidate, out reason)) return false;
                float value = reference == null ? weapon.GetStatValueAbstract(StatDefOf.MarketValue) : reference.MarketValue;
                if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0 || value > int.MaxValue / 2f)
                { reason = "The support weapon has no valid native market-value quote."; return false; }
                candidate.quotedInclusionCost = Mathf.CeilToInt(value * 1.5f); manifest = candidate; return true;
            }
            catch (Exception error) { reason = "Native support preparation failed: " + error.Message; return false; }
            finally { if (reference != null && !reference.Destroyed) reference.Destroy(DestroyMode.Vanish); }
        }
        public static bool TryInclusionCost(out int cost, out string reason) => TryInclusionCost(StratagemKind.SupportMG43, out cost, out reason);
        public static bool TryInclusionCost(StratagemKind kind, out int cost, out string reason)
        { bool result = TrySnapshot(kind, out EquipmentManifest manifest, out reason); cost = manifest?.quotedInclusionCost ?? 0; return result; }
        public static bool ValidateForCall(EquipmentManifest manifest, out string reason) => ValidateManifest(manifest, out reason);
        public static bool CallAllowed(ContractRecord contract, StratagemKind kind, out string reason)
        {
            reason = null;
            if (IsResupply(kind)) reason = "Native support weapons have no ammunition, fuel or heat-sink resupply allowance.";
            else if (contract?.loadout?.Contains(kind) != true) reason = "This contract has no purchased support allowance.";
            else if (WeaponSpent(contract, kind)) reason = "This weapon delivery charge has been used for this hire.";
            else return ValidateManifest(ManifestFor(contract, kind), out reason);
            return false;
        }
    }
}
