using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace SuperDestroyer.PelicanConcept
{
    public static class ConceptPelicanBoarding
    {
        public static JobDef BoardJob => DefDatabase<JobDef>.GetNamed("SDPC_BoardPelican");
        public static JobDef CarryJob => DefDatabase<JobDef>.GetNamed("SDPC_CarryToPelican");

        public static bool IsBoardingJob(Job job, Thing_ConceptPelican plane, Pawn passenger)
            => job != null && ((job.def.defName == "SDPC_BoardPelican" && job.targetA.Thing == plane)
                || (job.def.defName == "SDPC_CarryToPelican" && job.targetB.Thing == plane && job.targetA.Thing == passenger));

        public static bool OrderBoard(Thing_ConceptPelican plane, Pawn pawn, out string reason)
        {
            if (!plane.CanBoard(pawn, out reason)) return false;
            if (IsBoardingJob(pawn.CurJob, plane, pawn)) return true;
            Job job = JobMaker.MakeJob(BoardJob, plane, plane.EntranceCell);
            job.playerForced = true;
            if (pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc)) return true;
            reason = "The pawn could not start the boarding job.";
            return false;
        }

        // Select the requester first, retain existing seat claims, and never
        // submit more new boarding orders than the remaining four real seats.
        // The jobs still walk and enter through the native ramp admission path.
        public static Pawn[] GroupCandidates(Thing_ConceptPelican plane, IEnumerable<Pawn> selected)
        {
            if (plane == null || selected == null || !plane.BoardingOpen) return new Pawn[0];
            Pawn[] claims = plane.ClaimedPassengers;
            int remaining = System.Math.Max(0, Thing_ConceptPelican.Capacity - plane.AboardCount - claims.Length);
            var result = new List<Pawn>();
            foreach (Pawn pawn in selected.Where(p => p != null).Distinct().OrderBy(p => p == plane.Caller ? 0 : 1).ThenBy(p => p.thingIDNumber))
            {
                if (!plane.CanBoard(pawn, out string ignored)) continue;
                if (claims.Contains(pawn)) result.Add(pawn);
                else if (remaining > 0) { result.Add(pawn); remaining--; }
            }
            return result.ToArray();
        }

        public static bool OrderGroup(Thing_ConceptPelican plane, IEnumerable<Pawn> selected, out string reason)
        {
            Pawn[] requested = selected?.Where(p => p != null).Distinct().ToArray() ?? new Pawn[0];
            Pawn[] candidates = GroupCandidates(plane, requested);
            int ordered = 0;
            reason = null;
            foreach (Pawn pawn in candidates)
                if (OrderBoard(plane, pawn, out string failure)) ordered++;
                else reason = failure;
            if (ordered == 0) { reason = reason ?? "No selected pawn can board an available seat."; return false; }
            int skipped = requested.Length - ordered;
            if (skipped > 0)
                Messages.Message("Pelican: " + ordered + " boarding; " + skipped + " selected pawn(s) cannot board or have no free seat.", plane, MessageTypeDefOf.CautionInput, false);
            reason = null;
            return true;
        }

        public static bool CanCarry(Thing_ConceptPelican plane, Pawn carrier, Pawn passenger, out string reason)
        {
            reason = null;
            if (plane?.BoardingOpen != true) reason = "The Pelican's ramp is not open for boarding.";
            else if (carrier?.Spawned != true || carrier.Map != plane.Map || carrier.Downed
                || !Thing_ConceptPelican.FreePlayerPawn(carrier)) reason = "A conscious pawn must carry the passenger to the open rear ramp.";
            else if (passenger == null || passenger == carrier || !passenger.Downed || !passenger.Spawned || passenger.Map != plane.Map
                || !Thing_ConceptPelican.FreePlayerPawn(passenger)) reason = "Select a free downed expedition passenger on this map.";
            else if (carrier.carryTracker?.CarriedThing != null) reason = "The carrier's hands are already occupied.";
            else if (!carrier.CanReach(passenger, PathEndMode.Touch, Danger.Deadly) || !carrier.CanReach(plane.EntranceCell, PathEndMode.OnCell, Danger.Deadly))
                reason = "The carrier cannot reach the passenger and rear ramp.";
            if (reason != null) return false;
            return plane.CanReserveSeat(carrier, passenger, out reason);
        }

        public static bool OrderCarry(Thing_ConceptPelican plane, Pawn carrier, Pawn passenger, out string reason)
        {
            if (!CanCarry(plane, carrier, passenger, out reason)) return false;
            Job job = JobMaker.MakeJob(CarryJob, passenger, plane, plane.EntranceCell);
            job.count = 1; job.playerForced = true;
            if (carrier.jobs.TryTakeOrderedJob(job, JobTag.Misc)) return true;
            reason = "The carrier could not start the passenger boarding job.";
            return false;
        }
    }

    public sealed class JobDriver_ConceptBoardPelican : JobDriver
    {
        Thing_ConceptPelican Plane => job.targetA.Thing as Thing_ConceptPelican;
        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            // A native reservation of this nonstacked aircraft consumes its
            // single Thing, regardless of maxPawns. Later forced board jobs
            // would then interrupt earlier passengers. Native EnterTransporter
            // also avoids reserving its whole transporter; our saved seat
            // claims supply the actual four-passenger admission limit.
            return Plane != null && Plane.TryReserveSeat(pawn, pawn, out string ignored);
        }
        protected override IEnumerable<Toil> MakeNewToils()
        {
            AddFinishAction(condition => Plane?.ReleaseSeat(pawn));
            this.FailOn(() => Plane == null || !Plane.BoardingOpen || pawn.Downed);
            yield return Toils_Goto.GotoCell(TargetIndex.B, PathEndMode.OnCell);
            Toil enter = ToilMaker.MakeToil("BoardPhysicalPelican");
            enter.initAction = () => {
                if (!Plane.TryBoardAtRamp(pawn, pawn, false, out string reason))
                { SDService.Reject(reason); EndJobWith(JobCondition.Incompletable); }
            };
            enter.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return enter;
        }
    }

    public sealed class JobDriver_ConceptCarryToPelican : JobDriver
    {
        Pawn Passenger => job.targetA.Thing as Pawn;
        Thing_ConceptPelican Plane => job.targetB.Thing as Thing_ConceptPelican;
        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            if (Plane == null || Passenger == null || !Plane.TryReserveSeat(pawn, Passenger, out string ignored)) return false;
            if (pawn.Reserve(Passenger, job, 1, -1, null, errorOnFailed)) return true;
            Plane.ReleaseSeat(pawn); return false;
        }
        protected override IEnumerable<Toil> MakeNewToils()
        {
            AddFinishAction(condition => Plane?.ReleaseSeat(pawn));
            this.FailOn(() => Plane == null || !Plane.BoardingOpen || pawn.Downed || Passenger == null || !Thing_ConceptPelican.FreePlayerPawn(Passenger));
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
            // Native carry owns and renders the original downed pawn while the
            // rescuer physically walks to the aircraft; no duplicate proxy.
            yield return Toils_Haul.StartCarryThing(TargetIndex.A, false, false, false, false, false);
            yield return Toils_Goto.GotoCell(TargetIndex.C, PathEndMode.OnCell);
            Toil enter = ToilMaker.MakeToil("CarryIntoPhysicalPelican");
            enter.initAction = () => {
                if (!Plane.TryBoardAtRamp(pawn, Passenger, true, out string reason))
                { SDService.Reject(reason); EndJobWith(JobCondition.Incompletable); }
            };
            enter.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return enter;
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetFloatMenuOptions))]
    public static class ConceptPelicanCarryMenu
    {
        public static IEnumerable<FloatMenuOption> Postfix(IEnumerable<FloatMenuOption> __result, Pawn __instance, Pawn selPawn)
        {
            foreach (FloatMenuOption option in __result) yield return option;
            Thing_ConceptPelican plane = ConceptPelicanService.Current;
            if (plane == null || !__instance.Downed || __instance.Map != plane.Map || __instance.Faction != Faction.OfPlayer) yield break;
            Pawn passenger = __instance;
            string label = "Carry " + passenger.LabelShortCap + " to Pelican";
            if (ConceptPelicanBoarding.CanCarry(plane, selPawn, passenger, out string reason))
                yield return new FloatMenuOption(label, () => {
                    if (!plane.OrderCarry(selPawn, passenger, out string failed)) SDService.Reject(failed);
                }, PelicanPresentation.Carry, Color.white);
            else yield return new FloatMenuOption(label + ": " + reason, null, PelicanPresentation.Carry, Color.white);
        }
    }
}
