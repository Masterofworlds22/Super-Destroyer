using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Only the main charge goes through this envelope. The resident source
    // stays unmodified, including when a different voice reuses it.
    internal static class EagleBlastMix
    {
        // 48 kHz. Hold the attack for 350 ms, release to the original tail by 1.2 s.
        internal static float Gain(int sample) =>
            sample < 16800 ? 2.5f : sample < 57600 ? 1f+1.5f*(57600-sample)/40800f : 1f;
    }

    public sealed class MapComponent_SDEagleBlast : MapComponent, IDisposable
    {
        sealed class Burst : IExposable
        {
            public Vector3 point, forward;
            public int born, seed, projectile;
            public bool main, eagle, water, hard, airstrike, elevated, precision, heavy;
            // Screen feedback belongs only to the person watching a live hit.
            // A load or a map change must never reissue a camera impulse.
            public bool sustain;
            public int Lifetime => heavy ? 180 : precision ? 152 : airstrike ? 127 : main ? 226 : Eagle500Bombs.FuseTicks;
            public void ExposeData()
            {
                Scribe_Values.Look(ref point,"point");
                Scribe_Values.Look(ref forward,"forward");
                Scribe_Values.Look(ref born,"tick");
                Scribe_Values.Look(ref seed,"seed");
                Scribe_Values.Look(ref projectile,"id");
                Scribe_Values.Look(ref main,"blast");
                if (main) Scribe_Values.Look(ref eagle,"eagle500");
                Scribe_Values.Look(ref airstrike,"airstrike");
                Scribe_Values.Look(ref precision,"precision");
                Scribe_Values.Look(ref heavy,"heavy");
                Scribe_Values.Look(ref elevated,"elevated");
                Scribe_Values.Look(ref water,"water");
                Scribe_Values.Look(ref hard,"hard");
            }
        }

        List<Burst> bursts;
        List<EagleBlastMark> marks;
        bool disposed;
        public int Contacts { get; private set; }
        public int Detonations { get; private set; }
        public int DrawCount { get; private set; }
        public int LiveEvents => bursts?.Count ?? 0;
        public int Imprints => marks?.Count ?? 0;
        public MapComponent_SDEagleBlast(Map map) : base(map) { }

        public void Land(CallRecord call,Eagle500State bomb) => Register(call,bomb,false);
        public void Blast(CallRecord call,Eagle500State bomb) => Register(call,bomb,true);

        // Snapshot just the native explosion list for this backend. A CE pawn
        // hit can move the final center, or the engine can skip detonation.
        // Neither a predicted cell nor a "terminal" projectile is proof of a hit.
        internal readonly struct AirstrikeImpact
        {
            readonly Map map;
            readonly ThingDef kind, payload;
            readonly int projectile;
            readonly Vector3 direction;
            readonly HashSet<int> prior;

            readonly StratagemKind effect;
            public AirstrikeImpact(SDAirstrikeBomb bomb,ThingDef explosionDef)
                : this(bomb.Map,bomb,explosionDef,bomb.ballistics?.direction ?? Vector3.zero,
                    bomb.Rocket ? StratagemKind.RocketPods : bomb.def.defName == MapComponent_SDNapalm.Bomb ? StratagemKind.EagleNapalm : StratagemKind.Airstrike) { }

            public AirstrikeImpact(Map map,SDSentryBullet shell,ThingDef explosionDef,Vector3 direction)
                : this(map,shell,explosionDef,direction.Yto0().normalized,shell.sentryKind) { }

            public AirstrikeImpact(Map map,Thing round,SDProjectileVisual visual,ThingDef explosionDef)
                : this(map,round,explosionDef,Heading(visual),
                    round.def.defName=="SD_GatlingRound" ? StratagemKind.Gatling : StratagemKind.Strafe) { }

            public AirstrikeImpact(SD380Shell shell,ThingDef explosionDef)
                : this(shell.Map,shell,explosionDef,Heading(shell.Visual),
                    shell.def.defName == OrbitalBarrageProfiles.NapalmShell ? StratagemKind.OrbitalNapalm :
                    OrbitalBarrageProfiles.IsHeavyShell(shell.def) ? StratagemKind.Barrage380 : StratagemKind.Barrage120) { }

            public AirstrikeImpact(SDMortarShell shell,ThingDef explosionDef)
                : this(shell.Map, shell, explosionDef, shell.Heading, StratagemKind.SentryMortar) { }

            public AirstrikeImpact(SDAirburstShell shell,ThingDef explosionDef)
                : this(shell.Map,shell,explosionDef,Heading(shell.Visual),StratagemKind.Airburst) { }

            public AirstrikeImpact(SDPrecisionShell shell,ThingDef explosionDef)
                : this(shell.Map,shell,explosionDef,Heading(shell.Visual),StratagemKind.Precision) { }

            static Vector3 Heading(SDProjectileVisual visual)
            {
                if (visual==null) return Vector3.forward;
                var call=SDService.Registry?.GetCall(visual.callId);
                if (call?.kind==StratagemKind.Strafe) return Effects.EagleDirection(call);
                Vector3 line=(visual.destination-visual.source).Yto0().normalized;
                return line.sqrMagnitude>.5f ? line : Vector3.forward;
            }

            AirstrikeImpact(Map map,Thing round,ThingDef explosionDef,Vector3 direction,StratagemKind effect)
                : this(map, round.def, round.thingIDNumber, explosionDef, direction, effect) { }

            internal AirstrikeImpact(Map map, ThingDef roundDef, int id, ThingDef explosionDef, Vector3 direction, StratagemKind effect)
            {
                this.map=map; kind=explosionDef; payload=roundDef; projectile=id;
                this.direction=direction; this.effect=effect;
                prior=null;
                if (!ObserveWave(effect)) return;
                foreach (var thing in map.listerThings.ThingsOfDef(kind))
                    if (thing is Explosion e && e.projectile==payload)
                        (prior ??= new HashSet<int>()).Add(e.thingIDNumber);
            }

            static int FuelDuration(StratagemKind effect) => effect switch {
                StratagemKind.EagleNapalm => MapComponent_SDNapalm.EagleDuration,
                StratagemKind.OrbitalNapalm => MapComponent_SDNapalm.OrbitalDuration,
                StratagemKind.MineFire => MapComponent_SDNapalm.MineDuration,
                _ => 0
            };

            static bool ObserveWave(StratagemKind effect)
            {
                if (FuelDuration(effect) != 0) return true;
#if SD_CE
                if (effect == StratagemKind.Airburst) return true;
#endif
                return GroundEffects.Enabled;
            }

            public void Finish(Thing source = null)
            {
                if (!ObserveWave(effect)) return;
                foreach (var thing in map.listerThings.ThingsOfDef(kind))
                {
                    if (!(thing is Explosion e) || e.projectile!=payload || prior?.Contains(e.thingIDNumber)==true) continue;
                    bool elevated=false;
#if SD_CE
                    if ((effect == StratagemKind.Airburst || effect == StratagemKind.MineFire) && e is CombatExtended.ExplosionCE wave)
                    {
                        // CE 17.8 drops the shared instigator when it merges two
                        // overlapping explosions by one pawn. Restore only the
                        // confirmed fresh wave, including without CCE.
                        if (wave.toBeMerged) continue;
                        if (wave.instigator == null && source is Pawn) wave.instigator = source;
                        if (effect == StratagemKind.Airburst && !GroundEffects.Enabled) return;
                    }
                    elevated=e is CombatExtended.ExplosionCE ce && ce.height>=CombatExtended.CollisionVertical.WallCollisionHeight;
#endif
                    int fuel = FuelDuration(effect);
                    if (fuel != 0)
                    {
                        // Ground fuel belongs to the actual native explosion.
                        // Blocked shots and off-map columns cannot deposit it.
                        if (!elevated) map.GetComponent<MapComponent_SDNapalm>().Deposit(e.Position, projectile,
                            payload, source as Pawn ?? e.instigator as Pawn, fuel);
                        if (!GroundEffects.Enabled) return;
                    }
                    if (effect==StratagemKind.Precision)
                    {
                        if (!elevated) map.GetComponent<MapComponent_SDEagleBlast>()?.Precision(e,projectile,direction);
                    }
                    else if (effect==StratagemKind.Barrage120 || effect==StratagemKind.Barrage380 || effect==StratagemKind.OrbitalNapalm)
                    {
                        // Only the explosion that actually spawned can leave a ground impression.
                        if ((!elevated || effect==StratagemKind.Barrage380) && e.Position.InBounds(map) &&
                            e.Position.GetRoof(map)?.isThickRoof!=true)
                            map.GetComponent<MapComponent_SDEagleBlast>()?.Impact(e.Position,projectile,direction,elevated,effect);
                    }
                    else if (effect==StratagemKind.SentryRocket || effect==StratagemKind.RocketPods || effect==StratagemKind.MineAT)
                    {
                        if (MapComponent_SDRocketEffects.Impact(map,e.Position,projectile,direction,elevated))
                            e.doVisualEffects = false;
                    }
                    else if (SentrySupport.IsMine(effect) || effect==StratagemKind.SentryAutocannon || effect==StratagemKind.SentryMortar || effect==StratagemKind.Airburst)
                    {
                        // Keep the native start, audio and damage. Suppress the later
                        // square cell flecks only when we supplied this blast's plume.
                        if (MapComponent_SDAutocannonHits.Impact(map,e.Position,projectile,direction,elevated))
                            e.doVisualEffects = false;
                    }
                    else if (effect==StratagemKind.Gatling || effect==StratagemKind.Strafe)
                    {
                        if (!elevated || effect==StratagemKind.Gatling)
                            map.GetComponent<MapComponent_SDStrafe>()?.Hit(e,projectile,direction,elevated);
                    }
                    else map.GetComponent<MapComponent_SDEagleBlast>()?.Airstrike(e.Position,projectile,direction,elevated);
                    return;
                }
            }
        }

        void Precision(Explosion explosion,int projectile,Vector3 direction)
        {
            var cell=explosion.Position;
            if (cell.InBounds(map) && cell.GetRoof(map)?.isThickRoof!=true)
                Impact(cell,projectile,direction,false,StratagemKind.Precision);
        }

        void Airstrike(IntVec3 cell,int projectile,Vector3 direction,bool elevated)
            => Impact(cell,projectile,direction,elevated,StratagemKind.Airstrike);

        void Impact(IntVec3 cell,int projectile,Vector3 direction,bool elevated,StratagemKind effect)
        {
            if (disposed || !cell.InBounds(map)) return;
            bursts ??= new List<Burst>(6);
            foreach (var b in bursts) if ((b.airstrike || b.precision) && b.projectile==projectile) return;
            bool heavy=effect==StratagemKind.Barrage380;
            bool precision=heavy || effect==StratagemKind.Precision;
            var ground=cell.GetTerrain(map);
            int tick=SDService.Tick, seed=unchecked(projectile*719+tick);
            Vector3 point=cell.ToVector3Shifted().Yto0();
            bursts.Add(new Burst {
                point=point, forward=direction, born=tick, seed=seed, projectile=projectile,
                airstrike=!precision, precision=precision, heavy=heavy, elevated=elevated, water=ground.IsWater, hard=ground.IsFloor
            });
            Detonations++;
            if (elevated) return;
            var mark=heavy ? EagleBlastMark.CreateHeavy(map,point,seed,tick)
                : precision ? EagleBlastMark.CreatePrecision(map,point,seed,tick)
                : EagleBlastMark.CreateSmall(map,point,seed,tick);
            if (mark!=null) (marks ??= new List<EagleBlastMark>()).Add(mark);
            // One native camera impulse per impact. Never start the 500 kg sustain.
        }

        bool Watching(IntVec3 cell) => map == Find.CurrentMap && WorldRendererUtility.DrawingMap &&
            Find.CameraDriver != null && Find.CameraDriver.CurrentViewRect.Contains(cell);

        void Register(CallRecord call,Eagle500State bomb,bool main)
        {
            if (disposed || call?.map != map || bomb == null || bomb.contactTick < 0) return;
            int tick = main ? bomb.terminalTick : bomb.contactTick;
            Vector3 hit = bomb.contactPosition.Yto0();
            IntVec3 cell = hit.ToIntVec3();
            if (!cell.InBounds(map) || tick != SDService.Tick) return;
            if (!GroundEffects.Enabled || (main && call.bomb500 == null && GroundEffects.DrawEagle500 == null))
            {
                // A regular 500 kg explosion supplies its own flash. External
                // visual-only callers such as Patriot suppress the native one.
                if (map == Find.CurrentMap && !main)
                    FleckMaker.Static(cell, map, FleckDefOf.ShotHit_Dirt, 2f);
                else if (map == Find.CurrentMap && call.bomb500 == null && main)
                    FleckMaker.Static(cell, map, FleckDefOf.ExplosionFlash, 36f);
                return;
            }
            bursts ??= new List<Burst>(4);
            foreach (Burst b in bursts)
                if (b.projectile == bomb.projectileId && b.main == main) return;
            var terrain = cell.GetTerrain(map);
            Burst current = new Burst {
                point = hit, forward = Eagle500Bombs.AircraftDirection(call), born = tick,
                seed = unchecked(call.seed*31+call.id), projectile = bomb.projectileId, main = main,
                eagle = main && call.bomb500 != null,
                water = terrain.IsWater, hard = terrain.IsFloor
            };
            bursts.Add(current);
            if (main)
            {
                Detonations++;
                var mark = EagleBlastMark.Create(map,hit,current.seed,tick);
                if (mark != null) (marks ??= new List<EagleBlastMark>()).Add(mark);
            }
            else Contacts++;

            // The native explosion already asks the shaker for its maximum.
            // Set a floor, never add impulses or move the camera root.
            if (!Watching(cell)) return;
            var shaker = Find.CameraDriver.shaker;
            shaker.SetMinShake(shaker.GetMaxShakeMag()*(main ? 1f : .56f));
            current.sustain = main;
        }

        public override void MapComponentTick()
        {
            if (disposed || (LiveEvents == 0 && Imprints == 0)) return;
            int tick = SDService.Tick;
            for (int i=LiveEvents-1; i>=0; i--)
            {
                Burst b = bursts[i];
                int age = tick-b.born;
                if (age < 0 || age >= b.Lifetime) { bursts.RemoveAt(i); continue; }
                if (!b.sustain || age < 1) continue;
                if (age > 10 || !Watching(b.point.ToIntVec3())) { b.sustain = false; continue; }
                var shaker = Find.CameraDriver.shaker;
                shaker.SetMinShake(shaker.GetMaxShakeMag()*.97f);
            }
            if (tick%250 == 0) Prune(tick);
        }

        void Prune(int tick)
        {
            for (int i=Imprints-1; i>=0; i--)
            {
                EagleBlastMark mark = marks[i];
                if (mark != null && mark.Alive(map,tick)) continue;
                mark?.Dispose();
                marks.RemoveAt(i);
            }
        }

        internal void CollectCraters(HashSet<IntVec3> cells)
        {
            if (marks == null || disposed) return;
            int now = SDService.Tick, life = GroundEffects.CraterLifetime;
            foreach (var mark in marks) mark.Collect(map, cells, now, life);
        }

        internal bool CraterAt(IntVec3 cell, bool clear)
        {
            if (marks == null || disposed) return false;
            int now = SDService.Tick, life = GroundEffects.CraterLifetime;
            bool changed = false;
            for (int i = marks.Count - 1; i >= 0; --i)
            {
                var mark = marks[i];
                if (!mark.MarkAt(cell, now, life, clear)) continue;
                if (!clear) return true;
                changed = true;
                if (!mark.Empty) continue;
                mark.Dispose();
                marks.RemoveAt(i);
            }
            return changed;
        }

        void SurfaceChanged(IntVec3 cell)
        {
            if (marks != null)
                foreach (var m in marks) m.TerrainChanged(map,cell);
        }

        public override void MapComponentDraw()
        {
            if (disposed || (LiveEvents == 0 && Imprints == 0) || map != Find.CurrentMap ||
                Find.CameraDriver == null) return;
            int tick = SDService.Tick;
            if (marks != null) foreach (var m in marks) m.Draw(map,tick);
            if (LiveEvents == 0) return;
            CellRect view = Find.CameraDriver.CurrentViewRect.ExpandedBy(22);
            foreach (Burst b in bursts)
            {
                int age = tick-b.born;
                if (age < 0 || age >= b.Lifetime || !view.Contains(b.point.ToIntVec3())) continue;
                if (b.precision) EagleBlastRenderer.Precision(map,b.point,b.forward,b.seed,b.water,b.hard,age,b.heavy,b.elevated);
                else if (b.airstrike) EagleBlastRenderer.Airstrike(map,b.point,b.forward,b.seed,b.water,b.hard,b.elevated,age);
                else if (b.main)
                {
                    // Only real Eagle bombs use this profile. A Patriot fuse draws
                    // its own CCE cloud and uses this event just for shake and soot.
                    if (!b.eagle || GroundEffects.DrawEagle500 == null) continue;
                    GroundEffects.DrawEagle500(map,b.point,age,b.seed,b.water,b.hard);
                }
                else EagleBlastRenderer.DrawLanding(map,b.point,b.forward,b.seed,b.water,b.hard,age);
                DrawCount++;
            }
        }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref bursts,"sdEagleBursts",LookMode.Deep);
            Scribe_Collections.Look(ref marks,"sdEagleSoot",LookMode.Deep);
        }

        public override void FinalizeInit()
        {
            base.FinalizeInit();
            map.events.TerrainChanged -= SurfaceChanged;
            // Read old saves normally but never replay a disabled cosmetic layer.
            if (!GroundEffects.Enabled) { marks = null; bursts = null; return; }
            map.events.TerrainChanged += SurfaceChanged;
            bursts?.RemoveAll(b=>b==null || !b.point.ToIntVec3().InBounds(map));
            // Older saves stored the same main event for both types. Only
            // restore the cloud when it matches an actual Eagle projectile.
            if (bursts != null && SDService.Registry?.calls is List<CallRecord> calls)
                foreach (Burst b in bursts)
                    if (b.main && !b.eagle)
                        b.eagle = calls.Exists(c => c?.map == map && c.bomb500?.projectileId == b.projectile);
            Prune(SDService.Tick);
        }

        public override void MapRemoved() => Dispose();
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (map.events != null) map.events.TerrainChanged -= SurfaceChanged;
            bursts?.Clear();
            if (marks == null) return;
            foreach (var mark in marks) mark?.Dispose();
            marks.Clear();
        }
    }
}
