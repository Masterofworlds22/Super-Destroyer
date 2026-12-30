using CombatExtended;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed class SDRailSlug : ProjectileCE
    {
        // The shell crosses the whole column within one tick. Use CE's native
        // overhead shield and blocker pass. An intercept retires this proxy
        // without a ground hit. Only Resolve sends the kinetic damage packet.
        internal string Trace(CallRecord call, IntVec3 cell)
        {
            float height = Effects.SkyHeight(Map);
            Vector3 p = cell.ToVector3Shifted();
            intendedTarget = call.target != null ? new LocalTargetInfo(call.target) : new LocalTargetInfo(cell);
            logMisses = false;
            Launch(call.owner ?? (Thing)this, new Vector2(p.x, p.z), -Mathf.PI * .4999f, 0,
                height, def.projectile.speed, null);
            LastPos = p.WithY(height);
            ExactPosition = p;
            if (base.CheckForCollisionBetween() || Destroyed || landed) return "rail_intercepted";
            return OrbitalRailcannon.Resolve(call, cell, this, DamageInfo);
        }

        public override void Impact(Thing hitThing)
        {
            if (!Destroyed) Destroy();
        }
    }
}
