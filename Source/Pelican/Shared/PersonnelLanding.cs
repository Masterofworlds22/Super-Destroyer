using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    // The selected disk is a targeting region, not an assumed walkable center.
    // Planning deliberately admits destructive impacts on pawns/buildings and
    // thin roofs. Placement after that physical impact is a separate predicate.
    internal static class PersonnelLanding
    {
        internal const float Radius = 8f;
        internal const int AutomaticSpacingSquared = 4, SearchBudget = 20000;

        internal static bool CanTarget(Map map, IntVec3 cell, out string reason)
        {
            reason = null;
            if (map == null || cell.y != 0 || !cell.InBounds(map)) reason = "The personnel landing cell must be on the map's ground grid.";
            else
            {
                RoofDef roof = cell.GetRoof(map);
                TerrainDef terrain = cell.GetTerrain(map);
                if (roof?.isThickRoof == true) reason = "Personnel Hellpods cannot penetrate thick mountain roofing.";
                else if (terrain == null || terrain.passability == Traversability.Impassable)
                    reason = "Personnel Hellpods need passable underlying terrain.";
                // Native TerrainDef.IsWater is the Water tag; ShallowWater is
                // the actual Core affordance, not a label/name substring. This
                // also excludes passable chest-deep water while allowing safe
                // shallow water and a real bridge/floor above deeper water.
                else if (terrain.IsWater && !(terrain.affordances?.Any(a => a?.defName == "ShallowWater") ?? false))
                    reason = "Personnel Hellpods cannot deploy into deep water.";
            }
            return reason == null;
        }

        internal static List<IntVec3> Candidates(Map map, IntVec3 center)
            => map == null || !center.InBounds(map) ? new List<IntVec3>()
                : GenRadial.RadialCellsAround(center, Radius, true).Where(c => CanTarget(map, c, out _)).ToList();

        internal static bool CanPlan(Map map, IntVec3 center, int count, out string reason)
        {
            reason = null;
            if (count < 1 || count > 4) reason = "Choose one to four original passengers.";
            else if (map == null || !center.InBounds(map)) reason = "Choose a general drop region inside the map.";
            else if (Candidates(map, center).Count < count)
                reason = "The drop region has too few distinct cells without thick roofs or unsafe terrain.";
            return reason == null;
        }

        internal static bool ValidateChosen(Map map, IntVec3 center, IReadOnlyList<IntVec3> cells, int count, out string reason)
        {
            reason = null;
            if (!CanPlan(map, center, count, out reason)) return false;
            if (cells == null || cells.Count != count) reason = "Mark exactly one landing cell for each passenger still aboard.";
            else if (cells.Distinct().Count() != count) reason = "Personnel pods need distinct one-cell landing locations.";
            else
            {
                foreach (IntVec3 cell in cells)
                {
                    if ((cell - center).LengthHorizontalSquared > Radius * Radius)
                    { reason = "Every marked landing cell must be inside the selected eight-tile region."; break; }
                    if (!CanTarget(map, cell, out reason)) break;
                }
            }
            return reason == null;
        }

        internal static bool TryRandomPlan(Map map, IntVec3 center, int count, out List<IntVec3> cells, out string reason)
        {
            cells = new List<IntVec3>();
            if (!CanPlan(map, center, count, out reason)) return false;
            List<IntVec3> candidates = Candidates(map, center);
            // Uniform Fisher-Yates over the valid grid area. This happens only
            // when committing/requesting a plan, never on draw, UI validation or
            // load. There is no cardinal-order or nearest-cell preference.
            for (int i = candidates.Count - 1; i > 0; i--)
            {
                int j = Rand.Range(0, i + 1);
                IntVec3 swap = candidates[i]; candidates[i] = candidates[j]; candidates[j] = swap;
            }
            int budget = SearchBudget;
            if (PickSpaced(candidates, 0, count, cells, ref budget)) return true;
            cells.Clear();
            reason = "The region has no automatic spaced plan within the bounded search; mark distinct cells manually or choose another region.";
            return false;
        }

        static bool PickSpaced(List<IntVec3> candidates, int start, int count, List<IntVec3> chosen, ref int budget)
        {
            if (chosen.Count == count) return true;
            int remaining = count - chosen.Count;
            for (int i = start; i <= candidates.Count - remaining; i++)
            {
                if (--budget < 0) return false;
                IntVec3 candidate = candidates[i];
                if (chosen.Any(c => (c - candidate).LengthHorizontalSquared < AutomaticSpacingSquared)) continue;
                chosen.Add(candidate);
                if (PickSpaced(candidates, i + 1, count, chosen, ref budget)) return true;
                chosen.RemoveAt(chosen.Count - 1);
            }
            return false;
        }

        // Only the fresh blocking yield of this exact impact is eligible. A
        // spawned-position move retains the native map owner and exact Thing
        // object throughout; it cannot split/merge a stack or leave it unowned.
        internal static bool TryRelocateImpactDebris(Thing item, Map map, IntVec3 origin,
            HashSet<IntVec3> reservedPodCells, out string reason)
        {
            reason = null;
            if (item == null || item.Destroyed || !item.Spawned || item.Map != map || item.Position != origin)
            { reason = "The newly created blocking item is no longer at this impact cell."; return false; }
            if (item is Pawn || item is Corpse || item is IThingHolder || item.def.category != ThingCategory.Item
                || item.def.AffectsRegions || item.def.size.x != 1 || item.def.size.z != 1)
            { reason = "This newly created blocker is not a supported one-cell non-holder item; it was preserved in place."; return false; }
            if (StoreUtility.GetSlotGroup(origin, map) != null)
            { reason = "New blocking debris occupies storage; automatic relocation leaves this ownership edge unchanged."; return false; }

            IntVec3 destination = IntVec3.Invalid;
            foreach (IntVec3 candidate in GenRadial.RadialCellsAround(origin, Radius, true))
            {
                if (candidate == origin || reservedPodCells.Contains(candidate) || !candidate.InBounds(map)
                    || (candidate - origin).LengthHorizontalSquared > Radius * Radius
                    || !CanTarget(map, candidate, out _) || candidate.Roofed(map) || !candidate.Standable(map)
                    || StoreUtility.GetSlotGroup(candidate, map) != null
                    || candidate.GetThingList(map).Any(t => !(t is Filth) && !(t is Mote))) continue;
                destination = candidate; break;
            }
            if (!destination.IsValid)
            { reason = "No empty debris location exists within eight tiles outside the reserved pod cells; the original item remains in place."; return false; }

            int originalId = item.thingIDNumber, originalStack = item.stackCount, originalHp = item.HitPoints;
            Room originalRoom = origin.GetRoom(map), destinationRoom = destination.GetRoom(map);
            try
            {
                // Native Position updates grid, cover, region listers and mesh.
                // Unlike DeSpawn/Spawn, this preserves continuous map custody.
                item.Position = destination;
                RefreshMovedItem(map, item, origin, destination, originalRoom, destinationRoom);
                if (item.Destroyed || !item.Spawned || item.Map != map || item.Position != destination
                    || item.thingIDNumber != originalId || item.stackCount != originalStack || item.HitPoints != originalHp)
                    throw new InvalidOperationException("Native debris identity/state changed during relocation.");
                return true;
            }
            catch (Exception error)
            {
                // A failed ordinary move never deliberately despawns, copies,
                // damages or destroys the item. Restore its original cell and
                // caches before retaining passenger custody for recovery.
                bool restored = false;
                try
                {
                    if (!item.Destroyed && item.Spawned && item.Map == map)
                    {
                        item.Position = origin;
                        RefreshMovedItem(map, item, destination, origin, destinationRoom, originalRoom);
                        restored = item.Position == origin && item.thingIDNumber == originalId
                            && item.stackCount == originalStack && item.HitPoints == originalHp;
                    }
                }
                catch (Exception restoreError)
                {
                    reason = "Debris relocation and cache restoration failed; the original item was not deliberately removed: " + restoreError.Message;
                    return false;
                }
                reason = (restored ? "Debris relocation failed; the exact item was restored to its original cell: "
                    : "Debris relocation failed; verify the original map-owned item before retrying: ") + error.Message;
                return false;
            }
        }

        static void RefreshMovedItem(Map map, Thing item, IntVec3 source, IntVec3 destination, Room oldRoom, Room newRoom)
        {
            // Native Position omits these path costs (chunks add42). Explicit
            // room invalidation also prevents stale beauty/cleanliness stats.
            map.pathing.RecalculatePerceivedPathCostAt(source);
            map.pathing.RecalculatePerceivedPathCostAt(destination);
            oldRoom?.Notify_ContainedThingSpawnedOrDespawned(item);
            if (newRoom != oldRoom) newRoom?.Notify_ContainedThingSpawnedOrDespawned(item);
        }
    }
}
