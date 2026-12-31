using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed class Building_SDMine : Building, IPathFindCostProvider
    {
        public const int ArmDelay = 30;
        public int armTick, expireTick, callId;
        public StratagemKind kind;
        public bool pressed;
        public Pawn owner;
        public bool Armed => Spawned && SDService.Tick >= armTick && SDService.Tick < expireTick;
        internal bool Engaged => pressed || (Armed && UnderPressure());
        internal static ThingDef Device(StratagemKind kind) => ThingDef.Named("SD_MineAPDevice");

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref owner, "operator");
            Scribe_Values.Look(ref kind, "mineType");
            Scribe_Values.Look(ref armTick, "arm");
            Scribe_Values.Look(ref expireTick, "expiry");
            Scribe_Values.Look(ref callId, "field");
            Scribe_Values.Look(ref pressed, "pressed");
        }

        // A path preference for colonists, never a friendly fire exemption.
        public ushort PathFindCostFor(Pawn pawn) => pawn?.Faction == Faction.OfPlayer ? (ushort)800 : (ushort)0;
        public CellRect GetOccupiedRect() => CellRect.SingleCell(Position);

        bool UnderPressure()
        {
            var things = Map.thingGrid.ThingsListAtFast(Position);
            for (int i = 0; i < things.Count; i++)
                if (things[i] is Pawn p && p.Spawned && !p.Dead && !p.Flying) return true;
            return false;
        }

        protected override void Tick()
        {
            base.Tick();
            if (!Spawned) return;
            int now = SDService.Tick;
            if (now >= expireTick) { Destroy(DestroyMode.Vanish); return; }
            if (now < armTick) return;
            if (UnderPressure())
            {
                if (pressed) return;
                pressed = true;
                SentrySupport.Cue("SD_MinePressure", Map, DrawPos);
            }
            else if (pressed) Map.GetComponent<MapComponent_SDMinefields>().Trigger(this);
        }

        public override void PreApplyDamage(ref DamageInfo dinfo, out bool absorbed)
        {
            base.PreApplyDamage(ref dinfo, out absorbed);
            if (absorbed || !Armed || !dinfo.Def.harmsHealth || dinfo.Amount <= 0) return;
            absorbed = true;
            Map.GetComponent<MapComponent_SDMinefields>().Trigger(this);
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (var g in base.GetGizmos()) yield return g;
            if (!Spawned || Faction != Faction.OfPlayer) yield break;
            yield return new Command_Action {
                defaultLabel = "Disarm field",
                defaultDesc = "Recall all unused mines from this dispenser. Pressed mines and triggered charges stay live.",
                icon = SDCommands.Icon(kind), groupKey = callId,
                action = () => { if (Spawned) Map.GetComponent<MapComponent_SDMinefields>().Disarm(callId, kind); }
            };
        }

        public override string GetInspectString() => (pressed ? "Pressed. Explodes on release."
            : Armed ? "Armed. Avoid this cell." : "Arming") + "\nDeactivates in "
            + Mathf.Max(0, expireTick - SDService.Tick).ToStringTicksToPeriod();

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (Spawned) SentryPresentation.DrawMine(this);
        }
    }
}
