using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed class SDSettings : ModSettings
    {
        int pricePercent = 100;
        public int PricePercent
        {
            get => pricePercent;
            set => pricePercent = Mathf.Clamp(value, 0, 1000);
        }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref pricePercent, "stratagemPricePercent", 100);
            PricePercent = pricePercent;
        }
    }

    public sealed partial class SDMod
    {
        internal static SDSettings Settings { get; private set; }
        public override string SettingsCategory() => "Super Destroyer";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            float w = Mathf.Min(inRect.width, 620f);
            Rect Row(float y, float height) => new Rect(inRect.x, inRect.y + y, w, height);
            int percent = Settings.PricePercent;
            string price = percent == 0 ? "Free" : (percent / 100f).ToString("0.##") + "×";
            Widgets.Label(Row(0, 28), "Stratagem price multiplier    " + price);
            Settings.PricePercent = Mathf.RoundToInt(Widgets.HorizontalSlider(Row(32, 32), percent, 0, 1000,
                leftAlignedLabel: "0×", rightAlignedLabel: "10×", roundTo: 5));
            Rect presets = Row(78, 32);
            float third = (w - 16) / 3f;
            if (Widgets.ButtonText(new Rect(presets.x, presets.y, third, 32), "Free")) Settings.PricePercent = 0;
            if (Widgets.ButtonText(new Rect(presets.x + third + 8, presets.y, third, 32), "Default (1×)")) Settings.PricePercent = 100;
            if (Widgets.ButtonText(new Rect(presets.xMax - third, presets.y, third, 32), "Maximum (10×)")) Settings.PricePercent = 1000;

            Widgets.Label(Row(124, 76), "Applies to new loadouts, including ship and fleet fees. Each price rounds up to whole silver. Prepaid contracts keep their original cost.");
            Widgets.Label(Row(208, 24), "Cinematic Combat Effects");
            Widgets.Label(Row(238, 100), GroundEffects.Enabled
                ? "Adjust crater and burn lifetimes or enable Home area cleaning in the Cinematic Combat Effects settings. " +
                    (GroundEffects.DrawEagle500 != null ? "Cinematic impacts and mushroom clouds are active." : "Update Cinematic Combat Effects to enable mushroom clouds.")
                : "Standard impacts are active. Enable Cinematic Combat Effects for enhanced impacts, craters, burn trails and optional Home area cleaning.");
        }
    }
}
