using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Vanilla and CE draw the same racks, payloads and LITE graphics.
    public static partial class EquipmentPresentation
    {
        const float WeaponSize = 3.1065990924835205f * .925925926f;
        const float RackSize = 2.4227120876312256f * .925925926f;
        const float PackSize = .7317176461219788f * .925925926f;
        static readonly Vector2 WeaponRoot = new Vector2(.4999999702f, .6870214939f);
        static readonly Vector2 RackRoot = new Vector2(.5f, .6879160702f);
        static readonly Vector2 PackRoot = new Vector2(.5f, .6096848845f);
        static readonly Dictionary<Material, Material> weaponMaterials = new Dictionary<Material, Material>();
        static readonly Dictionary<ThingDef, Material> hologramMaterials = new Dictionary<ThingDef, Material>();
        static readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        public static int RackDraws, PayloadDraws, CapDraws, HologramDraws;
        public static int FlagDraws;
        public static event Action<Thing_SDSentryDelivery, float, float> FlagDrawn;

        static void RackLayer(Thing_SDSentryDelivery pod, Vector3 well, Material material, float lift,
            float size, Vector2 root, float bottom = 0, float offsetX = 0)
        {
            Vector2 center = new Vector2(offsetX + (.5f - root.x) * size, (root.y - .5f) * size - lift);
            HellpodAperture.Draw(pod.Art, material, properties, well, center, Vector2.right * size, Vector2.up * size, bottom: bottom);
        }

        static Material WeaponMaterial(Thing thing)
        {
            Material original = thing?.Graphic?.MatSingle;
            if (original == null) return null;
            if (weaponMaterials.TryGetValue(original, out Material cached)) return cached;
            cached = new Material(original) { name = "SD_RackWeapon_" + original.name, renderQueue = 2993 };
            weaponMaterials[original] = cached; return cached;
        }
        public static ThingDef HologramWeapon(Thing_SDSentryDelivery pod)
        {
            if (pod == null || !EquipmentCatalogue.IsResupply(pod.kind) || pod.kind == StratagemKind.Resupply
                || pod.equipmentManifest == null || EquipmentCatalogue.WeaponForResupply(pod.kind) != pod.equipmentManifest.kind)
                return null;
            return DefDatabase<ThingDef>.GetNamedSilentFail(pod.equipmentManifest.weaponDefName);
        }
        public static bool HologramVisible(Thing_SDSentryDelivery pod) => HologramWeapon(pod) != null
            && pod.impactSucceeded && pod.lidEjected && pod.EquipmentEmergence > .001f && pod.Opacity > .001f
            && pod.EquipmentPayloadsInRack.OfType<Thing_SDSupplyPack>().Any(pack => pack.initialized && !pack.spent
                && !pack.contentsUnavailable && pack.RemainingAmmoCount > 0);
        static Material HologramMaterial(ThingDef weapon)
        {
            if (weapon == null) return null;
            if (hologramMaterials.TryGetValue(weapon, out Material cached)) return cached;
            Texture texture = weapon.graphicData?.Graphic?.MatSingle?.mainTexture;
            if (texture == null) return null;
            // A separately owned emissive transparent material leaves the
            // source gun's shared graphic and the normal world item untouched.
            cached = new Material(ShaderDatabase.TransparentPostLight) { name = "SD_SupplyHologram_" + weapon.defName,
                mainTexture = texture, color = Color.white, renderQueue = 3055 };
            hologramMaterials[weapon] = cached; return cached;
        }
        static void DrawHologram(Thing_SDSentryDelivery pod, Vector3 well)
        {
            if (!HologramVisible(pod)) return;
            Material material = HologramMaterial(HologramWeapon(pod));
            if (material == null) return;
            float emergence = Mathf.SmoothStep(0, 1, pod.EquipmentEmergence);
            // Static in simulation space: pause freezes appearance and a load
            // derives the same placement from the saved rack clock. No random
            // draws, timers or physical objects are owned by this visual.
            Vector3 center = well + new Vector3(0, .025f, 1.65f);
            properties.Clear();
            properties.SetColor("_Color", new Color(.35f, 1.7f, 2.4f, pod.Opacity * emergence * .70f));
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(center, Quaternion.identity, new Vector3(1.1f, 1, 1.1f)),
                material, 0, null, 0, properties);
            HologramDraws++;
        }
        public static void Draw(Thing_SDSentryDelivery pod, Vector3 well)
        {
            float phase = pod.EquipmentEmergence;
            if (phase <= .001f || pod.Opacity <= .001f) return;
            properties.Clear();
            properties.SetColor("_Color", new Color(1, 1, 1, pod.Opacity));
            if (pod.kind == StratagemKind.SupportCQC1) { DrawFlag(pod, well); return; }
            bool resupply = EquipmentCatalogue.IsResupply(pod.kind);
            float size = resupply ? RackSize : WeaponSize;
            Vector2 root = resupply ? RackRoot : WeaponRoot;
            string path = resupply ? "Things/Equipment/ResupplyRack" : "Things/Equipment/WeaponRack";
            // First painted row of each 512px rack cap. At phase zero even
            // the cap must be below the lip before we stop submitting it.
            float capTop = (root.y - (resupply ? 65f : 93f) / 512f) * size;
            float lift = (1f - Mathf.SmoothStep(0, 1, phase)) * (capTop + HellpodAperture.StowedDepth(pod.Art));
            RackLayer(pod, well, SentryPresentation.MaterialFor(path, 2992), lift, size, root);
            RackDraws++;
            if (pod.EquipmentPayloadInRack)
            {
                if (resupply)
                {
                    RackLayer(pod, well + Vector3.up * .0001f,
                        SentryPresentation.MaterialFor("Things/Equipment/SupplyPack", 2993),
                        lift - .21338455f, PackSize, PackRoot, offsetX: .000201632f);
                    PayloadDraws++;
                }
                else
                {
                    Thing[] slots = pod.EquipmentPayloads.ToArray();
                    for (int slot = 0; slot < slots.Length; slot++)
                    {
                        if (!pod.PayloadInRack(slots[slot])) continue;
                        float offset = slots.Length <= 1 ? 0 : (slot - (slots.Length - 1) * .5f) * .36f;
                        float scale = slots.Length <= 1 ? 1f : .88f;
                        // The weapon texture is rotated 90 degrees to stand upright.
                        HellpodAperture.Draw(pod.Art, WeaponMaterial(slots[slot]), properties, well + Vector3.up * .0001f,
                            new Vector2(offset, .33339116f - lift), Vector2.up * scale, Vector2.left * scale);
                        PayloadDraws++;
                    }
                }
            }
            RackLayer(pod, well + Vector3.up * .0002f, SentryPresentation.MaterialFor(path, 2994),
                lift, size, root, resupply ? 1f - 270/512f : .50f);
            CapDraws++;
            DrawHologram(pod, well);
        }
    }
    [HarmonyPatch]
    public static class EquipmentGroundItemDraw
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (Type type in new[] { typeof(Thing), typeof(ThingWithComps) })
            {
                MethodInfo method = AccessTools.DeclaredMethod(type, "DrawAt", new[] { typeof(Vector3), typeof(bool) });
                if (method != null) yield return method;
                MethodInfo overlay = AccessTools.DeclaredMethod(type, "DrawGUIOverlay", Type.EmptyTypes);
                if (overlay != null) yield return overlay;
            }
        }
        internal static bool ShouldDraw(Thing thing)
        {
            if (thing?.def?.defName == OneTrueFlagSupport.PlantedDefName) return !FlagSocket.RenderedByPod(thing);
            if (thing == null || (!thing.def.IsWeapon && !(thing is Thing_SDSupplyPack))) return true;
            return EquipmentSupport.PresentationPodFor(thing) == null;
        }
        static bool Prefix(Thing __instance) => ShouldDraw(__instance);
    }
    // MapMeshOnly weapons are printed into the ordinary ground section; they
    // never visit DrawAt. Leave the physical pickup intact while the rack owns
    // its presentation, including suppressing the weapon's comp print layers.
    [HarmonyPatch(typeof(SectionLayer_ThingsGeneral), "TakePrintFrom")]
    public static class EquipmentGroundItemPrint
    {
        static bool Prefix(Thing __0) => EquipmentGroundItemDraw.ShouldDraw(__0);
    }
}
