using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // New barrages use the existing physical/saved shot owner. These are CE
    // adaptations; they do not alter the accepted 380 profile or old manifests.
    public sealed class OrbitalBarrageProfile
    {
        public readonly StratagemKind kind;
        public readonly string id;
        public readonly string projectileDef;
        public readonly int shots, salvoSize, shellInterval, salvoPeriod;
        public readonly int launchWait, flightTicks;
        public readonly float launchSpeed;
        public readonly float scatterRadius, blastRadius, advancePerSecond;
        public OrbitalBarrageProfile(StratagemKind kind, string projectileDef,
            int shellInterval, int salvoPeriod, int launchWait,
            float scatterRadius, float blastRadius, float advancePerSecond = 0, int shellsPerSalvo = 3)
        {
            this.kind = kind; this.projectileDef = projectileDef;
            id = kind == StratagemKind.Barrage120 ? "HE120_v1" : kind == StratagemKind.OrbitalNapalm ? "Napalm_v1" : "Walking_v1";
            salvoSize = shellsPerSalvo;
            shots = 6 * salvoSize;
            this.shellInterval = shellInterval;
            this.salvoPeriod = salvoPeriod; this.launchWait = launchWait;
            // Reference clips show roughly3.15s from visible muzzle to impact.
            //190CEticks is a calibration candidate, pending real collision.
            flightTicks = 190;
            launchSpeed = (OrbitalBarrages.BaseLaunchHeight - 5.6f * flightTicks * (flightTicks + 1f) / 7200f) * 60f / flightTicks;
            this.scatterRadius = scatterRadius; this.blastRadius = blastRadius;
            this.advancePerSecond = advancePerSecond;
        }
        public int EmissionOffset(int index) => index / salvoSize * salvoPeriod + index % salvoSize * shellInterval;
        public int LastEmissionOffset => EmissionOffset(shots - 1);
        public float AdvanceDistance => advancePerSecond * LastEmissionOffset / 60f;
    }

    public static class OrbitalBarrageProfiles
    {
        // Both missions fire the same heavy gun, but keep distinct saved projectile definitions.
        internal static bool IsHeavyShell(ThingDef def)
            => def.defName == "SD_380Shell" || def.defName == "SD_WalkingShell";

        internal static bool LightBattery(StratagemKind? kind)
            => kind == StratagemKind.Barrage120 || kind == StratagemKind.OrbitalNapalm;
        public const string NapalmShell = "SD_OrbitalNapalmShell";
        public static readonly OrbitalBarrageProfile Napalm = new OrbitalBarrageProfile(
            StratagemKind.OrbitalNapalm, NapalmShell, 30, 240, 257, 25f, 5f, shellsPerSalvo: 5);

        public static readonly OrbitalBarrageProfile HE120 = new OrbitalBarrageProfile(
            StratagemKind.Barrage120, "SD_120Shell", 45, 210, 237, 27f, 6f);
        public static readonly OrbitalBarrageProfile Walking = new OrbitalBarrageProfile(
            StratagemKind.BarrageWalking, "SD_WalkingShell", 90, 360, 113, 25f, 8f, 3f);

        public static OrbitalBarrageProfile For(StratagemKind kind)
        {
            if (kind == StratagemKind.OrbitalNapalm) return Napalm;
            if (kind == StratagemKind.Barrage120) return HE120;
            if (kind == StratagemKind.BarrageWalking) return Walking;
            return null;
        }
        public static Vector3 Heading(Vector3 heading)
        {
            heading.y = 0;
            return heading.sqrMagnitude > .0001f ? heading.normalized : Vector3.forward;
        }
        public static Vector3 Center(Vector3 beacon, Vector3 heading, OrbitalBarrageProfile profile, int index)
            => beacon + Heading(heading) * (profile.advancePerSecond * profile.EmissionOffset(index) / 60f);

        // A capsule contains every scheduled scatter center and its pressure
        // radius. Fragments can extend farther; this is never a safe boundary.
        public static List<IntVec3> PreviewCells(Map map, StratagemKind kind,
            IntVec3 target, Vector3 heading, bool clip)
        {
            OrbitalBarrageProfile profile = For(kind);
            if (profile == null) throw new ArgumentException("No new barrage profile for " + kind);
            Vector3 start = target.ToVector3Shifted(), direction = Heading(heading);
            Vector3 finish = start + direction * profile.AdvanceDistance;
            float radius = profile.scatterRadius + profile.blastRadius;
            int minx = Mathf.FloorToInt(Math.Min(start.x, finish.x) - radius);
            int maxx = Mathf.CeilToInt(Math.Max(start.x, finish.x) + radius);
            int minz = Mathf.FloorToInt(Math.Min(start.z, finish.z) - radius);
            int maxz = Mathf.CeilToInt(Math.Max(start.z, finish.z) + radius);
            if (clip && map != null)
            {
                minx = Math.Max(0, minx); maxx = Math.Min(map.Size.x - 1, maxx);
                minz = Math.Max(0, minz); maxz = Math.Min(map.Size.z - 1, maxz);
            }
            var cells = new List<IntVec3>();
            for (int x = minx; x <= maxx; x++) for (int z = minz; z <= maxz; z++)
            {
                var cell = new IntVec3(x, 0, z);
                Vector3 delta = cell.ToVector3Shifted() - start;
                float along = Mathf.Clamp(Vector3.Dot(delta, direction), 0, profile.AdvanceDistance);
                if ((delta - direction * along).sqrMagnitude <= radius * radius) cells.Add(cell);
            }
            return cells;
        }
    }
}
