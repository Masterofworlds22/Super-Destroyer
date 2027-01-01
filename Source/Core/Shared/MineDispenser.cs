using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentrySupport
    {
        public static bool IsMine(StratagemKind kind) =>
            kind == StratagemKind.MineAP || kind == StratagemKind.MineAT ||
            kind == StratagemKind.MineFire || kind == StratagemKind.MineGas;

        internal static Building_SDMineDispenser DispenserAt(Map map, IntVec3 cell, int id)
        {
            if (map != null && cell.InBounds(map))
                foreach (var thing in map.thingGrid.ThingsListAtFast(cell))
                    if (thing is Building_SDMineDispenser d && d.callId == id && d.Spawned) return d;
            return null;
        }

        internal static void SpawnDispenser(ThingDef def, Thing_SDSentryDelivery pod, CallRecord call)
        {
            var d = (Building_SDMineDispenser)ThingMaker.MakeThing(def);
            d.callId = call.id;
            d.owner = call.owner;
            d.kind = call.kind;
            d.impactTick = pod.impactTick;
            d.seed = call.seed;
            d.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(d, pod.anchor, pod.Map, Rot4.North);
        }

        internal static void CompleteMinefield(int id)
        {
            var call = SDService.Registry?.GetCall(id);
            if (call == null || Terminal(call)) return;
            call.result = "minefield_deployed";
            Deployments++;
        }
    }

    // The pod owns descent and the shell. The dispenser owns unsent waves.
    // A round already in the air survives the loss of either and the contract.
    public sealed class Building_SDMineDispenser : Building
    {
        public const int Spread = 14, Interval = 18;
        public int callId, impactTick, volleys, seed, retractTick = -1;
        public StratagemKind kind;
        public Pawn owner;
        public int Waves => 6;
        bool AntiTank => kind == StratagemKind.MineAT;
        public int Ports => AntiTank ? 3 : 8;
        public int First => impactTick + SentrySupport.SetupTicks;
        public float Bearing(int wave)
        {
            float offset = AntiTank ? (wave < 4 ? wave * 30f : wave == 4 ? 15f : 75f)
                : (wave < 3 ? wave * 15f : wave == 3 ? 7.5f : wave == 4 ? 30f : 45f);
            return seed % 360 + offset;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref callId, "field");
            Scribe_Values.Look(ref impactTick, "impact");
            Scribe_Values.Look(ref volleys, "volleys");
            Scribe_Values.Look(ref seed, "seed");
            Scribe_Values.Look(ref kind, "mineType");
            Scribe_Values.Look(ref retractTick, "retract", -1);
            Scribe_References.Look(ref owner, "operator");
        }

        protected override void Tick()
        {
            base.Tick();
            if (!Spawned) return;
            int now = SDService.Tick;
            if (retractTick >= 0)
            {
                if (now >= retractTick + SentrySupport.RetractionTicks) Destroy(DestroyMode.Vanish);
                return;
            }
            if (now < First + volleys * Interval) return;
            if (volleys == Waves) { Close(); return; }
            if (volleys == 0) SentrySupport.CompleteMinefield(callId);
            var field = Map.GetComponent<MapComponent_SDMinefields>();
            // Outer rounds leave first. The MD-17 throws twelve around
            // the perimeter and offsets six more between the outer lanes.
            float radius = AntiTank ? (volleys < 4 ? 13f : 6.5f)
                : (volleys < 3 ? 13f : volleys < 5 ? 8.5f : 4.5f);
            for (int port = 0; port < Ports; port++)
            {
                float a = (Bearing(volleys) + 360f * port / Ports) * Mathf.Deg2Rad;
                var offset = new IntVec3(Mathf.RoundToInt(radius * Mathf.Sin(a)), 0, Mathf.RoundToInt(radius * Mathf.Cos(a)));
                field.Throw(this, Position + offset, now, 12 + Mathf.RoundToInt(1.8f * radius), port);
            }
            volleys++;
            SentrySupport.Cue(AntiTank ? "SD_MineATSalvo" : "SD_MineSalvo", Map, DrawPos);
        }

        internal void Close()
        {
            if (retractTick >= 0) return;
            retractTick = SDService.Tick;
            SentrySupport.Cue("SD_MineRetract", Map, DrawPos);
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            if (Spawned && volleys == 0) SentrySupport.FailCall(callId, "dispenser_destroyed_during_setup");
            base.DeSpawn(mode);
        }

        public override string GetInspectString() => retractTick >= 0 ? "Retracting"
            : volleys == 0 ? "Raising mine dispenser" : "Salvos fired " + volleys + " / " + Waves;

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (Spawned) SentryPresentation.DrawDispenser(this);
        }
    }
}
