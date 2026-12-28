using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Native overhead Bullet with an owned descent clock. The apparent gun-to-
    // ground distance is presentation, never extra flight time or direct damage.
    public sealed class SDStrafeRound : Bullet, ISDOrbitalVisual
    {
        SDProjectileVisual visual;
        int initialTicks;
        bool impactCommitted;
        public int emissionIndex = -1, launchTick = -1;
        public float initialSpeed = 160f, gravityPerHeight = 5.6f;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        public int RemainingTicks => Math.Max(0, ticksToImpact);
        public int InitialTicks => Math.Max(1, initialTicks);
        public bool ImpactCommitted => impactCommitted;
        protected override int MaxTickIntervalRate => 1;
        public float HeightFraction
        {
            get
            {
                float h = Mathf.Max(1f, visual?.initialHeight ?? 38f), elapsed = InitialTicks - RemainingTicks;
                return Mathf.Clamp01((h - initialSpeed * elapsed / 60f - gravityPerHeight * elapsed * (elapsed + 1f) / 7200f) / h);
            }
        }
        public override Vector3 ExactPosition => Vector3.Lerp(origin, destination, 1f - HeightFraction).WithY(def.Altitude);
        public static int DescentTicks(float height, float speed = 160f, float gravity = 5.6f)
        {
            // CE's qualified BallisticMove accelerates before moving: g/3600
            // per tick. This native adaptation uses that authored height clock.
            for (int n = 1; n <= 3600; n++)
                if (height - speed * n / 60f - gravity * n * (n + 1f) / 7200f <= 0f) return n;
            throw new ArgumentOutOfRangeException(nameof(height), "Strafe descent exceeds bounded flight.");
        }
        public override void Launch(Thing launcher, Vector3 origin, LocalTargetInfo usedTarget, LocalTargetInfo intendedTarget,
            ProjectileHitFlags hitFlags, bool preventFriendlyFire = false, Thing equipment = null, ThingDef targetCoverDef = null)
        {
            base.Launch(launcher, origin, usedTarget, intendedTarget, hitFlags, preventFriendlyFire, equipment, targetCoverDef);
            destination = visual?.destination ?? destination;
            initialTicks = DescentTicks(visual?.initialHeight ?? 38f, initialSpeed, gravityPerHeight);
            ticksToImpact = initialTicks; lifetime = initialTicks;
        }
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Deep.Look(ref visual, "sdOrbitalVisual");
            Scribe_Values.Look(ref initialTicks, "sdStrafeInitialTicks");
            Scribe_Values.Look(ref emissionIndex, "sdStrafeIndex", -1); Scribe_Values.Look(ref launchTick, "sdStrafeLaunchTick", -1);
            Scribe_Values.Look(ref impactCommitted, "sdStrafeImpactCommitted");
            Scribe_Values.Look(ref initialSpeed, "sdStrafeInitialSpeed", 160f); Scribe_Values.Look(ref gravityPerHeight, "sdStrafeGravity", 5.6f);
        }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (visual == null) { base.DrawAt(drawLoc, flip); return; }
            Vector3 head = Vector3.Lerp(visual.destination, visual.source, HeightFraction).WithY(Effects.SignalDrawAltitude);
            Vector3 direction = (visual.source - visual.destination).Yto0().normalized;
            if (direction.sqrMagnitude < .5f) direction = Vector3.forward;
            OrbitalStreak.Strafe(head, direction, (visual.source - head).MagnitudeHorizontal());
        }
        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            if (impactCommitted) return;
            impactCommitted = true;
            Map map = Map; IntVec3 cell = Position; Thing instigator = launcher; ThingDef projectile = def;
            Effects.NativeImpacts++;
            if (blockedByShield || map == null || !cell.InBounds(map) || cell.GetRoof(map)?.isThickRoof == true)
            { Effects.StrafeIntercepts++; base.Impact(null, true); return; }
            Effects.RecordPresentationContact(visual?.callId ?? -1); Effects.StrafeNativeContacts++;
            Effects.DestroyRoofs(map, cell, 2f);
            // Native overhead rounds omit horizontal entity hits. Resolve one
            // actual final-cell target, edifice first, as the accepted Gatling.
            if (hitThing == null)
            {
                hitThing = cell.GetEdifice(map);
                if (ReferenceEquals(hitThing, instigator)) hitThing = null;
                if (hitThing == null)
                    foreach (Thing occupant in cell.GetThingList(map))
                        if (occupant is Pawn pawn && pawn.Spawned && !ReferenceEquals(pawn, instigator) && !CoverUtility.ThingCovered(pawn, map))
                        { hitThing = pawn; break; }
            }
            if (hitThing != null) Effects.StrafeDirectDispatches++;
            base.Impact(hitThing, false);
            Effects.StrafeBlastDispatches++;
            var strike = new MapComponent_SDEagleBlast.AirstrikeImpact(map, this, visual, ThingDefOf.Explosion);
            using (VanillaStrafeAudio.EnterImpact(visual?.callId ?? -1, map))
                GenExplosion.DoExplosion(cell, map, 2f, DamageDefOf.Bomb, instigator, damAmount: 100, armorPenetration: -1f,
                    explosionSound: DefDatabase<SoundDef>.GetNamed("SD_EagleImpact"), weapon: null, projectile: projectile,
                    intendedTarget: hitThing, damageFalloff: true, screenShakeFactor: .03f);
            strike.Finish();
        }
    }
}
