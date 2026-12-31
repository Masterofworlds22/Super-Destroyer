using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    public static partial class SentrySupport
    {
        public const int SetupTicks = 60, LifetimeTicks = 7200, RetractionTicks = 60, VisibleDescentTicks = 132;
        public const int PrelaunchWaitTicks = 120, DeliveryDelayTicks = PrelaunchWaitTicks + VisibleDescentTicks;
        public const int VerticalDescentTicks = 40, LateralAlignmentTicks = 24;
        public const int EjectionTicks = 10, TransferTicks = 82, DiveTicks = 24, BrakingTicks = 16, LidEjectionDelayTicks = 12;
        public const int ShellHoldTicks = 180, ShellFadeTicks = 120;
        public const int RocketMagazineSize = 16, RocketReloadTicks = 120, RocketShotTicks = 51;
        public const float CrushDamage = 1000f, CrushPenetration = 400f;
        static readonly List<SentryEmission> emissions = new List<SentryEmission>();
        public static IReadOnlyList<SentryEmission> Emissions => emissions;
        public static event Action<Building_SDSentry, SentryEmission> ShotEmitted;
        public static int DeliveryImpacts, DeliveryFailures, Deployments, CrushedThings;
        public static CellRect Footprint(IntVec3 anchor) => GenAdj.OccupiedRect(anchor, Rot4.North, new IntVec2(1, 1));
        public static Vector3 Center(IntVec3 anchor)
        {
            CellRect rect = Footprint(anchor);
            return new Vector3((rect.minX + rect.maxX + 1f) / 2f, AltitudeLayer.Building.AltitudeFor(), (rect.minZ + rect.maxZ + 1f) / 2f);
        }
        public static bool ValidateLanding(Map map, IntVec3 anchor, out string reason)
        {
            reason = null;
            if (map == null) { reason = "Hellpod landing map is unavailable."; return false; }
            foreach (IntVec3 cell in Footprint(anchor))
            {
                if (!cell.InBounds(map)) { reason = "The Hellpod landing cell must be inside the map."; return false; }
                RoofDef roof = cell.GetRoof(map);
                if (roof != null && roof.isNatural) { reason = "A Hellpod cannot pass through natural roofing."; return false; }
                TerrainDef terrain = cell.GetTerrain(map);
                if (terrain == null || terrain.passability == Traversability.Impassable)
                { reason = "A Hellpod needs passable underlying terrain."; return false; }
                if (terrain.dangerous || terrain.burnDamage > 0)
                { reason = "A Hellpod cannot deploy on hazardous terrain."; return false; }
                // The anchored Hellpod is the turret's support. Core marsh and
                // shallow lake/ocean/river water expose ShallowWater instead of
                // Light; ordinary construction footing is not required here.
                // Water still needs that actual affordance: passable chest-deep
                // water only exposes Walkable/Bridgeable and remains invalid.
                bool shallow = terrain.affordances?.Any(a => a?.defName == "ShallowWater") == true;
                if (terrain.IsWater && !shallow)
                { reason = "A Hellpod cannot deploy into deep or chest-deep water."; return false; }
                if (terrain.affordances?.Contains(TerrainAffordanceDefOf.Light) != true && !shallow)
                { reason = "A Hellpod needs supported ground, marsh or shallow water."; return false; }
            }
            // Constructed roofing and occupied buildings are deliberately legal.
            // Actual impact damage, rather than preflight deletion, clears them.
            return true;
        }
        static bool Terminal(CallRecord call) => call != null && (call.result == "sentry_deployed" || call.result == "relay_deployed" || call.result == "minefield_deployed"
            || (call.result ?? "").StartsWith("sentry_failed:", StringComparison.Ordinal));

        public static void BeginDelivery(CallRecord call)
        {
            if (call == null || !IsDefensePod(call.kind) || Terminal(call)) return;
            bool relay = call.kind == StratagemKind.ShieldRelay;
            if (relay && RelayAt(call.map, call.beacon, call.id) != null) return;
            bool mine = IsMine(call.kind);
            if (mine && DispenserAt(call.map, call.beacon, call.id) != null) return;
            Building_SDSentry existing = relay || mine ? null : SentryFor(call);
            if (existing != null) { if (existing.state != SentryState.Deploying) CompleteDeployment(existing); return; }
            if (DeliveryFor(call) != null) return;
            // The persistent call cursor is a second fence against duplication
            // after destruction or loading. It is not a process-local cache.
            if (call.emissionCursor > 0) { FailCall(call.id, "delivery_entity_missing"); return; }
            if (call.map == null || call.startTick < 0) { FailCall(call.id, "delivery_context_missing"); return; }
            Thing_SDSentryDelivery delivery = (Thing_SDSentryDelivery)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_SentryDelivery"));
            delivery.callId = call.id; delivery.impactTick = call.startTick; delivery.kind = call.kind;
            delivery.contractId = call.contractId; delivery.owner = call.owner; delivery.anchor = call.beacon;
            delivery.queueStartTick = call.landedTick >= 0 ? call.landedTick : call.startTick - DeliveryDelayTicks;
            // Existing queued calls keep their original due tick and old path.
            // New definitions reserve120ticks before the actual132tick flight.
            bool legacyCall = call.landedTick >= 0 && call.startTick - call.landedTick < DeliveryDelayTicks;
            delivery.flightStartTick = legacyCall ? call.landedTick : call.startTick - VisibleDescentTicks;
            delivery.launchSource = Effects.CallSkySource(call, call.map);
            delivery.InitializeFlightPath(legacyCall);
            delivery.lidEjectTick = call.startTick + LidEjectionDelayTicks;
            GenSpawn.Spawn(delivery, call.beacon, call.map);
            call.emissionCursor = 1; call.result = mine ? "minefield_delivering" : relay ? "relay_delivering" : "sentry_delivering";
            delivery.EnsureLaunchSourceLatched();
            if (SDService.Tick >= delivery.impactTick) delivery.ImpactNow();
        }
        public static void TickDelivery(CallRecord call)
        {
            if (call == null || Terminal(call)) return;
            BeginDelivery(call);
            if (call.kind == StratagemKind.ShieldRelay || IsMine(call.kind)) return;
            Building_SDSentry sentry = SentryFor(call);
            if (sentry != null && sentry.state != SentryState.Deploying) CompleteDeployment(sentry);
        }
        public static bool DeliveryComplete(CallRecord call)
        {
            if (Terminal(call)) return true;
            if (call != null && (call.kind == StratagemKind.ShieldRelay || IsMine(call.kind))) return false;
            Building_SDSentry sentry = SentryFor(call);
            return sentry != null && sentry.state != SentryState.Deploying;
        }
        public static void DrawDelivery(CallRecord call) { }
        public static void CompleteDeployment(Building_SDSentry sentry)
        {
            CallRecord call = SDService.Registry?.GetCall(sentry.callId);
            if (call != null && !Terminal(call)) { call.result = "sentry_deployed"; Deployments++; }
        }
        public static void FailCall(int callId, string reason)
        {
            CallRecord call = SDService.Registry?.GetCall(callId);
            if (call == null || Terminal(call)) return;
            call.result = "sentry_failed:" + reason; DeliveryFailures++;
            if (call.map == Find.CurrentMap)
                Messages.Message((IsMine(call.kind) ? "Minefield" : call.kind == StratagemKind.ShieldRelay ? "Shield relay" : "Sentry") + " delivery failed: " + reason.Replace('_', ' ') + (call.fleetOrderId == 0 ? ". Deployment cooldown remains spent." : "."), MessageTypeDefOf.NeutralEvent, false);
        }
        internal static void ObserveEmission(Building_SDSentry sentry, SentryEmission observation)
        {
            if (SDArgs.Native)
            {
                if (emissions.Count >= 4096) emissions.RemoveRange(0, 1024);
                emissions.Add(observation);
            }
            ShotEmitted?.Invoke(sentry, observation);
        }
        public static void Cue(string name, Map map, Vector3 position)
        {
            if (map == null || map != Find.CurrentMap) return;
            DefDatabase<SoundDef>.GetNamedSilentFail(name)?.PlayOneShot(new TargetInfo(position.ToIntVec3(), map));
        }
    }

    // The pod owns its once-only impact and its visual shell after the temporary
    // turret is gone. The turret alone owns damage, ammunition and expiry.
    public enum SentryPodFlightPhase { Ejection, Transfer, Dive, Braking, Grounded, Waiting }

    public sealed class Thing_SDSentryDelivery : Thing, IThingHolder
    {
        public Building_SDSentry sentry;
        ThingOwner<Thing> equipmentCargo;
        public EquipmentManifest equipmentManifest;
        public Thing equipmentPayload;
        // Original physical identities remain tracked after release. The old
        // single reference stays as the revision-one/two compatibility field.
        public List<Thing> equipmentPayloads = new List<Thing>();
        public List<int> equipmentDetachedIds = new List<int>();
        public int equipmentPreparedCount;
        public bool equipmentCargoPrepared, equipmentCargoReleased, equipmentCargoUnavailable;
        public string quarantinedEquipmentXml;
        public int equipmentRetractTick = -1;
        public int flagStandId = -1;
        public bool equipmentExtendCueIssued, equipmentRetractCueIssued;
        public Thing_SDSentryDelivery() { equipmentCargo = new ThingOwner<Thing>(this); }
        public bool IsEquipmentPod => EquipmentCatalogue.IsEquipment(kind);
        public ThingOwner<Thing> EquipmentCargo => equipmentCargo;
        public Thing PayloadThing => equipmentPayload != null && !equipmentPayload.Destroyed ? equipmentPayload
            : equipmentPayloads?.FirstOrDefault(payload => payload != null && !payload.Destroyed) ?? equipmentCargo.FirstOrDefault();
        public IEnumerable<Thing> EquipmentPayloads => (equipmentPayloads ?? Enumerable.Empty<Thing>())
            .Concat(equipmentPayload == null ? Enumerable.Empty<Thing>() : new[] { equipmentPayload })
            .Concat(equipmentCargo ?? Enumerable.Empty<Thing>()).Where(t => t != null && !t.Destroyed).Distinct();
        public IEnumerable<Thing> EquipmentPayloadsInRack => EquipmentPayloads.Where(PayloadInRack);
        public int EquipmentPreparedCount => equipmentPreparedCount;
        public bool EquipmentCargoReleased => equipmentCargoReleased;
        public bool HasEquipmentCargo => equipmentCargo.Count > 0;
        public int EquipmentSetupTick => impactTick + SentrySupport.SetupTicks;
        public float EquipmentRetraction => equipmentRetractTick < 0 ? 0 : Mathf.Clamp01((SDService.Tick - equipmentRetractTick) / 60f);
        public float EquipmentEmergence => equipmentRetractTick >= 0 ? 1f - EquipmentRetraction : !lidEjected ? 0 : Mathf.Clamp01((SDService.Tick - lidEjectTick)
            / (float)(SentrySupport.SetupTicks - SentrySupport.LidEjectionDelayTicks));
        public bool PayloadInRack(Thing payload) => equipmentRetractTick < 0 && payload != null && !payload.Destroyed
            && EquipmentPayloads.Contains(payload) && equipmentDetachedIds?.Contains(payload.thingIDNumber) != true && (equipmentCargo.Contains(payload)
                || (payload.Spawned && payload.Map == Map && payload.Position == anchor)
                || FlagSocket.Attached(this, payload));
        public bool EquipmentPayloadInRack => EquipmentPayloads.Any(PayloadInRack);
        public bool EquipmentPayloadOutsidePod => EquipmentPayloads.Any(payload => payload.Spawned
            || (payload.ParentHolder != null && payload.ParentHolder != this));
        public void RememberEquipmentPayload(Thing payload)
        {
            if (payload == null) return;
            equipmentPayloads = equipmentPayloads ?? new List<Thing>();
            if (!equipmentPayloads.Contains(payload)) equipmentPayloads.Add(payload);
            if (equipmentPayload == null) equipmentPayload = payload;
        }
        void ObserveEquipmentRemoval()
        {
            if (!equipmentCargoReleased) return;
            equipmentDetachedIds = equipmentDetachedIds ?? new List<int>();
            foreach (Thing payload in EquipmentPayloads)
                if (!equipmentCargo.Contains(payload) && (!payload.Spawned || payload.Map != Map || payload.Position != anchor)
                    && !FlagSocket.Attached(this, payload)
                    && !equipmentDetachedIds.Contains(payload.thingIDNumber)) equipmentDetachedIds.Add(payload.thingIDNumber);
        }
        public ThingOwner GetDirectlyHeldThings() => equipmentCargo;
        public void GetChildHolders(List<IThingHolder> outChildren) => ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, equipmentCargo);
        public int callId, contractId, impactTick = -1, flightStartTick = -1, lidEjectTick = -1;
        public int queueStartTick = -1, horizontalBrakingStartTick = -1;
        public int shellFadeStartTick = -1, shellEndTick = -1;
        public StratagemKind kind;
        public Pawn owner;
        public IntVec3 anchor;
        public Vector3 launchSource;
        // Versioned, source-latched presentation path. Every waypoint and phase
        // boundary survives native Scribe; later ship hover cannot bend it.
        public int flightPathVersion, ejectionEndTick = -1, transferEndTick = -1, brakingStartTick = -1;
        public Vector3 ejectionPoint, transferControl1, transferControl2, overheadPoint;
        public float diveInitialSpeed, divePeakSpeed, diveImpactSpeed;
        // Version2 begins at altitude and falls under gravity, followed by a
        // short terminal retroburn. It never launches upward from the hull.
        // Horizontal steering decelerates on one straight route until aligned
        // over the beacon; it is not a Bezier curve or a3D physics simulation.
        public float ballisticGravity, ballisticInitialVerticalSpeed, ballisticApexHeight;
        public float ballisticLaunchHeight;
        public Vector3 groundLaunchOrigin;
        public bool launchSourceLatched;
        // Consumed once at actual launch, including off-map audio suppression.
        // A negative cue tick identifies an older airborne save whose past cue
        // is deliberately not reconstructed or replayed after the update.
        public bool launchCueIssued;
        public int launchCueTick = -1;
        public bool impactCommitted, impactSucceeded, incomingAnnounced, lidEjected;
        public bool impactShakeIssued;
        public string failureReason;
        public List<int> crushedIds = new List<int>();
        public int DebrisSeed => unchecked(callId * 486187739 + contractId * 16777619);
        public HellpodArtExtension Art => def.GetModExtension<HellpodArtExtension>();
        public bool Landed => impactCommitted;
        public bool WaitingForLaunch => !Landed && flightPathVersion >= 2 && SDService.Tick < flightStartTick;
        public bool FlightVisible => Landed || flightPathVersion < 2
            || (SDService.Tick >= flightStartTick && launchSourceLatched);
        public float FlightProgress => Mathf.InverseLerp(flightStartTick, impactTick, SDService.Tick);
        public bool Braking => !Landed && FlightVisible && SDService.Tick >= (flightPathVersion > 0 ? brakingStartTick : impactTick - 30);
        public SentryPodFlightPhase FlightPhase
        {
            get
            {
                if (Landed || SDService.Tick >= impactTick) return SentryPodFlightPhase.Grounded;
                if (WaitingForLaunch) return SentryPodFlightPhase.Waiting;
                if (flightPathVersion <= 0) return Braking ? SentryPodFlightPhase.Braking : SentryPodFlightPhase.Transfer;
                if (SDService.Tick < ejectionEndTick) return SentryPodFlightPhase.Ejection;
                if (SDService.Tick < transferEndTick) return SentryPodFlightPhase.Transfer;
                return Braking ? SentryPodFlightPhase.Braking : SentryPodFlightPhase.Dive;
            }
        }
        // Airborne pod/body/jet materials should stay immediately below the
        // hull render queue. They remain above ground objects, but the issuing
        // hull naturally occludes its underside socket during ejection.
        public bool UnderHull => !Landed;
        public bool GroundShellVisible => Landed && ShellOpacity > .001f;
        public Vector3 FlightDrawPosition => Landed ? SentrySupport.Center(anchor) : PositionAtTick(SDService.Tick);
        public Vector3 FlightVelocity
        {
            get
            {
                if (Landed || !FlightVisible) return Vector3.zero;
                if (flightPathVersion >= 2)
                    return GroundVelocityAtTick(SDService.Tick) + Vector3.forward * HeightVelocityAtTick(SDService.Tick);
                int before = Mathf.Max(flightStartTick, SDService.Tick - 1), after = Mathf.Min(impactTick, SDService.Tick + 1);
                return after <= before ? Vector3.zero : (PositionAtTick(after) - PositionAtTick(before)) / (after - before);
            }
        }
        public float FlightYaw
        {
            get
            {
                Vector3 direction = FlightVelocity.Yto0();
                return direction.sqrMagnitude < .000001f ? 180f : direction.AngleFlat();
            }
        }
        // Pitch/height are presentation values, not CE collision height.
        // The flat map projects height northwards; worldY remains a draw layer.
        public float FlightPitch
        {
            get
            {
                if (flightPathVersion >= 2)
                {
                    if (WaitingForLaunch) return 90f;
                    if (SDService.Tick >= transferEndTick) return 90f;
                    float horizontalSpeed = GroundVelocityAtTick(SDService.Tick).magnitude;
                    float verticalSpeed = Mathf.Abs(HeightVelocityAtTick(SDService.Tick));
                    return Mathf.Atan2(verticalSpeed, Mathf.Max(.00001f, horizontalSpeed)) * Mathf.Rad2Deg;
                }
                if (FlightPhase == SentryPodFlightPhase.Ejection)
                    return Mathf.Lerp(70f, 24f, Mathf.InverseLerp(flightStartTick, ejectionEndTick, SDService.Tick));
                if (FlightPhase == SentryPodFlightPhase.Transfer)
                {
                    float t = Mathf.InverseLerp(ejectionEndTick, transferEndTick, SDService.Tick);
                    return Mathf.Lerp(24f, 90f, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.72f, 1f, t)));
                }
                return 90f;
            }
        }
        public float FlightBank
        {
            get
            {
                if (flightPathVersion != 1 || FlightPhase != SentryPodFlightPhase.Transfer) return 0;
                Vector3 before = PositionAtTick(SDService.Tick) - PositionAtTick(Mathf.Max(flightStartTick, SDService.Tick - 2));
                Vector3 after = PositionAtTick(Mathf.Min(impactTick, SDService.Tick + 2)) - PositionAtTick(SDService.Tick);
                if (before.sqrMagnitude < .000001f || after.sqrMagnitude < .000001f) return 0;
                return Mathf.Clamp(Mathf.DeltaAngle(before.AngleFlat(), after.AngleFlat()) * 3f, -28f, 28f);
            }
        }
        public float RetroIntensity
        {
            get
            {
                if (!Braking) return 0;
                float t = Mathf.InverseLerp(flightPathVersion > 0 ? brakingStartTick : impactTick - 30, impactTick, SDService.Tick);
                return Mathf.Lerp(.75f, 1f, Mathf.Clamp01(t * 4f));
            }
        }
        public float Opacity => shellFadeStartTick < 0 ? 1 : Mathf.Clamp01((shellEndTick - SDService.Tick) / (float)SentrySupport.ShellFadeTicks);
        public float ShellOpacity => Opacity;
        public Vector3 CurrentPosition => FlightDrawPosition;
        public float BallisticHeight => HeightAtTick(SDService.Tick);
        public float BallisticApexTick => flightStartTick;
        public Vector3 FlightGroundPosition => GroundPositionAtTick(SDService.Tick);

        public void InitializeFlightPath(bool legacyPath = false)
        {
            if (flightPathVersion > 0) return;
            if (!legacyPath)
            {
                flightPathVersion = 2;
                if (queueStartTick < 0) queueStartTick = flightStartTick - SentrySupport.PrelaunchWaitTicks;
                ConfigureBallisticPath();
                return;
            }
            flightPathVersion = 1;
            launchSourceLatched = true;
            int duration = Mathf.Max(4, impactTick - flightStartTick);
            // Preserve the actual saved call's due tick, including a call made
            // before an update. Legacy definitions use108ticks; other durations
            // scale these phase boundaries without moving gameplay impact.
            float scale = duration / 108f;
            ejectionEndTick = flightStartTick + Mathf.Max(1, Mathf.RoundToInt(10 * scale));
            transferEndTick = ejectionEndTick + Mathf.Max(1, Mathf.RoundToInt(56 * scale));
            brakingStartTick = impactTick - Mathf.Max(1, Mathf.RoundToInt(16 * scale));
            transferEndTick = Mathf.Min(transferEndTick, brakingStartTick - 1);

            Vector3 destination = SentrySupport.Center(anchor);
            Vector3 towards = (destination - launchSource).Yto0();
            float routeDistance = towards.magnitude;
            towards = routeDistance > .001f ? towards / routeDistance : Vector3.back;
            Vector3 side = new Vector3(-towards.z, 0, towards.x);
            if ((DebrisSeed & 1) != 0) side = -side;
            // The launch begins at the registered underside socket. Its first
            // hard kick clears the hull downward in the map's projection;
            // the subsequent bowed transfer has no stationary/ease-in hold.
            ejectionPoint = launchSource + towards * 2.4f + Vector3.back * 5.8f + side * 1.4f;
            float height = Mathf.Clamp(routeDistance * .42f, 12f, 24f);
            overheadPoint = destination + Vector3.forward * height;
            float bend = Mathf.Clamp(routeDistance * .18f, 6f, 13f);
            transferControl1 = ejectionPoint + towards * Mathf.Max(3f, routeDistance * .12f) + side * bend;
            transferControl2 = overheadPoint + Vector3.forward * 3.2f + side * (bend * .42f);

            float diveDuration = Mathf.Max(1, brakingStartTick - transferEndTick);
            float brakeDuration = Mathf.Max(1, impactTick - brakingStartTick);
            const float terminalFraction = .45f;
            diveInitialSpeed = Mathf.Min(.22f / Mathf.Max(.1f, scale), height / (diveDuration + brakeDuration) * .65f);
            divePeakSpeed = (height - .5f * diveInitialSpeed * diveDuration)
                / (.5f * diveDuration + .5f * (1f + terminalFraction) * brakeDuration);
            diveImpactSpeed = divePeakSpeed * terminalFraction;
        }

        public void EnsureLaunchSourceLatched()
        {
            if (flightPathVersion < 2 || launchSourceLatched || Landed || SDService.Tick < flightStartTick || !Spawned) return;
            CallRecord call = SDService.Registry?.GetCall(callId);
            // Sample the real underside once when launch actually occurs. A
            // saved waiting pod must not use a socket two seconds out of date.
            if (call?.map == Map) launchSource = Effects.CallSkySource(call, Map);
            launchSourceLatched = true;
            ConfigureBallisticPath();
            if (!launchCueIssued)
            {
                launchCueIssued = true;
                launchCueTick = SDService.Tick;
                SentrySupport.Cue("SD_SentryPodLaunch", Map, launchSource);
            }
        }

        void ConfigureBallisticPath()
        {
            int duration = Mathf.Max(8, impactTick - flightStartTick);
            float scale = duration / (float)SentrySupport.VisibleDescentTicks;
            int verticalTicks = Mathf.Clamp(Mathf.RoundToInt(SentrySupport.VerticalDescentTicks * scale), 3, duration - 3);
            int brakeTicks = Mathf.Clamp(Mathf.RoundToInt(SentrySupport.BrakingTicks * scale), 1, verticalTicks - 1);
            ejectionEndTick = flightStartTick + Mathf.Clamp(Mathf.RoundToInt(SentrySupport.EjectionTicks * scale), 1, duration - verticalTicks - 1);
            transferEndTick = impactTick - verticalTicks;
            brakingStartTick = impactTick - brakeTicks;
            int lateralTicks = Mathf.Clamp(Mathf.RoundToInt(SentrySupport.LateralAlignmentTicks * scale), 1, transferEndTick - flightStartTick - 1);
            horizontalBrakingStartTick = transferEndTick - lateralTicks;

            Vector3 destination = SentrySupport.Center(anchor);
            float distance = (destination - launchSource).Yto0().magnitude;
            ballisticLaunchHeight = Mathf.Clamp(20f + distance * .8f, 40f, 80f);
            ballisticApexHeight = ballisticLaunchHeight; // Maximum occurs at launch; there is no rising leg.
            groundLaunchOrigin = launchSource - Vector3.forward * ballisticLaunchHeight;
            // The projected socket already includes launch altitude. Infer the
            // point beneath it, rather than adding an upward hump at launch.
            // Solve h(impact)=0 with h(launch)=H0 and a negative upward-axis
            // launch velocity. Gravity increases downward speed until the brief
            // retroburn; impact retains40% of the preburn downward speed.
            float fallingTicks = brakingStartTick - flightStartTick;
            float burnTicks = impactTick - brakingStartTick;
            const float terminalFraction = .4f;
            float burnAverage = (1f + terminalFraction) * .5f;
            float speedDistanceFactor = fallingTicks + burnAverage * burnTicks;
            float gravityDistanceFactor = .5f * fallingTicks * fallingTicks + burnAverage * fallingTicks * burnTicks;
            float initialDownwardSpeed = .75f * ballisticLaunchHeight / speedDistanceFactor;
            ballisticInitialVerticalSpeed = -initialDownwardSpeed;
            ballisticGravity = (ballisticLaunchHeight - initialDownwardSpeed * speedDistanceFactor) / gravityDistanceFactor;
            diveInitialSpeed = Mathf.Max(0, ballisticGravity * (transferEndTick - flightStartTick) - ballisticInitialVerticalSpeed);
            divePeakSpeed = ballisticGravity * fallingTicks - ballisticInitialVerticalSpeed;
            diveImpactSpeed = divePeakSpeed * terminalFraction;
            ejectionPoint = PositionAtTick(ejectionEndTick);
            overheadPoint = PositionAtTick(transferEndTick);
            transferControl1 = transferControl2 = Vector3.zero; // No cubic control points in version2.
        }

        public Vector3 GroundPositionAtTick(int tick)
        {
            Vector3 destination = SentrySupport.Center(anchor);
            if (tick >= transferEndTick) return destination;
            if (tick <= flightStartTick) return groundLaunchOrigin;
            float accelerationTicks = Mathf.Max(1, ejectionEndTick - flightStartTick);
            float cruiseTicks = Mathf.Max(0, horizontalBrakingStartTick - ejectionEndTick);
            float alignmentTicks = Mathf.Max(1, transferEndTick - horizontalBrakingStartTick);
            float normalizedSpeed = 1f / Mathf.Max(1, .5f * accelerationTicks + cruiseTicks + alignmentTicks * .5f);
            float age = tick - flightStartTick, distance;
            if (tick < ejectionEndTick) distance = normalizedSpeed * .5f * age * age / accelerationTicks;
            else if (tick < horizontalBrakingStartTick) distance = normalizedSpeed * (.5f * accelerationTicks + age - accelerationTicks);
            else
            {
                float alignmentAge = tick - horizontalBrakingStartTick;
                distance = normalizedSpeed * (.5f * accelerationTicks + cruiseTicks + alignmentAge - .5f * alignmentAge * alignmentAge / alignmentTicks);
            }
            return Vector3.LerpUnclamped(groundLaunchOrigin, destination, Mathf.Clamp01(distance));
        }

        Vector3 GroundVelocityAtTick(int tick)
        {
            if (tick < flightStartTick || tick >= transferEndTick) return Vector3.zero;
            float accelerationTicks = Mathf.Max(1, ejectionEndTick - flightStartTick);
            float cruiseTicks = Mathf.Max(0, horizontalBrakingStartTick - ejectionEndTick);
            float alignmentTicks = Mathf.Max(1, transferEndTick - horizontalBrakingStartTick);
            float speed = 1f / Mathf.Max(1, .5f * accelerationTicks + cruiseTicks + alignmentTicks * .5f);
            if (tick < ejectionEndTick) speed *= (tick - flightStartTick) / accelerationTicks;
            if (tick >= horizontalBrakingStartTick) speed *= 1f - (tick - horizontalBrakingStartTick) / alignmentTicks;
            return (SentrySupport.Center(anchor) - groundLaunchOrigin).Yto0() * speed;
        }

        public float HeightAtTick(int tick)
        {
            if (flightPathVersion < 2 || tick >= impactTick) return 0;
            if (tick <= flightStartTick) return ballisticLaunchHeight;
            if (tick < brakingStartTick)
            {
                float age = tick - flightStartTick;
                return Mathf.Max(0, ballisticLaunchHeight + ballisticInitialVerticalSpeed * age - .5f * ballisticGravity * age * age);
            }
            float fallingTicks = brakingStartTick - flightStartTick;
            float height = ballisticLaunchHeight + ballisticInitialVerticalSpeed * fallingTicks - .5f * ballisticGravity * fallingTicks * fallingTicks;
            float burnAge = tick - brakingStartTick, burnTicks = Mathf.Max(1, impactTick - brakingStartTick);
            return Mathf.Max(0, height - divePeakSpeed * burnAge + .5f * (divePeakSpeed - diveImpactSpeed) / burnTicks * burnAge * burnAge);
        }

        public float HeightVelocityAtTick(int tick)
        {
            if (flightPathVersion < 2 || tick < flightStartTick || tick > impactTick) return 0;
            if (tick < brakingStartTick) return ballisticInitialVerticalSpeed - ballisticGravity * (tick - flightStartTick);
            float age = tick - brakingStartTick, burnTicks = Mathf.Max(1, impactTick - brakingStartTick);
            return -Mathf.Lerp(divePeakSpeed, diveImpactSpeed, Mathf.Clamp01(age / burnTicks));
        }

        public Vector3 PositionAtTick(int tick)
        {
            Vector3 destination = SentrySupport.Center(anchor);
            if (tick >= impactTick) return destination;
            if (tick <= flightStartTick) return launchSource;
            if (flightPathVersion >= 2) return GroundPositionAtTick(tick) + Vector3.forward * HeightAtTick(tick);
            if (flightPathVersion > 0)
            {
                if (tick < ejectionEndTick)
                    return Vector3.LerpUnclamped(launchSource, ejectionPoint, Mathf.InverseLerp(flightStartTick, ejectionEndTick, tick));
                if (tick < transferEndTick)
                {
                    float t = Mathf.InverseLerp(ejectionEndTick, transferEndTick, tick), u = 1f - t;
                    return u * u * u * ejectionPoint + 3f * u * u * t * transferControl1
                        + 3f * u * t * t * transferControl2 + t * t * t * overheadPoint;
                }
                float diveDuration = Mathf.Max(1, brakingStartTick - transferEndTick);
                float acceleration = (divePeakSpeed - diveInitialSpeed) / diveDuration;
                float travelled;
                if (tick < brakingStartTick)
                {
                    float age = tick - transferEndTick;
                    travelled = diveInitialSpeed * age + .5f * acceleration * age * age;
                }
                else
                {
                    float age = tick - brakingStartTick, brakingDuration = Mathf.Max(1, impactTick - brakingStartTick);
                    travelled = .5f * (diveInitialSpeed + divePeakSpeed) * diveDuration
                        + divePeakSpeed * age + .5f * (diveImpactSpeed - divePeakSpeed) / brakingDuration * age * age;
                }
                // Once over the beacon, horizontal ground position is fixed.
                // Northward sprite offset is visual height in RimWorld's flat
                // map projection; it collapses fast during the final dive.
                return overheadPoint + Vector3.back * travelled;
            }
            // Already airborne0.2.0 saves retain their original trajectory and
            // due tick rather than acquiring a different curve after load.
            float legacyAge = Mathf.Max(0, tick - flightStartTick);
            float legacyDuration = Mathf.Max(1, impactTick - flightStartTick);
            float legacyBrake = Mathf.Min(30, legacyDuration * .4f), cruise = legacyDuration - legacyBrake;
            float speed = 1f / (cruise + legacyBrake * .75f);
            float distance = legacyAge <= cruise ? speed * legacyAge : speed * (cruise + legacyAge - cruise
                - .5f * (legacyAge - cruise) * (legacyAge - cruise) / (2f * legacyBrake));
            return Vector3.Lerp(launchSource, destination, Mathf.Clamp01(distance));
        }
        public override Vector3 DrawPos => CurrentPosition.WithY(AltitudeLayer.MoteOverhead.AltitudeFor());
        public override bool BlocksPawn(Pawn p) => false;
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Values.Look(ref callId, "sdDeliveryCall");
            Scribe_Values.Look(ref contractId, "sdDeliveryContract"); Scribe_Values.Look(ref impactTick, "sdDeliveryImpact", -1);
            Scribe_Values.Look(ref kind, "sdDeliveryKind"); Scribe_References.Look(ref owner, "sdDeliveryOwner");
            Scribe_References.Look(ref sentry, "sdDeliverySentry"); Scribe_Values.Look(ref anchor, "sdDeliveryAnchor"); Scribe_Values.Look(ref impactCommitted, "sdDeliveryCommitted");
            Scribe_Values.Look(ref incomingAnnounced, "sdDeliveryIncoming");
            Scribe_Values.Look(ref queueStartTick, "sdDeliveryQueueStart", -1);
            Scribe_Values.Look(ref flightStartTick, "sdDeliveryFlightStart", -1);
            Scribe_Values.Look(ref launchSource, "sdDeliverySource");
            Scribe_Values.Look(ref flightPathVersion, "sdDeliveryPathVersion");
            Scribe_Values.Look(ref ejectionEndTick, "sdDeliveryEjectionEnd", -1);
            Scribe_Values.Look(ref transferEndTick, "sdDeliveryTransferEnd", -1);
            Scribe_Values.Look(ref brakingStartTick, "sdDeliveryBrakingStart", -1);
            Scribe_Values.Look(ref horizontalBrakingStartTick, "sdDeliveryHorizontalBrakingStart", -1);
            Scribe_Values.Look(ref ejectionPoint, "sdDeliveryEjectionPoint");
            Scribe_Values.Look(ref transferControl1, "sdDeliveryTransferControl1");
            Scribe_Values.Look(ref transferControl2, "sdDeliveryTransferControl2");
            Scribe_Values.Look(ref overheadPoint, "sdDeliveryOverheadPoint");
            Scribe_Values.Look(ref diveInitialSpeed, "sdDeliveryDiveInitial");
            Scribe_Values.Look(ref divePeakSpeed, "sdDeliveryDivePeak");
            Scribe_Values.Look(ref diveImpactSpeed, "sdDeliveryDiveImpact");
            Scribe_Values.Look(ref ballisticGravity, "sdDeliveryBallisticGravity");
            Scribe_Values.Look(ref ballisticInitialVerticalSpeed, "sdDeliveryBallisticVerticalSpeed");
            Scribe_Values.Look(ref ballisticApexHeight, "sdDeliveryBallisticApexHeight");
            Scribe_Values.Look(ref ballisticLaunchHeight, "sdDeliveryBallisticLaunchHeight");
            Scribe_Values.Look(ref groundLaunchOrigin, "sdDeliveryGroundLaunchOrigin");
            Scribe_Values.Look(ref launchSourceLatched, "sdDeliveryLaunchSourceLatched");
            Scribe_Values.Look(ref launchCueIssued, "sdDeliveryLaunchCueIssued");
            Scribe_Values.Look(ref launchCueTick, "sdDeliveryLaunchCueTick", -1);
            Scribe_Values.Look(ref impactShakeIssued, "sdDeliveryImpactShake");
            Scribe_Values.Look(ref impactSucceeded, "sdDeliverySucceeded");
            Scribe_Values.Look(ref lidEjected, "sdDeliveryLidEjected");
            Scribe_Values.Look(ref lidEjectTick, "sdDeliveryLidTick", -1);
            Scribe_Values.Look(ref shellFadeStartTick, "sdDeliveryFadeTick", -1);
            Scribe_Values.Look(ref shellEndTick, "sdDeliveryEndTick", -1);
            Scribe_Values.Look(ref failureReason, "sdDeliveryFailure");
            Scribe_Deep.Look(ref equipmentManifest, "sdDeliveryEquipmentManifest");
            Scribe_Values.Look(ref equipmentCargoPrepared, "sdDeliveryEquipmentPrepared");
            Scribe_Values.Look(ref equipmentCargoReleased, "sdDeliveryEquipmentReleased");
            Scribe_Values.Look(ref equipmentCargoUnavailable, "sdDeliveryEquipmentUnavailable");
            Scribe_Values.Look(ref equipmentPreparedCount, "sdDeliveryEquipmentPreparedCount");
            Scribe_Collections.Look(ref equipmentDetachedIds, "sdDeliveryEquipmentDetachedIds", LookMode.Value);
            Scribe_Values.Look(ref equipmentRetractTick, "sdDeliveryEquipmentRetractTick", -1);
            Scribe_Values.Look(ref flagStandId, "sdDeliveryFlagStandId", -1);
            Scribe_Values.Look(ref equipmentExtendCueIssued, "sdDeliveryEquipmentExtendCue");
            Scribe_Values.Look(ref equipmentRetractCueIssued, "sdDeliveryEquipmentRetractCue");
            bool missingSource = equipmentManifest != null && !equipmentCargoReleased
                && EquipmentCatalogue.MissingDefinitions(equipmentManifest);
            EquipmentCargoPersistence.Look(ref equipmentCargo, ref quarantinedEquipmentXml, "sdDeliveryEquipmentCargo",
                "sdDeliveryRawEquipmentXml", this, missingSource, ref equipmentCargoUnavailable);
            // Raw quarantined children have deliberately not been registered as
            // live Things. Do not leave an unresolved cross-reference to them.
            if (string.IsNullOrEmpty(quarantinedEquipmentXml))
            {
                Scribe_References.Look(ref equipmentPayload, "sdDeliveryEquipmentPayload");
                Scribe_Collections.Look(ref equipmentPayloads, "sdDeliveryEquipmentPayloads", LookMode.Reference);
            }
            Scribe_Collections.Look(ref crushedIds, "sdDeliveryCrushed", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                crushedIds = crushedIds ?? new List<int>();
                equipmentCargo = equipmentCargo ?? new ThingOwner<Thing>(this);
                equipmentPayloads = equipmentPayloads ?? new List<Thing>();
                equipmentDetachedIds = equipmentDetachedIds ?? new List<int>();
                if (equipmentPayload != null) RememberEquipmentPayload(equipmentPayload);
                foreach (Thing payload in equipmentCargo) RememberEquipmentPayload(payload);
                if (equipmentPayload == null && equipmentCargo.Count > 0) equipmentPayload = equipmentCargo[0];
                if (equipmentPreparedCount == 0 && equipmentCargoPrepared)
                    equipmentPreparedCount = EquipmentPayloads.Count();
                if (IsEquipmentPod && equipmentCargoPrepared && !equipmentCargoReleased && equipmentCargo.Count == 0)
                {
                    // Missing optional definitions can prevent a saved Thing
                    // from deserializing. Preserve its paid manifest and stop;
                    // an empty owner is not evidence of a successful release.
                    if (EquipmentPayloadOutsidePod) equipmentCargoReleased = true;
                    else
                    {
                        equipmentCargoUnavailable = true;
                        failureReason = "Saved equipment cargo is unavailable. Its paid manifest has been preserved; no replacement was generated.";
                    }
                }
                if (!launchCueIssued && (flightPathVersion < 2 || launchSourceLatched || Landed))
                    launchCueIssued = true; // The launch predates this cue; do not emit it late.
            }
        }
        protected override void Tick()
        {
            EnsureLaunchSourceLatched();
            if (!impactCommitted && launchSourceLatched)
                HellpodFlightAudio.Maintain(this, flightStartTick, impactTick);
            if (!incomingAnnounced && SDService.Tick >= impactTick - 45)
            { incomingAnnounced = true; SentrySupport.Cue("SD_SentryDropIncoming", Map, SentrySupport.Center(anchor)); }
            if (!impactCommitted && SDService.Tick >= impactTick) ImpactNow();
            if (!impactCommitted) return;
            if (impactSucceeded && !lidEjected && SDService.Tick >= lidEjectTick) EjectLid();
            if (IsEquipmentPod)
            {
                // Pickup detaches only that original slot, so another payload
                // can keep its rack raised. Returning an item later does not
                // recapture it as decoration in the still-occupied rack.
                ObserveEquipmentRemoval();
                // A paid manifest for which generation never succeeded may be
                // retried after its definitions return. This is distinct from
                // an already-created saved object: that object must come back
                // from its exact quarantined XML and is never regenerated.
                if (!equipmentCargoPrepared && !equipmentCargoUnavailable && equipmentManifest != null && this.IsHashIntervalTick(60)
                    && EquipmentCatalogue.ValidateManifest(equipmentManifest, out _)) EquipmentSupport.PrepareCargo(this);
                // The original item transfers to the ground or planted holder at full extension.
                if (impactSucceeded && lidEjected && SDService.Tick >= EquipmentSetupTick && !equipmentCargoReleased)
                    EquipmentSupport.ReleaseCargo(this);
                // Never fade a shell which still owns paid objects or an
                // unresolved paid manifest. Restoring definitions does not
                // silently regenerate a weapon or reset a saved magazine.
                bool waitingCargo = equipmentCargoUnavailable || equipmentCargo.Count > 0 || (!equipmentCargoPrepared && equipmentManifest != null);
                if (!waitingCargo && equipmentCargoReleased && !EquipmentPayloadInRack && equipmentRetractTick < 0)
                {
                    equipmentRetractTick = SDService.Tick;
                    Map.mapDrawer.MapMeshDirty(anchor, MapMeshFlagDefOf.Things);
                    if (!equipmentRetractCueIssued)
                    { equipmentRetractCueIssued = true; SentrySupport.Cue(EquipmentCatalogue.IsResupply(kind) ? "SD_ResupplyRetract" : "SD_EquipmentRetract", Map, SentrySupport.Center(anchor)); }
                }
                if (!waitingCargo && (!impactSucceeded || equipmentRetractTick >= 0) && shellFadeStartTick < 0)
                {
                    shellFadeStartTick = (equipmentRetractTick >= 0 ? equipmentRetractTick + 60 : SDService.Tick) + SentrySupport.ShellHoldTicks;
                    shellEndTick = shellFadeStartTick + SentrySupport.ShellFadeTicks;
                }
                if (equipmentCargoUnavailable) EquipmentSupport.FailCall(callId, "saved_payload_unavailable_restore_source_mod_and_reload");
                if (!waitingCargo && shellEndTick >= 0 && SDService.Tick >= shellEndTick) Destroy(DestroyMode.Vanish);
                return;
            }
            if (impactSucceeded && SentrySupport.IsMine(kind))
            {
                if (shellFadeStartTick < 0 && SentrySupport.DispenserAt(Map, anchor, callId) != null) return;
            }
            else if (impactSucceeded && kind == StratagemKind.ShieldRelay)
            {
                if (shellFadeStartTick < 0 && SentrySupport.RelayAt(Map, anchor, callId) != null) return;
            }
            else if (impactSucceeded && sentry == null)
                sentry = SentrySupport.FindSentry(Map, callId);
            if ((!impactSucceeded || sentry == null || sentry.Destroyed || !sentry.Spawned) && shellFadeStartTick < 0)
            {
                shellFadeStartTick = SDService.Tick + SentrySupport.ShellHoldTicks;
                shellEndTick = shellFadeStartTick + SentrySupport.ShellFadeTicks;
            }
            if (shellEndTick >= 0 && SDService.Tick >= shellEndTick) Destroy(DestroyMode.Vanish);
        }
        void EjectLid()
        {
            // The saved boolean and actual map lookup jointly prevent duplicates
            // after loading. This object is visual and never deals damage.
            lidEjected = true;
            if (SentrySupport.LidFor(Map, callId) != null) return;
            Thing_SDHellpodLid lid = (Thing_SDHellpodLid)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_HellpodLid"));
            lid.Initialize(this); GenSpawn.Spawn(lid, anchor, Map);
            SentrySupport.Cue("SD_SentryLidEject", Map, SentrySupport.Center(anchor));
            if (IsEquipmentPod && !equipmentExtendCueIssued)
            { equipmentExtendCueIssued = true; SentrySupport.Cue(EquipmentCatalogue.IsResupply(kind) ? "SD_ResupplyExtend" : "SD_EquipmentExtend", Map, SentrySupport.Center(anchor)); }
            if (!IsEquipmentPod)
                SentrySupport.Cue(kind == StratagemKind.SentryGatling ? "SD_SentryGatlingDeploy" : "SD_SentryDeploy",
                    Map, SentrySupport.Center(anchor));
        }
        void FailImpact(string reason)
        {
            failureReason = reason;
            if (IsEquipmentPod) EquipmentSupport.FailCall(callId, reason); else SentrySupport.FailCall(callId, reason);
            // Failed equipment landings keep actual cargo in their saved owner.
            if (IsEquipmentPod && (equipmentCargo.Count > 0 || equipmentManifest != null)) return;
            shellFadeStartTick = SDService.Tick + SentrySupport.ShellHoldTicks;
            shellEndTick = shellFadeStartTick + SentrySupport.ShellFadeTicks;
        }
        public void ImpactNow()
        {
            if (!Spawned || Destroyed) return;
            if (impactCommitted)
            {
                // A save after commit must not repeat damage or create another
                // turret. The shell is still a saved visual entity.
                return;
            }
            impactCommitted = true;
            Map map = Map;
            CallRecord call = SDService.Registry?.GetCall(callId);
            if (call == null || !SentrySupport.ValidateLanding(map, anchor, out string invalid))
            { FailImpact("landing_site_changed"); return; }
            if (!IsEquipmentPod && !SentrySupport.IsDefensePod(kind)) { FailImpact("native_sentry_combat_not_implemented"); return; }
            try
            {
                CellRect footprint = SentrySupport.Footprint(anchor);
                OneTrueFlagSupport.ImpactContext flagImpact = OneTrueFlagSupport.CaptureImpact(call, map);
                Thing[] occupants = footprint.SelectMany(c => c.GetThingList(map)).Where(t => t != this && !t.Destroyed
                    && (t is Pawn || t.def.useHitPoints) && !(t is Projectile)).Distinct().OrderBy(t => t.thingIDNumber).ToArray();
                SentrySupport.DeliveryImpacts++;
                SentryPresentation.PodImpact(map, SentrySupport.Center(anchor));
                if (map == Find.CurrentMap && Find.CameraDriver != null && Find.CameraDriver.CurrentViewRect.Contains(anchor))
                {
                    Find.CameraDriver.shaker.DoShake(.12f);
                    impactShakeIssued = true;
                }
                foreach (Thing occupant in occupants)
                {
                    if (crushedIds.Contains(occupant.thingIDNumber) || occupant.Destroyed) continue;
                    crushedIds.Add(occupant.thingIDNumber); SentrySupport.CrushedThings++;
                    if (OneTrueFlagSupport.TryCrushFlag(occupant, this, call, map, flagImpact) || occupant.Destroyed) continue;
                    SentrySupport.ApplyPodCrush(this, map, occupant);
                }
                foreach (IntVec3 cell in footprint)
                    if (cell.GetRoof(map)?.isNatural == false) map.roofGrid.SetRoof(cell, null);

                if (IsEquipmentPod)
                {
                    // Do not rely on wipe mode to remove a surviving wall or
                    // pawn. Its real impact damage must have cleared the cell.
                    Thing survivor = footprint.SelectMany(c => c.GetThingList(map)).Distinct().FirstOrDefault(t => t != this
                        && !t.Destroyed && (t is Pawn || t.def.passability == Traversability.Impassable));
                    if (survivor != null) { FailImpact("surviving_" + survivor.def.defName); return; }
                    impactSucceeded = true;
                    return;
                }

                bool relay = kind == StratagemKind.ShieldRelay;
                bool mine = SentrySupport.IsMine(kind);
                ThingDef payloadDef = DefDatabase<ThingDef>.GetNamed(mine ? "SD_MineDispenser" : relay ? "SD_ShieldRelay" : SentrySupport.DefName(kind));
                // A surviving pawn is not a structural blocker. These one-cell
                // buildings are PassThroughOnly, and native spawning preserves
                // pawns on that cell, including downed survivors. Keep the real
                // once-only crush above; never delete or move a survivor merely
                // to deploy. Walls, turrets, frames and items must still have
                // been cleared by that damage before native spawn can wipe them.
                Thing blocker = footprint.SelectMany(c => c.GetThingList(map)).Distinct()
                    .FirstOrDefault(t => t != this && !t.Destroyed && !(t is Filth) && !(t is Pawn)
                        && GenSpawn.SpawningWipes(payloadDef, t.def, false));
                if (blocker != null)
                { FailImpact("surviving_" + blocker.def.defName); return; }

                if (mine)
                {
                    SentrySupport.SpawnDispenser(payloadDef, this, call);
                    impactSucceeded = true;
                    return;
                }
                if (relay)
                {
                    SentrySupport.SpawnRelay(payloadDef, this);
                    impactSucceeded = true;
                    return;
                }
                Building_SDSentry turret = (Building_SDSentry)ThingMaker.MakeThing(payloadDef);
                turret.InitializeDelivery(call, impactTick); turret.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(turret, anchor, map, Rot4.North);
                sentry = turret; impactSucceeded = true;
            }
            catch (Exception error)
            {
                FailImpact("impact_transaction_failed");
                Log.Error("[SuperDestroyer] Sentry impact failed after its once-only commit: " + error);
            }
        }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            // The entity exists during the queue wait for persistence and
            // duplicate protection, but no body or jet is drawn before launch.
            if (FlightVisible) SentryPresentation.DrawHellpod(this);
        }
        public override string GetInspectString()
        {
            if (!IsEquipmentPod) return base.GetInspectString();
            int ready = EquipmentPayloadsInRack.Count();
            string payloadStatus = EquipmentCatalogue.IsResupply(kind)
                ? (kind == StratagemKind.Resupply ? "Resupply" : SDCommands.ShortLabel(kind)) + " case ready."
                : ready + (ready == 1 ? " support weapon ready." : " support weapons ready.");
            return (!string.IsNullOrEmpty(failureReason) ? "Delivery blocked: " + failureReason + "\n" : "")
                + (EquipmentPayloadInRack ? payloadStatus
                    : equipmentCargoReleased ? "Empty equipment receptacle." : "Equipment delivery in progress.");
        }
        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            Map oldMap = Map;
            base.DeSpawn(mode);
            // The realtime-only shell does not dirty the static item layer on
            // its own. A remaining paid pickup must become visible immediately.
            if (IsEquipmentPod && oldMap != null)
                oldMap.mapDrawer.MapMeshDirty(anchor, MapMeshFlagDefOf.Things);
        }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (IsEquipmentPod && (equipmentCargoUnavailable || !string.IsNullOrEmpty(quarantinedEquipmentXml)
                || (!equipmentCargoPrepared && equipmentManifest != null)))
            { Log.Warning("[SuperDestroyer] Equipment shell cleanup deferred: its original paid cargo is unavailable and preserved."); return; }
            if (IsEquipmentPod && equipmentCargo?.Count > 0)
            {
                // Cleanup is presentation-only. Move the actual owner contents
                // to the ground before destroying a shell; defer if impossible.
                if (!Spawned || !equipmentCargo.TryDropAll(anchor, Map, ThingPlaceMode.Near))
                { Log.Warning("[SuperDestroyer] Equipment shell cleanup deferred to preserve paid cargo."); return; }
            }
            base.Destroy(mode);
        }
    }
}
