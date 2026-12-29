using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // The projectile and its native explosion own all hits. Every particle here
    // is a function of a saved seed and age, with no use of the simulation RNG.
    internal static partial class EagleBlastRenderer
    {
        static Material smoke, ash, flame, fire, shock, glow, grit, slab;
        static MaterialPropertyBlock tint;
        static DrawBatch light;
        const float Tau = Mathf.PI*2;
        static float Sat(float x) => Mathf.Clamp01(x);
        static float Ease(float x) { x=Sat(x); return x*x*(3-2*x); }
        static float Bell(float x) => Mathf.Exp(-x*x);
        static float Growth(float x) => 1f-Mathf.Exp(-Mathf.Max(0,x));
        static float Unit(int key)
        {
            uint v=unchecked((uint)key*0x9e3779b9u);
            v^=v>>16; v*=0x7feb352du; v^=v>>15; v*=0x846ca68bu;
            return ((v^(v>>16))&65535)/65535f;
        }

        static float Noise(float u,float v)
        {
            int x=Mathf.FloorToInt(u), z=Mathf.FloorToInt(v), i=unchecked(x+23801*z);
            float a=Ease(u-x), b=Ease(v-z);
            return Mathf.Lerp(Mathf.Lerp(Unit(i),Unit(i+1),a),Mathf.Lerp(Unit(i+23801),Unit(i+23802),a),b);
        }

        // A fixed set of small, reusable masks. The displaced rim, folds and
        // illuminated undersides travel with each rolling parcel of smoke.
        static Color Billow(float x,float z,int type)
        {
            float u=x+type*7.4f+8, v=z+type*13.7f-3;
            float w=Noise(u*2.45f,v*2.45f)-.5f, q=Noise(u*2.74f+3,v*2.81f)-.5f;
            u+=q*.27f; v+=w*.25f;
            float n=Noise(u*5,v*5), f=Noise(u*13.5f,v*13.5f), k=Noise(u*30,v*30);
            float r=Mathf.Sqrt(x*x+z*z);
            float texture=w*.45f+q*.27f+.42f*(n-.5f)+.24f*(f-.5f)+.1f*(k-.5f);
            float density=1.03f-1.10f*r+texture;
            float edge=1f-Ease((r-.72f)/.27f);
            if (type<2)
            {
                float t=Sat(.72f+.38f*texture+.15f*z-.12f*r+.17f*(f-.5f));
                return new Color(t,t,t,edge*Ease(density*1.8f));
            }
            float h=Sat(density*.91f+.14f-.19f*z+.16f*(f-.5f));
            Color c=Color.Lerp(new Color(.21f,.066f,.035f),new Color(.995f,.265f,.025f),Ease((h-.05f)*2.1f));
            c=Color.Lerp(c,new Color(1,.81f,.23f),Ease((h-.38f)*2.66f));
            c=Color.Lerp(c,new Color(1,1,.89f),Ease((h-.70f)*3.7f));
            c.a=Ease(density*3.8f)*edge;
            return c;
        }

        static Material Mask(string name,int size,int queue,bool additive,System.Func<float,float,Color> profile)
        {
            var t=new Texture2D(size,size,TextureFormat.RGBA32,false) {
                name="SD500_"+name,filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp };
            var data=new Color32[size*size];
            for (int y=0; y<size; y++)
            for (int x=0; x<size; x++) data[y*size+x]=profile(2f*x/(size-1)-1,2f*y/(size-1)-1);
            t.SetPixels32(data);
            t.Apply(false,true);
            return new Material(additive ? ShaderDatabase.MoteGlow : ShaderDatabase.TransparentPostLight) {
                name=t.name, mainTexture=t, renderQueue=Effects.SignalRenderQueue+queue };
        }

        static void Prepare()
        {
            light=new DrawBatch();
            tint=new MaterialPropertyBlock();
            ash=Mask("Dust",88,0,false,(x,z)=>Billow(x,z,0));
            smoke=Mask("Smoke",112,1,false,(x,z)=>Billow(x,z,1));
            fire=Mask("Ember",112,2,false,(x,z)=>Billow(x,z,2));
            flame=Mask("Fire",112,3,false,(x,z)=>Billow(x,z,3));
            shock=Mask("Pressure",192,4,false,(x,z)=>{
                float r=Mathf.Sqrt(x*x+z*z);
                float d=r-.88f+.012f*(Noise(x*11,z*11)-.5f);
                float front=Bell(d*54f), trough=Bell((d+.049f)*24f);
                float v=.12f+.88f*front;
                return new Color(v,v,v,Sat(front+.45f*trough));
            });
            grit=Mask("Soil",32,5,false,(x,z)=>{
                float a=1-Ease((Mathf.Abs(x+.19f*z)+.48f*Mathf.Abs(z)-.62f)/.18f);
                return new Color(.9f,.8f,.68f,a*Sat((.96f-Mathf.Abs(z))*6f));
            });
            slab=Mask("Spall",24,6,false,(x,z)=>{
                float d=Mathf.Max(Mathf.Abs(x-.23f*z),Mathf.Abs(z+.12f*x))+.2f*Mathf.Abs(x);
                float v=.54f+.27f*z-.17f*x;
                return new Color(v,v,v,1-Ease((d-.56f)*9f));
            });
            glow=Mask("Light",64,7,true,(x,z)=>{
                float p=Mathf.Exp(-6.6f*(x*x+z*z));
                return new Color(p,p,p,1);
            });
        }

        static void Sheet(Material mat,Vector3 p,float size,float height,float angle,Color c,float opacity)
        {
            if (opacity<.008f || size<.01f || height<.01f) return;
            var pose=Matrix4x4.TRS(p,Quaternion.AngleAxis(angle,Vector3.up),new Vector3(size,1,height));
            if (ReferenceEquals(mat,glow))
            {
                light.DrawMesh(MeshPool.plane10,pose,mat,0,new Color(c.r*opacity,c.g*opacity,c.b*opacity,1),true);
                return;
            }
            c.a=Sat(opacity);
            tint.Clear();
            tint.SetColor("_Color",c);
            Graphics.DrawMesh(MeshPool.plane10,pose,mat,0,null,0,tint);
        }

        static Vector3 Dir(float a) => new Vector3(Mathf.Cos(a),0,Mathf.Sin(a));
        static readonly Color gold = new Color(1,.57f,.12f);
        static readonly Color warm = new Color(1,.82f,.44f);
        static readonly Color ember = new Color(1,.28f,.028f);

        internal static void DrawLanding(Map map, Vector3 point, Vector3 forward, int seed, bool water, bool hard, int age)
        {
            if (glow==null) Prepare();
            Vector3 p=point.WithY(Effects.SignalDrawAltitude+.001f);
            Color sky=SDMapLighting.AmbientTintFor(map);
            Color soil=water ? new Color(.70f,.90f,1) : hard ? new Color(.80f,.78f,.73f) : new Color(.84f,.655f,.445f);
            try { Landing(p,forward,seed,age,sky,soil,water,hard); }
            finally { light.Flush(); }
        }

        // Fixed socket and short cast shadow at the contact point. The foreground
        // chips overlap the cut end of the casing until the fuse finishes.
        internal static void Entry(Vector3 point,Vector3 aft,Map map,bool hard,float settle)
        {
            if (glow==null) Prepare();
            Vector3 p=point.WithY(Effects.SignalDrawAltitude+.003f);
            float scale=.68f+.32f*settle;
            Color dirt=(hard ? new Color(.56f,.54f,.50f) : new Color(.55f,.38f,.21f))*SDMapLighting.AmbientTintFor(map);
            Sheet(ash,p+aft*.39f-Vector3.forward*.15f,.58f,1.46f,aft.AngleFlat(),Color.black,.65f);
            Sheet(ash,p,1.48f*scale,1.06f*scale,0,Color.black,1.25f);
            Sheet(ash,p,.88f*scale,.54f*scale,0,Color.black,1.5f);
            for (int i=0;i<19;i++)
            {
                Vector3 d=Dir(Tau*i/19f);
                if (Vector3.Dot(d,aft)>.68f) continue;
                float size=(.11f+.19f*Unit(i+11))*scale;
                Vector3 at=p+new Vector3(d.x,0,d.z*.72f)*((.32f+.17f*Unit(i+32))*scale);
                Sheet(slab,at,size*1.18f,size,62f*i,dirt*(.48f+Unit(i+58)),1f);
            }
        }

        static void Landing(Vector3 p,Vector3 forward,int seed,float t,Color sky,Color soil,bool water,bool hard)
        {
            // A compressed hit, a low fan thrown along the approach and a
            // handful of material kicked back past the exposed tail fins.
            Color dust=soil*Color.Lerp(sky,Color.white,.23f);
            Color flash=water ? soil : warm;
            float start=Growth((t+1)*.22f), late=1-Ease((t-11)/32);
            float r=.35f+2.1f*Growth(t*.19f);
            Sheet(ash,p,2f,1.48f,0,Color.black,.90f*late);
            Sheet(shock,p,r*2.22f,r*1.75f,0,flash,.83f*Bell(t/8.5f));
            Sheet(glow,p,5f,3.5f,0,flash,.82f*Bell(t/2.9f));
            for(int i=0;i<13;i++)
            {
                int k=unchecked(seed+47*i);
                Vector3 d=Dir(i*Tau/13+.16f*Unit(k));
                float a=Unit(k+2), h=.46f+Unit(k+1)*.8f;
                Vector3 at=p+(d*(.57f+a*1.22f)+forward*.43f)*start+Vector3.forward*(.12f+t*.008f);
                float width=(.4f+start*.98f+t*.011f)*h;
                Sheet(ash,at,width*1.47f,width,70*Unit(k+3)-35,dust*(.86f+a*.37f),(.94f-.3f*a)*late);
            }
            for(int i=0;i<26;i++)
            {
                int k=unchecked(seed+i*91);
                float f=t/(12+Unit(k+1)*18f);
                if (f>=1) continue;
                Vector3 d=Dir(i*2.4f);
                Vector3 v=(d*(1.2f+Unit(k+2)*2.2f)+forward*.72f);
                float up=.65f+Unit(k+4)*1.84f;
                Vector3 at=p+v*f+Vector3.forward*(4*f*(1-f)*up);
                float length=.1f+.65f*Bell(t/5.5f);
                float angle=(v+Vector3.forward*(4-8*f)*up).AngleFlat();
                Sheet(hard ? slab : grit,at,.066f+.08f*Unit(k+3),length,angle,
                    water ? soil : dust*.41f,1-Ease((f-.65f)*3));
                if (!water && i%3==0) Sheet(glow,at,.115f,length*1.7f,angle,warm,(hard?2.8f:1.5f)*(1-f));
            }
        }

        // Impacts are just six ticks apart. Keep the leading flash short, the
        // dust low and the smoke translucent enough to see the next center.
        internal static void Airstrike(Map map,Vector3 point,Vector3 heading,int seed,bool water,bool hard,bool elevated,int age)
        {
            if (glow==null) Prepare();
            var p=point.WithY(Effects.SignalDrawAltitude+.001f);
            float t=age, pulse=Bell(t/3.7f), heat=Bell((t-4f)/13f);
            var lightColor=Color.Lerp(SDMapLighting.AmbientTintFor(map),Color.white,.12f+.86f*heat);
            var dust=(water ? new Color(.77f,.89f,1f) : hard ? new Color(.65f,.64f,.59f) : new Color(.79f,.62f,.45f))*lightColor;
            var soot=Color.Lerp((water && !elevated ? new Color(.57f,.64f,.68f) : new Color(.30f,.28f,.26f))*lightColor,
                new Color(.97f,.49f,.21f),heat*.65f);
            float spread=Growth((t+1)*.143f), rise=Growth(t*.044f);
            Vector3 drift=heading*(spread*.42f)+new Vector3(.010f*t,0,.005f*t);
            try
            {
                if (t<18)
                {
                    float front=1.65f+11.15f*spread;
                    Sheet(shock,p,front,front*.88f,0,warm,.57f*(1-Ease((t-2)/16)));
                    Sheet(glow,p,14.7f,11.5f,0,warm,.95f*pulse);
                    Sheet(glow,p,8.2f,.84f,0,Color.white,1.28f*pulse);
                }

                if (!elevated && t<55)
                {
                    for(int i=0;i<11;i++)
                    {
                        int k=unchecked(seed+211*i);
                        float a=Unit(k+1), b=Unit(k+2);
                        Vector3 d=Dir(i*Tau/11+.22f*(a-.5f));
                        float r=(3.55f+1.37f*a)*Growth(t*(.087f+.042f*b));
                        float size=(.7f+1.74f*spread+.015f*t)*(.81f+.38f*b);
                        Vector3 at=p+d*r+Vector3.forward*(.18f+t*.011f)+drift*.34f;
                        Sheet(ash,at,size*1.22f,size*.75f,90f+d.AngleFlat(),dust*(.79f+.41f*a),
                            .90f*(1-Ease((t-7)/(32+16*b))));
                    }
                }
                // Offset the top of each plume slightly along the flight path.
                for(int i=0;i<7;i++)
                {
                    int k=unchecked(seed+31*i+967);
                    float a=Unit(k), b=Unit(k+1), h=Unit(k+2), dt=t-1-6*b;
                    if (dt<0) continue;
                    float size=(1.83f+1.61f*a)*(.47f+spread*.7f)+dt*.014f;
                    var at=p+drift+new Vector3((b-.5f)*(2.16f+2*rise),0,(1.7f+3.36f*h)*rise+.015f*t);
                    Sheet(smoke,at,size*1.09f,size*(1.06f+.29f*h),a*90f+dt*(b-.5f),
                        soot*(.82f+.44f*h),.83f*(1-Ease((dt-21)/(66+32*a))));
                }
                if (t<39)
                {
                    for(int i=0;i<5;i++)
                    {
                        int k=unchecked(seed+157*i+32);
                        float a=Unit(k), h=Unit(k+1), dt=t-3.2f*a;
                        if (dt<0) continue;
                        float life=1-Ease((dt-5)/(16+13*h));
                        float size=(2.25f+1.75f*a)*Growth((dt+2f)*.22f);
                        Vector3 at=p+drift*.58f+new Vector3(Dir(i*2.4f).x*1.76f*spread,0,(.54f+3.78f*h)*rise);
                        Sheet(i%2==0 ? flame : fire,at,size,size*(1+.45f*h),a*74f-37f+dt*(a-.5f),
                            Color.Lerp(ember,Color.white,Sat(life*1.36f)),life);
                    }
                    var heart=p+Vector3.forward*(1.82f*rise);
                    Sheet(flame,heart,5.4f*spread,6.25f*spread,seed%45,Color.white,1-Ease((t-3)/17));
                    Sheet(glow,heart,9f,8.2f,0,gold,.79f*heat);
                    Sheet(glow,heart,5.72f,5.1f,0,warm,2.32f*Bell((t-2f)/5.4f));
                }
                if(t<43)
                {
                    for(int i=0;i<16;i++)
                    {
                        int k=unchecked(seed+193*i+77);
                        float a=Unit(k), f=t/(15+28*a);
                        if(f>=1) continue;
                        Vector3 range=Dir(i*2.4f)*((1.65f+4.27f*Unit(k+1)));
                        float arc=4f*(1.15f+3.87f*Unit(k+2));
                        var at=p+range*(f*(2-f))+Vector3.forward*(arc*f*(1-f));
                        var speed=range*(2-2*f)+Vector3.forward*(arc*(1-2*f));
                        float opacity=1-Ease((f-.55f)/.45f);
                        if(i%3==0 && !elevated)
                            Sheet(slab,at,.13f+.12f*a,.17f+.12f*a,37*i+9*t,water?dust:dust*.45f,opacity);
                        else
                            Sheet(glow,at,.09f+.046f*a,.16f+.083f*speed.MagnitudeHorizontal()*(1-f),
                                speed.AngleFlat(),Color.Lerp(ember,warm,1-f),2.9f*opacity);
                    }
                }
            }
            finally { light.Flush(); }
        }
    }
}
