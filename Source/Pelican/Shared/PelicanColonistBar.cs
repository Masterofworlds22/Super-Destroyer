using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    public sealed class ConceptPassengerBarContext
    {
        public Pawn Pawn;
        public Map Map;
        public Thing_ConceptPelican Aircraft;
        public ExpeditionFlight Flight;
    }

    // The native bar enumerates map FreeColonists and caravans. It does not
    // enumerate living CompTransporter contents or TravellingTransporters.
    // These entries reference the exact held passengers; no new Pawn, holder,
    // world registration, ticking path or cargo transfer is created here.
    public static class ConceptPassengerBar
    {
        static Game observedGame;
        static string signature;
        static Dictionary<Pawn, ConceptPassengerBarContext> contexts = new Dictionary<Pawn, ConceptPassengerBarContext>();

        public static ConceptPassengerBarContext[] Collect()
        {
            if (Current.Game == null) return new ConceptPassengerBarContext[0];
            var result = new Dictionary<Pawn, ConceptPassengerBarContext>();
            foreach (Map map in Find.Maps)
                foreach (Thing_ConceptPelican plane in ConceptPelicanService.AircraftOn(map).Where(p => !p.Complete))
                    foreach (Pawn pawn in plane.Aboard.Concat(plane.ClaimedPassengers))
                        Add(result, pawn, map, plane, plane.Flight);
            foreach (ExpeditionFlight flight in Find.WorldObjects.AllWorldObjects.OfType<ExpeditionFlight>())
            {
                Map map = flight.PendingDropMap ?? flight.PhysicalPickupMap ?? flight.SourceMap;
                if (map == null || !Find.Maps.Contains(map)) continue;
                foreach (Pawn pawn in flight.Passengers)
                    Add(result, pawn, map, null, flight);
            }
            return result.Values.OrderBy(c => c.Pawn.thingIDNumber).ToArray();
        }

        static void Add(Dictionary<Pawn, ConceptPassengerBarContext> result, Pawn pawn, Map map,
            Thing_ConceptPelican plane, ExpeditionFlight flight)
        {
            if (pawn == null || pawn.Spawned || !Thing_ConceptPelican.FreePlayerPawn(pawn) || result.ContainsKey(pawn)) return;
            result[pawn] = new ConceptPassengerBarContext { Pawn = pawn, Map = map, Aircraft = plane, Flight = flight };
        }

        internal static ConceptPassengerBarContext[] Refresh(ColonistBar bar)
        {
            ConceptPassengerBarContext[] found = Collect();
            string current = string.Join(";", found.Select(c => c.Pawn.thingIDNumber + ":" + c.Map.uniqueID + ":" + (c.Aircraft?.thingIDNumber ?? -1)));
            if (observedGame != Current.Game || current != signature)
            {
                observedGame = Current.Game; signature = current;
                bar.MarkColonistsDirty();
            }
            contexts = found.ToDictionary(c => c.Pawn);
            return found;
        }

        public static bool TryContext(Pawn pawn, out ConceptPassengerBarContext context)
        {
            context = null;
            return pawn != null && !pawn.Spawned && contexts.TryGetValue(pawn, out context);
        }

        public static void Inspect(ConceptPassengerBarContext context, bool jump)
        {
            Pawn pawn = context?.Pawn;
            if (pawn == null || pawn.Destroyed) return;
            Thing_ConceptPelican plane = ConceptPelicanService.AircraftFor(pawn);
            if (plane?.Spawned == true && !Find.WorldPawns.Contains(pawn))
            {
                if (Find.CurrentMap != plane.Map || Find.World.renderer.wantedMode != RimWorld.Planet.WorldRenderMode.None || jump)
                    ConceptUI.ShowMapAt(plane.Map, plane.DrawPos, 40f);
                Find.Selector.ClearSelection();
                Find.Selector.Select(pawn, false, false);
            }
            else
            {
                // Native Selector rejects world-owned pawns. Their ordinary
                // info card still inspects the real passenger and equipment.
                Find.WindowStack.Add(new Dialog_InfoCard(pawn));
                if (jump && context.Flight?.Spawned == true)
                    CameraJumper.TryJump(new GlobalTargetInfo(context.Flight));
            }
        }
    }

    [HarmonyPatch(typeof(ColonistBar), "CheckRecacheEntries")]
    public static class ConceptPassengerBarEntries
    {
        public sealed class RefreshState
        {
            public bool Rebuilt;
            public ConceptPassengerBarContext[] Passengers;
        }

        public static void Prefix(ColonistBar __instance, ref bool ___entriesDirty, out RefreshState __state)
        {
            ConceptPassengerBarContext[] found = ConceptPassengerBar.Refresh(__instance);
            __state = new RefreshState { Rebuilt = ___entriesDirty, Passengers = found };
        }

        public static void Postfix(RefreshState __state, List<ColonistBar.Entry> ___cachedEntries,
            List<int> ___cachedReorderableGroups, List<Vector2> ___cachedDrawLocs, ref float ___cachedScale,
            ColonistBarColonistDrawer ___drawer, ColonistBarDrawLocsFinder ___drawLocsFinder)
        {
            if (__state?.Rebuilt != true || !Find.PlaySettings.showColonistBar || __state.Passengers.Length == 0) return;
            bool added = false;
            foreach (ConceptPassengerBarContext context in __state.Passengers)
            {
                if (___cachedEntries.Any(e => e.pawn == context.Pawn)) continue;
                int index = ___cachedEntries.FindIndex(e => e.map == context.Map);
                int group = index >= 0 ? ___cachedEntries[index].group
                    : ___cachedEntries.Count == 0 ? 0 : ___cachedEntries.Max(e => e.group) + 1;
                // A previously empty map contributes one null placeholder.
                // Replace it, then keep all passengers in that same map group.
                ___cachedEntries.RemoveAll(e => e.group == group && e.pawn == null);
                int end = ___cachedEntries.FindLastIndex(e => e.group == group);
                ___cachedEntries.Insert(end >= 0 ? end + 1 : ___cachedEntries.Count,
                    new ColonistBar.Entry(context.Pawn, context.Map, group));
                added = true;
            }
            if (!added) return;
            ___cachedReorderableGroups.Clear();
            for (int i = 0; i < ___cachedEntries.Count; i++) ___cachedReorderableGroups.Add(-1);
            ___drawer.Notify_RecachedEntries();
            ___drawLocsFinder.CalculateDrawLocs(___cachedDrawLocs, out ___cachedScale,
                ___cachedEntries.Count == 0 ? 0 : ___cachedEntries.Max(e => e.group) + 1);
        }
    }

    [HarmonyPatch(typeof(ColonistBarColonistDrawer), "HandleClicks")]
    public static class ConceptPassengerBarClicks
    {
        public static bool Prefix(Rect __0, Pawn __1, ref bool __3)
        {
            Event ev = Event.current;
            if (ev == null || ev.type != EventType.MouseDown || ev.button != 0 || !__0.Contains(ev.mousePosition)
                || !ConceptPassengerBar.TryContext(__1, out ConceptPassengerBarContext context)) return true;
            __3 = false;
            ConceptPassengerBar.Inspect(context, ev.clickCount >= 2);
            ev.Use();
            return false;
        }
    }
}
