using System;
using System.Linq;
using HarmonyLib;
using Verse;

namespace SuperDestroyer
{
    public sealed partial class SDMod : Mod
    {
        public new static ModContentPack Content;
        public SDMod(ModContentPack content) : base(content)
        {
            Content = content;
            Settings = GetSettings<SDSettings>();
            new Harmony("superdestroyer.prototype").PatchAll(typeof(SDMod).Assembly);
            SentryAutoloaderFence.InstallDeferred();
            SentryFragments.InstallDeferred();
            Log.Message("[SuperDestroyer] " + SDService.BuildLabel + " initialized. CE-first contracts, four-operator table loadouts, optional LITE equipment and physical transport bridge.");
        }
    }

    public static class SDArgs
    {
        public static string Get(string name, string fallback = "")
        {
            string prefix = "-" + name + "=";
            string arg = Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            return arg == null ? fallback : arg.Substring(prefix.Length);
        }
        public static bool Native => Get("sdMode") != "";
    }
    // Test scenarios now live in a separate, private assembly. Only explicit
    // diagnostics enable the bounded telemetry kept in production.
    internal static class NativeRun
    {
        internal static bool Active => SDArgs.Native;
    }
}
