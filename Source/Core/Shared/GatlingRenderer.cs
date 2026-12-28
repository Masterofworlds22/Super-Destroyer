using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    internal static partial class EagleBlastRenderer
    {
        // Only the forward end is visible past the underside of the hull.
        // Give the gas a bright core at ignition, then let it shear past the muzzle.
        internal static void GatlingMuzzle(Vector3 source,Vector3 aim,int seed,int age)
        {
            if (glow==null) Prepare();
            float length=3.6f+1.25f*Unit(seed+1);
            float angle=aim.AngleFlat();
            float lightFalloff=Bell(age/2.35f), gas=1-Ease(age/5f);
            var tip=source+aim*(length+.30f*age);
            try
            {
                // Anchor the hot exhaust under the hull while the flame travels forward.
                float reach=length+.30f*age;
                Sheet(glow,source+aim*(reach*.55f),1.10f,reach*1.66f,angle,gold,2.35f*gas);
                Sheet(glow,source+aim*(reach*.60f),.46f,reach*1.32f,angle,Color.white,2.1f*gas);
                Sheet(glow,tip,6.2f,9.2f,angle,ember,1.6f*lightFalloff);
                Sheet(flame,tip,1.3f+.53f*Unit(seed+41),3.2f+.42f*age,angle,Color.white,gas);
                Sheet(glow,tip,1.22f,4.7f,angle,warm,3.4f*lightFalloff);
                Sheet(glow,tip,5.3f,.34f,angle,Color.white,1.58f*Bell(age/1.25f));
                for (int i=0;i<3;i++)
                {
                    var dir=Quaternion.AngleAxis((Unit(seed+13*i)-.5f)*60,Vector3.up)*aim;
                    var at=source+dir*(length+.7f+Unit(seed+i*157)+.66f*age);
                    Sheet(glow,at,.14f,1.36f,dir.AngleFlat(),gold,1.8f*gas);
                }
            }
            finally { light.Flush(); }
        }

        // A short pressure front and hot, rolling puff on top of the common
        // autocannon dust/spray. All impacts share masks and one light batch.
        static void GatlingHit(Vector3 p,Vector3 forward,int seed,int age,bool wet,bool hard,bool elevated,Color sky)
        {
            float t=age;
            float scale=.87f+.26f*Unit(seed+103);
            float rise=Growth((t+1f)*.12f);
            if (!elevated)
            {
                CannonHit(p,forward,seed,t,wet,hard,sky);
                if (wet) return;
                if (age<14)
                {
                    float width=(.5f+3.2f*Growth((t+1f)*.25f))*scale;
                    Sheet(shock,p,width,width*.89f,seed%180,warm,.81f*(1-Ease(t/14f)));
                }
            }
            // Wall-height detonations stay above the surface, without throwing dirt.
            else p+=Vector3.forward*.84f;
            float drift=(Unit(seed+12)-.5f)*rise;
            Vector3 plume=p+new Vector3(drift,0,scale*(rise*1.62f+.012f*t));
            float w=(1.25f+1.8f*rise)*scale;
            Color smokeTint=Color.Lerp(sky*(hard ? .5f : .42f),gold,.54f*Bell(t/6f));
            Sheet(smoke,plume,w,1.24f*w,seed%180,smokeTint,.83f*(1-Ease((t-5)/42f)));
            if (age>=16) return;
            float heat=1-Ease(t/16f);
            Sheet(fire,p+Vector3.forward*rise*.76f,w*.88f,w,seed%360,Color.white,heat);
            Sheet(glow,p+Vector3.forward*.32f,6.8f*scale,5.2f*scale,0,ember,1.33f*Bell(t/3.8f));
            if (elevated)
                Sheet(glow,p,2.4f,2.4f,0,Color.white,2.5f*Bell(t/2.5f));
            for (int i=0;i<3;i++)
            {
                int k=unchecked(seed+397*i);
                Vector3 radial=Dir(Tau*(i+Unit(k+2))/3f);
                float f=(t+.5f)/(10f+6f*Unit(k+4));
                if (f>=1f) continue;
                var pos=p+radial*(f*(1.5f+1.55f*Unit(k+8)))+Vector3.forward*(3f*f*(1-f));
                var dir=radial+Vector3.forward*(1.3f-2.6f*f);
                Sheet(glow,pos,.11f,.84f-.6f*f,dir.AngleFlat(),Color.Lerp(warm,ember,f),2.6f*(1-f*f));
            }
        }
    }
}
