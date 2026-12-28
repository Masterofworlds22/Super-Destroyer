using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // One pose per visible card. This is presentation time, independent of game speed.
    internal sealed class SDLoadoutPortrait
    {
        Pawn pawn;
        float start, phase, speed, amplitude;
        float transitionTime, fromAngle, lastAngle;
        bool resting;
        bool supportsEyes;
        int previousGlance, lastFaceTick;
        float nextFaceUpdate;
        RenderTexture glanceTexture;

        public void Reset()
        {
            pawn = null;
            lastAngle = fromAngle = 0f;
            previousGlance = lastFaceTick = 0;
            nextFaceUpdate = 0f;
            if (glanceTexture != null) UnityEngine.Object.Destroy(glanceTexture);
            glanceTexture = null;
        }

        void Bind(ContractTableParticipant participant, float now)
        {
            Reset();
            pawn = participant.Pawn;
            supportsEyes = pawn.def == ThingDefOf.Human;
            start = transitionTime = now;
            // Deterministic per operator. Never consume simulation randomness on repaint.
            uint seed = unchecked((uint)pawn.thingIDNumber * 2654435761u);
            phase = (participant.Column * 1.63f + (seed & 255) / 320f) % 7.4f;
            speed = .9f + ((seed >> 8) & 255) / 1200f;
            amplitude = 1.65f + ((seed >> 16) & 255) / 540f;
            resting = true;
        }

        // Shift weight onto one side, linger briefly, then ease to neutral.
        static float Lean(float time, float rise, float hold, float fall)
        {
            if (time < 0f || time > rise + hold + fall) return 0f;
            if (time < rise) return Mathf.SmoothStep(0f, 1f, time / rise);
            return Mathf.SmoothStep(1f, 0f, (time - rise - hold) / fall);
        }

        public void Draw(Rect rect, ContractTableParticipant participant, out float angle, out int gaze)
        {
            float now = Time.unscaledTime;
            if (pawn != participant.Pawn) Bind(participant, now);
            var slots = participant.SelectionSlots;
            bool complete = participant.Committed || participant.Session.Closed || participant.Removed ||
                slots.Contains(StratagemKind.AbsoluteDemocracy) || (slots[0].HasValue && slots[1].HasValue && slots[2].HasValue && slots[3].HasValue);
            if (resting != complete)
            {
                fromAngle = lastAngle;
                transitionTime = now;
                resting = complete;
                // A centered glance can change to a focused expression at the same
                // simulation tick. Invalidate even if the gaze direction is unchanged.
                previousGlance = 2;
            }
            float t = (now - start) * speed + phase;
            float cycle = t % 7.4f;
            float lean = Lean(cycle, 1.18f, .42f, 1.07f) - .88f * Lean(cycle - 3.36f, 1.03f, .51f, 1.34f);
            float target = resting ? 0f : amplitude * lean;
            angle = lastAngle = Mathf.SmoothStep(fromAngle, target, (now - transitionTime) / .34f);
            var size = new Vector2(Mathf.Min(256, rect.width), Mathf.Min(360, rect.height));
            gaze = 0;
            // Glances have a different rhythm from weight shifts and include a forward rest.
            bool animatedFace = supportsEyes && SDLoadoutEyes.Enabled;
            if (!resting && animatedFace && now - transitionTime > .25f)
            {
                float glance = (t * 1.09f + phase * .26f) % 5.36f;
                if (glance > .58f && glance < 1.50f) gaze = -1;
                else if (glance > 3.07f && glance < 3.85f) gaze = 1;
            }
            RenderTexture texture = animatedFace ? Glance(size, gaze, now) : null;
            if (texture == null)
            {
                previousGlance = gaze = 0;
                texture = PortraitsCache.Get(pawn, size, Rot4.South, Vector3.zero, 1f, true, true, true, true);
            }
            if (texture == null) return;
            Matrix4x4 old = GUI.matrix;
            try
            {
                if (angle != 0f) GUIUtility.RotateAroundPivot(angle, new Vector2(rect.center.x, rect.y + rect.height * .82f));
                GUI.DrawTexture(rect, texture, ScaleMode.ScaleToFit);
            }
            finally { GUI.matrix = old; }
        }

        RenderTexture Glance(Vector2 size, int gaze, float now)
        {
            // Use one private texture per card for all three directions, so a glance
            // never switches back to the expression cached when the table opened.
            int width = (int)(size.x * 1.25f * Prefs.UIScale), height = (int)(size.y * 1.25f * Prefs.UIScale);
            if (glanceTexture == null || glanceTexture.width != width || glanceTexture.height != height)
            {
                if (glanceTexture != null) UnityEngine.Object.Destroy(glanceTexture);
                glanceTexture = new RenderTexture(width, height, 24)
                    { name = "SD_LoadoutEyes", useMipMap = false, filterMode = FilterMode.Bilinear };
                previousGlance = 2;
            }
            int tick = Find.TickManager.TicksGame;
            if (previousGlance != gaze || !glanceTexture.IsCreated() || (tick != lastFaceTick && now >= nextFaceUpdate))
            {
                if (!SDLoadoutEyes.Render(pawn, glanceTexture, gaze, resting))
                {
                    // A custom head without animated eye nodes must not retry every repaint.
                    supportsEyes = false;
                    UnityEngine.Object.Destroy(glanceTexture);
                    glanceTexture = null;
                    return null;
                }
                previousGlance = gaze;
                // Let blinks finish during a held look, without rendering four new
                // portraits on every GUI frame or advancing animation while paused.
                lastFaceTick = tick;
                nextFaceUpdate = now + .125f + phase * .003f;
            }
            return glanceTexture;
        }
    }

    // Both hooks affect only the return values for the private portrait render.
    // The colonist bar and the pawn on the map retain their normal expressions.
    internal static class SDLoadoutEyes
    {
        static bool checkedMods, enabled;
        static AccessTools.FieldRef<object, Vector3> nativeOffset;
        static AccessTools.FieldRef<object, List<Vector3>> faceOffsets;
        [ThreadStatic] static Pawn drawing;
        [ThreadStatic] static int direction;
        [ThreadStatic] static bool focused;
        [ThreadStatic] static bool applied;

        internal static bool Enabled
        {
            get
            {
                if (!checkedMods)
                {
                    checkedMods = true;
                    if (ModsConfig.IsActive("nals.facialanimation") && ModsConfig.IsActive("nals.facialanimationexperimentals"))
                        Install();
                }
                return enabled;
            }
        }

        static void Install()
        {
            try
            {
                Type type = AccessTools.TypeByName("FacialAnimation.EyeballControllerComp");
                Type layer = AccessTools.TypeByName("FacialAnimation.NLFacialAnimationLayerType");
                var method = type == null || layer == null ? null : type.GetMethod("GetOffsetInner",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly,
                    null, new[] { layer, typeof(bool), typeof(Rot4) }, null);
                if (method?.ReturnType != typeof(Vector3) || !typeof(ThingComp).IsAssignableFrom(type))
                    throw new MissingMethodException("Unrecognized Facial Animation eye renderer.");
                nativeOffset = AccessTools.FieldRefAccess<Vector3>(type.BaseType, "Offset");
                faceOffsets = AccessTools.FieldRefAccess<List<Vector3>>(type.BaseType, "drawOffsetForEachRace");
                if (nativeOffset == null || faceOffsets == null) throw new MissingFieldException("Unrecognized Facial Animation eye offset.");
                var harmony = new Harmony("superdestroyer.prototype.loadoutEyes");
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(SDLoadoutEyes), nameof(EyeOffset)));
                enabled = true;
                InstallBrows(harmony, type.Assembly);
            }
            catch (Exception error) { Disable(error); }
        }

        static void EyeOffset(ThingComp __instance, bool __1, Rot4 __2, ref Vector3 __result)
        {
            if (!__1 || drawing == null || __2 != Rot4.South || !ReferenceEquals(__instance.parent, drawing)) return;
            if (focused)
            {
                // Released operators may already be reading or hauling. NL adds
                // common and per-eye job offsets to the race anchor. Keep the
                // anchor and depth, letting the lids blink over stationary eyes.
                Vector3 anchor = faceOffsets(__instance)[__2.AsInt];
                __result.x = anchor.x;
                __result.z = anchor.z;
            }
            else __result.x += .01f * direction - nativeOffset(__instance).x;
            applied = true;
        }

        static Type browType;
        static FieldInfo controller, layer, graphics, normalGraphics;
        static Def angled;
        static Graphic dummy;

        // Use the pawn's own NL brow style and color. A future change to brow
        // graphics should leave the separate pupil positioning hook operational.
        static void InstallBrows(Harmony harmony, Assembly assembly)
        {
            try
            {
                var part = assembly.GetType("FacialAnimation.NLFacialAnimationPartNode", true);
                var worker = assembly.GetType("FacialAnimation.NLFacialAnimationPartNodeWorker", true);
                var shape = assembly.GetType("FacialAnimation.BrowShapeDef", true);
                browType = assembly.GetType("FacialAnimation.BrowControllerComp", true);
                var method = AccessTools.DeclaredMethod(worker, "GetGraphic", new[] { typeof(PawnRenderNode), typeof(PawnDrawParms) });
                controller = part.GetField("controller");
                layer = part.GetField("layerType");
                graphics = AccessTools.Field(browType.BaseType, "graphicList");
                var collection = graphics.FieldType.GetGenericArguments()[1];
                normalGraphics = AccessTools.Field(collection, "normalGraphicList");
                var pool = assembly.GetType("FacialAnimation.GraphicPool", true);
                dummy = (Graphic)AccessTools.Field(pool, "dummyGraphic")?.GetValue(null);
                angled = GenDefDatabase.GetDef(shape, "angled", false);
                if (method?.ReturnType != typeof(Graphic) || controller == null || layer == null ||
                    graphics == null || normalGraphics == null || angled == null || dummy == null)
                    throw new MissingMemberException("Unrecognized Facial Animation brow renderer.");
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(SDLoadoutEyes), nameof(BrowGraphic)));
            }
            catch (Exception error)
            {
                Log.WarningOnce("[SuperDestroyer] Loadout brow expression unavailable. " + error, 451704);
            }
        }

        static void BrowGraphic(PawnRenderNode __0, PawnDrawParms __1, ref Graphic __result)
        {
            if (!focused || drawing == null || !__1.Portrait || !ReferenceEquals(__1.pawn, drawing)
                || __1.rotDrawMode != RotDrawMode.Fresh || drawing.Dead || __result == null
                || ReferenceEquals(__result, dummy) || !controller.DeclaringType.IsInstanceOfType(__0)) return;
            object comp = controller.GetValue(__0);
            if (!browType.IsInstanceOfType(comp) || !(comp is ThingComp browComp) || !ReferenceEquals(browComp.parent, drawing)
                || InvisibilityUtility.IsPsychologicallyInvisible(drawing) || !(graphics.GetValue(comp) is IDictionary layers)) return;
            object set = layers[layer.GetValue(__0)];
            if (set != null && normalGraphics.GetValue(set) is IDictionary shapes && shapes[angled] is Graphic brow)
                __result = brow;
        }

        internal static bool Render(Pawn pawn, RenderTexture target, int gaze, bool ready)
        {
            if (!enabled || drawing != null || !pawn.health.hediffSet.HasHead) return false;
            try
            {
                drawing = pawn;
                direction = gaze;
                focused = ready;
                applied = false;
                Find.PawnCacheRenderer.RenderPawn(pawn, target, Vector3.zero, 1f, 0f, Rot4.South,
                    renderHead: true, renderHeadgear: true, renderClothes: true, portrait: true);
                return applied;
            }
            catch (Exception error) { Disable(error); return false; }
            finally { drawing = null; direction = 0; focused = false; applied = false; }
        }

        static void Disable(Exception error)
        {
            enabled = false;
            Log.WarningOnce("[SuperDestroyer] Facial Animation portrait glances disabled. " + error, 441703);
        }
    }
}
