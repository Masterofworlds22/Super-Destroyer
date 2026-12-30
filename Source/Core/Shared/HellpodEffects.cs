using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Both combat modes and the personnel adapter use the same projected
    // capsule, its actual thruster registration and the saved impact clock.
    internal static partial class EagleBlastRenderer
    {
        static Material podWake, podGas, podJet, podJetLight, podLight, podBow, podShade, podPrint, podFront;
        internal static void PreparePod()
        {
            if (glow == null) Prepare();
            if (podWake != null) return;
            // The ship hides its launch socket. Keep the wake behind the
            // capsule, the bow and retrojets in front, and all below the ship.
            int hull = ShipPresentation.HullRenderQueue;
            // One continuous sheet follows the two shoulders into a soft
            // trailing cone. Local +Z is the nose, as on the bow mask.
            podWake = Mask("PodWake",192,0,false,(x,z) => {
                float t=(1-z)*.5f;
                float flank=Mathf.Abs(x);
                float width=.62f-.41f*Ease((t-.19f)/.89f);
                float edge=(flank-width)/(.085f+.115f*t);
                float heat=Bell(edge)*.83f+.32f*Bell(flank/.5f);
                float flow=1-Ease((t-.15f)/.85f);
                float density=(.59f+.41f*Bell(edge*.60f))*(1-Ease((edge+.10f)*.59f));
                Color c=Color.Lerp(new Color(.93f,.15f,.03f),gold,Sat(heat*flow*1.32f));
                c=Color.Lerp(c,new Color(1,.96f,.67f),Bell(edge*1.42f)*flow);
                c.a=Sat(density*flow*Ease(t*9f));
                return c;
            });
            podWake.renderQueue=hull-12;
            podGas = new Material(smoke) { renderQueue = hull-14 };
            podJet = Mask("RetroJet",128,0,false,(x,z) => RetroJet(x,z,false));
            podJet.renderQueue = hull - 8;
            podJetLight = Mask("RetroHeat",128,0,true,(x,z) => RetroJet(x,z,true));
            podJetLight.renderQueue = hull - 7;
            podLight = new Material(glow) { renderQueue = hull - 6 };
            podBow = Mask("PodBow", 128, 0, false, (x,z) => {
                // Leading face tapers into two streamers along the cylinder.
                float flank = Mathf.Abs(x);
                float front = Mathf.Max(0,1.17f*z-.21f);
                float edge = Mathf.Sqrt(x*x+front*front) - .68f;
                edge += .055f*(Noise(x*7,z*5)-.5f) - .17f*Sat(.15f-z);
                float fall = Ease((z+1f)*.85f);
                float core = Bell(edge*11f)*fall;
                Color c = Color.Lerp(ember, new Color(1,1,.82f), core);
                c.a = Sat((Bell(edge*5f)+.24f*Bell(edge*2f))*fall) * (1-Ease((flank-.90f)*10)) * (1-Ease((z-.80f)*5f));
                return c;
            });
            podBow.renderQueue = hull - 7;
            podFront = new Material(ash) { renderQueue = hull - 5 };
            podShade = new Material(ash) { shader=ShaderDatabase.Transparent, renderQueue=2775 };
            podPrint = Mask("PodSoil", 144, 0, false, (x,z) => {
                float n = Noise(8*x,8*z), f = Noise(43*x,43*z);
                float r = Mathf.Sqrt(x*x+z*z) + .11f*(n-.5f) + .06f*(f-.5f);
                float lip = Bell((r-.56f)*15f);
                float v = .11f+.16f*f + lip*(.28f-.28f*z) + .26f*Ease((r-.54f)*6f);
                return new Color(v,v,v,(1-Ease((r-.52f)/.42f))*(.52f+.35f*n+.13f*f));
            });
            podPrint.shader=ShaderDatabase.Transparent;
            podPrint.renderQueue=2776;
        }

        static void PodLight(Vector3 point, float width, float height, float yaw, Color color, float value)
        {
            if (value < .01f) return;
            var m=Matrix4x4.TRS(point,Quaternion.AngleAxis(yaw,Vector3.up),new Vector3(width,1,height));
            light.DrawMesh(MeshPool.plane10,m,podLight,0,new Color(color.r*value,color.g*value,color.b*value,1),true);
        }

        static void EjectionSmoke(Thing_SDSentryDelivery pod, Map map, int age, float altitude)
        {
            if (age<0 || age>=34 || !pod.launchSourceLatched || map==null || map!=Find.CurrentMap ||
                Find.CameraDriver==null) return;
            // Drop straight down in screen space. The socket projects inside
            // the hull. Measure to its lower silhouette in each 54-cell view.
            // Returning personnel use the home ship's side view.
            var ship=SDService.Registry?.GetContract(pod.contractId);
            int view=ship!=null && ship.map==map ? ShipPresentation.ViewIndex(ship) : 0;
            float lip=view==1 ? 11.2f : view==2 ? 15.8f : 1.4f;
            Vector3 exit=pod.launchSource.WithY(altitude)+Vector3.back*lip;
            if (!Find.CameraDriver.CurrentViewRect.ExpandedBy(8).Contains(exit.ToIntVec3())) return;

            // A short pulse of gas rolls out on both sides, leaving a gap
            // for the capsule. The hull, capsule and plasma occlude the gas.
            int seed=pod.DebrisSeed;
            Color sky=Color.Lerp(SDMapLighting.AmbientTintFor(map),Color.white,.14f);
            float jet=Growth((age+1)*.23f);
            if (age<13)
                Sheet(podGas,exit+Vector3.back*(.79f*jet),1.40f+jet,1.4f+2.36f*jet,
                    0,sky*1.25f,.92f*(1-Ease(age/13f)));
            for (int i=0;i<8;i++)
            {
                int k=unchecked(seed+37*i);
                float a=Unit(k), b=Unit(k+1);
                float t=(age+1)/(23f+11*b);
                if (t>=1) continue;
                float side=(i&1)==0 ? -1 : 1;
                float fan=(i/2)*.3333f;
                float spread=side*(.15f+(.83f+fan*1.43f+.33f*a)*jet+.56f*t);
                float down=(3.8f-2.87f*fan+.45f*b)*jet+.65f*t;
                Vector3 point=exit+new Vector3(spread,0,-down);
                float size=(1.06f+1.71f*jet+1.70f*t)*(.85f+.29f*a);
                float roll=k%360+side*(24*jet+42*t);
                Sheet(podGas,point,size,size*(1.05f+.24f*b),roll,
                    sky*(.96f+.36f*b),.91f*(1-Ease(t)));
            }
        }

        // A short hot throat opens into a turbulent plume. Both layers stop
        // at the port instead of painting an oval over the armor above it.
        static Color RetroJet(float x, float z, bool glowLayer)
        {
            float t = (z+1f)*.5f;
            float edge = Ease(t*24f);
            float flare = Ease(t*3.6f);
            float noise = Noise(x*8+3,t*17)-.5f;
            float flow = 1f-Ease((t-.48f+.32f*noise)/.52f);
            float r = (x + noise*.25f*t) / (.22f+.21f*flare-.13f*t);
            float heat = Bell(r*1.52f)*(1f-.75f*t);
            if (glowLayer)
            {
                float halo = Bell(x*2.26f)*flow;
                float burn = edge*(1f-Ease((t-.17f)/.75f));
                return new Color((.52f*halo + heat)*burn, (.15f*halo + .76f*heat)*burn,
                    (.031f*halo + .36f*heat)*burn, 1f);
            }
            Color fireColor=Color.Lerp(new Color(1,.095f,.008f),gold,flow*(1f-.47f*t));
            fireColor=Color.Lerp(fireColor,new Color(1,.99f,.81f),heat);
            fireColor.a=edge*flow*Bell(r*.94f);
            return fireColor;
        }

        internal static void HellpodFlight(Thing_SDSentryDelivery pod, Map map, Vector3 p,
            float yaw, float size, float width, float length, float plasma, float power, float clipBottom, Vector3 rimOffset)
        {
            if (plasma <= .001f && !pod.Braking) return;
            PreparePod();
            int seed=pod.DebrisSeed, now=SDService.Tick, age=now-pod.flightStartTick;
            var nose=Vector3.back.RotatedBy(yaw);
            var side=Vector3.right.RotatedBy(yaw);
            try
            {
                if (plasma > .001f)
                {
                    EjectionSmoke(pod,map,age,p.y);
                    float heading=nose.AngleFlat();
                    float reach=Ease(age/16f);
                    float tail=size*(.34f+.81f*reach);
                    Vector3 wake=p+nose*(size*.13f-tail*.5f);
                    Sheet(podWake,wake,size*.58f,tail,heading,Color.white,.94f*plasma);
                    PodLight(wake,size*.63f,tail*1.34f,heading,ember,.52f*plasma);
                    Sheet(podBow,p+nose*(size*.018f),size*.50f,size*.59f,heading,Color.white,plasma);
                    PodLight(p,size*.85f,size*.95f,heading,ember,.41f*plasma);
                    PodLight(p+nose*(size*.205f),size*.49f,size*.22f,heading,gold,1.52f*plasma);
                    return;
                }

                var art=pod.Art;
                int left=pod.impactTick-now;
                if (left<=0 || art?.thrusters==null) return;
                if (power>.001f) foreach (var anchor in art.thrusters)
                {
                    var uv=anchor;
                    float outward=Mathf.Sign(uv.x-.5f);
                    if (art.brakingPath==SentryPresentation.BrakingArt)
                    {
                        // The GLB sockets are under the upper plate. Shift the
                        // two visible pairs to the exposed lip in the 1024 art.
                        bool inner=Mathf.Abs(uv.x-.5f)<.11f;
                        uv.x+=outward*(inner ? 14f : 3f)/1024f;
                        uv.y+=(inner ? -5f : 1f)/1024f;
                    }
                    if (uv.y>=clipBottom) continue;
                    Vector3 mouth=p+new Vector3((uv.x-.5f)*size*width,0,(.5f-uv.y)*size*length).RotatedBy(yaw);
                    var dir=(nose+side*(outward*.56f)).normalized;
                    float a=dir.AngleFlat();
                    float burn=(1.42f+.31f*Unit(unchecked(seed+now*31+(int)(uv.x*211))))*power;
                    Vector3 mid=mouth+dir*(burn*.5f);
                    float span=.60f*Mathf.Sqrt(power);
                    Sheet(podJet,mid,span,burn,a,Color.white,power);
                    var m=Matrix4x4.TRS(mid,Quaternion.AngleAxis(a,Vector3.up),new Vector3(span,1,burn));
                    light.DrawMesh(MeshPool.plane10,m,podJetLight,0,new Color(power,power,power,1),true);
                    PodLight(mouth+dir*.04f,.25f,.22f,a,gold,.43f*power);
                }
                if (!VisiblePodCell(map,pod.anchor)) return;
                float close=Ease(1-left/17f);
                var ground=pod.anchor.ToVector3Shifted()+art.GroundWellOffset+rimOffset;
                Sheet(podShade,ground.WithY(AltitudeLayer.Filth.AltitudeFor()),3.9f-close,3.3f-close,0,Color.black,.9f*close);
                if (left>9) return;
                var terrain=pod.anchor.GetTerrain(map);
                if (terrain==null || terrain==TerrainDefOf.Space) return;
                var point=ground.WithY(Effects.SignalDrawAltitude);
                Color soil=PodDust(terrain);
                float wash=Ease(1-left/10f);
                Color sunlit=Color.Lerp(soil*SDMapLighting.AmbientTintFor(map),warm,.31f);
                for(int i=0;i<8;i++)
                {
                    var dir=Dir(i*Tau/8f+Unit(seed+i)*.17f);
                    var at=point+dir*(.48f+wash*(.58f+.25f*Unit(seed-i)));
                    Sheet(ash,at,.98f+wash,.57f+.57f*wash,dir.AngleFlat(),
                        sunlit,.55f*wash);
                }
                // Near-side grit rolls over the buried edge of the real shell.
                if (left<=4)
                {
                    for (int i=-1;i<=1;i++)
                    {
                        var at=point+new Vector3(.44f*i,0,-.53f+.09f*i*i);
                        Sheet(podFront,at,1.66f,1.02f,18*i,sunlit,.96f*Ease(1-left/5f));
                    }
                }
                Sheet(glow,point,4.8f,3.4f,0,gold,.61f*wash);
            }
            finally { light.Flush(); }
        }

        static bool VisiblePodCell(Map map,IntVec3 cell) => map!=null && map==Find.CurrentMap &&
            cell.InBounds(map) && !cell.Fogged(map) && Find.CameraDriver!=null &&
            Find.CameraDriver.CurrentViewRect.ExpandedBy(5).Contains(cell);

        static Color PodDust(TerrainDef terrain) => terrain.IsWater ? new Color(.74f,.92f,1f)
            : terrain.IsIce ? new Color(.84f,.92f,1f)
            : terrain.IsSoil ? new Color(.76f,.59f,.40f)
            : terrain.defName.IndexOf("Sand",System.StringComparison.OrdinalIgnoreCase)>=0 ? new Color(.95f,.81f,.56f)
            : new Color(.73f,.71f,.67f);

        internal static void HellpodLanding(Map map, IntVec3 cell, HellpodArtExtension art, int impact,
            int seed, bool lidEjected, float opacity, out int dust, out int chunks, Vector3 rimOffset=default)
        {
            dust=chunks=0;
            int age=SDService.Tick-impact;
            // No extra simulation entities or lingering map updates. The
            // saved shell is the clock, including after a mid-deployment load.
            if (age<0 || age>=SentryPresentation.PersonnelLandingTicks || !VisiblePodCell(map,cell)) return;
            var terrain=cell.GetTerrain(map);
            if (terrain==null || terrain==TerrainDefOf.Space) return;
            PreparePod();
            var p=(cell.ToVector3Shifted()+(art?.GroundWellOffset ?? Vector3.zero)+rimOffset).WithY(Effects.SignalDrawAltitude);
            bool water=terrain.IsWater, hard=terrain.IsFloor || terrain.IsRock || terrain.IsRoad || terrain.IsIce;
            Color soil=PodDust(terrain);
            if (GroundEffects.Enabled && !water)
            {
                float fade=(1-Ease((age-150)/270f))*opacity;
                Sheet(podPrint,p.WithY(AltitudeLayer.Filth.AltitudeFor()),4.12f,3.4f,seed%19,
                    soil*(hard ? 1.35f : 1.08f),fade*(hard ? .50f : .93f));
            }
            if (age>=SentryPresentation.LandingDustTicks) return;
            Color sky=SDMapLighting.AmbientTintFor(map);
            float pulse=Bell(age/3.1f);
            Color lit=Color.Lerp(soil*sky,water?Color.white:warm,pulse*.62f);
            try
            {
                // Broad, low pressure front. The well is clear by ejection.
                if (age<16)
                {
                    float r=1.83f+5.28f*Growth((age+1)*.145f);
                    Sheet(shock,p,r,r*.78f,0,Color.Lerp(lit,Color.white,.35f),.58f*(1-Ease(age/15f)));
                    Sheet(glow,p,5.43f,3.72f,0,water?Color.white:warm,.68f*pulse);
                    Sheet(ash,p,3.25f,2.7f,0,lit,.93f*(1-Ease(age/10f)));
                }
                // Each rolling parcel has a different speed and lifetime.
                // Offset the front and back slightly in projection to avoid a flat ring.
                for(int i=0;i<14;i++)
                {
                    int k=unchecked(seed+i*197);
                    float a=Unit(k),b=Unit(k+1);
                    float t=age/(30f+23f*b);
                    if (t>=1) continue;
                    var v=Dir(i*Tau/14f+.22f*(a-.5f));
                    float edge=Growth((age+1)*(.09f+.06f*a));
                    float r=.48f+edge*(1.17f+.94f*b)+(water ? .16f : 0);
                    float w=(.98f+.71f*edge+.72f*t)*(.82f+.47f*a);
                    var at=p+new Vector3(v.x*r,0,v.z*r*.83f+.56f*t);
                    float fade=(1-Ease(t))*(hard ? .86f : 1f);
                    Sheet(ash,at,w,w*(water ? .95f : .78f),k%360+age*(.7f-a),
                        lit*(.88f+.32f*a),.94f*fade);
                    if(i%2==0)
                        Sheet(smoke,at+v*.31f,w*.85f,w*1.35f,v.AngleFlat(),
                            lit*(.76f+.31f*b),.70f*fade);
                    dust++;
                }
                for(int i=0;i<24;i++)
                {
                    int k=unchecked(seed+i*73);
                    float a=Unit(k+4),b=Unit(k+8),life=14+22*b;
                    float t=(age+.5f)/life;
                    if (t>=1) continue;
                    var v=Dir(i*Tau/24f+.24f*Unit(k));
                    float h=(.4f+1.38f*a)*4*t*(1-t);
                    float r=.54f+(1.05f+2.09f*Unit(k+2))*(1-(1-t)*(1-t));
                    var at=p+new Vector3(v.x*r,0,v.z*r*.84f+h);
                    float width=.074f+.15f*Unit(k+28);
                    float fade=1-Ease((t-.66f)/.34f);
                    if (water)
                        Sheet(ash,at,width,width*2, v.AngleFlat(),lit*1.6f,fade);
                    else
                    {
                        Sheet(hard || i%3!=0 ? slab : grit,at,width,width*(.84f+.54f*a),
                            k%360+age*(14f-26f*b),lit*(.40f+.54f*b),fade);
                        if (i%3==0 && age<10)
                            Sheet(glow,at,.095f,.55f,v.AngleFlat(),gold,(hard?2f:.9f)*(1-age/10f));
                    }
                    chunks++;
                }

                if (!lidEjected) return;
                float vent=age-SentrySupport.LidEjectionDelayTicks;
                if (vent<0 || vent>=33) return;
                // Release the seal outwards, keeping the center clear for cargo.
                float rise=Growth((vent+1)*.16f);
                for(int i=0;i<6;i++)
                {
                    var v=Dir(i*Tau/6f+.12f);
                    var at=p+v*(.43f+.58f*rise)+Vector3.forward*(.026f*vent);
                    float w=.22f+rise*(.37f+.28f*Unit(unchecked(seed+i)));
                    Sheet(smoke,at,w,w*1.47f,v.AngleFlat(),Color.Lerp(sky,Color.white,.22f),
                        .68f*(1-Ease(vent/33f)));
                }
            }
            finally { light.Flush(); }
        }

        internal static void HellpodLid(Thing_SDHellpodLid lid, int landed)
        {
            var ground=Vector3.Lerp(lid.launchPosition,lid.landingPosition,lid.FlightProgress);
            var cell=ground.ToIntVec3();
            if (!VisiblePodCell(lid.Map,cell)) return;
            var terrain=cell.GetTerrain(lid.Map);
            if (terrain==null || terrain==TerrainDefOf.Space) return;
            PreparePod();
            if(landed<0)
            {
                float h=4*lid.FlightProgress*(1-lid.FlightProgress);
                Sheet(podShade,ground.WithY(AltitudeLayer.Filth.AltitudeFor()),1.66f+.32f*h,
                    1.28f+.32f*h,0,Color.black,.45f-.23f*h);
                return;
            }
            float t=landed/16f;
            var tint=PodDust(terrain)*SDMapLighting.AmbientTintFor(lid.Map);
            for (int j=0;j<3;j++)
            {
                var v=Dir(j*Tau/3f+lid.yaw*Mathf.Deg2Rad);
                var p=ground.WithY(Effects.SignalDrawAltitude)+v*(.38f+.48f*Growth(t*4));
                Sheet(ash,p,.6f+t*.41f,.44f+.45f*t,j*53,tint,.68f*(1-Ease(t)));
            }
        }
    }
}
