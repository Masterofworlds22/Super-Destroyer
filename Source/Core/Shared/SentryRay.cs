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
                start.y = gun.ShotHeight;
                end.y = CE_Utility.GetBoundsFor(target).center.y;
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
                hitThing.TakeDamage(DamageInfo);
        }
#else
        int flight;
        protected override int MaxTickIntervalRate => 1;
        public override Vector3 ExactPosition => Vector3.Lerp(origin, destination,
            1f - ticksToImpact / (float)Mathf.Max(1, flight)).WithY(def.Altitude);

        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            if (resolved || !Spawned) return;
            resolved = true;
            if (!blockedByShield && hitThing != null && hitThing != launcher && hitThing.Spawned && hitThing.Map == Map)
                hitThing.TakeDamage(new DamageInfo(def.projectile.damageDef, DamageAmount, ArmorPenetration,
                    (destination - origin).AngleFlat(), launcher, weapon: def, intendedTarget: intendedTarget.Thing));
        }
#endif
    }
}
