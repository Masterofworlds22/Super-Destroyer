using System;
using UnityEngine;
using Verse;
#if !SD_VANILLA
using CombatExtended;
#endif

namespace SuperDestroyer
{
    // A canister vents just above the ground. Neither backend should dispatch
    // the HE shell's roof collapse, explosion, fragments or direct damage.
#if SD_VANILLA
    public sealed class SDOrbitalSmokeShell : Projectile, ISDOrbitalVisual
#else
    public sealed class SDOrbitalSmokeShell : ProjectileCE, ISDOrbitalVisual
#endif
    {
        SDProjectileVisual visual;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref visual, "sdOrbitalVisual");
#if SD_VANILLA
            Scribe_Values.Look(ref duration, "sdDescent", SmokeStrike.FlightTicks);
#endif
        }

#if SD_VANILLA
        int duration = SmokeStrike.FlightTicks;
        protected override int MaxTickIntervalRate => 1;
        public override Vector3 ExactPosition => visual?.destination.WithY(def.Altitude) ?? base.ExactPosition;
        internal void Release(CallRecord call, IntVec3 cell, int ticks)
        {
            Launch(call.owner ?? (Thing)this, visual.destination, cell, cell, ProjectileHitFlags.None);
            destination = visual.destination;
            lifetime = ticksToImpact = duration = ticks;
        }
        protected override void ImpactSomething()
        {
            var call = SDService.Registry?.GetCall(visual.callId);
            Impact(null, call == null || Effects.OverheadIntercepted(this, call, Map, Position));
        }
        protected override void Impact(Thing hitThing, bool blockedByShield = false) => Finish(!blockedByShield);
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (visual != null) Draw(Vector3.Lerp(visual.destination, visual.source, ticksToImpact / (float)Math.Max(1, duration)));
        }
#else
        internal void Release(CallRecord call, IntVec3 cell, int ticks)
        {
            canTargetSelf = true;
            minCollisionDistance = 0;
            logMisses = false;
            float speed = (visual.initialHeight + .01f - 5.6f * ticks * (ticks + 1f) / 7200f) * 60f / ticks;
            Launch(call.owner ?? (Thing)this, new Vector2(visual.destination.x, visual.destination.z),
                -Mathf.PI * .4999f, 0, visual.initialHeight, speed, null);
            GravityPerHeight = 5.6f;
        }
        protected override bool CheckForCollisionBetween()
        {
            if (base.CheckForCollisionBetween() || Destroyed || Map == null) return true;
            if (!ShouldCollideWithSomething) return false;
            if (CombatExtended.Compatibility.BlockerRegistry.ImpactSomethingCallback(this, launcher)) return true;
            Finish(true);
            return true;
        }
        // The normal landing is handled above. A native interceptor can call
        // Impact directly even when the shot never reached ground level.
        public override void Impact(Thing hitThing) => Finish(false);
        public override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (visual != null) Draw(visual.Position(this));
        }
#endif
        void Finish(bool arrived)
        {
            if (Destroyed || Map == null) return;
            try
            {
                IntVec3 cell = visual.destination.ToIntVec3();
                if (!arrived || !(def.defName == "SD_OrbitalSmokeShell"
                    ? SmokeStrike.Release(Map, cell, visual.callId)
                    : OrbitalFields.Release(Map, cell, visual.callId, def)))
                    Effects.ShieldOrRoofStops++;
            }
            finally { if (!Destroyed) Destroy(); }
        }

        void Draw(Vector3 point)
        {
            Vector3 aft = (visual.source - visual.destination).Yto0().normalized;
            if (aft.sqrMagnitude < .5f) aft = Vector3.forward;
            OrbitalStreak.Gatling(point, aft, (visual.source - point).MagnitudeHorizontal());
        }
    }
}
