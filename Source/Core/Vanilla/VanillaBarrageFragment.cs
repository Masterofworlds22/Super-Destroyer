using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Legacy projectile/save identity retained for pre-.40 native saves only.
    public sealed class SDBarrageFragment : Bullet
    {
        public const int LargeCount = 40, SmallCount = 80;
        public const float LargeReach = 30f, SmallReach = 20f;
        public int callId, sourceShellId, shellIndex, fragmentIndex;
        public bool large;
        public Vector3 frozenDestination;
        bool impactEntered;
        public int RemainingTicks => Mathf.Max(0, ticksToImpact);
        public int InitialTicks => Mathf.Max(1, Mathf.CeilToInt(StartingTicksToImpact));
        public bool ImpactCommitted => impactEntered;
        // Kept as a no-op compatibility seam. Native explosions never spawn shrapnel.
        public static void EmitBurst(Map map, IntVec3 cell, Thing instigator, int call, int shell, int shot, int seed,
            int largeCount = LargeCount, int smallCount = SmallCount) { }
        protected override int MaxTickIntervalRate => 1;
        // Retire fragments already in flight in an older save without moving or dealing damage.
        protected override void TickInterval(int delta) { if (!Destroyed) Destroy(); }
        public override void Launch(Thing launcher, Vector3 origin, LocalTargetInfo usedTarget, LocalTargetInfo intendedTarget,
            ProjectileHitFlags hitFlags, bool preventFriendlyFire = false, Thing equipment = null, ThingDef targetCoverDef = null)
        {
            base.Launch(launcher, origin, usedTarget, intendedTarget, hitFlags, preventFriendlyFire, equipment, targetCoverDef);
            destination = frozenDestination;
            ticksToImpact = Mathf.Max(1, Mathf.CeilToInt(StartingTicksToImpact));
            lifetime = ticksToImpact;
        }
        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        { if (impactEntered) return; impactEntered = true; if (!Destroyed) Destroy(); }
        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref callId, "sdBarrageFragmentCall"); Scribe_Values.Look(ref sourceShellId, "sdBarrageFragmentShell");
            Scribe_Values.Look(ref shellIndex, "sdBarrageFragmentShot"); Scribe_Values.Look(ref fragmentIndex, "sdBarrageFragmentIndex");
            Scribe_Values.Look(ref large, "sdBarrageFragmentLarge"); Scribe_Values.Look(ref frozenDestination, "sdBarrageFragmentDestination");
            Scribe_Values.Look(ref impactEntered, "sdBarrageFragmentImpactEntered");
        }
    }
}
