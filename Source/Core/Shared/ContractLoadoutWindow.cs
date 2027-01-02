using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public enum SDLoadoutCategory { Offensive, Supply, Defensive, Legendary }

    // Rectangles are the actual local OnGUI rectangles, not a second fixture layout.
    public sealed class SDContractLoadoutLayout
    {
        public Rect Bounds { get; internal set; }
        public Vector2 ScreenOrigin { get; internal set; }
        public bool Compact { get; internal set; }
        public Rect[] Cards { get; internal set; } = new Rect[4];
        public Rect[] Portraits { get; internal set; } = new Rect[4];
        public Rect[] Slots { get; internal set; } = new Rect[16];
        public Rect[] PayButtons { get; internal set; } = new Rect[4];
        public Rect[] CancelButtons { get; internal set; } = new Rect[4];
        public Rect[] CategoryTabs { get; internal set; } = new Rect[4];
        public Rect PickerPanel { get; internal set; }
        public Rect PickerGrid { get; internal set; }
        public Rect Details { get; internal set; }
        public Rect Description { get; internal set; }
        public Rect Statistics { get; internal set; }
        public string StatisticsText { get; internal set; }
        public int StatisticsFontSize { get; internal set; }
        public float StatisticsRequiredHeight { get; internal set; }
        public bool StatisticsFits { get; internal set; }
        public int DescriptionFontSize { get; internal set; }
        public float DescriptionRequiredHeight { get; internal set; }
        public bool DescriptionFits { get; internal set; }
        public Rect BackButton { get; internal set; }
        public Rect ClearButton { get; internal set; }
        public Vector2 PickerScroll { get; internal set; }
        public float PickerContentHeight { get; internal set; }
        public IReadOnlyDictionary<SDLoadoutCategory, float> CategoryStarts => categoryStarts;
        internal readonly Dictionary<SDLoadoutCategory, float> categoryStarts = new Dictionary<SDLoadoutCategory, float>();
        public IReadOnlyDictionary<StratagemKind, Rect> PickerIcons => pickerIcons;
        internal readonly Dictionary<StratagemKind, Rect> pickerIcons = new Dictionary<StratagemKind, Rect>();
    }

    public sealed class Dialog_SDContract : Window
    {
        readonly Thing table;
        readonly ContractTableSession session;
        readonly int[] shownQuote = { -1, -1, -1, -1 };
        readonly string[] notices = new string[4];
        string openingFailure;
        FloatMenu joinMenu;
        float closeAt = -1f;
        Vector2 pickerScroll;
        int pickerColumn = -1, pickerSlot = -1, keyboardIndex;
        SDLoadoutCategory pickerCategory;
        SDLoadoutCategory? scrollToCategory;
        StratagemKind? detailsKind;
        bool detailsPinned, pickerAcceptsChoice;
        readonly SDLoadoutStyles styles = new SDLoadoutStyles();
        readonly SDLoadoutPortrait[] portraits = { new SDLoadoutPortrait(), new SDLoadoutPortrait(), new SDLoadoutPortrait(), new SDLoadoutPortrait() };
        readonly float[] portraitAngles = new float[4];
        readonly int[] portraitGazes = new int[4];
        static readonly int laserHireUses = new ContractRecord().laserCharges;

        public ContractTableSession Session => session;
        public Thing ContractTable => table;
        public Pawn OperatorPawn => ContractTableSessions.OperatorFor(table);
        public bool PickerOpen => pickerColumn >= 0 && pickerSlot >= 0;
        public int PickerColumn => pickerColumn;
        public int PickerSlot => pickerSlot;
        public bool PickerHasTarget => PickerOpen && pickerAcceptsChoice;
        public SDLoadoutCategory PickerCategory => pickerCategory;
        public StratagemKind? DetailsKind => detailsKind;
        public SDContractLoadoutLayout LastLayout { get; private set; }
        public IReadOnlyList<StratagemKind> SelectedKinds => FocusedParticipant?.SelectedKinds ?? Array.Empty<StratagemKind>();
        public override Vector2 InitialSize => new Vector2(Mathf.Min(1460, UI.screenWidth - 28), Mathf.Min(850, UI.screenHeight - 44));

        public Dialog_SDContract(ContractTableSession session)
        {
            this.session = session;
            table = session?.Table;
            Configure();
        }

        // Existing single-operator/native callers enter the same authoritative session.
        public Dialog_SDContract(Pawn pawn, Thing console)
        {
            table = console;
            if (!ContractTableSessions.TryJoin(console, new[] { pawn }, out session, out openingFailure)) session = null;
            Configure();
        }

        void Configure()
        {
            doCloseX = false;
            forcePause = false;
            absorbInputAroundWindow = false;
            closeOnClickedOutside = false;
            closeOnAccept = false;
            closeOnCancel = true;
            preventCameraMotion = false;
            onlyOneOfTypeAllowed = false;
            draggable = true;
            doWindowBackground = false;
            drawShadow = false;
        }

        ContractTableParticipant Participant(int column) => session != null && column >= 0 && column < session.Participants.Count ? session.Participants[column] : null;
        ContractTableParticipant FocusedParticipant => Participant(session?.FocusedColumn ?? 0) ?? session?.Participants.FirstOrDefault(p => p != null);

        public static SDLoadoutCategory CategoryFor(StratagemKind kind)
        {
            if (StratagemRegistryV1.Provider(kind) is StratagemProviderV1 provider) return provider.group;
            if (kind == StratagemKind.AbsoluteDemocracy) return SDLoadoutCategory.Legendary;
            if (EquipmentCatalogue.IsWeapon(kind)) return SDLoadoutCategory.Supply;
            if (SentrySupport.IsDefensePod(kind)) return SDLoadoutCategory.Defensive;
            return SDLoadoutCategory.Offensive;
        }

        public static IReadOnlyList<StratagemKind> EligibleKinds(SDLoadoutCategory category)
            => SDService.CatalogueKinds.Where(k => CategoryFor(k) == category)
                .OrderBy(k => category == SDLoadoutCategory.Offensive && EagleService.IsEagle(k) ? 1 : 0)
                .ThenBy(k => k == StratagemKind.SentryMachineGun ? -1 : k == StratagemKind.Barrage120 ? 10 : (int)k).ToList().AsReadOnly();
        public static IReadOnlyList<StratagemKind> AllEligibleKinds => Enum.GetValues(typeof(SDLoadoutCategory)).Cast<SDLoadoutCategory>().SelectMany(EligibleKinds).ToList().AsReadOnly();

        public bool FocusColumn(int column)
        {
            if (session == null || session.Closed || Participant(column) == null) return false;
            session.SetFocus(column);
            return true;
        }

        public bool OpenPicker(int column, int slot)
        {
            ContractTableParticipant participant = Participant(column);
            if (session == null || session.Closed || participant == null || participant.Committed || slot < 0 || slot > 3) return false;
            if (!participant.SelectionSlots[slot].HasValue && participant.SelectionSlots.Contains(StratagemKind.AbsoluteDemocracy)) return false;
            session.SetFocus(column);
            bool wasOpen = PickerOpen;
            pickerColumn = column; pickerSlot = slot; pickerAcceptsChoice = true;
            StratagemKind? selected = participant.SelectionSlots[slot];
            if (selected.HasValue) { pickerCategory = CategoryFor(selected.Value); detailsKind = selected; }
            else if (!detailsKind.HasValue) detailsKind = EligibleKinds(pickerCategory).Cast<StratagemKind?>().FirstOrDefault();
            if (!wasOpen) pickerScroll = Vector2.zero;
            scrollToCategory = pickerCategory;
            keyboardIndex = Mathf.Max(0, AllEligibleKinds.ToList().FindIndex(k => k == detailsKind));
            detailsPinned = true;
            if (!wasOpen) SDLoadoutAudio.PickerOpened(this);
            return true;
        }

        public void SetPickerCategory(SDLoadoutCategory category)
        {
            pickerCategory = category; scrollToCategory = category;
            detailsKind = EligibleKinds(category).Cast<StratagemKind?>().FirstOrDefault();
            keyboardIndex = Mathf.Max(0, AllEligibleKinds.ToList().FindIndex(k => k == detailsKind));
        }

        public bool TryChoose(StratagemKind kind, out string reason)
        {
            reason = "Open a loadout square first.";
            if (!PickerOpen || session == null) return false;
            if (!PickerHasTarget) { reason = "All four squares are filled. Select a square to replace its stratagem."; notices[pickerColumn] = reason; return false; }
            if (!SDService.CatalogueKinds.Contains(kind)) { reason = "This stratagem is unavailable for new contracts."; return false; }
            var previous = Participant(pickerColumn)?.SelectionSlots[pickerSlot];
            if (!session.TrySelect(pickerColumn, pickerSlot, kind, out reason)) { notices[pickerColumn] = reason; return false; }
            if (previous != kind) SDLoadoutAudio.Selected(this, kind);
            shownQuote[pickerColumn] = -1;
            notices[pickerColumn] = null;
            detailsKind = kind;
            if (kind == StratagemKind.AbsoluteDemocracy) { notices[pickerColumn] = "Exclusive loadout · one use"; return true; }
            // Continue filling this pawn's empty squares without dismissing the
            // catalogue. Replacing a full loadout requires an explicit slot click.
            ContractTableParticipant participant = Participant(pickerColumn);
            int next = Enumerable.Range(1, 4).Select(offset => (pickerSlot + offset) % 4)
                .Where(slot => !participant.SelectionSlots[slot].HasValue).DefaultIfEmpty(-1).First();
            if (next >= 0) pickerSlot = next;
            else { pickerAcceptsChoice = false; notices[pickerColumn] = "Full loadout · select a slot to replace it"; }
            return true;
        }

        void ChooseFromPicker(StratagemKind kind)
        {
            if (!TryChoose(kind, out string reason) && !string.IsNullOrEmpty(reason)) SDService.Reject(reason);
        }

        public bool ClearPickerSlot(out string reason)
        {
            reason = "Open a loadout square first.";
            if (!PickerHasTarget || session == null) return false;
            if (!session.TrySelect(pickerColumn, pickerSlot, null, out reason)) { notices[pickerColumn] = reason; return false; }
            shownQuote[pickerColumn] = -1;
            notices[pickerColumn] = null;
            return true;
        }

        public void BackToCards() { pickerColumn = pickerSlot = -1; detailsPinned = false; pickerAcceptsChoice = false; scrollToCategory = null; }

        public bool TryToggleSelection(StratagemKind kind)
        {
            ContractTableParticipant p = FocusedParticipant;
            if (p == null || p.Committed || session.Closed) return false;
            int index = -1;
            for (int i = 0; i < 4; i++) if (p.SelectionSlots[i] == kind) { index = i; break; }
            if (index >= 0) { bool changed = session.TrySelect(p.Column, index, null, out _); if (changed) shownQuote[p.Column] = -1; return changed; }
            for (int i = 0; i < 4; i++) if (!p.SelectionSlots[i].HasValue)
            {
                if (!session.TrySelect(p.Column, i, kind, out _)) return false;
                shownQuote[p.Column] = -1;
                SDLoadoutAudio.Selected(this, kind);
                return true;
            }
            return false;
        }

        public bool PayReady(int column, out string reason)
        {
            reason = "No participant in this column.";
            ContractTableParticipant p = Participant(column);
            if (p == null || session == null || session.Closed) return false;
            session.SetFocus(column);
            if (p.Committed) { reason = "This loadout is already paid and queued."; return false; }
            if (!ContractTableSessions.AtOwnedStation(p.Pawn, table)) { reason = "The operator must arrive at their assigned station."; notices[column] = reason; return false; }
            if (!session.TryPreview(column, out int quote, out _, out reason)) { notices[column] = reason; return false; }
            if (shownQuote[column] < 0) { reason = "Review the displayed total before paying."; notices[column] = reason; return false; }
            if (shownQuote[column] != quote)
            {
                reason = "Price changed to " + quote.ToString("N0") + " silver. Review the new total, then press Pay & ready again.";
                notices[column] = reason;
                return false;
            }
            bool success = session.TryCommit(column, shownQuote[column], out _, out reason);
            notices[column] = success ? null : reason;
            if (success && pickerColumn == column) BackToCards();
            return success;
        }

        public override void PostOpen()
        {
            base.PostOpen();
            SDLoadoutAudio.Update();
        }

        public override void WindowUpdate()
        {
            base.WindowUpdate();
            if (!ContractTableSessions.ValidTable(session) || joinMenu?.IsOpen == true)
            {
                closeAt = -1f;
                return;
            }
            bool occupied = false;
            for (int i = 0; i < session.Participants.Count; i++)
            {
                ContractTableParticipant p = session.Participants[i];
                if (p == null) continue;
                if (!p.Committed) { closeAt = -1f; return; }
                occupied = true;
            }
            // Give the last READY state a moment on screen, even while paused.
            if (!occupied) closeAt = -1f;
            else if (closeAt < 0f) closeAt = Time.realtimeSinceStartup + 1f;
            else if (Time.realtimeSinceStartup >= closeAt) Close();
        }

        public override void PreClose()
        {
            if (joinMenu?.IsOpen == true) joinMenu.Close(false);
            ReleasePortraits();
            session?.Close();
            SDLoadoutAudio.Update();
            base.PreClose();
        }
        void ReleasePortraits()
        {
            foreach (var portrait in portraits) portrait.Reset();
        }
        public override void OnCancelKeyPressed()
        {
            if (PickerOpen) BackToCards(); else Close();
            // Native InnerWindowOnGUI checks Cancel again after its contents.
            // Consume the first dispatch so one Escape backs out only one level.
            Event.current?.Use();
        }
        public override void OnAcceptKeyPressed() { /* Payment requires the explicit per-column button. */ }

        public override void DoWindowContents(Rect inRect)
        {
            // An open window can repaint while Scribe tears down the old map.
            // Do not inspect participant state, paths, portraits or quotes here,
            // and do not release native jobs from the loading screen.
            bool loading = LongEventHandler.AnyEventNowOrWaiting || Current.ProgramState != ProgramState.Playing;
            if (loading || session != null && !ReferenceEquals(session.GameAtOpen, Current.Game))
            {
                ReleasePortraits();
                LastLayout = null;
                GameFont previousFont = Text.Font;
                try
                {
                    Text.Font = GameFont.Small;
                    Widgets.Label(inRect, loading ? "Loading colony… Table loadouts are unavailable until loading finishes."
                        : "This table session belongs to a previous colony. Close it and reopen the Galactic War table.");
                }
                finally { Text.Font = previousFont; }
                return;
            }
            styles.Ensure();
            Color oldColor = GUI.color;
            bool oldEnabled = GUI.enabled;
            GameFont oldFont = Text.Font;
            TextAnchor oldAnchor = Text.Anchor;
            try
            {
                GUI.color = Color.white; Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;
                if (session == null)
                {
                    SDLoadoutDrawing.Label(new Rect(0, 0, inRect.width - 36, 38), "GALACTIC WAR TABLE", styles.Title);
                    SDLoadoutDrawing.Label(new Rect(0, 52, inRect.width, 120), openingFailure ?? "This table session is unavailable.", styles.Body);
                    return;
                }
                if (PickerOpen && (Participant(pickerColumn) == null || Participant(pickerColumn).Committed)) BackToCards();
                DrawHeader(inRect);
                LastLayout = BuildLayout(inRect);
                bool hoverDetails = false;
                for (int c = 0; c < 4; c++)
                    for (int s = 0; s < 4; s++)
                    {
                        StratagemKind? kind = Participant(c)?.SelectionSlots[s];
                        if (kind.HasValue && Mouse.IsOver(LastLayout.Slots[c * 4 + s])) { detailsKind = kind; hoverDetails = true; }
                    }
                for (int c = 0; c < 4; c++) DrawCard(c, LastLayout);
                if (PickerOpen) DrawPicker(LastLayout);
                if (detailsKind.HasValue && (PickerOpen || detailsPinned || hoverDetails)) DrawDetails(LastLayout);
                DrawFooter(inRect);
                HandlePickerKeys();
            }
            finally { GUI.color = oldColor; GUI.enabled = oldEnabled; Text.Font = oldFont; Text.Anchor = oldAnchor; }
        }

        SDContractLoadoutLayout BuildLayout(Rect bounds)
        {
            SDContractLoadoutLayout l = new SDContractLoadoutLayout { Bounds = bounds, Compact = bounds.width < 1040, ScreenOrigin = GUIUtility.GUIToScreenPoint(Vector2.zero) };
            float gap = l.Compact ? 8 : 14, width = (bounds.width - gap * 3) / 4;
            float top = 62, height = Mathf.Max(250, bounds.height - top - 38);
            for (int c = 0; c < 4; c++)
            {
                Rect card = new Rect(bounds.x + c * (width + gap), top, width, height);
                l.Cards[c] = card;
                float slotGap = l.Compact ? 4 : 7;
                float square = Mathf.Min(68, (width - 20 - slotGap * 3) / 4);
                float slotsY = card.yMax - (l.Compact ? 108 : 128) - square;
                for (int s = 0; s < 4; s++) l.Slots[c * 4 + s] = new Rect(card.x + 10 + s * (square + slotGap), slotsY, square, square);
                l.Portraits[c] = new Rect(card.x + 6, card.y + 53, width - 12, Mathf.Max(42, slotsY - card.y - 67));
                l.PayButtons[c] = new Rect(card.x + 10, card.yMax - 59, width - 20, 33);
                l.CancelButtons[c] = new Rect(card.x + 10, card.yMax - 23, width - 20, 20);
            }
            int focus = PickerOpen ? pickerColumn : Mathf.Clamp(session.FocusedColumn, 0, 3);
            Rect portrait = l.Portraits[focus];
            if (l.Compact)
            {
                float workspaceWidth = bounds.width * .36f;
                l.PickerPanel = new Rect(bounds.x, portrait.y, workspaceWidth, portrait.height);
                l.Details = new Rect(bounds.x + workspaceWidth + 8, portrait.y, bounds.width - workspaceWidth - 8, portrait.height);
            }
            else
            {
                l.PickerPanel = portrait;
                int first = focus < 2 ? focus + 1 : 0;
                int last = focus < 2 ? 3 : focus - 1;
                Rect left = l.Portraits[first], right = l.Portraits[last];
                l.Details = new Rect(left.x, portrait.y, right.xMax - left.x, portrait.height);
            }
            int tabsPerRow = l.PickerPanel.width < 348 ? 2 : 4;
            float tabWidth = (l.PickerPanel.width - 12) / tabsPerRow;
            float extra = tabsPerRow == 2 ? 28 : 0;
            for (int i = 0; i < l.CategoryTabs.Length; i++)
                l.CategoryTabs[i] = new Rect(l.PickerPanel.x + 6 + (i % tabsPerRow) * tabWidth, l.PickerPanel.y + 5 + (i / tabsPerRow) * 28, tabWidth, 28);
            l.PickerGrid = new Rect(l.PickerPanel.x + 6, l.PickerPanel.y + 39 + extra, l.PickerPanel.width - 12, Mathf.Max(30, l.PickerPanel.height - 75 - extra));
            l.BackButton = new Rect(l.PickerPanel.x + 6, l.PickerPanel.yMax - 30, (l.PickerPanel.width - 18) * .5f, 25);
            l.ClearButton = new Rect(l.BackButton.xMax + 6, l.BackButton.y, l.BackButton.width, 25);
            return l;
        }

        void DrawHeader(Rect bounds)
        {
            SDLoadoutDrawing.Label(new Rect(0, 0, bounds.width * .62f, 30), "STRATAGEM LOADOUT", styles.Title);
            string sub = session.Closed ? session.CloseReason ?? "Session ended · paid contracts remain queued" : "Choose 1–4 stratagems per operator · each ready button pays for that pawn only";
            SDLoadoutDrawing.Label(new Rect(0, 33, bounds.width - 28, 22), sub, styles.Muted);
        }

        void DrawCard(int column, SDContractLoadoutLayout l)
        {
            Rect card = l.Cards[column];
            ContractTableParticipant p = Participant(column);
            bool focus = column == session.FocusedColumn;
            Rect portrait = l.Portraits[column];
            bool workspace = PickerOpen && (portrait.Overlaps(l.PickerPanel) || portrait.Overlaps(l.Details));
            if (workspace)
            {
                Widgets.DrawBoxSolid(new Rect(card.x, card.y, card.width, 53), SDLoadoutDrawing.Panel);
                Widgets.DrawBoxSolid(new Rect(card.x, portrait.yMax, card.width, card.yMax - portrait.yMax), SDLoadoutDrawing.Panel);
            }
            else Widgets.DrawBoxSolid(card, SDLoadoutDrawing.Panel);
            SDLoadoutDrawing.Border(card, focus ? SDLoadoutDrawing.Yellow : SDLoadoutDrawing.Edge, focus ? 2 : 1);
            Rect header = new Rect(card.x + 10, card.y + 8, card.width - 20, 25);
            string name = (column + 1) + "  " + (p?.Pawn?.LabelShortCap ?? "OPEN SLOT").ToString().ToUpperInvariant();
            SDLoadoutDrawing.FittedLabel(header, name, styles.CardTitle, 11);
            TooltipHandler.TipRegion(header, name);
            if (p != null && Widgets.ButtonInvisible(header)) FocusColumn(column);
            if (p == null)
            {
                portraits[column].Reset();
                portraitAngles[column] = 0f;
                portraitGazes[column] = 0;
                SDLoadoutDrawing.Label(new Rect(card.x + 10, card.y + 39, card.width - 20, 65), "Choose a colonist to join this table.\nJoining fills the earliest open column.", styles.Muted);
                if (!session.Closed && SDLoadoutDrawing.Button(l.PayButtons[column], "JOIN PAWN", styles.Button, true, false)) OpenJoinMenu();
                return;
            }
            var station = p.State;
            string state = p.Committed ? "READY · CONTRACT QUEUED" : station == ContractTableParticipantState.AtStation ? "AT STATION" : station == ContractTableParticipantState.Approaching ? "APPROACHING" : "UNAVAILABLE";
            SDLoadoutDrawing.Label(new Rect(card.x + 10, card.y + 33, card.width - 20, 19), state, p.Committed ? styles.YellowSmall : styles.Muted);
            if (!workspace)
            {
                Widgets.DrawBoxSolid(portrait, new Color(.065f, .075f, .078f));
                if (p.Pawn != null && Event.current.type == EventType.Repaint)
                    portraits[column].Draw(portrait, p, out portraitAngles[column], out portraitGazes[column]);
                SDLoadoutDrawing.Label(new Rect(portrait.x + 6, portrait.yMax - 23, portrait.width - 12, 21), p.Committed ? "PAID LOADOUT LOCKED" : "SELECT A STRATAGEM SQUARE", styles.SmallCenter);
            }
            for (int s = 0; s < 4; s++)
            {
                Rect slot = l.Slots[column * 4 + s];
                StratagemKind? kind = p.SelectionSlots[s];
                bool selected = PickerHasTarget && pickerColumn == column && pickerSlot == s;
                Widgets.DrawBoxSolid(slot, new Color(.08f, .09f, .09f));
                if (kind.HasValue) SDCommands.DrawCatalogueIcon(slot.ContractedBy(3), kind.Value);
                else if (p.SelectionSlots.Contains(StratagemKind.AbsoluteDemocracy))
                {
                    SDLoadoutDrawing.FittedLabel(new Rect(slot.x + 1, slot.center.y - 9, slot.width - 2, 18), "LOCKED", styles.SmallCenter, 8);
                    SDLoadoutDrawing.Border(slot, SDLoadoutDrawing.Edge, 1);
                    continue;
                }
                else SDLoadoutDrawing.Label(slot, "+", styles.EmptySlot);
                SDLoadoutDrawing.Border(slot, selected ? SDLoadoutDrawing.Yellow : kind.HasValue ? SDCommands.IconFrameColor(kind.Value) : SDLoadoutDrawing.Edge, selected ? 2 : 1);
                if (!p.Committed && !session.Closed && Widgets.ButtonInvisible(slot)) OpenPicker(column, s);
            }
            float costsY = l.Slots[column * 4].yMax + 6;
            bool valid = session.TryPreview(column, out int quote, out int available, out string quoteReason);
            if (Event.current.type == EventType.Repaint) shownQuote[column] = valid ? quote : -1;
            bool previewFleet = !valid && pickerColumn == column && detailsKind == StratagemKind.AbsoluteDemocracy;
            int hire = SDService.HireFee(p.SelectedKinds);
            int fee = Mathf.Max(0, quote - hire);
            string total = quote.ToString("N0") + " silver";
            string cost = p.Committed ? "PREPAID · #" + p.CommittedContractId
                : valid && quote == 0 ? "Free loadout"
                : valid ? "Cost  " + (l.Compact ? "" : hire.ToString("N0") + " + " + fee.ToString("N0") + " = ") + total
                : previewFleet ? SDService.FleetPrice.ToString("N0") + " fleet fee + legendary stratagem"
                : SDService.SingleShipPrice.ToString("N0") + " ship fee + selected items";
            Rect costRect = new Rect(card.x + 10, costsY, card.width - 20, 21);
            SDLoadoutDrawing.FittedLabel(costRect, cost, styles.Cost, 10);
            Rect hintRect = new Rect(card.x + 10, costsY + 21, card.width - 20, Mathf.Max(20, l.PayButtons[column].y - costsY - 24));
            int shortfall = valid ? Math.Max(0, quote - available) : 0;
            bool ready = !p.Committed && !session.Closed && valid && shortfall == 0 && station == ContractTableParticipantState.AtStation;
            if (valid)
            {
                // Every pawn draws from the same live stacks. Picker notices must never hide this balance.
                string balance = "Available  " + available.ToString("N0") + " silver";
                string notice = notices[column];
                string tip = "Only allowed silver this pawn can reach on this map counts. Paying for one pawn reduces the balance for others.";
                if (!string.IsNullOrEmpty(notice)) tip += "\n\n" + notice;
                if (!l.Compact && !string.IsNullOrEmpty(notice))
                {
                    Rect note = new Rect(hintRect.x, hintRect.y + 19, hintRect.width, hintRect.height - 19);
                    string line = styles.Muted.CalcSize(new GUIContent(notice)).x > note.width ? "Hover here for details" : notice;
                    SDLoadoutDrawing.FittedLabel(note, line, styles.Muted, 10);
                }
                SDLoadoutDrawing.FittedLabel(new Rect(hintRect.x, hintRect.y, hintRect.width, 19), balance, shortfall > 0 ? styles.YellowSmall : styles.Small, 10);
                string feeLabel = p.SelectionSlots.Contains(StratagemKind.AbsoluteDemocracy) ? " fleet fee + " : " ship fee + ";
                TooltipHandler.TipRegion(costRect, hire.ToString("N0") + feeLabel + fee.ToString("N0") + " loadout = " + total);
                TooltipHandler.TipRegion(hintRect, tip);
                if (!ready) TooltipHandler.TipRegion(l.PayButtons[column], shortfall > 0 ? tip : "Wait for this pawn to reach the table before paying.");
            }
            else
            {
                string hint = p.Committed ? (p.SelectionSlots.Contains(StratagemKind.AbsoluteDemocracy) ? "Mark the target with the gold command." : "Activation is a separate signal-ball throw.") : quoteReason ?? notices[column] ?? p.LastFailure;
                SDLoadoutDrawing.FittedLabel(hintRect, hint ?? "", styles.Small, 10);
                TooltipHandler.TipRegion(hintRect, hint ?? "");
            }
            string button = p.Committed ? "READY" : !valid ? "CHOOSE STRATAGEMS"
                : shortfall > 0 ? shortfall.ToString("N0") + " SILVER SHORT"
                : !ready ? "AWAITING ARRIVAL" : quote == 0 ? "READY FOR FREE" : "PAY " + quote.ToString("N0") + " & READY";
            if (SDLoadoutDrawing.Button(l.PayButtons[column], button, styles.Button, ready, p.Committed || ready)
                && !PayReady(column, out string failed) && !string.IsNullOrEmpty(failed)) SDService.Reject(failed);
            if (!p.Committed && !session.Closed && SDLoadoutDrawing.Button(l.CancelButtons[column], "Leave table", styles.SmallCenter, true, false))
            {
                session.Remove(column);
                shownQuote[column] = -1; notices[column] = null;
                if (pickerColumn == column) BackToCards();
            }
        }

        void OpenJoinMenu()
        {
            if (table?.Map == null || session.Closed) return;
            HashSet<Pawn> joined = new HashSet<Pawn>(session.Participants.Where(p => p != null).Select(p => p.Pawn));
            List<FloatMenuOption> options = table.Map.mapPawns.FreeColonistsSpawned.Where(p => !joined.Contains(p) && GameComponent_SD.ConsoleReady(p, table))
                .OrderBy(p => p.LabelShort).Select(p => new FloatMenuOption(p.LabelShortCap, () =>
                {
                    if (!IsOpen || !ContractTableSessions.ValidTable(session)) return;
                    if (!ContractTableSessions.TryJoin(table, new[] { p }, out _, out string reason)) SDService.Reject(reason);
                })).ToList();
            if (options.Count == 0) { SDService.Reject("No eligible unjoined operator can reach this Galactic War table."); return; }
            closeAt = -1f;
            joinMenu = new FloatMenu(options) { forcePause = false };
            Find.WindowStack.Add(joinMenu);
        }

        void DrawPicker(SDContractLoadoutLayout l)
        {
            Rect panel = l.PickerPanel;
            Widgets.DrawBoxSolid(panel, SDLoadoutDrawing.Overlay);
            SDLoadoutDrawing.Border(panel, SDLoadoutDrawing.Yellow, 1);
            IReadOnlyList<StratagemKind> kinds = AllEligibleKinds;
            int columns = l.PickerGrid.width < 230 ? 3 : 4;
            float gap = 7, side = Mathf.Min(66, (l.PickerGrid.width - 19 - gap * (columns - 1)) / columns), step = side + 23;
            var groups = new[]
            {
                Tuple.Create(SDLoadoutCategory.Offensive, kinds.Any(k => StratagemRegistryV1.Provider(k)?.group == SDLoadoutCategory.Offensive) ? "OFFENSIVE" : "OFFENSIVE / ORBITALS", kinds.Where(k => CategoryFor(k) == SDLoadoutCategory.Offensive && !EagleService.IsEagle(k)).ToList()),
                Tuple.Create(SDLoadoutCategory.Offensive, "EAGLES", kinds.Where(EagleService.IsEagle).ToList()),
                Tuple.Create(SDLoadoutCategory.Supply, kinds.Any(k => CategoryFor(k) == SDLoadoutCategory.Supply && StratagemRegistryV1.External(k)) ? "SUPPLY" : "SUPPLY / SUPPORT WEAPONS", kinds.Where(k => CategoryFor(k) == SDLoadoutCategory.Supply).ToList()),
                Tuple.Create(SDLoadoutCategory.Defensive, "DEFENSIVE", kinds.Where(k => CategoryFor(k) == SDLoadoutCategory.Defensive).ToList()),
                Tuple.Create(SDLoadoutCategory.Legendary, "LEGENDARY", kinds.Where(k => CategoryFor(k) == SDLoadoutCategory.Legendary).ToList())
            }.Where(g => g.Item3.Count > 0).ToList();
            float contentHeight = 0;
            foreach (var group in groups)
            {
                if (!l.categoryStarts.ContainsKey(group.Item1)) l.categoryStarts.Add(group.Item1, contentHeight);
                contentHeight += 22 + Mathf.Ceil(group.Item3.Count / (float)columns) * step;
            }
            // A trailing viewport lets every category button snap its heading
            // to the top, including the short final legendary section.
            if (l.categoryStarts.Count > 0) contentHeight = Mathf.Max(contentHeight, l.categoryStarts.Values.Max() + l.PickerGrid.height);
            Rect view = new Rect(0, 0, l.PickerGrid.width - 18, Mathf.Max(l.PickerGrid.height, contentHeight));
            foreach (SDLoadoutCategory category in Enum.GetValues(typeof(SDLoadoutCategory)))
                if (SDLoadoutDrawing.Button(l.CategoryTabs[(int)category], category.ToString().ToUpperInvariant(), styles.Tab, l.categoryStarts.ContainsKey(category), category == pickerCategory)) SetPickerCategory(category);
            if (scrollToCategory.HasValue)
            {
                if (l.categoryStarts.TryGetValue(scrollToCategory.Value, out float sectionY)) pickerScroll.y = sectionY;
                scrollToCategory = null;
            }
            l.pickerIcons.Clear();
            Widgets.BeginScrollView(l.PickerGrid, ref pickerScroll, view);
            try
            {
                l.PickerScroll = pickerScroll; l.PickerContentHeight = view.height;
                pickerCategory = l.categoryStarts.Where(p => p.Value <= pickerScroll.y + .5f).OrderByDescending(p => p.Value).Select(p => p.Key).FirstOrDefault();
                float y = 0;
                foreach (var group in groups)
                {
                    SDLoadoutDrawing.Label(new Rect(1, y, view.width, 19), group.Item2, group.Item1 == SDLoadoutCategory.Legendary ? styles.YellowSmall : styles.Muted); y += 22;
                    for (int i = 0; i < group.Item3.Count; i++)
                    {
                        StratagemKind kind = group.Item3[i];
                        Rect icon = new Rect((i % columns) * (side + gap), y + (i / columns) * step, side, side);
                        ContractTableParticipant p = Participant(pickerColumn);
                        bool duplicate = p != null && p.SelectionSlots.Where((_, slot) => slot != pickerSlot).Any(k => k == kind);
                        bool selected = PickerHasTarget && p != null && p.SelectionSlots[pickerSlot] == kind;
                        Widgets.DrawBoxSolid(icon, SDLoadoutDrawing.Panel);
                        Color before = GUI.color; GUI.color = duplicate ? new Color(.38f, .38f, .38f) : Color.white;
                        SDCommands.DrawCatalogueIcon(icon.ContractedBy(2), kind); GUI.color = before;
                        bool highlighted = selected || detailsKind == kind;
                        SDLoadoutDrawing.Border(icon, highlighted ? SDLoadoutDrawing.Yellow : SDCommands.IconFrameColor(kind), highlighted ? 2 : 1);
                        Rect screenLocal = new Rect(l.PickerGrid.x + icon.x, l.PickerGrid.y + icon.y - pickerScroll.y, icon.width, icon.height);
                        l.pickerIcons[kind] = screenLocal;
                        if (Mouse.IsOver(icon)) { detailsKind = kind; keyboardIndex = kinds.ToList().IndexOf(kind); }
                        StratagemDef def = StratagemDef.For(kind);
                        bool priced = TryDisplayPrice(def, out int price, out _);
                        SDLoadoutDrawing.Label(new Rect(icon.x, icon.yMax + 2, side, 18), priced ? price.ToString("N0") : "N/A", styles.SmallCenter);
                        if (PickerHasTarget && !duplicate && priced && Widgets.ButtonInvisible(icon)) { ChooseFromPicker(kind); return; }
                    }
                    y += Mathf.Ceil(group.Item3.Count / (float)columns) * step;
                }
            }
            finally { Widgets.EndScrollView(); }
            if (SDLoadoutDrawing.Button(l.BackButton, "BACK", styles.SmallCenter, true, false)) BackToCards();
            if (SDLoadoutDrawing.Button(l.ClearButton, "CLEAR SLOT", styles.SmallCenter, PickerHasTarget && Participant(pickerColumn)?.SelectionSlots[pickerSlot].HasValue == true, false)) ClearPickerSlot(out _);
        }

        void DrawDetails(SDContractLoadoutLayout l)
        {
            StratagemDef def = StratagemDef.For(detailsKind.Value);
            Rect r = l.Details;
            Widgets.DrawBoxSolid(r, SDLoadoutDrawing.Overlay);
            SDLoadoutDrawing.Border(r, SDCommands.IconFrameColor(def.kind), 1);
            string category = CategoryFor(def.kind).ToString().ToUpperInvariant();
            if (StratagemRegistryV1.HasProvider(def.kind))
            {
                if (!def.category.NullOrEmpty()) category += " / " + def.category.ToUpperInvariant();
            }
            else if (CategoryFor(def.kind) == SDLoadoutCategory.Offensive) category += EagleService.IsEagle(def.kind) ? " / EAGLE" : " / ORBITAL";
            bool priced = TryDisplayPrice(def, out int price, out string reason);
            string inclusion = priced ? "INCLUSION  " + price.ToString("N0") + " SILVER" : "UNAVAILABLE · " + reason;
            if (priced && def.kind == StratagemKind.AbsoluteDemocracy)
                inclusion = l.Compact ? "TOTAL  " + ((long)price + SDService.FleetPrice).ToString("N0") + " SILVER"
                    : ((long)price + SDService.FleetPrice).ToString("N0") + " SILVER · FLEET FEE INCLUDED";
            string statistics = StatisticsText(def);
            Rect stats, desc;
            GUIStyle statisticsStyle;
            if (l.Compact)
            {
                // At short logical resolutions the description needs the full
                // portrait height. Metadata uses a separate sidebar instead of
                // consuming most of that height above the full wrapped text.
                float sidebar = Mathf.Clamp(r.width * .32f, 170, 210);
                Rect icon = new Rect(r.x + 10, r.y + 9, 36, 36);
                SDCommands.DrawCatalogueIcon(icon, def.kind);
                SDLoadoutDrawing.FittedLabel(new Rect(icon.xMax + 10, r.y + 8, sidebar - 66, 38), category, styles.Muted, 10);
                SDLoadoutDrawing.FittedLabel(new Rect(r.x + 10, r.y + 51, sidebar - 20, 35), def.LabelCap.ToString().ToUpperInvariant(), styles.DetailTitle, 10);
                SDLoadoutDrawing.FittedLabel(new Rect(r.x + 10, r.y + 89, sidebar - 20, 20), inclusion, styles.Cost, 10);
                stats = new Rect(r.x + 10, r.y + 114, sidebar - 20, Mathf.Max(1, r.height - 124));
                statisticsStyle = SDLoadoutDrawing.FitStyle(stats, statistics, styles.Small, 10);
                Widgets.DrawBoxSolid(new Rect(r.x + sidebar, r.y + 10, 1, r.height - 20), SDLoadoutDrawing.Edge);
                desc = new Rect(r.x + sidebar + 12, r.y + 10, r.width - sidebar - 24, r.height - 20);
            }
            else
            {
                bool shortPanel = r.height < 260;
                float iconSide = Mathf.Min(shortPanel ? 36 : 54, r.width * .14f);
                Rect icon = new Rect(r.x + 12, r.y + (shortPanel ? 8 : 12), iconSide, iconSide);
                SDCommands.DrawCatalogueIcon(icon, def.kind);
                SDLoadoutDrawing.Label(new Rect(icon.xMax + 12, r.y + (shortPanel ? 6 : 10), r.width - iconSide - 38, 18), category, styles.Muted);
                SDLoadoutDrawing.FittedLabel(new Rect(icon.xMax + 12, r.y + (shortPanel ? 23 : 29), r.width - iconSide - 38, shortPanel ? 27 : 38), def.LabelCap.ToString().ToUpperInvariant(), styles.DetailTitle, 12);
                Rect cost = new Rect(r.x + 14, Mathf.Max(r.y + (shortPanel ? 51 : 72), icon.yMax + 8), r.width - 28, shortPanel ? 19 : 23);
                SDLoadoutDrawing.Label(cost, inclusion, styles.Cost);
                float statisticsHeight = styles.Small.CalcHeight(new GUIContent(statistics), r.width - 28);
                stats = new Rect(r.x + 14, cost.yMax + 4, r.width - 28, statisticsHeight);
                statisticsStyle = styles.Small;
                desc = new Rect(r.x + 14, stats.yMax + 7, r.width - 28, Mathf.Max(1, r.yMax - stats.yMax - 21));
            }
            l.Statistics = stats; l.StatisticsText = statistics;
            l.StatisticsFontSize = statisticsStyle.fontSize;
            l.StatisticsRequiredHeight = statisticsStyle.CalcHeight(new GUIContent(statistics), stats.width);
            l.StatisticsFits = l.StatisticsRequiredHeight <= stats.height + .5f;
            SDLoadoutDrawing.Label(stats, statistics, statisticsStyle);
            l.Description = desc;
            GUIStyle body = SDLoadoutDrawing.FitStyle(desc, DescriptionText(def), styles.Body, 10);
            l.DescriptionFontSize = body.fontSize;
            l.DescriptionRequiredHeight = body.CalcHeight(new GUIContent(DescriptionText(def)), desc.width);
            l.DescriptionFits = l.DescriptionRequiredHeight <= desc.height + .5f;
            SDLoadoutDrawing.Label(desc, DescriptionText(def), body);
        }

        void DrawFooter(Rect bounds)
        {
            bool paused = Find.TickManager?.Paused == true;
            string text = paused ? "GAME PAUSED · resume to let pawns reach the table."
                : "Each Ready button pays for one pawn. Closing cancels unpaid loadouts.";
            SDLoadoutDrawing.FittedLabel(new Rect(0, bounds.height - 28, bounds.width - 130, 26), text, styles.Muted, 10);
            if (SDLoadoutDrawing.Button(new Rect(bounds.width - 117, bounds.height - 29, 117, 27), "CLOSE", styles.Button, true, false)) Close();
        }

        void HandlePickerKeys()
        {
            Event e = Event.current;
            if (!PickerOpen || e.type != EventType.KeyDown || !Find.WindowStack.CurrentWindowGetsInput) return;
            IReadOnlyList<StratagemKind> kinds = AllEligibleKinds;
            if (kinds.Count == 0) return;
            int columns = LastLayout.PickerGrid.width < 230 ? 3 : 4;
            int delta = e.keyCode == KeyCode.RightArrow ? 1 : e.keyCode == KeyCode.LeftArrow ? -1 : e.keyCode == KeyCode.DownArrow ? columns : e.keyCode == KeyCode.UpArrow ? -columns : 0;
            if (delta != 0)
            {
                keyboardIndex = Mathf.Clamp(keyboardIndex + delta, 0, kinds.Count - 1);
                detailsKind = kinds[keyboardIndex];
                if (LastLayout.pickerIcons.TryGetValue(kinds[keyboardIndex], out Rect target))
                {
                    if (target.y < LastLayout.PickerGrid.y) pickerScroll.y = Mathf.Max(0, pickerScroll.y - (LastLayout.PickerGrid.y - target.y));
                    if (target.yMax > LastLayout.PickerGrid.yMax) pickerScroll.y += target.yMax - LastLayout.PickerGrid.yMax;
                }
                e.Use();
            }
            else if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { ChooseFromPicker(kinds[Mathf.Clamp(keyboardIndex, 0, kinds.Count - 1)]); e.Use(); }
            else if (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace) { ClearPickerSlot(out _); e.Use(); }
        }

        public static string DescriptionText(StratagemDef def)
        {
            string body = (def.role ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            int paragraphEnd = body.IndexOf("\n\n", StringComparison.Ordinal);
            return (paragraphEnd < 0 ? body : body.Substring(0, paragraphEnd)).Trim();
        }
        public static string StatisticsText(StratagemDef def)
        {
            if (def.kind == StratagemKind.AbsoluteDemocracy)
                return "1 use · 4 ships · 44-cell radius\nFirst impact " + TickSeconds(def.callInTicks) + " after assembly";
            int flight = def.kind == StratagemKind.OrbitalNapalm ? OrbitalBarrageProfiles.Napalm.flightTicks
                : def.kind == StratagemKind.Airburst ? AirburstStrike.FirstHitTicks
                : (def.kind == StratagemKind.OrbitalSmoke || OrbitalFields.IsOrbital(def.kind)) ? SmokeStrike.FlightTicks
                : def.kind == StratagemKind.EagleSmoke || def.kind == StratagemKind.EagleGas || def.kind == StratagemKind.EagleNapalm ? EagleAirstrikes.FlightTicks
                : def.kind == StratagemKind.ClusterBomb ? EagleCluster.FirstHit
                : def.kind == StratagemKind.RocketPods ? EagleRockets.FlightTicks : 0;
            string clocks = (flight == 0 ? "Call-in " : SmokeStrike.IsSmoke(def.kind) ? "First smoke " : "First impact ") + TickSeconds(def.callInTicks + flight) + " · Cooldown " + (def.cooldownTicks > 0 ? TickSeconds(def.cooldownTicks) : "none");
            string uses;
            if (StratagemRegistryV1.Provider(def.kind)?.oncePerHire == true) uses = "1 call per hire";
            else if (EagleService.IsEagle(def.kind)) uses = EagleService.MaximumStock(def.kind) + " calls before shared rearm · Rearm " + TickSeconds(EagleService.RearmTicks);
            else if (def.kind == StratagemKind.Laser) uses = laserHireUses + " calls per hire";
            else if (EquipmentCatalogue.IsRepeatableWeapon(def.kind)) uses = "Unlimited calls while the destroyer is active";
            else if (EquipmentCatalogue.IsWeapon(def.kind)) uses = "1 delivery call per hire";
            else uses = "Unlimited calls while the destroyer is active";
            return clocks + "\n" + uses;
        }
        static string TickSeconds(int ticks) => (Mathf.Max(0, ticks) / 60f).ToString("0.##") + "s";
        public static float DescriptionContentHeight(StratagemDef def, float width)
        {
            GameFont original = Text.Font;
            try { Text.Font = GameFont.Small; return Text.CalcHeight(DescriptionText(def), Mathf.Max(40, width)) + 4; }
            finally { Text.Font = original; }
        }
        public static float CatalogueRowHeight(StratagemDef def, float rowWidth) => Mathf.Max(178, 68 + DescriptionContentHeight(def, rowWidth - 16));
        static bool TryDisplayPrice(StratagemDef def, out int price, out string reason)
            => SDService.TryPrice(def, null, out price, out reason);
    }

    // Drag selection has no click chronology: correct this list before dispatching jobs.
    public sealed class Dialog_SDContractIntake : Window
    {
        readonly Thing table;
        readonly List<Pawn> ordered;
        readonly Action<List<Pawn>> approach;
        readonly SDLoadoutStyles styles = new SDLoadoutStyles();
        public IReadOnlyList<Pawn> OrderedPawns => ordered.AsReadOnly();
        public Thing ContractTable => table;
        public override Vector2 InitialSize => new Vector2(Mathf.Min(620, UI.screenWidth - 40), 420);
        public Dialog_SDContractIntake(Thing table, IEnumerable<Pawn> orderedPawns, Action<List<Pawn>> approach)
        {
            this.table = table; ordered = (orderedPawns ?? Enumerable.Empty<Pawn>()).Where(p => p != null).Distinct().ToList(); this.approach = approach;
            forcePause = false; absorbInputAroundWindow = false; closeOnClickedOutside = false; doCloseX = true; closeOnAccept = false; preventCameraMotion = false; onlyOneOfTypeAllowed = false;
        }
        public bool Move(int index, int direction)
        {
            int target = index + direction;
            if (index < 0 || index >= ordered.Count || target < 0 || target >= ordered.Count || Math.Abs(direction) != 1) return false;
            Pawn pawn = ordered[index]; ordered[index] = ordered[target]; ordered[target] = pawn; return true;
        }
        public bool Approach()
        {
            if (ordered.Count < 1 || ordered.Count > 4 || approach == null) return false;
            List<Pawn> snapshot = new List<Pawn>(ordered);
            Close(); approach(snapshot); return true;
        }
        public override void OnAcceptKeyPressed() { }
        public override void DoWindowContents(Rect inRect)
        {
            styles.Ensure();
            SDLoadoutDrawing.Label(new Rect(0, 0, inRect.width - 25, 36), "ASSIGN LOADOUT COLUMNS", styles.Title);
            SDLoadoutDrawing.Label(new Rect(0, 42, inRect.width, 56), "Group selection has no individual click order. Confirm the numbered columns before everyone approaches the table.", styles.Body);
            for (int i = 0; i < Mathf.Min(4, ordered.Count); i++)
            {
                int index = i;
                Rect row = new Rect(0, 108 + i * 49, inRect.width, 43);
                Widgets.DrawBoxSolid(row, SDLoadoutDrawing.Panel);
                SDLoadoutDrawing.Label(new Rect(12, row.y + 7, row.width - 120, 30), (i + 1) + "  " + ordered[i].LabelShortCap, styles.CardTitle);
                if (SDLoadoutDrawing.Button(new Rect(row.xMax - 93, row.y + 5, 39, 32), "↑", styles.Button, i > 0, false)) Move(index, -1);
                if (SDLoadoutDrawing.Button(new Rect(row.xMax - 47, row.y + 5, 39, 32), "↓", styles.Button, i < ordered.Count - 1, false)) Move(index, 1);
            }
            bool valid = ordered.Count > 0 && ordered.Count <= 4;
            if (!valid) SDLoadoutDrawing.Label(new Rect(0, inRect.height - 66, inRect.width, 25), "Select between one and four operators.", styles.Body);
            if (SDLoadoutDrawing.Button(new Rect(0, inRect.height - 40, inRect.width - 135, 36), "APPROACH TABLE", styles.Button, valid, true)) Approach();
            if (SDLoadoutDrawing.Button(new Rect(inRect.width - 125, inRect.height - 40, 125, 36), "CANCEL", styles.Button, true, false)) Close();
        }
    }

    internal sealed class SDLoadoutStyles
    {
        public GUIStyle Title, CardTitle, Body, Muted, Cost, Button, Tab, Small, SmallCenter, YellowSmall, EmptySlot, DetailTitle;
        public void Ensure()
        {
            if (Title != null) return;
            GameFont before = Text.Font;
            try
            {
                Text.Font = GameFont.Small;
                GUIStyle basis = new GUIStyle(Text.CurFontStyle);
                Title = Make(basis, 23, FontStyle.Bold, SDLoadoutDrawing.Ivory);
                CardTitle = Make(basis, 17, FontStyle.Bold, SDLoadoutDrawing.Ivory);
                Body = Make(basis, 15, FontStyle.Normal, SDLoadoutDrawing.Ivory, true);
                Muted = Make(basis, 12, FontStyle.Normal, new Color(.65f, .69f, .68f));
                Cost = Make(basis, 13, FontStyle.Bold, SDLoadoutDrawing.Ivory);
                Button = Make(basis, 13, FontStyle.Bold, SDLoadoutDrawing.Ivory); Button.alignment = TextAnchor.MiddleCenter;
                Tab = Make(basis, 11, FontStyle.Bold, SDLoadoutDrawing.Ivory); Tab.alignment = TextAnchor.MiddleCenter;
                Small = Make(basis, 12, FontStyle.Normal, new Color(.76f, .79f, .77f), true);
                SmallCenter = Make(basis, 11, FontStyle.Normal, SDLoadoutDrawing.Ivory); SmallCenter.alignment = TextAnchor.MiddleCenter;
                YellowSmall = Make(basis, 12, FontStyle.Bold, SDLoadoutDrawing.Yellow);
                EmptySlot = Make(basis, 28, FontStyle.Normal, new Color(.43f, .47f, .46f)); EmptySlot.alignment = TextAnchor.MiddleCenter;
                DetailTitle = Make(basis, 21, FontStyle.Bold, SDLoadoutDrawing.Ivory, true);
            }
            finally { Text.Font = before; }
        }
        static GUIStyle Make(GUIStyle source, int size, FontStyle weight, Color color, bool wrap = false)
        {
            GUIStyle style = new GUIStyle(source) { fontSize = size, fontStyle = weight, wordWrap = wrap, alignment = TextAnchor.UpperLeft, clipping = TextClipping.Clip };
            style.normal.textColor = color;
            return style;
        }
    }

    internal static class SDLoadoutDrawing
    {
        internal static readonly Color Ivory = new Color(254f / 255f, 1f, 239f / 255f);
        internal static readonly Color Yellow = new Color(.94f, .82f, .19f);
        internal static readonly Color Panel = new Color(.075f, .085f, .09f, .98f);
        internal static readonly Color Overlay = new Color(.055f, .065f, .07f);
        internal static readonly Color Edge = new Color(.28f, .32f, .32f);
        internal static void Label(Rect rect, string text, GUIStyle style)
        {
            // A small text shadow keeps headers and controls legible across UI scales.
            Color before = GUI.contentColor;
            try
            {
                GUI.contentColor = new Color(0, 0, 0, before.a * .9f);
                GUI.Label(new Rect(rect.x + 1, rect.y + 1, rect.width, rect.height), text ?? "", style);
            }
            finally { GUI.contentColor = before; }
            GUI.Label(rect, text ?? "", style);
        }
        internal static void FittedLabel(Rect rect, string text, GUIStyle source, int minimumSize)
        {
            Label(rect, text, FitStyle(rect, text, source, minimumSize));
        }
        internal static GUIStyle FitStyle(Rect rect, string text, GUIStyle source, int minimumSize)
        {
            GUIStyle style = new GUIStyle(source) { wordWrap = true };
            while (style.fontSize > minimumSize && style.CalcHeight(new GUIContent(text ?? ""), rect.width) > rect.height) style.fontSize--;
            return style;
        }
        internal static void Border(Rect r, Color color, float thickness)
        {
            Widgets.DrawBoxSolid(new Rect(r.x, r.y, r.width, thickness), color);
            Widgets.DrawBoxSolid(new Rect(r.x, r.yMax - thickness, r.width, thickness), color);
            Widgets.DrawBoxSolid(new Rect(r.x, r.y + thickness, thickness, r.height - thickness * 2), color);
            Widgets.DrawBoxSolid(new Rect(r.xMax - thickness, r.y + thickness, thickness, r.height - thickness * 2), color);
        }
        internal static bool Button(Rect rect, string text, GUIStyle style, bool enabled, bool yellow)
        {
            bool hover = Mouse.IsOver(rect);
            Widgets.DrawBoxSolid(rect, yellow ? new Color(.36f, .32f, .09f) : hover && enabled ? new Color(.18f, .21f, .21f) : new Color(.11f, .13f, .13f));
            Border(rect, yellow ? Yellow : enabled ? Edge : new Color(.18f, .2f, .2f), 1);
            Color before = GUI.color; GUI.color = enabled || yellow ? Color.white : new Color(.5f, .5f, .5f);
            Label(rect, text, style); GUI.color = before;
            return enabled && Widgets.ButtonInvisible(rect);
        }
    }
}
