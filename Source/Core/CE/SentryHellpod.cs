using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed class HellpodFootTransform
    {
        public Vector3 center, axisU, axisV;
    }
    public sealed class HellpodGroundPose
    {
        public float phase;
        public List<HellpodFootTransform> feet = new List<HellpodFootTransform>();
    }
    // Registrations belong to the extracted source camera. Image UV +Y points
    // down; native foot transforms retain source XYZ until ground clipping.
    public sealed class HellpodArtExtension : DefModExtension
    {
        public string closedPath = "Things/Sentries/PodClosed";
        public string brakingPath = "Things/Sentries/PodBraking";
        public string openPath = "Things/Sentries/PodOpen";
        public string lidPath = "Things/Sentries/PodLid";
        public float drawSize = 2.2f, landedDrawSize = 2.2f, lidDrawSize = 1.2f;
        public float groundClipTop, groundClipBottom = 1f;
        public Vector2 groundOffset;
        public Vector2 lidOrigin = new Vector2(.5f, .35f);
        public int sourceThrusterCount = 6;
        public List<Vector2> thrusters = new List<Vector2>();
        public string groundTopPath, groundFootPath;
        public float groundTopDrawSize, groundWorldScale, groundFootCanvasMetres = 1;
        public Vector2 groundTopOriginUV = new Vector2(.5f, .5f), groundWellOriginUV = new Vector2(.5f, .5f), groundMountOffset;
        public int groundFoldTicks = 36;
        public List<HellpodGroundPose> groundFootPoses = new List<HellpodGroundPose>();
        public bool GroundRegistered => !string.IsNullOrEmpty(groundTopPath) && !string.IsNullOrEmpty(groundFootPath)
            && groundTopDrawSize > 0 && groundWorldScale > 0 && groundFootCanvasMetres > 0
            && groundFootPoses?.Count >= 8 && groundFootPoses.TrueForAll(p => p.feet?.Count == 3);
        public Vector3 GroundMountOffset => new Vector3(groundMountOffset.x, 0, groundMountOffset.y);
        public Vector3 GroundWellOffset => GroundMountOffset + new Vector3((groundWellOriginUV.x - groundTopOriginUV.x) * groundTopDrawSize,
            0, (groundTopOriginUV.y - groundWellOriginUV.y) * groundTopDrawSize);
    }

    // An entirely visual, passable lid. There are deliberately no damage,
    // explosion, collision or hit-point operations in this class.
    public sealed class Thing_SDHellpodLid : Thing
    {
        public const int FlightTicks = 45, HoldTicks = 480, FadeTicks = 120;
        public int callId, launchTick = -1, landTick = -1, fadeStartTick = -1, endTick = -1;
        public Vector3 launchPosition, landingPosition;
        public float yaw, spin;
        public bool landed;
        public bool Airborne => SDService.Tick < landTick;
        public float Opacity => fadeStartTick < 0 ? 1 : Mathf.Clamp01((endTick - SDService.Tick) / (float)FadeTicks);
        public float FlightProgress => Mathf.InverseLerp(launchTick, landTick, SDService.Tick);
        public float DrawYaw => yaw + spin * (Mathf.Min(SDService.Tick, landTick) - launchTick);
        public Vector3 CurrentPosition
        {
            get
            {
                float t = FlightProgress;
                Vector3 position = Vector3.Lerp(launchPosition, landingPosition, t);
                // RimWorld projection represents visual height by a northward
                // offset; render altitude only controls draw order.
                position.z += 1.8f * 4f * t * (1f - t);
                return position;
            }
        }
        public override Vector3 DrawPos => CurrentPosition.WithY(Airborne
            ? AltitudeLayer.MoteOverhead.AltitudeFor() : AltitudeLayer.Item.AltitudeFor());
        public override bool BlocksPawn(Pawn p) => false;

        public void Initialize(Thing_SDSentryDelivery pod)
        {
            callId = pod.callId; launchTick = SDService.Tick;
            landTick = launchTick + FlightTicks; fadeStartTick = landTick + HoldTicks; endTick = fadeStartTick + FadeTicks;
            launchPosition = SentrySupport.Center(pod.anchor);
            HellpodArtExtension art = pod.Art;
            if (art?.GroundRegistered == true)
                launchPosition += art.GroundWellOffset + SentryPresentation.SentryRimOffset(pod);
            else if (art != null)
            {
                launchPosition.x += art.groundOffset.x;
                launchPosition.z += art.groundOffset.y;
                launchPosition.x += (art.lidOrigin.x - .5f) * art.landedDrawSize;
                launchPosition.z += (.5f - art.lidOrigin.y) * art.landedDrawSize;
            }
            // Sample once per actual ejection, then Scribe the complete result.
            // Reused first-call IDs in fresh test saves must not dictate its side.
            yaw = Rand.Range(0f, 360f);
            float distance = Rand.Range(2.4f, 4.8f);
            spin = (Rand.Bool ? 1f : -1f) * Rand.Range(11f, 17f);
            landingPosition = launchPosition + Vector3.forward.RotatedBy(yaw) * distance;
            landingPosition.x = Mathf.Clamp(landingPosition.x, .05f, pod.Map.Size.x - .05f);
            landingPosition.z = Mathf.Clamp(landingPosition.z, .05f, pod.Map.Size.z - .05f);
        }
        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref callId, "sdLidCall"); Scribe_Values.Look(ref launchTick, "sdLidLaunch", -1);
            Scribe_Values.Look(ref landTick, "sdLidLand", -1); Scribe_Values.Look(ref fadeStartTick, "sdLidFade", -1);
            Scribe_Values.Look(ref endTick, "sdLidEnd", -1); Scribe_Values.Look(ref launchPosition, "sdLidSource");
            Scribe_Values.Look(ref landingPosition, "sdLidDestination"); Scribe_Values.Look(ref yaw, "sdLidYaw");
            Scribe_Values.Look(ref spin, "sdLidSpin"); Scribe_Values.Look(ref landed, "sdLidLanded");
        }
        protected override void Tick()
        {
            if (SDService.Tick >= endTick) { Destroy(DestroyMode.Vanish); return; }
            if (!landed && SDService.Tick >= landTick)
            {
                landed = true;
                // Move the visual map registration only. The lid neither wipes
                // occupants nor blocks their cell, even when it lands on them.
                Position = landingPosition.ToIntVec3();
            }
        }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false) => SentryPresentation.DrawHellpodLid(this);
    }
}
