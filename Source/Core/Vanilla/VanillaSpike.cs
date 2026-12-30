using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Explicit incomplete backend boundary. These are SD-owned unavailable
    // feature gates, never substitute CombatExtended runtime types.
    public static class VanillaSpike
    {
        public const string Unavailable = "This stratagem is unavailable with the current combat backend.";
        public static bool Supported(StratagemKind kind) => kind == StratagemKind.AbsoluteDemocracy || kind == StratagemKind.Activate || kind == StratagemKind.Precision || kind == StratagemKind.Railcannon || OrbitalFields.IsOrbital(kind) || SmokeStrike.IsSmoke(kind) || kind == StratagemKind.Airburst || kind == StratagemKind.Gatling || kind == StratagemKind.Laser || kind == StratagemKind.Barrage380 || kind == StratagemKind.Barrage120 || kind == StratagemKind.BarrageWalking || kind == StratagemKind.Strafe || EagleAirstrikes.IsAirstrike(kind) || kind == StratagemKind.Bomb500 || kind == StratagemKind.Pelican || kind == StratagemKind.ShieldRelay || kind == StratagemKind.SentryMachineGun || kind == StratagemKind.SentryGatling || kind == StratagemKind.SupportEAT17 || kind == StratagemKind.SentryAutocannon || kind == StratagemKind.SupportMG43 || kind == StratagemKind.SupportGR8 || kind == StratagemKind.SupportAC8 || kind == StratagemKind.SupportAPW1 || kind == StratagemKind.SupportLAS98 || kind == StratagemKind.SupportGL21 || kind == StratagemKind.SupportMG206 || kind == StratagemKind.SupportFLAM40 || kind == StratagemKind.SupportARC3 || kind == StratagemKind.SupportM105 || kind == StratagemKind.SupportCQC1 || kind == StratagemKind.SupportMLS4X || kind == StratagemKind.SentryRocket;
        public static bool Reject(out string reason) { reason = Unavailable; return false; }
        public static void RequireUnsupportedNeverDispatched() => throw new InvalidOperationException(Unavailable);
        public static void ValidateLoadedGame(GameComponent_SD registry)
        {
            if (registry.contracts.Any(c => c.loadout != null && c.loadout.Any(k => !Supported(k)))
                || registry.calls.Any(c => !Supported(c.kind)))
                throw new InvalidOperationException("This save contains stratagem data for a different combat backend. Restore the original mod configuration before loading.");
        }
    }
    public sealed partial class SDMod : Mod
    {
        public new static ModContentPack Content;
        public SDMod(ModContentPack content) : base(content)
        {
            Content = content;
            Settings = GetSettings<SDSettings>();
            if (LoadedModManager.RunningModsListForReading.Any(m => m.PackageIdPlayerFacing.Equals("ceteam.combatextended", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Combat Extended is active. Load the matching Super Destroyer combat backend.");
            new Harmony("superdestroyer.prototype").PatchAll(typeof(SDMod).Assembly);
            Log.Message("[SuperDestroyer] " + SDService.BuildLabel + " RimWorld combat backend initialized.");
        }
    }
    public static class SDArgs
    {
        public static string Get(string name, string fallback = "")
        {
            string prefix = "-" + name + "=";
            string arg = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            return arg == null ? fallback : arg.Substring(prefix.Length);
        }
        public static bool Native => Get("sdMode") != "";
    }
}
