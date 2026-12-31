using System;
using RimWorld;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;
namespace SuperDestroyer
{
    public static partial class SentryPresentation
    {
        static Material tracerGlowMaterial, tracerCoreMaterial;
        static readonly SentryRigPose identityPose = new SentryRigPose();
        public static string RootFor(Building_SDSentry sentry) => sentry.Art?.rootPath ?? "Things/Sentries/" + SentrySupport.ShortName(sentry.kind);
        public static bool UsesTopDown(Building_SDSentry sentry) => !string.IsNullOrEmpty(sentry.Art?.topDownPath) && sentry.Art?.topDown != null;
        public static float HeadSizeFor(Building_SDSentry sentry) => UsesTopDown(sentry) && sentry.Art.topDownDrawSize > 0
            ? sentry.Art.topDownDrawSize : sentry.Art?.drawSize ?? 3f;
        public static string HeadPathFor(Building_SDSentry sentry) => UsesTopDown(sentry) ? sentry.Art.topDownPath
            : RootFor(sentry) + "/Head" + HeadingFor(sentry.AimAngle);
        public static float HeadRotationFor(Building_SDSentry sentry) => UsesTopDown(sentry) ? sentry.AimAngle
            : Mathf.DeltaAngle(HeadingFor(sentry.AimAngle) * 45f, sentry.AimAngle);
        public static float HeadExposureFor(Building_SDSentry sentry)
        {
            float phase = sentry.state == SentryState.Deploying
                ? (SDService.Tick - sentry.deployTick - SentrySupport.LidEjectionDelayTicks)
                    / (float)(SentrySupport.SetupTicks - SentrySupport.LidEjectionDelayTicks)
                : sentry.state == SentryState.Retracting ? 1f - (SDService.Tick - sentry.retractTick - 30) / 30f : 1f;
            return Mathf.SmoothStep(0, 1, Mathf.Clamp01(phase));
        }
        public static SentryHeadingArt RegistrationFor(Building_SDSentry sentry)
        {
            if (UsesTopDown(sentry)) return sentry.Art.topDown;
            int heading = HeadingFor(sentry.AimAngle);
            return sentry.Art?.headings?.FirstOrDefault(h => h.heading == heading);
        }
        public static bool FullyRegistered(Building_SDSentry sentry) => UsesTopDown(sentry)
            ? sentry.Art.topDown.heading == 0 && sentry.Art.topDown.muzzles?.Count > 0 && sentry.Art.topDownDrawSize > 0
            : sentry.Art != null && sentry.Art.headings != null
                && Enumerable.Range(0, 8).All(i => sentry.Art.headings.Any(h => h.heading == i && h.muzzles?.Count > 0));
        public static bool NativePosesRegistered(Building_SDSentry sentry) => sentry.Art?.deployPoses?.Count >= 8 && sentry.Art?.retractPoses?.Count >= 8;
        public static Vector3 MuzzleFor(Building_SDSentry sentry, int muzzleIndex)
        {
            if (sentry.kind == StratagemKind.SentryTesla) return Coil(sentry);
            SentryHeadingArt registration = RegistrationFor(sentry);
            float size = HeadSizeFor(sentry);
            Vector3 anchor = sentry.TrueCenter();
            if (registration?.muzzles == null || registration.muzzles.Count == 0)
            {
                // Development-only fallback. Acceptance checks require all eight
                // measured image registrations before shipping the authored art.
                return anchor + Vector3.forward.RotatedBy(sentry.AimAngle) * .9f;
            }
            int index = Math.Abs(muzzleIndex % registration.muzzles.Count);
            Vector2 uv = registration.muzzles[index];
            if (sentry.kind == StratagemKind.SentryGatling && registration.rotorBarrelCount > 0 && registration.rotorBarrelWidth > 0)
            {
                float rotorPhase = (sentry.RotorAngle + (muzzleIndex % registration.rotorBarrelCount) * 360f / registration.rotorBarrelCount) * Mathf.Deg2Rad;
                uv = registration.rotorMuzzle + registration.rotorAxisU * Mathf.Cos(rotorPhase) + registration.rotorAxisV * Mathf.Sin(rotorPhase);
            }
            float delta = Mathf.DeltaAngle(registration.heading * 45f, sentry.AimAngle);
            Vector3 local = new Vector3((uv.x - registration.pivot.x) * size, 0,
                (registration.pivot.y - uv.y) * size);
            if (sentry.kind == StratagemKind.SentryMachineGun && UsesTopDown(sentry))
                local.z *= sentry.MachineGunProjection;
            Vector3 offset = new Vector3(registration.headOffset.x, 0, registration.headOffset.y);
            return anchor + offset + local.RotatedBy(delta);
        }
        static SentryRigPose PoseAt(List<SentryRigPose> samples, float phase)
        {
            if (samples == null || samples.Count == 0) return identityPose;
            if (phase <= samples[0].phase) return samples[0];
            for (int n = 1; n < samples.Count; n++)
            {
                SentryRigPose right = samples[n];
                if (phase > right.phase) continue;
                SentryRigPose left = samples[n - 1];
                float fraction = Mathf.InverseLerp(left.phase, right.phase, phase);
                return new SentryRigPose {
                    phase = phase, headAxisX = Vector2.Lerp(left.headAxisX, right.headAxisX, fraction), headAxisY = Vector2.Lerp(left.headAxisY, right.headAxisY, fraction),
                    headOffset = Vector2.Lerp(left.headOffset, right.headOffset, fraction), baseAxisX = Vector2.Lerp(left.baseAxisX, right.baseAxisX, fraction),
                    baseAxisY = Vector2.Lerp(left.baseAxisY, right.baseAxisY, fraction), baseOffset = Vector2.Lerp(left.baseOffset, right.baseOffset, fraction),
                    headOpacity = Mathf.Lerp(left.headOpacity, right.headOpacity, fraction), baseOpacity = Mathf.Lerp(left.baseOpacity, right.baseOpacity, fraction),
                    podOpacity = Mathf.Lerp(left.podOpacity, right.podOpacity, fraction), headClipTop = Mathf.Lerp(left.headClipTop, right.headClipTop, fraction),
                    headClipBottom = Mathf.Lerp(left.headClipBottom, right.headClipBottom, fraction)
                };
            }
            return samples[samples.Count - 1];
        }
        public static void Draw(Building_SDSentry sentry, Vector3 drawLoc)
        {
            // A real closed lid is ejected before any receiver rises through it.
            if (sentry.state == SentryState.Deploying && SDService.Tick < sentry.deployTick + SentrySupport.LidEjectionDelayTicks) return;
            string root = RootFor(sentry);
            float size = sentry.Art?.drawSize ?? 3f;
            SentryRigPose pose = identityPose;
            if (sentry.state == SentryState.Deploying)
                pose = PoseAt(sentry.Art?.deployPoses, Mathf.Clamp01((SDService.Tick - sentry.deployTick - SentrySupport.LidEjectionDelayTicks)
                    / (float)(SentrySupport.SetupTicks - SentrySupport.LidEjectionDelayTicks)));
            else if (sentry.state == SentryState.Retracting)
                pose = PoseAt(sentry.Art?.retractPoses, Mathf.Clamp01((SDService.Tick - sentry.retractTick - 30) / 30f));

            Vector3 center = sentry.TrueCenter().WithY(AltitudeLayer.Building.AltitudeFor());
            DrawSentryBase(sentry, center, MaterialFor(root + "/Base"), pose, size);
            if (sentry.kind == StratagemKind.SentryTesla) { DrawTesla(sentry, center); return; }
            SentryHeadingArt registration = RegistrationFor(sentry);
            float delta = HeadRotationFor(sentry);
            bool topDown = UsesTopDown(sentry);
            float exposure = topDown ? HeadExposureFor(sentry) : 1f;
            float headSize = HeadSizeFor(sentry) * (topDown ? Mathf.Lerp(.72f, 1f, exposure) : 1f);
            Vector2 pivot = registration?.pivot ?? new Vector2(.5f, .5f);
            Vector2 offset = registration?.headOffset ?? Vector2.zero;
            Vector3 registrationOffset = new Vector3((.5f - pivot.x) * headSize, 0, (pivot.y - .5f) * headSize).RotatedBy(delta)
                + new Vector3(offset.x, 0, offset.y);
            Vector3 head = center + registrationOffset;
            head.y += .04f;
            if (SentrySupport.IsMortar(sentry.kind)) MortarKick(sentry, ref head, delta);
            if (!topDown) head += new Vector3(pose.headOffset.x, 0, -pose.headOffset.y).RotatedBy(delta) * size;
            if (topDown && sentry.kind == StratagemKind.SentryMachineGun && pivot.y > MachineGunBody && registration.muzzles?.Count > 0)
                DrawMachineGunHead(sentry, head, pivot, delta, headSize, pose.headOpacity * exposure);
            else if (!topDown || !DrawRecoil(sentry, head, delta, headSize))
                AffinePlane(MaterialFor(HeadPathFor(sentry)), head, delta, headSize,
                    topDown ? Vector2.right : pose.headAxisX, topDown ? Vector2.up : pose.headAxisY,
                    new Color(1, 1, 1, pose.headOpacity * exposure), topDown ? 0 : pose.headClipTop, topDown ? 1 : pose.headClipBottom);
            if (sentry.state == SentryState.Operational || sentry.state == SentryState.Retracting) DrawRotor(sentry);
            if (sentry.state == SentryState.Operational) DrawFiring(sentry);
        }
    }
}
