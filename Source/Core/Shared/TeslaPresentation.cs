using System.Collections.Generic;
using UnityEngine;
using RimWorld;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentryPresentation
    {
        // The mast stays vertical. Use its registered cap for the visible arc,
        // while native collision starts in the tower's own cell at shot height.
        internal static Vector3 Coil(Building_SDSentry tower)
        {
            var reg = RegistrationFor(tower);
            return tower.TrueCenter() + Vector3.forward * (reg.headOffset.y
                + (reg.pivot.y - reg.muzzles[0].y) * HeadSizeFor(tower));
        }

        static void DrawTesla(Building_SDSentry tower, Vector3 center)
        {
            float lift = HeadExposureFor(tower);
            if (lift <= 0f) return;
            var reg = RegistrationFor(tower);
            float size = HeadSizeFor(tower);
            foreach (Thing t in tower.Map.thingGrid.ThingsListAtFast(tower.Position))
            {
                if (!(t is Thing_SDSentryDelivery pod) || pod.callId != tower.callId) continue;
                if (!pod.lidEjected || pod.Art == null) return;
                var offset = pod.Art.GroundWellOffset + SentryRimOffset(pod);
                float baseY = reg.headOffset.y - offset.z;
                float top = baseY + size * (reg.pivot.y - 32f / 512f);
                float lower = (1f - lift) * (top + HellpodAperture.StowedDepth(pod.Art));
                var local = new Vector2(-offset.x, baseY + size * (reg.pivot.y - .5f) - lower);
                properties.Clear();
                properties.SetColor("_Color", Color.white);
                HellpodAperture.Draw(pod.Art, MaterialFor(HeadPathFor(tower)), properties,
                    center + offset, local, Vector2.right * size, Vector2.up * size);
                return;
            }
        }
    }

    public sealed partial class OrbitalLaserBeam
    {
        static Material filament;

        internal static void Prime(Vector3 source, float amount, int tick)
        {
            if (column == null) Initialize();
            source.y = Effects.SignalDrawAltitude;
            float pulse = .66f + .34f * Mathf.Cos(tick * .47f);
            float power = .08f + amount * amount * (.62f + pulse);
            try
            {
                for (int i = 0; i < 5; i++)
                {
                    if (amount * 6f < 5 - i) continue;
                    // Follow every third insulator on the thirteen-tier mast.
                    Vector3 band = source - Vector3.forward * (.221f + i * .181f);
                    Plane(bloom, band, Quaternion.identity, .52f, .15f, new Color(.22f, .35f, 1f) * power);
                }
                Pool(source, .39f + amount, .39f + amount, .36f * power, 1.38f, 4f);
                Pool(source, .46f, .45f, power * 2f, 1.3f, 2.2f);
            }
            finally { blooms.Flush(); }
        }

        static void Bolt(Vector3 from, Vector3 to, float width, float brightness)
        {
            var span = to - from;
            float length = span.MagnitudeHorizontal();
            if (length < .005f) return;
            var mid = (from + to) * .5f;
            var rotation = Quaternion.AngleAxis(span.AngleFlat(), Vector3.up);
            Plane(filament, mid, rotation, width, length + width * .09f, new Color(1, 1, 1, brightness));
            Plane(bloom, mid, rotation, width * 4f, length * 2f, new Color(.15f, .17f, .73f) * brightness);
        }

        internal static void Discharge(Vector3 start, List<Vector3> ends, int age, int seed)
        {
            if (column == null) Initialize();
            if (filament == null)
                filament = Profile("SD_Arc", 96, 2, 1, false, (x, z) => {
                    float core = Bell(4.5f * x);
                    return new Color(.38f + .62f * core, .55f + .45f * core, 1f, Mathf.Clamp01(1.65f * Bell(2.65f * x)));
                });
            float t = 1f - age / 18f;
            float power = (age == 4 || age == 5 ? .6f : 1f) * Mathf.Min(1f, t * 1.8f);
            start.y = Effects.SignalDrawAltitude;
            int key = seed + age / 3 * 337;
            try
            {
                Pool(start, 1.6f, 1.6f, t, 1.4f, 3f);
                foreach (Vector3 end in ends)
                {
                    Vector3 finish = end.WithY(start.y);
                    Vector3 delta = finish - start;
                    Vector3 side = new Vector3(delta.z, 0, -delta.x).normalized;
                    int count = Mathf.Clamp(Mathf.CeilToInt(delta.MagnitudeHorizontal() * 1.8f), 2, 24);
                    Vector3 a = start;
                    for (int i = 1; i <= count; ++i)
                    {
                        float u = i / (float)count;
                        float spread = Mathf.Min(.44f, delta.MagnitudeHorizontal() * .13f);
                        Vector3 b = i == count ? finish : start + delta * u + side * (Noise(++key) - .5f) * spread;
                        Bolt(a, b, .24f * (.58f + t), power);
                        if (i % 4 == 2 && age < 10)
                        {
                            Vector3 fork = b + side * (Noise(++key) < .5f ? -.48f : .48f);
                            Bolt(b, fork + (b - a) * .63f, .13f, power * .82f);
                        }
                        a = b;
                    }
                    Pool(finish, 1.27f, 1.27f, power * .75f, 1.24f, 3.1f);
                    Pool(finish, .46f, .46f, power * 3f, 1f, 1f);
                    start = finish;
                }
            }
            finally { blooms.Flush(); }
        }
    }
}
