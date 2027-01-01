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
        internal static ThingDef Device(StratagemKind kind) =>
            ThingDef.Named(kind switch {
                StratagemKind.MineAT => "SD_MineATDevice",
                StratagemKind.MineFire => "SD_MineFireDevice",
                StratagemKind.MineGas => "SD_MineGasDevice",
                _ => "SD_MineAPDevice"
            });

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
        public ushort PathFindCostFor(Pawn pawn) =>
            pawn?.Faction == Faction.OfPlayer && CanPress(pawn) ? (ushort)800 : (ushort)0;
        public CellRect GetOccupiedRect() => CellRect.SingleCell(Position);

        // The thing grid already includes every cell of a multicell hull.
        // Mech weight is independent of body size (notably the Apocriton).
        bool CanPress(Pawn pawn)
        {
            if (kind != StratagemKind.MineAT) return true;
            if (pawn.def.size.x > 1 || pawn.def.size.z > 1) return true;
            var weight = pawn.RaceProps.mechWeightClass;
            if (weight != null)
            {
                if (Heavy(weight)) return true;
                if (weight == MechWeightClassDefOf.Light || weight == MechWeightClassDefOf.Medium) return false;
            }
            return pawn.BodySize >= 2.5f;
        }

        internal static bool Heavy(MechWeightClassDef weight) => weight != null &&
            (weight == MechWeightClassDefOf.Heavy || weight == MechWeightClassDefOf.UltraHeavy);

        bool UnderPressure()
        {
            var things = Map.thingGrid.ThingsListAtFast(Position);
            for (int i = 0; i < things.Count; i++)
                if (things[i] is Pawn p && p.Spawned && !p.Dead && !p.Flying && CanPress(p)) return true;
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
                SentrySupport.Cue(kind == StratagemKind.MineAT ? "SD_MineATPressure" : "SD_MinePressure", Map, DrawPos);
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

        public override string GetInspectString() => (pressed
            ? kind == StratagemKind.MineGas ? "Pressed. Vents gas on release." : "Pressed. Explodes on release."
            : !Armed ? "Arming" : kind == StratagemKind.MineAT ? "Armed. Heavy units or damage trigger this mine."
            : kind == StratagemKind.MineGas ? "Armed. Avoid the plate and its gas." : "Armed. Avoid this cell.") + "\nDeactivates in "
            + Mathf.Max(0, expireTick - SDService.Tick).ToStringTicksToPeriod();

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (Spawned) SentryPresentation.DrawMine(this);
        }
    }
}
