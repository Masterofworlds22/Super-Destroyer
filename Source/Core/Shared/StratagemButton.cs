using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // A presentation-only view of the existing status clocks. It never changes
    // availability, charges or native Command interaction behavior.
    public static class SDStratagemButton
    {
        public const float HeaderHeight = 15f;
        public const float FrameThickness = 2f;
        public static readonly Color Hd2IvoryColor = new Color(254f / 255f, 1f, 239f / 255f, 1f);
        static readonly Dictionary<string, Texture2D> nativePhaseTextures = new Dictionary<string, Texture2D>();
        static readonly Dictionary<string, Texture2D> ivoryPhaseTextures = new Dictionary<string, Texture2D>();

        // Command-only palette variants leave the original icon sources used
        // by map labels and other readers intact. Cache misses as null, while
        // retaining the caller's fallback rather than caching that fallback.
        public static Texture CommandPhaseTexture(Texture original, bool ivory, Texture fallback = null)
        {
            if (original == null || original == BaseContent.BadTex || original == BaseContent.WhiteTex || original.name.NullOrEmpty())
                return fallback ?? original ?? BaseContent.BadTex;
            Dictionary<string, Texture2D> cache = ivory ? ivoryPhaseTextures : nativePhaseTextures;
            if (!cache.TryGetValue(original.name, out Texture2D variant))
            {
                variant = ContentFinder<Texture2D>.Get("UI/Phases/" + (ivory ? "Ivory/" : "Native/") + original.name, false);
                cache[original.name] = variant;
            }
            return variant ?? fallback ?? original;
        }

        public static Rect IconRect(Rect command, string label, bool shrunk = false)
        {
            if (shrunk) return command.ContractedBy(2f);
            // Use one fixed canvas for every stratagem. Native names may paint
            // over its lower edge; label wrapping must never shrink the icon.
            return new Rect(command.x + 4f, command.y + HeaderHeight + 2f,
                Mathf.Max(1f, command.width - 8f), Mathf.Max(1f, command.height - HeaderHeight - 5f));
        }

        // The production icons are square. Match the native fitted canvas,
        // including scale, without changing its artwork or label allocation.
        public static Rect FrameRect(Rect art, float scale = 1f)
        {
            float side = Mathf.Max(0f, Mathf.Min(art.width, art.height) * scale);
            return new Rect(art.center.x - side * .5f, art.center.y - side * .5f, side, side);
        }

        public static Rect PixelAlignedFrameRect(Rect frame)
        {
            float sx = Screen.width > 0 && UI.screenWidth > 0 ? Screen.width / (float)UI.screenWidth : 1f;
            float sy = Screen.height > 0 && UI.screenHeight > 0 ? Screen.height / (float)UI.screenHeight : 1f;
            return Rect.MinMaxRect(Mathf.Round(frame.xMin * sx) / sx, Mathf.Round(frame.yMin * sy) / sy,
                Mathf.Round(frame.xMax * sx) / sx, Mathf.Round(frame.yMax * sy) / sy);
        }

        public static void DrawIconFrame(Rect frame, Color color)
        {
            frame = PixelAlignedFrameRect(frame);
            if (frame.width <= 0f || frame.height <= 0f) return;
            Color oldColor = GUI.color;
            try
            {
                GUI.color = color;
                float sx = Screen.width > 0 && UI.screenWidth > 0 ? Screen.width / (float)UI.screenWidth : 1f;
                float sy = Screen.height > 0 && UI.screenHeight > 0 ? Screen.height / (float)UI.screenHeight : 1f;
                float horizontal = Mathf.Min(Mathf.Max(1f, Mathf.Round(FrameThickness * sy)) / sy, frame.height * .5f);
                float vertical = Mathf.Min(Mathf.Max(1f, Mathf.Round(FrameThickness * sx)) / sx, frame.width * .5f);
                GUI.DrawTexture(new Rect(frame.x, frame.y, frame.width, horizontal), BaseContent.WhiteTex);
                GUI.DrawTexture(new Rect(frame.x, frame.yMax - horizontal, frame.width, horizontal), BaseContent.WhiteTex);
                // Exclude the corners so translucent frames never double-blend.
                float middle = Mathf.Max(0f, frame.height - 2f * horizontal);
                GUI.DrawTexture(new Rect(frame.x, frame.y + horizontal, vertical, middle), BaseContent.WhiteTex);
                GUI.DrawTexture(new Rect(frame.xMax - vertical, frame.y + horizontal, vertical, middle), BaseContent.WhiteTex);
            }
            finally { GUI.color = oldColor; }
        }

        public static float FillProgress(SDCommands.Status state, bool disabled)
        {
            if (state == null) return 0f;
            SDStratagemPhase phase = state.presentation.Phase;
            if (phase == SDStratagemPhase.Ready) return disabled ? 0f : 1f;
            if (phase == SDStratagemPhase.Unavailable) return 0f;
            if (phase == SDStratagemPhase.Activating || phase == SDStratagemPhase.Ongoing || phase == SDStratagemPhase.Impact) return 1f;
            return Mathf.Clamp01(state.presentation.Progress0To1);
        }

        public static Rect ColorFillRect(Rect art, float progress)
        {
            float height = art.height * Mathf.Clamp01(progress);
            return new Rect(art.x, art.y, art.width, height);
        }

        public static void DrawIcon(Rect art, Texture texture, SDCommands.Status state, bool disabled,
            bool lowLight, Color color, float scale = 1f, Vector2 proportions = default,
            Rect texCoords = default, float angle = 0f, Texture whiteTexture = null, Color? frameColor = null, bool formation = false)
        {
            Color oldColor = GUI.color;
            try
            {
                void Paint(Rect area, Texture layer, bool pale, bool grey = false)
                {
                    if (formation) FleetAssault.DrawIcon(FrameRect(area, scale), texture, pale || grey ? Color.white : FleetAssault.Gold);
                    else Widgets.DrawTextureFitted(area, layer, scale, proportions, texCoords, angle, grey ? TexUI.GrayscaleGUI : null);
                }
                Texture native = CommandPhaseTexture(texture, false, texture);
                Texture white = CommandPhaseTexture(texture, true, whiteTexture ?? BaseContent.BadTex);
                SDStratagemPhase phase = state?.presentation.Phase ?? SDStratagemPhase.Ready;
                Color nativeColor = new Color(color.r, color.g, color.b, color.a * (lowLight ? .6f : 1f));
                Color whiteColor = Hd2IvoryColor; whiteColor.a = nativeColor.a;
                Color nativeFrameColor = frameColor ?? Hd2IvoryColor;
                nativeFrameColor.a *= nativeColor.a;
                Color whiteFrameColor = Hd2IvoryColor; whiteFrameColor.a = nativeFrameColor.a;
                Rect frame = FrameRect(art, scale);
                if (phase == SDStratagemPhase.Unavailable || (phase == SDStratagemPhase.Ready && disabled))
                {
                    GUI.color = new Color(nativeColor.r * .66f, nativeColor.g * .66f, nativeColor.b * .66f, nativeColor.a);
                    Paint(art, native, false, true);
                    float gray = nativeFrameColor.grayscale * .66f;
                    DrawIconFrame(frame, new Color(gray, gray, gray, nativeFrameColor.a));
                    return;
                }
                bool whiteBase = phase == SDStratagemPhase.Cooldown || phase == SDStratagemPhase.Ongoing || phase == SDStratagemPhase.Impact;
                GUI.color = whiteBase ? whiteColor : nativeColor;
                Paint(art, whiteBase ? white : native, whiteBase);
                DrawIconFrame(frame, whiteBase ? whiteFrameColor : nativeFrameColor);
                if (phase != SDStratagemPhase.Inbound && phase != SDStratagemPhase.Cooldown) return;
                float progress = FillProgress(state, disabled);
                if (progress <= 0f) return;
                Texture sweep = phase == SDStratagemPhase.Inbound ? white : native;
                GUI.color = phase == SDStratagemPhase.Inbound ? whiteColor : nativeColor;
                if (progress >= 1f)
                {
                    Paint(art, sweep, phase == SDStratagemPhase.Inbound);
                    DrawIconFrame(frame, phase == SDStratagemPhase.Inbound ? whiteFrameColor : nativeFrameColor);
                    return;
                }
                // Both real phase timers reveal top-to-bottom. Clip the full
                // fitted image, preserving native/white registration and UVs.
                Rect clip = ColorFillRect(art, progress);
                GUI.BeginClip(clip);
                try
                {
                    Rect localArt = new Rect(art.x - clip.x, art.y - clip.y, art.width, art.height);
                    Paint(localArt, sweep, phase == SDStratagemPhase.Inbound);
                    DrawIconFrame(FrameRect(localArt, scale), phase == SDStratagemPhase.Inbound ? whiteFrameColor : nativeFrameColor);
                }
                finally { GUI.EndClip(); }
            }
            finally { GUI.color = oldColor; }
        }

        public static string HeaderText(SDCommands.Status state, bool disabled)
        {
            if (state == null) return "";
            SDStratagemPresentation phase = state.presentation;
            switch (phase.Phase)
            {
                case SDStratagemPhase.Inbound: return "IN " + SDCommands.Countdown(phase.RemainingTicks);
                case SDStratagemPhase.Ongoing: return "ONGOING";
                case SDStratagemPhase.Impact: return "IMPACT";
                case SDStratagemPhase.Cooldown: return "CD " + SDCommands.Countdown(phase.RemainingTicks);
                case SDStratagemPhase.Ready: return disabled ? "BLOCKED" : state.ready ? "READY" : state.badge ?? "READY";
            }
            string text = state.badge ?? "";
            if (phase.Phase == SDStratagemPhase.Activating && (text.NullOrEmpty() || text == "READY" || text == "USED" || text == "EMPTY")) return "ACTIVATE";
            if (text == "UNAVAILABLE") return "N/A";
            if (text == "ENTERING") return "INPUT";
            if (text == "PAYLOAD") return "ACTIVE";
            if (text.StartsWith("QUEUED ")) return "Q " + text.Substring(7);
            return text;
        }

        public static void DrawHeader(Rect command, SDCommands.Status state, bool disabled, string stock, KeyBindingDef hotKey)
        {
            Color oldColor = GUI.color; GameFont oldFont = Text.Font;
            TextAnchor oldAnchor = Text.Anchor; bool oldWrap = Text.WordWrap;
            try
            {
                Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleLeft; Text.WordWrap = false;
                float left = command.x + 4f;
                // Native Command paints its key hint at the upper left and its
                // stock at the upper right. Reserve both rather than cover them.
                if (hotKey != null && hotKey.MainKey != KeyCode.None)
                    left += Text.CalcSize(hotKey.MainKey.ToStringReadable()).x + 4f;
                float stockWidth = stock.NullOrEmpty() ? 0f : Text.CalcSize(stock).x + 5f;
                Rect header = new Rect(left, command.y + 1f, Mathf.Max(0f, command.xMax - 4f - stockWidth - left), HeaderHeight);
                SDStratagemPhase phase = state.presentation.Phase;
                GUI.color = phase == SDStratagemPhase.Unavailable ? new Color(.75f, .77f, .8f)
                    : phase == SDStratagemPhase.Ready && disabled ? new Color(1f, .67f, .55f)
                    : new Color(.96f, .96f, .93f);
                Widgets.Label(header, HeaderText(state, disabled));
            }
            finally { GUI.color = oldColor; Text.Font = oldFont; Text.Anchor = oldAnchor; Text.WordWrap = oldWrap; }
        }
    }
}
