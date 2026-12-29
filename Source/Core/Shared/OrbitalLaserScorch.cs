using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed partial class MapComponent_SDLaser
    {
        const int Cells = 8, Scale = 24, Pixels = Scale*Scale, N = Cells*Scale, TimeHot = 147;

        // Only the nearest sweep distance and any residual heat are saved.
        // Texture detail is regenerated in world space. Repeated hits cost no
        // extra save space, even when several lasers converge on the same spot.
        sealed class Mark : IExposable
        {
            public IntVec3 cell;
            public TerrainDef surface;
            public Patch patch;
            public int born, rain, fadeStep;
            public int emberUntil;
            public byte[] mask, hot;
            byte[] painted;
            Color32[] cold;
            float[] heat;
            Vector2 stationary;
            bool repeatable;
            int probed;
            byte peak;
            public int Age(int now) => Math.Max(0,now-born)+rain;

            public void ExposeData()
            {
                Scribe_Values.Look(ref cell,"cell");
                Scribe_Values.Look(ref born,"tick");
                Scribe_Values.Look(ref rain,"rain");
                if (Scribe.mode != LoadSaveMode.Saving || emberUntil > SDService.Tick)
                    Scribe_Values.Look(ref emberUntil,"fleetEmberUntil");
                if (Scribe.mode == LoadSaveMode.Saving || Scribe.mode == LoadSaveMode.LoadingVars)
                {
                    LookMask(ref mask,"mask");
                    if (Scribe.mode == LoadSaveMode.Saving && SDService.Tick-born >= TimeHot) return;
                    LookMask(ref hot,"heat");
                    rain = Mathf.Clamp(rain,0,Lifetime);
                }
            }

            static void LookMask(ref byte[] values,string key)
            {
                string data = values == null ? null : Convert.ToBase64String(values);
                Scribe_Values.Look(ref data,key);
                if (Scribe.mode != LoadSaveMode.LoadingVars || data?.Length != Pixels*4/3) return;
                try { values = Convert.FromBase64String(data); }
                catch (FormatException) { values = null; }
                if (values?.Length != Pixels) values = null;
            }

            public bool Burn(Vector3 point, int now, float width, int until)
            {
                // A parked beam covers the same pixels every pulse. Once any
                // residual heat from a previous trajectory has cooled, the same
                // mask can be refreshed by advancing its time origin alone.
                if (until==0 && repeatable && stationary.x == point.x && stationary.y == point.z)
                {
                    if (hot != null || Age(now) > Lifetime/5) patch.dirty = true;
                    born = now;
                    rain = 0;
                    return true;
                }
                bool touched = false, canRepeat = false;
                float px = point.x-cell.x, pz = point.z-cell.z;
                float scale = 1f/(width*width);
                for (int z=0; z<Scale; z++)
                {
                    float dz = (z+.5f)/Scale-pz;
                    for (int x=0; x<Scale; x++)
                    {
                        float dx = (x+.5f)/Scale-px;
                        float d2 = (dx*dx+dz*dz)*scale;
                        if (d2 > 6.94f) continue;
                        if (!touched)
                        {
                            int elapsed = now-born;
                            if (elapsed >= TimeHot) hot = null;
                            else if (hot != null && elapsed > 0)
                                for (int j=0; j<Pixels; j++) hot[j] = (byte)Math.Max(0,hot[j]-elapsed);
                            // Two points can arrive during the same tick. In
                            // that case a full-strength pixel can belong only to
                            // the previous point, so do not cache the union.
                            canRepeat = elapsed > 0;
                            repeatable = until==0 && hot == null;
                            // Never reheat an unrelated old track in this cell.
                            if (emberUntil!=until) emberUntil=0;
                            stationary = new Vector2(point.x,point.z);
                            born = now;
                            rain = 0;
                            touched = true;
                            if (patch != null) patch.dirty = true;
                        }
                        int i = z*Scale+x;
                        byte level = (byte)(255-Mathf.RoundToInt(Mathf.Sqrt(d2)*96f));
                        if (level > mask[i])
                        {
                            mask[i] = level;
                            if (probed>0) { probed=0; peak=0; }
                        }
                        if (d2 < 1.45f*1.45f) (hot ??= new byte[Pixels])[i] = TimeHot;
                    }
                }
                if (until==0 && touched && canRepeat && !repeatable)
                {
                    repeatable = true;
                    for (int i=0; i<Pixels; i++)
                        if (hot[i] != 0 && hot[i] != TimeHot) { repeatable=false; break; }
                }
                return touched;
            }

            public bool Cleanable(int now, int life)
            {
                if (now-born < GroundEffects.Settled || Age(now) >= life) return false;
                // Match Paint's byte conversion and fade even for an offscreen mark.
                // Resume the scan only if the brightest known pixel has faded to zero.
                float opacity = Opacity(now,life);
                if (Mathf.RoundToInt(peak*opacity)>0) return true;
                while (probed < Pixels)
                {
                    int i=probed++;
                    if (mask[i]==0) continue;
                    byte a=painted!=null && painted[i]==mask[i] ? cold[i].a : ((Color32)Ink(i).cold).a;
                    if (a<=peak) continue;
                    peak=a;
                    if (Mathf.RoundToInt(peak*opacity)>0) return true;
                }
                return false;
            }

            float Opacity(int now, int life) => Mathf.Clamp01((life-Age(now))/(float)(life-life/5));

            Char Ink(int i)
            {
                Char sample = default;
                sample.Texture(cell.x*Scale+i%Scale,cell.z*Scale+i/Scale);
                sample.Deposit((255-mask[i])/96f);
                return sample;
            }

            public void Cool()
            {
                if (hot != null) repeatable = false;
                hot = null;
            }

            public void ForgetPixels() { painted = null; cold = null; heat = null; }

            public bool Paint(Color32[] data,int left,int bottom,int now)
            {
                painted ??= new byte[Pixels];
                cold ??= new Color32[Pixels];
                heat ??= new float[Pixels];
                int elapsed = now-born;
                int life = Lifetime;
                float opacity = Opacity(now,life);
                // Only the real, hit-tested mark glows, through the 500 kg blast.
                // Cold patches remain cached until the short fade begins.
                float ember=emberUntil>now ? Mathf.Clamp01((emberUntil-now)/480f) : 0f;
                bool warm = false;
                for (int z=0; z<Scale; z++)
                for (int x=0; x<Scale; x++)
                {
                    int i = z*Scale+x;
                    if (mask[i] == 0) continue;
                    if (painted[i] != mask[i])
                    {
                        Char sample = Ink(i);
                        painted[i] = mask[i];
                        cold[i] = sample.cold;
                        heat[i] = sample.heat;
                    }
                    Color32 color = cold[i];
                    float t = hot!=null && hot[i]>elapsed ? (hot[i]-elapsed)/(float)TimeHot : 0f;
                    if ((t>0f || ember>0f) && heat[i]>.025f)
                    {
                        warm |= t>0f;
                        float glow = heat[i]*Mathf.Max(t*t,ember*.81f);
                        Color lit = color;
                        lit.r += glow*1.07f;
                        lit.g += glow*(.16f+.27f*glow);
                        lit.b += glow*.038f;
                        color = lit;
                    }
                    color.a = (byte)Mathf.RoundToInt(color.a*opacity);
                    data[(bottom+z)*N+left+x] = color;
                }
                return warm;
            }
        }

        // All noise is anchored to the map, including at patch edges and self-crossings.
        static float Hash(int x,int z)
        {
            uint v=unchecked((uint)x*0x9e3779b9u^(uint)z*0x85ebca6bu);
            v^=v>>16; v*=0x7feb352du; v^=v>>15; v*=0x846ca68bu;
            return ((v^(v>>16))&65535)/65535f;
        }
        static float Ease(float v) { v=Mathf.Clamp01(v); return v*v*(3-2*v); }
        static float Noise(float x,float z)
        {
            int a=Mathf.FloorToInt(x),b=Mathf.FloorToInt(z);
            float u=Ease(x-a),v=Ease(z-b);
            return Mathf.Lerp(Mathf.Lerp(Hash(a,b),Hash(a+1,b),u),Mathf.Lerp(Hash(a,b+1),Hash(a+1,b+1),u),v);
        }
        static float Cracks(float x,float z)
        {
            float first=10,second=10;
            int a=Mathf.FloorToInt(x), b=Mathf.FloorToInt(z);
            for (int j=b-1;j<=b+1;j++)
            for (int i=a-1;i<=a+1;i++)
            {
                float dx=i+.12f+.76f*Hash(i,j)-x, dz=j+.12f+.76f*Hash(i+303,j)-z;
                float d=dx*dx+dz*dz;
                if (d<first) { second=first; first=d; } else if(d<second) second=d;
            }
            return 1-Ease((Mathf.Sqrt(second)-Mathf.Sqrt(first))/.115f);
        }

        struct Char
        {
            public float grain,tear,seam,chips;
            public Color cold;
            public float heat;

            public void Texture(int x,int z)
            {
                float u=x/(float)Scale,v=z/(float)Scale;
                float coarse=Noise(u*1.57f,v*1.57f), grainy=Noise(u*6.4f,v*6.4f);
                float dust=Hash(x,z);
                chips=Noise(u*12.4f,v*12.4f);
                grain=.34f*grainy+.23f*coarse+.24f*chips+.19f*dust;
                tear=(coarse-.5f)*.74f+(grainy-.5f)*.5f+(chips-.5f)*.32f+(dust-.5f)*.24f;
                seam=Cracks(u*2.05f+grainy*.31f,v*2.05f+coarse*.5f+chips*.12f);
            }

            public void Deposit(float distance)
            {
                float radius=distance+tear*(.28f+.42f*distance);
                float core=1-Ease((radius-.19f)/.49f);
                float bed=1-Ease((radius-.75f)/.83f);
                float ash=Ease((radius-.83f)/.41f)*(1-Ease((radius-1.32f)/.48f));
                float outer=1-Ease((radius-1.16f)/1.23f);
                float fleck=Ease((chips-.62f)/.31f)*ash;
                float v=Mathf.Max(.012f,.092f+.16f*(grain-.42f)-.067f*core+
                    ash*(.025f+.13f*grain)+fleck*.14f-.055f*seam);
                float opacity=Mathf.Clamp01(outer*(.69f+.16f*grain)+bed*.20f+core*.22f);
                cold=new Color(v*1.06f,v*.98f,v*.99f,opacity);
                heat=Mathf.Max(0,(seam*(.46f+grain)+Ease((chips-.74f)/.25f)*.7f)*
                    (.54f*bed+.68f*core)+.26f*core+.06f*bed);
            }
        }

        sealed class Patch : IDisposable
        {
            public readonly List<Mark> marks = new();
            public readonly int x0,z0;
            readonly Matrix4x4 matrix;
            Color32[] data;
            Texture2D tex;
            Material mat;
            public int lastView;
            int last, nextFade;
            public bool dirty;
            bool warm;

            public Patch(int x,int z)
            {
                x0=x; z0=z;
                matrix=Matrix4x4.TRS(new Vector3(x+Cells*.5f,AltitudeLayer.Filth.AltitudeFor(),z+Cells*.5f),
                    Quaternion.identity,new Vector3(Cells,1,Cells));
            }

            public void Clear(IntVec3 cell)
            {
                if (data == null) return;
                int left = (cell.x-x0)*Scale, bottom = (cell.z-z0)*Scale;
                for (int z=bottom; z<bottom+Scale; z++) Array.Clear(data,z*N+left,Scale);
                dirty = true;
            }

            public void Draw(int now)
            {
                lastView = now;
                if (tex == null)
                {
                    data = new Color32[N*N];
                    tex = new Texture2D(N,N,TextureFormat.RGBA32,false) { name="SD Laser Mark",
                        filterMode=FilterMode.Bilinear, wrapMode=TextureWrapMode.Clamp };
                    mat = new Material(ShaderDatabase.Transparent) { name="SD Laser Surface",
                        mainTexture=tex, color=Color.white, renderQueue=2890 };
                    dirty = true;
                }
                if (dirty || (warm && now-last >= 4) || (nextFade>0 && now>=nextFade))
                {
                    warm = false;
                    nextFade=0;
                    foreach (Mark m in marks)
                    {
                        warm |= m.Paint(data,(m.cell.x-x0)*Scale,(m.cell.z-z0)*Scale,now);
                        if (m.emberUntil<=now) continue;
                        int fade=Math.Max(now+30,m.emberUntil-480);
                        if (nextFade==0 || fade<nextFade) nextFade=fade;
                    }
                    tex.SetPixels32(data);
                    tex.Apply(false,false);
                    last = now;
                    dirty = false;
                }
                Graphics.DrawMesh(MeshPool.plane10,matrix,mat,0);
            }

            public void Dispose() => ReleaseView(false);

            public void ReleaseView(bool keepDetail)
            {
                if (!keepDetail)
                    foreach (Mark m in marks) m.ForgetPixels();
                if (data == null) return;
                data = null;
                if (mat != null) UnityEngine.Object.Destroy(mat);
                if (tex != null) UnityEngine.Object.Destroy(tex);
                mat = null;
                tex = null;
            }
        }
    }
}
