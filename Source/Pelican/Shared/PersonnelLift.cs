using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Profile;

namespace SuperDestroyer.PelicanConcept
{
    // The game still owns one real, targetable pawn at the landing cell.
    // Change only its world draw submission. A DrawPos patch would also
    // displace aim points, path overlays and anything reading the pawn's feet.
    sealed class PersonnelLift
    {
        // The deck sits just inside the steel lip. Its face is at row 232 of
        // the 512px canvas. The native standing pawn extends about half a
        // tile below its draw origin. Both parts share a single lift clock.
        const float DeckSize = .962f, Face = .047f, Standing = .50f, Lying = .36f;
        const float FrameSize = 2f; // RimWorld's world cache at cameraZoom 1
        RenderTexture frame;
        Material material;
        Rot4 facing;
        float tilt;
        bool failed;
        static readonly bool FacialAnimation = ModsConfig.IsActive("nals.facialanimation");
        int lastPoseTick = -1;
        bool rebuildFace;

        // The first draw of a paused save can build NL's face nodes before
        // the pawn's first component tick. Rebuild once on resume so the
        // new nodes see the initialized controller, even during step-out.
        internal void Restored() => rebuildFace = FacialAnimation;

        internal void Resume(Pawn pawn)
        {
            if (!rebuildFace) return;
            rebuildFace = false;
            if (pawn?.Spawned == true && !pawn.Dead && pawn.RaceProps.Humanlike)
                pawn.Drawer.renderer.SetAllGraphicsDirty();
        }

        static float Height(HellpodArtExtension art, float progress)
        {
            // Full world-cache frame below the nearest lip on release.
            // The ram coasts just past its stop and seats over the last five ticks.
            float start = -HellpodAperture.StowedDepth(art) - FrameSize * .5f;
            const float peak = 1f - 5f / PersonnelPods.EmergenceTicks;
            return progress < peak
                ? Mathf.SmoothStep(start, Standing + .05f, progress / peak)
                : Mathf.SmoothStep(Standing + .05f, Standing, (progress - peak) / (1f - peak));
        }

        internal static void DrawDeck(Thing_SDPersonnelHellpod pod, HellpodArtExtension art, Vector3 well,
            Material deck, MaterialPropertyBlock paint)
        {
            float face = Height(art, pod.FieldEmergence) - Standing + Face;
            float center = face - (.5f - 232f / 512f) * DeckSize;
            HellpodAperture.Draw(art, deck, paint, well, Vector2.up * center,
                Vector2.right * DeckSize, Vector2.up * DeckSize);
        }

        // A private, temporary version of the same world pose used by the
        // game's pawn atlas. No portrait styling, no second pawn and no
        // per-frame camera work while paused. Native rendering resumes at
        // step-out and immediately if the passenger leaves the well.
        bool DrawRider(Thing_SDPersonnelHellpod pod, Pawn pawn, Vector3 drawLoc, HellpodArtExtension art)
        {
            try
            {
                // A carried passenger can arrive downed. Preserve the game's
                // own lying pose and keep that body centered above the plate.
                bool prone = pawn.GetPosture() != PawnPosture.Standing;
                var renderer = pawn.Drawer.renderer;
                Rot4 rotation = prone && !pawn.Crawling ? renderer.LayingFacing() : pawn.Rotation;
                float angle = prone ? renderer.BodyAngle(PawnRenderFlags.None) : 0f;
                // NL advances eyelids and gaze during the world draw. Reuse
                // the same texture, refreshing only as simulation time advances.
                int tick = Find.TickManager.TicksGame;
                bool refresh = FacialAnimation && pawn.RaceProps.Humanlike && lastPoseTick != tick;
                if (frame == null || facing != rotation || tilt != angle || refresh)
                {
                    if (frame == null)
                    {
                        frame = new RenderTexture(384, 384, 24) {
                            name = "SDPC_PersonnelLift", useMipMap = false, filterMode = FilterMode.Bilinear,
                            wrapMode = TextureWrapMode.Clamp
                        };
                        material = new Material(ShaderDatabase.Cutout) { mainTexture = frame, color = Color.white };
                    }
                    facing = rotation;
                    tilt = angle;
                    PersonnelBrowOrder.Render(pawn, frame, tilt, facing);
                    lastPoseTick = tick;
                }
                Vector3 well = pod.LandingCell.ToVector3Shifted().WithY(drawLoc.y) + art.GroundWellOffset;
                float height = Height(art, pod.FieldEmergence) + (prone ? Lying - Standing : 0f);
                // A prone helmet or foot can project past the side wall.
                // As the deck top clears the lip, withdraw the occlusion
                // plane beneath the rider. Equal and opposite translation
                // keeps the pose fixed on the deck, including on the rebound.
                float clearance = prone ? Mathf.SmoothStep(0f, .55f, Mathf.InverseLerp(.02f, Lying, height)) : 0f;
                well.z -= clearance;
                HellpodAperture.Draw(art, material, null, well, Vector2.up * (height + clearance),
                    Vector2.right * FrameSize, Vector2.up * FrameSize);
                return true;
            }
            catch (Exception error)
            {
                failed = true;
                Release();
                Log.WarningOnce("[SuperDestroyer] Personnel lift unavailable. Restoring normal pawn rendering. " + error, 814709);
                return false;
            }
        }

        internal void Release()
        {
            if (material != null) UnityEngine.Object.Destroy(material);
            if (frame != null) UnityEngine.Object.Destroy(frame);
            material = null;
            frame = null;
        }

        internal static bool OnLift(Pawn pawn, out Thing_SDPersonnelHellpod pod)
            => PersonnelPods.TryGetLift(pawn, out pod) && !pod.Lift.failed && pod.LidEjected && !pawn.Dead
                && !pawn.Flying && !InvisibilityUtility.IsPsychologicallyInvisible(pawn);

        internal static bool DrawNormally(Pawn pawn, DrawPhase phase, ref Vector3 drawLoc)
        {
            if (phase == DrawPhase.EnsureInitialized || !OnLift(pawn, out var pod)) return true;
            var art = PersonnelPods.Art;
            if (art?.GroundRegistered != true) return true;
            if (pod.FieldEmergence >= 1f)
            {
                float height = pawn.GetPosture() == PawnPosture.Standing ? Standing : Lying;
                Vector3 top = pod.LandingCell.ToVector3Shifted().WithY(drawLoc.y) + art.GroundWellOffset + Vector3.forward * height;
                drawLoc = Vector3.Lerp(top, drawLoc, Mathf.SmoothStep(0, 1, pod.StepOutProgress));
                return true;
            }
            // Only the main-thread draw phase uses the cache camera.
            if (phase == DrawPhase.ParallelPreDraw) return false;
            if (InvisibilityUtility.IsHiddenFromPlayer(pawn)) return false;
            return !pod.Lift.DrawRider(pod, pawn, drawLoc, art);
        }
    }

    // NL draws its brows at a higher depth than hair and headgear. The map
    // uses that depth, but the cache camera draws immediately in request
    // order. Keep the pawn's own graphic and put it after the layers it
    // normally covers, only while drawing this passenger's private texture.
    [HarmonyPatch(typeof(PawnRenderTree), nameof(PawnRenderTree.Draw))]
    static class PersonnelBrowOrder
    {
        [ThreadStatic] static Pawn rider;
        [ThreadStatic] static List<PawnGraphicDrawRequest> moved;
        [ThreadStatic] static int original, target;
        [ThreadStatic] static PawnRenderNode brow;

        static bool Prepare() => ModsConfig.IsActive("nals.facialanimation") &&
            AccessTools.Field(typeof(PawnRenderTree), "drawRequests")?.FieldType == typeof(List<PawnGraphicDrawRequest>);

        internal static void Render(Pawn pawn, RenderTexture frame, float tilt, Rot4 facing)
        {
            // The cache camera runs synchronously on the drawing thread.
            rider = pawn;
            try
            {
                Find.PawnCacheRenderer.RenderPawn(pawn, frame, Vector3.zero, 1f, tilt, facing,
                    renderHead: true, renderHeadgear: true, renderClothes: true, portrait: false);
            }
            finally
            {
                rider = null;
                var list = moved;
                moved = null;
                if (list != null && target < list.Count && ReferenceEquals(list[target].node, brow))
                    Move(list, target, original);
                brow = null;
            }
        }

        static void Move(List<PawnGraphicDrawRequest> list, int from, int to)
        {
            var request = list[from];
            list.RemoveAt(from);
            list.Insert(to, request);
        }

        [HarmonyPriority(Priority.First)]
        static void Prefix(PawnDrawParms __0, List<PawnGraphicDrawRequest> ___drawRequests)
        {
            if (rider == null || moved != null || !__0.Cache || !__0.DrawNow || __0.Portrait ||
                !ReferenceEquals(rider, __0.pawn)) return;
            var list = ___drawRequests;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r.node?.Props?.debugLabel != "BrowControllerComp_Basic" || r.material == null) continue;
                int last = i;
                for (int j = i + 1; j < list.Count; j++)
                {
                    var later = list[j];
                    if (later.material == null) continue;
                    if (later.preDrawnComputedMatrix.m13 >= r.preDrawnComputedMatrix.m13 ||
                        later.material.renderQueue != r.material.renderQueue) break;
                    last = j;
                }
                if (last == i) return;
                Move(list, i, last);
                moved = list;
                original = i;
                target = last;
                brow = r.node;
                return;
            }
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.DynamicDrawPhaseAt))]
    static class PersonnelPawnEmergence
    {
        static bool Prefix(Pawn __instance, DrawPhase phase, ref Vector3 drawLoc)
            => PersonnelLift.DrawNormally(__instance, phase, ref drawLoc);
    }

    // At far zoom the native silhouette pass assumes a previous full-body
    // draw populated SilhouetteGraphic. A clipped passenger has no such
    // graphic yet, and a full silhouette would also reveal the hidden body.
    [HarmonyPatch(typeof(SilhouetteUtility), nameof(SilhouetteUtility.ShouldDrawSilhouette))]
    static class PersonnelLiftSilhouette
    {
        static void Postfix(Thing thing, ref bool __result)
        {
            if (__result && thing is Pawn pawn && PersonnelLift.OnLift(pawn, out var pod)
                && pod.FieldEmergence < 1f) __result = false;
        }
    }

    [HarmonyPatch(typeof(MemoryUtility), nameof(MemoryUtility.ClearAllMapsAndWorld))]
    static class PersonnelLiftCleanup
    {
        static void Prefix() => PersonnelPods.ClearLifts();
    }
}
