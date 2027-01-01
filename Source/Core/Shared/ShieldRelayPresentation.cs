using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentryPresentation
    {
        // Match the native crossing radius, including the small transparent
        // gutter around the 480-pixel radius of the 1024-pixel projection.
        const float FieldScale = 1024f / 480f;
        const float EmitterSize = 1.72f;

        [StaticConstructorOnStartup]
        static class RelayArt
        {
            static Material Layer(string path, int offset) => new Material(ShaderDatabase.TransparentPostLight) {
                name = "SD_Relay_" + path,
                mainTexture = ContentFinder<Texture2D>.Get(path),
                renderQueue = (MatBases.LightOverlay?.renderQueue ?? 3100) + offset
            };

            internal static readonly Material body = MaterialFor("Things/Relay/Emitter", 2992);
            internal static readonly Material lights = Layer("Things/Relay/EmitterLights", 1);
            internal static readonly Material glow = Layer("Effects/LaserGlow", 2);
            internal static readonly Material dome = Layer("Things/Relay/Dome", 3);
            internal static readonly Material arc = Layer("Things/Relay/Hit", 4);
            internal static readonly Material wave = Layer("Things/Relay/Wave", 5);
            // Both 1.7 interception paths report to these same native fields.
            internal static readonly AccessTools.FieldRef<CompProjectileInterceptor, int> lastHit =
                AccessTools.FieldRefAccess<CompProjectileInterceptor, int>("lastInterceptTicks");
        }

        internal static void DrawRelay(Building_SDShieldRelay relay)
        {
            if (relay.Map != Find.CurrentMap || !Find.CameraDriver.CurrentViewRect
                .ExpandedBy(Mathf.CeilToInt(relay.Field.Props.radius) + 2).Contains(relay.Position)) return;
            var center = SentrySupport.Center(relay.Position);
            int now = SDService.Tick, age = now - relay.impactTick;
            if (age < SentrySupport.LidEjectionDelayTicks) return;
            int down = relay.retractTick >= 0 ? now - relay.retractTick : relay.Depleted ? 0 : -1;
            float lift = down < 0 ? Mathf.InverseLerp(SentrySupport.LidEjectionDelayTicks, SentrySupport.SetupTicks, age)
                : Mathf.InverseLerp(SentrySupport.RetractionTicks, 5f, down);
            var field = relay.Field;
            bool active = relay.activationTick >= 0 && down < 0 && field.Active;
            float power = active ? Mathf.Clamp01(field.currentHitPoints / (float)field.HitPointsMax) : 0f;
            int elapsed = now - relay.activationTick;
            Color color = Color.Lerp(new Color(1f, .38f, .22f), Color.white, Mathf.Clamp01(power * 3f));
            foreach (var item in relay.Map.thingGrid.ThingsListAtFast(relay.Position))
            {
                if (!(item is Thing_SDSentryDelivery pod) || pod.callId != relay.callId) continue;
                if (!pod.lidEjected || pod.Art == null) return;
                Vector3 well = center + pod.Art.GroundWellOffset + SentryRimOffset(pod);
                // Only tick-quantized transforms go into the shared aperture cache.
                var local = new Vector2(0, .23f - 1.45f * (1f - Mathf.SmoothStep(0f, 1f, lift)));
                properties.Clear();
                properties.SetColor("_Color", Color.white);
                HellpodAperture.Draw(pod.Art, RelayArt.body, properties, well, local,
                    Vector2.right * EmitterSize, Vector2.up * EmitterSize);
                if (active)
                {
                    properties.SetColor("_Color", color);
                    HellpodAperture.Draw(pod.Art, RelayArt.lights, properties, well, local,
                        Vector2.right * EmitterSize, Vector2.up * EmitterSize);
                    // The active socket is at row 111.6 in the registered projector scan.
                    var light = well + Vector3.forward * (local.y + (.5f - 111.6f / 512f) * EmitterSize);
                    float w = 1.8f + .13f * Mathf.Sin(elapsed * .079f);
                    Plane(RelayArt.glow, light, 0, new Vector3(w, 1, w), new Color(1f, .7f, .15f, .44f));
                }
                break;
            }
            if (!active && (down < 0 || down > 15)) return;
            float diameter = field.Props.radius * FieldScale;
            var pos = center.WithY(AltitudeLayer.MoteOverhead.AltitudeFor());
            var size = new Vector3(diameter, 1f, diameter);
            if (active)
            {
                float pulse = .91f + .065f * Mathf.Cos(elapsed * .045f);
                color.a = pulse;
                Plane(RelayArt.dome, pos, 0f, size, color);
                int since = now - RelayArt.lastHit(field);
                if (since >= 0 && since < 22)
                    Plane(RelayArt.arc, pos, CompSDRelay.HitBearing(field) - 90f, size, new Color(1f, 1f, 1f, 1f - since / 22f));
                // An outward wave marks energization. The rim shows the actual
                // protective boundary from the first active tick.
                if (elapsed < 22)
                {
                    float w = 1f - Mathf.Pow(1f - elapsed / 22f, 2f);
                    Plane(RelayArt.wave, pos, 0, size * (.04f + .96f * w), new Color(1f, 1f, 1f, 1f - .68f * w));
                }
            }
            else
            {
                float t = down / 16f;
                Color fade = relay.broken || relay.Depleted ? new Color(1f, .32f, .17f) : Color.white;
                fade.a = (1f - t) * .73f;
                Plane(RelayArt.dome, pos, 0, size * (1f - t * t), fade);
            }
        }
    }
}
