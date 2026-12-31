using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed class SD380Shell : Projectile_Explosive, ISDOrbitalVisual
    {
        SDProjectileVisual visual;
        public int shotIndex, fragmentSeed, flightTicks = OrbitalBarrages.FlightTicks;
        public float initialSpeed = OrbitalBarrages.BaseLaunchSpeed, gravityPerHeight = 5.6f;
        public bool scheduled;
        public float roofBreachRadius = OrbitalBarrages.BlastRadius;
        // Retain the old save fields; vanilla barrage impacts no longer emit shrapnel.
        public int largeFragmentCount, smallFragmentCount;
        bool impactEntered, fragmentBurstCommitted;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        public int RemainingTicks => Math.Max(0, ticksToImpact);
        public int InitialTicks => Math.Max(1, flightTicks);
        protected override int MaxTickIntervalRate => 1;
        public bool ImpactCommitted => impactEntered;
        public bool FragmentsCommitted => fragmentBurstCommitted;
        public float HeightFraction
        {
            get
            {
                float elapsed = InitialTicks - RemainingTicks;
                float h = Mathf.Max(1f, visual?.initialHeight ?? OrbitalBarrages.BaseLaunchHeight);
                return Mathf.Clamp01((h - initialSpeed * elapsed / 60f - gravityPerHeight * elapsed * (elapsed + 1f) / 7200f) / h);
            }
        }
        // Native projectile movement/shield checks use the same saved descent
        // fraction as its rendered path; the owned clock is exactly222 ticks.
        public override Vector3 ExactPosition => Vector3.Lerp(origin, destination, 1f - HeightFraction).WithY(def.Altitude);
        public override void Launch(Thing launcher, Vector3 origin, LocalTargetInfo usedTarget, LocalTargetInfo intendedTarget,
            ProjectileHitFlags hitFlags, bool preventFriendlyFire = false, Thing equipment = null, ThingDef targetCoverDef = null)
        {
            base.Launch(launcher, origin, usedTarget, intendedTarget, hitFlags, preventFriendlyFire, equipment, targetCoverDef);
            destination = visual?.destination ?? destination;
            ticksToImpact = InitialTicks;
            lifetime = InitialTicks;
        }
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Deep.Look(ref visual, "sdOrbitalVisual");
            Scribe_Values.Look(ref shotIndex, "sdBarrageShotIndex"); Scribe_Values.Look(ref scheduled, "sdBarrageScheduled");
            Scribe_Values.Look(ref impactEntered, "sdBarrageImpactEntered");
            Scribe_Values.Look(ref fragmentBurstCommitted, "sdVanilla380FragmentsCommitted");
            Scribe_Values.Look(ref fragmentSeed, "sdVanilla380FragmentSeed");
            Scribe_Values.Look(ref flightTicks, "sdVanilla380FlightTicks", OrbitalBarrages.FlightTicks);
            Scribe_Values.Look(ref initialSpeed, "sdVanilla380InitialSpeed", OrbitalBarrages.BaseLaunchSpeed);
            Scribe_Values.Look(ref gravityPerHeight, "sdBarrageGravityPerHeight", 5.6f);
            Scribe_Values.Look(ref roofBreachRadius, "sdBarrageRoofBreachRadius", OrbitalBarrages.BlastRadius);
            Scribe_Values.Look(ref largeFragmentCount, "sdVanillaBarrageLargeFragments");
            Scribe_Values.Look(ref smallFragmentCount, "sdVanillaBarrageSmallFragments");
        }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        { if (visual == null) base.DrawAt(drawLoc, flip); else visual.Draw(this); }
        protected override void ImpactSomething()
        {
            if (def.defName == OrbitalBarrageProfiles.NapalmShell)
            {
                var call = SDService.Registry?.GetCall(visual?.callId ?? -1);
                if (call != null && Effects.OverheadIntercepted(this, call, Map, Position))
                { Impact(null, true); return; }
            }
            base.ImpactSomething();
        }
        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            if (impactEntered || Destroyed || Map == null) return;
            Map map = Map; IntVec3 cell = Position;
            if (blockedByShield || !cell.InBounds(map) || cell.GetRoof(map)?.isThickRoof == true)
            { Effects.ShieldOrRoofStops++; Destroy(); return; }
            impactEntered = true;
            Effects.NativeImpacts++;
            OrbitalBarrages.Terminal(this, true, "native_vanilla_impact");
            Effects.RecordPresentationContact(visual?.callId ?? -1);
            Effects.DestroyRoofs(map, cell, roofBreachRadius);
            // Consume the legacy fragment flag even for shells loaded from an older save.
            // Pressure damage, roof handling, timing and sound remain native and unchanged.
            fragmentBurstCommitted = true;
            bool barrage120 = def.defName == "SD_120Shell" || def.defName == OrbitalBarrageProfiles.NapalmShell;
            bool groundEffect = barrage120 || OrbitalBarrageProfiles.IsHeavyShell(def);
            var blast = groundEffect ? new MapComponent_SDEagleBlast.AirstrikeImpact(this, ThingDefOf.Explosion) : default;
            using (VanillaBarrageAudio.EnterImpact(visual?.callId ?? -1, map, thingIDNumber, shotIndex,
                barrage120, def.defName == "SD_WalkingShell"))
                base.Impact(hitThing, false);
            if (groundEffect) blast.Finish();
        }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (!impactEntered) OrbitalBarrages.Terminal(this, false, "native_destroyed_without_impact");
            base.Destroy(mode);
        }
    }
}
