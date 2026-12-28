using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    // A terminal logistics state does not take custody of casualties. Native
    // map/quest/capture/death processing still owns every original pawn/item.
    public static class ExpeditionLoss
    {
        public static GameComponent_ConceptExpeditionLoss State
            => Current.Game?.GetComponent<GameComponent_ConceptExpeditionLoss>();

        public static bool IsHostileDeployment(ExpeditionFlight flight)
        {
            Map map = flight?.DestinationMap;
            return flight?.Spawned == true && !flight.IsReturning && map != null
                && flight.DeploymentMap == map && flight.SourceMap != map
                && (!Find.Maps.Contains(map) || !map.IsPlayerHome)
                && flight.HostileExpedition;
        }

        static bool HasReleasedCrew(ExpeditionFlight flight)
            => !flight.HasTransitCargo && flight.Crew.Count > 0
                && (flight.Phase == ExpeditionPhase.OnExpedition || flight.Phase == ExpeditionPhase.Lost
                    || ((flight.Phase == ExpeditionPhase.Descending || flight.Phase == ExpeditionPhase.RecoveryHold)
                        && flight.Crew.All(p => p == null || p.Destroyed || p.Dead || p.MapHeld == flight.DestinationMap)));

        public static bool CanOperate(Pawn pawn)
            => pawn != null && !pawn.Destroyed && !pawn.Dead && !pawn.Downed
                && pawn.Faction == Faction.OfPlayer && !pawn.IsPrisoner && pawn.HostFaction == null;

        internal static void Remember(ExpeditionFlight flight)
        {
            if (!IsHostileDeployment(flight) || flight.HasTransitCargo) return;
            State?.Remember(flight.DestinationMap, flight.Crew);
        }

        public static void Check(ExpeditionFlight flight)
        {
            if (flight == null || flight.IsTerminal || flight.IsReturning || flight.HasTransitCargo) return;
            if (!IsHostileDeployment(flight) || !HasReleasedCrew(flight)) return;
            // Do not race the final pod's emergence callback. If all real pawns
            // died during emergence, its visual can still complete without
            // NotifyPawnLanded moving the flight out of Descending.
            if (PersonnelPods.LiveFor(flight).Any(p => !p.Released || !p.Complete)) return;
            if (!Find.Maps.Contains(flight.DestinationMap))
                flight.MarkLost("The destination map was removed by native encounter processing.");
            else if (!flight.Crew.Any(CanOperate))
                flight.MarkLost("No free, conscious expedition crew remain. Casualties remain subject to native capture and map cleanup.");
        }

        public static bool SuppressEmptyHomeRescue(StorytellerComp_Triggered component, Pawn affected)
        {
            if ((component?.props as StorytellerCompProperties_Triggered)?.incident?.defName != "StrangerInBlackJoin"
                || affected == null || Current.Game == null || Find.World == null) return false;
            ExpeditionFlight flight = Find.WorldObjects.AllWorldObjects.OfType<ExpeditionFlight>()
                .FirstOrDefault(f => IsHostileDeployment(f) && HasReleasedCrew(f) && f.Crew.Contains(affected)
                    && affected.MapHeld == f.DestinationMap);
            // A lost flight is retired after its short terminal display. This
            // non-owning saved record still recognizes later native casualty
            // events while its actual squad remains on that hostile map.
            if (flight == null && State?.Matches(affected) != true) return false;
            // Core's trigger is global and chooses AnyPlayerHomeMap even when
            // that home is empty. Keep its normal behavior if any living free
            // colonist is actually at home and might need this rescue.
            return !Find.Maps.Any(map => map.IsPlayerHome && map.mapPawns.FreeColonists
                .Any(p => p != null && !p.Destroyed && !p.Dead && !p.IsPrisoner && p.HostFaction == null));
        }
    }

    public sealed class ConceptExpeditionLossRecord : IExposable
    {
        public Map map;
        public List<Pawn> crew = new List<Pawn>();
        public bool Matches(Pawn pawn)
            => pawn != null && map != null && Find.Maps.Contains(map)
                && pawn.MapHeld == map && crew.Contains(pawn);
        public void ExposeData()
        {
            Scribe_References.Look(ref map, "map");
            Scribe_Collections.Look(ref crew, "crew", LookMode.Reference);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) crew = crew ?? new List<Pawn>();
        }
    }

    public sealed class GameComponent_ConceptExpeditionLoss : GameComponent
    {
        List<ConceptExpeditionLossRecord> records = new List<ConceptExpeditionLossRecord>();
        public IReadOnlyList<ConceptExpeditionLossRecord> Records => records;
        public GameComponent_ConceptExpeditionLoss(Game game) { }
        public override void ExposeData()
        {
            Scribe_Collections.Look(ref records, "sdpcExpeditionCasualtyMaps", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) records = records ?? new List<ConceptExpeditionLossRecord>();
        }
        public override void GameComponentTick()
        {
            if (Find.TickManager.TicksGame % 250 == 0) Prune();
        }
        public void Remember(Map map, IEnumerable<Pawn> crew)
        {
            Prune();
            if (map == null || !Find.Maps.Contains(map)) return;
            ConceptExpeditionLossRecord record = records.FirstOrDefault(r => r.map == map);
            if (record == null) { record = new ConceptExpeditionLossRecord { map = map }; records.Add(record); }
            // References identify original casualties; this component never
            // owns, ticks, spawns, captures or transfers a pawn or an item.
            foreach (Pawn pawn in crew.Where(p => p != null && !p.Destroyed))
                if (!record.crew.Contains(pawn)) record.crew.Add(pawn);
        }
        public bool Matches(Pawn pawn)
            => records.Any(r => r != null && r.Matches(pawn));
        public void Prune()
        {
            // This is not permanent mission history: at most one record per
            // existing map, containing only its remaining living player crew.
            foreach (ConceptExpeditionLossRecord record in records.ToArray())
            {
                if (record?.map == null || !Find.Maps.Contains(record.map)) { records.Remove(record); continue; }
                record.crew.RemoveAll(p => p == null || p.Destroyed || p.Dead
                    || p.Faction != Faction.OfPlayer || p.MapHeld != record.map);
                if (record.crew.Count == 0) records.Remove(record);
            }
        }
    }

    [HarmonyPatch(typeof(StorytellerComp_Triggered), nameof(StorytellerComp_Triggered.Notify_PawnEvent))]
    static class ConceptExpeditionEmptyHomeRescue
    {
        // No Storyteller/GameEnder suppression outside this one triggered
        // incident and this expedition's already-released hostile-map crew.
        static bool Prefix(StorytellerComp_Triggered __instance, Pawn __0)
            => !ExpeditionLoss.SuppressEmptyHomeRescue(__instance, __0);
    }
}
