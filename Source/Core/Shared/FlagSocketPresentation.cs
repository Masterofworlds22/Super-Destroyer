using System.Linq;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static partial class EquipmentPresentation
    {
        static void DrawFlag(Thing_SDSentryDelivery pod, Vector3 well)
        {
            Thing flag = pod.EquipmentPayloadsInRack.FirstOrDefault(t => t.def.defName == OneTrueFlagSupport.ItemDefName);
            float phase = Mathf.SmoothStep(0, 1, pod.EquipmentEmergence);
            GraphicData plantedGraphic = DefDatabase<ThingDef>.GetNamedSilentFail(OneTrueFlagSupport.PlantedDefName)?.graphicData;
            float size = plantedGraphic?.drawSize.x ?? flag?.def.graphicData.drawSize.x ?? 2.5f;
            // A shallow sleeve rises through the well under the last section
            // of the pole. Only the sleeve returns after recovery.
            const float sleeveSize = 1.04f;
            const float throat = 181f / 512f;
            const float socketHeight = .17f;
            // Leave previously delivered loose pickups on their old visual path.
            bool mounted = !pod.EquipmentCargoReleased || pod.flagStandId > 0;
            // LITE's finial ends at column 243. Start the whole assembly
            // below the lip, preserving its registration at full extension.
            Quaternion yaw = Quaternion.AngleAxis(-90, Vector3.up);
            Vector3 registration = plantedGraphic != null && plantedGraphic.drawOffset != Vector3.zero
                ? plantedGraphic.drawOffset : yaw * new Vector3(.45f * size, 0, -.18f * size);
            const float grip = .135f;
            float finial = registration.z + (244f / 256f - .5f) * size + (mounted ? socketHeight - grip : 0);
            float travel = pod.equipmentRetractTick >= 0 ? .96f : finial + HellpodAperture.StowedDepth(pod.Art);
            float drop = (1f - phase) * travel;
            float seat = mounted ? socketHeight - drop : -drop;
            if (mounted)
                RackLayer(pod, well, SentryPresentation.MaterialFor("Things/Equipment/FlagSocket", 2992),
                    -seat, sleeveSize, new Vector2(.5f, throat));
            Material material = WeaponMaterial(flag);
            if (material == null) return;
            // The frozen LITE graphic's pole runs left-to-right. Rotate the
            // unchanged image upright and register its lower tip to the well.
            // Hide the butt inside the grip. The well clips both pieces together.
            float tip = mounted ? seat - grip : seat;
            float hiddenTip = mounted ? grip : -tip;
            float left = Mathf.Clamp01(.5f + (hiddenTip - registration.z) / size);
            Vector3 plane = well + Vector3.up * .0001f;
            Vector2 center = new Vector2(registration.x, tip + registration.z);
            // The flag is wider than the opening. Keep the shaft and finial
            // rigid and unfurl only the cloth beyond row 90 of LITE's 256px
            // graphic, pivoting at the ties as its lower corner clears the lip.
            const float ties = 1f - 90f / 256f;
            float hem = center.y + (145f / 256f - .5f) * size;
            float width = Mathf.Lerp(.36f, 1f, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(-.06f, .42f, hem)));
            if (width < 1f)
            {
                Vector2 cloth = center + Vector2.left * ((ties - .5f) * size * (1f - width));
                HellpodAperture.Draw(pod.Art, material, properties, plane, cloth, Vector2.up * size,
                    Vector2.left * (size * width), left, top: ties);
            }
            HellpodAperture.Draw(pod.Art, material, properties, plane, center, Vector2.up * size,
                Vector2.left * size, left, bottom: width < 1f ? ties : 0f);
            FlagDraws++; PayloadDraws++;
            FlagDrawn?.Invoke(pod, phase, left);
        }
    }
}
