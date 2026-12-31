using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed class SDAirstrikeBomb : Projectile_Explosive, ISDOrbitalVisual
    {
        SDProjectileVisual visual;
        public int shotIndex, contractId, fragmentSeed, flightTicks = EagleAirstrikes.FlightTicks;
        public float initialSpeed, gravityPerHeight = 5.6f;
        public EagleBombBallistics ballistics;
        public bool scheduled;
        bool impactEntered, fragmentBurstCommitted;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        public int RemainingTicks => Math.Max(0, ticksToImpact);
        public int InitialTicks => Math.Max(1, flightTicks);
        public bool ImpactCommitted => impactEntered;
        bool Canister => def.defName == SmokeStrike.EagleDef || def.defName == EagleGas.Canister;
        bool Cluster => def.defName == EagleCluster.CarrierDef;

        void Disperse()
        {
            if (impactEntered || Destroyed || Map == null) return;
            impactEntered = true;
            try { EagleCluster.Open(this); }
            finally { if (!Destroyed) Destroy(); }
        }

        internal bool Rocket => def.defName == EagleRockets.ProjectileDef;
        void Vent()
        {
            impactEntered = true;
            if (def.defName == EagleGas.Canister) EagleGas.Vent(this);
            else SmokeStrike.Vent(this);
        }
        public bool FragmentsCommitted => fragmentBurstCommitted;
        protected override int MaxTickIntervalRate => 1;
        public float HeightFraction
        {
            get
            {
                float h = Mathf.Max(1f, visual?.initialHeight ?? EagleAirstrikes.BaseLaunchHeight), age = InitialTicks - RemainingTicks;
                return Mathf.Clamp01((h - initialSpeed * age / 60f - gravityPerHeight * age * (age + 1f) / 7200f) / h);
            }
        }
        // The aircraft's screen-space height offset must not trip shields far
        // from the drop. Check the incoming column at landing, as CE does.
        public override Vector3 ExactPosition => (Cluster || Canister || Rocket ? destination : Vector3.Lerp(origin, destination, 1f - HeightFraction)).WithY(def.Altitude);
        public override void Launch(Thing launcher, Vector3 origin, LocalTargetInfo usedTarget, LocalTargetInfo intendedTarget,
            ProjectileHitFlags hitFlags, bool preventFriendlyFire = false, Thing equipment = null, ThingDef targetCoverDef = null)
        {
            base.Launch(launcher, origin, usedTarget, intendedTarget, hitFlags, preventFriendlyFire, equipment, targetCoverDef);
            // TickInterval restores DestinationCell immediately before contact.
            // The carrier terminates at the fuse column, upstream of the fan.
            destination = Cluster ? origin : visual?.destination ?? destination;
            ticksToImpact = InitialTicks; lifetime = InitialTicks;
        }
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Deep.Look(ref visual, "sdOrbitalVisual");
            Scribe_Deep.Look(ref ballistics, "sdAirstrikeBallistics");
            Scribe_Values.Look(ref shotIndex, "sdAirstrikeShotIndex"); Scribe_Values.Look(ref contractId, "sdAirstrikeContractId");
            Scribe_Values.Look(ref scheduled, "sdAirstrikeScheduled"); Scribe_Values.Look(ref impactEntered, "sdAirstrikeImpactEntered");
            Scribe_Values.Look(ref gravityPerHeight, "sdAirstrikeGravityPerHeight", 5.6f);
            Scribe_Values.Look(ref flightTicks, "sdVanillaAirstrikeFlightTicks", EagleAirstrikes.FlightTicks);
            Scribe_Values.Look(ref initialSpeed, "sdVanillaAirstrikeInitialSpeed");
            Scribe_Values.Look(ref fragmentSeed, "sdVanillaAirstrikeFragmentSeed");
            Scribe_Values.Look(ref fragmentBurstCommitted, "sdVanillaAirstrikeFragmentsCommitted");
        }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (visual == null) { base.DrawAt(drawLoc, flip); return; }
            if (Rocket) { EagleRockets.Draw(this, ballistics); return; }
            if (Cluster && ballistics != null) { EagleCluster.Draw(ballistics, Map); return; }
            Vector3 head = ballistics != null ? ballistics.PositionAt(SDService.Tick)
                : Vector3.Lerp(visual.destination, visual.source, HeightFraction).WithY(Effects.SignalDrawAltitude);
            Vector3 aft = ballistics != null ? ballistics.AftAt(SDService.Tick) : (visual.source - visual.destination).Yto0().normalized;
            if (aft.sqrMagnitude < .5f) aft = Vector3.forward;
            EagleBombPresentation.Draw(head, aft, Map, Canister, gas: def.defName == EagleGas.Canister, napalm: def.defName == MapComponent_SDNapalm.Bomb);
        }
        protected override void ImpactSomething()
        {
            if (Cluster)
            {
                var order = SDService.Registry?.GetCall(visual.callId);
                if (order == null || Effects.OverheadIntercepted(this, order, Map, Position)) Impact(null, true);
                else Disperse();
                return;
            }
            // Native overhead impact collapses constructed roofs before Impact.
            if (!Canister && !Rocket && def.defName != MapComponent_SDNapalm.Bomb) { base.ImpactSomething(); return; }
            CallRecord call = SDService.Registry?.GetCall(visual.callId);
            bool stopped = call == null || Effects.OverheadIntercepted(this, call, Map, visual.destination.ToIntVec3());
            if (stopped || Canister) Impact(null, stopped);
            else base.ImpactSomething();
        }
        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            if (impactEntered || Destroyed || Map == null) return;
            Map map = Map; IntVec3 cell = Position;
            if (blockedByShield || Cluster || !cell.InBounds(map) || cell.GetRoof(map)?.isThickRoof == true)
            { Effects.ShieldOrRoofStops++; Destroy(); return; }
            if (Canister) { Vent(); return; }
            impactEntered = true; Effects.NativeImpacts++;
            EagleAirstrikes.Terminal(this, true, "native_vanilla_impact");
            Effects.RecordPresentationContact(visual?.callId ?? -1);
            // Retain the legacy save flag; native explosions emit no fragments.
            fragmentBurstCommitted = true;
            var blast = new MapComponent_SDEagleBlast.AirstrikeImpact(this, ThingDefOf.Explosion);
            if (Rocket)
            {
                EagleRockets.Contact(this, cell, Launcher);
                base.Impact(null, false);
            }
            else using (VanillaBarrageAudio.EnterAirstrikeImpact(visual?.callId ?? -1, map, thingIDNumber, shotIndex))
                base.Impact(hitThing, false);
            blast.Finish();
        }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (!impactEntered) EagleAirstrikes.Terminal(this, false, "native_destroyed_without_impact");
            base.Destroy(mode);
        }
    }
}
