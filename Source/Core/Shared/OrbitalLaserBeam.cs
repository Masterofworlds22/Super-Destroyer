using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // One transient history per active call. Only the render resources are shared.
    public sealed partial class OrbitalLaserBeam
    {
        const int DebrisTicks = 42;
        readonly Vector3[] trail = new Vector3[DebrisTicks];
        int previous = -1, samples;
        Vector3 onset;

        static Material column, glow, bloom, ripple;
        static MaterialPropertyBlock tint;
        static DrawBatch blooms;

        static bool Active(CallRecord call, int tick)
            => call != null && call.kind == StratagemKind.Laser && call.phase == CallPhase.Effect
                && call.startTick >= 0 && tick >= call.startTick && tick < call.endTick
                && float.IsFinite(call.position.x) && float.IsFinite(call.position.z);

        public void Observe(CallRecord call, int tick)
        {
            if (!Active(call, tick)) return;
            Vector3 hit = call.position.WithY(Effects.SignalDrawAltitude);
            if (previous != tick)
            {
                // After loading, never interpolate debris from an unknown earlier hit.
                if (samples == 0 || previous != tick - 1 || tick == call.startTick)
                {
                    samples = 0;
                    onset = tick == call.startTick || !call.beacon.IsValid ? hit
                        : call.beacon.ToVector3Shifted().WithY(hit.y);
                }
                samples = Mathf.Min(samples + 1, DebrisTicks);
                previous = tick;
            }
            trail[tick % DebrisTicks] = hit;
        }

        public void Draw(CallRecord call, Map map, int tick)
        {
            if (map == null || map != Find.CurrentMap || call?.map != map || !Active(call, tick)) return;
            // A paused save can draw before the first simulation tick.
            if (previous != tick) Observe(call, tick);
            Vector3 hit = trail[tick % DebrisTicks];
            Vector3 source = Effects.CallSkySource(call, map).WithY(hit.y);
            Vector3 delta = source - hit;
            float length = delta.MagnitudeHorizontal();
            if (!float.IsFinite(length)) return;

            // The beam can cross the camera even if neither endpoint is visible.
            // Allow for the full spark lifetime plus 42 ticks of contact motion.
            var camera = Find.CameraDriver;
            if (camera == null) return;
            CellRect view = camera.CurrentViewRect.ExpandedBy(12);
            if (Mathf.Max(hit.x, source.x) < view.minX || Mathf.Min(hit.x, source.x) > view.maxX + 1
                || Mathf.Max(hit.z, source.z) < view.minZ || Mathf.Min(hit.z, source.z) > view.maxZ + 1)
                return;

            if (column == null) Initialize();
            int age = tick - call.startTick;
            float power = Mathf.SmoothStep(.08f, 1, Mathf.Clamp01((call.endTick - tick) / 11f));
            float flash = Bell(age / 6.5f);
            float beat = .55f + .28f * Mathf.Sin(age * .32f) + .17f * Mathf.Sin(age * .71f);
            try
            {
                // A directly overhead source still has a contact point.
                if (length >= .01f) Column(hit, source, delta, length, age, power, flash, beat);
                if (view.Contains(hit.ToIntVec3())) Contact(hit, tick, age, power, flash, beat);
            }
            finally
            {
                blooms.Flush();
            }
        }

        static float Bell(float x) => Mathf.Exp(-x*x);
        static Material Profile(string id, int w, int h, int order, bool light,
            System.Func<float,float,Color> profile)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) {
                name = id, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            Color32[] colors = new Color32[w*h];
            for (int y=0; y<h; y++)
            for (int x=0; x<w; x++)
                colors[y*w+x]=profile(2f*x/(w-1)-1,2f*y/(h-1)-1);
            tex.SetPixels32(colors);
            tex.Apply(false,true);
            return new Material(light ? ShaderDatabase.MoteGlow : ShaderDatabase.TransparentPostLight)
                { name=id, mainTexture=tex, renderQueue=Effects.SignalRenderQueue+order };
        }

        static void Initialize()
        {
            tint = new MaterialPropertyBlock();
            blooms = new DrawBatch();
            // Reserve white for the filament. A saturated shoulder carries the color
            // on bright ground where an additive halo alone would wash out.
            column = Profile("SD_LaserYellowCore",256,2,1,false,(x,z) => {
                float d = Mathf.Abs(x);
                float white = 1f-Mathf.SmoothStep(0,1,Mathf.InverseLerp(.075f,.265f,d));
                return new Color(1f,.945f+.055f*white-.11f*d*d,.022f+.97f*white,
                    Mathf.Clamp01(1.23f*Bell(d/.475f)+.14f*Bell(d/.64f)));
            });
            glow = Profile("SD_LaserYellowAir",256,2,0,true,(x,z) =>
                new Color(.63f*Bell(x*3.5f)+.24f*Bell(x*2.3f),.59f*Bell(x*3.55f)+.212f*Bell(x*2.34f),
                    .023f*Bell(x*5f),1));
            bloom = Profile("SD_LaserBloom",96,96,2,true,(x,z) => {
                float m = Mathf.Exp(-6.25f*(x*x+z*z));
                return new Color(m,m,m,1);
            });
            ripple = Profile("SD_LaserRipple",128,128,2,true,(x,z) => {
                float m=Bell((Mathf.Sqrt(x*x+z*z)-.82f)*32f);
                return new Color(m,m,m,1);
            });
        }

        static void Plane(Material mat, Vector3 p, Quaternion rotation, float width, float length, Color color)
        {
            var matrix = Matrix4x4.TRS(p, rotation, new Vector3(width, 1, length));
            // Only the additive bloom shader accepts an instanced per-plane tint.
            if (ReferenceEquals(mat, bloom))
            {
                blooms.DrawMesh(MeshPool.plane10, matrix, mat, 0, color, true);
                return;
            }
            tint.Clear();
            tint.SetColor("_Color",color);
            Graphics.DrawMesh(MeshPool.plane10, matrix, mat, 0, null, 0, tint);
        }
        static void Pool(Vector3 p,float w,float h,float power,float g,float b) =>
            Plane(bloom,p,Quaternion.identity,w,h,new Color(power,power*g,power*b,1));
        static float Noise(int seed)
        {
            uint n = (uint)seed * 747796405u + 2891336453u;
            uint h = ((n >> (int)((n>>28)+4))^n)*277803737u;
            return ((h>>22)^h)/(float)uint.MaxValue;
        }

        internal static void SentryBeam(Building_SDSentry gun, Vector3 contact, float heat, int age, bool firing)
        {
            if (column == null) Initialize();
            Vector3 lip = SentryPresentation.MuzzleFor(gun, 0).WithY(Effects.SignalDrawAltitude);
            contact.y = lip.y;
            Vector3 direction = Vector3.forward.RotatedBy(gun.AimAngle);
            var rot = Quaternion.AngleAxis(gun.AimAngle, Vector3.up);
            int tick = SDService.Tick;
            float beat = .5f + .5f * Mathf.Sin(.23f * tick);
            try
            {
                if (heat > .08f)
                {
                    // The two vent bones project to (239.4,152.2) and (272.7,152.2)
                    // on the 512 px top-down scan. The muzzle is at (256,82).
                    float energy = heat * heat * (heat < .8f ? .86f : 1.2f + 1.75f * beat);
                    Vector3 panel = lip - direction * .262f;
                    Vector3 side = new Vector3(direction.z, 0, -direction.x) * .062f;
                    Color hot = new Color(energy, .13f * energy, .015f * energy);
                    Plane(bloom, panel + side, rot, .142f, .25f, hot);
                    Plane(bloom, panel - side, rot, .142f, .25f, hot);
                    if (heat >= .8f) Pool(panel, 2.1f, 1.9f, .16f + .36f * beat, .065f, .007f);
                }
                if (!firing) return;
                // An emitted pulse keeps its actual start while the head traverses.
                lip = gun.lastEmissionSource.WithY(Effects.SignalDrawAltitude);
                Vector3 span = contact - lip;
                float length = span.MagnitudeHorizontal();
                if (length > .025f)
                {
                    Quaternion aim = Quaternion.AngleAxis(span.AngleFlat(), Vector3.up);
                    Vector3 mid = (lip + contact) * .5f;
                    float width = 1f + .15f * beat;
                    Plane(glow, mid, aim, .78f * width, length, new Color(.86f, .81f, .46f, 1f));
                    Plane(column, mid, aim, .174f * width, length, Color.white);
                }
                Pool(lip, .6f, .6f, 1.53f, .78f, .11f);
                Pool(contact, 1.51f, 1.36f, .96f + .35f * beat, .59f, .025f);
                Pool(contact, .45f, .42f, 2.4f, .96f, .62f);
                for (int i = 0; i < 4; ++i)
                {
                    int elapsed = age + i * 6;
                    int key = (tick - elapsed) * 71 + gun.thingIDNumber;
                    float t = elapsed / 24f;
                    var pos = contact + new Vector3((Noise(key) - .5f) * t * 1.83f, 0, t * (Noise(key + 1) * 2.1f - t));
                    Pool(pos, .145f, .21f, 2f * (1f - t), .69f, .08f);
                }
            }
            finally { blooms.Flush(); }
        }

        static void Column(Vector3 hit, Vector3 source, Vector3 delta, float length, int age,
            float power, float flash, float beat)
        {
            var dir = delta / length;
            var normal = new Vector3(dir.z,0,-dir.x);
            var angle = Quaternion.AngleAxis(delta.AngleFlat(),Vector3.up);
            float width = (.965f + .052f*beat + .22f*flash) * Mathf.Sqrt(power);
            var mid = (source+hit)*.5f;
            Plane(glow,mid,angle,5.35f*width,length,new Color(power,power,power,1));
            Plane(column,mid,angle,1.68f*width,length,new Color(1,1,1,power));

            // Short hot filaments travel down the column. Cycle in world units and
            // fade out at each endpoint so a visible hull never has a beam behind it.
            for (int i=0; i<10; i++)
            {
                float span=Mathf.Min(length,30);
                float along=Mathf.Repeat(Noise(i+27)*span-age*(.14f+Noise(i+40)*.12f),span);
                float extent=Mathf.Min(1.8f+Noise(i+14)*4f,2f*Mathf.Min(along,span-along));
                if (extent<.05f) continue;
                float side=(i%2==0?1:-1)*(.24f+.11f*Noise(i+47)+.035f*Mathf.Sin(i+age*.19f))*width;
                var p=hit+dir*along+normal*side;
                float energy=power*Mathf.Min(1,extent*.38f);
                Plane(bloom,p,angle,.125f,extent,new Color(energy,.96f*energy,.29f*energy,1));
                Plane(bloom,p,angle,3.1f,extent,new Color(.16f*energy,.146f*energy,.005f*energy,1));
            }
        }

        void Contact(Vector3 hit, int tick, int age, float power, float flash, float beat)
        {
            // All of the light is in map space. The only bright white patch is at
            // actual contact, with a thin lateral flare and a short initial ripple.
            float pulse=(.85f+.22f*beat+.42f*flash)*power;
            Pool(hit,10f,8f,.52f*pulse,.805f,.056f);
            Pool(hit,4.4f,3.75f,1.12f*pulse,.965f,.135f);
            Pool(hit,1.96f,1.74f,1.4f*pulse,.94f,.95f);
            Pool(hit,10f+4f*flash,.116f,.82f*pulse,.94f,.32f);
            if (!GroundEffects.Enabled) return;
            if (age<21)
            {
                float r = age/21f, diam = .75f+8f*(1-(1-r)*(1-r));
                Plane(ripple,onset,Quaternion.identity,diam,diam*.67f,new Color(.53f,.46f,.07f,0)*(1-r)+new Color(0,0,0,1));
            }
            for (int a = 0; a < samples; a++)
            {
                Vector3 point = trail[(tick - a) % DebrisTicks];
                int born=age-a;
                float fade = 1 - a / (float)DebrisTicks;
                if (born%5==0) Pool(point,2.6f,1.8f,.23f*fade*power,.26f,.018f);
                if (born%2==0 || born<5) Sparks(point,born,a,power);
            }
        }
        static void Sparks(Vector3 p,int born,int age,float power)
        {
            // Constant horizontal velocity, falling under projected gravity.
            // Independent deterministic samples leave the simulation RNG untouched.
            for (int i=0; i<(born<5?6:2); i++)
            {
                int seed=born*111+i*13+1173;
                float life=13+Noise(seed)*22;
                if (age>=life) continue;
                float t=age/60f, f=1f-age/life;
                float vx=(i%2==0?1:-1)*(2.2f+Noise(seed+1)*8.9f);
                float vz=Noise(seed+2)*13f-3f;
                Vector3 centre=p+new Vector3(t*vx,0,t*(vz-13*t));
                Vector3 velocity=new Vector3(vx,0,vz-26*t);
                float extent=.052f+velocity.MagnitudeHorizontal()*(.011f+.052f*f);
                var rot=Quaternion.AngleAxis(velocity.AngleFlat(),Vector3.up);
                float e=f*power;
                Plane(bloom,centre,rot,.11f,extent*1.8f,new Color(1.9f*e,e*(.47f+.93f*f),e*.56f*f,1));
                Pool(centre,.46f,.46f,.41f*e,.33f,.035f);
            }
        }
    }
}
