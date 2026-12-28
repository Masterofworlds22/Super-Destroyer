using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentryPresentation
    {
        // Travel in tiles. The barrel bottoms out in two ticks, then the
        // recuperator returns it to battery ahead of the next round.
        internal static float CannonRecoil(int age)
        {
            if (age < 0 || age >= 16) return 0f;
            if (age < 2) return age == 0 ? .075f : .21f;
            return .25f * (1f - Mathf.SmoothStep(0f, 1f, (age - 2) / 14f));
        }

        static bool DrawRecoil(Building_SDSentry sentry, Vector3 head, float angle, float size)
        {
            if (sentry.kind != StratagemKind.SentryAutocannon || !sentry.IsOperational) return false;
            float travel = CannonRecoil(SDService.Tick - sentry.lastEmissionTick);
            if (travel <= 0f) return false;

            // On the 512 px top view the first fixed collar starts at row
            // 216. Slide the long tube behind the collar on the earlier
            // draw queue. Keep the action, bearing and pod rigid.
            const float collar = 216f / 512f;
            string path = HeadPathFor(sentry);
            Vector3 tube = head - Vector3.forward.RotatedBy(angle) * travel;
            AffinePlane(MaterialFor(path, 2999), tube, angle, size, Vector2.right, Vector2.up, Color.white, 0f, collar);
            AffinePlane(MaterialFor(path), head, angle, size, Vector2.right, Vector2.up, Color.white, collar, 1f);
            return true;
        }
    }

    internal struct SentryHit
    {
        internal IntVec3 center;
        internal Vector3 forward;
        internal int tick, seed;
        internal bool water, hard, airborne;

        internal static bool TryCreate(Map map, IntVec3 center, int projectileId, Vector3 direction, bool elevated, out SentryHit hit)
        {
            hit = default;
            if (map == null || map != Find.CurrentMap || !center.InBounds(map) || center.Fogged(map)) return false;
            var ground = center.GetTerrain(map);
            bool air = elevated || ground == null || ground == TerrainDefOf.Space;
            hit = new SentryHit {
                center = center, forward = direction, tick = SDService.Tick, seed = projectileId, airborne = air,
                water = !air && ground.IsWater, hard = !air && (ground.IsFloor || ground.IsRock || ground.IsRoad || ground.IsIce)
            };
            return true;
        }
    }

    // The native shell owns damage and audio. Only an observed explosion
    // produces a short, view-local burst. No tick jobs, filth or new projectiles.
    public sealed class MapComponent_SDAutocannonHits : MapComponent
    {
        const int Lifetime = 45, Limit = 64;
        readonly Queue<SentryHit> hits = new Queue<SentryHit>(4);
        public MapComponent_SDAutocannonHits(Map map) : base(map) { }
        public static int CountFor(Map map) => map?.GetComponent<MapComponent_SDAutocannonHits>()?.hits.Count ?? 0;

        internal static bool Impact(Map map, IntVec3 center, int projectileId, Vector3 direction, bool elevated = false)
        {
            if (!SentryHit.TryCreate(map, center, projectileId, direction, elevated, out var hit)) return false;
            var buffer = map.GetComponent<MapComponent_SDAutocannonHits>()?.hits;
            if (buffer == null) return false;
            if (buffer.Count >= Limit) buffer.Dequeue();
            buffer.Enqueue(hit);
            return true;
        }

        public override void MapComponentTick()
        {
            if (hits.Count == 0) return;
            int cutoff = SDService.Tick - Lifetime;
            while (hits.Count > 0 && hits.Peek().tick <= cutoff) hits.Dequeue();
        }

        public override void MapComponentDraw()
        {
            if (hits.Count == 0 || map != Find.CurrentMap || Find.CameraDriver == null) return;
            var view = Find.CameraDriver.CurrentViewRect.ExpandedBy(3);
            Color sky = SDMapLighting.AmbientTintFor(map);
            foreach (var h in hits)
                if (view.Contains(h.center) && !h.center.Fogged(map))
                    EagleBlastRenderer.CannonImpact(h, SDService.Tick - h.tick, sky);
        }

        public override void MapRemoved() => hits.Clear();
    }

    internal static partial class EagleBlastRenderer
    {
        internal static void CannonMuzzle(Building_SDSentry sentry, int age)
        {
            if (glow == null) Prepare();
            // Reconstruct the original heading from the registered launch
            // point. Ejected gases stay there even during rapid retargeting.
            Vector3 p = sentry.lastEmissionSource.WithY(Effects.SignalDrawAltitude);
            Vector3 axis = Vector3.forward.RotatedBy(sentry.AimAngle);
            if (SentryPresentation.UsesTopDown(sentry))
            {
                Vector2 offset = SentryPresentation.RegistrationFor(sentry).headOffset;
                Vector3 fromPivot = (p - sentry.TrueCenter() - new Vector3(offset.x, 0, offset.y)).Yto0();
                if (fromPivot.sqrMagnitude > .1f) axis = fromPivot.normalized;
                p += axis * SentryPresentation.LipOffset(sentry);
                // The flash follows the brake during the kick. Released
                // gas stays behind as the barrel moves forward again.
                p -= axis * SentryPresentation.CannonRecoil(Mathf.Min(2, age));
            }
            float angle = axis.AngleFlat();
            Vector3 side = new Vector3(axis.z, 0, -axis.x);
            // Only the bright flash is attached to the moving, recoiling brake.
            var bore = Vector3.forward.RotatedBy(sentry.AimAngle);
            var lip = age < 7 ? SentryPresentation.VisibleMuzzle(sentry, bore).WithY(p.y) : p;
            int k = unchecked(sentry.thingIDNumber * 149 + sentry.EmittedShots * 937);
            float flash = Bell(age / 2.65f), heat = Bell(age / 5.1f);
            float bloom = Growth((age + 1) * .22f);
            float fade = 1f - Ease((age - 1) / 18f);
            Color vapor = Color.Lerp(SDMapLighting.AmbientTintFor(sentry.Map), Color.white, .18f + .78f * heat)
                * new Color(.79f, .77f, .72f);
            try
            {
                if (age < 7)
                {
                    float reach = (1.06f + .34f * Unit(k)) * (1f + age * .065f);
                    Vector3 tip = lip + bore * (.4f * reach);
                    Sheet(glow, lip, 3.45f, 3.45f, 0, ember, .78f * flash);
                    Sheet(flame, tip, .63f, reach * 1.39f, sentry.AimAngle, Color.white, flash);
                    Sheet(glow, tip, .68f, reach * 1.82f, sentry.AimAngle, gold, 2f * flash);
                    Sheet(glow, lip + bore * .33f, .25f, 1.77f, sentry.AimAngle, Color.white, 2.6f * flash);
                }
                // Opposing brake ports flash sideways then shed separate
                // lobes of smoke. They disperse within this round's interval.
                for (int i = -1; i <= 1; i += 2)
                {
                    Vector3 port = p - axis * .12f + side * (i * .06f);
                    float yaw = angle + i * (95 + 9 * Unit(k+i));
                    Vector3 jet = Vector3.forward.RotatedBy(yaw);
                    if (age < 7)
                    {
                        Vector3 vent = lip - bore * .12f + new Vector3(bore.z, 0, -bore.x) * (i * .06f);
                        float heading = sentry.AimAngle + (yaw - angle);
                        Vector3 plume = Vector3.forward.RotatedBy(heading);
                        Sheet(fire, vent + plume * .24f, .32f, .72f, heading, Color.white, flash);
                        Sheet(glow, vent + plume * .29f, .22f, 1.24f, heading, warm, 1.96f * flash);
                    }
                    Vector3 at = port + jet * (.73f * bloom) + Vector3.forward * (age * .014f);
                    float width = .26f + .042f * age;
                    Sheet(smoke, at, width, width + .46f, yaw, vapor, .76f * fade);
                }
                Sheet(ash, p + axis * (.32f + .46f * bloom) + Vector3.forward * (.013f * age),
                    .39f + .04f * age, .89f + .045f * age, angle, vapor, .59f * fade);
            }
            finally { light.Flush(); }
        }

        internal static void CannonImpact(SentryHit hit, int age, Color sky)
        {
            if (glow == null) Prepare();
            Vector3 p = hit.center.ToVector3Shifted().WithY(Effects.SignalDrawAltitude);
            int k = hit.seed;
            float a = age, pulse = Bell(a / 3.4f), hot = Bell(a / 7.2f);
            float rise = Growth((a + 1) * .16f);
            float fade = 1f - Ease((a - 6) / 38f);
            Color soil = hit.water ? new Color(.71f, .88f, 1f)
                : hit.hard ? new Color(.68f, .66f, .62f) : new Color(.74f, .56f, .36f);
            Color ambient = Color.Lerp(sky, Color.white, .11f + .84f * hot);
            Vector3 kick = hit.forward * (rise * .37f);
            try
            {
                if (age < 14)
                {
                    float diameter = .64f + 3.55f * Growth((a + 1) * .19f);
                    Sheet(shock, p, diameter, diameter * (hit.water ? .66f : .83f), k % 90, ambient,
                        (hit.water ? .84f : .44f) * (1f - Ease(a / 13f)));
                    Sheet(glow, p, 5.5f, 5.5f, 0, ember, 1.32f * pulse);
                    Sheet(glow, p, 2.7f, 2.4f, 0, warm, 2.62f * pulse);
                    Sheet(fire, p + kick, 1.02f + .81f * rise, 1.29f + rise, k % 180, Color.white, hot);
                }
                // Broad, low cloud swept along the line of the hit. Keep
                // airborne bursts clear of soil, stone and surface spray.
                if (!hit.airborne)
                {
                    for (int i = 0; i < 6; i++)
                    {
                        int seed = unchecked(k + i * 301);
                        Vector3 radial = Dir(i * Tau / 6 + .62f * Unit(seed));
                        Vector3 at = p + kick + radial * ((.57f + .73f * Unit(seed+1)) * rise);
                        float lift = (.52f + .74f * Unit(seed+2)) * rise;
                        if (hit.water) lift *= 1.36f;
                        float w = (.45f + rise * .92f + a * .009f) * (.81f + .39f * Unit(seed+3));
                        Sheet(ash, at + Vector3.forward * (.48f * lift), w, w + lift, radial.x * 35,
                            soil * ambient, .83f * fade);
                    }
                }
                if (!hit.water)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Vector3 at = p + kick * (i * .46f) + new Vector3((Unit(k+i)-.5f) * rise, 0, i * rise * .37f + a * .014f);
                        float w = .56f + rise * .96f + .28f * Unit(k-i);
                        Color smokeTint = Color.Lerp(new Color(.31f,.30f,.28f),new Color(1,.46f,.14f),hot);
                        Sheet(smoke, at, w, w * (1 + i * .18f), Unit(k+i) * 360, smokeTint * ambient, .85f * fade);
                    }
                }
                if (age > 26) return;
                // Ballistic flecks are drawn only. They never create extra hits.
                for (int i = 0; i < 13; i++)
                {
                    int seed = unchecked(k + i * 631);
                    float t = (a + .4f) / (11 + 15 * Unit(seed));
                    if (t >= 1f) continue;
                    bool spark = !hit.water && (hit.airborne || i < (hit.hard ? 8 : 5));
                    Vector3 radial = hit.forward * (.65f * Unit(seed+1))
                        + Dir(i * 2.4f + Unit(seed+2)) * (1.1f + 1.26f * Unit(seed+3));
                    float h = (.57f + 1.05f * Unit(seed+4)) * (hit.water ? 1.25f : 1f);
                    Vector3 pos = p + radial * t + Vector3.forward * (4 * h * t * (1 - t));
                    float yaw = (radial + Vector3.forward * (4 * h * (1 - 2 * t))).AngleFlat();
                    float opacity = 1f - Ease((t - .38f) / .62f);
                    if (spark)
                        Sheet(glow, pos, .09f, .17f + .68f * hot, yaw, Color.Lerp(warm, ember, t), 3.1f * opacity);
                    else
                        Sheet(hit.hard ? slab : grit, pos, .072f + .067f * Unit(seed+5), hit.water ? .23f : .15f,
                            yaw, soil * ambient * (hit.water ? 1.4f : .49f), opacity);
                }
            }
            finally { light.Flush(); }
        }
    }
}
