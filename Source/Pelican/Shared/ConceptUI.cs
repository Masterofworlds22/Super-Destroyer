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
    [StaticConstructorOnStartup]
    internal static class PelicanPresentation
    {
        public const string AircraftPath = "UI/SDPelicanAircraft";
        public static readonly Texture2D Aircraft = ContentFinder<Texture2D>.Get(AircraftPath);
        public static readonly Texture2D Board = Icon("Board");
        public static readonly Texture2D Disembark = Icon("Disembark");
        public static readonly Texture2D Passenger = Icon("Passenger");
        public static readonly Texture2D Carry = Icon("Carry");
        public static readonly Texture2D Cancel = Icon("Cancel");
        public static readonly Texture2D Launch = Icon("Launch");
        public static readonly Texture2D Drop = Icon("Drop");
        public static readonly Texture2D Destination = Icon("Destination");
        public static readonly Texture2D Return = Icon("Return");
        public static readonly Texture2D Retarget = Icon("Retarget");
        public static readonly Texture2D Dock = Icon("Dock");
        public static readonly Texture2D Status = Icon("Status");

        static Texture2D Icon(string name) => ContentFinder<Texture2D>.Get("UI/SDPelican" + name);

        // These are direct actions. Use the same framed canvas as the call-in
        // without inventing a stratagem timer or a charge count for each one.
        public static Command_SDStatus Command(string label, string description, Texture2D image, Action action)
            => new Command_SDStatus {
                defaultLabel = label, defaultDesc = description, icon = image,
                frameColor = SDCommands.IconFrameColor(StratagemKind.Pelican), action = action
            };

        public static string PhaseLabel(ConceptPelicanPhase phase) => phase switch {
            ConceptPelicanPhase.Approach => "Approaching",
            ConceptPelicanPhase.Landing => "Landing",
            ConceptPelicanPhase.Opening => "Opening ramp",
            ConceptPelicanPhase.Boarding => "Ready for boarding",
            ConceptPelicanPhase.Closing => "Closing ramp",
            ConceptPelicanPhase.Takeoff => "Taking off",
            ConceptPelicanPhase.ReturnApproach => "Returning",
            ConceptPelicanPhase.Docking => "Docking",
            ConceptPelicanPhase.RecoveryHold => "Awaiting recovery",
            ConceptPelicanPhase.Complete => "Departed",
            _ => phase.ToString()
        };

        public static string PhaseLabel(ExpeditionPhase phase) => phase switch {
            ExpeditionPhase.OutboundFlight => "Travelling to destination",
            ExpeditionPhase.AwaitingDrop => "Awaiting Hellpod targets",
            ExpeditionPhase.Descending => "Deploying Hellpods",
            ExpeditionPhase.OnExpedition => "Squad deployed",
            ExpeditionPhase.ReturnFlight => "Returning home",
            ExpeditionPhase.Complete => "Complete",
            ExpeditionPhase.RecoveryHold => "Awaiting recovery",
            ExpeditionPhase.Lost => "Lost",
            ExpeditionPhase.PelicanTransit => "Flying to destroyer",
            ExpeditionPhase.AwaitingDestination => "Awaiting destination",
            ExpeditionPhase.LocalDeparture => "Leaving the map",
            _ => phase.ToString()
        };
    }

    public static class ConceptUI
    {
        static Game observedGame;
        static string notifiedArrival;
        static Action deferred;
        static int deferredFrame;
        static ConceptTransportShip departing;
        static Vector3 departureView, departureOrigin;
        static float departureSize, departureRoute, departureTravel;
        static readonly System.Reflection.FieldInfo CameraPannerField = AccessTools.Field(typeof(CameraDriver), "panner");
        internal static Window_ConceptDropPlanner Planner;
        static bool NativeFixture => Environment.GetCommandLineArgs().Any(a => a.StartsWith("-sdConceptCase=", StringComparison.OrdinalIgnoreCase));
        internal static void Defer(Action action) { deferred = action; deferredFrame = Time.frameCount + 1; }
        public static void Update()
        {
            if (observedGame != Current.Game) { observedGame = Current.Game; notifiedArrival = null; deferred = null; Planner = null; departing = null; }
            if (departing != null) TrackDeparture();
            if (deferred != null && Time.frameCount >= deferredFrame)
            { Action action = deferred; deferred = null; action(); }
            ExpeditionFlight flight = ExpeditionFlight.Current;
            if (!NativeFixture && flight?.Phase == ExpeditionPhase.AwaitingDrop) NotifyAwaitingDrop(flight);
            Planner?.DrawWorld();
        }
        public static void NotifyAwaitingDrop(ExpeditionFlight flight)
        {
            if (NativeFixture || flight?.PendingDropMap == null) return;
            string key = flight.ID + ":" + flight.IsReturning;
            if (notifiedArrival == key) return;
            notifiedArrival = key;
            // Native arrival can queue its own default map camera jump. Open
            // our view after those generation callbacks, then on the next UI
            // update, so it cannot immediately be reset behind the planner.
            LongEventHandler.ExecuteWhenFinished(() => Defer(() => {
                Map map = flight.PendingDropMap;
                if (map == null || !Find.Maps.Contains(map) || flight.Phase != ExpeditionPhase.AwaitingDrop) return;
                ContractRecord contract = flight.IsReturning ? ConceptContracts.State?.HomeVisual : SDService.Registry?.GetContract(flight.ContractId);
                Vector3 berth = contract == null ? map.Center.ToVector3Shifted() : Effects.OrbitSource(map, contract.orbitSlot);
                if (flight.IsReturning)
                    ShowMapAt(map, Vector3.Lerp(map.Center.ToVector3Shifted(), berth, .55f), 60f);
                else if (ConceptContracts.State?.arrivalVisualTick < 0)
                {
                    // The planner is live. Make one cut with the approach
                    // above the map, then leave the landing cursor alone.
                    float aspect = Screen.width / (float)Mathf.Max(1, Screen.height);
                    float fit = Mathf.Min((map.Size.x * .5f - 2f) / aspect, map.Size.z * .5f - 2f);
                    bool alone = ConceptContracts.State.escortIds.Count == 0;
                    float zoom = Find.CameraDriver.config.sizeRange.ClampToRange(Mathf.Min(alone ? 39f : 60f, fit));
                    Vector3 point = Vector3.Lerp(map.Center.ToVector3Shifted(), berth, alone ? .82f : .5f);
                    float x = Mathf.Min(map.Size.x * .5f, zoom * aspect + 2f);
                    float z = Mathf.Min(map.Size.z * .5f, zoom + 2f);
                    ShowMapAt(map, new Vector3(Mathf.Clamp(point.x, x, map.Size.x - x), 0f,
                        Mathf.Clamp(point.z, z, map.Size.z - z)), zoom);
                }
                else if (Find.CurrentMap != map || Find.World.renderer.wantedMode != WorldRenderMode.None) return;
                BeginDropTarget(flight);
            }));
        }
        public static IEnumerable<Gizmo> ForPawn(Pawn pawn)
        {
            if (pawn == null || ConceptPelicanService.AircraftFor(pawn) != null) yield break;
            if (!pawn.Spawned || pawn.Faction != Faction.OfPlayer) yield break;
            foreach (Gizmo gizmo in ConceptPelicanService.ForPawnGizmos(pawn)) yield return gizmo;
            ExpeditionFlight flight = ExpeditionFlight.Current;
            if (flight != null && !flight.IsTerminal && flight.Crew.Contains(pawn))
                foreach (Gizmo gizmo in ForFlight(flight)) yield return gizmo;
            // The blue Pelican stratagem comes from the ordinary core command
            // list. There is no instantaneous pickup or second crew dialog.
        }
        public static IEnumerable<Gizmo> ForFlight(ExpeditionFlight flight)
        {
            if (flight.IsTerminal) yield break;
            yield return PelicanPresentation.Command("Expedition status", flight.Status, PelicanPresentation.Status,
                () => Messages.Message(flight.Status, MessageTypeDefOf.NeutralEvent, false));
            if (flight.Phase == ExpeditionPhase.AwaitingDrop || flight.Phase == ExpeditionPhase.RecoveryHold)
                yield return PelicanPresentation.Command(flight.IsReturning ? "Choose home drop" : "Choose squad drop",
                    "Choose a drop zone and a Hellpod landing cell for each passenger within eight tiles. Thick mountain roofs and impassable terrain are blocked.",
                    PelicanPresentation.Drop, () => BeginDropTarget(flight));
            if (flight.Phase == ExpeditionPhase.AwaitingDestination)
                yield return PelicanPresentation.Command("Choose destination", "Choose a surface destination for the squad aboard the destroyer.",
                    PelicanPresentation.Destination, () => BeginDestinationTarget(flight));
            if (flight.CanRecoverToPickup)
                yield return PelicanPresentation.Command("Return to pickup map", "Return the passengers aboard to the pickup map in Hellpods.",
                    PelicanPresentation.Return, () => { if (!flight.TryReturnToPickupMap(out string reason)) SDService.Reject(reason); });
        }
        public static void NotifyDocked(ExpeditionFlight flight) => Defer(() => BeginDestinationTarget(flight));
        public static void BeginDestinationTarget(ExpeditionFlight flight) {
            if (flight?.Phase != ExpeditionPhase.AwaitingDestination || !flight.HasTransitCargo) {
                SDService.Reject("Wait for the squad to dock before choosing a destination."); return;
            }
            // A tile target can resolve to a loaded map and queue a smooth pan
            // to its centre. This transition needs only the world camera.
            if (!CameraJumper.TryShowWorld()) return;
            Find.WorldCameraDriver.JumpTo(flight.SourceMap.Tile);
            Find.WorldTargeter.BeginTargeting(target => {
                MapParent parent = WorldDestination(target);
                if (!flight.TrySelectPhysicalDestination(parent, out string reason)) { SDService.Reject(reason); return false; }
                return true;
            }, canTargetTiles: true, mouseAttachment: PelicanPresentation.Destination, closeWorldTabWhenFinished: false,
            extraLabelGetter: target => {
                MapParent parent = WorldDestination(target);
                if (parent == null || parent == flight.SourceMap.Parent) return "Choose another settlement, quest site or loaded map.";
                return DestinationAdmission.CanLaunch(parent, flight.Passengers, out string reason) ? parent.LabelCap : reason;
            }, showCancelButton: true);
        }
        public static void ShowDeparture(ExpeditionFlight flight) => Defer(() => {
            Map map = flight?.PhysicalPickupMap;
            if (map == null || !Find.Maps.Contains(map) || flight.Phase != ExpeditionPhase.LocalDeparture) return;
            // Do not move an observer already watching the departure map.
            if (Find.CurrentMap == map && Find.World.renderer.wantedMode == WorldRenderMode.None) return;
            ContractRecord visual = flight.TransportShip(map);
            Vector3 point = visual == null ? map.Center.ToVector3Shifted() : Effects.ShipCenter(visual, map);
            departing = ConceptContracts.State?.transportShips.FirstOrDefault(s =>
                s.map == map && s.id == flight.ContractId && s.outboundDelay >= 0);
            if (departing == null) { ShowMapAt(map, point, 60f); return; }
            // Frame the visible part of the map, including the cross-axis
            // offset of the north/south berths near the sides of the map.
            bool side = Mathf.Abs(departing.forward.x) > .5f;
            float aspect = Screen.width / (float)Mathf.Max(1, Screen.height);
            float fit = Mathf.Min((map.Size.x * .5f - 2f) / aspect, map.Size.z * .5f - 2f);
            departureSize = Find.CameraDriver.config.sizeRange.ClampToRange(Mathf.Min(side ? 30f : 37f, fit));
            float x = Mathf.Min(map.Size.x * .5f, departureSize * aspect + 2f);
            float z = Mathf.Min(map.Size.z * .5f, departureSize + 2f);
            departureOrigin = new Vector3(Mathf.Clamp(point.x, x, map.Size.x - x), 0f,
                Mathf.Clamp(point.z, z, map.Size.z - z));
            departureView = departureOrigin;
            departureRoute = Mathf.Max(1f, Effects.DepartureDistance(map, departing.start, departing.forward));
            float room = departureRoute - ShipPresentation.HullSize * .5f - 4f - (side ? x : z);
            departureTravel = Mathf.Clamp(room, 0f, departureRoute * .62f);
            ShowMapAt(map, departureView, departureSize);
        });

        // Only the explicit world-to-map cut tracks a ship. The camera is
        // transient, and a player pan, zoom, map change or reload releases it.
        static void TrackDeparture()
        {
            Map map = departing.map;
            if (map == null || map != Find.CurrentMap || Find.World.renderer.wantedMode != WorldRenderMode.None
                || !ConceptContracts.State.transportShips.Contains(departing)
                || Mathf.Abs(Find.CameraDriver.RootSize - departureSize) > .01f
                || (map.rememberedCameraPos.rootPos.Yto0() - departureView).sqrMagnitude > .01f)
            { departing = null; return; }
            if (Find.TickManager.Paused) return;
            // Let the hull pull ahead. The camera eases to a stop short of
            // the edge while the engines continue accelerating offscreen.
            float travel = Vector3.Dot(departing.Center - departing.start, departing.forward);
            float t = Mathf.Clamp01(travel / departureRoute);
            departureView = departureOrigin + departing.forward * (departureTravel * t * (1.5f - .5f * t * t));
            Find.CameraDriver.JumpToCurrentMapLoc(departureView);
            if (t >= 1f || SDService.Tick >= departing.departureTick + ShipThrust.DepartureTicks) departing = null;
        }

        public static void ShowMapAt(Map map, Vector3 point, float size)
        {
            if (map == null || !Find.Maps.Contains(map)) return;
            CameraJumper.TryHideWorld();
            if (Current.Game.CurrentMap != map) Current.Game.CurrentMap = map;
            // SetRootPosAndSize does not cancel CameraDriver's smooth panner.
            // Clear only this explicit Pelican view transition's queued pan,
            // otherwise the old map-centre target keeps pulling the camera.
            if (CameraPannerField != null)
                CameraPannerField.SetValue(Find.CameraDriver, Activator.CreateInstance(CameraPannerField.FieldType));
            Find.CameraDriver.SetRootPosAndSize(point, size);
        }
        public static void BeginDropTarget(ExpeditionFlight flight)
        {
            if (!CanResumeDrop(flight)) { SDService.Reject("No squad is awaiting Hellpod landing orders."); return; }
            Map map = flight.PendingDropMap;
            Find.MainTabsRoot.EscapeCurrentTab(false);
            if (Find.CurrentMap != map || Find.World.renderer.wantedMode != WorldRenderMode.None)
                ShowMapAt(map, map.Center.ToVector3Shifted(), 60f);
            if (DropPlannerOpen(flight)) return;
            Planner?.Close();
            Planner = new Window_ConceptDropPlanner(flight);
            Find.WindowStack.Add(Planner);
        }
        public static bool CanResumeDrop(ExpeditionFlight flight) => flight?.Spawned == true && !flight.IsTerminal
            && (flight.Phase == ExpeditionPhase.AwaitingDrop || flight.Phase == ExpeditionPhase.RecoveryHold)
            && flight.HasTransitCargo && flight.PendingDropMap != null && Find.Maps.Contains(flight.PendingDropMap);
        public static bool DropPlannerOpen(ExpeditionFlight flight) => Planner != null && Planner.IsFor(flight)
            && Find.WindowStack.Windows.Contains(Planner);
        internal static MapParent WorldDestination(GlobalTargetInfo target)
            => !target.IsValid || !target.Tile.Valid ? null
                : target.WorldObject as MapParent ?? Find.WorldObjects.MapParentAt(target.Tile);
    }
    [HarmonyPatch(typeof(FloatMenuOption), nameof(FloatMenuOption.DoGUI),
        new[] { typeof(Rect), typeof(bool), typeof(FloatMenu) })]
    internal static class PelicanFloatMenuIconPatch
    {
        static void Prefix(FloatMenuOption __instance, ref Texture2D ___iconTex)
        {
            Thing thing = __instance.iconThing;
            if (___iconTex != null
                || thing is not Thing_ConceptPelican
                || thing.def?.uiIconPath != PelicanPresentation.AircraftPath)
                return;

            // ThingIconWorker discards GetIconFor's aspect and reads map size.
            // The native explicit-texture branch fits this same icon square.
            Texture selected = Widgets.GetIconFor(thing, Vector2.one, null, false,
                out _, out _, out _, out _, out _);
            if (ReferenceEquals(selected, thing.def.uiIcon)
                && ReferenceEquals(selected, PelicanPresentation.Aircraft))
            {
                ___iconTex = PelicanPresentation.Aircraft;
            }
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    public static class ConceptPawnGizmoPatch
    {
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, Pawn __instance)
        {
            foreach (Gizmo gizmo in __result) yield return gizmo;
            foreach (Gizmo gizmo in ConceptUI.ForPawn(__instance)) yield return gizmo;
        }
    }
    [HarmonyPatch(typeof(WorldObject), nameof(WorldObject.GetGizmos))]
    public static class ConceptWorldGizmoPatch
    {
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, WorldObject __instance)
        {
            foreach (Gizmo gizmo in __result) yield return gizmo;
            if (__instance is ExpeditionFlight flight)
                foreach (Gizmo gizmo in ConceptUI.ForFlight(flight)) yield return gizmo;
        }
    }
}
