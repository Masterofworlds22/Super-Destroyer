using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // The flight and hits are owned by the native projectile. Keep only a
    // short history of real, powered movement on the visible map.
    public sealed class MapComponent_SDRocketEffects : MapComponent
    {
        internal struct Segment
        {
            internal Vector3 from, to;
            internal int tick, seed;
        }
        readonly Queue<Segment> trail = new Queue<Segment>(32);
        readonly Queue<SentryHit> hits = new Queue<SentryHit>(4);
        internal const int TrailTicks = 35, ImpactTicks = 48;
        public MapComponent_SDRocketEffects(Map map) : base(map) { }
        public static int CountFor(Map map) => map?.GetComponent<MapComponent_SDRocketEffects>()?.hits.Count ?? 0;
        public static int TrailCountFor(Map map) => map?.GetComponent<MapComponent_SDRocketEffects>()?.trail.Count ?? 0;

        internal static bool Track(SDSentryBullet shell, Vector3 from, Vector3 to)
        {
            var map = shell.Map;
            if (map == null || map != Find.CurrentMap || !from.InBounds(map) || !to.InBounds(map)
                || from.ToIntVec3().Fogged(map) || to.ToIntVec3().Fogged(map)) return false;
            var q = map.GetComponent<MapComponent_SDRocketEffects>()?.trail;
            float length2 = (to - from).Yto0().sqrMagnitude;
            if (q == null || length2 < .0001f || length2 > 16f) return false;
            // The longest fresh wake quad spans 1.96 times this step. Leave
            // room for its trailing 0.48 span outside the mouth of the tube.
            var heading = (to - from).Yto0().normalized;
            var cut = new SentryPresentation.MuzzleCut(shell, to, heading);
            float available = cut.Room(.29f);
            if (available <= .015f) return false;
            if (available < 1.48f * Mathf.Sqrt(length2)) from = to - heading * (available / 1.48f);
            if (q.Count >= 256) q.Dequeue();
            q.Enqueue(new Segment {
                from = from, to = to, tick = SDService.Tick,
                seed = unchecked(shell.thingIDNumber * 719 + SDService.Tick * 17)
            });
            return true;
        }

        // The CE and vanilla collision column is stationary. Trace the actual
        // projection once per game tick rather than spawning motes per frame.
        internal static void AirTrail(SDAirstrikeBomb rocket)
        {
            Map map = rocket.Map;
            var path = rocket.ballistics;
            int now = SDService.Tick;
            if (map != Find.CurrentMap || path == null || now <= path.releaseTick || now > path.releaseTick + path.flightTicks) return;
            Vector3 from = EagleRockets.At(path, now - 1), to = EagleRockets.At(path, now);
            if (!from.InBounds(map) || !to.InBounds(map) || from.ToIntVec3().Fogged(map) || to.ToIntVec3().Fogged(map)) return;
            var q = map.GetComponent<MapComponent_SDRocketEffects>()?.trail;
            if (q == null) return;
            if (q.Count >= 256) q.Dequeue();
            q.Enqueue(new Segment { from = from, to = to, tick = now, seed = unchecked(rocket.thingIDNumber * 719 + now * 17) });
        }

        internal static bool Impact(Map map, IntVec3 center, int projectileId, Vector3 direction, bool elevated)
        {
            var q = map?.GetComponent<MapComponent_SDRocketEffects>()?.hits;
            if (q == null || !SentryHit.TryCreate(map, center, projectileId, direction, elevated, out var hit))
                return false;
            if (q.Count >= 48) q.Dequeue();
            q.Enqueue(hit);
            return true;
        }

        public override void MapComponentTick()
        {
            if (trail.Count == 0 && hits.Count == 0) return;
            int tick = SDService.Tick;
            while (trail.Count > 0 && tick - trail.Peek().tick >= TrailTicks) trail.Dequeue();
            while (hits.Count > 0 && tick - hits.Peek().tick >= ImpactTicks) hits.Dequeue();
        }

        public override void MapComponentDraw()
        {
            if ((trail.Count == 0 && hits.Count == 0) || map != Find.CurrentMap || Find.CameraDriver == null) return;
            var view = Find.CameraDriver.CurrentViewRect.ExpandedBy(4);
            Color sky = SDMapLighting.AmbientTintFor(map);
            int now = SDService.Tick;
            foreach (var s in trail)
                if (view.Contains(s.to.ToIntVec3()) && !s.to.ToIntVec3().Fogged(map) && !s.from.ToIntVec3().Fogged(map))
                    EagleBlastRenderer.RocketWake(s, now - s.tick, sky);
            foreach (var h in hits)
                if (view.Contains(h.center) && !h.center.Fogged(map))
                    EagleBlastRenderer.RocketHit(h, now - h.tick, sky);
        }

        public override void MapRemoved() { trail.Clear(); hits.Clear(); }
    }

    internal static partial class EagleBlastRenderer
    {
        internal static void RocketLaunch(Building_SDSentry sentry, int age)
        {
            if (glow == null) Prepare();
            Vector3 port = sentry.lastEmissionSource.WithY(Effects.SignalDrawAltitude);
            float angle = sentry.AimAngle;
            float front = .18f, rear = .45f;
            var reg = SentryPresentation.RegistrationFor(sentry);
            if (SentryPresentation.UsesTopDown(sentry) && reg?.muzzles?.Count > 0)
            {
                // Each tube is offset from the pivot. Undo its local bearing
                // to recover the heading at launch even if the rack turns.
                var uv = reg.muzzles[sentry.lastMuzzleIndex % reg.muzzles.Count];
                var offset = new Vector3(reg.headOffset.x, 0, reg.headOffset.y);
                var radial = (port - sentry.TrueCenter() - offset).Yto0();
                angle = radial.AngleFlat() - new Vector3(uv.x - reg.pivot.x, 0, reg.pivot.y - uv.y).AngleFlat();
                // Front and rear lips measured on the 512 px authored rack.
                float size = SentryPresentation.HeadSizeFor(sentry);
                front = SentryPresentation.LipOffset(sentry);
                rear = (468f / 512f - uv.y) * size;
            }
            var axis = Vector3.forward.RotatedBy(angle);
            var aft = port - axis * rear;
            var nose = port + axis * front;
            int k = unchecked(sentry.thingIDNumber * 31 + sentry.EmittedShots * 157);
            float t = age, burn = Bell(t / 4.6f);
            float reach = (.9f + 1.07f * Growth((t + 1) * .58f)) * (.9f + .2f * Unit(k));
            Color air = Color.Lerp(SDMapLighting.AmbientTintFor(sentry.Map), Color.white, .23f + .77f * burn);
            try
            {
                if (age < 11)
                {
                    Sheet(glow, nose, 1.58f, 1.58f, angle, gold, 1.3f * Bell(t / 2.4f));
                    Sheet(glow, aft - axis * .28f, 2.8f, 3.8f, angle, ember, .88f * burn);
                    // A narrow throat opens into a lateral fan of hot gas.
                    for (int i = -1; i <= 1; i++)
                    {
                        float yaw = angle + 180f + i * 13f;
                        var jet = Vector3.forward.RotatedBy(yaw);
                        Sheet(flame, aft + jet * (.44f * reach), .56f, reach, yaw, Color.white, .86f * burn);
                        Sheet(glow, aft + jet * (.33f * reach), .46f, reach * 1.44f, yaw, gold, 1.42f * burn);
                    }
                    Sheet(glow, aft - axis * .34f, .23f, 1.4f, angle, Color.white, 2.55f * burn);
                }
                float expansion = Growth((t+1) * .14f);
                float fade = (1 - Ease((t - 6) / 34f)) * expansion;
                for (int i = 0; i < 8; i++)
                {
                    float yaw = angle + 180f + (Unit(k+i)-.5f) * 56f;
                    var dir = Vector3.forward.RotatedBy(yaw);
                    var p = aft + dir * (.2f + (.55f + 1.69f * Unit(k+13+i)) * expansion);
                    float w = (.38f + .84f * expansion + .014f * t) * (.86f + .32f * Unit(k-i));
                    var tint = Color.Lerp(new Color(.74f,.70f,.63f), warm, .66f * burn) * air;
                    Sheet(i%2 == 0 ? ash : smoke, p + Vector3.forward * (.008f * t), w, w * 1.34f, yaw, tint, .78f * fade);
                }
                Sheet(smoke,nose + axis * (.42f * expansion),.39f+.022f*t,.51f+.03f*t,angle,air,.65f*fade);
            }
            finally { light.Flush(); }
        }

        internal static void RocketMotor(Thing rocket, Vector3 position, Vector3 axis, float clearance)
        {
            if (rocket.Map == null || rocket.Map != Find.CurrentMap || !position.InBounds(rocket.Map)
                || position.ToIntVec3().Fogged(rocket.Map)) return;
            // Keep the rack's rear backblast separate. The motor starts .31
            // tiles behind the rocket center. The longest halo reaches another
            // .36 + 2.4/2 tiles back once the rocket has cleared the launcher.
            float opening = Mathf.Clamp01((clearance - .31f) / 1.56f);
            if (opening < .001f || axis.sqrMagnitude < .5f) return;
            if (glow == null) Prepare();
            float angle = axis.AngleFlat();
            Vector3 p = position.WithY(Effects.SignalDrawAltitude) - axis * .31f;
            float jet = opening * (.89f + .38f * Unit(unchecked(rocket.thingIDNumber * 73 + SDService.Tick)));
            float width = Mathf.Sqrt(opening);
            try
            {
                Sheet(flame, p - axis * (.47f * jet), .25f * width, jet, angle, Color.white, .98f);
                Sheet(glow, p - axis * (.36f * opening), 1.1f * width, 2.4f * opening, angle, ember, 1.28f);
                Sheet(glow, p - axis * (.33f * opening), .32f * width, 1.64f * opening, angle, gold, 2.43f);
                Sheet(glow, p - axis * (.21f * opening), .14f * width, 1.16f * opening, angle, Color.white, 2.24f);
            }
            finally { light.Flush(); }
        }

        internal static void RocketWake(MapComponent_SDRocketEffects.Segment s, int age, Color sky)
        {
            if (glow == null) Prepare();
            float t = age / (float)MapComponent_SDRocketEffects.TrailTicks;
            float fade = 1f - Ease(t);
            Vector3 span = (s.to - s.from).Yto0();
            float length = span.magnitude, yaw = span.AngleFlat();
            float drift = Unit(s.seed) - .5f;
            var p = ((s.from + s.to) * .5f).WithY(Effects.SignalDrawAltitude);
            p += new Vector3(drift * .39f, 0, .25f + .43f * (Unit(s.seed+1) - .5f)) * t;
            float w = (.23f + .72f * t) * (.9f + .24f * Unit(s.seed + 2));
            var air = Color.Lerp(sky,Color.white,.24f + .76f * Bell(age / 2.4f));
            // Overlap the actual travelled spans so each tick joins the
            // previous one. Advect smoke independently of the projectile.
            Sheet(ash,p,w,length * 1.89f + .34f * t,yaw,air,.76f * fade);
            Sheet(smoke,p,w * .49f,length * 1.96f,yaw,air,.58f * fade * fade);
        }

        internal static void RocketHit(SentryHit hit, int age, Color sky)
        {
            if (glow == null) Prepare();
            var p = hit.center.ToVector3Shifted().WithY(Effects.SignalDrawAltitude);
            var axis = hit.forward;
            int k = hit.seed;
            float a = age, pulse = Bell(a / 3.6f), heat = Bell(a / 8f);
            float rise = Growth((a+1) * .17f);
            float fade = 1 - Ease((a - 7) / 40f);
            var ambient = Color.Lerp(sky,Color.white,.12f + .88f * heat);
            var tint = hit.water ? new Color(.72f,.88f,.98f)
                : hit.hard ? new Color(.68f,.665f,.63f) : new Color(.78f,.61f,.45f);
            try
            {
                // A tight core with a forward fan and a short-lived pressure front.
                if (age < 16)
                {
                    float diameter = .64f + 3.22f * rise;
                    Sheet(shock,p,diameter,diameter * (hit.water ? .65f : .88f),0,ambient,.68f * (1-Ease(a/14f)));
                    Sheet(glow,p,5.7f,5.7f,0,ember,1.58f*pulse);
                    Sheet(glow,p,2.24f,2.24f,0,warm,3.1f*pulse);
                    Sheet(fire,p + axis * (.38f*rise),1.03f+rise,1.35f+1.45f*rise,axis.AngleFlat(),Color.white,heat);
                    Sheet(flame,p,.77f+rise,.83f+rise,k%180,Color.white,pulse);
                }
                for (int i=0; i<6; i++)
                {
                    int seed = unchecked(k + i*73);
                    var v = Dir(i * Tau / 6f + Unit(seed+1) * .8f);
                    float w = (.54f + rise * .85f) * (.86f + .33f * Unit(seed));
                    if (!hit.airborne)
                    {
                        var arc = (v * (.64f + .36f*Unit(seed+2)) + axis*.24f) * rise;
                        float h = hit.water ? 1.68f : .78f;
                        Sheet(ash,p + arc + Vector3.forward * (h * .46f * rise), w, w + h * rise,
                            v.x*39f,tint*ambient,.84f*fade);
                    }
                    if (i<3 && !hit.water)
                    {
                        var plume = p + (axis * (.48f * i) + v * .28f) * rise + Vector3.forward * (.016f*a);
                        var color = Color.Lerp(new Color(.32f,.31f,.30f),new Color(1,.48f,.12f),heat) * ambient;
                        Sheet(smoke,plume,w,w*1.39f,seed%180,color,.93f*fade);
                    }
                }
                if (hit.water || age > 24) return;
                for (int i=0; i<15; i++)
                {
                    int seed = unchecked(k + i*113);
                    float t = (a+.36f)/(10f + 14f * Unit(seed));
                    if (t>=1) continue;
                    var v = axis * (1.95f * Unit(seed+1)) + Dir(i*2.4f + Unit(seed+2)) * (1.28f + Unit(seed+3));
                    float h = .45f + Unit(seed+4);
                    var pos = p + v*t + Vector3.forward*(4*h*t*(1-t));
                    float yaw = (v + Vector3.forward*(4*h*(1-2*t))).AngleFlat();
                    float opacity = 1 - Ease((t-.35f)/.65f);
                    if (hit.airborne || i < (hit.hard ? 12 : 8))
                        Sheet(glow,pos,.104f,.23f + .88f*heat,yaw,Color.Lerp(warm,ember,t),3.45f*opacity);
                    else Sheet(hit.hard ? slab : grit,pos,.13f,.2f,yaw,tint*ambient*.46f,opacity);
                }
            }
            finally { light.Flush(); }
        }
    }
}
