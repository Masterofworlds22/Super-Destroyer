using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace SuperDestroyer
{
    public sealed class SDContractSelectionSnapshot
    {
        public readonly Pawn[] pawns;
        public readonly bool requiresOrderReview;
        internal SDContractSelectionSnapshot(Pawn[] pawns, bool review) { this.pawns = pawns; requiresOrderReview = review; }
    }

    public static class SDContractSelection
    {
        static readonly object sync = new object();
        static readonly HashSet<int> batchIds = new HashSet<int>();
        static long clearGeneration;
        internal sealed class BatchState { internal int[] before; internal long generation; }
        // Pinned Selector.SelectInternal appends individual selections. Read
        // its actual backing order; SelectedPawns is a shared scratch list.
        static Pawn[] Selected() => Find.Selector?.SelectedObjectsListForReading.OfType<Pawn>().Distinct().ToArray() ?? Array.Empty<Pawn>();
        public static SDContractSelectionSnapshot Snapshot()
        {
            Pawn[] selected = Selected();
            lock (sync)
            {
                batchIds.IntersectWith(selected.Select(p => p.thingIDNumber));
                return new SDContractSelectionSnapshot(selected, selected.Count(p => batchIds.Contains(p.thingIDNumber)) > 1);
            }
        }
        public static void Reset() { lock (sync) { batchIds.Clear(); clearGeneration++; } }
        internal static BatchState BeforeBatch()
        {
            int[] before = Selected().Select(p => p.thingIDNumber).ToArray();
            lock (sync) return new BatchState { before = before, generation = clearGeneration };
        }
        internal static void AfterBatch(BatchState before)
        {
            int[] selected = Selected().Select(p => p.thingIDNumber).ToArray();
            lock (sync)
            {
                // A non-Shift native drag clears and re-adds even the same
                // pawns. Its resulting order is a batch, not prior click order.
                int[] added = before == null || before.generation != clearGeneration ? selected : selected.Except(before.before).ToArray();
                if (added.Length > 1) foreach (int id in added) batchIds.Add(id);
            }
        }
        internal static void Deselected(object selected) { if (selected is Pawn pawn) lock (sync) batchIds.Remove(pawn.thingIDNumber); }
    }

    [HarmonyPatch]
    static class SDContractBatchSelection
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            string[] names = { "SelectInsideDragBox", "SelectAllMatchingObjectUnderMouseOnScreen" };
            MethodInfo[] methods = typeof(Selector).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
                .Where(m => names.Contains(m.Name)).ToArray();
            if (methods.Length != 2) throw new MissingMethodException("Pinned native selection batch boundaries changed.");
            return methods;
        }
        static void Prefix(out SDContractSelection.BatchState __state) => __state = SDContractSelection.BeforeBatch();
        static void Postfix(SDContractSelection.BatchState __state) => SDContractSelection.AfterBatch(__state);
    }
    [HarmonyPatch(typeof(Selector), nameof(Selector.ClearSelection))]
    static class SDContractSelectionCleared { static void Postfix() => SDContractSelection.Reset(); }
    [HarmonyPatch(typeof(Selector), nameof(Selector.Deselect))]
    static class SDContractSelectionRemoved { static void Postfix(object obj) => SDContractSelection.Deselected(obj); }

    public static class SDContractAccess
    {
        public static bool RequestSelection(Thing table, Pawn anchor = null)
        {
            SDContractSelectionSnapshot selected = SDContractSelection.Snapshot();
            List<Pawn> pawns = anchor == null || selected.pawns.Contains(anchor)
                ? selected.pawns.ToList() : new List<Pawn> { anchor };
            return RequestGroupSelection(table, pawns, selected.requiresOrderReview);
        }
        // Native multi-select menus capture their actual cohort when opened.
        // Keep that cohort if selection changes before the menu action is used.
        public static bool RequestGroupSelection(Thing table, IEnumerable<Pawn> selectedPawns, bool requiresOrderReview)
        {
            List<Pawn> pawns = selectedPawns?.Where(p => p != null).Distinct().ToList() ?? new List<Pawn>();
            if (pawns.Count == 0) { SDService.Reject("Select one to four operators."); return false; }
            if (pawns.Count > 4) { SDService.Reject("A table session has four operator stations. Select at most four pawns."); return false; }
            GameComponent_SD registry = SDService.Registry;
            if (registry == null) { SDService.Reject("The contract registry is unavailable."); return false; }
            foreach (Pawn pawn in pawns)
                if (!registry.CanQueueContract(pawn, out string reason)) { SDService.Reject(pawn.LabelShort + ": " + reason); return false; }
            if (requiresOrderReview && pawns.Count > 1)
            {
                if (!Find.WindowStack.Windows.OfType<Dialog_SDContractIntake>().Any(w => ReferenceEquals(w.ContractTable, table)))
                    Find.WindowStack.Add(new Dialog_SDContractIntake(table, pawns, ordered => Open(table, ordered)));
                return true;
            }
            return Open(table, pawns);
        }
        public static bool Open(Thing table, IEnumerable<Pawn> orderedPawns)
        {
            if (!ContractTableSessions.TryJoin(table, orderedPawns, out ContractTableSession session, out string reason))
            { SDService.Reject(reason); return false; }
            foreach (Dialog_SDContract stale in Find.WindowStack.Windows.OfType<Dialog_SDContract>()
                .Where(w => ReferenceEquals(w.ContractTable, table) && (w.Session == null || w.Session.Closed)).ToArray())
                stale.Close();
            if (!Find.WindowStack.Windows.OfType<Dialog_SDContract>().Any(w => ReferenceEquals(w.Session, session)))
                Find.WindowStack.Add(new Dialog_SDContract(session));
            return true;
        }
        public static bool ShowGroupCommandFor(Pawn pawn)
        {
            Pawn[] selected = SDContractSelection.Snapshot().pawns;
            return selected.Length > 0 && ReferenceEquals(selected[0], pawn);
        }
        public static Gizmo GroupCommand(Pawn pawn)
        {
            var command = new Command_Action
            {
                defaultLabel = "Plan loadouts",
                defaultDesc = "Use a powered Galactic War table with up to four selected operators. Click selection keeps its order; a group selected by dragging can review the order before approaching.",
                icon = SDCommands.Icon(StratagemKind.Activate),
                action = () =>
                {
                    List<Thing> tables = Tables(pawn);
                    if (tables.Count == 0) { SDService.Reject("A powered Galactic War table is required."); return; }
                    if (tables.Count == 1) { RequestSelection(tables[0], pawn); return; }
                    Find.WindowStack.Add(new FloatMenu(tables.Select(t => new FloatMenuOption(t.LabelCap + " (" + t.Position.x + ", " + t.Position.z + ")", () => RequestSelection(t, pawn))).ToList()) { forcePause = false });
                }
            };
            if (!SDService.Capable(pawn)) command.Disable("A capable operator is required.");
            else if (SDContractSelection.Snapshot().pawns.Length > 4) command.Disable("Select at most four operators.");
            else if (Tables(pawn).Count == 0) command.Disable("A powered Galactic War table is required.");
            return command;
        }
        static List<Thing> Tables(Pawn pawn) => pawn?.Map?.listerThings.AllThings.Where(SDService.ContractTablePowered)
            .OrderBy(t => t.Position.DistanceToSquared(pawn.Position)).ThenBy(t => t.thingIDNumber).ToList() ?? new List<Thing>();
    }
}
