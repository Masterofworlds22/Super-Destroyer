using System;
using System.Collections.Generic;
using System.Linq;
#if SD_VANILLA
#else
using CombatExtended;
#endif
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public enum SDStratagemPhase { Ready, Activating, Inbound, Ongoing, Impact, Cooldown, Unavailable }

    // Detached presentation values. Neither this view nor its clock reader owns
    // availability, resource debits, a payload, an effect or a GUI interaction.
    public readonly struct SDStratagemPresentation
    {
        public SDStratagemPhase Phase { get; }
        public float Progress0To1 { get; }
        public int RemainingTicks { get; }
        public int DurationTicks { get; }
        public int CallId { get; }
        public SDStratagemPresentation(SDStratagemPhase phase, float progress0To1, int remainingTicks, int durationTicks, int callId = -1)
        { Phase = phase; Progress0To1 = Mathf.Clamp01(progress0To1); RemainingTicks = Math.Max(0, remainingTicks); DurationTicks = Math.Max(0, durationTicks); CallId = callId; }
    }

    public static class StratagemPhases
    {
        // A saved actual contact anchors this short visual hold. There is no
        // process-local replay timer and no predicted clock can create Impact.
        public const int ImpactHoldTicks = 30;
        struct Timeline
        {
            public int first, last, firstExpected, lastExpected;
            public bool pending, longEffect;
        }
        static int Now => SDService.Tick;
        static SDStratagemPresentation State(SDStratagemPhase phase, int remaining = 0, int duration = 0, int call = -1)
            => new SDStratagemPresentation(phase, phase == SDStratagemPhase.Ongoing || phase == SDStratagemPhase.Impact ? 1f
                : duration > 0 ? 1f - Mathf.Clamp01(remaining / (float)duration) : 0f, remaining, duration, call);
        public static Color PhaseColor(StratagemKind kind)
        {
            if (kind == StratagemKind.AbsoluteDemocracy) return FleetAssault.Gold;
            if (kind == StratagemKind.Resupply || EquipmentCatalogue.IsResupply(kind)) return new Color(1f, .9f, .62f);
            if (StratagemRegistryV1.FriendlySignal(kind) || kind == StratagemKind.Activate || kind == StratagemKind.Pelican || SentrySupport.IsDefensePod(kind) || EquipmentCatalogue.IsWeapon(kind)) return new Color(.25f, .65f, 1f);
            return new Color(1f, .22f, .18f);
        }
        public static SDStratagemPresentation For(ContractRecord contract, StratagemKind kind)
            => For(contract, kind, contract?.map ?? contract?.owner?.Map);
        public static SDStratagemPresentation For(ContractRecord contract, StratagemKind kind, Map map)
        {
            if (contract == null || map == null || contract.map != null && contract.map != map || !ExternalCalls.Valid(contract, kind)) return State(SDStratagemPhase.Unavailable);
            // A later, rejected pickup must not hide the aircraft already on approach.
            // During the beacon delay the first dispatched signal has precedence.
            if (kind == StratagemKind.Pelican && SDService.Registry != null)
            {
                CallRecord pickup = null;
                foreach (CallRecord signal in SDService.Registry.calls)
                {
                    if (signal.kind != kind || signal.contractId != contract.id || signal.map != map) continue;
                    if (signal.phase == CallPhase.Effect) return ForCall(signal, map);
                    if (signal.phase != CallPhase.Beacon && signal.phase != CallPhase.Flight) continue;
                    if (pickup == null || signal.id < pickup.id) pickup = signal;
                }
                if (pickup != null) return ForCall(pickup, map);
            }
            if (contract.reservation && contract.preparedKind == kind)
            {
                StratagemQueueSnapshot queue = SDSequencer.Inspect(contract.ReservationOwner);
                int duration = queue.ContractId == contract.id && queue.Kind == kind ? Math.Max(1, queue.EntryTicks) + (kind == StratagemKind.AbsoluteDemocracy ? 0 : SDSequencer.HandlingTicks) : 0;
                int elapsed = duration > 0 ? queue.EntryElapsed + queue.HandlingElapsed : 0;
                return State(SDStratagemPhase.Activating, Math.Max(0, duration - elapsed), duration);
            }
            // Expedition crew can still extract after normal support expires.
            // The physical transport command owns its availability and reason.
            if (kind == StratagemKind.Pelican) return State(SDStratagemPhase.Ready);
            if (kind == StratagemKind.AbsoluteDemocracy && contract.state == ContractState.Queued) return State(SDStratagemPhase.Ready);
            CallRecord latest = SDService.Registry?.calls.Where(c => c.fleetOrderId == 0 && c.contractId == contract.id && c.kind == kind && c.map == map && !OneTrueFlagSupport.IsRetaliation(c))
                .OrderByDescending(c => c.id).FirstOrDefault();
            if (latest != null)
            {
                SDStratagemPresentation active = ForCall(latest, map);
                if (active.Phase == SDStratagemPhase.Activating || active.Phase == SDStratagemPhase.Inbound || active.Phase == SDStratagemPhase.Ongoing || active.Phase == SDStratagemPhase.Impact) return active;
            }
            if (kind == StratagemKind.Activate)
                return State(contract.state == ContractState.Queued || contract.state == ContractState.Operational ? SDStratagemPhase.Ready : SDStratagemPhase.Unavailable);
            if (contract.state != ContractState.Operational || Now >= contract.expiryTick) return State(SDStratagemPhase.Unavailable);
            if (EagleService.IsEagle(kind))
            {
                // Read saved state directly: EagleService.Ensure mirrors/migrates
                // fields and therefore does not belong in a presentation reader.
                EagleServiceState service = contract.eagle;
                int rearm = service?.rearmTick ?? contract.eagleRearmTick, returning = service?.returnTick ?? contract.eagleReturnTick;
                StratagemKind sortie = service?.sortieKind ?? StratagemKind.Strafe;
                if (rearm >= 0 && Now < rearm) return State(SDStratagemPhase.Cooldown, rearm - Now, EagleService.RearmTicks, latest?.id ?? -1);
                if (returning >= 0 && Now < returning) return State(SDStratagemPhase.Cooldown, returning - Now, EagleService.ReturnTicks(sortie), latest?.id ?? -1);
                bool rearmPending = service?.rearmRequested ?? contract.eagleRearmRequested;
                int stock = service != null && service.stocks != null && service.stocks.TryGetValue(kind, out int amount) ? amount : kind == StratagemKind.Strafe ? contract.eagleStock : 0;
                if (rearmPending || stock <= 0 || returning >= 0) return State(SDStratagemPhase.Unavailable);
            }
            if (ExternalCalls.Spent(contract, kind)) return State(SDStratagemPhase.Unavailable);
            int ready = contract.ReadyTick(kind);
            if (ready > Now)
            {
                int duration = latest != null && latest.committedTick >= 0 && ready > latest.committedTick ? ready - latest.committedTick : StratagemDef.For(kind).cooldownTicks;
                return State(SDStratagemPhase.Cooldown, ready - Now, duration, latest?.id ?? -1);
            }
            if (kind == StratagemKind.Laser && contract.laserCharges <= 0
                || EquipmentCatalogue.IsWeapon(kind) && !EquipmentCatalogue.IsRepeatableWeapon(kind) && EquipmentCatalogue.WeaponSpent(contract, kind)
                || EquipmentCatalogue.IsResupply(kind) && EquipmentCatalogue.ResupplySpent(contract, kind)) return State(SDStratagemPhase.Unavailable);
            if (StratagemRegistryV1.HasProvider(kind) && ExternalCalls.Unavailable(contract.owner, contract, kind) != null)
                return State(SDStratagemPhase.Unavailable);
            return State(SDStratagemPhase.Ready);
        }
        public static SDStratagemPresentation ForCall(CallRecord call, Map map)
        {
            if (call == null || map == null || call.map != map || call.phase == CallPhase.Cancelled) return State(SDStratagemPhase.Unavailable, call: call?.id ?? -1);
            // The thrown signal is still activating. Inbound starts at the
            // landed beacon, so its top-down reveal never resets at touchdown.
            if (call.phase == CallPhase.Flight) return State(SDStratagemPhase.Activating, call: call.id);
            if (call.kind == StratagemKind.Activate)
            {
                ContractRecord hire = SDService.Registry?.GetContract(call.contractId);
                if (call.phase == CallPhase.Complete || hire?.state == ContractState.Operational) return State(SDStratagemPhase.Ready, call: call.id);
                int arrival = call.startTick >= 0 ? call.startTick : PredictedLanding(call, map) + StratagemDef.For(call.kind).callInTicks;
                return Inbound(call, arrival);
            }
            if (call.kind == StratagemKind.Pelican)
                return call.phase == CallPhase.Complete ? State(SDStratagemPhase.Ready, call: call.id)
                    : TransportSupport.PickupPresentation?.Invoke(call) ?? State(SDStratagemPhase.Unavailable, call: call.id);
            if (StratagemRegistryV1.External(call.kind) && !ExternalCalls.Valid(SDService.Registry?.GetContract(call.contractId), call.kind))
                return State(SDStratagemPhase.Unavailable, call: call.id);
            Timeline timing = ContactTimeline(call, map);
            if (timing.first < 0 && timing.pending) return Inbound(call, timing.firstExpected);
            if (timing.first >= 0 && timing.pending)
                return State(timing.longEffect ? SDStratagemPhase.Ongoing : SDStratagemPhase.Impact,
                    Math.Max(0, timing.lastExpected - Now), Math.Max(1, timing.lastExpected - timing.first), call.id);
            if (timing.last >= 0 && Now >= timing.last && Now - timing.last < ImpactHoldTicks)
                return State(SDStratagemPhase.Impact, 0, ImpactHoldTicks, call.id);
            return State(SDStratagemPhase.Ready, call: call.id);
        }
        static SDStratagemPresentation Inbound(CallRecord call, int expected)
        {
            int start = call.landedTick >= 0 ? call.landedTick : call.committedTick;
            return State(SDStratagemPhase.Inbound, Math.Max(0, expected - Now), Math.Max(1, expected - start), call.id);
        }
        static int PredictedLanding(CallRecord call, Map map)
        {
            Thing_SDSignalBall ball = SentrySupport.SignalFor(map, call.id);
            return ball != null ? ball.flightStart + ball.flightTicks : call.landedTick >= 0 ? call.landedTick : Now;
        }
        static int EmissionStart(CallRecord call, Map map) => call.startTick >= 0 ? call.startTick : PredictedLanding(call, map) + StratagemDef.For(call.kind).callInTicks;
        static void Actual(ref Timeline timing, int tick)
        { if (tick < 0) return; if (timing.first < 0 || tick < timing.first) timing.first = tick; if (tick > timing.last) timing.last = tick; }
        static void Expected(ref Timeline timing, int tick)
        { if (timing.firstExpected < 0 || tick < timing.firstExpected) timing.firstExpected = tick; if (tick > timing.lastExpected) timing.lastExpected = tick; }
        static Timeline ContactTimeline(CallRecord call, Map map)
        {
            if (StratagemRegistryV1.HasProvider(call.kind))
                return new Timeline {
                    first = call.presentationFirstContactTick, last = call.presentationLastContactTick,
                    firstExpected = call.startTick, lastExpected = call.endTick, longEffect = (long)call.endTick > (long)call.startTick + 1,
                    pending = call.phase is CallPhase.Beacon or CallPhase.Effect
                };
            if (call.kind == StratagemKind.ClusterBomb)
            {
                EagleCluster.Contacts(call, map, EmissionStart(call, map), out int next, out int final);
                return new Timeline {
                    pending = final >= 0, longEffect = true, firstExpected = next, lastExpected = final,
                    first = call.presentationFirstContactTick, last = call.presentationLastContactTick
                };
            }
            if (call.kind == StratagemKind.RocketPods && call.airstrike == null)
            {
                int firstHit = EmissionStart(call, map) + EagleRockets.FlightTicks;
                return new Timeline {
                    first = -1, last = -1, pending = call.phase != CallPhase.Complete, longEffect = true,
                    firstExpected = firstHit, lastExpected = firstHit + EagleRockets.Offset(EagleRockets.ShotCount - 1)
                };
            }
            if (call.kind == StratagemKind.Airburst)
            {
                AirburstStrike.ContactWindow(call, map, EmissionStart(call, map), out int next, out int final);
                return new Timeline {
                    pending = final >= 0 && (call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect), longEffect = true,
                    firstExpected = next, lastExpected = final,
                    first = call.presentationFirstContactTick, last = call.presentationLastContactTick
                };
            }
            if (OrbitalFields.IsOrbital(call.kind))
            {
                int impact = EmissionStart(call, map) + SmokeStrike.FlightTicks;
                return new Timeline {
                    pending = call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect,
                    firstExpected = impact, lastExpected = impact,
                    first = call.presentationFirstContactTick, last = call.presentationLastContactTick
                };
            }
            if (call.kind == StratagemKind.OrbitalSmoke)
            {
                int first = -1, last = -1;
                for (int i = 0; i < SmokeStrike.Count; i++)
                {
                    if (!SmokeStrike.Center(call.beacon, i).InBounds(map)) continue;
                    int contact = SmokeStrike.Due(call, i) + SmokeStrike.FlightTicks;
                    if (first < 0) first = contact;
                    last = contact;
                }
                return new Timeline {
                    pending = call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect, longEffect = true,
                    firstExpected = first, lastExpected = last,
                    first = call.presentationFirstContactTick, last = call.presentationLastContactTick
                };
            }
            if (call.kind == StratagemKind.Railcannon)
            {
                int shot = EmissionStart(call, map);
                return new Timeline {
                    pending = call.phase == CallPhase.Beacon, firstExpected = shot, lastExpected = shot,
                    first = call.presentationFirstContactTick, last = call.presentationLastContactTick
                };
            }
#if SD_VANILLA
            var timing = new Timeline { first = call.presentationFirstContactTick, last = call.presentationLastContactTick, firstExpected = -1, lastExpected = -1, longEffect = false };
            if (call.kind == StratagemKind.Laser)
            {
                int emission = EmissionStart(call, map);
                int end = call.endTick >= 0 ? call.endTick : emission + StratagemDef.For(call.kind).effectTicks;
                timing.pending = call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect;
                timing.longEffect = true;
                timing.firstExpected = emission;
                timing.lastExpected = end - 1;
                return timing;
            }
            if (call.kind == StratagemKind.Gatling)
            {
                SDGatlingRound[] rounds = map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<SDGatlingRound>()
                    .Where(p => !p.Destroyed && p.Visual?.callId == call.id).ToArray();
                bool emissionsPending = call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect && call.emissionCursor < Effects.GatlingRoundCount;
                timing.pending = emissionsPending || rounds.Length > 0;
                timing.longEffect = true;
                int emission = EmissionStart(call, map);
                int next = Math.Min(Effects.GatlingRoundCount - 1, Math.Max(0, call.emissionCursor));
                timing.firstExpected = rounds.Length > 0 ? Now + rounds.Min(p => p.RemainingTicks)
                    : Effects.GatlingExpectedContactTick(call, map, next, emission);
                timing.lastExpected = rounds.Length > 0 ? Now + rounds.Max(p => p.RemainingTicks) : timing.firstExpected;
                if (emissionsPending) timing.lastExpected = Math.Max(timing.lastExpected,
                    Effects.GatlingExpectedContactTick(call, map, Effects.GatlingRoundCount - 1, emission));
                return timing;
            }
            if (SentrySupport.IsDefensePod(call.kind) || EquipmentCatalogue.IsEquipment(call.kind))
            {
                Thing_SDSentryDelivery pod = SentrySupport.DeliveryFor(call);
                if (pod?.impactSucceeded == true) Actual(ref timing, pod.impactTick);
                timing.pending = pod != null ? !pod.impactCommitted : call.emissionCursor == 0 && call.phase != CallPhase.Complete;
                Expected(ref timing, pod?.impactTick ?? EmissionStart(call, map));
                return timing;
            }
            if (call.kind == StratagemKind.Bomb500)
            {
                Eagle500State bomb = call.bomb500;
                if (bomb != null)
                {
                    Actual(ref timing, bomb.contactTick); timing.last = -1;
                    if (bomb.detonationCommitted) Actual(ref timing, bomb.terminalTick);
                    timing.pending = bomb.phase == Eagle500Phase.Scheduled || bomb.phase == Eagle500Phase.InFlight || bomb.phase == Eagle500Phase.Fusing;
                    timing.longEffect = bomb.phase == Eagle500Phase.Fusing;
                    SDEagle500Bomb projectile = bomb.projectile as SDEagle500Bomb;
                    int contact = projectile?.Spawned == true && !projectile.Destroyed ? Now + projectile.RemainingTicks
                        : projectile?.ballistics != null ? projectile.ballistics.releaseTick + projectile.ballistics.flightTicks
                        : (bomb.version >= 2 || bomb.launchTick < 0 ? bomb.firstReleaseTick : bomb.launchTick) + Math.Max(1, bomb.flightTicks);
                    Expected(ref timing, bomb.contactTick >= 0 ? bomb.detonationTick : contact);
                }
                else
                {
                    timing.pending = call.phase != CallPhase.Complete;
                    Expected(ref timing, EmissionStart(call, map) + Eagle500Bombs.FlightTicks);
                    timing.lastExpected = timing.firstExpected + Eagle500Bombs.FuseTicks;
                }
                return timing;
            }
            if (EagleAirstrikes.IsAirstrike(call.kind))
            {
                timing.longEffect = true;
                if (call.airstrike != null)
                {
                    foreach (EagleAirstrikeShot shot in call.airstrike.shots)
                    {
                        if (shot.state == EagleAirstrikeShotState.Impacted) Actual(ref timing, shot.terminalTick);
                        if (shot.state != EagleAirstrikeShotState.Scheduled && shot.state != EagleAirstrikeShotState.InFlight) continue;
                        timing.pending = true;
                        SDAirstrikeBomb bomb = shot.projectile as SDAirstrikeBomb;
                        int expectedContact = bomb?.Spawned == true && !bomb.Destroyed ? Now + bomb.RemainingTicks
                            : bomb?.ballistics != null ? bomb.ballistics.releaseTick + bomb.ballistics.flightTicks
                            : (call.airstrike.version >= 2 || shot.launchTick < 0 ? shot.dueTick : shot.launchTick) + Math.Max(1, call.airstrike.flightTicks);
                        Expected(ref timing, expectedContact);
                    }
                }
                else
                {
                    timing.pending = call.phase != CallPhase.Complete;
                    Expected(ref timing, EmissionStart(call, map) + EagleAirstrikes.FlightTicks);
                    timing.lastExpected = timing.firstExpected + (call.kind == StratagemKind.EagleGas ? EagleGas.LastRelease : (EagleAirstrikes.ShotCount - 1) * EagleAirstrikes.ReleaseIntervalTicks);
                }
                if (timing.firstExpected < 0) timing.firstExpected = timing.first >= 0 ? timing.first : EmissionStart(call, map);
                if (timing.lastExpected < 0) timing.lastExpected = Math.Max(timing.firstExpected, timing.last);
                return timing;
            }
            if (call.kind == StratagemKind.Strafe)
            {
                SDStrafeRound[] rounds = map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<SDStrafeRound>()
                    .Where(p => !p.Destroyed && p.Visual?.callId == call.id).ToArray();
                bool emissionsPending = call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect && call.emissionCursor < Effects.StrafeRoundCount;
                timing.pending = emissionsPending || rounds.Length > 0; timing.longEffect = true;
                int emission = EmissionStart(call, map), next = Math.Min(Effects.StrafeRoundCount - 1, Math.Max(0, call.emissionCursor));
                timing.firstExpected = rounds.Length > 0 ? Now + rounds.Min(p => p.RemainingTicks)
                    : Effects.StrafeExpectedContactTick(call, map, next, emission);
                timing.lastExpected = rounds.Length > 0 ? Now + rounds.Max(p => p.RemainingTicks) : timing.firstExpected;
                if (emissionsPending) timing.lastExpected = Math.Max(timing.lastExpected,
                    Effects.StrafeExpectedContactTick(call, map, Effects.StrafeRoundCount - 1, emission));
                return timing;
            }
            if (OrbitalBarrages.IsBarrage(call.kind))
            {
                timing.longEffect = true;
                if (call.barrage != null)
                {
                    foreach (OrbitalBarrageShot shot in call.barrage.shots)
                    {
                        if (shot.state == OrbitalBarrageShotState.Impacted) Actual(ref timing, shot.terminalTick);
                        if (shot.state != OrbitalBarrageShotState.Scheduled && shot.state != OrbitalBarrageShotState.InFlight) continue;
                        timing.pending = true;
                        SD380Shell projectile = shot.projectile as SD380Shell;
                        Expected(ref timing, projectile?.Spawned == true && !projectile.Destroyed ? Now + projectile.RemainingTicks
                            : (shot.launchTick >= 0 ? shot.launchTick : shot.dueTick) + Math.Max(1, call.barrage.flightTicks));
                    }
                }
                else
                {
                    OrbitalBarrageProfile profile = OrbitalBarrageProfiles.For(call.kind);
                    timing.pending = call.phase != CallPhase.Complete;
                    Expected(ref timing, EmissionStart(call, map) + (profile?.flightTicks ?? OrbitalBarrages.FlightTicks));
                    timing.lastExpected = timing.firstExpected + (profile?.LastEmissionOffset ?? OrbitalBarrages.LastEmissionOffsetTicks);
                }
                if (timing.firstExpected < 0) timing.firstExpected = timing.first >= 0 ? timing.first : EmissionStart(call, map);
                if (timing.lastExpected < 0) timing.lastExpected = Math.Max(timing.firstExpected, timing.last);
                return timing;
            }
            SDPrecisionShell[] live = map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<SDPrecisionShell>().Where(p => !p.Destroyed && p.Visual?.callId == call.id).ToArray();
            timing.pending = call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect || live.Length > 0;
            int expected = live.Length > 0 ? Now + live.Min(p => p.RemainingTicks)
                : EmissionStart(call, map) + SDPrecisionShell.DescentTicks(Effects.SkyHeight(map));
            timing.firstExpected = expected; timing.lastExpected = expected;
#else
            Timeline timing = new Timeline { first = -1, last = -1, firstExpected = -1, lastExpected = -1 };
            Actual(ref timing, call.presentationFirstContactTick); Actual(ref timing, call.presentationLastContactTick);
            int emission = EmissionStart(call, map);
            if (OrbitalBarrages.IsBarrage(call.kind) && call.barrage != null)
            {
                timing.longEffect = true;
                foreach (OrbitalBarrageShot shot in call.barrage.shots)
                {
                    if (shot.state == OrbitalBarrageShotState.Impacted) Actual(ref timing, shot.terminalTick);
                    if (shot.state != OrbitalBarrageShotState.Scheduled && shot.state != OrbitalBarrageShotState.InFlight) continue;
                    timing.pending = true;
                    ProjectileCE projectile = shot.projectile as ProjectileCE;
                    Expected(ref timing, projectile?.Spawned == true && !projectile.Destroyed ? Now + Math.Max(0, projectile.ticksToImpact)
                        : (shot.launchTick >= 0 ? shot.launchTick : shot.dueTick) + Math.Max(1, call.barrage.flightTicks));
                }
            }
            else if (EagleAirstrikes.IsAirstrike(call.kind) && call.airstrike != null)
            {
                timing.longEffect = true;
                foreach (EagleAirstrikeShot shot in call.airstrike.shots)
                {
                    if (shot.state == EagleAirstrikeShotState.Impacted) Actual(ref timing, shot.terminalTick);
                    if (shot.state != EagleAirstrikeShotState.Scheduled && shot.state != EagleAirstrikeShotState.InFlight) continue;
                    timing.pending = true;
                    SDAirstrikeBomb bomb = shot.projectile as SDAirstrikeBomb;
                    int expected = bomb?.Spawned == true && !bomb.Destroyed ? Now + Math.Max(0, bomb.ticksToImpact)
                        : bomb?.ballistics != null ? bomb.ballistics.releaseTick + bomb.ballistics.flightTicks
                        : (call.airstrike.version >= 2 || shot.launchTick < 0 ? shot.dueTick : shot.launchTick) + Math.Max(1, call.airstrike.flightTicks);
                    Expected(ref timing, expected);
                }
            }
            else if (call.kind == StratagemKind.Bomb500 && call.bomb500 != null)
            {
                Eagle500State bomb = call.bomb500;
                Actual(ref timing, bomb.contactTick); timing.last = -1;
                if (bomb.detonationCommitted) Actual(ref timing, bomb.terminalTick);
                timing.pending = bomb.phase == Eagle500Phase.Scheduled || bomb.phase == Eagle500Phase.InFlight || bomb.phase == Eagle500Phase.Fusing;
                timing.longEffect = bomb.phase == Eagle500Phase.Fusing;
                SDEagle500Bomb projectile = bomb.projectile as SDEagle500Bomb;
                int contact = projectile?.Spawned == true && !projectile.Destroyed ? Now + Math.Max(0, projectile.ticksToImpact)
                    : projectile?.ballistics != null ? projectile.ballistics.releaseTick + projectile.ballistics.flightTicks
                    : (bomb.version >= 2 || bomb.launchTick < 0 ? bomb.firstReleaseTick : bomb.launchTick) + Math.Max(1, bomb.flightTicks);
                Expected(ref timing, bomb.contactTick >= 0 ? bomb.detonationTick : contact);
            }
            else if (SentrySupport.IsDefensePod(call.kind) || EquipmentCatalogue.IsEquipment(call.kind))
            {
                Thing_SDSentryDelivery pod = SentrySupport.DeliveryFor(call);
                if (pod?.impactSucceeded == true) Actual(ref timing, pod.impactTick);
                timing.pending = pod != null ? !pod.impactCommitted : call.emissionCursor == 0 && call.phase != CallPhase.Complete;
                Expected(ref timing, pod?.impactTick ?? emission);
            }
            else if (OrbitalBarrages.IsBarrage(call.kind))
            {
                OrbitalBarrageProfile profile = OrbitalBarrageProfiles.For(call.kind);
                timing.pending = call.phase != CallPhase.Complete; timing.longEffect = true;
                Expected(ref timing, emission + (profile?.flightTicks ?? OrbitalBarrages.FlightTicks));
                timing.lastExpected = timing.firstExpected + (profile?.LastEmissionOffset ?? OrbitalBarrages.LastEmissionOffsetTicks);
            }
            else if (EagleAirstrikes.IsAirstrike(call.kind) || call.kind == StratagemKind.Bomb500)
            {
                timing.pending = call.phase != CallPhase.Complete; timing.longEffect = EagleAirstrikes.IsAirstrike(call.kind);
                Expected(ref timing, emission + (EagleAirstrikes.IsAirstrike(call.kind) ? EagleAirstrikes.FlightTicks : Eagle500Bombs.FlightTicks));
                timing.lastExpected = timing.firstExpected + (EagleAirstrikes.IsAirstrike(call.kind) ? (call.kind == StratagemKind.EagleGas ? EagleGas.LastRelease : (EagleAirstrikes.ShotCount - 1) * EagleAirstrikes.ReleaseIntervalTicks) : Eagle500Bombs.FuseTicks);
            }
            else
            {
                timing.longEffect = call.kind == StratagemKind.Gatling || call.kind == StratagemKind.Strafe || call.kind == StratagemKind.Laser;
                ProjectileCE[] live = map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<ProjectileCE>()
                    .Where(p => !p.Destroyed && ((p as ISDOrbitalVisual)?.Visual?.callId == call.id || p is SDHeatProbe heat && heat.callId == call.id)).ToArray();
                timing.pending = call.phase == CallPhase.Flight || call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect || live.Length > 0;
                // Before native launch this is only a countdown forecast. Once
                // real CE projectiles exist, their saved native clocks own ETA.
                int flight = call.kind == StratagemKind.Laser ? 0 : live.Length > 0 ? Mathf.CeilToInt(live.Max(p => p.startingTicksToImpact))
                    : Mathf.CeilToInt(Effects.SkyHeight(map) * 60f / (call.kind == StratagemKind.Precision ? 100f : 160f));
                int finalEmission = emission;
                if (call.kind == StratagemKind.Gatling) finalEmission += Mathf.CeilToInt(179f * 1200f / 180f);
                else if (call.kind == StratagemKind.Strafe) finalEmission += Mathf.CeilToInt(59f * Effects.EagleEmissionTicks(call, map) / 60f);
                else if (call.kind == StratagemKind.Laser) finalEmission = (call.endTick >= 0 ? call.endTick : emission + StratagemDef.For(call.kind).effectTicks) - 1;
                Expected(ref timing, emission + flight); timing.lastExpected = Math.Max(timing.lastExpected, finalEmission + flight);
                if (live.Length > 0)
                {
                    timing.firstExpected = live.Min(p => Now + Math.Max(0, p.ticksToImpact));
                    int lastLive = live.Max(p => Now + Math.Max(0, p.ticksToImpact));
                    bool futureEmissions = call.kind == StratagemKind.Gatling && call.emissionCursor < 180 || call.kind == StratagemKind.Strafe && call.emissionCursor < 60;
                    timing.lastExpected = futureEmissions ? Math.Max(lastLive, finalEmission + flight) : lastLive;
                }
            }
            if (timing.firstExpected < 0) timing.firstExpected = timing.first >= 0 ? timing.first : emission;
            if (timing.lastExpected < 0) timing.lastExpected = Math.Max(timing.firstExpected, timing.last);
#endif
            return timing;
        }
        public static bool ImpactVisible(CallRecord call, Map map) => ForCall(call, map).Phase == SDStratagemPhase.Impact;
        public static string PhaseLabel(SDStratagemPresentation state)
        {
            if (state.Phase == SDStratagemPhase.Impact) return "Impact";
            if (state.Phase != SDStratagemPhase.Inbound && state.Phase != SDStratagemPhase.Ongoing) return null;
            int seconds = Mathf.CeilToInt(state.RemainingTicks / 60f);
            return (state.Phase == SDStratagemPhase.Inbound ? "INBOUND " : "ONGOING ") + (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
        }
    }
}
