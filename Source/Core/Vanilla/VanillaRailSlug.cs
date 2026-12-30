using Verse;

namespace SuperDestroyer
{
    public sealed class SDRailSlug : Projectile
    {
        internal string Trace(CallRecord call, IntVec3 cell)
        {
            var aim = call.target != null ? new LocalTargetInfo(call.target) : new LocalTargetInfo(cell);
            Launch(call.owner ?? (Thing)this, cell.ToVector3Shifted(), aim, aim,
                ProjectileHitFlags.All, false, null, null);
            if (Effects.OverheadIntercepted(this, call, Map, cell) || Destroyed)
                return "rail_intercepted";
            var damage = new DamageInfo(DamageDef, DamageAmount, ArmorPenetration, -1, Launcher,
                null, def, DamageInfo.SourceCategory.ThingOrUnknown, call.target);
            return OrbitalRailcannon.Resolve(call, cell, this, damage);
        }
    }
}
