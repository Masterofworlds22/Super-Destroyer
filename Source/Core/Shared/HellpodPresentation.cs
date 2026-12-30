using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentryPresentation
    {
        // Consumers such as Patriot can retire their dust-only event as soon as it ends.
        internal const int LandingDustTicks = 54;
        // External Hellbomb providers use their own CCE profile and our ground mark.
        public static bool EagleCloudsEnabled => GroundEffects.DrawEagle500 != null;
        public static int PersonnelLandingTicks => GroundEffects.Enabled ? 420 : LandingDustTicks;

        public static void PodImpact(Map map, Vector3 point)
        {
            SentrySupport.Cue("SD_SentryDropImpact", map, point);
            // Emit the stock puff once on impact, never from a repaint or a reload.
            if (!GroundEffects.Enabled && map != null && map == Find.CurrentMap)
                FleckMaker.ThrowDustPuff(point, map, 2.5f);
        }

        // Show less of the drum above the rim without moving the bearing,
        // muzzle or target cell. Pelican's flight adapter has a negative ID
        // and borrows the Gatling kind. Equipment uses the original opening.
        internal static Vector3 SentryRimOffset(Thing_SDSentryDelivery pod) =>
            pod.callId > 0 && SentrySupport.IsDefensePod(pod.kind) ? Vector3.forward * .115f : Vector3.zero;

        public static void DrawHellpod(Thing_SDSentryDelivery pod)
        {
            if (!pod.FlightVisible) return;
            HellpodArtExtension art = pod.Art;
            bool registered = art?.GroundRegistered == true;
            Vector3 rimOffset = registered ? SentryRimOffset(pod) : Vector3.zero;
            int impactDust = 0, impactChunks = 0;
            if (pod.Landed && pod.impactSucceeded && GroundEffects.Enabled)
                EagleBlastRenderer.HellpodLanding(pod.Map, pod.anchor, art, pod.impactTick, pod.DebrisSeed,
                    pod.lidEjected, pod.Opacity, out impactDust, out impactChunks, rimOffset);
            // Keep the real buried shell beneath the entire active turret. Its
            // own hold/fade begins only after that turret finishes retracting.
            int queue = pod.Landed ? 2990 : ShipPresentation.HullRenderQueue - 10;
            Vector3 center = pod.FlightDrawPosition.WithY(pod.Landed ? AltitudeLayer.Building.AltitudeFor() : AltitudeLayer.MoteOverhead.AltitudeFor());
            bool groundArt = pod.Landed && registered;
            if (groundArt) center += rimOffset;
            else if (pod.Landed && art != null) center += new Vector3(art.groundOffset.x, 0, art.groundOffset.y);
            float size = pod.Landed ? art?.landedDrawSize ?? 2.2f : art?.drawSize ?? 2.2f;
            float yaw = pod.Landed ? 0 : pod.FlightYaw - 180f + pod.FlightBank * .35f;
            // Preserve a rigid capsule silhouette. Stretching one oblique image
            // with screen-tangent yaw made the old route resemble a tumbling rock.
            float lengthScale = pod.Landed || pod.flightPathVersion >= 2 ? 1 : Mathf.Lerp(.82f, 1.10f, Mathf.Clamp01(pod.FlightPitch / 90f));
            float widthScale = pod.Landed || pod.flightPathVersion >= 2 ? 1 : 1f + Mathf.Abs(pod.FlightBank) / 350f;
            string path = pod.Braking ? art?.brakingPath ?? BrakingArt
                : pod.lidEjected ? art?.openPath ?? "Things/Sentries/PodOpen" : art?.closedPath ?? "Things/Sentries/PodClosed";
            // Personnel descent reuses this renderer with an unspawned visual
            // adapter; its real Thing.DrawAt still supplies the current map.
            Map ambientMap = pod.Map ?? Find.CurrentMap;
            Color hullTint = AirborneHullTintFor(pod, ambientMap);
            bool hullSelfLit = AirborneHullSelfLitFor(pod);
            float clipBottom = pod.Landed ? art?.groundClipBottom ?? 1 : 1;
            if (pod.Braking && registered)
            {
                // Settle onto the same opening even for a legacy flight in a save.
                float into = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(6, 0, pod.impactTick - SDService.Tick));
                center += rimOffset * into;
                if (pod.flightPathVersion >= 2)
                {
                    // The buried hatch is lower than the flying sprite's lid.
                    // Mask the nose without changing the saved trajectory.
                    center.z -= into * ((.5f - art.lidOrigin.y) * size - art.GroundWellOffset.z);
                    float lip = pod.anchor.z + .5f + art.GroundWellOffset.z + rimOffset.z - .62f;
                    clipBottom = Mathf.Clamp01(.5f + (center.z - lip) / size);
                }
            }
            int footDrawCount = 0; float minSourceZ = 0;
            bool submitted = groundArt ? DrawGroundPod(pod, center, out footDrawCount, out minSourceZ)
                : AffinePlane(MaterialFor(path, queue), center, yaw, size,
                Vector2.right * widthScale, Vector2.up * lengthScale,
                hullTint, pod.Landed ? art?.groundClipTop ?? 0 : 0, clipBottom);
            if (pod.IsEquipmentPod && pod.Landed && pod.lidEjected)
                EquipmentPresentation.Draw(pod, center + art.GroundWellOffset);
            int plasmaEndTick = LaunchPlasmaEndTickFor(pod.flightStartTick, pod.transferEndTick);
            float launchPlasma = LaunchPlasmaIntensityFor(SDService.Tick, pod.flightStartTick, pod.transferEndTick, pod.FlightVisible,
                pod.Landed, pod.Braking, pod.WaitingForLaunch);
            bool plasmaSubmitted = submitted && launchPlasma > .001f;
            if (submitted && !pod.Landed)
            {
                float burn = BrakePower(pod, clipBottom);
                if (burn > .001f && path == BrakingArt && brakeLight != null)
                    AffinePlane(brakeLight, center, yaw, size, Vector2.right * widthScale, Vector2.up * lengthScale,
                        new Color(burn, burn, burn, 1f), 0, clipBottom);
                EagleBlastRenderer.HellpodFlight(pod, ambientMap, center, yaw, size, widthScale, lengthScale,
                    launchPlasma, burn, clipBottom, rimOffset);
            }
            PodDrawn?.Invoke(new SentryPodDrawSample { callId = pod.callId, tick = SDService.Tick,
                impactDustDrawCount = impactDust, impactChunkDrawCount = impactChunks,
                queue = queue, grounded = pod.Landed, submitted = submitted, position = center, phase = pod.FlightPhase,
                retroIntensity = pod.RetroIntensity, pitch = pod.FlightPitch, bank = pod.FlightBank, yaw = yaw,
                launchPlasmaIntensity = launchPlasma, launchPlasmaSubmitted = plasmaSubmitted,
                hullTint = hullTint, hullSelfLit = hullSelfLit,
                launchPlasmaEndTick = plasmaEndTick, launchPlasmaFadeStartTick = Mathf.Max(pod.flightStartTick, plasmaEndTick - LaunchPlasmaFadeTicks),
                flightPathVersion = pod.flightPathVersion, groundArt = groundArt,
                groundClosedLid = groundArt && !pod.lidEjected,
                groundTopPath = groundArt ? art.groundTopPath : null, groundFootPath = groundArt ? art.groundFootPath : null,
                groundFootPhase = groundArt ? GroundFootPhaseFor(pod) : 0, groundFootDrawCount = footDrawCount,
                groundMinSourceZ = minSourceZ, groundMeshCount = groundFootMeshes.Count,
                groundMountPosition = groundArt ? center + art.GroundMountOffset : Vector3.zero,
                groundWellPosition = groundArt ? center + art.GroundWellOffset : Vector3.zero });
        }

        public static void DrawPersonnelLanding(Map map, IntVec3 cell, HellpodArtExtension art, int impact,
            int id, bool lidEjected, float opacity)
        {
            // Patriot requests just the dust with null pod art. Its touchdown
            // plume is independent of our pod impact switch and leaves no print.
            if (art != null && !GroundEffects.Enabled) return;
            EagleBlastRenderer.HellpodLanding(map, cell, art, impact, unchecked(id * 486187739),
                lidEjected, opacity, out _, out _);
        }

        public static void DrawHellpodLid(Thing_SDHellpodLid lid)
        {
            float size = PodArt?.lidDrawSize ?? 1.2f;
            int queue = lid.Airborne ? SDMapLighting.PersonnelLidQueue : 3000;
            Vector3 position = lid.DrawPos;
            float foreshortening = 1f;
            if (lid.Airborne)
            {
                float t = lid.FlightProgress;
                // The disk tips as it spins, then lies flat on its landing cell.
                float tilt = Mathf.Sin(t * Mathf.PI) * Mathf.Sin(t * Mathf.PI * 3.5f);
                foreshortening -= .74f * tilt * tilt;
            }
            int landed = SDService.Tick - lid.landTick;
            if (landed < 0 || (landed < 16 && GroundEffects.Enabled))
                EagleBlastRenderer.HellpodLid(lid, landed);
            Plane(MaterialFor(PodArt?.lidPath ?? "Things/Sentries/PodLid", queue), position,
                lid.DrawYaw, new Vector3(size, 1, size * foreshortening), new Color(1, 1, 1, lid.Opacity));
        }
    }
}
