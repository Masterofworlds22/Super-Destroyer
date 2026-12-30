using System;
using RimWorld;
using UnityEngine;
using Verse;
#if SD_CE
using CombatExtended;
#endif

namespace SuperDestroyer
{
    // A carrier is inert on interception. Only crossing its fuse in flight
    // releases the twelve smaller rounds. They own all damage and audio below.
#if SD_VANILLA
    public sealed class SDAirburstShell : Projectile_Explosive, ISDOrbitalVisual
#else
    public sealed class SDAirburstShell : ProjectileCE_Explosive, ISDOrbitalVisual
#endif
    {
        SDProjectileVisual visual;
        int salvo, round, duration;
        bool resolved;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        public int Salvo => salvo;
        public int Round => round;
        public bool Carrier => round < 0;
        internal Vector3 SplitPoint => visual.destination + Vector3.forward * AirburstStrike.Projection;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref visual, "sdOrbitalVisual");
            Scribe_Values.Look(ref salvo, "sdSalvo");
            Scribe_Values.Look(ref round, "sdRound", -1);
            Scribe_Values.Look(ref duration, "sdDuration");
            Scribe_Values.Look(ref resolved, "sdResolved");
#if SD_CE
            Scribe_Values.Look(ref GravityPerHeight, "sdGravityPerHeight", 5.6f);
            Scribe_Values.Look(ref GravityPerWidth, "sdGravityPerWidth", 1.96f);
#endif
        }

        internal void Release(CallRecord call, IntVec3 from, IntVec3 to, int salvo, int round, int ticks)
        {
            this.salvo = salvo;
            this.round = round;
            duration = ticks;
            Vector3 start = from.ToVector3Shifted();
#if SD_VANILLA
            Launch(call.owner ?? (Thing)this, start, to, to, ProjectileHitFlags.None);
            destination = visual.destination;
            lifetime = ticksToImpact = ticks;
#else
            canTargetSelf = true;
            minCollisionDistance = 0;
            logMisses = false;
            // CE advances velocity by g / 60² before every step. Solve the
            // physical descent from the fuse, separate from screen projection.
            Vector3 delta = (visual.destination - start).Yto0();
            float horizontal = Mathf.Max(.004f, delta.MagnitudeHorizontal());
            float drop = visual.initialHeight - (Carrier ? AirburstStrike.FuseHeight : 0f);
            float vertical = drop + .01f - 5.6f * ticks * (ticks + 1f) / 7200f;
            float angle = -Mathf.Atan2(vertical, horizontal);
            float rotation = -Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg;
            float speed = Mathf.Sqrt(horizontal * horizontal + vertical * vertical) * 60f / ticks;
            Launch(call.owner ?? (Thing)this, new Vector2(start.x, start.z),
                angle, rotation, visual.initialHeight, speed, null);
            GravityPerHeight = 5.6f;
            ignoreRoof = false;
#endif
        }

        void Open()
        {
            if (resolved || Destroyed || Map == null) return;
            resolved = true;
            try { AirburstStrike.Split(this); }
            finally { if (!Destroyed) Destroy(); }
        }

#if SD_VANILLA
        protected override int MaxTickIntervalRate => 1;
        public override Vector3 ExactPosition => visual == null ? base.ExactPosition :
            Vector3.Lerp(visual.destination, origin, ticksToImpact / (float)Math.Max(1, duration)).WithY(def.Altitude);

        protected override void ImpactSomething()
        {
            var call = SDService.Registry?.GetCall(visual.callId);
            if (call == null || Effects.OverheadIntercepted(this, call, Map, Position)) Impact(null, true);
            else if (Carrier) Open();
            else base.ImpactSomething();
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
            => Draw(ticksToImpact / (float)Math.Max(1, duration));

        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            if (resolved || Destroyed || Map == null) return;
            if (blockedByShield || Carrier || !Position.InBounds(Map) || Position.GetRoof(Map)?.isThickRoof == true)
            { Effects.ShieldOrRoofStops++; Destroy(); return; }
            var blast = new MapComponent_SDEagleBlast.AirstrikeImpact(this, ThingDefOf.Explosion);
            Contact();
            base.Impact(null, false);
            blast.Finish();
        }
#else
        // Fixed explosive charge. The spread and descent speed cannot multiply it.
        public override float DamageAmount { get => base.DamageAmount / Mathf.Max(.0001f, RemainingKineticEnergyPct); set => base.DamageAmount = value; }
        public override float PenetrationAmount => base.PenetrationAmount / Mathf.Max(.0001f, RemainingKineticEnergyPct);

        protected override bool CheckForCollisionBetween()
        {
            if (base.CheckForCollisionBetween() || Destroyed || Map == null) return true;
            if (!Carrier || ExactPosition.y > AirburstStrike.FuseHeight) return false;
            if (!CombatExtended.Compatibility.BlockerRegistry.ImpactSomethingCallback(this, launcher)) Open();
            return true;
        }

        public override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            float limit = Carrier ? AirburstStrike.FuseHeight : 0f;
            if (visual != null) Draw((ExactPosition.y - limit) / Mathf.Max(.01f, visual.initialHeight - limit));
        }

        public override void Impact(Thing hitThing)
        {
            if (resolved || Destroyed || Map == null) return;
            IntVec3 cell = ExactPosition.ToIntVec3();
            if (Carrier || !cell.InBounds(Map) || cell.GetRoof(Map)?.isThickRoof == true ||
                ExactPosition.y > CollisionVertical.WallCollisionHeight + .1f)
            { Effects.ShieldOrRoofStops++; Destroy(); return; }
            var blast = new MapComponent_SDEagleBlast.AirstrikeImpact(this, CE_ThingDefOf.ExplosionCE);
            Contact();
            Thing owner = launcher;
            base.Impact(null);
            blast.Finish(owner);
        }
#endif

        void Contact()
        {
            resolved = true;
            Effects.NativeImpacts++;
            Effects.RecordPresentationContact(visual.callId);
        }

        void Draw(float remaining)
        {
            if (visual == null) return;
            Vector3 end = Carrier ? SplitPoint : visual.destination;
            Vector3 head = Vector3.Lerp(end, visual.source, remaining);
            Vector3 aft = (visual.source - end).Yto0().normalized;
            if (aft.sqrMagnitude < .5f) aft = Vector3.forward;
            float travelled = (visual.source - head).MagnitudeHorizontal();
            if (Carrier) OrbitalStreak.Draw(head, aft, travelled);
            else OrbitalStreak.Airburst(head, aft, travelled);
        }
    }
}