using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed partial class Building_SDSentry
    {
        // Only the last shot's heat needs saving. Use game time so cooling
        // keeps working off camera and freezes on pause, without a tick job.
        float gatlingHeatAtShot;
        int gatlingVentTick = -1;
        float ventHeat;
        Vector3 ventOrigin;
        internal float VentHeat => ventHeat;
        internal Vector3 VentOrigin => ventOrigin;
        public int GatlingVentTick => gatlingVentTick;
        // Keep the old heat curve between shots. Then let the hot tips
        // linger, redden and fade over twelve seconds of simulation time.
        public float GatlingHeat
        {
            get
            {
                int age = Mathf.Max(0, SDService.Tick - lastEmissionTick);
                float cooling = Mathf.Max(0, age - 4) / 720f;
                return Mathf.Clamp01(gatlingHeatAtShot - Mathf.Min(age, 4) / 158f - cooling * cooling);
            }
        }

        // The start clip already contains the first volley. Audio plays in
        // real time at all game speeds. Never persist a wall-clock deadline.
        float gatlingLoopAt;
        void StartGatlingAudio()
        {
            if (spinUpAnnounced) return;
            spinUpAnnounced = true;
            spinDownAnnounced = false;
            if (Map != Find.CurrentMap) return;
            SentrySupport.Cue("SD_SentryGatlingSpinUp", Map, DrawPos);
            gatlingLoopAt = Time.realtimeSinceStartup + .300f;
        }

        void HeatBarrels()
        {
            // Called before lastEmissionTick moves. At 24 rounds/s this
            // reaches full glow in roughly 2.2 seconds of sustained fire.
            float perShot = kind == StratagemKind.SentryMachineGun ? .058f : .035f;
            gatlingHeatAtShot = Mathf.Min(1f, GatlingHeat + perShot);
        }

        void GatlingSpinDown()
        {
            if (!spinUpAnnounced) return;
            if (GatlingHeat > .12f)
            {
                ventHeat = GatlingHeat;
                gatlingVentTick = SDService.Tick;
                ventOrigin = SentryPresentation.MuzzleFor(this, lastMuzzleIndex);
            }
            SentrySupport.Cue("SD_SentryGatlingSpinDown", Map, DrawPos);
        }

        void ExposeGatlingHeat()
        {
            Scribe_Values.Look(ref gatlingHeatAtShot, "sdGatlingHeatAtShot");
            Scribe_Values.Look(ref gatlingVentTick, "sdGatlingVentTick", -1);
            Scribe_Values.Look(ref ventHeat, "sdGatlingVentHeat");
            Scribe_Values.Look(ref ventOrigin, "sdGatlingVentOrigin");
        }
    }

    public static partial class SentryPresentation
    {
        static void DrawRotor(Building_SDSentry sentry)
        {
            if (sentry.kind == StratagemKind.SentryMachineGun)
            {
                // The single barrel is fixed. Only the exposed tube retains heat.
                float warmth = sentry.GatlingHeat;
                if (warmth <= .09f || !sentry.IsOperational || !UsesTopDown(sentry)) return;
                Vector3 axis = Vector3.forward.RotatedBy(sentry.AimAngle);
                Vector3 tip = VisibleMuzzle(sentry, axis).WithY(AltitudeLayer.Building.AltitudeFor() + .052f);
                float scale = HeadSizeFor(sentry);
                float exposed = (MachineGunTubeEnd - MachineGunLip) * scale * sentry.MachineGunProjection;
                EagleBlastRenderer.HotBarrel(tip - axis * exposed, tip, 16f / 512f * scale * MachineGunTubeWidth, warmth, .83f);
                EagleBlastRenderer.HotTip(tip, warmth * .76f);
                return;
            }
            if (sentry.kind != StratagemKind.SentryGatling) return;
            float heat = sentry.GatlingHeat;
            if (sentry.GatlingVentTick >= 0)
            {
                int age = SDService.Tick - sentry.GatlingVentTick;
                if (age >= 0 && age < 75) EagleBlastRenderer.SentryVent(sentry, age);
            }
            bool spinning = sentry.SpinFraction > .001f;
            if (!spinning && heat <= .09f) return;
            SentryHeadingArt registration = RegistrationFor(sentry);
            if (registration == null || registration.rotorBarrelCount < 1 || registration.rotorBarrelWidth <= 0) return;
            EnsureGlow();
            float exposure = UsesTopDown(sentry) ? HeadExposureFor(sentry) : 1f;
            if (exposure <= .001f) return;
            float size = HeadSizeFor(sentry) * (UsesTopDown(sentry) ? Mathf.Lerp(.72f, 1f, exposure) : 1f);
            float delta = Mathf.DeltaAngle(registration.heading * 45f, sentry.AimAngle);
            Vector3 anchor = sentry.TrueCenter().WithY(AltitudeLayer.Building.AltitudeFor() + .052f);
            Vector3 UVPoint(Vector2 point) => anchor + new Vector3(registration.headOffset.x, 0, registration.headOffset.y)
                + new Vector3((point.x - registration.pivot.x) * size, 0, (registration.pivot.y - point.y) * size).RotatedBy(delta);
            Vector2 end = registration.rotorMuzzle;
            if (UsesTopDown(sentry)) end.y = BarrelLip;
            // Native radius vectors project the actual rotor cylinder, rather
            // than inventing spinning geometry outside the authored barrel area.
            for (int n = 0; n < registration.rotorBarrelCount; n++)
            {
                float phase = (sentry.RotorAngle + n * 360f / registration.rotorBarrelCount) * Mathf.Deg2Rad;
                Vector2 radial = registration.rotorAxisU * Mathf.Cos(phase) + registration.rotorAxisV * Mathf.Sin(phase);
                Vector3 from = UVPoint(registration.rotorRoot + radial), to = UVPoint(end + radial);
                Vector3 span = to - from;
                float length = span.MagnitudeHorizontal();
                if (length <= .001f) continue;
                float width = registration.rotorBarrelWidth * size;
                float shade = .24f + .14f * (.5f + .5f * Mathf.Sin(phase));
                if (spinning)
                {
                    Plane(rotorMaterial, (from + to) * .5f, span.AngleFlat(), new Vector3(width, 1, length), new Color(.045f, .05f, .052f, .96f * exposure));
                    Plane(rotorMaterial, (from + to) * .5f + Vector3.up * .001f, span.AngleFlat(), new Vector3(width * .56f, 1, length), new Color(shade, shade, shade, .94f * exposure));
                }
                EagleBlastRenderer.HotBarrel(from, to, width, heat, exposure * (shade + .56f));
            }
            if (heat > .09f) EagleBlastRenderer.HotTip(UVPoint(end), heat * exposure);
        }

        static void DrawFiring(Building_SDSentry sentry)
        {
            if (sentry.SentryStunned) return;
            int age = SDService.Tick - sentry.lastEmissionTick;
            if (sentry.kind == StratagemKind.SentryFlame)
            {
                EagleBlastRenderer.PilotFlame(sentry, age);
                return;
            }
            if (SentrySupport.IsMortar(sentry.kind))
            {
                if (age >= 0 && age < 39) EagleBlastRenderer.MortarMuzzle(sentry, age);
                return;
            }
            if (SentrySupport.IsMachineGun(sentry.kind))
            {
                if (age >= 0 && age < 3) EagleBlastRenderer.SentryMuzzle(sentry, age);
                return;
            }
            if (sentry.kind == StratagemKind.SentryAutocannon)
            {
                if (age >= 0 && age < 19) EagleBlastRenderer.CannonMuzzle(sentry, age);
                return;
            }
            if (sentry.kind == StratagemKind.SentryRocket && age >= 0 && age < 40)
                EagleBlastRenderer.RocketLaunch(sentry, age);
        }
    }

    internal static partial class EagleBlastRenderer
    {
        // Reuse the barrel endpoints of the real rotating assembly. The
        // undersides darken a little as each tube rolls behind its neighbour.
        internal static void HotBarrel(Vector3 from, Vector3 to, float width, float heat, float exposure)
        {
            if (heat <= .09f) return;
            if (glow == null) Prepare();
            float t = Ease((heat - .09f) / .91f);
            Vector3 span = to - from;
            float angle = span.AngleFlat(), length = span.MagnitudeHorizontal();
            Vector3 end = to.WithY(Effects.SignalDrawAltitude);
            float power = t * exposure;
            Color hue = Color.Lerp(new Color(1f,.04f,.008f), new Color(1f,.29f,.032f), t);
            Sheet(glow, end - span*.38f, width*2.1f, length*.90f, angle, hue, .58f*power);
            Sheet(glow, end - span*.085f, width*2.55f, length*.39f, angle, hue, 1.08f*power);
        }

        internal static void HotTip(Vector3 tip, float power)
        {
            if (power > .09f)
            {
                if (glow == null) Prepare();
                Sheet(glow, tip.WithY(Effects.SignalDrawAltitude), .54f, .54f, 0, ember, .31f*power*power);
            }
            if (light != null) light.Flush();
        }

        internal static void SentryMuzzle(Building_SDSentry sentry, int age)
        {
            if (glow == null) Prepare();
            int k = unchecked(sentry.thingIDNumber*701 + sentry.EmittedShots*193);
            float angle = sentry.AimAngle;
            Vector3 along = Vector3.forward.RotatedBy(angle);
            Vector3 p = SentryPresentation.VisibleMuzzle(sentry, along).WithY(Effects.SignalDrawAltitude);
            float f = age == 0 ? 1f : age == 1 ? .57f : .12f;
            float length = (.37f + .37f*Unit(k)) * (.64f + .36f*f);
            Vector3 tip = p + along*length*.45f;
            try
            {
                // Short enough to separate shots even at a two-tick interval.
                Sheet(glow,p,1.42f,1.42f,0,ember,.64f*f);
                Sheet(flame,tip,.19f+.15f*Unit(k+1),length*1.2f,angle,Color.white,f);
                Sheet(glow,tip,.34f,length*1.84f,angle,gold,1.58f*f);
                Sheet(glow,p+along*length*.29f,.145f,length*1.15f,angle,Color.white,2.1f*f);
                for (int i=0; i<2; i++)
                {
                    float side = angle + (i == 0 ? 1 : -1)*(54f+31f*Unit(k+5+i));
                    Vector3 dir = Vector3.forward.RotatedBy(side);
                    float size = .095f + .19f*Unit(k+7+i);
                    Sheet(glow,p+dir*size*.53f,.095f,size*1.85f,side,warm,1.63f*f);
                }
            }
            finally { light.Flush(); }
        }

        internal static void SentryVent(Building_SDSentry sentry, int age)
        {
            if (glow == null) Prepare();
            Vector3 anchor = sentry.VentOrigin.WithY(Effects.SignalDrawAltitude);
            int seed = sentry.thingIDNumber;
            float side = Unit(seed+8) < .5f ? -1f : 1f;
            Color c = new Color(.78f,.81f,.84f) * Color.Lerp(SDMapLighting.AmbientTintFor(sentry.Map),Color.white,.44f);
            // Release a few wisps from a fixed point so a head returning to
            // idle cannot drag the already released smoke around the turret.
            float heat = sentry.VentHeat;
            for (int i=0; i<7; i++)
            {
                float t = (age-i*4)/51f;
                if (t<0 || t>=1) continue;
                float drift = side*(t*.32f+.095f*Mathf.Sin(t*9f+i*.41f))*t;
                Vector3 p = anchor + new Vector3(drift,0, (.93f+.25f*Unit(seed+i))*t+.025f);
                float radius = .125f+.51f*t;
                float opacity = (.24f+.32f*heat)*Ease(t*7)*(1-Ease((t-.23f)/.77f));
                Sheet(smoke,p,radius*.84f,radius*1.90f,side*(18f*Mathf.Cos(8f*t+i*.37f)),c,opacity);
            }
        }
    }
}
