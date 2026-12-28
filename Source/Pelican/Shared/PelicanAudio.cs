using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    [StaticConstructorOnStartup]
    public static class PelicanAudio
    {
        // Native landing event150006105 has its main late layer at3.3s.
        // Post it during the approach,3.3s before the saved touchdown, keeping
        // the authored action delays and every recording's original tail.
        public const int LandingCueLeadTicks = 198;
        sealed class PhaseAudioState { public bool landingIssued; }
        static readonly ConditionalWeakTable<Thing_ConceptPelican, PhaseAudioState> states
            = new ConditionalWeakTable<Thing_ConceptPelican, PhaseAudioState>();
        static PelicanAudio()
        {
            TransportAudio.ExtraShips = Ships;
            TransportAudio.ExtraWorldShips = WorldShips;
            TransportAudio.ExtraMapUpdate = Update;
        }

        static IEnumerable<TransportShipAudioPose> Ships(Map map)
        {
            var state = ConceptContracts.State;
            if (state == null) yield break;
            foreach (ConceptTransportShip ship in state.transportShips)
                if (ship.map == map && !ship.Cleared)
                    yield return new TransportShipAudioPose { contract = ship.Visual,
                        position = ShipPresentation.RenderCenter(ship.Visual, map), moving = ship.departureTick >= 0,
                        motion = ship.departureTick >= 0 ? DestroyerAudioMotion.Departing : DestroyerAudioMotion.Idle,
                        motionStartTick = ship.departureTick + Mathf.Max(0, ship.outboundDelay),
                        expeditionDeparture = ship.outboundDelay >= 0 && ship.departureTick >= 0 };
            ConceptTransportShip homeShip=state.MainHomeShip(map);
            if(state.homePresentation && map==state.home && state.returnEntryTick>=0 && homeShip!=null && !homeShip.Cleared) {
                yield return new TransportShipAudioPose {contract=homeShip.Visual,position=ShipPresentation.RenderCenter(homeShip.Visual,map),
                    moving=homeShip.departureTick>=0||SDService.Tick<homeShip.arrivalTick+ConceptContracts.IngressTicks,
                    motion=homeShip.departureTick>=0?DestroyerAudioMotion.Departing:SDService.Tick<homeShip.arrivalTick+ConceptContracts.IngressTicks?DestroyerAudioMotion.Arriving:DestroyerAudioMotion.Idle,
                    motionStartTick=homeShip.departureTick>=0?homeShip.departureTick:homeShip.arrivalTick};
            }
            if (homeShip==null && state.homePresentation && map == state.home && state.returnEntryTick >= 0
                && (state.returnDepartureTick < 0 || SDService.Tick < state.returnDepartureTick + ConceptContracts.HomeDepartureTicks))
            {
                ContractRecord visual = state.HomeVisual;
                if (visual != null)
                    yield return new TransportShipAudioPose { contract = visual,
                        position = ShipPresentation.RenderCenter(visual, map), moving = state.returnDepartureTick >= 0
                            || SDService.Tick < state.returnEntryTick + ConceptContracts.IngressTicks,
                        motion = state.returnDepartureTick >= 0 ? DestroyerAudioMotion.Departing
                            : SDService.Tick < state.returnEntryTick + ConceptContracts.IngressTicks
                                ? DestroyerAudioMotion.Arriving : DestroyerAudioMotion.Idle,
                        motionStartTick = state.returnDepartureTick >= 0 ? state.returnDepartureTick : state.returnEntryTick };
            }
            // Queued escorts jump only when the destination view is ready.
            // Their service can already be running by the time the player sees them.
            if (state.arrivalGranted && !state.legacyArrivalPresented && map == state.destination && state.arrivalVisualTick >= 0)
            {
                int jump = state.arrivalVisualTick + Effects.FtlCueLeadTicks;
                if (SDService.Tick >= jump && SDService.Tick < jump + FtlArrival.GlowTicks)
                    foreach (int id in state.escortIds)
                    {
                        if (ConceptContracts.ConventionalArrival(id)) continue;
                        ContractRecord escort = SDService.Registry?.GetContract(id);
                        if (escort?.map == map && escort.state == ContractState.Operational &&
                            escort.arrivalTick == state.entryTick && Effects.ShipVisible(escort))
                            yield return new TransportShipAudioPose { contract = escort, jumpStartTick = jump,
                                position = ShipPresentation.RenderCenter(escort, map), motion = DestroyerAudioMotion.Idle,
                                motionStartTick = -1, moving = true };
                    }
            }
            if (!state.arrivalGranted || map != state.destination || state.arrivalVisualTick < 0) yield break;
            foreach (int id in new[] {state.mainId}.Concat(state.activeEscortIds))
            {
                ContractRecord member = SDService.Registry?.GetContract(id);
                if (member?.map != map || !Effects.ShipVisible(member)) continue;
                bool leaving = member.state == ContractState.Withdrawing;
                bool inbound = SDService.Tick < state.arrivalVisualTick + ConceptContracts.IngressTicks;
                yield return new TransportShipAudioPose {
                    contract = member, position = ShipPresentation.RenderCenter(member,map),
                    moving = leaving || inbound,
                    motion = leaving ? DestroyerAudioMotion.Departing : inbound ? DestroyerAudioMotion.Arriving : DestroyerAudioMotion.Idle,
                    motionStartTick = leaving ? member.departureTick : state.arrivalVisualTick,
                    // The stop recording outlasts the physical approach. Keep
                    // the shared arrival identity until those voices finish.
                    expeditionArrival = !leaving && member.arrivalTick == state.entryTick
                        && state.arrivalPresentationSchema >= ConceptContracts.CoastingArrivalSchema
                };
            }
        }

        // Only the main transport has an audible world-travel presentation.
        // Retain its identity across the map/world boundary; accompanying hulls
        // do not create duplicate overlapping globe emitters.
        static IEnumerable<TransportShipAudioPose> WorldShips()
        {
            ExpeditionFlight flight = ExpeditionFlight.Current;
            if (flight == null || !flight.Spawned
                || (flight.Phase != ExpeditionPhase.OutboundFlight && flight.Phase != ExpeditionPhase.ReturnFlight)) yield break;
            ContractRecord main = SDService.Registry?.GetContract(flight.ContractId);
            if (main != null)
                yield return new TransportShipAudioPose { contract = main, position = flight.DrawPos,
                    moving = true, motion = DestroyerAudioMotion.Cruising, motionStartTick = flight.FlightStartedAt };
        }

        public static void Update(Map map)
        {
            Thing_ConceptPelican plane = ConceptPelicanService.Current;
            if (plane?.Spawned != true || plane.Map != map || plane.Complete) return;
            PelicanFrame pose = plane.VisualFrame;
            if (!pose.Visible) return;
            float nearby = Mathf.InverseLerp(120f, 30f,
                (pose.VisualPosition.WithY(0) - Find.CameraDriver.MapPosition.ToVector3Shifted()).magnitude);
            // The native shuttle engine and VTOL jets are independent looping
            // beds. Crossfade by the same saved nacelle pose as the artwork.
            float engine = nearby * Mathf.Lerp(.7f, .36f, pose.EngineBlend);
            float jets = nearby * Mathf.Lerp(.08f, .8f, pose.EngineBlend) * Mathf.Clamp01(pose.Thrust);
            TransportAudio.Maintain("pelican-engine", plane.thingIDNumber, map, pose.VisualPosition, "SD_PelicanEngine", engine);
            TransportAudio.Maintain("pelican-jets", plane.thingIDNumber, map, pose.VisualPosition, "SD_PelicanJets", jets);
        }

        public static void PhaseChanged(Thing_ConceptPelican plane, ConceptPelicanPhase previous)
        {
            if (plane?.Spawned != true || plane.Phase == previous || !TransportAudio.CanHear(plane.Map)) return;
            string role = null;
            switch (plane.Phase)
            {
                case ConceptPelicanPhase.Opening: role = "SD_PelicanRampOpen"; break;
                case ConceptPelicanPhase.Closing: role = "SD_PelicanRampClose"; break;
                case ConceptPelicanPhase.Takeoff: role = "SD_PelicanTakeoff"; break;
            }
            // Trigger at the live saved phase edge, never from Draw or reload.
            if (role != null) TransportAudio.Play(role, plane.Map, plane.VisualFrame.VisualPosition, 1f, plane.thingIDNumber);
        }

        public static void Tick(Thing_ConceptPelican plane)
        {
            if (plane?.Spawned != true || plane.Phase != ConceptPelicanPhase.Approach) return;
            PhaseAudioState state = states.GetValue(plane, key => new PhaseAudioState());
            int cue = plane.PhaseStartedAt + Thing_ConceptPelican.ApproachTicks + Thing_ConceptPelican.LandingTicks - LandingCueLeadTicks;
            if (state.landingIssued || SDService.Tick < cue) return;
            state.landingIssued = true;
            TransportAudio.Play("SD_PelicanLanding", plane.Map, plane.VisualFrame.VisualPosition, 1f, plane.thingIDNumber);
        }

        public static void Expose(Thing_ConceptPelican plane)
        {
            PhaseAudioState state = states.GetValue(plane, key => new PhaseAudioState());
            Scribe_Values.Look(ref state.landingIssued, "physicalLandingAudioIssued");
        }
    }

    [HarmonyPatch(typeof(Thing_ConceptPelican), "SetPhase")]
    static class PelicanPhaseAudioPatch
    {
        static void Prefix(Thing_ConceptPelican __instance, out ConceptPelicanPhase __state) => __state = __instance.Phase;
        static void Postfix(Thing_ConceptPelican __instance, ConceptPelicanPhase __state) => PelicanAudio.PhaseChanged(__instance, __state);
    }
    [HarmonyPatch(typeof(Thing_ConceptPelican), "Tick")]
    static class PelicanTickAudioPatch { static void Postfix(Thing_ConceptPelican __instance) => PelicanAudio.Tick(__instance); }
    [HarmonyPatch(typeof(Thing_ConceptPelican), nameof(Thing_ConceptPelican.ExposeData))]
    static class PelicanSavedAudioPatch { static void Postfix(Thing_ConceptPelican __instance) => PelicanAudio.Expose(__instance); }
}
