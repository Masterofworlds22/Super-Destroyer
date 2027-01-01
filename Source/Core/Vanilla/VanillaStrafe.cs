using System;
using RimWorld;
using UnityEngine;
using Verse;
namespace SuperDestroyer
{
    public static partial class Effects
    {
        public const int StrafeRoundCount = 60, EagleFlybyOffset = 72, EagleFlybyTicks = 42, EagleDescentAllowanceTicks = 16;
        public const float EagleSpriteSize = 7f;
        static readonly MaterialPropertyBlock eaglePaint = new MaterialPropertyBlock();
        static readonly Vector2[] EagleEngineOutlets = { new Vector2(.4248450966f,.8117680243f), new Vector2(.5749178011f,.8117616924f) };
        public static int EagleEngineCount => EagleEngineOutlets.Length;
        public static Vector2 EagleEngineUV(int index) => EagleEngineOutlets[index];
        public static Color EaglePaintFor(Map map) => SDMapLighting.PaintColorFor(map, Color.white);
        public static int EagleBodyRenderQueue => SignalRenderQueue + 4;
        public static int EagleExhaustRenderQueue => SignalRenderQueue + 5;
        public static int StrafeNativeLaunches, StrafeNativeContacts, StrafeDirectDispatches, StrafeBlastDispatches, StrafeIntercepts, StrafeOffMapSkipped;
        public static int StrafeEmissionOffset(CallRecord call, Map map, int index) => (index * EagleEmissionTicks(call,map) + StrafeRoundCount - 1) / StrafeRoundCount;
        public static Vector3 StrafeDestination(CallRecord call, int index)
        {
            Vector3 forward = EagleDirection(call), side = new Vector3(forward.z,0,-forward.x);
            float lateral = Hash01(call.seed,index,17)*4f-2f;
            return call.beacon.ToVector3Shifted() + forward*((index+.5f)*.5f) + side*lateral;
        }
        public static int StrafeExpectedContactTick(CallRecord call, Map map, int index, int emissionStart)
            => emissionStart + StrafeEmissionOffset(call,map,index) + SDStrafeRound.DescentTicks(SkyHeight(map));
        static void TickStrafe(CallRecord call, Map map)
        {
            int elapsed = Math.Max(0,Tick-call.startTick);
            int due = Math.Min(StrafeRoundCount,(elapsed*StrafeRoundCount/EagleEmissionTicks(call,map))+1);
            while(call.emissionCursor < due)
            {
                int index=call.emissionCursor++;
                Vector3 dest=StrafeDestination(call,index);
                if(!dest.ToIntVec3().InBounds(map)){StrafeOffMapSkipped++;continue;}
                var round=(SDStrafeRound)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_StrafeRound"));
                round.emissionIndex=index;round.launchTick=Tick;
                Vector3 source=EagleGunPosition(call,Tick);
                round.Visual=new SDProjectileVisual {callId=call.id,source=source,destination=dest,initialHeight=SkyHeight(map)};
                IntVec3 entry=source.ToIntVec3().ClampInsideMap(map);
                GenSpawn.Spawn(round,entry,map);
                round.Launch(call.owner ?? (Thing)round,entry.ToVector3Shifted(),new LocalTargetInfo(dest.ToIntVec3()),
                    new LocalTargetInfo(dest.ToIntVec3()),ProjectileHitFlags.None,false,null,null);
                NativeProjectiles++;StrafeNativeLaunches++;
            }
            if(Tick>=call.endTick&&!call.flybyAnnounced)
            {call.flybyAnnounced=true;PlayCue("SD_EagleFlyby",map,call.beacon.ToVector3Shifted());}
        }
        internal static float SkyHeight(Map map)
        {
            // Start above native high shields rather than spawning inside their sphere.
            // Native CE still decides whether the incoming projectile is intercepted.
            float height = 38f;
            foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.ProjectileInterceptor))
            {
                CompProjectileInterceptor interceptor = thing.TryGetComp<CompProjectileInterceptor>();
                if (interceptor != null && interceptor.Props.interceptAirProjectiles)
                    height = Mathf.Max(height, interceptor.Props.radius + 2.5f);
            }
            return height;
        }

        public static Vector3 EagleDirection(CallRecord call)
        {
            if (Eagle500Bombs.IsBomb500(call.kind)) return Eagle500Bombs.AircraftDirection(call);
            if (EagleAirstrikes.IsAirstrike(call.kind)) return EagleAirstrikes.AircraftDirection(call);
            Vector3 direction = call.heading.Yto0().normalized;
            return direction.sqrMagnitude < .5f ? Vector3.forward : direction;
        }

        public static int EagleAttackTicks(CallRecord call)
            => call.endTick > call.startTick ? call.endTick - call.startTick : EagleFlybyOffset;

        public static int EagleEmissionTicks(CallRecord call, Map map)
        {
            int duration = EagleAttackTicks(call);
            // An already active three-second run retains its saved schedule.
            // New calls use the shorter attack window, with physical travel time.
            return duration == 180 ? 180 : Math.Max(1, duration - EagleDescentAllowanceTicks);
        }

        public static Vector3 EaglePosition(CallRecord call, int tick)
        {
            if (Eagle500Bombs.IsBomb500(call.kind)) return Eagle500Bombs.AircraftPosition(call, tick);
            if (EagleAirstrikes.IsAirstrike(call.kind)) return EagleAirstrikes.AircraftPosition(call, tick);
            // One continuous visible approach/pass route, including the gun run.
            // Follow this call's saved attack end, retaining the 90-per-42 speed.
            float distance = -28f + (tick - call.startTick - EagleAttackTicks(call)) * (90f / EagleFlybyTicks);
            return (call.beacon.ToVector3Shifted() + EagleDirection(call) * distance + Vector3.forward * 12f)
                .WithY(AltitudeLayer.MoteOverhead.AltitudeFor());
        }

        public static Vector3 EagleGunPosition(CallRecord call, int tick) => EaglePosition(call,tick)+EagleDirection(call)*2.6f;

        public static bool EagleInFlight(CallRecord call, Map map)
        {
            if (Eagle500Bombs.IsBomb500(call.kind)) return Eagle500Bombs.AircraftInFlight(call, map);
            if (EagleAirstrikes.IsAirstrike(call.kind)) return EagleAirstrikes.AircraftInFlight(call, map);
            if (call.kind != StratagemKind.Strafe || map == null || call.startTick < 0
                || call.phase == CallPhase.Cancelled || Tick < call.startTick) return false;
            Vector3 position = EaglePosition(call, Tick), direction = EagleDirection(call);
            // Allow the whole airframe and aft exhaust to clear the map. Test only
            // the exit-facing boundaries so an off-map entry can still approach.
            const float margin = 8f;
            if (direction.x > .0001f && position.x > map.Size.x + margin || direction.x < -.0001f && position.x < -margin) return false;
            if (direction.z > .0001f && position.z > map.Size.z + margin || direction.z < -.0001f && position.z < -margin) return false;
            return true;
        }

        static void DrawEagleEngine(Vector3 outlet, Vector3 aft, int engine)
        {
            // Measured dense root and alpha>32 bounds in the final512x768 PNG;
            // see assets-eagle-plume.json. Tail runs image-down/local-Z.
            Vector2 rootUV = new Vector2(.5f, .08170572917f);
            Vector4 alphaUV = new Vector4(.1953125f, .04427083333f, .8046875f, .9466145833f);
            float phase = Tick * 1.1f + engine * 1.7f;
            float visibleLength = 3.1f * (.97f + .03f * Mathf.Sin(phase));
            float visibleWidth = 1.4f * (1f + .025f * Mathf.Cos(phase));
            Vector3 size = new Vector3(visibleWidth / (alphaUV.z - alphaUV.x), 1, visibleLength / (alphaUV.w - alphaUV.y));
            Quaternion facing = Quaternion.AngleAxis((-aft).AngleFlat(), Vector3.up);
            Vector3 center = outlet - facing * new Vector3((rootUV.x - .5f) * size.x, 0, (.5f - rootUV.y) * size.z);
            DrawEaglePlumeQuad(center, facing, size);
        }

        static void DrawEaglePlumeQuad(Vector3 center, Quaternion facing, Vector3 size)
        {
            // One filled source-registered raster per engine. Fixed white tint
            // preserves its white-hot/yellow pixels and bounds material caching.
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(center, facing, size),
                MatQueued("Effects/EagleAfterburner", Color.white, EagleExhaustRenderQueue), 0);
        }
        static void DrawStrafe(CallRecord call, Map map)
        {
            bool visible = call.kind == StratagemKind.Strafe && (call.phase == CallPhase.Effect || call.phase == CallPhase.Complete)
                || (EagleAirstrikes.IsAirstrike(call.kind) || Eagle500Bombs.IsBomb500(call.kind)) && (call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect || call.phase == CallPhase.Complete);
            if (!visible || !EagleInFlight(call, map)) return;
                Vector3 d = EagleDirection(call);
                Vector3 p = EaglePosition(call, Tick).WithY(SignalDrawAltitude);
                Quaternion facing = Quaternion.AngleAxis(d.AngleFlat(), Vector3.up);
                // Aircraft paint follows the same map sky tint as destroyers.
                // Keep the independent post-light engine plumes emissive.
                eaglePaint.Clear(); eaglePaint.SetColor("_Color", EaglePaintFor(map));
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p, facing, new Vector3(EagleSpriteSize, 1, EagleSpriteSize)),
                    MatQueued("Effects/Eagle", Color.white, EagleBodyRenderQueue), 0, null, 0, eaglePaint);
                if (call.kind == StratagemKind.RocketPods)
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p + Vector3.up * .001f, facing,
                        new Vector3(EagleSpriteSize, 1, EagleSpriteSize)),
                        MatQueued("Effects/EagleRippleRails", Color.white, EagleBodyRenderQueue + 1), 0, null, 0, eaglePaint);
                for (int engine = 0; engine < EagleEngineCount; engine++)
                {
                    Vector2 uv = EagleEngineUV(engine);
                    Vector3 outlet = p + facing * new Vector3((uv.x - .5f) * EagleSpriteSize, .001f, (.5f - uv.y) * EagleSpriteSize);
                    DrawEagleEngine(outlet, -d, engine);
                }
        }
    }
}
