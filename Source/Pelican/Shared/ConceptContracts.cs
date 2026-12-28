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
    public sealed class PelicanConceptMod : Mod
    {
        internal static ModContentPack OwningContent { get; private set; }
        public PelicanConceptMod(ModContentPack content) : base(content)
        {
            if (content == null || !string.Equals(content.PackageIdPlayerFacing, "superdestroyer.prototype", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("This Pelican module is included in Super Destroyer. Disable the old standalone Pelican Expeditions mod and load the integrated Super Destroyer package.");
            if (LoadedModManager.RunningModsListForReading.Any(m => string.Equals(m.PackageIdPlayerFacing, "superdestroyer.pelicanconcept", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Pelican Expeditions is included in Super Destroyer. Disable the old standalone Pelican Expeditions mod before loading this package.");
            OwningContent = content;
            new Harmony("superdestroyer.pelicanconcept").PatchAll(typeof(PelicanConceptMod).Assembly);
        }
    }

    // This opt-in bridge keeps the released contract schema unchanged. It owns
    // expedition-specific clock grants and presentation, not new paid resources.
    public sealed partial class GameComponent_ConceptContracts : GameComponent
    {
        public int mainId = -1, originalExpiry = -1, originalOperational = -1, originalSlot = -1, originalTile = -1;
        public int entryTick = -1, supportDeadline = -1, returnEntryTick = -1, returnDepartureTick = -1;
        public Map home, destination;
        public MapParent destinationParent;
        public int destinationTile = -1;
        public List<int> escortIds = new List<int>();
        public List<int> pendingEscortArrivalIds = new List<int>();
        public List<int> unpresentedShipIds = new List<int>();
        public int arrivalPresentationSchema, arrivalDelayRemaining = ConceptContracts.ArrivalDelayTicks, arrivalVisualTick = -1;
        public bool legacyArrivalPresented;
        public bool mainArrivalMessagePending;
        public bool missionOpen, arrivalGranted, returning, homePresentation;
        public ContractState originalState;
        ContractRecord homeVisual;
        public ConceptDropDraft dropDraft;
        public GameComponent_ConceptContracts(Game game) { }
        public override void FinalizeInit()
        {
            base.FinalizeInit();
            ConceptPelicanService.RefreshAircraftDefs();
        }
        public override void ExposeData()
        {
            Scribe_Values.Look(ref mainId, "mainId", -1);
            Scribe_Values.Look(ref originalExpiry, "originalExpiry", -1); Scribe_Values.Look(ref originalOperational, "originalOperational", -1);
            Scribe_Values.Look(ref originalSlot, "originalSlot", -1); Scribe_Values.Look(ref originalTile, "originalTile", -1);
            Scribe_Values.Look(ref originalState, "originalState");
            Scribe_Values.Look(ref entryTick, "entryTick", -1); Scribe_Values.Look(ref supportDeadline, "supportDeadline", -1);
            Scribe_Values.Look(ref returnEntryTick, "returnEntryTick", -1); Scribe_Values.Look(ref returnDepartureTick, "returnDepartureTick", -1);
            Scribe_References.Look(ref home, "home"); Scribe_References.Look(ref destination, "destination");
            Scribe_References.Look(ref destinationParent, "destinationParent");
            Scribe_Values.Look(ref destinationTile, "destinationTile", -1);
            Scribe_Collections.Look(ref escortIds, "escortIds", LookMode.Value);
            // Legacy saves have already consumed their presentation and default
            // to an empty queue. New saves can retain an unheard arrival through
            // destination generation without re-granting its contract term.
            Scribe_Collections.Look(ref pendingEscortArrivalIds, "pendingEscortArrivalIds", LookMode.Value);
            Scribe_Values.Look(ref mainArrivalMessagePending, "mainArrivalMessagePending");
            Scribe_Collections.Look(ref unpresentedShipIds, "unpresentedShipIds", LookMode.Value);
            Scribe_Values.Look(ref arrivalPresentationSchema, "arrivalPresentationSchema");
            Scribe_Values.Look(ref arrivalDelayRemaining, "arrivalDelayRemaining", ConceptContracts.ArrivalDelayTicks);
            Scribe_Values.Look(ref arrivalVisualTick, "arrivalVisualTick", -1);
            Scribe_Values.Look(ref legacyArrivalPresented, "legacyArrivalPresented");
            Scribe_Values.Look(ref missionOpen, "missionOpen"); Scribe_Values.Look(ref arrivalGranted, "arrivalGranted");
            Scribe_Values.Look(ref returning, "returning"); Scribe_Values.Look(ref homePresentation, "homePresentation");
            Scribe_Deep.Look(ref dropDraft, "dropPlannerDraft");
            ExposePhysicalPresentation();
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                escortIds = escortIds ?? new List<int>();
                pendingEscortArrivalIds = pendingEscortArrivalIds ?? new List<int>(); homeVisual = null;
                unpresentedShipIds = unpresentedShipIds ?? new List<int>();
                if (destinationParent == null) destinationParent = destination?.Parent;
                if (destinationTile < 0 && destinationParent != null) destinationTile = destinationParent.Tile;
                if (arrivalPresentationSchema == 0)
                {
                    // Older already-heard arrivals retain their exact prior
                    // visibility/ingress. Only genuinely pending presentation
                    // adopts the new delay; no old cue is reconstructed.
                    legacyArrivalPresented = arrivalGranted && !mainArrivalMessagePending && pendingEscortArrivalIds.Count == 0;
                    arrivalVisualTick = legacyArrivalPresented ? Mathf.Max(0, entryTick) : -1;
                    arrivalDelayRemaining = legacyArrivalPresented ? 0 : ConceptContracts.ArrivalDelayTicks;
                    arrivalPresentationSchema = 1;
                    if (arrivalGranted && !legacyArrivalPresented)
                        foreach (int id in new[] { mainId }.Concat(escortIds))
                            if (!unpresentedShipIds.Contains(id)) unpresentedShipIds.Add(id);
                }
            }
        }
        public override void GameComponentUpdate()
        {
            ConceptUI.Update();
            ConceptContracts.FlushArrivalPresentation();
        }
        public override void GameComponentTick() => ConceptContracts.TickArrivalPresentation();
        public ContractRecord HomeVisual
        {
            get
            {
                ContractRecord main = SDService.Registry?.GetContract(mainId);
                if (main == null) return null;
                if (homeVisual == null) homeVisual = new ContractRecord();
                homeVisual.id = mainId; homeVisual.owner = main.owner; homeVisual.shipName = main.shipName;
                homeVisual.map = home; homeVisual.orbitSlot = 0; homeVisual.state = ContractState.Operational;
                homeVisual.operationalTick = Mathf.Max(0, originalOperational); homeVisual.departureTick = -1;
                return homeVisual;
            }
        }
    }

    public static partial class ConceptContracts
    {
        public const int ArrivalDelayTicks = 120, IngressTicks = ShipThrust.ArrivalTicks, SupportTicks = 20000, ExtractionTicks = 5000, HomeDepartureTicks = 480;
        internal const int CoastingArrivalSchema = 2;
        public static GameComponent_ConceptContracts State => Current.Game?.GetComponent<GameComponent_ConceptContracts>();
        public static int MainContractId => State?.mainId ?? -1;
        public static int SupportDeadline => State?.supportDeadline ?? -1;
        public static int GraceDeadline => SupportDeadline < 0 ? -1 : SupportDeadline + ExtractionTicks;
        public static bool ArrivalGranted => State?.arrivalGranted == true;
        public static IReadOnlyList<int> EscortContractIds => State?.escortIds ?? new List<int>();
        static bool LiveCall(int id) => SDService.Registry.GetContract(id)?.fleetOrderId > 0 || SDService.Registry.calls.Any(c => c.contractId == id && c.kind != StratagemKind.Pelican
            && c.phase != CallPhase.Complete && c.phase != CallPhase.Cancelled);

        public static bool PrepareOutbound(Pawn caller, List<Pawn> crew, Map source, Map destination, out string reason)
            => PrepareOutbound(caller, crew, source, destination?.Parent, out reason);

        public static bool PrepareOutbound(Pawn caller, List<Pawn> crew, Map source, MapParent destination, out string reason)
        {
            reason = null;
            GameComponent_SD registry = SDService.Registry;
            GameComponent_ConceptContracts s = State;
            ContractRecord main = registry?.Active(caller);
            if (s == null || registry == null) reason = "Expedition components are unavailable.";
            else if (s.missionOpen) reason = "Finish the existing expedition first.";
            else if (main == null || main.state != ContractState.Operational || main.map != source || SDService.Tick >= main.expiryTick)
                reason = "The caller needs an operational destroyer on this map.";
            else if (source == null || destination == null || source.Parent == destination || !Find.Maps.Contains(source)
                || !destination.Spawned || !destination.Tile.Valid || source.Tile == destination.Tile)
                reason = "Choose a different available world destination.";
            else if (source.Tile.Layer != Find.WorldGrid.Surface || destination.Tile.Layer != Find.WorldGrid.Surface) reason = "Expeditions support surface destinations only.";
            else if (LiveCall(main.id)) reason = "Wait for the caller's committed stratagems to finish before departing.";
            if (reason != null) return false;
            List<int> escorts=SelectEscortIds(caller,crew,source,out List<int> activeIds,out reason);
            if(escorts==null)return false;
            if (registry.Capacity(destination.Tile) + 1 + escorts.Count > 4) { reason = "Destination has insufficient destroyer capacity."; return false; }
            s.mainId = main.id; s.originalExpiry = main.expiryTick; s.originalOperational = main.operationalTick;
            s.originalState = main.state; s.originalSlot = main.orbitSlot; s.originalTile = main.tile;
            s.home = source; s.destinationParent = destination; s.destinationTile = destination.Tile;
            s.destination = destination.Map; s.escortIds = escorts; CaptureActiveFleet(main,activeIds);
            s.entryTick = s.supportDeadline = s.returnEntryTick = s.returnDepartureTick = -1;
            s.missionOpen = true; s.arrivalGranted = s.returning = s.homePresentation = false;
            s.pendingEscortArrivalIds.Clear(); s.mainArrivalMessagePending = false;
            s.arrivalPresentationSchema = 1; s.arrivalDelayRemaining = ArrivalDelayTicks; s.arrivalVisualTick = -1; s.legacyArrivalPresented = false;
            // Incoming is noncombat and has no running operational expiry. The
            // still-loaded source map keeps the frozen registry's map fence valid.
            SuspendActiveFleet(); RouteActiveFleet(destination.Tile);
            return true;
        }
        public static void CancelOutbound()
        {
            GameComponent_ConceptContracts s = State;
            ContractRecord main = SDService.Registry?.GetContract(s?.mainId ?? -1);
            if (s == null || s.arrivalGranted) return;
            if(s.originalActiveContracts.Count>0)
                foreach(ConceptActiveContractSnapshot saved in s.originalActiveContracts)saved.Restore(SDService.Registry.GetContract(saved.id));
            else if (main != null)
            {
                main.map = s.home; main.tile = s.originalTile; main.orbitSlot = s.originalSlot;
                main.state = s.originalState; main.expiryTick = s.originalExpiry; main.operationalTick = s.originalOperational;
            }
            s.missionOpen = false;
            s.pendingEscortArrivalIds.Clear(); s.mainArrivalMessagePending = false;
        }
        public static void ArriveDestination(ExpeditionFlight flight)
        {
            GameComponent_ConceptContracts s = State;
            if (s == null) throw new InvalidOperationException("Missing saved expedition contract bridge.");
            if (flight.IsReturning)
            {
                if (s.returnEntryTick < 0) s.returnEntryTick = SDService.Tick;
                s.homePresentation = true;
                BeginHomeFleetArrival();
                return;
            }
            if (s.arrivalGranted) return;
            Map map = flight.DestinationMap;
            if (map == null || !Find.Maps.Contains(map)) throw new InvalidOperationException("Destination map disappeared.");
            var registry = SDService.Registry;
            ContractRecord main = registry.GetContract(s.mainId);
            if (main == null || main.owner == null || main.owner.Dead) throw new InvalidOperationException("Main contract owner is unavailable at arrival.");
            var activating = new List<ContractRecord> { main };
            foreach (int id in s.escortIds)
            {
                ContractRecord c = registry.GetContract(id);
                if (c != null && (c.state == ContractState.Queued || s.activeEscortIds.Contains(id) && c.state == ContractState.Incoming) && c.owner != null && !c.owner.Dead) activating.Add(c);
            }
            HashSet<int> own = new HashSet<int>(activating.Select(c => c.id));
            var others = registry.contracts.Where(c => !own.Contains(c.id) && c.tile == map.Tile && c.HoldsCapacity).ToList();
            if (others.Count + activating.Count > 4) throw new InvalidOperationException("Destination capacity changed; crew retained aboard.");
            var slots = new HashSet<int>(others.Where(c => c.orbitSlot >= 0).Select(c => c.orbitSlot));
            int now = SDService.Tick;
            s.destination = map; s.destinationParent = map.Parent; s.destinationTile = map.Tile;
            // All arrival checks precede mutation. This one epoch synchronizes
            // fresh queued escorts and the renewed main term in this concept.
            foreach (ContractRecord c in activating)
            {
                int slot = Enumerable.Range(0, 4).First(i => !slots.Contains(i)); slots.Add(slot);
                c.map = map; c.tile = map.Tile; c.orbitSlot = slot; c.reservation = false;
                c.state = ContractState.Operational; c.operationalTick = now; c.arrivalTick = now;
                c.expiryTick = now + SupportTicks; c.departureTick = -1;
                c.arrivalAnnounced = true; c.warningAnnounced = c.departureAnnounced = false;
            }
            s.entryTick = now; s.supportDeadline = now + SupportTicks; s.arrivalGranted = true;
            // A native arrival can still be generating the destination or
            // showing the globe. Persist actual escort arrivals and admit their
            // presentation only once the destination view is active.
            s.pendingEscortArrivalIds.AddRange(activating.Where(c => !ConventionalArrival(c.id)).Select(c => c.id));
            foreach (ContractRecord c in activating)
                if (!s.unpresentedShipIds.Contains(c.id)) s.unpresentedShipIds.Add(c.id);
            s.mainArrivalMessagePending = true;
        }
        static bool ArrivalViewActive(GameComponent_ConceptContracts s)
            => s?.destination != null && Find.CurrentMap == s.destination
                && Find.World?.renderer?.wantedMode == WorldRenderMode.None && Current.Game?.PlayerHasControl == true
                && Find.TickManager?.Paused == false && !LongEventHandler.AnyEventNowOrWaiting;
        public static void TickArrivalPresentation()
        {
            var s = State; if (s == null) return;
            // Keep never-presented ships hidden through withdrawal, including
            // a former mission's cleanup. Prune only after native invisibility.
            s.unpresentedShipIds.RemoveAll(id => SDService.Registry?.GetContract(id) == null
                || SDService.Registry.GetContract(id).state == ContractState.Terminated);
            if (!s.arrivalGranted || s.returning || s.legacyArrivalPresented) return;
            if (s.arrivalVisualTick >= 0)
            {
                if (SDService.Tick >= s.arrivalVisualTick + Effects.FtlCueLeadTicks)
                    foreach (int id in s.escortIds.Where(id=>!ConventionalArrival(id)))
                    {
                        ContractRecord escort = SDService.Registry?.GetContract(id);
                        if (escort?.state == ContractState.Operational && escort.map == s.destination && escort.arrivalTick == s.entryTick)
                            s.unpresentedShipIds.Remove(id);
                    }
                return;
            }
            // One decrement per actual simulation tick, never per UI frame or
            // wall-clock second. Paused/loading/other-map time earns no delay.
            if (ArrivalViewActive(s) && s.arrivalDelayRemaining > 0) s.arrivalDelayRemaining--;
        }
        public static bool HideUnpresentedShip(ContractRecord contract)
        {
            var s = State;
            return contract != null && ReferenceEquals(contract, SDService.Registry?.GetContract(contract.id))
                && (s?.unpresentedShipIds.Contains(contract.id) == true || HasPhysicalProxy(contract, contract.map));
        }
        public static bool PresentationReadyForDrop(ExpeditionFlight flight, out string reason)
        {
            reason = null; var s = State;
            if (s == null || flight == null) reason = "Destroyer arrival information is unavailable.";
            else if (flight.IsReturning)
            {
                if (s.returnEntryTick < 0 || SDService.Tick < s.returnEntryTick + IngressTicks)
                    reason = Find.TickManager.Paused ? "Unpause for the returning destroyer to approach." : "The returning destroyer is still approaching.";
            }
            else if (s.arrivalVisualTick < 0 || SDService.Tick < s.arrivalVisualTick + IngressTicks)
                reason = Find.TickManager.Paused ? "Unpause for the destroyers to arrive and approach." : "The destroyers are still arriving; wait for the main ship to finish its approach.";
            return reason == null;
        }
        public static void FlushArrivalPresentation()
        {
            GameComponent_ConceptContracts s = State;
            if (s == null || !s.arrivalGranted || s.destination == null || s.returning
                || !ArrivalViewActive(s)) return;
            ContractRecord main = SDService.Registry?.GetContract(s.mainId);
            if (s.arrivalVisualTick < 0)
            {
                if (s.arrivalDelayRemaining > 0) return;
                if (main?.state != ContractState.Operational || main.map != s.destination)
                { s.pendingEscortArrivalIds.Clear(); s.mainArrivalMessagePending = false; return; }
                // Choose the path only at the first visible frame. An older
                // save partway through its approach keeps the original path.
                s.arrivalPresentationSchema = CoastingArrivalSchema;
                s.arrivalVisualTick = SDService.Tick;
                foreach(int id in new[]{s.mainId}.Concat(s.activeEscortIds))s.unpresentedShipIds.Remove(id);
            }
            if (s.mainArrivalMessagePending)
            {
                s.mainArrivalMessagePending = false;
                if (main?.state == ContractState.Operational && main.map == s.destination)
                    try { Messages.Message(main.ShipLabel + " expedition on station. Eight game hours of support; two-hour extraction buffer after expiry.", MessageTypeDefOf.PositiveEvent, false); }
                    catch (Exception e) { Log.Warning("[PelicanConcept] Arrival message failed after saved grant: " + e.Message); }
            }
            foreach (int id in s.pendingEscortArrivalIds.ToArray())
            {
                // Consume before best-effort audio/message calls. A cosmetic
                // exception or save/reload must not duplicate an actual jump.
                s.pendingEscortArrivalIds.Remove(id);
                ContractRecord escort = SDService.Registry?.GetContract(id);
                if (escort?.state != ContractState.Operational || escort.map != s.destination
                    || escort.arrivalTick != s.entryTick) continue;
                try { Effects.PlayCue("FTL", s.destination, Effects.OrbitSource(s.destination, escort.orbitSlot)); }
                catch (Exception e) { Log.Warning("[PelicanConcept] Escort arrival audio failed after saved grant: " + e.Message); }
                try { Messages.Message(escort.ShipLabel + " on station for " + escort.owner.LabelShort + ".", MessageTypeDefOf.PositiveEvent, false); }
                catch (Exception e) { Log.Warning("[PelicanConcept] Escort arrival message failed after saved grant: " + e.Message); }
            }
        }
        public static bool CanReturn(out string reason)
        {
            reason = null;
            var s = State;
            if (s == null || !s.missionOpen || !s.arrivalGranted) reason = "No deployed expedition is available.";
            else if (SDService.Tick >= GraceDeadline) reason = "The two-hour Pelican extraction window has closed.";
            else if (LiveCall(s.mainId) || s.escortIds.Any(LiveCall)) reason = "Wait for committed stratagems to finish before extracting.";
            return reason == null;
        }
        public static void BeginReturn(ExpeditionFlight flight)
        {
            var s = State; if (s == null) return;
            s.returning = true;
            foreach (int id in new[] { s.mainId }.Concat(s.escortIds))
            {
                ContractRecord c = SDService.Registry.GetContract(id);
                if (c == null) continue;
                if (id == s.mainId) { c.state = ContractState.Terminated; c.reservation = false; c.result = "concept_return_transport"; }
                else SDService.Registry.BeginDeparture(c, "concept_expedition_extracted");
            }
        }
        public static void FinishReturn(ExpeditionFlight flight)
        {
            var s = State; if (s == null) return;
            s.returnDepartureTick = SDService.Tick; s.missionOpen = false;
            foreach(ConceptTransportShip ship in s.homeFleet)if(ship.departureTick<0)ship.departureTick=s.returnDepartureTick;
        }
        public static void TerminateLost(ExpeditionFlight flight)
        {
            var s = State;
            if (s == null || flight == null || flight.ContractId != s.mainId || !s.missionOpen) return;
            // Retire only this expedition's support. Native maps/corpses/capture
            // retain custody of the deployed crew and their actual equipment.
            s.missionOpen = s.returning = s.homePresentation = false;
            s.pendingEscortArrivalIds.Clear(); s.mainArrivalMessagePending = false;
            foreach (int id in new[] { s.mainId }.Concat(s.escortIds))
                SDService.Registry?.BeginDeparture(SDService.Registry.GetContract(id), "concept_expedition_lost");
        }
        public static bool TryShipCenter(ContractRecord c, Map map, out Vector3 center)
        {
            center = Vector3.zero; var s = State;
            if (s == null || c == null) return false;
            if (TryPhysicalShipCenter(c, map, out center) || TryHomeFleetCenter(c,map,out center)) return true;
            int now = SDService.Tick;
            if (c.id == s.mainId && s.homePresentation && map == s.home)
            {
                center = map.Center.ToVector3Shifted();
                float t = Mathf.Clamp01((now - s.returnEntryTick) / (float)IngressTicks);
                center -= Vector3.right * ((map.Size.x * .5f + 40) * (1f - Mathf.SmoothStep(0, 1, t)));
                if (s.returnDepartureTick >= 0) center += Vector3.right * (Effects.DepartureDistance(map, map.Center.ToVector3Shifted(), Vector3.right)
                    * Mathf.Pow(Mathf.Clamp01((now - s.returnDepartureTick) / (float)HomeDepartureTicks), 1.35f));
                return true;
            }
            int visualTick = s.legacyArrivalPresented ? s.entryTick : s.arrivalVisualTick;
            bool withdrawing = c.departureTick >= 0 && (c.state == ContractState.Withdrawing || c.state == ContractState.Terminated);
            int mainPoseTick = withdrawing ? c.departureTick : now;
            if (ConventionalArrival(c.id) && s.arrivalGranted && map == s.destination && visualTick >= 0 && mainPoseTick < visualTick + IngressTicks)
            {
                Vector3 forward = Effects.OrbitForward(c.orbitSlot);
                if (s.arrivalPresentationSchema >= CoastingArrivalSchema)
                    center = ExpeditionArrival.Center(map, c.orbitSlot, mainPoseTick - visualTick);
                else
                {
                    float t = Mathf.Clamp01((mainPoseTick - visualTick) / (float)IngressTicks);
                    center = Effects.OrbitSource(map, c.orbitSlot) - forward *
                        ((Mathf.Max(map.Size.x, map.Size.z) * .5f + 40) * (1f - Mathf.SmoothStep(0, 1, t)));
                }
                if (withdrawing) center += forward * (Effects.DepartureDistance(map, center, forward)
                    * Mathf.Pow(Mathf.Clamp01((now - c.departureTick) / 480f), 1.35f));
                return true;
            }
            if (!s.legacyArrivalPresented && s.arrivalGranted && map == s.destination && s.escortIds.Contains(c.id) && !ConventionalArrival(c.id) && visualTick >= 0)
            {
                int start = visualTick + Effects.FtlCueLeadTicks;
                bool departed = c.departureTick >= 0 && (c.state == ContractState.Withdrawing || c.state == ContractState.Terminated);
                int poseTick = departed ? c.departureTick : now;
                if (poseTick < start + Effects.ArrivalShadowTicks)
                {
                    Vector3 forward = Effects.OrbitForward(c.orbitSlot);
                    center = FtlArrival.Center(map, c.orbitSlot, poseTick - start);
                    if (departed) center += forward * (Effects.DepartureDistance(map, center, forward)
                        * Mathf.Pow(Mathf.Clamp01((now - c.departureTick) / 480f), 1.35f));
                    return true;
                }
            }
            return false;
        }
        public static void DrawHomeShip(Map map)
        {
            var s = State;
            if (s?.homePresentation != true || map != s.home || s.returnEntryTick < 0) return;
            if (s.returnDepartureTick >= 0 && SDService.Tick >= s.returnDepartureTick + HomeDepartureTicks) return;
            ConceptTransportShip ship=s.MainHomeShip(map);
            if(ship!=null) {
                if(!ship.Cleared)ShipPresentation.Draw(ship.Visual,map);
                return;
            }
            ContractRecord visual = s.HomeVisual;
            if (visual != null) ShipPresentation.Draw(visual, map);
        }
    }
    [HarmonyPatch(typeof(Effects), nameof(Effects.ShipCenter))]
    public static class ConceptShipCenterPatch
    {
        public static bool Prefix(ContractRecord contract, Map map, ref Vector3 __result)
        {
            if (!ConceptContracts.TryShipCenter(contract, map, out Vector3 center)) return true;
            __result = center; return false;
        }
    }
    [HarmonyPatch(typeof(Effects), nameof(Effects.ShipVisible))]
    public static class ConceptUnpresentedShipPatch
    {
        public static void Postfix(ContractRecord contract, ref bool __result)
        { if (__result && ConceptContracts.HideUnpresentedShip(contract)) __result = false; }
    }
    [HarmonyPatch(typeof(Effects), nameof(Effects.DrawShips))]
    public static class ConceptHomeShipPatch
    {
        public static void Postfix(Map map) { ConceptContracts.DrawHomeShip(map); ConceptContracts.DrawPhysicalShips(map); }
    }
    [HarmonyPatch(typeof(GameComponent_SD), nameof(GameComponent_SD.Capacity))]
    public static class ConceptEscortCapacityPatch
    {
        public static void Postfix(int tile, ref int __result)
        {
            var s = ConceptContracts.State;
            if (s?.missionOpen == true && !s.arrivalGranted && s.destinationTile == tile)
                __result += s.escortIds.Count(id=>SDService.Registry?.GetContract(id)?.state==ContractState.Queued);
        }
    }
}
