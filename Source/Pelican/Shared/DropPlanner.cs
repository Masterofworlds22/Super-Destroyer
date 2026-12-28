using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    // Zone, N actual passenger cells, then a distinct map click. The last click
    // confirms the saved plan; it never moves one of the selected Hellpods.
    public sealed class Window_ConceptDropPlanner : Window
    {
        readonly ExpeditionFlight flight;
        readonly Map map;
        readonly Dictionary<int, IntVec3> assignments = new Dictionary<int, IntVec3>();
        readonly List<IntVec3> cells = new List<IntVec3>();
        IntVec3 center = IntVec3.Invalid;
        bool closed, picking, stoppingByControl, pendingConfirmation, dragged;
        Vector2 confirmationMouse;
        int confirmArmedFrame = int.MaxValue;
        public override Vector2 InitialSize => new Vector2(360, 156);
        Pawn[] Passengers => flight.Passengers.Where(p => p != null && !p.Dead && !p.Destroyed).ToArray();
        int Count => Passengers.Length;
        bool Ready => !closed && map != null && Find.Maps.Contains(map)
            && (flight.Phase == ExpeditionPhase.AwaitingDrop || flight.Phase == ExpeditionPhase.RecoveryHold);
        public bool AwaitingConfirmation => center.IsValid && Count > 0 && Passengers.All(p => assignments.ContainsKey(p.thingIDNumber));
        public bool PendingConfirmation => pendingConfirmation;
        public int AssignedCount => assignments.Count;
        public int RequiredCount => Count;
        public IntVec3 ZoneCenter => center;
        public IReadOnlyList<IntVec3> LandingCells => cells;
        public string Prompt {
            get {
                if (!center.IsValid) return "Choose the general drop zone";
                Pawn next = Passengers.FirstOrDefault(p => !assignments.ContainsKey(p.thingIDNumber));
                if (next != null) return "Place " + next.LabelShortCap + "'s Hellpod — " + (assignments.Count + 1) + "/" + Count;
                if (!ConceptContracts.PresentationReadyForDrop(flight, out _))
                    return Find.TickManager.Paused ? "Unpause for destroyer arrival" : "Destroyer approaching — wait";
                return Count + " Hellpods ready — click map to deploy";
            }
        }
        public Window_ConceptDropPlanner(ExpeditionFlight transport) {
            flight = transport; map = flight.PendingDropMap;
            ConceptDropDraft draft = ConceptContracts.State?.dropDraft;
            if (draft?.Matches(flight) == true) {
                center = draft.center; Pawn[] passengers = Passengers;
                for (int i = 0; i < draft.cells.Count; i++) {
                    int id = i < draft.pawnIds.Count ? draft.pawnIds[i] : i < passengers.Length ? passengers[i].thingIDNumber : -1;
                    if (id >= 0) assignments[id] = draft.cells[i];
                }
            }
            RefreshAssignments(); if (AwaitingConfirmation) confirmArmedFrame = Time.frameCount + 1;
            forcePause = false; preventCameraMotion = false; doCloseX = true; draggable = true;
            absorbInputAroundWindow = false; closeOnClickedOutside = false;
        }
        protected override void SetInitialSizeAndPosition() {
            base.SetInitialSizeAndPosition(); windowRect.x = 12;
            windowRect.y = Mathf.Max(40, UI.screenHeight - windowRect.height - 70);
        }
        public override void PostOpen() { base.PostOpen(); ConceptUI.Defer(ArmStep); }
        public bool IsFor(ExpeditionFlight transport) => !closed && flight == transport && Ready;
        void RefreshAssignments() {
            Pawn[] passengers = Passengers; var ids = new HashSet<int>(passengers.Select(p => p.thingIDNumber));
            var used = new HashSet<IntVec3>();
            foreach (int id in assignments.Keys.Where(id => !ids.Contains(id)).ToArray()) assignments.Remove(id);
            if (!center.IsValid || !center.InBounds(map)) { center = IntVec3.Invalid; assignments.Clear(); }
            else foreach (Pawn pawn in passengers) {
                if (!assignments.TryGetValue(pawn.thingIDNumber, out IntVec3 cell)) continue;
                if (cell.DistanceToSquared(center) > PersonnelPods.DropRadius * PersonnelPods.DropRadius
                    || !PersonnelPods.CanTargetLanding(map, cell, out _) || !used.Add(cell)) assignments.Remove(pawn.thingIDNumber);
            }
            cells.Clear(); cells.AddRange(passengers.Where(p => assignments.ContainsKey(p.thingIDNumber)).Select(p => assignments[p.thingIDNumber]));
        }
        void SaveDraft() {
            if (!Ready || ConceptContracts.State == null) return;
            Pawn[] chosen = Passengers.Where(p => assignments.ContainsKey(p.thingIDNumber)).ToArray();
            ConceptContracts.State.dropDraft = new ConceptDropDraft {
                flightId = flight.ID, returning = flight.IsReturning, map = map, center = center,
                pawnIds = chosen.Select(p => p.thingIDNumber).ToList(), cells = chosen.Select(p => assignments[p.thingIDNumber]).ToList(),
                readyToConfirm = AwaitingConfirmation
            };
        }
        public override void PostClose() {
            SaveDraft(); closed = true; EndPicking();
            if (ConceptUI.Planner == this) ConceptUI.Planner = null;
            base.PostClose();
        }
        public override void WindowUpdate() {
            base.WindowUpdate();
            if (!Ready || Find.CurrentMap != map || Find.World.renderer.wantedMode != WorldRenderMode.None) Close();
        }
        public void DrawWorld() {
            if (!Ready || Find.CurrentMap != map || !center.IsValid) return;
            GenDraw.DrawRadiusRing(center, PersonnelPods.DropRadius);
            if (cells.Count > 0) GenDraw.DrawFieldEdges(cells, Color.cyan);
        }
        public override void DoWindowContents(Rect rect) {
            if (!Ready) { Close(); return; }
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(0, 0, rect.width - 18, 48), Prompt);
            Widgets.Label(new Rect(0, 49, rect.width, 24), center.IsValid ? "Eight-tile zone · " + assignments.Count + "/" + Count + " marked" : "Pan and zoom while selecting the zone.");
            float third = (rect.width - 12) / 3;
            if (Widgets.ButtonText(new Rect(0, 86, third, 30), "Undo", active: assignments.Count > 0)) {
                EndPicking(); Pawn last = Passengers.LastOrDefault(p => assignments.ContainsKey(p.thingIDNumber));
                if (last != null) assignments.Remove(last.thingIDNumber); RefreshAssignments(); SaveDraft(); ConceptUI.Defer(ArmStep);
            }
            if (Widgets.ButtonText(new Rect(third + 6, 86, third, 30), "Change zone")) PickZone();
            if (Widgets.ButtonText(new Rect((third + 6) * 2, 86, third, 30), "Random", active: center.IsValid)) {
                EndPicking();
                if (PersonnelPods.TryPlanDrop(map, center, Count, out List<IntVec3> plan, out string reason)) {
                    assignments.Clear(); Pawn[] passengers = Passengers;
                    for (int i = 0; i < passengers.Length; i++) assignments[passengers[i].thingIDNumber] = plan[i];
                    RefreshAssignments(); confirmArmedFrame = Time.frameCount + 1; SaveDraft();
                } else SDService.Reject(reason);
                ConceptUI.Defer(ArmStep);
            }
        }
        // The native Targeter admits MouseDown. Commit on its matching release
        // so a map drag or intervening UI cannot accidentally deploy the squad.
        public override void ExtraOnGUI() {
            base.ExtraOnGUI();
            if (!pendingConfirmation || Event.current == null) return;
            Event ev = Event.current;
            if (ev.rawType == EventType.MouseDrag && Vector2.Distance(UI.MousePositionOnUI, confirmationMouse) > 4f) dragged = true;
            if (ev.rawType != EventType.MouseUp || ev.button != 0) return;
            pendingConfirmation = false;
            bool usable = ev.type == EventType.MouseUp && !dragged && Ready && Find.CurrentMap == map
                && Find.World.renderer.wantedMode == WorldRenderMode.None && Current.Game.PlayerHasControl
                && !windowRect.Contains(UI.MousePositionOnUI) && !Find.WindowStack.MouseObscuredNow
                && UI.MouseCell().InBounds(map);
            if (usable) {
                RefreshAssignments();
                if (!AwaitingConfirmation) SDService.Reject("A landing cell changed; replace the unresolved passenger's Hellpod before confirming.");
                else if (!flight.ChooseDrop(center, Passengers.Select(p => assignments[p.thingIDNumber]).ToList(), out string reason)) SDService.Reject(reason);
                else { ConceptContracts.State.dropDraft = null; Close(); ev.Use(); return; }
            }
            SaveDraft(); ConceptUI.Defer(ArmStep);
        }
        void PickZone() { EndPicking(); center = IntVec3.Invalid; assignments.Clear(); RefreshAssignments(); SaveDraft(); ConceptUI.Defer(ArmStep); }
        void PickCell() => ArmStep();
        void ArmStep() {
            if (!Ready || pendingConfirmation || Find.CurrentMap != map || Find.World.renderer.wantedMode != WorldRenderMode.None) return;
            EndPicking(); RefreshAssignments(); SaveDraft();
            bool confirming = AwaitingConfirmation;
            bool clicked = false; picking = true;
            Find.Targeter.BeginTargeting(Parameters(), target => {
                clicked = true;
                if (!Ready || Find.CurrentMap != map) return;
                bool previouslyReady = AwaitingConfirmation; RefreshAssignments();
                if (confirming) {
                    if (!previouslyReady || !AwaitingConfirmation) { SDService.Reject("The landing plan changed; replace the unresolved Hellpod first."); return; }
                    Event ev = Event.current;
                    if (Time.frameCount <= confirmArmedFrame || ev == null || ev.type != EventType.MouseDown || ev.button != 0 || ev.clickCount > 1)
                    { SDService.Reject("Confirm with a new single map click after all Hellpods are marked."); return; }
                    confirmationMouse = UI.MousePositionOnUI; dragged = false; pendingConfirmation = true; return;
                }
                if (!center.IsValid) {
                    if (!PersonnelPods.CanPlanDrop(map, target.Cell, Count, out string reason)) { SDService.Reject(reason); return; }
                    center = target.Cell; assignments.Clear();
                } else {
                    Pawn next = Passengers.FirstOrDefault(p => !assignments.ContainsKey(p.thingIDNumber));
                    if (next == null) return;
                    string reason = null;
                    if (assignments.Values.Contains(target.Cell)) reason = "Each passenger needs a distinct Hellpod cell.";
                    else if (target.Cell.DistanceToSquared(center) > PersonnelPods.DropRadius * PersonnelPods.DropRadius) reason = "Place the Hellpod within the eight-tile drop zone.";
                    else PersonnelPods.CanTargetLanding(map, target.Cell, out reason);
                    if (reason != null) { SDService.Reject(reason); return; }
                    assignments[next.thingIDNumber] = target.Cell;
                }
                RefreshAssignments(); if (AwaitingConfirmation) confirmArmedFrame = Time.frameCount + 1; SaveDraft();
            }, highlightAction: target => {
                DrawWorld();
                if (!center.IsValid && target.Cell.InBounds(map)) GenDraw.DrawRadiusRing(target.Cell, PersonnelPods.DropRadius);
                else if (!AwaitingConfirmation && target.Cell.InBounds(map)) GenDraw.DrawFieldEdges(new List<IntVec3> { target.Cell }, Color.white);
            }, targetValidator: target => Find.CurrentMap == map && target.Cell.InBounds(map), caster: null,
            actionWhenFinished: () => {
                picking = false;
                if (closed || stoppingByControl || pendingConfirmation) return;
                if (clicked && Ready) ConceptUI.Defer(ArmStep); else if (Ready) Close();
            }, mouseAttachment: TexUI.SelectionBracketWhole);
        }
        void EndPicking() {
            pendingConfirmation = false;
            if (!picking) return;
            stoppingByControl = true; picking = false; Find.Targeter.StopTargeting(); stoppingByControl = false;
        }
        static TargetingParameters Parameters() => new TargetingParameters {
            canTargetLocations = true, canTargetPawns = false, canTargetBuildings = false, canTargetItems = false,
            mapObjectTargetsMustBeAutoAttackable = false
        };
    }
}
