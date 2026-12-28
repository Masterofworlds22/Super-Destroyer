using System;
using System.Collections.Generic;
using System.Linq;
using CombatExtended;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Keep revision-one MG-43 defaults for omitted legacy save fields.
    // Paid manifests are deep-cloned; loading never expands a purchased bundle.
    public sealed class EquipmentManifest : IExposable
    {
        public string weaponDefName = EquipmentCatalogue.WeaponDefName, ammoDefName = EquipmentCatalogue.AmmoDefName;
        public int magazineSize = 175, resupplyAmmoCount = 350, bundleRevision = 1, quotedInclusionCost;
        public QualityCategory quality = QualityCategory.Normal;
        public float condition = 1f;
        public StratagemKind kind = StratagemKind.SupportMG43;
        public string ammoSetDefName, supplyDefName;
        public int supplyCount;
        public int deliveryCount = 1;
        public List<EquipmentManifest> entries;
        public EquipmentManifest Clone() { EquipmentManifest copy = (EquipmentManifest)MemberwiseClone(); copy.entries = entries?.Select(e => e?.Clone()).ToList(); return copy; }
        public void ExposeData()
        {
            Scribe_Values.Look(ref weaponDefName, "weaponDefName", EquipmentCatalogue.WeaponDefName);
            Scribe_Values.Look(ref ammoDefName, "ammoDefName", EquipmentCatalogue.AmmoDefName);
            Scribe_Values.Look(ref magazineSize, "magazineSize", 175); Scribe_Values.Look(ref resupplyAmmoCount, "resupplyAmmoCount", 350);
            Scribe_Values.Look(ref bundleRevision, "bundleRevision", 1); Scribe_Values.Look(ref quotedInclusionCost, "quotedInclusionCost");
            Scribe_Values.Look(ref quality, "quality", QualityCategory.Normal); Scribe_Values.Look(ref condition, "condition", 1f);
            Scribe_Values.Look(ref kind, "kind", StratagemKind.SupportMG43); Scribe_Values.Look(ref ammoSetDefName, "ammoSetDefName");
            Scribe_Values.Look(ref supplyDefName, "supplyDefName"); Scribe_Values.Look(ref supplyCount, "supplyCount");
            Scribe_Values.Look(ref deliveryCount, "deliveryCount", 1);
            Scribe_Collections.Look(ref entries, "entries", LookMode.Deep);
        }
    }
    public static class EquipmentCatalogue
    {
        public const string LitePackageId = "seaf.helldivers2.lite";
        // Original public API remains available to legacy native fixtures.
        public const string WeaponDefName = "SEAFHD2_Weapon_MG_43_Gun", AmmoDefName = "SEAFHD2_Ammo_8x60_AP", AmmoSetDefName = "SEAFHD2_AmmoSet_8x60";
        sealed class Profile { public StratagemKind kind; public string weapon, ammo, ammoSet, supply; public int magazine, spares, supplyCount; }
        static Profile Magazine(StratagemKind kind, string weapon, string ammo, string set, int size, int spareCount) => new Profile {
            kind = kind, weapon = "SEAFHD2_Weapon_" + weapon + "_Gun", ammo = "SEAFHD2_Ammo_" + ammo,
            ammoSet = "SEAFHD2_AmmoSet_" + set, magazine = size, spares = spareCount };
        static Profile Sealed(StratagemKind kind, string weapon, string supply = null, int count = 0) => new Profile {
            kind = kind, weapon = "SEAFHD2_Weapon_" + weapon + "_Gun", supply = supply, supplyCount = count };
        // Authored reserve counts are explicit quantities, independent of weapon
        // magazine size. They are frozen into the purchased manifest below.
        static readonly Profile[] profiles = {
            Magazine(StratagemKind.SupportMG43, "MG_43", "8x60_AP", "8x60", 175, 525),
            Magazine(StratagemKind.SupportGR8, "GR_8", "85mm_recoilless_HEAT", "85mm_recoilless", 1, 5),
            Sealed(StratagemKind.SupportEAT17, "EAT_17"),
            Magazine(StratagemKind.SupportAC8, "AC_8", "20mm_autocannon_AP_HE", "20mm_autocannon", 10, 50),
            Magazine(StratagemKind.SupportAPW1, "APW_1", "12_5x100_AP", "12_5x100", 7, 56),
            Sealed(StratagemKind.SupportLAS98, "LAS_98", "SEAFHD2_Supply_LAS_98_Sink", 2),
            Magazine(StratagemKind.SupportGL21, "GL_21", "40mm_heat_HE", "40mm_heat", 10, 30),
            Magazine(StratagemKind.SupportMG206, "MG_206", "12_5x100_AP", "12_5x100", 100, 200),
            Magazine(StratagemKind.SupportFLAM40, "FLAM_40", "FLAM_40_Fuel", "flam40_fuel", 100, 500),
            Sealed(StratagemKind.SupportARC3, "ARC_3"),
            Sealed(StratagemKind.SupportLAS99, "LAS_99"),
            Magazine(StratagemKind.SupportM105, "M_105", "55x50_AP", "55x50", 250, 750),
            new Profile { kind = StratagemKind.SupportCQC1, weapon = "SEAFHD2_Melee_CQC_1_Def" },
            Sealed(StratagemKind.SupportMLS4X, "MLS_4X") };
        public static readonly IReadOnlyList<StratagemKind> WeaponKinds = Array.AsReadOnly(profiles.Select(p => p.kind).ToArray());
        sealed class Preview { public Game game; public ThingDef weapon; public AmmoDef ammo; public int tick, cost; }
        static readonly Dictionary<StratagemKind, Preview> previews = new Dictionary<StratagemKind, Preview>();
        static Profile For(StratagemKind kind) => profiles.FirstOrDefault(p => p.kind == kind);
        public static bool IsWeapon(StratagemKind kind) => For(kind) != null;
        public static bool IsRepeatableWeapon(StratagemKind kind) => kind == StratagemKind.SupportCQC1;
        public static bool IsResupply(StratagemKind kind) => kind == StratagemKind.Resupply || WeaponForResupply(kind) != StratagemKind.Activate;
        public static bool IsSupplyCall(StratagemKind kind) => IsResupply(kind);
        public static bool IsEquipment(StratagemKind kind) => IsWeapon(kind) || IsResupply(kind);
        public static StratagemKind WeaponForResupply(StratagemKind kind)
        {
            switch (kind)
            {
                case StratagemKind.ResupplyMG43: return StratagemKind.SupportMG43;
                case StratagemKind.ResupplyGR8: return StratagemKind.SupportGR8;
                case StratagemKind.ResupplyAC8: return StratagemKind.SupportAC8;
                case StratagemKind.ResupplyAPW1: return StratagemKind.SupportAPW1;
                case StratagemKind.ResupplyLAS98: return StratagemKind.SupportLAS98;
                case StratagemKind.ResupplyGL21: return StratagemKind.SupportGL21;
                case StratagemKind.ResupplyMG206: return StratagemKind.SupportMG206;
                case StratagemKind.ResupplyFLAM40: return StratagemKind.SupportFLAM40;
                case StratagemKind.ResupplyM105: return StratagemKind.SupportM105;
                default: return StratagemKind.Activate;
            }
        }
        public static StratagemKind ResupplyForWeapon(StratagemKind kind)
        {
            switch (kind)
            {
                case StratagemKind.SupportMG43: return StratagemKind.ResupplyMG43;
                case StratagemKind.SupportGR8: return StratagemKind.ResupplyGR8;
                case StratagemKind.SupportAC8: return StratagemKind.ResupplyAC8;
                case StratagemKind.SupportAPW1: return StratagemKind.ResupplyAPW1;
                case StratagemKind.SupportLAS98: return StratagemKind.ResupplyLAS98;
                case StratagemKind.SupportGL21: return StratagemKind.ResupplyGL21;
                case StratagemKind.SupportMG206: return StratagemKind.ResupplyMG206;
                case StratagemKind.SupportFLAM40: return StratagemKind.ResupplyFLAM40;
                case StratagemKind.SupportM105: return StratagemKind.ResupplyM105;
                default: return StratagemKind.Activate;
            }
        }
        public static bool LiteActive => LoadedModManager.RunningModsListForReading.Any(m => string.Equals(m.PackageId, LitePackageId, StringComparison.OrdinalIgnoreCase));
        public static bool HasResupply(StratagemKind kind) { Profile p = For(kind); return p != null && (p.spares > 0 || p.supplyCount > 0); }
        public static EquipmentManifest ManifestFor(ContractRecord contract, StratagemKind kind) => contract?.equipmentManifests?.FirstOrDefault(m => m != null && m.kind == kind)
            ?? (kind == StratagemKind.SupportMG43 ? contract?.equipment : null);
        public static bool WeaponSpent(ContractRecord contract, StratagemKind kind) => contract != null && !IsRepeatableWeapon(kind) &&
            ((kind == StratagemKind.SupportMG43 && contract.weaponCallSpent) || contract.weaponCallsSpent?.Contains(kind) == true);
        public static void MarkWeaponSpent(ContractRecord contract, StratagemKind kind)
        {
            if (contract == null || !IsWeapon(kind) || IsRepeatableWeapon(kind)) return;
            contract.weaponCallsSpent = contract.weaponCallsSpent ?? new List<StratagemKind>();
            if (!contract.weaponCallsSpent.Contains(kind)) contract.weaponCallsSpent.Add(kind);
            if (kind == StratagemKind.SupportMG43) contract.weaponCallSpent = true;
        }
        // Generic Resupply9 belongs only to already-paid legacy contracts. New
        // contracts expose one matching allowance immediately after each gun.
        public static EquipmentManifest ResupplyManifest(ContractRecord contract) => contract == null || contract.perWeaponResupply ? null : contract.equipmentResupply
            ?? (contract.equipment?.bundleRevision == 1 && contract.loadout?.Contains(StratagemKind.SupportMG43) == true ? contract.equipment : null);
        public static EquipmentManifest ManifestForCall(ContractRecord contract, StratagemKind kind)
        {
            if (kind == StratagemKind.Resupply) return ResupplyManifest(contract);
            if (!IsResupply(kind)) return ManifestFor(contract, kind);
            StratagemKind weapon = WeaponForResupply(kind);
            return contract?.perWeaponResupply == true && contract.loadout?.Contains(weapon) == true ? ManifestFor(contract, weapon) : null;
        }
        public static bool ResupplySpent(ContractRecord contract, StratagemKind kind) => contract != null
            && (kind == StratagemKind.Resupply ? contract.resupplyCallSpent : contract.resupplyCallsSpent?.Contains(kind) == true);
        public static void MarkResupplySpent(ContractRecord contract, StratagemKind kind)
        {
            if (contract == null || !IsResupply(kind)) return;
            if (kind == StratagemKind.Resupply) { contract.resupplyCallSpent = true; return; }
            contract.resupplyCallsSpent = contract.resupplyCallsSpent ?? new List<StratagemKind>();
            if (!contract.resupplyCallsSpent.Contains(kind)) contract.resupplyCallsSpent.Add(kind);
        }
        public static IEnumerable<StratagemKind> ResupplyKinds(ContractRecord contract)
        {
            if (contract == null) yield break;
            if (!contract.perWeaponResupply) { if (ResupplyManifest(contract) != null) yield return StratagemKind.Resupply; yield break; }
            foreach (StratagemKind weapon in (contract.loadout ?? new List<StratagemKind>()).Distinct())
            {
                StratagemKind supply = ResupplyForWeapon(weapon);
                EquipmentManifest saved = ManifestFor(contract, weapon);
                if (supply != StratagemKind.Activate && saved != null && (saved.resupplyAmmoCount > 0 || saved.supplyCount > 0)) yield return supply;
            }
        }
        public static IEnumerable<StratagemKind> CommandKinds(ContractRecord contract)
        {
            if (contract == null) yield break;
            HashSet<StratagemKind> supplies = new HashSet<StratagemKind>(ResupplyKinds(contract));
            foreach (StratagemKind weapon in (contract.loadout ?? new List<StratagemKind>()).Distinct())
            {
                yield return weapon;
                StratagemKind supply = ResupplyForWeapon(weapon);
                if (contract.perWeaponResupply && supplies.Contains(supply)) yield return supply;
            }
            if (!contract.perWeaponResupply && supplies.Contains(StratagemKind.Resupply)) yield return StratagemKind.Resupply;
        }
        public static EquipmentManifest CreateResupplyManifest(IEnumerable<EquipmentManifest> paid)
        {
            List<EquipmentManifest> resources = paid?.Where(m => m != null && (m.resupplyAmmoCount > 0 || m.supplyCount > 0)).Select(m => m.Clone()).ToList();
            return resources == null || resources.Count == 0 ? null : new EquipmentManifest {
                bundleRevision = 2, kind = StratagemKind.Resupply, weaponDefName = null, ammoDefName = null, magazineSize = 0, resupplyAmmoCount = 0, entries = resources };
        }
        public static bool Eligible(ContractRecord contract) => ResupplyKinds(contract).Any();
        public static bool Available(out string reason) => Available(StratagemKind.SupportMG43, out reason);
        public static bool Available(StratagemKind kind, out string reason) => TryResolve(For(kind), true, out _, out _, out reason);
        static bool TryResolve(Profile p, bool requireLite, out ThingDef weapon, out AmmoDef ammo, out string reason)
        {
            weapon = null; ammo = null; reason = null;
            if (p == null) reason = "This support weapon has no qualified delivery profile.";
            else if (requireLite && !LiteActive) reason = "Support-weapon purchases require optional SEAF Weapons LITE.";
            else
            {
                weapon = DefDatabase<ThingDef>.GetNamedSilentFail(p.weapon);
                if (weapon == null) reason = "The selected SEAF Weapons LITE weapon definition is unavailable.";
                else if (p.magazine > 0)
                {
                    ammo = DefDatabase<AmmoDef>.GetNamedSilentFail(p.ammo);
                    CompProperties_AmmoUser props = weapon.GetCompProperties<CompProperties_AmmoUser>(); AmmoDef resolved = ammo;
                    if (ammo == null || props?.ammoSet?.defName != p.ammoSet || props.ammoSet.ammoTypes == null || !props.ammoSet.ammoTypes.Any(link => link.ammo == resolved))
                        reason = "The weapon does not accept its purchased exact ammunition profile.";
                    else if (props.magazineSize != p.magazine) reason = "The weapon's magazine differs from the purchased support profile.";
                    else if (Controller.settings == null) reason = "Combat Extended ammunition settings are not initialized.";
                    else if (Controller.settings.GenericAmmo) reason = "Exact support ammunition requires Generic Ammo disabled.";
                    else if (!AmmoUtility.IsAmmoSystemActive(props.ammoSet)) reason = "This magazine support requires Combat Extended ammunition enabled.";
                }
                // Commando's native AmmoUser owns four sealed tubes without an
                // AmmoSet. It is not a physical-ammunition magazine profile.
                else if (weapon.GetCompProperties<CompProperties_AmmoUser>() != null && p.kind != StratagemKind.SupportMLS4X) reason = "The sealed or thermal weapon has an unexpected ammunition component.";
                else if (!SpecialDefinition(weapon, p.kind)) reason = p.kind == StratagemKind.SupportCQC1
                    ? "The Flag is missing its qualified melee owner, protection component or Hellpod-impact API."
                    : "The sealed or thermal weapon is missing its qualified runtime owner or firing verb.";
                if (reason == null && p.supplyCount > 0 && DefDatabase<ThingDef>.GetNamedSilentFail(p.supply) == null) reason = "The weapon's purchased replacement supply definition is unavailable.";
            }
            return reason == null;
        }
        static bool HasComp(ThingDef def, string fullName) => def.comps?.Any(props => props.compClass?.FullName == fullName) == true;
        static bool SpecialDefinition(ThingDef def, StratagemKind kind)
        {
            if (kind == StratagemKind.SupportCQC1)
            {
                CompProperties melee = def.comps?.FirstOrDefault(props => props.compClass?.FullName == "SEAFHD2.CE.CompFullMelee");
                Type type = melee?.GetType();
                return def.defName == "SEAFHD2_Melee_CQC_1_Def" && def.IsMeleeWeapon && def.equipmentType == EquipmentType.Primary
                    && def.thingClass != null && typeof(ThingWithComps).IsAssignableFrom(def.thingClass) && def.stackLimit == 1
                    && type?.FullName == "SEAFHD2.CE.CompProperties_FullMelee"
                    && def.comps.Count(props => props.compClass?.FullName == "SEAFHD2.CE.CompFullMelee") == 1
                    && def.comps.Count(props => props.compClass?.FullName == "SEAFHD2.CE.CompOneTrueFlagProtection") == 1
                    && type.GetField("powered")?.GetValue(melee) is bool powered && !powered
                    && type.GetField("breachingHammer")?.GetValue(melee) is bool breaching && !breaching
                    && type.GetField("canPlantFlag")?.GetValue(melee) is bool plant && plant
                    && type.GetField("chargeDef") != null && type.GetField("chargeDef").GetValue(melee) == null
                    && OneTrueFlagSupport.ProtectionAvailable;
            }
            string verb = def.Verbs?.FirstOrDefault()?.verbClass?.FullName;
            if (kind == StratagemKind.SupportMLS4X)
            {
                CompProperties_AmmoUser tubes = def.GetCompProperties<CompProperties_AmmoUser>();
                DefModExtension support = def.modExtensions?.FirstOrDefault(extension => extension.GetType().FullName == "SEAFHD2.CE.SupportWeaponProperties");
                return def.defName == "SEAFHD2_Weapon_MLS_4X_Gun" && def.equipmentType == EquipmentType.Primary
                    && verb == "SEAFHD2.CE.Verb_DisposableLauncherCE" && def.Verbs.Count == 1
                    && def.Verbs[0].burstShotCount == 1 && def.Verbs[0].range == 80f
                    // LITE .45 removes the old five-cell targeting gate. Both
                    // known policies retain the same sealed four-tube delivery.
                    && (def.Verbs[0].minRange == 0f || def.Verbs[0].minRange == 5f)
                    && def.Verbs[0].defaultProjectile?.defName == "SEAFHD2_Projectile_MLS_4X_HEAT"
                    && def.Verbs[0].defaultProjectile.thingClass?.FullName == "SEAFHD2.CE.Projectile_GuidedMissileCE"
                    && tubes != null && tubes.magazineSize == 4 && tubes.ammoSet == null && tubes.reloadTime == 0f
                    && def.comps.Count(props => props.compClass == typeof(CompAmmoUser)) == 1
                    && def.comps.Count(props => props.compClass?.FullName == "SEAFHD2.CE.CompDisposableLauncher") == 1
                    && def.comps.Count(props => props.compClass?.FullName == "SEAFHD2.CE.CompLaserGuidance") == 1
                    && support?.GetType().GetField("disposable")?.GetValue(support) is bool disposable && disposable;
            }
            if (kind == StratagemKind.SupportEAT17) return verb == "CombatExtended.Verb_ShootCEOneUse"
                && def.Verbs[0].burstShotCount == 1 && def.Verbs[0].defaultProjectile?.defName == "SEAFHD2_Projectile_EAT_17_HEAT";
            if (kind == StratagemKind.SupportARC3) return verb == "SEAFHD2.CE.Verb_ArcCE" && HasComp(def, "SEAFHD2.CE.CompEnergyDischarge");
            if (kind == StratagemKind.SupportLAS98)
            {
                CompProperties thermal = def.comps?.FirstOrDefault(props => props.compClass?.FullName == "SEAFHD2.Core.CompThermalWeapon");
                return verb == "SEAFHD2.CE.Verb_ThermalCE" && thermal != null
                    && thermal.GetType().GetField("sinkDefName")?.GetValue(thermal) as string == "SEAFHD2_Supply_LAS_98_Sink"
                    && HasComp(def, "SEAFHD2.CE.CompEnergyDischarge") && HasComp(def, "SEAFHD2.CE.CompSustainedBeam");
            }
            if (kind == StratagemKind.SupportLAS99) return QuasarSupport.MatchesDefinition(def);
            return true;
        }
        static bool SpecialNewWeapon(Thing weapon, StratagemKind kind)
        {
            ThingWithComps equipped = weapon as ThingWithComps;
            if (equipped == null || !SpecialDefinition(weapon.def, kind)) return false;
            if (kind == StratagemKind.SupportCQC1)
                return equipped.AllComps.Count(comp => comp.GetType().FullName == "SEAFHD2.CE.CompFullMelee") == 1
                    && equipped.AllComps.Count(comp => comp.GetType().FullName == "SEAFHD2.CE.CompOneTrueFlagProtection") == 1;
            if (kind == StratagemKind.SupportMLS4X)
            {
                CompAmmoUser tubes = equipped.TryGetComp<CompAmmoUser>();
                ThingComp guidance = equipped.AllComps.FirstOrDefault(comp => comp.GetType().FullName == "SEAFHD2.CE.CompLaserGuidance");
                // Validate only newly made reference/delivery items. The LITE
                // PostPostMake owner initializes tubes; SD never refills them.
                return tubes != null && tubes.MagSize == 4 && tubes.CurMagCount == 4 && tubes.CurAmmoSet == null && !tubes.UseAmmo
                    && equipped.TryGetComp<CompEquippable>()?.PrimaryVerb?.GetType().FullName == "SEAFHD2.CE.Verb_DisposableLauncherCE"
                    && equipped.AllComps.Count(comp => comp.GetType().FullName == "SEAFHD2.CE.CompDisposableLauncher") == 1
                    && equipped.AllComps.Count(comp => comp.GetType().FullName == "SEAFHD2.CE.CompLaserGuidance") == 1
                    && guidance?.GetType().GetField("Enabled")?.GetValue(guidance) is bool enabled && enabled
                    && guidance.GetType().GetField("DesignationTarget")?.GetValue(guidance) is LocalTargetInfo target && !target.IsValid;
            }
            if (kind == StratagemKind.SupportEAT17) return equipped.TryGetComp<CompEquippable>()?.PrimaryVerb?.GetType().FullName == "CombatExtended.Verb_ShootCEOneUse";
            if (kind == StratagemKind.SupportARC3) return equipped.AllComps.Any(comp => comp.GetType().FullName == "SEAFHD2.CE.CompEnergyDischarge");
            if (kind == StratagemKind.SupportLAS98)
            {
                ThingComp thermal = equipped.AllComps.FirstOrDefault(comp => comp.GetType().FullName == "SEAFHD2.Core.CompThermalWeapon");
                object state = thermal?.GetType().GetProperty("State")?.GetValue(thermal, null);
                return state != null && state.GetType().GetField("InstalledSink")?.GetValue(state) is bool installed && installed
                    && state.GetType().GetField("Burned")?.GetValue(state) is bool burned && !burned
                    && state.GetType().GetField("Heat")?.GetValue(state) is float heat && heat == 0f
                    && state.GetType().GetField("ActiveReplacement")?.GetValue(state) is long replacement && replacement == 0
                    && equipped.AllComps.Any(comp => comp.GetType().FullName == "SEAFHD2.CE.CompEnergyDischarge")
                    && equipped.AllComps.Any(comp => comp.GetType().FullName == "SEAFHD2.CE.CompSustainedBeam");
            }
            if (kind == StratagemKind.SupportLAS99) return QuasarSupport.FreshWeapon(equipped);
            return true;
        }
        static bool Matches(EquipmentManifest m, Profile p) => p != null && m.weaponDefName == p.weapon && m.ammoDefName == p.ammo && m.ammoSetDefName == p.ammoSet
            && m.magazineSize == p.magazine && m.resupplyAmmoCount == p.spares && m.supplyDefName == p.supply && m.supplyCount == p.supplyCount;
        public static bool ValidateManifest(EquipmentManifest manifest, out string reason)
        {
            reason = null;
            if (manifest == null) reason = "This contract has no saved support manifest.";
            else if (manifest.bundleRevision == 2 && manifest.kind == StratagemKind.Resupply)
            {
                if (manifest.entries == null || manifest.entries.Count == 0 || manifest.entries.Count > 4
                    || manifest.entries.Any(e => e == null || !IsWeapon(e.kind) || (e.resupplyAmmoCount <= 0 && e.supplyCount <= 0))
                    || manifest.entries.Select(e => e.kind).Distinct().Count() != manifest.entries.Count) reason = "The saved aggregate supply manifest is unsupported and has been preserved.";
                else foreach (EquipmentManifest entry in manifest.entries) if (!ValidateManifest(entry, out reason)) return false;
            }
            else if (manifest.bundleRevision == 1)
            {
                if (manifest.kind != StratagemKind.SupportMG43 || manifest.weaponDefName != WeaponDefName || manifest.ammoDefName != AmmoDefName
                    || manifest.magazineSize != 175 || manifest.resupplyAmmoCount != 350 || manifest.quality != QualityCategory.Normal
                    || manifest.condition != 1f || manifest.quotedInclusionCost <= 0 || manifest.entries != null || manifest.deliveryCount != 1) reason = "The saved legacy MG-43 bundle is unsupported and has been preserved.";
                else return TryResolve(For(StratagemKind.SupportMG43), false, out _, out _, out reason);
            }
            else if ((manifest.bundleRevision != 2 && manifest.bundleRevision != 3) || !Matches(manifest, For(manifest.kind)) || manifest.entries != null
                || manifest.deliveryCount != (manifest.bundleRevision == 3 && manifest.kind == StratagemKind.SupportEAT17 ? 2 : 1)
                || manifest.quality != QualityCategory.Normal || manifest.condition != 1f || manifest.quotedInclusionCost <= 0) reason = "The saved support bundle is unsupported and has been preserved without spending a charge.";
            else return TryResolve(For(manifest.kind), true, out _, out _, out reason);
            return reason == null;
        }
        public static bool ValidateWeapon(Thing weapon, EquipmentManifest manifest, out string reason)
        {
            if (!ValidateManifest(manifest, out reason)) return false;
            if (manifest.kind == StratagemKind.Resupply || weapon?.def.defName != manifest.weaponDefName) { reason = "The generated weapon differs from its purchased manifest."; return false; }
            CompAmmoUser comp = weapon.TryGetComp<CompAmmoUser>();
            if (manifest.magazineSize == 0)
            {
                if ((comp == null || manifest.kind == StratagemKind.SupportMLS4X) && SpecialNewWeapon(weapon, manifest.kind)) return true;
                reason = manifest.kind == StratagemKind.SupportCQC1
                    ? "The generated Flag is missing its qualified melee or protection component."
                    : "The generated sealed or thermal weapon does not have its qualified new-item state."; return false;
            }
            string set = manifest.bundleRevision == 1 ? AmmoSetDefName : manifest.ammoSetDefName; AmmoDef ammo = DefDatabase<AmmoDef>.GetNamedSilentFail(manifest.ammoDefName);
            if (comp == null || !comp.UseAmmo || comp.MagSize != manifest.magazineSize || comp.CurAmmoSet?.defName != set || comp.CurAmmoSet.ammoTypes == null || !comp.CurAmmoSet.ammoTypes.Any(link => link.ammo == ammo))
            { reason = "The generated weapon does not match its purchased exact-ammunition magazine."; return false; }
            return true;
        }
        // Called only on new transient/reference guns, never an existing item.
        public static bool InitializeNewWeapon(Thing weapon, EquipmentManifest manifest, out string reason)
        {
            if (!ValidateWeapon(weapon, manifest, out reason)) return false;
            if (manifest.magazineSize == 0) return true;
            CompAmmoUser magazine = weapon.TryGetComp<CompAmmoUser>(); AmmoDef ammo = DefDatabase<AmmoDef>.GetNamed(manifest.ammoDefName);
            magazine.ResetAmmoCount(ammo);
            if (magazine.CurrentAmmo == ammo && magazine.CurMagCount == manifest.magazineSize) return true;
            reason = "The new weapon could not initialize its complete purchased magazine."; return false;
        }
        public static bool TrySnapshot(out EquipmentManifest manifest, out string reason) => TrySnapshot(StratagemKind.SupportMG43, out manifest, out reason);
        public static bool TrySnapshot(StratagemKind kind, out EquipmentManifest manifest, out string reason)
        {
            manifest = null; Profile p = For(kind);
            if (!TryResolve(p, true, out ThingDef def, out AmmoDef ammo, out reason)) return false;
            Thing reference = null;
            try
            {
                // Flag protection also covers unspawned items. Price its native
                // Normal/full-health abstract request without temporary Flags.
                if (kind != StratagemKind.SupportCQC1)
                {
                    reference = ThingMaker.MakeThing(def); reference.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
                    if (reference.def.useHitPoints) reference.HitPoints = reference.MaxHitPoints;
                }
                EquipmentManifest candidate = new EquipmentManifest { bundleRevision = 3, kind = kind, weaponDefName = p.weapon, ammoDefName = p.ammo,
                    ammoSetDefName = p.ammoSet, magazineSize = p.magazine, resupplyAmmoCount = p.spares, supplyDefName = p.supply, supplyCount = p.supplyCount,
                    deliveryCount = kind == StratagemKind.SupportEAT17 ? 2 : 1, quotedInclusionCost = 1 };
                if (kind != StratagemKind.SupportCQC1 && !InitializeNewWeapon(reference, candidate, out reason)) return false;
                float value = kind == StratagemKind.SupportCQC1 ? def.GetStatValueAbstract(StatDefOf.MarketValue) : reference.MarketValue;
                if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f || value > int.MaxValue / 2f) { reason = "The support weapon has no valid resolved weapon-value quote."; return false; }
                candidate.quotedInclusionCost = Mathf.CeilToInt(value * 1.5f); manifest = candidate;
                previews[kind] = new Preview { game = Current.Game, weapon = def, ammo = ammo, tick = SDService.Tick, cost = candidate.quotedInclusionCost }; return true;
            }
            catch (Exception e) { reason = "Support weapon validation failed: " + e.Message; return false; }
            finally { if (reference != null && !reference.Destroyed) reference.Destroy(DestroyMode.Vanish); }
        }
        public static bool TryInclusionCost(out int cost, out string reason) => TryInclusionCost(StratagemKind.SupportMG43, out cost, out reason);
        public static bool TryInclusionCost(StratagemKind kind, out int cost, out string reason)
        {
            cost = 0; if (!TryResolve(For(kind), true, out ThingDef def, out AmmoDef ammo, out reason)) return false;
            if (previews.TryGetValue(kind, out Preview preview) && preview.game == Current.Game && preview.weapon == def && preview.ammo == ammo && preview.cost > 0 && SDService.Tick >= preview.tick && SDService.Tick - preview.tick < 60)
            { cost = preview.cost; return true; }
            if (!TrySnapshot(kind, out EquipmentManifest manifest, out reason)) return false; cost = manifest.quotedInclusionCost; return true;
        }
        public static bool CallAllowed(ContractRecord contract, StratagemKind kind, out string reason)
        {
            reason = null; EquipmentManifest manifest = ManifestForCall(contract, kind);
            if (!IsEquipment(kind)) reason = "This is not an equipment support call.";
            else if (manifest == null || (IsWeapon(kind) && (contract?.loadout?.Contains(kind) != true || manifest.kind != kind))) reason = "This contract has no purchased allowance for this support.";
            else if (IsResupply(kind) && !ResupplyKinds(contract).Contains(kind)) reason = "This contract has no purchased resupply allowance for this weapon.";
            else if (IsResupply(kind) && kind != StratagemKind.Resupply && (manifest.kind != WeaponForResupply(kind) || (manifest.resupplyAmmoCount <= 0 && manifest.supplyCount <= 0))) reason = "The saved resupply does not match its purchased weapon.";
            else if (IsWeapon(kind) && !IsRepeatableWeapon(kind) && WeaponSpent(contract, kind)) reason = "This weapon delivery charge has been used for this hire.";
            else if (IsResupply(kind) && ResupplySpent(contract, kind)) reason = "This resupply charge has been used for this hire.";
            else return ValidateManifest(manifest, out reason);
            return false;
        }
        public static bool ValidateForCall(EquipmentManifest manifest, out string reason)
        {
            if (!ValidateManifest(manifest, out reason)) return false;
            if (manifest.kind == StratagemKind.Resupply) { foreach (EquipmentManifest entry in manifest.entries) if (!ValidateForCall(entry, out reason)) return false; return true; }
            // Manifest validation already checks the exact Flag definition and
            // protection API. Validate live comps on the real delivery item.
            if (manifest.kind == StratagemKind.SupportCQC1) return true;
            Thing reference = null;
            try { reference = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(manifest.weaponDefName)); reference.TryGetComp<CompQuality>()?.SetQuality(manifest.quality, ArtGenerationContext.Colony); if (reference.def.useHitPoints) reference.HitPoints = reference.MaxHitPoints; return InitializeNewWeapon(reference, manifest, out reason); }
            catch (Exception error) { reason = "The paid support bundle is unavailable: " + error.Message; return false; }
            finally { if (reference != null && !reference.Destroyed) reference.Destroy(DestroyMode.Vanish); }
        }
        public static bool MissingDefinitions(EquipmentManifest manifest)
        {
            if (manifest == null) return false;
            if (manifest.kind == StratagemKind.Resupply) return manifest.entries == null || manifest.entries.Any(MissingDefinitions);
            return DefDatabase<ThingDef>.GetNamedSilentFail(manifest.weaponDefName) == null || (!string.IsNullOrEmpty(manifest.ammoDefName) && DefDatabase<ThingDef>.GetNamedSilentFail(manifest.ammoDefName) == null)
                || (!string.IsNullOrEmpty(manifest.supplyDefName) && DefDatabase<ThingDef>.GetNamedSilentFail(manifest.supplyDefName) == null);
        }
        public static IEnumerable<KeyValuePair<string, int>> SupplyItems(EquipmentManifest manifest)
        {
            if (manifest == null) yield break;
            if (manifest.kind == StratagemKind.Resupply) { foreach (EquipmentManifest entry in manifest.entries ?? new List<EquipmentManifest>()) foreach (KeyValuePair<string, int> item in SupplyItems(entry)) yield return item; yield break; }
            if (manifest.resupplyAmmoCount > 0 && !string.IsNullOrEmpty(manifest.ammoDefName)) yield return new KeyValuePair<string, int>(manifest.ammoDefName, manifest.resupplyAmmoCount);
            if (manifest.supplyCount > 0 && !string.IsNullOrEmpty(manifest.supplyDefName)) yield return new KeyValuePair<string, int>(manifest.supplyDefName, manifest.supplyCount);
        }
    }
}
