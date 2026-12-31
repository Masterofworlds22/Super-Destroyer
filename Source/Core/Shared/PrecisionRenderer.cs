using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    internal static partial class EagleBlastRenderer
    {
        // The firing point is an underside socket. Keep the flash behind the
        // hull and let the discharge emerge along the line to the target.
        internal static void PrecisionMuzzle(CallRecord call, Map map, int age)
        {
            if (age<0 || age>=16 || map!=Find.CurrentMap || Find.CameraDriver==null) return;
            ContractRecord ship=SDService.Registry?.GetContract(call.contractId);
            if (ship?.map!=map || !Effects.ShipVisible(ship)) return;
            Vector3 source=ShipPresentation.FiringPoint(ship,map).WithY(Effects.SignalDrawAltitude);
            if (!Find.CameraDriver.CurrentViewRect.ExpandedBy(14).Contains(source.ToIntVec3())) return;
            Vector3 aim=(call.beacon.ToVector3Shifted()-source).Yto0().normalized;
            if (aim.sqrMagnitude<.5f) aim=Vector3.back;
            CannonFlash(source,aim,call.seed,age,1f);
        }

        internal static void BarrageMuzzles(CallRecord call, Map map)
        {
            if (call?.barrage == null || call.map != map || map != Find.CurrentMap) return;
            int now = SDService.Tick;
            int lifetime = OrbitalBarrageProfiles.LightBattery(call.kind) ? 8 : 16;
            foreach (OrbitalBarrageShot shot in call.barrage.shots)
            {
                int age = now - shot.launchTick;
                if (shot.launchTick >= 0 && age >= 0 && age < lifetime)
                    BarrageMuzzle(call, map, shot, age);
            }
        }

        internal static void BarrageMuzzle(CallRecord call, Map map, OrbitalBarrageShot shot, int age)
        {
            if (shot.projectileId<=0 || shot.result=="native_launch_failed" ||
                map!=Find.CurrentMap || Find.CameraDriver==null) return;
            ContractRecord ship=SDService.Registry?.GetContract(call.contractId);
            if (ship?.map!=map || !Effects.ShipVisible(ship) ||
                !Find.CameraDriver.CurrentViewRect.ExpandedBy(12).Contains(shot.source.ToIntVec3())) return;
            var aim=(shot.destination-shot.source).Yto0().normalized;
            if (aim.sqrMagnitude<.5f) aim=Vector3.back;
            // The light gun fires in half the time. Anchor both to the actual launch.
            bool heavy=!OrbitalBarrageProfiles.LightBattery(call.kind);
            CannonFlash(shot.source.WithY(Effects.SignalDrawAltitude),aim,
                unchecked(call.seed+shot.index*937),heavy ? age : 2f*age,heavy ? 1.20f : .79f);
        }

        static void CannonFlash(Vector3 source, Vector3 aim, int seed, float t, float scale)
        {
            if (glow==null) Prepare();
            float kick=Growth((t+1)*.5f), fall=1-Ease(t/15f);
            var tip=source+aim*(2f+kick*4.2f);
            try
            {
                Sheet(glow,source,18*scale,15*scale,0,gold,1.64f*Bell(t/4.8f));
                Sheet(flame,tip,(2.1f+kick*1.4f)*scale,6.4f*scale,aim.AngleFlat(),Color.white,fall);
                Sheet(glow,tip,4.2f*scale,12*scale,aim.AngleFlat(),warm,2.1f*fall);
                Sheet(glow,tip,12*scale,.59f*scale,aim.AngleFlat(),Color.white,1.9f*Bell(t/3.2f));
                for (int i=0;i<7;i++)
                {
                    var dir=Quaternion.AngleAxis((Unit(seed+i)-.5f)*62,Vector3.up)*aim;
                    var at=source+dir*(kick*(5f+Unit(seed+41*i)*5)+.24f*t)*scale;
                    Sheet(glow,at,.24f*scale,2.1f*scale,dir.AngleFlat(),gold,1.7f*fall);
                }
            }
            finally { light.Flush(); }
        }

        // Keep the pressure front close to each shell's native blast radius.
        // The heavier column rises and disperses more slowly than OPS.
        internal static void Precision(Map map, Vector3 point, Vector3 direction, int seed, bool wet, bool hard, int age, bool heavy, bool elevated)
        {
            if (glow==null) Prepare();
            var p=point.WithY(Effects.SignalDrawAltitude+.001f);
            float t=heavy ? age*.86f : age;
            float radius=heavy ? 8f/7f : 1f, plume=heavy ? 1.36f : 1f;
            float flash=Bell(t/4.4f), heat=Bell((t-5)/15f);
            Color sky=Color.Lerp(SDMapLighting.AmbientTintFor(map),Color.white,.09f+.91f*heat);
            Color dirt=(wet ? new Color(.73f,.88f,.97f) : hard ? new Color(.74f,.71f,.66f)
                : new Color(.81f,.63f,.43f))*sky;
            Color soot=Color.Lerp((wet ? new Color(.59f,.68f,.72f) : new Color(.31f,.28f,.26f))*sky,
                new Color(.91f,.42f,.19f),heat*.63f);
            try
            {
                if (t<22)
                {
                    float front=(1.45f+14.6f*Growth(t*.20f))*radius;
                    Sheet(shock,p,front,front*.94f,seed%62,warm,.98f*(1-Ease((t-4)/17)));
                    Sheet(glow,p,24*plume,21*plume,0,warm,1.12f*flash);
                    Sheet(glow,p,19*plume,.91f*radius,0,Color.white,1.62f*flash);
                    Sheet(glow,p,9,12,0,Color.white,2.4f*flash);
                }

                // Radial ground-hugging dust. Separate the inner spokes from
                // the rim as the front expands, leaving a clear center.
                if (!elevated && t<72)
                for (int i=0;i<24;i++)
                {
                    int k=unchecked(seed+113*i);
                    float a=Unit(k), b=Unit(k+1), dt=t-3f*b;
                    if (dt<0) continue;
                    Vector3 d=Dir(Tau*(i+.58f*a)/24);
                    float spread=Growth(dt*(.069f+.032f*a));
                    float r=(4.6f+1.58f*b)*spread*radius;
                    float w=(.8f+1.7f*spread+.014f*dt)*(.83f+.43f*a)*radius;
                    float alpha=1-Ease((dt-9)/(35+22*b));
                    Vector3 pos=p+d*r+Vector3.forward*(.23f+.012f*dt);
                    Sheet(ash,pos,w*1.31f,w*.8f,90f+d.AngleFlat(),dirt*(.72f+.59f*b),.9f*alpha);
                    if (i%2==0)
                        Sheet(ash,pos-d*1.53f,w*.54f,w*1.69f,d.AngleFlat(),dirt*.74f,alpha*.68f);
                }

                // A narrow plume of earth shears into a few uneven fingers.
                // Heavy clods arc back down as the much lighter smoke rises.
                float climb=Growth(t*.052f);
                Vector3 drift=direction*(.48f*climb)+new Vector3(.009f*t,0,.004f*t);
                for (int i=0;i<12;i++)
                {
                    int k=unchecked(seed+173*i);
                    float a=Unit(k+51), b=Unit(k+2), h=Unit(k+3);
                    float dt=t-6*b;
                    if (dt<0) continue;
                    float rise=Growth(dt*.052f);
                    Vector3 axis=new Vector3((a-.5f)*4.6f,0,1.4f+4.7f*h)*plume;
                    float w=((1.77f+1.92f*b)*(.57f+rise*.63f)+.013f*dt)*plume;
                    Vector3 at=p+drift+axis*rise+Vector3.forward*(dt*.015f);
                    float opacity=1-Ease((dt-18f)/(72f+54f*a));
                    Sheet(smoke,at,w,w*(1.29f+.19f*h),axis.AngleFlat()+dt*(a-.5f)*.8f,
                        soot*(.69f+.72f*b),opacity*.89f);
                    if (!elevated && dt<32)
                    {
                        var jet=p+axis*(.56f*Growth(dt*.14f));
                        Sheet(ash,jet,(.59f+.98f*rise)*radius,axis.MagnitudeHorizontal()*1.3f*Growth(dt*.16f),
                            axis.AngleFlat(),dirt*(.40f+.4f*b),.94f*(1-Ease((dt-5)/26f)));
                    }
                }
                // Dense ejecta falls back through the widening, wind-drifted crown.
                // A wet impact throws pale spray instead of incandescent debris.
                if (heavy && t<98)
                for (int i=0;i<9;i++)
                {
                    int k=unchecked(seed+277*i);
                    float a=Unit(k+8), b=Unit(k+19), dt=t-4-9*b;
                    if (dt<0) continue;
                    var axis=Dir(Tau*(i+.62f*a)/9);
                    float rise=Growth(dt*.042f), expand=Growth(dt*.079f);
                    float height=wet ? 7*rise*(1-Ease(dt/51)) : (5.4f+2.3f*b)*rise+.024f*dt;
                    Vector3 pos=p+drift+Vector3.forward*height+axis*((1.6f+1.9f*a)*expand);
                    float w=1.9f+2.6f*rise+.86f*a;
                    float alpha=expand*(1-Ease((dt-16)/(wet ? 38 : 65)));
                    Sheet(smoke,pos,w,w*.89f,axis.AngleFlat()+dt*.6f,wet ? dirt : soot*.83f,.78f*alpha);
                    if (!wet && dt<28)
                        Sheet(fire,pos,w*.78f,w*.85f,axis.AngleFlat(),warm,.9f*alpha*Bell((dt-9)/10));
                }
                if (t<40)
                {
                    float spread=Growth((t+1)*.21f)*plume;
                    Vector3 center=p+Vector3.forward*(climb*1.69f);
                    for (int i=0;i<8;i++)
                    {
                        int k=unchecked(seed+61*i);
                        float a=Unit(k+41), b=Unit(k+19), dt=t-4.2f*b;
                        if (dt<0) continue;
                        Vector3 d=Dir(i*2.4f);
                        Vector3 at=center+d*spread*(1.25f+a*1.55f)+Vector3.forward*(climb*1.84f*b);
                        float w=(2.7f+1.8f*b)*Growth((dt+2)*.16f)*plume;
                        float alpha=1-Ease((dt-4)/(16+14*a));
                        Sheet(i%2==0 ? fire : flame,at,w,w*1.25f,d.AngleFlat(),Color.Lerp(ember,Color.white,Sat(alpha*1.38f)),alpha);
                    }
                    Sheet(flame,center,6.7f*spread,7.4f*spread,seed%41,Color.white,1-Ease((t-4)/20));
                    Sheet(glow,center,12*plume,10*plume,0,gold,.98f*heat);
                    Sheet(glow,center,6.1f,8.2f,0,warm,2.4f*Bell((t-4)/7.4f));
                }
                if (t<55)
                for (int i=0;i<46;i++)
                {
                    int k=unchecked(seed+37*i);
                    float a=Unit(k+3), f=(t-a*4)/(18+32*Unit(k+7));
                    if (f<0 || f>=1) continue;
                    Vector3 range=Dir(i*2.39996f)*(2.7f+4.6f*Unit(k+47))*radius;
                    float arc=4*(1.6f+4.6f*a)*plume;
                    Vector3 at=p+range*f*(2-f)+Vector3.forward*(arc*f*(1-f));
                    var velocity=range*(2-2*f)+Vector3.forward*(arc*(1-2*f));
                    float alpha=1-Ease((f-.59f)/.41f), angle=velocity.AngleFlat();
                    if (!elevated && (wet || i%3==0))
                        Sheet(hard ? slab : grit,at,.15f+.22f*a,.22f+.28f*a,angle+t*11f,wet ? dirt : dirt*.5f,alpha);
                    else
                        Sheet(glow,at,.11f+.09f*a,.27f+.116f*velocity.MagnitudeHorizontal()*(1-f),angle,
                            Color.Lerp(warm,ember,f),3.1f*alpha);
                }
            }
            finally { light.Flush(); }
        }
    }
}
