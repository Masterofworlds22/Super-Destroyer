using System;
using System.Collections.Generic;
using UnityEngine;
using RimWorld;
using Verse;

namespace SuperDestroyer
{
    // The real projectile traces decide which cells were reached. Rendering and
    // camera visibility never decide whether a sweep is recorded.
    public sealed partial class MapComponent_SDLaser : MapComponent, IDisposable
    {
        sealed class Track
        {
            public readonly OrbitalLaserBeam beam = new();
            public readonly HashSet<IntVec3> reached = new();
            public readonly List<Vector3> line = new(12);
            public int lastSeen;
            public bool tracing;
        }

        readonly Dictionary<int,Track> tracks = new();
        readonly List<int> stale = new();
        readonly Dictionary<IntVec3,Mark> marks = new();
        readonly Dictionary<(int,int),Patch> patches = new();
        readonly List<IntVec3> expired = new();
        List<Mark> saved;
        bool disposed;
        int lastWeatherTick = -1;
        public int ActiveBeams => tracks.Count;
        public int MarkedCells => marks.Count;
        public int PatchCount => patches.Count;
        public int DrawCount { get; private set; }
        public int LastReached { get; private set; }
        public int LastStamps { get; private set; }
        public bool IsMarked(IntVec3 cell) => marks.ContainsKey(cell);
        public int AgeAt(IntVec3 cell) => marks.TryGetValue(cell, out Mark mark) ? mark.Age(SDService.Tick) : -1;

        public MapComponent_SDLaser(Map map) : base(map) { }

        Track GetTrack(CallRecord call, int tick)
        {
            if (!tracks.TryGetValue(call.id, out Track t))
            {
                tracks.Add(call.id, t = new Track { lastSeen = tick });
                if (!GroundEffects.Enabled) return t;
                // Rebuild only the missing part of this stroke after a reload.
                // Never join a previous stroke to the new one across a dark gap.
                if (call.globeRadius>0f)
                {
                    if (call.lastPulseTick>=call.startTick && tick-call.lastPulseTick<=12)
                        for (int i=call.lastPulseTick; i<tick; i++)
                            t.line.Add(FleetGlobe.Point(map.Size,call.requested,call.globeRadius,call.orbitSlot,i-call.startTick));
                }
                else if ((call.lastPosition-call.position).MagnitudeHorizontalSquared() < 2f)
                    t.line.Add(call.lastPosition);
            }
            return t;
        }

        public void Observe(CallRecord call, int tick)
        {
            if (disposed || call.map != map) return;
            if (tick >= call.endTick) { tracks.Remove(call.id); return; }
            Track t = GetTrack(call, tick);
            t.lastSeen = tick;
            t.beam.Observe(call, tick);
            if (!GroundEffects.Enabled) return;
            if (t.line.Count == 0) t.line.Add(call.position);
            Vector3 a = t.line[t.line.Count-1];
            float d2 = (a-call.position).MagnitudeHorizontalSquared();
            if (d2 < .039f) return;
            if (d2 > 2f || t.line.Count > 16) t.line.Clear();
            else if (d2 > .10f)
            {
                int n = Mathf.CeilToInt(Mathf.Sqrt(d2) * 5f);
                for (int i=1; i<n; i++) t.line.Add(Vector3.Lerp(a,call.position,i/(float)n));
            }
            t.line.Add(call.position);
        }

        public void BeginPulse(CallRecord call)
        {
            if (!GroundEffects.Enabled || !tracks.TryGetValue(call.id, out Track t)) return;
            t.reached.Clear();
            t.tracing = true;
        }

        public void Reach(int id, IntVec3 cell)
        {
            if (!tracks.TryGetValue(id, out Track t) || !t.tracing || !cell.InBounds(map)) return;
            if (cell.GetRoof(map)?.isThickRoof == true || cell.GetTerrain(map).extinguishesFire ||
                !CanMark(Surface(cell))) return;
            t.reached.Add(cell);
        }

        public void CommitPulse(CallRecord call, int tick)
        {
            LastReached = LastStamps = 0;
            if (!tracks.TryGetValue(call.id, out Track t) || !t.tracing) return;
            t.tracing = false;
            LastReached = t.reached.Count;
            // Narrow only the visible brand so channels, spires and stars stay
            // legible. Native shield, roof, entity and fire tests still run.
            float width = call.globeRadius>0 ? Mathf.Max(.24f,.52f*call.globeRadius/FleetGlobe.Radius) : 1f;
            int emberUntil = call.globeRadius>0 ? call.endTick+900 : 0;
            if (t.line.Count == 0 || (t.line[t.line.Count-1]-call.position).MagnitudeHorizontalSquared() > .001f)
                t.line.Add(call.position);
            foreach (Vector3 point in t.line)
            {
                if (!t.reached.Contains(point.ToIntVec3())) continue;
                LastStamps++;
                foreach (IntVec3 c in t.reached)
                {
                    float dx = Mathf.Max(0f, Mathf.Abs(point.x-c.x-.5f)-.5f);
                    float dz = Mathf.Max(0f, Mathf.Abs(point.z-c.z-.5f)-.5f);
                    if (dx*dx + dz*dz > 6.94f*width*width) continue;
                    if (!marks.TryGetValue(c, out Mark mark))
                    {
                        mark = new Mark { cell = c, mask = new byte[Pixels], born = tick, emberUntil = emberUntil };
                        if (mark.Burn(point,tick,width,emberUntil)) Attach(mark,Surface(c));
                    }
                    else mark.Burn(point,tick,width,emberUntil);
                }
            }
            t.line.Clear();
            t.line.Add(call.position);
        }

        public void DrawBeam(CallRecord call, int tick)
        {
            if (disposed || call.map != map || map != Find.CurrentMap || tick >= call.endTick || !FleetGlobe.Lit(call,tick)) return;
            GetTrack(call,tick).beam.Draw(call,map,tick);
            DrawCount++;
        }

        TerrainDef Surface(IntVec3 c) => map.terrainGrid.TerrainAtIgnoreTemp(map.cellIndices.CellToIndex(c));
        static bool CanMark(TerrainDef terrain) => terrain != null && !terrain.extinguishesFire &&
            !terrain.IsWater && terrain != TerrainDefOf.Space;

        void Attach(Mark mark, TerrainDef terrain)
        {
            IntVec3 c = mark.cell;
            mark.surface = terrain;
            marks.Add(c, mark);
            var key = (c.x/Cells, c.z/Cells);
            if (!patches.TryGetValue(key, out Patch patch))
                patches.Add(key, patch = new Patch(key.Item1*Cells, key.Item2*Cells));
            mark.patch = patch;
            patch.marks.Add(mark);
            patch.dirty = true;
        }

        void Remove(IntVec3 cell)
        {
            if (!marks.Remove(cell,out Mark mark)) return;
            Patch patch = mark.patch;
            patch.marks.Remove(mark);
            patch.Clear(cell);
            if (patch.marks.Count == 0)
            {
                patches.Remove((cell.x/Cells,cell.z/Cells));
                patch.Dispose();
            }
        }

        bool Covered(Mark mark)
        {
            TerrainDef next = Surface(mark.cell);
            if (mark.surface == next) return false;
            mark.surface = next;
            return !CanMark(next) || next.IsFloor;
        }

        void OnTerrainChanged(IntVec3 cell)
        {
            if (marks.TryGetValue(cell, out Mark mark) && Covered(mark)) Remove(cell);
        }

        internal void CollectBurns(HashSet<IntVec3> cells)
        {
            int now = SDService.Tick, life = Lifetime;
            foreach (Mark mark in marks.Values)
                if (map.areaManager.Home[mark.cell] && mark.Cleanable(now, life)) cells.Add(mark.cell);
        }

        internal bool BurnAt(IntVec3 cell, bool clear)
        {
            if (!marks.TryGetValue(cell, out Mark mark)) return false;
            int now = SDService.Tick;
            if (!mark.Cleanable(now, Lifetime)) return false;
            if (clear) Remove(cell);
            return true;
        }

        // Hold the first fifth at full strength. Rain ages outdoor cells faster.
        // The texture cache and the heat clock are independent of this setting.
        const int Day = 60000;
        static int Lifetime => GroundEffects.BurnLifetime;
        void Weather(int tick, float rain)
        {
            int elapsed = Mathf.Clamp(tick-lastWeatherTick,0,250);
            lastWeatherTick = tick;
            int extra = Mathf.RoundToInt(elapsed*Mathf.Clamp01(rain));
            int life = Lifetime, full = life/5;
            foreach (Mark m in marks.Values)
            {
                if (extra > 0 && !m.cell.Roofed(map))
                    m.rain += Mathf.Min(extra,Mathf.Max(0,tick-m.born));
                if (m.Age(tick) >= life || Covered(m)) expired.Add(m.cell);
                else
                {
                    if (tick-m.born >= TimeHot) m.Cool();
                    // A cold mark does not need another upload until its
                    // opacity changes by a visible step.
                    int fade = 300 * Math.Max(0,m.Age(tick)-full) / (life-full);
                    if (fade != m.fadeStep) { m.fadeStep=fade; m.patch.dirty=true; }
                }
            }
            foreach (IntVec3 c in expired) Remove(c);
            expired.Clear();
        }

        public override void MapComponentTick()
        {
            if (disposed) return;
            int now = SDService.Tick;
            if (tracks.Count != 0)
            {
                foreach (var pair in tracks)
                    if (now-pair.Value.lastSeen > 1) stale.Add(pair.Key);
                foreach (int id in stale) tracks.Remove(id);
                stale.Clear();
            }
            if (marks.Count == 0 || now-lastWeatherTick < 250) return;
            Weather(now,map.weatherManager?.RainRate ?? 0f);
            // Drop offscreen textures promptly. Limit retained CPU detail to
            // 512 cells (~2.6 MiB per map) so an ordinary pan back does not
            // force every crack and grain to be resampled in a single frame.
            int remaining = 512;
            foreach (Patch patch in patches.Values)
            {
                if (now-patch.lastView <= 600) continue;
                bool keep = now-patch.lastView <= Day && patch.marks.Count <= remaining;
                patch.ReleaseView(keep);
                if (keep) remaining -= patch.marks.Count;
            }
        }

        ThingDef laserSentry, teslaTower;
        public override void MapComponentDraw()
        {
            if (disposed || map != Find.CurrentMap || Find.CameraDriver == null) return;
            CellRect view = Find.CameraDriver.CurrentViewRect;
            int now = SDService.Tick;
            // Draw the whole segment even when the gun is outside the camera.
            laserSentry ??= ThingDef.Named("SD_SentryLaser");
            CellRect beamView = view.ExpandedBy(3);
            foreach (var turret in map.listerThings.ThingsOfDef(laserSentry))
                if (turret is Building_SDSentry gun) gun.PaintLaser(now, beamView);
            teslaTower ??= ThingDef.Named("SD_SentryTesla");
            foreach (var tower in map.listerThings.ThingsOfDef(teslaTower))
                if (tower is Building_SDSentry tesla) tesla.PaintArcs(now, beamView);
            if (patches.Count == 0) return;
            foreach (Patch patch in patches.Values)
                if (patch.x0 <= view.maxX && patch.x0+Cells > view.minX &&
                    patch.z0 <= view.maxZ && patch.z0+Cells > view.minZ)
                    patch.Draw(now);
        }

        public override void ExposeData()
        {
            if (Scribe.mode == LoadSaveMode.Saving && marks.Count > 0)
                saved = new List<Mark>(marks.Values);
            Scribe_Collections.Look(ref saved, "sdLaserChar", LookMode.Deep);
            Scribe_Values.Look(ref lastWeatherTick, "sdLaserWeather", -1);
            if (Scribe.mode == LoadSaveMode.Saving) saved = null;
        }

        public override void FinalizeInit()
        {
            base.FinalizeInit();
            map.events.TerrainChanged -= OnTerrainChanged;
            if (!GroundEffects.Enabled) { saved = null; return; }
            map.events.TerrainChanged += OnTerrainChanged;
            if (saved == null) return;
            int now = SDService.Tick;
            foreach (Mark m in saved)
            {
                if (m?.mask == null || !m.cell.InBounds(map) || marks.ContainsKey(m.cell)
                    || m.born > now || m.Age(now) >= Lifetime) continue;
                TerrainDef terrain = Surface(m.cell);
                if (CanMark(terrain)) Attach(m,terrain);
            }
            saved = null;
        }

        public override void MapRemoved() => Dispose();
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (map.events != null) map.events.TerrainChanged -= OnTerrainChanged;
            foreach (Patch patch in patches.Values) patch.Dispose();
            patches.Clear();
            marks.Clear();
            tracks.Clear();
            saved = null;
        }
    }
}
