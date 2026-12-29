using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // A single ground impression at the explosion, clipped to the surface
    // present at that instant. Never paints terrain or spawns gameplay filth.
    internal sealed class EagleBlastMark : IExposable, IDisposable
    {
        // A distinct mask size preserves old marks and their saved surfaces.
        const int SmallSide = 7, PrecisionSide = 9, LegacySide = 11, HeavySide = 13, NewSide = 17;
        int Side = NewSide;
        int Cells => Side*Side;
        int Scale => Side==LegacySide ? 16 : 12;
        int Width => Side*Scale;
        float Radius => Side==SmallSide ? 3f : Side==PrecisionSide ? 4f : Side==LegacySide ? 4.8f : Side==HeavySide ? 5.5f : 7.5f;
        float x, z;
        int seed, born, lastWeather, lastView;
        int[] rain;
        TerrainDef[] surfaces;
        byte[] opacity;
        struct Coverage { public ushort scanned; public byte peak; }
        Coverage[] coverage;
        int left, bottom, count;
        bool dirty;
        Material mat;
        Texture2D texture;
        Color32[] pixels;
        byte[] density;

        public EagleBlastMark() { }

        public static EagleBlastMark Create(Map map, Vector3 contact, int seed, int tick)
            => Make(map,contact,seed,tick,NewSide);
        internal static EagleBlastMark CreateSmall(Map map, Vector3 contact, int seed, int tick)
            => Make(map,contact,seed,tick,SmallSide);

        internal static EagleBlastMark CreatePrecision(Map map, Vector3 contact, int seed, int tick)
            => Make(map,contact,seed,tick,PrecisionSide);

        internal static EagleBlastMark CreateHeavy(Map map, Vector3 contact, int seed, int tick)
            => Make(map,contact,seed,tick,HeavySide);

        static EagleBlastMark Make(Map map, Vector3 contact, int seed, int tick, int side)
        {
            if (map == null || !float.IsFinite(contact.x) || !float.IsFinite(contact.z)) return null;
            IntVec3 center = contact.ToIntVec3();
            if (!center.InBounds(map) || !Accepts(center.GetTerrain(map)) || center.GetRoof(map)?.isThickRoof == true)
                return null;
            var mark = new EagleBlastMark {
                x=contact.x, z=contact.z, seed=seed, born=tick, lastWeather=tick, Side=side, rain=new int[side*side]
            };
            return mark.Alive(map,tick) ? mark : null;
        }

        internal static bool Accepts(TerrainDef t) => t != null && !t.IsWater && !t.extinguishesFire &&
            t != TerrainDefOf.Space && t.burnDamage <= 0;

        public void ExposeData()
        {
            Scribe_Values.Look(ref x,"x");
            Scribe_Values.Look(ref z,"z");
            Scribe_Values.Look(ref seed,"seed");
            Scribe_Values.Look(ref born,"born");
            Scribe_Values.Look(ref lastWeather,"weather");
            if (Scribe.mode != LoadSaveMode.Saving && Scribe.mode != LoadSaveMode.LoadingVars) return;
            // Negative weathering denotes an excluded or resurfaced cell.
            // The deterministic pattern and all graphics resources stay out of the save.
            string data = null;
            if (Scribe.mode == LoadSaveMode.Saving && rain != null)
            {
                byte[] bytes = new byte[Cells*sizeof(int)];
                Buffer.BlockCopy(rain,0,bytes,0,bytes.Length);
                data = Convert.ToBase64String(bytes);
            }
            Scribe_Values.Look(ref data,"surface");
            if (Scribe.mode == LoadSaveMode.LoadingVars) LoadSurface(data);
        }

        void LoadSurface(string data)
        {
            static int EncodedSize(int n) => (n*n*sizeof(int)+2)/3*4;
            if (data==null) return;
            int side=data.Length==EncodedSize(NewSide) ? NewSide :
                data.Length==EncodedSize(HeavySide) ? HeavySide :
                data.Length==EncodedSize(LegacySide) ? LegacySide :
                data.Length==EncodedSize(PrecisionSide) ? PrecisionSide :
                data.Length==EncodedSize(SmallSide) ? SmallSide : 0;
            if (side==0) return;
            byte[] bytes;
            try { bytes = Convert.FromBase64String(data); }
            catch (FormatException) { return; }
            if (bytes.Length!=side*side*sizeof(int)) return;
            Side=side;
            rain = new int[Cells];
            Buffer.BlockCopy(bytes,0,rain,0,bytes.Length);
        }

        public bool Alive(Map map, int now)
        {
            int lifetime = GroundEffects.CraterLifetime;
            if (map == null || rain == null || born < 0 || now < born || now-born >= lifetime) return false;
            if (surfaces == null)
            {
                if (!float.IsFinite(x) || !float.IsFinite(z) || x<0 || x>=map.Size.x || z<0 || z>=map.Size.z)
                    return false;
                left = Mathf.FloorToInt(x)-Side/2;
                bottom = Mathf.FloorToInt(z)-Side/2;
                surfaces = new TerrainDef[Cells];
                opacity = new byte[Cells];
                for (int i=0; i<Cells; i++)
                {
                    var c = Cell(i);
                    float dx = c.x+.5f-x, dz = c.z+.5f-z;
                    if (rain[i]<0 || rain[i]>=lifetime || dx*dx+dz*dz > (Radius+.8f)*(Radius+.8f) ||
                        !c.InBounds(map) || !Accepts(c.GetTerrain(map)) || c.GetRoof(map)?.isThickRoof == true)
                    { rain[i]=-1; continue; }
                    count++;
                }
            }
            else if (now==lastWeather || (now%250!=0 && now-lastWeather<250)) return count>0;
            int extra = Mathf.RoundToInt(Mathf.Clamp(now-lastWeather,0,250)*Mathf.Clamp01(map.weatherManager?.RainRate ?? 0));
            lastWeather = now;
            for (int i=0; i<Cells; i++)
            {
                if (rain[i]<0) continue;
                IntVec3 c = Cell(i);
                if (extra>0 && !c.Roofed(map)) rain[i]+=extra;
                UpdateCell(map,c,i,now,lifetime);
            }
            if (texture != null && now-lastView>600) ReleaseView();
            return count>0;
        }

        IntVec3 Cell(int i) => new IntVec3(left+i%Side,0,bottom+i/Side);

        // A nonnegative rain entry can still be transparent padding. Check until
        // the first surviving pixel after a cleaning job, without allocating a view.
        internal bool Empty
        {
            get
            {
                if (count == 0) return true;
                for (int i=0; i<Cells; ++i)
                    if (rain[i]>=0 && HasInk(i)) return false;
                return true;
            }
        }

        // Only resume sampling if all previous pixels have faded below Draw's
        // integer cutoff. Offscreen marks do not need a full texture for cleaning.
        bool HasInk(int i)
        {
            int alpha=opacity[i];
            if (alpha==0) return false;
            coverage ??= new Coverage[Cells];
            ref Coverage c=ref coverage[i];
            if (c.peak*alpha>=255) return true;
            int s=Scale, x0=i%Side*s, z0=i/Side*s;
            while (c.scanned<s*s)
            {
                int j=c.scanned++, u=x0+j%s, v=z0+j/s;
                byte a=density==null ? Soot(u,v).a : density[v*Width+u];
                if (a<=c.peak) continue;
                c.peak=a;
                if (a*alpha>=255) return true;
            }
            return false;
        }

        bool Cleanable(int i, int age, int life)
            => rain[i]>=0 && age+rain[i]<life && HasInk(i);

        internal void Collect(Map map, HashSet<IntVec3> cells, int now, int life)
        {
            if (opacity == null || now-born < GroundEffects.Settled || now-born >= life) return;
            for (int i=0; i<Cells; i++)
            {
                if (rain[i] < 0) continue;
                var c=Cell(i);
                if (map.areaManager.Home[c] && Cleanable(i, now-born, life)) cells.Add(c);
            }
        }

        internal bool MarkAt(IntVec3 cell, int now, int life, bool clear)
        {
            int u=cell.x-left, v=cell.z-bottom;
            if (opacity == null || (uint)u >= Side || (uint)v >= Side || now-born < GroundEffects.Settled) return false;
            int i=v*Side+u;
            if (!Cleanable(i, now-born, life)) return false;
            if (clear)
            {
                // The existing excluded-cell sentinel also survives save/load.
                rain[i]=-1;
                opacity[i]=0;
                count--;
                dirty=true;
            }
            return true;
        }

        public void TerrainChanged(Map map, IntVec3 cell)
        {
            int u=cell.x-left, v=cell.z-bottom;
            if (surfaces==null || (uint)u>=Side || (uint)v>=Side || rain[v*Side+u]<0) return;
            UpdateCell(map,cell,v*Side+u,SDService.Tick,GroundEffects.CraterLifetime);
        }

        void UpdateCell(Map map, IntVec3 cell, int i, int now, int lifetime)
        {
            TerrainDef t = map.terrainGrid.TerrainAtIgnoreTemp(map.cellIndices.CellToIndex(cell));
            int age = now-born+rain[i];
            // A destroyed floor can expose charred soil. Laying the same floor
            // back down must then remove the char, even within a single tick.
            bool covered = surfaces[i]!=null && surfaces[i]!=t && t!=null && t.IsFloor;
            surfaces[i] = t;
            if (age>=lifetime || covered || !Accepts(t) || cell.GetRoof(map)?.isThickRoof==true)
            {
                rain[i]=-1;
                count--;
                age=lifetime;
            }
            byte a=(byte)Mathf.RoundToInt(255f*Mathf.Clamp01((lifetime-age)/(float)(lifetime-lifetime/5)));
            if (a!=opacity[i]) { dirty=true; opacity[i]=a; }
        }

        // Seeded noise uses no simulation random numbers. The broad dirt lip
        // breaks into narrow streaks in the direction of the pressure wave.
        static float Hash(int a,int b)
        {
            uint n=unchecked((uint)a*0x9e3779b9u^(uint)b*0x85ebca6bu);
            n^=n>>16; n*=0x7feb352du; n^=n>>15; n*=0x846ca68bu;
            return ((n^(n>>16))&65535)/65535f;
        }

        static float Noise(float a,float b)
        {
            int u=Mathf.FloorToInt(a), v=Mathf.FloorToInt(b);
            float p=a-u, q=b-v;
            return Mathf.Lerp(Mathf.Lerp(Hash(u,v),Hash(u+1,v),p),Mathf.Lerp(Hash(u,v+1),Hash(u+1,v+1),p),q);
        }

        Color32 Soot(int u,int v)
        {
            float dx=left+(u+.5f)/Scale-x, dz=bottom+(v+.5f)/Scale-z;
            float d2=dx*dx+dz*dz;
            if (d2>Radius*Radius) return default;
            float r=Mathf.Sqrt(d2);
            float a=(seed&1023)*.73f, b=((seed>>10)&1023)*.93f;
            float rock=Noise(a+dx*1.4f,b+dz*1.4f), ash=Noise(b+dx*5.8f,a+dz*5.8f);
            float dust=Hash(seed+u,v);
            float inv=1f/Mathf.Max(.4f,r);
            float ray=Noise(a+dx*inv*12f,b+dz*inv*12f);
            float fine=Noise(b+dx*inv*36f,a+dz*inv*36f);
            // Keep grit at ground scale while widening the bowl and the ejecta fan.
            float distance=Side==LegacySide ? r : r*(4.8f/Radius);
            float broken=distance+.92f*(rock-.5f)+.53f*(ash-.5f)+.45f*(dust-.5f);
            float pit=1f-Mathf.SmoothStep(0,1,(broken-.65f)/1.27f);
            float lip=Mathf.Max(0,1f-Mathf.Abs(broken-1.95f)/.64f);
            float fringe=Mathf.Clamp01((ray*.67f+fine*.33f-.36f)*2.2f);
            float fan=Mathf.Clamp01((3.15f+1.75f*fringe-broken)/1.38f);
            float grit=.4f*ash+.35f*dust+.25f*rock;
            float value=.033f+.069f*grit+lip*(.047f+.16f*ash)-.025f*pit+.056f*(fine-.5f);
            float alpha=pit*.48f+lip*.24f+fan*(.28f+.68f*fringe)+.30f*(grit-.5f);
            if (Side!=LegacySide)
            {
                // An eroded edge catches the light on the near wall of the hollow.
                float edge=distance+.38f*(rock-.5f)+.24f*(ash-.5f)+.22f*(ray-.5f);
                float wall=Mathf.Clamp01(1f-Mathf.Abs(edge-1.84f)*2.65f);
                float hollow=1f-Mathf.SmoothStep(0f,1f,(edge-1.12f)/.92f);
                float slope=Mathf.Clamp01(.48f-.40f*dz*inv+.17f*dx*inv);
                value+=wall*(.045f+.24f*slope)*(.56f+.72f*grit)-hollow*.017f;
                alpha=Mathf.Max(alpha,.76f*hollow+.45f*wall+.14f*(dust-.5f));
            }
            alpha=Mathf.Clamp01(alpha)*Mathf.Clamp01((4.8f-distance)*1.55f);
            return new Color(value*1.1f,value,value*.88f,alpha);
        }

        void Build()
        {
            pixels=new Color32[Width*Width];
            density=new byte[pixels.Length];
            for (int i=0; i<pixels.Length; i++)
            {
                int u=i%Width, v=i/Width;
                if (rain[v/Scale*Side+u/Scale]<0) continue;
                pixels[i]=Soot(u,v);
                density[i]=pixels[i].a;
            }
            string label=Side==HeavySide ? "SD 380" : Side==PrecisionSide ? "SD Precision" : Side==SmallSide ? "SD Airstrike" : "SD Eagle 500";
            texture=new Texture2D(Width,Width,TextureFormat.RGBA32,false) {
                name=label+" soil", filterMode=FilterMode.Bilinear, wrapMode=TextureWrapMode.Clamp
            };
            mat=new Material(ShaderDatabase.Transparent) {
                name=label+" soot", mainTexture=texture, color=Color.white, renderQueue=2889
            };
            dirty=true;
        }

        public void Draw(Map map, int now)
        {
            if (map!=Find.CurrentMap || now-born<4 || now-born>=GroundEffects.CraterLifetime || count==0 ||
                rain==null || Find.CameraDriver==null) return;
            CellRect view=Find.CameraDriver.CurrentViewRect;
            if (left>view.maxX || left+Side<=view.minX || bottom>view.maxZ || bottom+Side<=view.minZ) return;
            lastView=now;
            if (texture==null) Build();
            if (dirty)
            {
                for (int i=0; i<pixels.Length; i++)
                    pixels[i].a=(byte)(density[i]*opacity[i/Width/Scale*Side+i%Width/Scale]/255);
                texture.SetPixels32(pixels);
                texture.Apply(false,false);
                dirty=false;
            }
            var center=new Vector3(left+Side*.5f,AltitudeLayer.Filth.AltitudeFor(),bottom+Side*.5f);
            Graphics.DrawMesh(MeshPool.plane10,Matrix4x4.TRS(center,Quaternion.identity,new Vector3(Side,1,Side)),mat,0);
        }

        void ReleaseView()
        {
            if (mat!=null) UnityEngine.Object.Destroy(mat);
            if (texture!=null) UnityEngine.Object.Destroy(texture);
            mat=null; texture=null; pixels=null; density=null;
        }

        public void Dispose()
        {
            ReleaseView();
            rain=null; surfaces=null; opacity=null; coverage=null;
        }
    }
}
