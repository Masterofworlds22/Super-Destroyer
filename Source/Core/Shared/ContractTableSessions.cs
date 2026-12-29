using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace SuperDestroyer
{
    public enum ContractTableParticipantState { Approaching, AtStation, Committed, Unavailable }

    // These drafts deliberately implement no IExposable. Only the existing paid
    // ContractRecord is persistent; a loaded station job has no session owner.
    public sealed class ContractTableParticipant
    {
        readonly StratagemKind?[] choices = new StratagemKind?[4];
        readonly IReadOnlyList<StratagemKind?> selectionView;
        internal readonly ContractTableSession Session;
        internal readonly Map StationMap;
        internal Job StationJob;
        internal bool Released, Removed, Committing;
        internal JobCondition DeferredReleaseCondition = JobCondition.InterruptForced;
        internal bool DeferredEndCurrentJob = true;
        internal long ArrivalOrder;
        public Pawn Pawn { get; }
        public int Column { get; }
        public IntVec3 StationCell { get; }
        public IReadOnlyList<StratagemKind?> SelectionSlots => selectionView;
        public IReadOnlyList<StratagemKind> SelectedKinds => Array.AsReadOnly(choices.Where(x => x.HasValue).Select(x => x.Value).ToArray());
        public int CommittedContractId { get; internal set; }
        public bool Committed => CommittedContractId > 0;
        public string LastFailure { get; internal set; }
        public ContractTableParticipantState State => Committed ? ContractTableParticipantState.Committed
            : Removed || Session.Closed ? ContractTableParticipantState.Unavailable
            : ContractTableSessions.AtOwnedStation(Pawn, Session.Table) ? ContractTableParticipantState.AtStation
            : ContractTableParticipantState.Approaching;

        internal ContractTableParticipant(ContractTableSession session, Pawn pawn, int column, IntVec3 station)
        {
            Session = session; Pawn = pawn; Column = column; StationCell = station; StationMap = session.MapAtOpen;
            selectionView = Array.AsReadOnly(choices);
        }
        internal void SetChoice(int slot, StratagemKind? value) => choices[slot] = value;
        internal void DiscardDraft() { for (int i = 0; i < choices.Length; i++) choices[i] = null; }
    }

    public sealed class ContractTableSession
    {
        readonly ContractTableParticipant[] participants = new ContractTableParticipant[4];
        readonly IReadOnlyList<ContractTableParticipant> participantView;
        internal readonly Game GameAtOpen;
        internal readonly Map MapAtOpen;
        internal readonly IntVec3 PositionAtOpen;
        internal readonly Rot4 RotationAtOpen;
        internal readonly int Id;
        volatile bool closed;
        long arrivalSequence;
        public Thing Table { get; }
        public IReadOnlyList<ContractTableParticipant> Participants => participantView;
        public bool Closed => closed;
        public int FocusedColumn { get; private set; } = -1;
        public string CloseReason { get; private set; }
        public string LastFailure { get; internal set; }

        internal ContractTableSession(Thing table, int id)
        {
            Table = table; Id = id; GameAtOpen = Current.Game; MapAtOpen = table.Map;
            PositionAtOpen = table.Position; RotationAtOpen = table.Rotation;
            participantView = Array.AsReadOnly(participants);
        }
        internal void Put(ContractTableParticipant participant) => participants[participant.Column] = participant;
        internal void Forget(ContractTableParticipant participant)
        { if (ReferenceEquals(participants[participant.Column], participant)) participants[participant.Column] = null; }
        internal void Arrived(ContractTableParticipant participant)
        { if (participant.ArrivalOrder == 0) participant.ArrivalOrder = ++arrivalSequence; }
        public void SetFocus(int column)
        {
            if (!ContractTableSessions.CanQuery(this)) { LastFailure = ContractTableSessions.UnavailableReason(this); return; }
            if (!Closed && column >= 0 && column < 4 && participants[column] != null && !participants[column].Committed)
                FocusedColumn = column;
        }
        bool Editable(int column, out ContractTableParticipant participant, out string reason)
        {
            participant = null;
            if (!ContractTableSessions.CanQuery(this)) { reason = ContractTableSessions.UnavailableReason(this); return false; }
            Refresh(); participant = column >= 0 && column < 4 ? participants[column] : null;
            reason = Closed ? CloseReason ?? "The table session has ended."
                : participant == null || participant.Removed ? "This column has no participant."
                : participant.Committed ? "This column already has a paid queued contract."
                : participant.Committing ? "This purchase is already being processed." : null;
            return reason == null;
        }
        bool Failed(ContractTableParticipant participant, string reason)
        { LastFailure = reason; if (participant != null) participant.LastFailure = reason; return false; }
        public bool TrySelect(int column, int loadoutSlot, StratagemKind? kind, out string reason)
        {
            if (!Editable(column, out ContractTableParticipant participant, out reason)) return Failed(participant, reason);
            if (loadoutSlot < 0 || loadoutSlot >= 4) { reason = "Choose one of the four loadout slots."; return Failed(participant, reason); }
            if (kind.HasValue && !SDService.CatalogueKinds.Contains(kind.Value))
            { reason = "This stratagem is not available for a new contract."; return Failed(participant, reason); }
            if (kind.HasValue && participant.SelectionSlots.Where((_, index) => index != loadoutSlot)
                .Any(other => other.HasValue && (other == StratagemKind.AbsoluteDemocracy || kind == StratagemKind.AbsoluteDemocracy)))
            { reason = FleetAssault.Exclusive; return Failed(participant, reason); }
            if (kind.HasValue && participant.SelectionSlots.Where((_, index) => index != loadoutSlot).Contains(kind))
            { reason = "Each stratagem may occupy only one slot for this pawn."; return Failed(participant, reason); }
            participant.SetChoice(loadoutSlot, kind); participant.LastFailure = null; LastFailure = null; SetFocus(column); reason = null; return true;
        }
        public bool TryPreview(int column, out int quote, out int available, out string reason)
        {
            quote = SDService.SingleShipPrice; available = 0;
            if (!Editable(column, out ContractTableParticipant participant, out reason)) return false;
            // Each preview describes this pawn's access to the same live stacks;
            // four previews must never be added into an invented resource pool.
            if (!ContractTableSessions.CanQuery(this)) { reason = ContractTableSessions.UnavailableReason(this); return false; }
            GameComponent_SD registry = SDService.Registry;
            if (registry == null) { reason = "The contract registry is unavailable."; return false; }
            if (!registry.CanQueueContract(participant.Pawn, out reason)) return false;
            available = (int)Math.Min(int.MaxValue, GameComponent_SD.AvailableSilver(participant.Pawn).Sum(t => (long)t.stackCount));
            if (!SDService.TryQuote(participant.SelectedKinds, out int current, out reason)) return false;
            quote = current; return true;
        }
        public bool TryCommit(int column, int expectedQuote, out ContractRecord contract, out string reason)
        {
            contract = null;
            if (!Editable(column, out ContractTableParticipant participant, out reason)) return Failed(participant, reason);
            if (!ContractTableSessions.AtOwnedStation(participant.Pawn, Table))
            { reason = "This operator must arrive at their reserved table station before payment."; return Failed(participant, reason); }
            if (!TryPreview(column, out int quote, out _, out reason)) return Failed(participant, reason);
            if (quote != expectedQuote)
            { reason = "The quote changed to " + quote.ToString("N0") + " silver. Review the new total and confirm again."; return Failed(participant, reason); }
            if (!ContractTableSessions.CanQuery(this)) { reason = ContractTableSessions.UnavailableReason(this); return Failed(participant, reason); }
            if (SDService.Registry == null) { reason = "The contract registry is unavailable."; return Failed(participant, reason); }
            participant.Committing = true;
            try
            {
                // The authority rechecks the exact expected total from resolved
                // manifest snapshots immediately before its existing debit.
                if (!SDService.Registry.TryPurchase(participant.Pawn, Table, participant.SelectedKinds, expectedQuote, out contract, out reason))
                    return Failed(participant, reason);
                participant.CommittedContractId = contract.id; participant.LastFailure = null; LastFailure = null;
                ContractTableSessions.Release(participant, true, null, JobCondition.Succeeded);
                reason = null; return true;
            }
            finally { participant.Committing = false; }
        }
        public void Remove(int column)
        {
            if (!ContractTableSessions.CanQuery(this)) { LastFailure = ContractTableSessions.UnavailableReason(this); return; }
            if (column < 0 || column >= 4) return;
            ContractTableParticipant participant = participants[column];
            if (participant == null || participant.Committed || participant.Committing) return;
            ContractTableSessions.Release(participant, false, "Participant removed; unpaid draft discarded.", JobCondition.InterruptForced);
            if (participants.All(p => p == null)) Close();
        }
        public void Close() => Close("The table session has ended; unpaid drafts were discarded.");
        internal void Close(string reason)
        {
            if (Closed) return;
            closed = true; CloseReason = reason;
            ContractTableSessions.Forget(this);
            foreach (ContractTableParticipant participant in participants.Where(p => p != null).ToArray())
                ContractTableSessions.Release(participant, participant.Committed, reason, JobCondition.InterruptForced);
        }
        // Called under the backend's own managed lock, possibly on a loader
        // worker. Never query a pawn/map/job/window or invoke native cleanup here.
        internal ContractTableParticipant[] InvalidateForReset()
        {
            closed = true; CloseReason = "Loaded or changed game; unpaid drafts were discarded.";
            ContractTableParticipant[] old = participants.Where(p => p != null).ToArray();
            foreach (ContractTableParticipant participant in old)
            { participant.DiscardDraft(); participant.Removed = !participant.Committed; }
            return old;
        }
        internal void Refresh()
        {
            // A previous window can repaint while LoadGame tears down its map.
            // Loading is suspension, not evidence that a station was invalidated.
            if (Closed || ContractTableSessions.Loading) return;
            if (!ReferenceEquals(Current.Game, GameAtOpen)) { Close("This table session belongs to the previous colony."); return; }
            if (!ContractTableSessions.ValidTable(this))
            {
                if (ContractTableSessions.CanQuery(this)) Close("The Galactic War table is unavailable, forbidden or unpowered.");
                return;
            }
            foreach (ContractTableParticipant participant in participants.Where(p => p != null && !p.Committed).ToArray())
            {
                bool valid = ContractTableSessions.ValidParticipant(participant, true);
                if (!ContractTableSessions.CanQuery(this)) return;
                if (!valid
                    || participant.ArrivalOrder > 0 && participant.Pawn.Position != participant.StationCell)
                    ContractTableSessions.Release(participant, false, "Station use was interrupted; unpaid draft discarded.", JobCondition.InterruptForced);
                else if (ContractTableSessions.AtOwnedStation(participant.Pawn, Table)) Arrived(participant);
            }
            if (participants.All(p => p == null)) Close();
        }
    }

    public static class ContractTableSessions
    {
        public const string StationJobDefName = "SD_UseContractStation";
        public const string LoadingReason = "Wait for map loading to finish.";
        public static bool Loading => Current.Game == null || Current.ProgramState != ProgramState.Playing || LongEventHandler.AnyEventNowOrWaiting;
        internal static bool CanQuery(Game game) => !Loading && ReferenceEquals(Current.Game, game);
        internal static bool CanQuery(ContractTableSession session) => session != null && CanQuery(session.GameAtOpen);
        internal static string UnavailableReason(ContractTableSession session) => Loading ? LoadingReason
            : !ReferenceEquals(Current.Game, session.GameAtOpen) ? "This table session belongs to the previous colony." : "The table session is unavailable.";
        static readonly object managedLock = new object();
        static readonly Dictionary<Thing, ContractTableSession> sessions = new Dictionary<Thing, ContractTableSession>();
        static readonly Dictionary<Pawn, ContractTableParticipant> members = new Dictionary<Pawn, ContractTableParticipant>();
        static readonly List<ContractTableParticipant> deferredRelease = new List<ContractTableParticipant>();
        static bool orphanSweepPending;
        static int nextSessionId;
        public static ContractTableSession For(Thing table)
        {
            if (table == null) return null;
            lock (managedLock) return sessions.TryGetValue(table, out ContractTableSession session) && !session.Closed ? session : null;
        }
        internal static void Forget(ContractTableSession session)
        { lock (managedLock) if (sessions.TryGetValue(session.Table, out ContractTableSession current) && ReferenceEquals(current, session)) sessions.Remove(session.Table); }
        static ContractTableParticipant Member(Pawn pawn)
        { if (pawn == null) return null; lock (managedLock) return members.TryGetValue(pawn, out ContractTableParticipant participant) ? participant : null; }
        internal static bool ValidTable(ContractTableSession session) => CanQuery(session) && !session.Closed
            && SDService.ContractTablePowered(session.Table) && session.Table.Map == session.MapAtOpen
            && Find.Maps.Contains(session.MapAtOpen) && session.Table.Position == session.PositionAtOpen
            && session.Table.Rotation == session.RotationAtOpen && !session.Table.IsForbidden(Faction.OfPlayer);
        internal static bool ValidParticipant(ContractTableParticipant participant, bool requireCurrentJob)
        {
            if (participant == null || !CanQuery(participant.Session)) return false;
            Pawn pawn = participant.Pawn; Thing table = participant.Session.Table;
            return !participant.Released && !participant.Removed && !participant.Committed && ValidTable(participant.Session)
                && ReferenceEquals(Member(pawn), participant) && GameComponent_SD.ConsoleReady(pawn, table)
                && pawn.Map == participant.StationMap && participant.StationCell.InBounds(participant.StationMap)
                && participant.StationCell.Standable(participant.StationMap) && !participant.StationCell.IsForbidden(pawn)
                && participant.StationJob != null && participant.StationJob.targetA.Thing == table
                && participant.StationJob.targetB.Cell == participant.StationCell && participant.StationJob.count == participant.Session.Id
                && (!requireCurrentJob || ReferenceEquals(pawn.CurJob, participant.StationJob)
                    && participant.StationMap.reservationManager.ReservedBy(participant.StationCell, pawn, participant.StationJob));
        }
        public static bool OwnsStationJob(Pawn pawn, Job job)
        { ContractTableParticipant p = Member(pawn); return p != null && ReferenceEquals(p.StationJob, job) && ValidParticipant(p, false); }
        public static bool AtOwnedStation(Pawn pawn, Thing table)
        {
            ContractTableParticipant p = Member(pawn);
            return p != null && CanQuery(p.Session) && ReferenceEquals(p.Session.Table, table) && ValidParticipant(p, true)
                && pawn.Position == p.StationCell && p.StationMap.reservationManager.ReservedBy(p.StationCell, pawn, p.StationJob);
        }
        public static Pawn OperatorFor(Thing table)
        {
            ContractTableSession session = For(table); if (!CanQuery(session)) return null;
            ContractTableParticipant focused = session.FocusedColumn >= 0 ? session.Participants[session.FocusedColumn] : null;
            if (focused != null && !focused.Committed && AtOwnedStation(focused.Pawn, table)) return focused.Pawn;
            return session.Participants.Where(p => p != null && !p.Committed && AtOwnedStation(p.Pawn, table))
                .OrderBy(p => p.ArrivalOrder == 0 ? long.MaxValue : p.ArrivalOrder).ThenBy(p => p.Column).Select(p => p.Pawn).FirstOrDefault();
        }
        public static IReadOnlyList<IntVec3> StationCells(Thing table)
        {
            if (Loading || !SDService.IsContractTable(table) || !table.Spawned || !Find.Maps.Contains(table.Map)) return Array.AsReadOnly(new IntVec3[0]);
            CellRect rect = table.OccupiedRect(); List<IntVec3> cells = new List<IntVec3>();
            for (int i = 0; i < 4; i++)
                cells.Add(table.Rotation == Rot4.North ? new IntVec3(rect.minX + i, 0, rect.maxZ + 1)
                    : table.Rotation == Rot4.East ? new IntVec3(rect.maxX + 1, 0, rect.maxZ - i)
                    : table.Rotation == Rot4.South ? new IntVec3(rect.maxX - i, 0, rect.minZ - 1)
                    : new IntVec3(rect.minX - 1, 0, rect.minZ + i));
            // Keep the existing single-operator entry at its native interaction
            // cell when feasible, without changing stable UI column order.
            if (cells.Remove(table.InteractionCell)) cells.Insert(0, table.InteractionCell);
            return cells.AsReadOnly();
        }
        public static bool TryJoin(Thing table, IEnumerable<Pawn> orderedPawns, out ContractTableSession session, out string reason)
        {
            session = null; reason = null;
            if (Loading) { reason = LoadingReason; return false; }
            Game game = Current.Game;
            Tick();
            List<Pawn> requested = orderedPawns?.ToList();
            if (requested == null || requested.Count == 0 || requested.Count > 4 || requested.Any(p => p == null) || requested.Distinct().Count() != requested.Count)
            { reason = "Choose between one and four distinct operators in the displayed order."; return false; }
            if (!CanQuery(game)) { reason = LoadingReason; return false; }
            if (!SDService.ContractTablePowered(table)) { reason = "A powered Galactic War table is required."; return false; }
            session = For(table); session?.Refresh(); session = For(table);
            List<Pawn> joining = new List<Pawn>();
            foreach (Pawn pawn in requested)
            {
                if (!CanQuery(game)) { reason = LoadingReason; return false; }
                GameComponent_SD registry = SDService.Registry;
                if (registry == null) { reason = "The contract registry is unavailable."; return false; }
                if (!registry.CanQueueContract(pawn, out reason)) { reason = pawn.LabelShort + ": " + reason; return false; }
                if (!GameComponent_SD.ConsoleReady(pawn, table) || pawn.jobs == null || !pawn.jobs.IsCurrentJobPlayerInterruptible() || pawn.CurJob?.def.forceCompleteBeforeNextJob == true)
                { reason = "A capable, available operator on this map is required: " + pawn.LabelShort + "."; return false; }
                ContractTableParticipant current = Member(pawn);
                if (current != null && !ReferenceEquals(current.Session, session)) { reason = pawn.LabelShort + " is already using another table session."; return false; }
                if (session?.Participants.Any(p => p != null && p.Pawn == pawn && p.Committed) == true)
                { reason = pawn.LabelShort + " already paid in this session. Close it before starting another draft."; return false; }
                if (current == null) joining.Add(pawn);
            }
            if (joining.Count == 0) return session != null;
            ContractTableSession existing = session;
            int[] columns = Enumerable.Range(0, 4).Where(i => existing == null || existing.Participants[i] == null).Take(joining.Count).ToArray();
            if (columns.Length != joining.Count) { reason = "This table session has only four fixed columns."; return false; }
            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(StationJobDefName);
            if (def == null) { reason = "The table station job definition is unavailable."; return false; }
            List<IntVec3> candidates = StationCells(table).ToList();
            if (!CanQuery(game)) { reason = LoadingReason; return false; }
            ContractTableParticipant[] currentMembers; lock (managedLock) currentMembers = members.Values.ToArray();
            candidates.RemoveAll(c => currentMembers.Any(p => !p.Released && p.StationMap == table.Map && p.StationCell == c));
            IntVec3[] assignment = new IntVec3[joining.Count];
            if (!Assign(joining, candidates, assignment, 0, table.Map, game)) { reason = CanQuery(game) ? "Each operator needs a distinct reachable, unreserved external station on the terminal side." : LoadingReason; return false; }
            if (session == null)
            {
                lock (managedLock) { session = new ContractTableSession(table, ++nextSessionId); sessions.Add(table, session); }
            }
            List<ContractTableParticipant> added = new List<ContractTableParticipant>();
            foreach (var pair in joining.Select((pawn, index) => new { pawn, index }))
            {
                ContractTableParticipant p = new ContractTableParticipant(session, pair.pawn, columns[pair.index], assignment[pair.index]);
                p.StationJob = JobMaker.MakeJob(def, table, p.StationCell); p.StationJob.count = session.Id;
                p.StationJob.playerForced = p.Pawn.Drafted;
                lock (managedLock) { session.Put(p); members.Add(p.Pawn, p); }
                added.Add(p);
            }
            foreach (ContractTableParticipant p in added)
            {
                // Explicit immediate dispatch, independent of Shift queue mode.
                // Existing queued orders are not erased by opening this screen.
                p.Pawn.jobs.StartJob(p.StationJob, JobCondition.InterruptForced);
                if (!ReferenceEquals(p.Pawn.CurJob, p.StationJob) || !ValidParticipant(p, true))
                {
                    reason = "An operator could not start their table station job; the new group was cancelled.";
                    foreach (ContractTableParticipant rollback in added) Release(rollback, false, reason, JobCondition.InterruptForced);
                    if (session.Participants.All(x => x == null)) session.Close(reason);
                    return false;
                }
            }
            if (session.FocusedColumn < 0) session.SetFocus(added[0].Column);
            return true;
        }
        static bool Assign(List<Pawn> pawns, List<IntVec3> cells, IntVec3[] result, int index, Map map, Game game)
        {
            if (!CanQuery(game)) return false;
            if (index == pawns.Count) return true;
            Pawn pawn = pawns[index];
            foreach (IntVec3 cell in cells.ToArray())
            {
                if (!cell.InBounds(map) || !cell.Standable(map) || cell.IsForbidden(pawn)
                    || !pawn.CanReserve(cell, 1, -1) || !pawn.CanReach(cell, PathEndMode.OnCell, Danger.Some)) continue;
                result[index] = cell; List<IntVec3> rest = cells.Where(c => c != cell).ToList();
                if (Assign(pawns, rest, result, index + 1, map, game)) return true;
            }
            return false;
        }
        internal static void Release(ContractTableParticipant participant, bool keepColumn, string reason, JobCondition condition, bool endCurrentJob = true)
        {
            if (!participant.Released)
            {
                participant.Released = true; participant.Removed = !keepColumn;
                if (!participant.Committed) participant.DiscardDraft();
                participant.LastFailure = reason;
                lock (managedLock) if (members.TryGetValue(participant.Pawn, out ContractTableParticipant current) && ReferenceEquals(current, participant)) members.Remove(participant.Pawn);
                ReleaseNative(participant, condition, endCurrentJob);
            }
            if (!keepColumn) participant.Session.Forget(participant);
        }
        static void ReleaseNative(ContractTableParticipant participant, JobCondition condition, bool endCurrentJob = true)
        {
            if (Loading)
            {
                participant.DeferredReleaseCondition = condition; participant.DeferredEndCurrentJob = endCurrentJob;
                lock (managedLock) if (!deferredRelease.Contains(participant)) deferredRelease.Add(participant);
                return;
            }
            // Never dereference a previous game's reservation manager or jobs.
            // Reset's orphan sweep handles station jobs in the loaded game.
            if (!CanQuery(participant.Session) || !Find.Maps.Contains(participant.StationMap)) return;
            ReservationManager reservations = participant.StationMap?.reservationManager;
            if (reservations?.ReservedBy(participant.StationCell, participant.Pawn, participant.StationJob) == true)
                reservations.Release(participant.StationCell, participant.Pawn, participant.StationJob);
            if (endCurrentJob && CanQuery(participant.Session) && ReferenceEquals(participant.Pawn.CurJob, participant.StationJob))
                participant.Pawn.jobs.EndCurrentJob(condition);
        }
        internal static void NotifyArrived(Pawn pawn, Job job)
        { ContractTableParticipant p = Member(pawn); if (p != null && ReferenceEquals(p.StationJob, job) && AtOwnedStation(pawn, p.Session.Table)) p.Session.Arrived(p); }
        internal static void NotifyJobEnded(Pawn pawn, Job job)
        {
            ContractTableParticipant p = Member(pawn);
            if (p != null && CanQuery(p.Session) && ReferenceEquals(p.StationJob, job))
            { p.Session.LastFailure = "Station use was interrupted; unpaid draft discarded."; Release(p, false, p.Session.LastFailure, JobCondition.InterruptForced, false); }
        }
        public static void Reset()
        {
            // Loader-safe managed invalidation only. Game jobs, reservations and
            // orphan loaded jobs are touched by the following main-thread Tick.
            lock (managedLock)
            {
                foreach (ContractTableSession session in sessions.Values)
                    deferredRelease.AddRange(session.InvalidateForReset().Where(p => !p.Released && !deferredRelease.Contains(p)));
                sessions.Clear(); members.Clear(); orphanSweepPending = true;
            }
        }
        public static void Tick()
        {
            if (Loading) return;
            Game game = Current.Game;
            ContractTableParticipant[] release; bool sweep; ContractTableSession[] current;
            lock (managedLock)
            { release = deferredRelease.ToArray(); deferredRelease.Clear(); sweep = orphanSweepPending; orphanSweepPending = false; current = sessions.Values.ToArray(); }
            foreach (ContractTableParticipant p in release)
            { p.Released = true; ReleaseNative(p, p.DeferredReleaseCondition, p.DeferredEndCurrentJob); }
            if (sweep)
            {
                if (!CanQuery(game)) { lock (managedLock) orphanSweepPending = true; return; }
                foreach (Pawn pawn in Find.Maps.SelectMany(m => m.mapPawns.AllPawnsSpawned).ToArray())
                {
                    if (!CanQuery(game)) { lock (managedLock) orphanSweepPending = true; return; }
                    if ((pawn.CurJobDef?.defName == StationJobDefName && !OwnsStationJob(pawn, pawn.CurJob))
                        || pawn.CurJobDef?.defName == "SD_RequestContract") pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
                }
            }
            foreach (ContractTableSession session in current) session.Refresh();
        }
    }

    public sealed class JobDriver_SDContractStation : JobDriver
    {
        public override bool TryMakePreToilReservations(bool errorOnFailed) => ContractTableSessions.OwnsStationJob(pawn, job)
            && pawn.Reserve(job.targetB, job, 1, -1, null, errorOnFailed);
        protected override IEnumerable<Toil> MakeNewToils()
        {
            AddFinishAction(_ => ContractTableSessions.NotifyJobEnded(pawn, job));
            this.FailOnDespawnedNullOrForbidden(TargetIndex.A);
            this.FailOn(() => !ContractTableSessions.Loading && !ContractTableSessions.OwnsStationJob(pawn, job));
            yield return Toils_Goto.GotoCell(TargetIndex.B, PathEndMode.OnCell);
            Toil hold = ToilMaker.MakeToil("ContractTableStation");
            hold.defaultCompleteMode = ToilCompleteMode.Never;
            hold.initAction = () => { pawn.pather.StopDead(); ContractTableSessions.NotifyArrived(pawn, job); };
            hold.tickAction = () => pawn.rotationTracker.FaceTarget(job.targetA);
            hold.AddFailCondition(() => pawn.Position != job.targetB.Cell);
            yield return hold;
        }
    }
}
