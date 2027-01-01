using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    internal static partial class EagleBlastRenderer
    {
        internal static void PilotFlame(Building_SDSentry gun, int age)
        {
            if (gun.IgnitionTicks < 5) return;
            if (glow == null) Prepare();
            float power = age < 7 ? 1f : .15f + .24f * Mathf.Clamp01(gun.IgnitionTicks / 60f);
            Vector3 lip = SentryPresentation.MuzzleFor(gun, 0).WithY(Effects.SignalDrawAltitude);
            Vector3 along = Vector3.forward.RotatedBy(gun.AimAngle);
            // The igniter sits ten pixels forward of the projectile socket.
            lip += along * .039f;
            float n = Unit(gun.thingIDNumber + SDService.Tick / 2);
            float length = power * (.57f + .31f * n);
            try
            {
                Sheet(glow, lip + along * (length * .35f), .79f, length * 2f, gun.AimAngle, ember, power);
                Sheet(glow, lip + along * (length * .32f), .21f, length * 1.12f, gun.AimAngle, warm, 1.8f * power);
            }
            finally { light.Flush(); }
        }

        // Six ticks of real flight per parcel. Overlap the prior parcel at its
        // leading edge without projecting flame beyond the physical contact.
        internal static void FlamePacket(Vector3 nozzle, Vector3 axis, Vector3 end, int seed)
        {
            float reach = (end - nozzle).magnitude;
            if (reach < .02f || reach > SDFlameJet.Reach + .05f) return;
            if (glow == null) Prepare();
            end.y = Effects.SignalDrawAltitude;
            Vector3 cross = new Vector3(axis.z, 0, -axis.x);
            float angle = axis.AngleFlat();
            float span = Mathf.Min(reach, 3.05f);
            float width = .35f + .10f * reach;
            float tick = SDService.Tick * .19f + seed % 119;
            try
            {
                Sheet(glow, end - axis * (span * .48f), width * 1.95f, span * 1.57f, angle, ember, .78f);
                for (int i = 0; i < 5; i++)
                {
                    int k = unchecked(seed * 331 + i * 223);
                    float u = (.48f + i) / 5f;
                    var at = end - axis * (span * u);
                    float r = (.65f + .52f * Unit(k)) * Mathf.Max(.16f, width - .11f * span * u);
                    at += cross * (Mathf.Sin(tick + 2f * u) * .16f * width + (Unit(k + 2) - .5f) * r * .53f);
                    float height = Mathf.Min(span, .9f + r * .86f);
                    Sheet((i & 1) == 0 ? flame : fire, at, r, height, angle + 45f * (Unit(k + 1) - .5f), Color.white, .91f);
                    Sheet(glow, at, r * .81f, height * .86f, angle, gold, .62f);
                }
                Sheet(glow, end - axis * (span * .52f), width * .42f, span * 1.42f, angle, warm, 1.17f - .063f * reach);
            }
            finally { light.Flush(); }
        }
    }
}
