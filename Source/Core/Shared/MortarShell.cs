using RimWorld;
using UnityEngine;
using Verse;
#if SD_CE
using CombatExtended;
#endif

namespace SuperDestroyer
{
    // Give both native projectile engines the same ranging solution. The
    // flight remains a real overhead projectile, including after launcher loss.
#if SD_CE
    public sealed class SDMortarShell : ProjectileCE_Explosive
#else
    public sealed class SDMortarShell : Projectile_Explosive
#endif
    {
        public IntVec3 mark;
        public int duration, gunId, fired;
        public Vector3 Heading => path.normalized;
        public float Elevation => elevation;
        Vector3 path;
        float elevation;
        bool spent;
        Pawn fieldOwner;
        int fieldCallId;
        bool GasShell => def.defName == "SD_MortarGas";
        bool FieldShell => GasShell || def.defName == "SD_MortarEMS";

        public void Lob(Building_SDSentry gun, Vector3 lip, IntVec3 cell)
        {
            mark = cell;
            gunId = gun.thingIDNumber;
            if (FieldShell)
            {
                // The gun can retract and its deployment call can be pruned before landing.
                fieldOwner = gun.owner;
                fieldCallId = gun.callId;
            }
            fired = SDService.Tick;
            path = (cell.ToVector3Shifted() - lip).Yto0();
            float distance = path.magnitude;
            duration = 165 + Mathf.RoundToInt(distance * .42f);
            float seconds = (duration - .08f) / 60f;
            float gravity = 17.64f;
#if SD_CE
            gravity = ((ProjectilePropertiesCE)def.projectile).GravityPerWidth;
#endif
            float vertical = .5f * gravity * seconds - gun.ShotHeight / seconds;
            float horizontal = distance / seconds;
            elevation = Mathf.Atan2(vertical, horizontal);
#if SD_CE
            intendedTarget = cell;
            float speed = Mathf.Sqrt(vertical * vertical + horizontal * horizontal);
            // CE uses counter-clockwise yaw from north for projectiles.
            Launch(gun, new Vector2(lip.x, lip.z), elevation, -path.AngleFlat(), gun.ShotHeight, speed, null);
            Destination = new Vector2(cell.x + .5f, cell.z + .5f);
#else
            Launch(gun, lip.Yto0(), cell, cell, ProjectileHitFlags.IntendedTarget);
            destination = cell.ToVector3Shifted();
            ticksToImpact = lifetime = duration;
#endif
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref fired, "sdMortarFired");
            Scribe_Values.Look(ref duration, "sdMortarDuration");
            Scribe_Values.Look(ref mark, "sdMortarMark");
            Scribe_Values.Look(ref gunId, "sdMortarLauncher");
            Scribe_Values.Look(ref path, "sdMortarPath");
            Scribe_Values.Look(ref elevation, "sdMortarElevation");
            Scribe_Values.Look(ref spent, "sdMortarSpent");
            if (FieldShell)
            {
                Scribe_References.Look(ref fieldOwner, "sdMortarOwner");
                Scribe_Values.Look(ref fieldCallId, "sdMortarCall");
            }
#if SD_CE
            // CE normally omits trajectory-derived defaults but may not yet
            // have restored both gravity components while loading those fields.
            Scribe_Values.Look(ref Destination, "sdMortarDestination", Destination, true);
            Scribe_Values.Look(ref GravityPerWidth, "sdMortarWidth", GravityPerWidth, true);
            Scribe_Values.Look(ref GravityPerHeight, "sdMortarHeight", GravityPerHeight, true);
#endif
        }

        // A field round never enters the blast or roof-collapse paths. Only
        // a real arrival after native interception tests can release its payload.
        void ReleaseField(IntVec3 cell)
        {
            if (spent || Destroyed || Map == null) return;
            spent = true;
            try
            {
                var fields = Map.GetComponent<MapComponent_SDFields>();
                if (GasShell) fields.Emit(cell, fieldOwner, fieldCallId, 7f, 900, def);
                else fields.Emit(cell, fieldOwner, fieldCallId, 5f, 480);
            }
            finally { if (!Destroyed) Destroy(); }
        }

        public float Fraction => Mathf.Clamp01(1f - ticksToImpact / (float)Mathf.Max(1, duration));
#if SD_CE
        bool intercepted;
        public override void InterceptProjectile(object interceptor, Vector3 position, bool destroyCompletely = false)
        {
            intercepted = true;
            try { base.InterceptProjectile(interceptor, position, destroyCompletely); }
            finally { intercepted = false; }
        }

        protected override bool CheckForCollisionBetween()
        {
            if (!FieldShell) return base.CheckForCollisionBetween();
            if (base.CheckForCollisionBetween() || Destroyed || Map == null) return true;
            if (!ShouldCollideWithSomething) return false;
            if (CombatExtended.Compatibility.BlockerRegistry.ImpactSomethingCallback(this, launcher)) return true;
            ReleaseField(ExactPosition.ToIntVec3());
            return true;
        }

        public override void Impact(Thing hitThing)
        {
            if (FieldShell) { if (!Destroyed) Destroy(); return; }
            if (spent || Destroyed || Map == null) return;
            spent = true;
            var c = ExactPosition.ToIntVec3();
            if (intercepted || !c.InBounds(Map) || c.GetRoof(Map)?.isThickRoof == true ||
                hitThing?.TryGetComp<CompProjectileInterceptor>() != null ||
                hitThing == null && ExactPosition.y > CollisionVertical.WallCollisionHeight + .1f)
            { Destroy(); return; }
            var blast = new MapComponent_SDEagleBlast.AirstrikeImpact(this, CE_ThingDefOf.ExplosionCE);
            base.Impact(hitThing);
            blast.Finish();
        }

        public override void DrawAt(Vector3 drawLoc, bool flip = false)
#else
        protected override int MaxTickIntervalRate => 1;
        public override Vector3 ExactPosition => Vector3.Lerp(origin, destination, Fraction).WithY(def.Altitude);

        protected override void ImpactSomething()
        {
            if (FieldShell) ReleaseField(Position);
            else base.ImpactSomething();
        }

        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            if (FieldShell) { if (!Destroyed) Destroy(); return; }
            if (spent || Destroyed || Map == null) return;
            spent = true;
            if (blockedByShield || !Position.InBounds(Map) || Position.GetRoof(Map)?.isThickRoof == true)
            { Destroy(); return; }
            var blast = new MapComponent_SDEagleBlast.AirstrikeImpact(this, ThingDefOf.Explosion);
            base.Impact(hitThing, false);
            blast.Finish();
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
#endif
        {
            if (Map != Find.CurrentMap || !Spawned) return;
            SentryPresentation.DrawMortarShell(ExactPosition, path, Fraction, Map, FieldShell, GasShell);
        }
    }

    public static partial class SentryPresentation
    {
        internal static void DrawMortarShell(Vector3 pos, Vector3 path, float t, Map map, bool fieldShell, bool gasShell)
        {
            float lift = Mathf.Lerp(8f, 17f, Mathf.Clamp01(path.magnitude / 100f));
            float height = 4f * t * (1f - t);
            Vector3 shown = pos.WithY(Effects.SignalDrawAltitude);
            shown.z += height * lift;
            Vector3 forward = path + Vector3.forward * (4f * lift * (1f - 2f * t));
            float angle = forward.AngleFlat();
            float scale = 1f + .55f * height;
            var shadow = pos.WithY(AltitudeLayer.Shadows.AltitudeFor());
            Plane(MaterialFor("Things/Sentries/TopDown/MortarRound", 2999), shadow, angle,
                new Vector3(.32f, 1, .68f), new Color(0, 0, 0, .43f - .32f * height));
            var tint = Color.Lerp(SDMapLighting.AmbientTintFor(map), Color.white, .37f);
            if (fieldShell) tint *= gasShell ? new Color(.76f, 1f, .41f) : new Color(.6f, .9f, 1f);
            Plane(MaterialFor("Things/Sentries/TopDown/MortarRound", 3011), shown, angle,
                new Vector3(.27f * scale, 1, .62f * scale), tint);
        }

        static void MortarKick(Building_SDSentry gun, ref Vector3 head, float yaw)
        {
            int t = SDService.Tick - gun.lastEmissionTick;
            if (t < 0 || t >= 22) return;
            float kick = t < 3 ? t / 3f : Mathf.SmoothStep(1f, 0f, (t - 3) / 19f);
            head -= Vector3.forward.RotatedBy(yaw) * (.095f * kick);
        }
    }

    internal static partial class EagleBlastRenderer
    {
        internal static void MortarMuzzle(Building_SDSentry gun, int age)
        {
            if (glow == null) Prepare();
            Vector3 lip = gun.lastEmissionSource.WithY(Effects.SignalDrawAltitude);
            float f = Mathf.Clamp01(1f - age / 5f);
            if (f > 0)
            {
                try
                {
                    Sheet(glow, lip, 1.48f, 1.48f, 0, ember, .85f*f);
                    Sheet(flame, lip + Vector3.forward * .21f, .35f, .88f, 0, Color.white, f);
                    Sheet(glow, lip, .47f, .66f, 0, gold, 1.88f*f);
                }
                finally { light.Flush(); }
            }
            var tint = Color.Lerp(SDMapLighting.AmbientTintFor(gun.Map), Color.white, .27f);
            for (int i = 0; i < 5; i++)
            {
                float t = (age - 2*i) / 31f;
                if (t < 0f || t >= 1f) continue;
                float size = .24f + t * 1.04f;
                float side = .18f * (i - 2);
                Vector3 offset = new Vector3(side * (.45f + t), 0f, 1.25f*t);
                Sheet(smoke, lip + offset, size, size * 1.16f, 20f * i, tint, .5f * (1f - t));
            }
        }
    }
}
