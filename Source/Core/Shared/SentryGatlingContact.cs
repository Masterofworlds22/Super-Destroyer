using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public enum SentryGatlingSurface { Soil, Hard, Water, Flesh, Metal, Wood }

    // Native impact may destroy the target or break a shield. Snapshot first
    // and emit only after the projectile has finished its normal impact.
    internal readonly struct SentryGatlingContact
    {
        readonly Map map;
        readonly Vector3 point, forward;
        readonly int projectile;
        readonly SentryGatlingSurface surface;

        SentryGatlingContact(Map map, Vector3 point, Vector3 forward, int projectile, SentryGatlingSurface surface)
        {
            this.map = map;
            this.point = point;
            this.forward = forward;
            this.projectile = projectile;
            this.surface = surface;
        }

        internal static SentryGatlingContact Capture(Map map, Vector3 point, Vector3 direction, int projectile, Thing hit)
        {
            if (!GroundEffects.Enabled || map == null || map != Find.CurrentMap) return default;
            if (hit != null)
            {
                if (hit.TryGetComp<CompProjectileInterceptor>() != null ||
                    hit.TryGetComp<CompShield>()?.ShieldState == ShieldState.Active) return default;
                if (hit is Pawn pawn)
                {
                    var clothes = pawn.apparel?.WornApparel;
                    if (clothes != null)
                        for (int i = 0; i < clothes.Count; i++)
                            if (clothes[i].TryGetComp<CompShield>()?.ShieldState == ShieldState.Active) return default;
#if SD_VANILLA
                    point = pawn.DrawPos;
#endif
                }
                else
                {
                    // A vanilla free interception can happen before Position
                    // changes, and a CE surface hit can sit on a tile boundary.
                    var rect = hit.OccupiedRect();
                    point.x = Mathf.Clamp(point.x, rect.minX + .01f, rect.maxX + .99f);
                    point.z = Mathf.Clamp(point.z, rect.minZ + .01f, rect.maxZ + .99f);
                }
            }
            IntVec3 cell = point.ToIntVec3();
            if (!cell.InBounds(map) || cell.GetRoof(map)?.isThickRoof == true) return default;

            SentryGatlingSurface surface;
            if (hit is Pawn victim)
                surface = victim.RaceProps.IsFlesh ? SentryGatlingSurface.Flesh : SentryGatlingSurface.Metal;
            else if (hit is Plant)
                surface = SentryGatlingSurface.Wood;
            else if (hit != null)
            {
                var material = hit.Stuff ?? hit.def;
                if (material.stuffProps == null && hit.def.costList?.Count > 0)
                    material = hit.def.costList[0].thingDef;
                var categories = material?.stuffProps?.categories;
                surface = categories?.Contains(StuffCategoryDefOf.Metallic) == true ? SentryGatlingSurface.Metal :
                    categories?.Contains(StuffCategoryDefOf.Woody) == true ? SentryGatlingSurface.Wood :
                    SentryGatlingSurface.Hard;
            }
            else
            {
                var terrain = cell.GetTerrain(map);
                if (terrain == null || terrain == TerrainDefOf.Space) return default;
                surface = terrain.IsWater ? SentryGatlingSurface.Water :
                    terrain.IsFloor || terrain.IsIce || terrain.IsRock || terrain.IsRoad ? SentryGatlingSurface.Hard :
                    SentryGatlingSurface.Soil;
            }
            Vector3 forward = direction.Yto0().normalized;
            if (forward.sqrMagnitude < .01f) forward = Vector3.back;
            return new SentryGatlingContact(map, point.Yto0(), forward, projectile, surface);
        }

        internal void Emit()
        {
            if (map != null) MapComponent_SDSentryHits.Impact(map, point, forward, projectile, surface);
        }
    }
}
