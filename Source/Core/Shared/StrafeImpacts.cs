using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Rapid-fire impacts can outlive the aircraft or destroyer call.
    // Only confirmed impacts enter this list. Marks share one small texture.
    public sealed class MapComponent_SDStrafe : MapComponent, IDisposable
    {
        internal sealed class Strike : IExposable
        {
            internal IntVec3 cell;
            internal Vector3 direction;
            // A pawn can be between cells at discharge. Anchor the flash to
            // the beam while the terrain mark stays on the struck tile.
            internal Vector3 flashOffset;
            internal int born, projectile;
            internal bool wet, hard, pit, gatling, elevated;
            internal int Seed => unchecked(projectile*673 + born*43);
            internal int Life => pit ? 1800 : 48;

            public void ExposeData()
            {
                Scribe_Values.Look(ref cell,"cell");
                Scribe_Values.Look(ref direction,"direction");
                Scribe_Values.Look(ref flashOffset,"flashOffset");
                Scribe_Values.Look(ref born,"born");
                Scribe_Values.Look(ref projectile,"round");
                Scribe_Values.Look(ref wet,"wet");
                Scribe_Values.Look(ref hard,"hard");
                Scribe_Values.Look(ref pit,"pit");
                Scribe_Values.Look(ref gatling,"gatling");
                Scribe_Values.Look(ref elevated,"elevated");
            }
        }

        // Adjacent launch ticks are six or seven ticks apart. These five-tick
        // flashes exist only on the viewed map and never replay after loading.
        const int FlashTicks = 5;
        struct Flash
        {
            internal Vector3 source, aim;
            internal int tick, seed;
            internal bool split;
            internal int Duration => split ? 34 : FlashTicks;
        }
        readonly List<Flash> flashes=new List<Flash>(4);
        List<Strike> strikes;
        bool disposed;
        public int Count => strikes?.Count ?? 0;
        public MapComponent_SDStrafe(Map map) : base(map) { }

        internal void GatlingLaunch(int projectile,Vector3 source,Vector3 destination)
        {
            if (disposed || map!=Find.CurrentMap) return;
            Vector3 aim=(destination-source).Yto0().normalized;
            flashes.Add(new Flash {
                tick=SDService.Tick, seed=projectile, source=source.WithY(Effects.SignalDrawAltitude),
                aim=aim.sqrMagnitude<.5f ? Vector3.back : aim
            });
        }

        internal void Airburst(int projectile, Vector3 point)
        {
            if (disposed || map != Find.CurrentMap) return;
            if (GroundEffects.Enabled)
                flashes.Add(new Flash { split = true, tick = SDService.Tick, seed = projectile,
                    source = point.WithY(Effects.SignalDrawAltitude) });
            else if (point.InBounds(map))
                RimWorld.FleckMaker.Static(point, map, RimWorld.FleckDefOf.ExplosionFlash, 4.5f);
        }

        internal void Hit(Explosion explosion,int projectile,Vector3 heading,bool elevated=false)
        {
            Record(explosion.Position, projectile, heading, elevated, explosion.projectile?.defName=="SD_GatlingRound");
        }

        // Share the compact kinetic strike and short-lived pit without
        // manufacturing a second damage event or dispatching a blast.
        internal void RailHit(IntVec3 cell,int projectile,Vector3 heading,Vector3 point)
            => Record(cell, projectile, heading.sqrMagnitude > .5f ? heading : Vector3.back,
                false, true, (point - cell.ToVector3Shifted()).Yto0());

        void Record(IntVec3 cell,int projectile,Vector3 heading,bool elevated,bool gatling,Vector3 flashOffset=default)
        {
            if (disposed || !cell.InBounds(map) || cell.GetRoof(map)?.isThickRoof==true) return;
            var terrain=cell.GetTerrain(map);
            bool pit=!elevated && EagleBlastMark.Accepts(terrain), refresh=false;
            strikes ??= new List<Strike>(64);
            foreach (var old in strikes)
            {
                if (old.projectile==projectile) return;
                // A second strike in a marked cell can refresh the pit, never stack it.
                if (pit && old.cell==cell && old.pit) { refresh=true; old.pit=false; }
            }
            var strike=new Strike {
                cell=cell, direction=heading, born=SDService.Tick, projectile=projectile,
                wet=!elevated && terrain.IsWater, hard=terrain.IsFloor,
                gatling=gatling, elevated=elevated, flashOffset=flashOffset
            };
            strike.pit=pit && (gatling || (uint)strike.Seed % 5 < 2 || refresh);
            strikes.Add(strike);
        }

        void SurfaceChanged(IntVec3 cell)
        {
            if (Count==0) return;
            foreach (var s in strikes)
                if (s.pit && s.cell==cell && (cell.GetTerrain(map).IsFloor || !EagleBlastMark.Accepts(cell.GetTerrain(map))))
                    s.pit=false;
        }

        void Prune(int now)
        {
            if (Count==0) return;
            for (int i=strikes.Count-1;i>=0;i--)
            {
                Strike s=strikes[i];
                int age=now-s.born;
                if (age<0 || age>=s.Life) strikes.RemoveAt(i);
            }
        }

        public override void MapComponentTick()
        {
            if (Count>0 && SDService.Tick%12==0) Prune(SDService.Tick);
            for (int i=flashes.Count-1;i>=0;i--)
                if (SDService.Tick-flashes[i].tick>=flashes[i].Duration) flashes.RemoveAt(i);
        }

        public override void MapComponentDraw()
        {
            if ((Count==0 && flashes.Count==0) || map!=Find.CurrentMap || Find.CameraDriver==null) return;
            if (flashes.Count>0)
            {
                var view=Find.CameraDriver.CurrentViewRect.ExpandedBy(10);
                foreach (Flash f in flashes)
                {
                    int age=SDService.Tick-f.tick;
                    if (age<0 || age>=f.Duration || !view.Contains(f.source.ToIntVec3())) continue;
                    if (f.split) EagleBlastRenderer.Airburst(f.source, f.seed, age);
                    else EagleBlastRenderer.GatlingMuzzle(f.source,f.aim,f.seed,age);
                }
            }
            if (Count>0) EagleBlastRenderer.Strafe(map,strikes,SDService.Tick);
        }

        public override void ExposeData() => Scribe_Collections.Look(ref strikes,"sdStrafeHits",LookMode.Deep);

        public override void FinalizeInit()
        {
            base.FinalizeInit();
            map.events.TerrainChanged-=SurfaceChanged;
            if (!GroundEffects.Enabled) { strikes = null; return; }
            map.events.TerrainChanged+=SurfaceChanged;
            strikes?.RemoveAll(s=>s==null || !s.cell.InBounds(map));
            Prune(SDService.Tick);
        }

        public override void MapRemoved() => Dispose();
        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            if (map.events!=null) map.events.TerrainChanged-=SurfaceChanged;
            flashes.Clear();
            strikes?.Clear();
        }
    }
}
