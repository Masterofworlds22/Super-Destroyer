using RimWorld;
using Verse;

namespace SuperDestroyer
{
    public sealed partial class Building_SDSentry
    {
        // Transient audio only. Loading a saved burst must never replay an old tail.
        int machineGunReleaseTick = -1;

        void PlayMachineGunShot(Verb_SDSentry verb)
        {
            if (Map != Find.CurrentMap) { machineGunReleaseTick = -1; return; }
            SentrySupport.Cue("SD_SentryMachineGunShot", Map, lastEmissionSource);
            // A shot can resume after a one-tick hold. Check the deadline after
            // the verb advances so that shot can extend the current burst.
            machineGunReleaseTick = lastEmissionTick + verb.verbProps.ticksBetweenBurstShots + 1;
        }

        void CheckMachineGunRelease(int now)
        {
            if (machineGunReleaseTick < 0) return;
            if (Map != Find.CurrentMap) { machineGunReleaseTick = -1; return; }
            if (now < machineGunReleaseTick) return;
            machineGunReleaseTick = -1;
            SentrySupport.Cue("SD_SentryMachineGunRelease", Map, lastEmissionSource);
        }
    }

    public sealed partial class Verb_SDSentry
    {
        internal bool Recovering(StratagemKind kind, int lastShot)
        {
            int cycle = SentrySupport.CycleTicks(kind);
            if (cycle <= 0 || volleyStartTick < 0) return false;
            if (SDService.Tick < volleyStartTick + cycle) return true;
            // A held burst may finish late after smoke, EMP or traverse. Keep
            // the gap after its last shot instead of immediately firing again.
            if (kind != StratagemKind.SentryMachineGun) return false;
            int gap = cycle - (verbProps.burstShotCount - 1) * verbProps.ticksBetweenBurstShots;
            return SDService.Tick < lastShot + gap;
        }

        // An absent pawn also fails the smoke visibility test. Drop it before
        // entering the smoke hold, which is meant for live obscured targets.
        // Preserve the volley clock so reacquiring cannot bypass recovery.
        bool ResolveMachineGunBurst()
        {
            if (Sentry?.kind != StratagemKind.SentryMachineGun) return false;
            if (state != VerbState.Bursting || volleyShots <= 0 || !Sentry.IsOperational) return true;
            var t = currentTarget.Thing;
            if (t != null && t.Spawned && t.Map == Sentry.Map && t.HostileTo(Sentry)
                && !(t is Pawn pawn && (pawn.Downed || pawn.Dead)))
            {
                if (SmokeBlocked) return false;
                if (Sentry.CanContinueTarget(t)) { RememberAim(currentTarget); return true; }
            }
            Reset();
            Sentry.SetBurstTarget(LocalTargetInfo.Invalid);
            return true;
        }
    }

    public static partial class SentrySupport
    {
        internal static bool IsMachineGun(StratagemKind? kind) =>
            kind == StratagemKind.SentryMachineGun || kind == StratagemKind.SentryGatling;

        public static bool IsMortar(StratagemKind kind) => kind == StratagemKind.SentryMortar || kind == StratagemKind.SentryMortarEMS
            || kind == StratagemKind.SentryMortarGas;
        internal static bool IsEnergy(StratagemKind kind) => kind == StratagemKind.SentryLaser || kind == StratagemKind.SentryTesla;
        internal static bool IsStream(StratagemKind kind) => kind == StratagemKind.SentryFlame || kind == StratagemKind.SentryLaser;
        internal static bool OwnsFireControl(StratagemKind kind) => IsMortar(kind) || IsStream(kind) || kind == StratagemKind.SentryTesla;
        public static bool IsSentry(StratagemKind kind) => IsMachineGun(kind) || OwnsFireControl(kind)
            || kind == StratagemKind.SentryAutocannon || kind == StratagemKind.SentryRocket;
        public static int Capacity(StratagemKind kind) => kind == StratagemKind.SentryFlame ? 900
            : kind == StratagemKind.SentryMortarGas ? 23
            : kind == StratagemKind.SentryMortarEMS ? 36
            : kind == StratagemKind.SentryMortar ? 96 : IsMachineGun(kind) ? 600
            : kind == StratagemKind.SentryAutocannon ? 36 : kind == StratagemKind.SentryRocket ? 32 : 0;
        public static int CycleTicks(StratagemKind kind) => kind == StratagemKind.SentryTesla ? 90
            : IsStream(kind) ? 6
            : kind == StratagemKind.SentryMortarGas ? 270
            : kind == StratagemKind.SentryMortarEMS ? 180
            : kind == StratagemKind.SentryMortar ? 450 : kind == StratagemKind.SentryMachineGun ? 60
            : kind == StratagemKind.SentryAutocannon ? 120
            : kind == StratagemKind.SentryRocket ? RocketShotTicks : 0;
        public static float TurnSpeed(StratagemKind kind) => kind == StratagemKind.SentryFlame ? 3f
            : IsMachineGun(kind) ? 3f
            : kind == StratagemKind.SentryAutocannon ? 1.5f : 2f;
        public static string ShortName(StratagemKind kind) => kind == StratagemKind.SentryTesla ? "Tesla"
            : kind == StratagemKind.SentryLaser ? "Laser"
            : kind == StratagemKind.SentryFlame ? "Flame"
            : kind == StratagemKind.SentryMortarGas ? "MortarGas"
            : kind == StratagemKind.SentryMortarEMS ? "MortarEMS"
            : kind == StratagemKind.SentryMortar ? "Mortar" : kind == StratagemKind.SentryMachineGun ? "MachineGun"
            : kind == StratagemKind.SentryGatling ? "Gatling"
            : kind == StratagemKind.SentryAutocannon ? "Autocannon" : "Rocket";
        public static string DefName(StratagemKind kind) => kind == StratagemKind.SentryRocket ? "SD_SentryRocketTurret" : "SD_Sentry" + ShortName(kind);
        public static StratagemKind KindForDef(string defName) => defName == "SD_SentryTesla" ? StratagemKind.SentryTesla
            : defName == "SD_SentryLaser" ? StratagemKind.SentryLaser
            : defName == "SD_SentryFlame" ? StratagemKind.SentryFlame
            : defName == "SD_SentryMortarGas" ? StratagemKind.SentryMortarGas
            : defName == "SD_SentryMortarEMS" ? StratagemKind.SentryMortarEMS
            : defName == "SD_SentryMortar" ? StratagemKind.SentryMortar
            : defName == "SD_SentryMachineGun" ? StratagemKind.SentryMachineGun
            : defName == "SD_SentryAutocannon" ? StratagemKind.SentryAutocannon
            : defName == "SD_SentryRocketTurret" ? StratagemKind.SentryRocket : StratagemKind.SentryGatling;
    }
}
