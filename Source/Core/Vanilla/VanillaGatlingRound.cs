using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Native Bullet owns the one direct hit; this adapter adds precisely one
    // native Bomb explosion. CE penetration/falloff units are not emulated.
    public sealed class SDGatlingRound : Bullet, ISDOrbitalVisual
    {
        SDProjectileVisual visual;
        int initialTicks;
        bool impactCommitted;
        public int emissionIndex = -1, launchTick = -1;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        public int RemainingTicks => Math.Max(0, ticksToImpact);
        public int InitialTicks => initialTicks > 0 ? initialTicks : Math.Max(1, Mathf.CeilToInt(StartingTicksToImpact));
        public bool ImpactCommitted => impactCommitted;
        public override void Launch(Thing launcher, Vector3 origin, LocalTargetInfo usedTarget, LocalTargetInfo intendedTarget,
            ProjectileHitFlags hitFlags, bool preventFriendlyFire = false, Thing equipment = null, ThingDef targetCoverDef = null)
        { base.Launch(launcher, origin, usedTarget, intendedTarget, hitFlags, preventFriendlyFire, equipment, targetCoverDef); initialTicks = Math.Max(1, ticksToImpact); }
        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref visual, "sdOrbitalVisual");
            Scribe_Values.Look(ref initialTicks, "sdVanillaInitialTicks", 0);
            Scribe_Values.Look(ref emissionIndex, "sdGatlingIndex", -1);
            Scribe_Values.Look(ref launchTick, "sdGatlingLaunchTick", -1);
            Scribe_Values.Look(ref impactCommitted, "sdGatlingImpactCommitted", false);
        }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (visual == null) { base.DrawAt(drawLoc, flip); return; }
            float fraction = Mathf.Clamp01(RemainingTicks / (float)InitialTicks);
            Vector3 head = Vector3.Lerp(visual.destination, visual.source, fraction).WithY(Effects.SignalDrawAltitude);
            Vector3 direction = (visual.source - visual.destination).Yto0().normalized;
            if (direction.sqrMagnitude < .5f) direction = Vector3.forward;
            OrbitalStreak.Gatling(head, direction, (visual.source - head).MagnitudeHorizontal());
        }
        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            if (impactCommitted) return;
            impactCommitted = true;
            Map map = Map;
            IntVec3 cell = Position;
            Thing instigator = launcher;
            ThingDef projectile = def;
            Effects.NativeImpacts++;
            // The native projectile's thick-roof path normally destroys it
            // before Impact. Retain that barrier for an explicit forced impact.
            bool contact = !blockedByShield && map != null && cell.InBounds(map) && cell.GetRoof(map)?.isThickRoof != true;
            if (!contact)
            {
                Effects.GatlingIntercepts++;
                base.Impact(null, true);
                return;
            }
            Effects.RecordPresentationContact(visual?.callId ?? -1);
            Effects.GatlingNativeContacts++;
            Effects.DestroyRoofs(map, cell, 1.5f);
            // Overhead native projectiles suppress CanHit during flight. Resolve
            // one physical final-cell target here; keep horizontal interception
            // disabled. Edifices take priority over occupants they cover.
            if (hitThing == null)
            {
                hitThing = cell.GetEdifice(map);
                if (ReferenceEquals(hitThing, instigator)) hitThing = null;
                if (hitThing == null)
                {
                    var occupants = cell.GetThingList(map);
                    for (int i = 0; i < occupants.Count; i++)
                    {
                        if (occupants[i] is Pawn pawn && pawn.Spawned && !ReferenceEquals(pawn, instigator)
                            && !CoverUtility.ThingCovered(pawn, map))
                        { hitThing = pawn; break; }
                    }
                }
            }
            if (hitThing != null) Effects.GatlingDirectDispatches++;
            // Native Bullet.Impact destroys this projectile before applying its
            // direct DamageInfo. Keep the actual map/cell/instigator above.
            base.Impact(hitThing, false);
            Effects.GatlingBlastDispatches++;
            var strike = new MapComponent_SDEagleBlast.AirstrikeImpact(map, this, visual, ThingDefOf.Explosion);
            using (VanillaGatlingAudio.EnterImpact(visual?.callId ?? -1, map, thingIDNumber))
                GenExplosion.DoExplosion(cell, map, 1.5f, DamageDefOf.Bomb, instigator,
                    damAmount: 60, armorPenetration: -1f,
                    explosionSound: DefDatabase<SoundDef>.GetNamed("SD_GatlingImpact"),
                    weapon: null, projectile: projectile, intendedTarget: hitThing,
                    damageFalloff: true, screenShakeFactor: .08f);
            strike.Finish();
        }
    }
}
