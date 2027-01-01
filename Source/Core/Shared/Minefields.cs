using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed class SDMineFlight : IExposable
    {
        public IntVec3 from, to;
        public Vector3 outlet;
        public int callId, start, end;
        public Pawn owner;
        public StratagemKind kind;

        public void ExposeData()
        {
            Scribe_Values.Look(ref from, "from");
            Scribe_Values.Look(ref outlet, "sdMineOutlet");
            Scribe_Values.Look(ref to, "to");
            Scribe_Values.Look(ref callId, "field");
            Scribe_Values.Look(ref start, "start");
            Scribe_Values.Look(ref end, "end");
            Scribe_Values.Look(ref kind, "mineType");
            Scribe_References.Look(ref owner, "operator");
        }
    }

    public sealed class SDMineBlast : IExposable
    {
        public IntVec3 cell;
        public int tick, id, callId;
        public Pawn owner;
        public StratagemKind kind;
        public bool spent;
        public void ExposeData()
        {
            Scribe_Values.Look(ref cell, "cell");
            Scribe_Values.Look(ref tick, "tick");
            Scribe_Values.Look(ref id, "mine");
            Scribe_Values.Look(ref callId, "field");
            Scribe_Values.Look(ref kind, "mineType");
            Scribe_References.Look(ref owner, "operator");
            Scribe_Values.Look(ref spent, "spent");
        }
    }

    public sealed class MapComponent_SDMinefields : MapComponent
    {
        List<SDMineFlight> flights = new List<SDMineFlight>();
        List<SDMineBlast> bursts = new List<SDMineBlast>();
        public IReadOnlyList<SDMineFlight> Flights => flights;
        public IReadOnlyList<SDMineBlast> Bursts => bursts;

        public MapComponent_SDMinefields(Map map) : base(map) { }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref flights, "mineFlights", LookMode.Deep);
            Scribe_Collections.Look(ref bursts, "mineBursts", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                flights ??= new List<SDMineFlight>();
                bursts ??= new List<SDMineBlast>();
            }
        }

        internal void Throw(Building_SDMineDispenser source, IntVec3 target, int tick, int duration, int port)
        {
            if (!target.InBounds(map) || !GenSight.LineOfSight(source.Position, target, map, true)) return;
            flights.Add(new SDMineFlight { from = source.Position, to = target, callId = source.callId,
                outlet = SentryPresentation.MineOutlet(source, port),
                kind = source.kind, owner = source.owner, start = tick, end = tick + duration });
        }

        void Land(SDMineFlight shot, int now)
        {
            var cell = shot.to;
            if (!cell.InBounds(map) || cell.Roofed(map)
                || !GenSight.LineOfSight(shot.from, cell, map, true)) return;
            // A direct catch by an allied sentry sets off the falling
            // charge. Never spawn a second building or wipe the turret.
            var landing = cell.GetEdifice(map);
            if (landing is Building_SDSentry gun && gun.Faction == Faction.OfPlayer)
            {
                Queue(cell, shot.owner, shot.kind, shot.callId, Gen.HashCombineInt(shot.callId, cell.GetHashCode()));
                return;
            }
            if (landing != null) return;
            var ground = cell.GetTerrain(map);
            if (ground == null || ground.IsWater || ground.dangerous || ground.burnDamage > 0
                || ground.passability == Traversability.Impassable
                || ground.affordances?.Contains(TerrainAffordanceDefOf.Light) != true) return;
            // Never use the vanilla spawn conflict resolution as a weapon.
            var def = Building_SDMine.Device(shot.kind);
            foreach (var item in map.thingGrid.ThingsListAtFast(cell))
                if (item is Building || item.def.passability == Traversability.Impassable
                    || GenSpawn.SpawningWipes(def, item.def, false)) return;
            var mine = (Building_SDMine)ThingMaker.MakeThing(def);
            mine.owner = shot.owner;
            mine.callId = shot.callId;
            mine.kind = shot.kind;
            mine.armTick = now + Building_SDMine.ArmDelay;
            mine.expireTick = now + GenDate.TicksPerDay;
            mine.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(mine, cell, map, Rot4.North);
        }

        internal void Disarm(int id, StratagemKind kind)
        {
            var devices = map.listerThings.ThingsOfDef(Building_SDMine.Device(kind));
            for (int i = devices.Count - 1; i >= 0; --i)
                if (devices[i] is Building_SDMine mine && mine.callId == id && !mine.Engaged)
                    mine.Destroy(DestroyMode.Vanish);
            flights.RemoveAll(f => f.callId == id);
            foreach (var t in map.listerThings.ThingsOfDef(ThingDef.Named("SD_MineDispenser")))
                if (t is Building_SDMineDispenser d && d.callId == id) d.Close();
        }

        // Never recurse into an active damage worker. CE can combine a pair
        // within three cells and three ticks and drop the firing pawn. Keep a
        // small local history so distant contacts have no shared cooldown.
        internal void Trigger(Building_SDMine mine)
        {
            Queue(mine.Position, mine.owner, mine.kind, mine.callId, mine.thingIDNumber);
            mine.Destroy(DestroyMode.Vanish);
        }

        void Queue(IntVec3 cell, Pawn owner, StratagemKind kind, int callId, int id)
        {
            int due = SDService.Tick + 1;
            for (int i = 0; i < bursts.Count; ++i)
            {
                var other = bursts[i];
                if (other.kind == kind && cell.DistanceToSquared(other.cell) <= 9)
                    due = Mathf.Max(due, other.tick + 4);
            }
            bursts.Add(new SDMineBlast { cell = cell, kind = kind, owner = owner, tick = due, callId = callId, id = id });
        }

        public override void MapComponentTick()
        {
            if (flights.Count == 0 && bursts.Count == 0) return;
            int now = SDService.Tick;
            for (int i = flights.Count - 1; i >= 0; --i)
            {
                var round = flights[i];
                if (now < round.end) continue;
                flights.RemoveAt(i);
                Land(round, now);
            }
            for (int i = bursts.Count - 1; i >= 0; --i)
            {
                var b = bursts[i];
                if (b.spent)
                {
                    if (now >= b.tick + 4) bursts.RemoveAt(i);
                    continue;
                }
                if (now < b.tick) continue;
                b.spent = true;
                if (b.cell.InBounds(map)) MinePayload.Detonate(map, b);
            }
        }

        public override void MapComponentDraw()
        {
            if (flights.Count == 0 || map != Find.CurrentMap || Find.CameraDriver == null) return;
            var view = Find.CameraDriver.CurrentViewRect.ExpandedBy(Building_SDMineDispenser.Spread + 3);
            int tick = SDService.Tick;
            foreach (var f in flights)
                if (view.Contains(f.from)) SentryPresentation.DrawMineFlight(map, f, tick);
        }
    }
}
