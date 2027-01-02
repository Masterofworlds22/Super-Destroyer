using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace SuperDestroyer
{
    public enum StratagemPreparationPhase { Queued, Input, Handling }

    internal sealed class StratagemPreparation : IExposable
    {
        public StratagemPreparation() { }
        public int id, contractId;
        public StratagemKind kind;
        public Map map;
        public IntVec3 target;
        public Vector3 heading;
        public StratagemPreparationPhase phase;
        public int entryTicks, entryElapsed, handlingElapsed, inputAudioCursor;
        public bool startAudioIssued, activationAudioIssued;
        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id"); Scribe_Values.Look(ref contractId, "contractId");
            Scribe_Values.Look(ref kind, "kind"); Scribe_References.Look(ref map, "map");
            Scribe_Values.Look(ref target, "target"); Scribe_Values.Look(ref heading, "heading");
            Scribe_Values.Look(ref phase, "phase"); Scribe_Values.Look(ref entryTicks, "entryTicks");
            Scribe_Values.Look(ref entryElapsed, "entryElapsed"); Scribe_Values.Look(ref handlingElapsed, "handlingElapsed");
            Scribe_Values.Look(ref inputAudioCursor, "inputAudioCursor");
            Scribe_Values.Look(ref startAudioIssued, "startAudioIssued"); Scribe_Values.Look(ref activationAudioIssued, "activationAudioIssued");
        }
    }

    internal sealed class PawnStratagemQueue : IExposable
    {
        public PawnStratagemQueue() { }
        public int id;
        public Pawn pawn;
        public List<StratagemPreparation> orders = new List<StratagemPreparation>();
        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id"); Scribe_References.Look(ref pawn, "pawn");
            Scribe_Collections.Look(ref orders, "orders", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) orders = orders ?? new List<StratagemPreparation>();
        }
    }

    // Detached values: native diagnostics and UI cannot mutate the saved FIFO.
    public sealed class StratagemQueueSnapshot
    {
        public int Count { get; internal set; }
        public int HeadId { get; internal set; }
        public int ContractId { get; internal set; }
        public StratagemKind Kind { get; internal set; }
        public StratagemPreparationPhase Phase { get; internal set; }
        public int EntryTicks { get; internal set; }
        public int EntryElapsed { get; internal set; }
        public int HandlingElapsed { get; internal set; }
        public int InputAudioCursor { get; internal set; }
        public bool ActivationAudioIssued { get; internal set; }
        public IntVec3 Target { get; internal set; }
        public Map Map { get; internal set; }
        public Vector3 Heading { get; internal set; }
        public bool Preparing => Count > 0 && Phase != StratagemPreparationPhase.Queued;
        public bool Mobile { get; internal set; }
    }

    // Preparation runs beside Goto for trained operators. Native jobs retain
    // ownership of movement, combat, reloads, work, reservations and custody.
    public static class SDSequencer
    {
        public const int MovementSkill = 10;
        public const int HandlingTicks = 21;
        const int HoldMarker = 9274;
        [ThreadStatic] static int internalOrder;
        static List<PawnStratagemQueue> Queues => SDService.Registry?.preparationQueues;
        static PawnStratagemQueue For(Pawn pawn) => pawn == null ? null : Queues?.FirstOrDefault(q => q.pawn == pawn && q.orders.Count > 0);
        static StratagemPreparation Head(PawnStratagemQueue queue) => queue?.orders.FirstOrDefault();
        public static bool CanMoveWhilePreparing(Pawn pawn) => (pawn?.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0) >= MovementSkill;
        public static bool IsPreparing(Pawn pawn) => Head(For(pawn))?.phase is StratagemPreparationPhase.Input or StratagemPreparationPhase.Handling;
        internal static bool BlocksWeaponUse(Pawn pawn) => For(pawn) != null;
        public static bool OwnsReservation(Pawn pawn, ContractRecord contract)
        {
            StratagemPreparation head = Head(For(pawn));
            return contract != null && contract.ReservationOwner == pawn && contract.reservation && head != null
                && head.phase != StratagemPreparationPhase.Queued && head.contractId == contract.id && head.kind == contract.preparedKind;
        }
        public static StratagemQueueSnapshot Inspect(Pawn pawn)
        {
            PawnStratagemQueue queue = For(pawn);
            StratagemPreparation head = Head(queue);
            if (head == null) return new StratagemQueueSnapshot { Target = IntVec3.Invalid, Mobile = CanMoveWhilePreparing(pawn) };
            return new StratagemQueueSnapshot { Count = queue.orders.Count, HeadId = head.id, ContractId = head.contractId,
                Kind = head.kind, Phase = head.phase, EntryTicks = head.entryTicks, EntryElapsed = head.entryElapsed,
                HandlingElapsed = head.handlingElapsed, InputAudioCursor = head.inputAudioCursor,
                ActivationAudioIssued = head.activationAudioIssued, Target = head.target, Map = head.map, Heading = head.heading,
                Mobile = CanMoveWhilePreparing(pawn) };
        }
        public static int QueuePosition(Pawn pawn, ContractRecord contract, StratagemKind kind)
        {
            PawnStratagemQueue queue = For(pawn);
            int index = queue?.orders.FindIndex(o => o.contractId == contract?.id && o.kind == kind) ?? -1;
            return index < 0 ? 0 : index + 1;
        }
        public static bool CanQueue(Pawn pawn, ContractRecord contract, StratagemKind kind, out string reason)
        {
            reason = null;
            if (SDService.Registry == null) reason = "No stratagem registry is available.";
            else if (For(pawn)?.orders.Any(o => o.kind == kind) == true) reason = SDCommands.ShortLabel(kind) + " is already in this operator's queue.";
            else if (!SDService.Registry.AvailableForQueue(pawn, contract, kind, out reason)) { }
            return reason == null;
        }
        public static bool TryEnqueue(Pawn pawn, ContractRecord contract, StratagemKind kind, IntVec3 target, out string reason)
        {
            if (!CanQueue(pawn, contract, kind, out reason)) return false;
            Vector3 heading = SDCommands.Heading(pawn, target);
            if (!SDCommands.ValidateTarget(pawn, kind, target, heading, out reason)) return false;
            GameComponent_SD registry = SDService.Registry;
            PawnStratagemQueue queue = For(pawn);
            if (queue == null)
            {
                queue = new PawnStratagemQueue { id = registry.nextPreparationId++, pawn = pawn };
                registry.preparationQueues.Add(queue);
            }
            queue.orders.Add(new StratagemPreparation { id = registry.nextPreparationId++, contractId = contract.id,
                kind = kind, map = pawn.Map, target = target, heading = heading });
            SDCommands.StopActiveWeaponVerbs(pawn);
            // Protect a selected queue from an undrafted Wait expiring before
            // the first game-component tick. This holder does not reserve,
            // type, play audio or spend anything while the game is paused.
            if ((!CanMoveWhilePreparing(pawn) || pawn.CurJob?.def != JobDefOf.Goto)
                && !StartHold(queue, Head(queue)))
            {
                queue.orders.RemoveAt(queue.orders.Count - 1);
                if (queue.orders.Count == 0) registry.preparationQueues.Remove(queue);
                reason = "Operator cannot interrupt the current action to prepare a stratagem.";
                return false;
            }
            return true;
        }
        public static string Report(Pawn pawn)
        {
            StratagemQueueSnapshot current = Inspect(pawn);
            if (current.Count == 0) return "No stratagems queued.";
            string name = SDCommands.ShortLabel(current.Kind);
            if (current.Phase == StratagemPreparationPhase.Queued) return name + " queued (" + current.Count + " calls).";
            if (current.Phase == StratagemPreparationPhase.Handling) return "Throwing " + name + " signal ball (" + current.Count + " calls).";
            int length = StratagemDef.For(current.Kind).InputCount;
            return "Entering " + name + " code (" + current.InputAudioCursor + "/" + length + "; " + current.Count + " calls).";
        }
        public static string QueueDescription(Pawn pawn)
        {
            PawnStratagemQueue queue = For(pawn);
            return queue == null ? Report(pawn) : Report(pawn) + "\n" + string.Join("\n", queue.orders.Select((o, n) =>
                (n + 1) + ". " + SDCommands.ShortLabel(o.kind) + " → " + o.target).ToArray());
        }
        public static bool IsHoldJob(Job job) => job?.def?.defName == "SD_EnterCode" && job.targetC.IsValid
            && job.targetC.Cell.z == HoldMarker && job.targetC.Cell.x > 0;
        public static bool OwnsHoldJob(Pawn pawn, Job job) => IsHoldJob(job) && For(pawn)?.id == job.targetC.Cell.x;
        static bool Passive(Job job) => job == null || job.def == JobDefOf.Goto || job.def == JobDefOf.Wait || job.def == JobDefOf.Wait_Combat;

        public static void Cancel(Pawn pawn, string reason = "Cancelled by operator.")
        {
            PawnStratagemQueue queue = For(pawn);
            if (queue == null) return;
            StratagemPreparation head = Head(queue);
            ContractRecord contract = SDService.Registry?.GetContract(head.contractId);
            if (OwnsReservation(pawn, contract)) SDService.Registry.ReleaseReservation(contract, pawn);
            bool held = OwnsHoldJob(pawn, pawn?.CurJob);
            queue.orders.Clear(); Queues.Remove(queue);
            if (held) FinishHold(pawn);
        }
        static void FinishHold(Pawn pawn)
        {
            if (!IsHoldJob(pawn?.CurJob)) return;
            internalOrder++;
            try { pawn.jobs.EndCurrentJob(JobCondition.InterruptForced); }
            finally { internalOrder--; }
        }
        static bool StartHold(PawnStratagemQueue queue, StratagemPreparation head)
        {
            Pawn pawn = queue.pawn;
            if (OwnsHoldJob(pawn, pawn.CurJob)) return true;
            Job job = JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed("SD_EnterCode"), head.target, new IntVec3((int)head.kind, 0, 0));
            job.targetC = new IntVec3(queue.id, 0, HoldMarker); job.count = head.contractId;
            // HumanlikeConstant refuses explosion/hostility responses during
            // playerForced jobs. Keep its normal danger decisions undrafted.
            job.playerForced = pawn.Drafted;
            if (!pawn.jobs.IsCurrentJobPlayerInterruptible() || pawn.CurJob?.def.forceCompleteBeforeNextJob == true) return false;
            internalOrder++;
            try
            {
                // Do not inherit the keyboard's native Shift queue mode. This
                // idle holder must start now, never remain in a work queue.
                pawn.jobs.ClearQueuedJobs();
                pawn.jobs.StartJob(job, JobCondition.InterruptForced);
                return pawn.CurJob == job;
            }
            finally { internalOrder--; }
        }
        static void RemoveHead(PawnStratagemQueue queue, string failure)
        {
            StratagemPreparation head = Head(queue);
            bool held = OwnsHoldJob(queue.pawn, queue.pawn?.CurJob);
            ContractRecord contract = SDService.Registry?.GetContract(head.contractId);
            if (OwnsReservation(queue.pawn, contract)) SDService.Registry.ReleaseReservation(contract, queue.pawn);
            queue.orders.RemoveAt(0);
            if (held) UpdateHold(queue);
            if (!failure.NullOrEmpty()) SDService.Reject(SDCommands.ShortLabel(head.kind) + " skipped: " + failure);
            if (queue.orders.Count == 0)
            {
                Queues.Remove(queue);
                if (held) FinishHold(queue.pawn);
            }
        }
        // While one hold spans multiple calls, keep its serialized ID and target
        // aligned with the actual head, including when an unavailable mod drops out.
        static void UpdateHold(PawnStratagemQueue queue)
        {
            if (queue.orders.Count == 0) return;
            StratagemPreparation head = Head(queue);
            Job job = queue.pawn.CurJob;
            job.targetA = head.target;
            job.targetB = new IntVec3((int)head.kind, 0, 0);
            job.count = head.contractId;
        }
        // Remove only orders whose companion disappeared. A hold is owned by
        // the queue, so a valid tail may continue under the same job.
        internal static void RemoveUnavailable(GameComponent_SD registry)
        {
            foreach (var queue in registry.preparationQueues.ToArray())
            {
                bool held = OwnsHoldJob(queue.pawn, queue.pawn?.CurJob);
                queue.orders.RemoveAll(o => StratagemRegistryV1.External(o.kind)
                    && !ExternalCalls.Valid(registry.GetContract(o.contractId), o.kind));
                if (queue.orders.Count != 0)
                {
                    if (held) UpdateHold(queue);
                    continue;
                }
                registry.preparationQueues.Remove(queue);
                if (held) FinishHold(queue.pawn);
            }
        }
        internal static void Tick(GameComponent_SD registry)
        {
            if (registry.preparationQueues.Count == 0 || Find.TickManager.Paused) return;
            foreach (PawnStratagemQueue queue in registry.preparationQueues.ToArray())
            {
                Pawn pawn = queue.pawn;
                StratagemPreparation head = Head(queue);
                if (head == null || pawn == null) { registry.preparationQueues.Remove(queue); continue; }
                if (!SDService.Capable(pawn) || pawn.Map != head.map || !Find.Maps.Contains(head.map)
                    || pawn.stances?.stunner?.Stunned == true || pawn.IsBurning())
                { Cancel(pawn, "Operator is no longer able to prepare this call."); continue; }
                ContractRecord contract = registry.GetContract(head.contractId);
                if (head.phase == StratagemPreparationPhase.Queued)
                {
                    if (MovedOutOfRange(queue, head)) continue;
                    if (!SDCommands.ValidateTarget(pawn, head.kind, head.target, head.heading, out string invalid)) { RemoveHead(queue, invalid); continue; }
                    if (!registry.TryReserve(pawn, contract, head.kind, out string why)) { RemoveHead(queue, why); continue; }
                    head.entryTicks = Mathf.Max(1, SDService.EntryTicks(pawn, StratagemDef.For(head.kind).InputCount));
                    head.phase = StratagemPreparationPhase.Input;
                    if (!CanMoveWhilePreparing(pawn) || pawn.CurJob?.def != JobDefOf.Goto)
                        if (!StartHold(queue, head)) { RemoveHead(queue, "Operator could not start preparing."); continue; }
                    SDCommands.StopActiveWeaponVerbs(pawn);
                    pawn.stances?.CancelBusyStanceHard();
                    if (!head.startAudioIssued) { head.startAudioIssued = true; Effects.PlayCue("CodeStart", pawn.Map, pawn.DrawPos); }
                }
                else if (!OwnsReservation(pawn, contract)) { RemoveHead(queue, "Preparation reservation was interrupted."); continue; }
                if (!Passive(pawn.CurJob) && !OwnsHoldJob(pawn, pawn.CurJob)) { Cancel(pawn, "Another action interrupted preparation."); continue; }
                if (!CanMoveWhilePreparing(pawn) && pawn.pather?.Moving == true) { Cancel(pawn, "Movement interrupted preparation."); continue; }
                // Existing bursts can outlive the job that launched them. Cast
                // gates below prevent new attacks; this stops an old CE burst.
                SDCommands.StopActiveWeaponVerbs(pawn);
                if (pawn.pather?.Moving != true) pawn.rotationTracker.FaceCell(head.target);
                if (head.phase == StratagemPreparationPhase.Input)
                {
                    head.entryElapsed = Mathf.Min(head.entryTicks, head.entryElapsed + 1);
                    int length = StratagemDef.For(head.kind).InputCount;
                    EmitInputAudio(pawn, head, Mathf.Clamp(Mathf.FloorToInt(head.entryElapsed / (float)head.entryTicks * length), 0, length));
                    if (head.entryElapsed >= head.entryTicks)
                    {
                        EmitInputAudio(pawn, head, length); head.phase = StratagemPreparationPhase.Handling;
                        if (!head.activationAudioIssued) { head.activationAudioIssued = true; BeaconAudio.Activation(pawn); }
                        if (head.kind == StratagemKind.AbsoluteDemocracy)
                        {
                            bool sent = registry.CommitRelease(pawn, contract, head.kind, head.target, head.heading, out _, out string error);
                            RemoveHead(queue, sent ? null : error);
                        }
                    }
                    continue;
                }
                head.handlingElapsed = Mathf.Min(HandlingTicks, head.handlingElapsed + 1);
                if (head.handlingElapsed < HandlingTicks) continue;
                if (MovedOutOfRange(queue, head)) continue;
                // CommitRelease rechecks the current throw origin/roof/range/arc
                // and owns the only successful ball spawn and resource spend.
                bool released = registry.CommitRelease(pawn, contract, head.kind, head.target, head.heading, out _, out string reason);
                RemoveHead(queue, released ? null : reason);
            }
        }
        static void EmitInputAudio(Pawn pawn, StratagemPreparation head, int due)
        {
            string code = StratagemDef.For(head.kind).code ?? "";
            while (head.inputAudioCursor < due && head.inputAudioCursor < code.Length)
            {
                char direction = code[head.inputAudioCursor++];
                Effects.PlayCue(direction == 'U' ? "SD_CodeUp" : direction == 'D' ? "SD_CodeDown" : direction == 'L' ? "SD_CodeLeft" : "SD_CodeRight", pawn.Map, pawn.DrawPos);
            }
        }
        static bool MovedOutOfRange(PawnStratagemQueue queue, StratagemPreparation head)
        {
            if (head.kind == StratagemKind.AbsoluteDemocracy || queue.pawn.Position.DistanceTo(head.target) <= SDCommands.ThrowRange) return false;
            string message = queue.pawn.LabelShort + " moved out of range of the " + SDCommands.ShortLabel(head.kind) + " throw.";
            RemoveHead(queue, null);
            SDService.Reject(message);
            return true;
        }
        internal static void NotifyAction(Pawn pawn, Job job)
        {
            if (internalOrder > 0 || For(pawn) == null || OwnsHoldJob(pawn, job)) return;
            if (job?.def == JobDefOf.Goto)
            {
                if (!CanMoveWhilePreparing(pawn) || !job.playerForced && job.jobGiver != null) Cancel(pawn, "Movement interrupted preparation.");
                return;
            }
            if (job?.def == JobDefOf.Wait || job?.def == JobDefOf.Wait_Combat) return;
            Cancel(pawn, "Another action interrupted preparation.");
        }
        internal static void NotifyStop(Pawn pawn)
        { if (internalOrder == 0) Cancel(pawn, "Operator stopped."); }
        internal static bool BridgeSuccessfulGoto(Pawn pawn, JobCondition condition, bool startNewJob)
        {
            PawnStratagemQueue queue = For(pawn);
            StratagemPreparation head = Head(queue);
            return internalOrder == 0 && startNewJob && condition == JobCondition.Succeeded && head != null
                && pawn.CurJob?.def == JobDefOf.Goto && pawn.jobs.curDriver?.GetType() == typeof(JobDriver_Goto)
                && pawn.jobs.jobQueue.Count == 0 && SDService.Capable(pawn) && pawn.Map == head.map
                && Find.Maps.Contains(head.map) && pawn.stances?.stunner?.Stunned != true && !pawn.IsBurning();
        }
        internal static void AfterSuccessfulGoto(Pawn pawn)
        {
            PawnStratagemQueue queue = For(pawn);
            if (queue == null || pawn.CurJob != null) return;
            if (!SDService.Capable(pawn) || pawn.Map != Head(queue).map || !StartHold(queue, Head(queue)))
            {
                Cancel(pawn, "Operator could not resume stratagem preparation.");
                // Native JobTrackerTickInterval starts ordinary AI work when
                // curJob is null; do not call its private search recursively.
            }
        }
    }

    [HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.TryTakeOrderedJob))]
    internal static class SDQueue_OrderedAction
    {
        static void Postfix(Pawn ___pawn, Job job, bool __result)
        { if (__result) SDSequencer.NotifyAction(___pawn, job); }
    }
    [HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob))]
    internal static class SDQueue_StartedAction
    {
        static void Postfix(Pawn ___pawn, Job newJob)
        { if (___pawn?.CurJob == newJob) SDSequencer.NotifyAction(___pawn, newJob); }
    }
    [HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StopAll))]
    internal static class SDQueue_StoppedAction
    { static void Postfix(Pawn ___pawn) => SDSequencer.NotifyStop(___pawn); }
    [HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.EndCurrentJob))]
    internal static class SDQueue_CompletedMovement
    {
        static void Prefix(Pawn ___pawn, JobCondition condition, ref bool startNewJob, out bool __state)
        {
            __state = SDSequencer.BridgeSuccessfulGoto(___pawn, condition, startNewJob);
            if (__state) startNewJob = false;
        }
        static void Postfix(Pawn ___pawn, bool __state)
        { if (__state) SDSequencer.AfterSuccessfulGoto(___pawn); }
    }
    [HarmonyPatch(typeof(Pawn_DraftController), nameof(Pawn_DraftController.Drafted), MethodType.Setter)]
    internal static class SDQueue_DraftAction
    {
        static void Prefix(Pawn_DraftController __instance, bool value, out bool __state) => __state = __instance.Drafted != value;
        static void Postfix(Pawn ___pawn, bool __state)
        { if (__state) SDSequencer.NotifyStop(___pawn); }
    }
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.TryStartAttack))]
    internal static class SDQueue_PreparationAttackGate
    {
        static bool Prefix(Pawn __instance, ref bool __result)
        { if (!SDSequencer.BlocksWeaponUse(__instance)) return true; __result = false; return false; }
    }
    [HarmonyPatch(typeof(Verb), nameof(Verb.TryStartCastOn), new[] { typeof(LocalTargetInfo), typeof(LocalTargetInfo), typeof(bool), typeof(bool), typeof(bool), typeof(bool) })]
    internal static class SDQueue_PreparationVerbGate
    {
        static bool Prefix(Verb __instance, ref bool __result)
        { if (!SDSequencer.BlocksWeaponUse(__instance.CasterPawn)) return true; __result = false; return false; }
    }
}
