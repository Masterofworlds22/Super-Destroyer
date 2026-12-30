using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    internal static partial class EagleBlastRenderer
    {
        static Material chip;
        static Color Pit(float x,float z)
        {
            float r=Mathf.Sqrt(x*x+z*z)+.31f*(Noise(6*x,6*z)-.5f)+.2f*(Noise(17*x,17*z)-.5f);
            float edge=Bell((r-.43f)*9);
            float v=.053f+edge*(.22f-.21f*z)+.09f*Noise(21*x,19*z);
            return new Color(v*1.11f,v,v*.81f,(1-Ease((r-.35f)*1.6f))*(.68f+.32f*Noise(15*x,17*z)));
        }

        internal static void Strafe(Map map,List<MapComponent_SDStrafe.Strike> strikes,int now)
        {
            var view=Find.CameraDriver.CurrentViewRect.ExpandedBy(5);
            Color sky=SDMapLighting.AmbientTintFor(map);
            bool lit=false;
            try
            {
                foreach (var s in strikes)
                {
                    int age=now-s.born;
                    if (age<0 || age>=s.Life || !view.Contains(s.cell) || s.cell.Fogged(map)) continue;
                    if (glow==null) Prepare();
                    int seed=s.Seed;
                    Vector3 p=s.cell.ToVector3Shifted();
                    if (age>=3 && s.pit)
                    {
                        if (chip==null)
                        {
                            chip=Mask("StrafeChip",44,0,false,Pit);
                            chip.shader=ShaderDatabase.Transparent;
                            chip.renderQueue=2889;
                        }
                        float width=s.gatling ? 1.16f+.54f*Unit(seed+37) : .64f+.34f*Unit(seed+37);
                        Sheet(chip,p.WithY(AltitudeLayer.Filth.AltitudeFor()),width*.85f,width,
                            s.direction.AngleFlat()+43f*(Unit(seed+26)-.5f),Color.white,
                            (s.hard ? .68f : .94f)*(1-Ease((age-720)/1080f)));
                    }
                    if (age>=48) continue;
                    lit=true;
                    p=(p+s.flashOffset).WithY(Effects.SignalDrawAltitude+.001f);
                    if (s.gatling) GatlingHit(p,s.direction,seed,age,s.wet,s.hard,s.elevated,sky);
                    else CannonHit(p,s.direction,seed,age,s.wet,s.hard,sky);
                }
            }
            finally { if (lit) light.Flush(); }
        }

        static void CannonHit(Vector3 p,Vector3 forward,int seed,float t,bool wet,bool hard,Color sky)
        {
            Vector3 side=new Vector3(forward.z,0,-forward.x);
            float size=.79f+.44f*Unit(seed), rise=Growth((t+1)*.15f);
            float pulse=Bell(t/2.05f);
            Color flash=wet ? new Color(.76f,.92f,1) : warm;
            Color soil=(wet ? new Color(.80f,.94f,1f) : hard ? new Color(.78f,.77f,.74f)
                : new Color(.82f,.62f,.40f))*Color.Lerp(sky,Color.white,.14f+.73f*pulse);
            // Only the leading few rounds remain luminous. A low, rolling wake
            // thins out behind them, so the next tracer and its target stay clear.
            if (t<7)
            {
                Sheet(glow,p,4.4f*size,3.5f*size,0,flash,1.22f*pulse);
                Sheet(glow,p,1.54f,1.54f,0,Color.white,2.6f*pulse);
                if (!wet) Sheet(flame,p+Vector3.forward*rise*.38f,1.24f*size,1.54f*size,
                    seed%90,Color.white,1-Ease(t/6));
            }
            if (wet && t<25)
            {
                float r=.7f+2.1f*rise;
                Sheet(shock,p,r,r*.72f,0,soil,.76f*(1-Ease(t/25f)));
            }
            float lift=rise*(wet ? 1.62f:1.17f)*size;
            float fade=1-Ease((t-6)/(wet ? 25f:41f));
            Vector3 kick=forward*(rise*(.42f+.48f*Unit(seed+1)))+Vector3.forward*lift;
            float radius=(.44f+rise*1.12f+t*.019f)*size;
            if (t<25) Sheet(ash,p+forward*.25f,radius*1.34f,radius*.78f,
                90f+forward.AngleFlat(),wet ? soil:Color.black,.72f*(1-Ease(t/25)));
            Sheet(ash,p+kick*.48f,radius*1.06f,radius*1.27f,kick.AngleFlat(),soil*.84f,.89f*fade);
            Sheet(smoke,p+kick+side*((Unit(seed+5)-.5f)*rise),radius*.83f,radius*1.19f,
                kick.AngleFlat()+seed%28,soil*1.25f,.76f*fade);
            if (t>=24) return;
            for (int i=0;i<6;i++)
            {
                int k=unchecked(seed+193*i);
                float a=Unit(k+4), f=(t+.5f)/(10+14*a);
                if (f>=1) continue;
                Vector3 range=forward*(2.9f*Unit(k+7)-.68f)+side*(3.4f*Unit(k+19)-1.7f);
                float height=(wet ? 2.65f:2.05f)*(.48f+.72f*Unit(k+2));
                Vector3 at=p+range*f+Vector3.forward*(4*height*f*(1-f));
                Vector3 speed=range+Vector3.forward*(4*height*(1-2*f));
                float angle=speed.AngleFlat(), opacity=1-Ease((f-.55f)/.45f);
                float length=.10f+.64f*Bell(t/5f);
                if (!wet && (i==0 || hard && i<4))
                    Sheet(glow,at,.11f+.085f*a,length*1.69f,angle,Color.Lerp(warm,ember,f),3.4f*opacity);
                else
                    Sheet(hard ? slab:grit,at,.08f+.084f*a,length,angle,wet ? soil*1.52f:soil*.43f,opacity);
            }
        }
    }
}
