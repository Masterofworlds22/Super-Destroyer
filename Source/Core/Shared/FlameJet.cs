using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
#if SD_CE
using CombatExtended;
#endif

namespace SuperDestroyer
{
    // The native physics engine owns travel, cover and interception. Fuel
    // follows confirmed movement. There is no second forward scan or cone hit.
#if SD_CE
    public sealed class SDFlameJet : ProjectileCE
#else
    public sealed class SDFlameJet : Projectile
#endif
    {
        public const int Reach = 14;
        const float Speed = .42f;
        Vector3 nozzle, cursor, axis;
        IntVec3 lastCell = IntVec3.Invalid;
        int flight;
        bool spent;

        public void Spray(Building_SDSentry gun, Vector3 lip, Thing target)
        {
            nozzle = cursor = lip.Yto0();
            var end = target.Position.ToVector3Shifted().Yto0();
            Vector3 d = Vector3.ClampMagnitude(end - nozzle, Reach);
            axis = d.normalized;
            flight = Mathf.Max(1, Mathf.CeilToInt(d.magnitude / Speed));
#if SD_CE
            float seconds = (flight - .04f) / 60f;
            float g = ((ProjectilePropertiesCE)def.projectile).GravityPerWidth;
            float rise = .5f * g * seconds - gun.ShotHeight / seconds;
            float speed = d.magnitude / seconds;
            intendedTarget = target;
            Launch(gun, new Vector2(nozzle.x, nozzle.z), Mathf.Atan2(rise, speed),
                -d.AngleFlat(), gun.ShotHeight, Mathf.Sqrt(rise * rise + speed * speed), null);
            Destination = new Vector2(nozzle.x + d.x, nozzle.z + d.z);
            minCollisionDistance = 0f;
#else
            // A Thing as the used target lets vanilla report it as hit even
            // after it moves out of this cell. Commit fuel to the aimed ground.
            Launch(gun, nozzle, target.Position, target, ProjectileHitFlags.All);
            destination = nozzle + d;
            ticksToImpact = lifetime = flight;
#endif
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref nozzle, "sdNozzle");
            Scribe_Values.Look(ref cursor, "sdFuelCursor");
            Scribe_Values.Look(ref axis, "sdJetDirection");
            Scribe_Values.Look(ref flight, "sdJetDuration");
            Scribe_Values.Look(ref lastCell, "sdLastFuel", IntVec3.Invalid);
            Scribe_Values.Look(ref spent, "sdJetSpent");
#if SD_CE
            Scribe_Values.Look(ref Destination, "sdJetEnd", Destination, true);
            Scribe_Values.Look(ref GravityPerWidth, "sdJetGravityX", GravityPerWidth, true);
            Scribe_Values.Look(ref GravityPerHeight, "sdJetGravityY", GravityPerHeight, true);
#endif
        }

#if SD_CE
        bool intercepting, inSweep;
        public override void InterceptProjectile(object interceptor, Vector3 point, bool destroyCompletely = false)
        {
            intercepting = true;
            try { base.InterceptProjectile(interceptor, point, destroyCompletely); }
            finally { intercepting = false; }
        }

        protected override bool CheckForCollisionBetween()
        {
            inSweep = true;
            try
            {
                if ((ExactPosition - nozzle).MagnitudeHorizontalSquared() > Reach * Reach + .01f)
                {
                    Destroy();
                    return true;
                }
                return base.CheckForCollisionBetween();
            }
            finally { inSweep = false; }
        }

        public override void Tick()
        {
            base.Tick();
            if (Spawned && !spent) Trail(ExactPosition.Yto0());
        }

        public override void Impact(Thing hit)
        {
            FinishJet(hit, intercepting || inSweep && hit == null || hit?.TryGetComp<CompProjectileInterceptor>() != null);
        }

        public override void DrawAt(Vector3 drawLoc, bool flip = false)
#else
        protected override int MaxTickIntervalRate => 1;
        public override Vector3 ExactPosition =>
            Vector3.Lerp(origin, destination, 1f - ticksToImpact / (float)Mathf.Max(1, flight)).WithY(def.Altitude);
        protected override void TickInterval(int delta)
        {
            base.TickInterval(delta);
            if (Spawned && !spent) Trail(ExactPosition.Yto0());
        }
        protected override void Impact(Thing hitThing, bool blockedByShield = false) => FinishJet(hitThing, blockedByShield);

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
#endif
        {
            if (Spawned && Map == Find.CurrentMap)
                EagleBlastRenderer.FlamePacket(nozzle, axis, ExactPosition.Yto0(), thingIDNumber);
        }

        // The stream is straight and has subcell steps. A single saved cursor
        // suffices to avoid painting a cell twice. Check for a newly closed door
        // even on repeated steps within the same cell.
        bool Trail(Vector3 end)
        {
            if ((end - nozzle).sqrMagnitude > Reach * Reach + .01f) { Destroy(); return false; }
            int steps = Mathf.Max(1, Mathf.CeilToInt((end - cursor).magnitude * 3f));
            for (int i = 1; i <= steps; i++)
            {
                IntVec3 cell = Vector3.Lerp(cursor, end, i / (float)steps).ToIntVec3();
                if (!cell.InBounds(Map) || !cell.CanBeSeenOverFast(Map))
                {
                    Destroy();
                    return false;
                }
                if (cell == lastCell) continue;
                lastCell = cell;
                if (SafeToIgnite(cell)) Map.GetComponent<MapComponent_SDJetFuel>().Ignite(cell, launcher);
            }
            cursor = end;
            return true;
        }

        bool SafeToIgnite(IntVec3 cell)
        {
            float x = Mathf.Abs(cell.x + .5f - nozzle.x), z = Mathf.Abs(cell.z + .5f - nozzle.z);
            float nearX = Mathf.Max(0f, x - .5f), nearZ = Mathf.Max(0f, z - .5f);
            return nearX * nearX + nearZ * nearZ >= 4f
                && (x + .5f) * (x + .5f) + (z + .5f) * (z + .5f) <= Reach * Reach;
        }

        void FinishJet(Thing hit, bool blocked)
        {
            if (spent || !Spawned) return;
            spent = true;
            try
            {
                if (blocked) return;
                Vector3 point = ExactPosition.Yto0();
                if ((point - nozzle).sqrMagnitude > Reach * Reach + .01f) return;
                IntVec3 cell = point.ToIntVec3();
                if (!cell.InBounds(Map)) return;
                // A projectile can arrive after the target has moved. Never
                // relocate an impact to its reported victim or through cover.
                if (hit != null && (!hit.Spawned || !hit.OccupiedRect().Contains(cell))) hit = null;
                if (!cell.CanBeSeenOverFast(Map))
                {
                    if (hit != null) Scald(hit);
                    return;
                }
                if (!Trail(point)) return;
                // Snapshot before hitting anything. Taking damage can remove
                // victims and spawn corpses or fires in the same grid list.
                var contacts = SimplePool<List<Thing>>.Get();
                try
                {
                    if (hit != null && hit.def.useHitPoints && !(hit is Pawn)) contacts.Add(hit);
                    for (int i = 0; i < 5; i++)
                    {
                        IntVec3 c = cell + GenRadial.RadialPattern[i];
                        if (!c.InBounds(Map) || !c.CanBeSeenOverFast(Map) ||
                            (c.ToVector3Shifted() - nozzle).MagnitudeHorizontalSquared() > Reach * Reach) continue;
                        foreach (Thing t in Map.thingGrid.ThingsListAtFast(c))
                            if (t is Pawn p && !p.Dead && !p.Flying && !p.Suspended && !contacts.Contains(t)) contacts.Add(t);
                    }
                    foreach (var contact in contacts) Scald(contact);
                }
                finally { contacts.Clear(); SimplePool<List<Thing>>.Return(contacts); }
            }
            finally { if (!Destroyed) Destroy(); }
        }

        void Scald(Thing target)
        {
            if (!target.Spawned || target.Map != Map || target == launcher || target is Pawn p &&
                (p.Dead || p.health.hediffSet.HasHediff(HediffDefOf.CoveredInFirefoam))) return;
            var heat = def.projectile.damageDef;
            var damage = new DamageInfo(heat, heat.defaultDamage, heat.defaultArmorPenetration, axis.AngleFlat(),
                launcher?.Destroyed == false ? launcher : null, weapon: def, instigatorGuilty: false,
                spawnFilth: false, checkForJobOverride: false, preventCascade: true);
            damage.SetBodyRegion(BodyPartHeight.Undefined, BodyPartDepth.Outside);
            damage.SetAllowDamagePropagation(false);
            target.TakeDamage(damage);
        }
    }

    // The map owns a bounded, transient retry clock, never a second fire
    // simulation. Native fire and fuel have their own persistent records.
    public sealed class MapComponent_SDJetFuel : MapComponent
    {
        readonly Dictionary<IntVec3, int> retry = new Dictionary<IntVec3, int>();
        readonly List<IntVec3> expired = new List<IntVec3>();
        int cleanAfter;
        public MapComponent_SDJetFuel(Map map) : base(map) { }

        internal void Ignite(IntVec3 c, Thing launcher)
        {
            int now = SDService.Tick;
            if (now >= cleanAfter)
            {
                cleanAfter = now + 30;
                foreach (var kv in retry) if (kv.Value <= now) expired.Add(kv.Key);
                foreach (var old in expired) retry.Remove(old);
                expired.Clear();
            }
            if (retry.Count >= 2048 || retry.TryGetValue(c, out int next) && now < next) return;
            retry[c] = now + 30;
            var terrain = c.GetTerrain(map);
            if (terrain == null || terrain.IsWater || terrain.extinguishesFire ||
                ModsConfig.OdysseyActive && FireUtility.GetEffectiveVacuumForFire(c, map) >= .5f) return;
#if SD_CE
            var fuel = ThingDef.Named("FilthPrometheum");
#else
            var fuel = ThingDef.Named("Filth_Fuel");
#endif
            foreach (Thing t in map.thingGrid.ThingsListAtFast(c))
                if (t is Fire || t.def == fuel || t.def.filth?.allowsFire == false) return;
            // Never propagate a failed filth placement onto a different cell.
            if (!FilthMaker.TryMakeFilth(c, map, fuel, 1, FilthSourceFlags.None, false)) return;
#if !SD_CE
            FireUtility.TryStartFireIn(c, map, .2f, launcher?.Destroyed == false ? launcher : null);
#endif
        }
    }
}
