using System.Collections.Generic;
using UnityEngine;
using Verse;
#if SD_CE
using CombatExtended;
#endif

namespace SuperDestroyer
{
    // Resolve the full line in one emission. Use the normal shield, cover and
    // body tests, including friendly bodies. Never apply an extra target hit.
#if SD_CE
    public sealed class SDLaserRay : ProjectileCE
#else
    public sealed class SDLaserRay : Projectile
#endif
    {
        bool resolved;
        List<Thing> struck;
        float power = 1f;
        internal IntVec3 JunctionCell { get; private set; }
        internal bool Conducted { get; private set; }
        internal Vector3 Junction { get; private set; }

        // The visited list lives for one instantaneous discharge. Only actual
        // contacts can carry an arc onward. A proposed victim never gets a
        // second hit when the native trace collides with something in between.
        internal Vector3 TraceArc(Building_SDSentry gun, Vector3 source, Thing target, List<Thing> visited)
        {
            struck = visited;
            power = Mathf.Pow(.8f, visited.Count);
            // Finite domes consume DamageAmount during collision, before
            // Impact. Apply falloff there too, once per ray.
#if SD_CE
            DamageAmount = def.projectile.GetDamageAmount(1f, null, null) * power;
#endif
            return Trace(gun, source, target);
        }

        void Contact(Thing victim, DamageInfo info)
        {
            if (struck == null) { victim.TakeDamage(info); return; }
            if (struck.Contains(victim)) return;
            JunctionCell = victim.Position;
#if SD_CE
            Junction = CE_Utility.GetBoundsFor(victim).center;
#else
            Junction = JunctionCell.ToVector3Shifted().Yto0();
#endif
            struck.Add(victim);
            DamageWorker.DamageResult result = victim.TakeDamage(info);
            if (!(victim is Pawn p) || result == null || result.totalDamageDealt <= 0f) return;
            Conducted = true;
            Hediff_SDArcCharge.Register(p, launcher, def.projectile.damageDef, result, power);
        }

#if SD_CE
        protected override bool CanCollideWith(Thing thing, out float distance)
        {
            if (struck != null && struck.Contains(thing)) { distance = 0f; return false; }
            return base.CanCollideWith(thing, out distance);
        }
#endif

        internal Vector3 Trace(Building_SDSentry gun, Vector3 lip, Thing target)
        {
            Vector3 start = lip.Yto0();
            Vector3 end = target.Position.ToVector3Shifted().Yto0();
            int steps = Mathf.Max(1, Mathf.CeilToInt((end - start).magnitude));
            try
            {
#if SD_CE
                // CE's instant ray omits dome checks. A single long sweep also
                // checks distant domes before nearer contacts. Use short native
                // sweeps with an independent shot-line cache key for each one.
                start.y = struck != null && struck.Count != 0 ? lip.y : gun.ShotHeight;
                Vector3 bounds = CE_Utility.GetBoundsFor(target).center;
                end.y = bounds.y;
                if (struck != null && bounds.ToIntVec3().InBounds(Map))
                {
                    // Moving CE contacts interpolate between cells. Trace the
                    // actual body while selecting the next hop by grid cell.
                    end = bounds;
                    steps = Mathf.Max(1, Mathf.CeilToInt((end - start).MagnitudeHorizontal()));
                }
                var d = end - start;
                intendedTarget = target;
                logMisses = false;
                Launch(gun, new Vector2(start.x, start.z), Mathf.Atan2(d.y, d.MagnitudeHorizontal()),
                    -d.AngleFlat(), start.y, def.projectile.speed, null);
                minCollisionDistance = 0f;
                for (int i = 1; i <= steps; ++i)
                {
                    FlightTicks = i;
                    intTicksToImpact = steps - i;
                    LastPos = i == 1 ? start : ExactPosition;
                    ExactPosition = Vector3.Lerp(start, end, i / (float)steps);
                    if (base.CheckForCollisionBetween() || resolved || Destroyed || landed) break;
                }
#else
                Launch(gun, start, target, target, ProjectileHitFlags.All);
                destination = end;
                ticksToImpact = lifetime = flight = steps;
                for (int i = 0; i < steps && !resolved && Spawned; ++i)
                    base.TickInterval(1);
#endif
                return ExactPosition.Yto0();
            }
            finally { if (!Destroyed) Destroy(); }
        }

#if SD_CE
        public override void Impact(Thing hitThing)
        {
            if (resolved || !Spawned) return;
            resolved = true;
            if (hitThing != null && hitThing != launcher && hitThing.Spawned && hitThing.Map == Map)
                Contact(hitThing, DamageInfo);
        }
#else
        int flight;
        // Vanilla exposes whole shield points. Keep fractions on injury.
        public override int DamageAmount => Mathf.RoundToInt(base.DamageAmount * power);
        protected override int MaxTickIntervalRate => 1;
        public override Vector3 ExactPosition => Vector3.Lerp(origin, destination,
            1f - ticksToImpact / (float)Mathf.Max(1, flight)).WithY(def.Altitude);

        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            if (resolved || !Spawned) return;
            resolved = true;
            if (!blockedByShield && hitThing != null && hitThing != launcher && hitThing.Spawned && hitThing.Map == Map)
                Contact(hitThing, new DamageInfo(def.projectile.damageDef, base.DamageAmount * power, ArmorPenetration,
                    (destination - origin).AngleFlat(), launcher, weapon: def, intendedTarget: intendedTarget.Thing));
        }
#endif
    }
}
