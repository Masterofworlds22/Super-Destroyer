using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace SuperDestroyer
{
    // Keep names and values stable. New built-ins must stay under 1000 and skip
    // 45 (legacy Patriot). See STRATAGEM_API.md before allocating a kind.
    public enum StratagemKind { Activate, Precision, Gatling, Laser, Strafe, SentryGatling, SentryAutocannon, SentryRocket, SupportMG43 = 8, Resupply = 9, Pelican = 10, Barrage380 = 11,
        SupportGR8 = 12, SupportEAT17 = 13, SupportAC8 = 14, SupportAPW1 = 15, SupportLAS98 = 16, SupportGL21 = 17, SupportMG206 = 18, SupportFLAM40 = 19, SupportARC3 = 20,
        ResupplyMG43 = 21, ResupplyGR8 = 22, ResupplyAC8 = 23, ResupplyAPW1 = 24, ResupplyLAS98 = 25, ResupplyGL21 = 26, ResupplyMG206 = 27, ResupplyFLAM40 = 28, Airstrike = 29, Bomb500 = 30,
        Barrage120 = 31, BarrageWalking = 32, SupportLAS99 = 33, SupportM105 = 34, ResupplyM105 = 35, SupportCQC1 = 36, SupportMLS4X = 37, AbsoluteDemocracy = 38, SentryMachineGun = 39, Railcannon = 40, OrbitalSmoke = 41, EagleSmoke = 42, RocketPods = 43, Airburst = 44, ClusterBomb = 46, ShieldRelay = 47, OrbitalEMS = 48, OrbitalGas = 49, EagleGas = 50, EagleNapalm = 51, OrbitalNapalm = 52, SentryMortar = 53, SentryMortarEMS = 54, SentryMortarGas = 55, SentryFlame = 56, SentryLaser = 57, SentryTesla = 58, MineAP = 59, MineAT = 60, MineFire = 61, MineGas = 62 }
    public enum ContractState { Queued, Preparing, Incoming, Operational, Withdrawing, Terminated, Directing }
    public enum CallPhase { Flight, Beacon, Effect, Complete, Cancelled }

    public sealed class StratagemDef : Def
    {
        public StratagemKind kind;
        public string code;
        public string iconPath;
        public int inclusionCost;
        public string category;
        public string role;
        public string catalogueDetails;
        public int cooldownTicks;
        public int callInTicks = 180;
        public int effectTicks = 1;
        public float footprintRadius;
        public bool authoredCode;
        public static StratagemDef For(StratagemKind kind) => StratagemRegistryV1.TryGet(kind, out var def) ? def
            : throw new InvalidOperationException($"No unique Super Destroyer definition for stratagem {(int)kind} ({kind}).");
        public string DisplayCode => string.Join(" ", (code ?? "").Select(c => c == 'U' ? "↑" : c == 'D' ? "↓" : c == 'L' ? "←" : "→").ToArray());
        public int InputCount => (code ?? "").Length;
    }

    public sealed class ContractRecord : IExposable
    {
        public int id;
        public Pawn owner;
#if SD_VANILLA
        public List<StratagemKind> loadout = new List<StratagemKind> { StratagemKind.Precision };
#else
        public List<StratagemKind> loadout = new List<StratagemKind> { StratagemKind.Precision, StratagemKind.Gatling, StratagemKind.Laser, StratagemKind.Strafe };
#endif
        public ContractState state;
        public int paidValue = 4250;
        public Map map;
        public IntVec3 stationAnchor = IntVec3.Invalid;
        public int tile = -1;
        public int orbitSlot = -1;
        public bool reservation;
        public Pawn reservationBy;
        public Pawn ReservationOwner => reservationBy ?? owner;
        public StratagemKind preparedKind;
        public int reservationTick;
        public int operationalTick = -1;
        public int expiryTick = -1;
        public int arrivalTick = -1;
        public int departureTick = -1;
        public int precisionReady, gatlingReady, laserReady;
        public Dictionary<StratagemKind, int> sentryReadyTicks = new Dictionary<StratagemKind, int>();
        List<StratagemKind> sentryReadyKeys;
        List<int> sentryReadyValues;
        // A saved number cannot authorize a different provider after a mod change.
        internal Dictionary<int, string> externalOwners;
        List<int> externalKeys;
        List<string> externalValues;
        public int laserCharges = 3, eagleStock = 5;
        public int eagleReturnTick = -1, eagleRearmTick = -1;
        public bool eagleRearmRequested;
        public EagleServiceState eagle;
        public EquipmentManifest equipment;
        public bool weaponCallSpent, resupplyCallSpent;
        public List<EquipmentManifest> equipmentManifests = new List<EquipmentManifest>();
        public EquipmentManifest equipmentResupply;
        public List<StratagemKind> weaponCallsSpent = new List<StratagemKind>();
        public bool perWeaponResupply;
        public List<StratagemKind> resupplyCallsSpent = new List<StratagemKind>();
        public bool arrivalAnnounced, warningAnnounced, departureAnnounced;
        public string result;
        public string shipName;
        // A fleet order borrows the ship, never its owner's loadout or ammunition.
        public int fleetOrderId;
        public bool reinforcement;
        public string deferredDeparture;
        public bool Legendary => loadout?.Count == 1 && loadout[0] == StratagemKind.AbsoluteDemocracy;
        public string ShipLabel => "SES " + ShipNames.EnsureName(this);
        public bool HoldsCapacity => state == ContractState.Preparing || state == ContractState.Incoming || state == ContractState.Operational;
        public int ReadyTick(StratagemKind kind)
        {
            if (kind == StratagemKind.Precision) return precisionReady;
            if (kind == StratagemKind.Gatling) return gatlingReady;
            if (kind == StratagemKind.Laser) return laserReady;
            return sentryReadyTicks != null && sentryReadyTicks.TryGetValue(kind, out int ready) ? ready : 0;
        }
        public void ExposeData()
        {
            if (Scribe.mode == LoadSaveMode.Saving) EagleService.Ensure(this);
            Scribe_Values.Look(ref id, "id"); Scribe_References.Look(ref owner, "owner");
            Scribe_Collections.Look(ref loadout, "loadout", LookMode.Value);
            Scribe_Values.Look(ref state, "state"); Scribe_Values.Look(ref paidValue, "paidValue", 4250);
            Scribe_References.Look(ref map, "map"); Scribe_Values.Look(ref stationAnchor, "stationAnchor", IntVec3.Invalid); Scribe_Values.Look(ref tile, "tile", -1);
            Scribe_Values.Look(ref orbitSlot, "orbitSlot", -1);
            Scribe_Values.Look(ref reservation, "reservation"); Scribe_Values.Look(ref preparedKind, "preparedKind"); Scribe_Values.Look(ref reservationTick, "reservationTick");
            Scribe_References.Look(ref reservationBy, "reservationBy");
            Scribe_Values.Look(ref operationalTick, "operationalTick", -1); Scribe_Values.Look(ref expiryTick, "expiryTick", -1);
            Scribe_Values.Look(ref arrivalTick, "arrivalTick", -1); Scribe_Values.Look(ref departureTick, "departureTick", -1);
            Scribe_Values.Look(ref precisionReady, "precisionReady"); Scribe_Values.Look(ref gatlingReady, "gatlingReady"); Scribe_Values.Look(ref laserReady, "laserReady");
            Scribe_Collections.Look(ref sentryReadyTicks, "sentryReadyTicks", LookMode.Value, LookMode.Value, ref sentryReadyKeys, ref sentryReadyValues);
            if (Scribe.mode != LoadSaveMode.Saving || externalOwners != null)
                Scribe_Collections.Look(ref externalOwners, "sdExternalOwnersV1", LookMode.Value, LookMode.Value, ref externalKeys, ref externalValues);
            Scribe_Values.Look(ref laserCharges, "laserCharges", 3); Scribe_Values.Look(ref eagleStock, "eagleStock", 5);
            Scribe_Values.Look(ref eagleReturnTick, "eagleReturnTick", -1); Scribe_Values.Look(ref eagleRearmTick, "eagleRearmTick", -1);
            Scribe_Values.Look(ref eagleRearmRequested, "eagleRearmRequested");
            Scribe_Deep.Look(ref eagle, "eagleService");
            Scribe_Deep.Look(ref equipment, "equipment");
            Scribe_Values.Look(ref weaponCallSpent, "weaponCallSpent"); Scribe_Values.Look(ref resupplyCallSpent, "resupplyCallSpent");
            Scribe_Collections.Look(ref equipmentManifests, "equipmentManifests", LookMode.Deep);
            Scribe_Deep.Look(ref equipmentResupply, "equipmentResupply");
            Scribe_Collections.Look(ref weaponCallsSpent, "weaponCallsSpent", LookMode.Value);
            Scribe_Values.Look(ref perWeaponResupply, "perWeaponResupply");
            Scribe_Collections.Look(ref resupplyCallsSpent, "resupplyCallsSpent", LookMode.Value);
            Scribe_Values.Look(ref arrivalAnnounced, "arrivalAnnounced"); Scribe_Values.Look(ref warningAnnounced, "warningAnnounced"); Scribe_Values.Look(ref departureAnnounced, "departureAnnounced");
            Scribe_Values.Look(ref result, "result"); Scribe_Values.Look(ref shipName, "shipName");
            Scribe_Values.Look(ref fleetOrderId, "fleetOrderId"); Scribe_Values.Look(ref reinforcement, "reinforcement");
            Scribe_Values.Look(ref deferredDeparture, "deferredDeparture");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                sentryReadyTicks = sentryReadyTicks ?? new Dictionary<StratagemKind, int>();
                loadout = loadout ?? new List<StratagemKind>(SDService.LegacyLoadout());
                equipmentManifests = equipmentManifests ?? new List<EquipmentManifest>();
                weaponCallsSpent = weaponCallsSpent ?? new List<StratagemKind>();
                resupplyCallsSpent = resupplyCallsSpent ?? new List<StratagemKind>();
                EagleService.Ensure(this);
            }
        }
    }

    public sealed class CallRecord : IExposable
    {
        public int id, contractId, fleetOrderId;
        // Absent in older orders, which must finish their original spiral.
        public float globeRadius;
        public Pawn owner;
        public Map map;
        public StratagemKind kind;
        public IntVec3 requested, beacon;
        public Vector3 heading, position, lastPosition;
        public CallPhase phase;
        public int committedTick, startTick = -1, endTick = -1, emissionCursor, seed, lastPulseTick = -1;
        public int landedTick = -1;
        // Cosmetic phase history records actual native contacts, never predicted arrivals.
        public int presentationFirstContactTick = -1, presentationLastContactTick = -1;
        public bool audioStarted;
        public bool firingAnnounced, incomingAnnounced, flybyAnnounced;
        public bool ftlCueAnnounced;
        public bool beaconLandAudioIssued;
        public bool eagleImpactAudioIssued;
        public bool flagRetaliation;
        public int orbitSlot = -1;
        public Thing target;
        public EquipmentManifest equipment;
        public string result;
        public OrbitalBarrageState barrage;
        public EagleAirstrikeState airstrike;
        public Eagle500State bomb500;
        public FlagDesecrationRecord flagDesecration;
        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id"); Scribe_Values.Look(ref contractId, "contractId"); Scribe_Values.Look(ref fleetOrderId, "fleetOrderId");
            Scribe_References.Look(ref owner, "owner"); Scribe_References.Look(ref map, "map");
            Scribe_Values.Look(ref kind, "kind"); Scribe_Values.Look(ref requested, "requested"); Scribe_Values.Look(ref beacon, "beacon");
            Scribe_Values.Look(ref heading, "heading"); Scribe_Values.Look(ref position, "position"); Scribe_Values.Look(ref lastPosition, "lastPosition");
            Scribe_Values.Look(ref phase, "phase"); Scribe_Values.Look(ref committedTick, "committedTick");
            Scribe_Values.Look(ref landedTick, "landedTick", -1);
            Scribe_Values.Look(ref presentationFirstContactTick, "presentationFirstContactTick", -1);
            Scribe_Values.Look(ref presentationLastContactTick, "presentationLastContactTick", -1);
            Scribe_Values.Look(ref startTick, "startTick", -1); Scribe_Values.Look(ref endTick, "endTick", -1);
            Scribe_Values.Look(ref emissionCursor, "emissionCursor"); Scribe_Values.Look(ref seed, "seed"); Scribe_Values.Look(ref lastPulseTick, "lastPulseTick", -1);
            Scribe_Values.Look(ref audioStarted, "audioStarted"); Scribe_References.Look(ref target, "target"); Scribe_Values.Look(ref result, "result");
            Scribe_Values.Look(ref firingAnnounced, "firingAnnounced"); Scribe_Values.Look(ref incomingAnnounced, "incomingAnnounced"); Scribe_Values.Look(ref orbitSlot, "orbitSlot", -1);
            Scribe_Values.Look(ref flybyAnnounced, "flybyAnnounced");
            Scribe_Values.Look(ref ftlCueAnnounced, "ftlCueAnnounced");
            Scribe_Values.Look(ref beaconLandAudioIssued, "beaconLandAudioIssued");
            Scribe_Values.Look(ref eagleImpactAudioIssued, "eagleImpactAudioIssued");
            Scribe_Values.Look(ref flagRetaliation, "flagRetaliation");
            Scribe_Values.Look(ref globeRadius, "globeRadius");
            Scribe_Deep.Look(ref equipment, "equipment");
            Scribe_Deep.Look(ref barrage, "orbitalBarrage");
            Scribe_Deep.Look(ref airstrike, "eagleAirstrike");
            Scribe_Deep.Look(ref bomb500, "eagle500");
            Scribe_Deep.Look(ref flagDesecration, "flagDesecration");
            if (Scribe.mode == LoadSaveMode.PostLoadInit && kind == StratagemKind.Precision
                && result == "flag_desecration_retaliation") flagRetaliation = true;
        }
    }

    public static class SDService
    {
        public const int ShipFee = 1000, FleetFee = 4 * ShipFee;
        // Keep base prices and saved equipment manifests independent of the current discount.
        // Round once per line so the picker, fee breakdown and final debit always agree.
        static long Scale(int cost) => ((long)cost * (SDMod.Settings?.PricePercent ?? 100) + 99) / 100;
        public static int SingleShipPrice => (int)Scale(ShipFee);
        public static int FleetPrice => (int)Scale(FleetFee);
        public static int HireFee(IEnumerable<StratagemKind> selection)
            => selection.Contains(StratagemKind.AbsoluteDemocracy) ? FleetPrice : SingleShipPrice;
#if SD_VANILLA
        public static readonly IReadOnlyList<StratagemKind> SupportedKinds = Array.AsReadOnly(new[] { StratagemKind.Precision, StratagemKind.Gatling, StratagemKind.Laser, StratagemKind.Railcannon, StratagemKind.OrbitalEMS, StratagemKind.OrbitalGas, StratagemKind.OrbitalSmoke, StratagemKind.Airburst, StratagemKind.Barrage380, StratagemKind.Barrage120, StratagemKind.OrbitalNapalm, StratagemKind.BarrageWalking, StratagemKind.Strafe, StratagemKind.Airstrike, StratagemKind.ClusterBomb, StratagemKind.Bomb500, StratagemKind.EagleNapalm, StratagemKind.EagleGas, StratagemKind.EagleSmoke, StratagemKind.RocketPods, StratagemKind.ShieldRelay, StratagemKind.SentryMachineGun, StratagemKind.SentryGatling, StratagemKind.SupportEAT17, StratagemKind.SentryAutocannon, StratagemKind.SupportMG43, StratagemKind.SupportGR8, StratagemKind.SupportAC8, StratagemKind.SupportAPW1, StratagemKind.SupportLAS98, StratagemKind.SupportGL21, StratagemKind.SupportMG206, StratagemKind.SupportFLAM40, StratagemKind.SupportARC3, StratagemKind.SupportLAS99, StratagemKind.SupportM105, StratagemKind.SupportCQC1, StratagemKind.SupportMLS4X, StratagemKind.SentryMortar, StratagemKind.SentryMortarEMS, StratagemKind.SentryMortarGas, StratagemKind.SentryFlame, StratagemKind.SentryLaser, StratagemKind.SentryTesla, StratagemKind.MineAP, StratagemKind.MineAT, StratagemKind.MineFire, StratagemKind.MineGas, StratagemKind.SentryRocket, StratagemKind.AbsoluteDemocracy });
#else
        public static readonly IReadOnlyList<StratagemKind> SupportedKinds = Array.AsReadOnly(new[] {
            StratagemKind.Precision, StratagemKind.Gatling, StratagemKind.Laser, StratagemKind.Railcannon, StratagemKind.OrbitalEMS, StratagemKind.OrbitalGas, StratagemKind.OrbitalSmoke, StratagemKind.Airburst, StratagemKind.Strafe, StratagemKind.Airstrike, StratagemKind.ClusterBomb, StratagemKind.Bomb500, StratagemKind.EagleNapalm, StratagemKind.EagleGas, StratagemKind.EagleSmoke, StratagemKind.RocketPods,
            StratagemKind.ShieldRelay, StratagemKind.SentryMachineGun, StratagemKind.SentryGatling, StratagemKind.SentryAutocannon, StratagemKind.SentryMortar, StratagemKind.SentryMortarEMS, StratagemKind.SentryMortarGas, StratagemKind.SentryFlame, StratagemKind.SentryLaser, StratagemKind.SentryTesla, StratagemKind.MineAP, StratagemKind.MineAT, StratagemKind.MineFire, StratagemKind.MineGas, StratagemKind.SentryRocket, StratagemKind.SupportMG43, StratagemKind.Barrage380,
            StratagemKind.SupportGR8, StratagemKind.SupportEAT17, StratagemKind.SupportAC8, StratagemKind.SupportAPW1, StratagemKind.SupportLAS98,
            StratagemKind.SupportGL21, StratagemKind.SupportMG206, StratagemKind.SupportFLAM40, StratagemKind.SupportARC3,
            // New development choices keep separate saved profiles and audio.
            StratagemKind.Barrage120, StratagemKind.OrbitalNapalm, StratagemKind.BarrageWalking, StratagemKind.SupportLAS99, StratagemKind.SupportM105, StratagemKind.SupportCQC1, StratagemKind.SupportMLS4X, StratagemKind.AbsoluteDemocracy });
#endif
        public static bool UsesStoredCooldown(StratagemKind kind) => StratagemRegistryV1.HasProvider(kind) || SentrySupport.IsDefensePod(kind) || OrbitalBarrages.IsBarrage(kind) || kind == StratagemKind.Railcannon || OrbitalFields.IsOrbital(kind) || kind == StratagemKind.OrbitalSmoke || kind == StratagemKind.Airburst || kind == StratagemKind.SupportCQC1;
        public static bool IsContractTable(Thing table) => table is Building_SDWarTable && table.def?.defName == "SD_GalacticWarTable" && table.TryGetComp<CompSDConsole>() != null;
        public static bool ContractTablePowered(Thing table) => IsContractTable(table) && !table.Destroyed && table.Spawned && table.Faction == Faction.OfPlayer && table.TryGetComp<CompPowerTrader>()?.PowerOn == true;
        // Keep one direct field read in each of these two methods, AvailableCore
        // and CommitRelease. Older catalogue transpilers extend that exact list.
        public static bool NewPurchaseAllowed(StratagemKind kind) => StratagemRegistryV1.Supports(SupportedKinds, kind) && (kind != StratagemKind.SupportLAS99 || QuasarSupport.PresentationAvailable);
        // Only resolvable optional support is offered for new purchases. Saved
        // manifests remain intact when an optional dependency is absent.
        public static IEnumerable<StratagemKind> CatalogueKinds => StratagemRegistryV1.Catalogue(SupportedKinds).Where(NewPurchaseAllowed).Where(kind => !EquipmentCatalogue.IsWeapon(kind) || EquipmentCatalogue.Available(kind, out _));
#if SD_VANILLA
        public static StratagemKind[] LegacyLoadout() => new[] { StratagemKind.Precision };
#else
        public static StratagemKind[] LegacyLoadout() => new[] { StratagemKind.Precision, StratagemKind.Gatling, StratagemKind.Laser, StratagemKind.Strafe };
#endif
        public static bool TryQuote(IEnumerable<StratagemKind> selection, out int quote, out string reason)
            => TryQuote(selection?.ToList(), null, out quote, out reason);

        internal static bool TryQuote(List<StratagemKind> chosen, List<EquipmentManifest> purchases,
            out int quote, out string reason)
        {
            quote = 0; reason = null;
            if (chosen == null || chosen.Count < 1 || chosen.Count > 4) reason = "Choose between one and four stratagems.";
            else if (chosen.Count > 1 && chosen.Contains(StratagemKind.AbsoluteDemocracy)) reason = FleetAssault.Exclusive;
            else if (chosen.Distinct().Count() != chosen.Count) reason = "Each stratagem may occupy only one slot.";
            else if (chosen.Any(kind => !NewPurchaseAllowed(kind))) reason = "The selected stratagem is not available.";
            if (reason != null) return false;
            long total = HireFee(chosen);
            foreach (StratagemKind kind in chosen)
            {
                StratagemRegistryV1.TryGet(kind, out StratagemDef def);
                if (!TryPrice(def, purchases, out int price, out reason)) return false;
                total += price;
            }
            if (total > int.MaxValue) { reason = "This loadout exceeds the silver limit."; return false; }
            quote = (int)total;
            return true;
        }

        internal static bool TryPrice(StratagemDef def, List<EquipmentManifest> purchases, out int price, out string reason)
        {
            price = 0;
            reason = "The selected stratagem does not have an available hire price.";
            if (def == null) return false;
            int cost = def.inclusionCost;
            if (EquipmentCatalogue.IsWeapon(def.kind))
            {
                if (purchases == null)
                {
                    if (!EquipmentCatalogue.TryInclusionCost(def.kind, out cost, out reason)) return false;
                }
                else
                {
                    // Re-resolve the exact bundle before taking payment, even when it is free.
                    if (!EquipmentCatalogue.TrySnapshot(def.kind, out EquipmentManifest paid, out reason)) return false;
                    purchases.Add(paid);
                    cost = paid.quotedInclusionCost;
                }
            }
            if (cost <= 0) { reason = "The selected stratagem does not have an available hire price."; return false; }
            long scaled = Scale(cost);
            if (scaled > int.MaxValue) { reason = "This stratagem exceeds the silver limit."; return false; }
            price = (int)scaled;
            reason = null;
            return true;
        }
        public static GameComponent_SD Registry => Current.Game?.GetComponent<GameComponent_SD>();
        internal static readonly string BuildLabel = ((System.Reflection.AssemblyInformationalVersionAttribute)
            Attribute.GetCustomAttribute(typeof(SDService).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute))).InformationalVersion;
        public static int Tick => Find.TickManager?.TicksGame ?? 0;
        public static bool Capable(Pawn p) => p != null && !p.Dead && !p.Downed && p.Spawned && p.Faction == Faction.OfPlayer && !p.InMentalState && p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) && !p.WorkTagIsDisabled(WorkTags.Violent);
        public static int EntryTicks(Pawn pawn, int length)
        {
            float skill = pawn?.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0;
            float[] rate = { .90f, .55f, .30f, .13f, .08f };
            int segment = Math.Min(3, Mathf.FloorToInt(skill / 5f));
            float seconds = Mathf.Lerp(rate[segment], rate[segment + 1], Mathf.Clamp01((skill - segment * 5f) / 5f));
            return Mathf.RoundToInt((.15f + length * seconds) * 60f);
        }
        public static string Seconds(int ticks) => Math.Max(0, ticks / 60f).ToString("0.0") + "s";
        public static void Reject(string text) => Messages.Message(text, MessageTypeDefOf.RejectInput, false);
    }

    public sealed class GameComponent_SD : GameComponent
    {
        public int schema = 1;
        public int nextContractId = 1, nextCallId = 1;
        public List<ContractRecord> contracts = new List<ContractRecord>();
        public List<CallRecord> calls = new List<CallRecord>();
        internal int nextPreparationId = 1;
        internal List<PawnStratagemQueue> preparationQueues = new List<PawnStratagemQueue>();
        public GameComponent_SD(Game game) { }
        public override void FinalizeInit()
        {
            base.FinalizeInit();
            SentrySupport.RefreshPodDefs();
        }
        public override void StartedNewGame() { ContractTableSessions.Reset(); SDContractSelection.Reset(); Effects.ResetAudio(); GalacticPlanetHologram.Reset(); }
        public override void LoadedGame() { ContractTableSessions.Reset(); SDContractSelection.Reset(); Effects.ResetAudio(); GalacticPlanetHologram.Reset(); EnsureOrbitSlots(); ShipNames.EnsureSavedNames(contracts); OneTrueFlagSupport.RestoreRetaliationMarkers(this); ExternalCalls.Restore(this); }
        public override void GameComponentUpdate() { ContractTableSessions.Tick(); SDLoadoutAudio.Update(); }
        public void EnsureOrbitSlots()
        {
            foreach (var group in contracts.Where(c => c.HoldsCapacity).GroupBy(c => c.tile))
            {
                HashSet<int> used = new HashSet<int>();
                foreach (ContractRecord c in group.OrderBy(c => c.id))
                {
                    if (c.orbitSlot < 0 || c.orbitSlot > 3 || used.Contains(c.orbitSlot))
                        c.orbitSlot = Enumerable.Range(0, 4).FirstOrDefault(n => !used.Contains(n));
                    used.Add(c.orbitSlot);
                }
            }
            // A fading previous hire can briefly share its vacated station with a new
            // activation. Never move an already withdrawing shadow to another edge on load.
            foreach (ContractRecord c in contracts.Where(c => c.state == ContractState.Withdrawing && (c.orbitSlot < 0 || c.orbitSlot > 3))) c.orbitSlot = (c.id - 1) & 3;
            foreach (CallRecord call in calls.Where(c => c.orbitSlot < 0))
                call.orbitSlot = GetContract(call.contractId)?.orbitSlot ?? ((call.contractId - 1) & 3);
        }
        public ContractRecord GetContract(int id) => contracts.FirstOrDefault(c => c.id == id);
        public CallRecord GetCall(int id) => calls.FirstOrDefault(c => c.id == id);
        // Keep enough recent outcomes for inspection without scanning an unbounded completed-call history forever.
        // Live work and its stable IDs are never removed, and monotonic IDs are never reused.
        public void PruneCallHistory()
        {
            List<CallRecord> finished = calls.Where(c => (c.phase == CallPhase.Complete || c.phase == CallPhase.Cancelled)
                && c.flagDesecration?.result != "pending"
                && (!EagleAirstrikes.IsAirstrike(c.kind) || !EagleAirstrikes.HasLivePayloadForContract(c.contractId))
                && (c.kind != StratagemKind.Bomb500 || !Eagle500Bombs.HasLivePayloadForContract(c.contractId))).OrderByDescending(c => c.id).ToList();
            if (finished.Count <= 128) return;
            HashSet<int> discard = new HashSet<int>(finished.Skip(128).Select(c => c.id));
            calls.RemoveAll(c => discard.Contains(c.id));
        }
        public override void ExposeData()
        {
            Scribe_Values.Look(ref schema, "schema", 1); Scribe_Values.Look(ref nextContractId, "nextContractId", 1); Scribe_Values.Look(ref nextCallId, "nextCallId", 1);
            Scribe_Collections.Look(ref contracts, "contracts", LookMode.Deep); Scribe_Collections.Look(ref calls, "calls", LookMode.Deep);
            Scribe_Values.Look(ref nextPreparationId, "nextPreparationId", 1);
            Scribe_Collections.Look(ref preparationQueues, "preparationQueues", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) { contracts = contracts ?? new List<ContractRecord>(); calls = calls ?? new List<CallRecord>(); preparationQueues = preparationQueues ?? new List<PawnStratagemQueue>(); }
        }
        public IEnumerable<ContractRecord> Queued(Pawn pawn) => contracts.Where(c => c.owner == pawn && c.state == ContractState.Queued);
        public bool CanQueueContract(Pawn pawn, out string reason)
        {
            // A paid contract owns this pawn's table access until its service
            // ends. Withdrawing/Terminated records remain saved but do not block.
            reason = contracts.Any(c => c.owner == pawn && (c.state == ContractState.Queued || c.state == ContractState.Preparing
                || c.state == ContractState.Incoming || c.state == ContractState.Operational || c.state == ContractState.Directing))
                ? "Already has a contract. Finish or cancel it before using the Galactic War table." : null;
            return reason == null;
        }
        public ContractRecord Active(Pawn pawn) => contracts.FirstOrDefault(c => c.owner == pawn && c.HoldsCapacity);
        public int Capacity(int tile) => contracts.Count(c => c.tile == tile && c.HoldsCapacity);
        // Legacy method name remains available to existing integrations; new
        // contract access requires our powered table rather than a comms console.
        public static bool ConsoleReady(Pawn pawn, Thing console) => SDService.Capable(pawn) && SDService.ContractTablePowered(console)
            && console.Map == pawn.Map && !console.IsForbidden(Faction.OfPlayer) && !console.IsForbidden(pawn)
            && SDService.Registry?.CanQueueContract(pawn, out _) == true;
        public static bool AtContractTable(Pawn pawn, Thing console) => ConsoleReady(pawn, console) && ContractTableSessions.AtOwnedStation(pawn, console);
        // Pawn-based IsForbidden deliberately ignores colony forbiddance while drafted. Contract
        // payment must still honor the actual player forbid flag in that state.
        public static List<Thing> AvailableSilver(Pawn pawn) => pawn.Map.listerThings.ThingsOfDef(ThingDefOf.Silver).Where(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer) && !t.IsForbidden(pawn) && pawn.CanReach(t, PathEndMode.Touch, Danger.Some)).OrderBy(t => t.thingIDNumber).ToList();
        public bool TryPurchase(Pawn pawn, Thing console, out ContractRecord contract, out string reason)
            => TryPurchase(pawn, console, SDService.LegacyLoadout(), out contract, out reason);
        public bool TryPurchase(Pawn pawn, Thing console, IEnumerable<StratagemKind> selected, out ContractRecord contract, out string reason)
            => TryPurchaseCore(pawn, console, selected, null, out contract, out reason);
        public bool TryPurchase(Pawn pawn, Thing console, IEnumerable<StratagemKind> selected, int expectedQuote, out ContractRecord contract, out string reason)
            => TryPurchaseCore(pawn, console, selected, expectedQuote, out contract, out reason);
        bool TryPurchaseCore(Pawn pawn, Thing console, IEnumerable<StratagemKind> selected, int? expectedQuote, out ContractRecord contract, out string reason)
        {
            contract = null;
            if (!CanQueueContract(pawn, out reason)) return false;
            if (!AtContractTable(pawn, console)) { reason = "Operator must be at a powered Galactic War table."; return false; }
            // Copy before validating or debiting: callers cannot mutate the purchased loadout.
            List<StratagemKind> snapshot = selected?.ToList();
            List<EquipmentManifest> equipmentSnapshots = new List<EquipmentManifest>();
            if (!SDService.TryQuote(snapshot, equipmentSnapshots, out int quote, out reason)) return false;
            if (expectedQuote.HasValue && expectedQuote.Value != quote)
            { reason = "The price changed to " + quote.ToString("N0") + " silver. Review and confirm the new total."; return false; }
            if (!AtContractTable(pawn, console)) { reason = "Operator must be at a powered Galactic War table."; return false; }
            IEnumerable<Thing> silver = quote == 0 ? Enumerable.Empty<Thing>() : AvailableSilver(pawn);
            if (silver.Sum(t => (long)t.stackCount) < quote) { reason = "Requires " + quote.ToString("N0") + " reachable, unforbidden silver."; return false; }
            if (!CanQueueContract(pawn, out reason)) return false;
            // On RimWorld's single simulation thread, validation and the completed debit form one transaction.
            int remaining = quote;
            List<Thing> debited = new List<Thing>();
            try
            {
                foreach (Thing stack in silver)
                {
                    int take = Math.Min(remaining, stack.stackCount);
                    if (take <= 0) break;
                    debited.Add(stack.SplitOff(take)); remaining -= take;
                }
                if (remaining != 0) throw new InvalidOperationException("Silver changed during debit.");
                contract = new ContractRecord { id = nextContractId++, owner = pawn, state = ContractState.Queued, loadout = snapshot, paidValue = quote,
                    equipmentManifests = equipmentSnapshots.Select(m => m.Clone()).ToList(),
                    equipment = equipmentSnapshots.FirstOrDefault(m => m.kind == StratagemKind.SupportMG43)?.Clone(),
                    perWeaponResupply = true };
                ExternalCalls.Bind(contract);
                EagleService.InitializeNew(contract);
                ShipNames.EnsureName(contract);
                contracts.Add(contract);
                foreach (Thing debit in debited) debit.Destroy(DestroyMode.Vanish);
            }
            catch (Exception e)
            {
                if (contract != null) contracts.Remove(contract);
                foreach (Thing debit in debited.Where(t => !t.Destroyed)) GenPlace.TryPlaceThing(debit, console.Position, console.Map, ThingPlaceMode.Near);
                contract = null; reason = "Contract purchase rolled back: " + e.Message; Log.Error("[SD] " + reason); return false;
            }
            reason = null;
            Messages.Message((contract.Legendary ? FleetAssault.Title : contract.ShipLabel) + " prepaid and queued for " + pawn.LabelShort + ".", pawn, MessageTypeDefOf.PositiveEvent, false);
            return true;
        }
        public bool Available(Pawn pawn, ContractRecord c, StratagemKind kind, out string reason)
            => AvailableCore(pawn, c, kind, false, out reason);
        // Offering another queue entry must not relax the reservation used by
        // the actual release. Only our saved FIFO may ignore its own head here.
        public bool AvailableForQueue(Pawn pawn, ContractRecord c, StratagemKind kind, out string reason)
            => AvailableCore(pawn, c, kind, SDSequencer.OwnsReservation(pawn, c), out reason);
        bool AvailableCore(Pawn pawn, ContractRecord c, StratagemKind kind, bool ownPreparation, out string reason)
        {
            if (c != null && c.fleetOrderId != 0) { reason = FleetAssault.Busy; return false; }
            if (kind == StratagemKind.Pelican) return TransportSupport.Available(pawn, c, ownPreparation, out reason);
            reason = null; int now = SDService.Tick;
            if (kind != StratagemKind.Activate && !EquipmentCatalogue.IsResupply(kind) && !StratagemRegistryV1.Supports(SDService.SupportedKinds, kind)) reason = "This stratagem is not available.";
            else if (!SDService.Capable(pawn) || c == null || c.owner != pawn) reason = "Operator cannot enter a stratagem code.";
            else if (c.reservation && !ownPreparation) reason = "This operator is already preparing a call.";
            else if (kind == StratagemKind.AbsoluteDemocracy) return FleetAssault.Available(this, pawn, c, out reason);
            else if (c.Legendary) reason = FleetAssault.Exclusive;
            else if (kind == StratagemKind.Activate)
            {
                if (c.state != ContractState.Queued) reason = "Contract is no longer queued.";
                else if (Active(pawn) != null) reason = "This operator already has an incoming or active destroyer.";
                else if (Capacity(pawn.Map.Tile) >= 4) reason = "Four destroyers already occupy this world tile.";
            }
            else if (c.state != ContractState.Operational || now >= c.expiryTick) reason = "Destroyer is not operational.";
            else if (c.tile != pawn.Map.Tile) reason = "Destroyer is assigned to another world tile.";
            else if (!EquipmentCatalogue.IsResupply(kind) && (c.loadout == null || !c.loadout.Contains(kind))) reason = "Stratagem is not in this contract.";
            else if (StratagemRegistryV1.External(kind) && !ExternalCalls.Allowed(pawn, c, kind, out reason)) { }
            else if (EquipmentCatalogue.IsEquipment(kind) && !EquipmentCatalogue.CallAllowed(c, kind, out reason)) { }
            else if (kind == StratagemKind.Precision && now < c.precisionReady) reason = "Precision ready in " + SDService.Seconds(c.precisionReady - now) + ".";
            else if (kind == StratagemKind.Gatling && now < c.gatlingReady) reason = "Gatling ready in " + SDService.Seconds(c.gatlingReady - now) + ".";
            else if (kind == StratagemKind.Laser && c.laserCharges <= 0) reason = "No Orbital Laser charges remain in this hire.";
            else if (kind == StratagemKind.Laser && now < c.laserReady) reason = "Laser ready in " + SDService.Seconds(c.laserReady - now) + ".";
            else if (EagleService.IsEagle(kind) && !EagleService.CallAllowed(c, kind, out reason)) { }
            else if (SDService.UsesStoredCooldown(kind) && now < c.ReadyTick(kind)) reason = SDCommands.ShortLabel(kind) + " ready in " + SDService.Seconds(c.ReadyTick(kind) - now) + ".";
            return reason == null;
        }
        public bool TryReserve(Pawn pawn, ContractRecord c, StratagemKind kind, out string reason)
        {
            if (!Available(pawn, c, kind, out reason)) return false;
            if (EquipmentCatalogue.IsEquipment(kind) && !EquipmentCatalogue.ValidateForCall(EquipmentCatalogue.ManifestForCall(c, kind), out reason)) return false;
            if (kind == StratagemKind.Activate) ShipNames.EnsureDistinctForActivation(c, contracts);
            else ShipNames.EnsureName(c);
            c.reservation = true; c.reservationBy = pawn; c.preparedKind = kind; c.reservationTick = SDService.Tick;
            if (kind == StratagemKind.Activate)
            {
                c.state = ContractState.Preparing; c.map = pawn.Map; c.tile = pawn.Map.Tile;
                HashSet<int> occupied = new HashSet<int>(contracts.Where(x => x != c && x.tile == c.tile && x.HoldsCapacity).Select(x => x.orbitSlot));
                HashSet<int> fading = new HashSet<int>(contracts.Where(x => x.tile == c.tile && x.state == ContractState.Withdrawing).Select(x => x.orbitSlot));
                int[] clear = Enumerable.Range(0, 4).Where(n => !occupied.Contains(n) && !fading.Contains(n)).ToArray();
                c.orbitSlot = clear.Length > 0 ? clear[0] : Enumerable.Range(0, 4).First(n => !occupied.Contains(n));
            }
            return true;
        }
        public void ReleaseReservation(ContractRecord c, Pawn pawn)
        {
            if (c == null || c.ReservationOwner != pawn || !c.reservation) return;
            c.reservation = false; c.reservationBy = null;
            if (c.state == ContractState.Preparing) { c.state = ContractState.Queued; c.map = null; c.tile = -1; c.orbitSlot = -1; }
        }
        public bool CommitRelease(Pawn pawn, ContractRecord c, StratagemKind kind, IntVec3 target, Vector3 heading, out CallRecord call, out string reason)
        {
            call = null; reason = null; int now = SDService.Tick;
            // Bombing/Walking orientation follows the actual release position,
            // including movement during code entry. Existing Strafe stays unchanged.
            if ((EagleAirstrikes.IsAirstrike(kind) || kind == StratagemKind.Bomb500 || kind == StratagemKind.BarrageWalking) && pawn != null) heading = SDCommands.Heading(pawn, target);
            if (c == null || !c.reservation || c.ReservationOwner != pawn || c.preparedKind != kind || !SDService.Capable(pawn)) reason = "Call preparation is no longer valid.";
            else if (!SDCommands.ValidateTarget(pawn, kind, target, heading, out reason)) { }
            else if (kind == StratagemKind.AbsoluteDemocracy)
            {
                bool accepted = FleetAssault.TryCommit(this, pawn, c, target, out call, out reason);
                ReleaseReservation(c, pawn);
                return accepted;
            }
            else if (c.fleetOrderId != 0) reason = FleetAssault.Busy;
            else if (kind == StratagemKind.Activate && (c.state != ContractState.Preparing || c.tile != pawn.Map.Tile || Capacity(c.tile) > 4)) reason = "Activation capacity changed.";
            else if (kind == StratagemKind.Pelican && !TransportSupport.Available(pawn, c, true, out reason)) { }
            else if (kind != StratagemKind.Activate && kind != StratagemKind.Pelican && (c.state != ContractState.Operational || now >= c.expiryTick || c.tile != pawn.Map.Tile)) reason = "Operational support expired before ball release.";
            else if (kind != StratagemKind.Activate && !EquipmentCatalogue.IsResupply(kind) && kind != StratagemKind.Pelican && (!StratagemRegistryV1.Supports(SDService.SupportedKinds, kind) || c.loadout == null || !c.loadout.Contains(kind))) reason = "Stratagem is not in this contract.";
            else if (StratagemRegistryV1.External(kind) && !ExternalCalls.Allowed(pawn, c, kind, out reason)) { }
            else if (EquipmentCatalogue.IsEquipment(kind) && !EquipmentCatalogue.CallAllowed(c, kind, out reason)) { }
            else if (EquipmentCatalogue.IsEquipment(kind) && !EquipmentCatalogue.ValidateForCall(EquipmentCatalogue.ManifestForCall(c, kind), out reason)) { }
            else if (EagleService.IsEagle(kind) && !EagleService.CallAllowed(c, kind, out reason)) { }
            else if (SDService.UsesStoredCooldown(kind) && now < c.ReadyTick(kind)) reason = SDCommands.ShortLabel(kind) + " is still cooling down.";
            if (reason != null) { ReleaseReservation(c, pawn); return false; }
            CallRecord pending = new CallRecord { id = nextCallId++, contractId = c.id, owner = pawn, map = pawn.Map, kind = kind, requested = target, beacon = target, position = pawn.DrawPos, lastPosition = pawn.DrawPos, heading = heading, phase = CallPhase.Flight, committedTick = now, seed = Rand.Int, orbitSlot = c.orbitSlot,
                equipment = EquipmentCatalogue.IsEquipment(kind) ? EquipmentCatalogue.ManifestForCall(c, kind)?.Clone() : null };
            Thing_SDSignalBall ball = null;
            // Spawn succeeds before resources are committed; no duplicate retry may occur after this point.
            try
            {
                ball = (Thing_SDSignalBall)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_SignalBall"));
                ball.callId = pending.id; ball.origin = pawn.DrawPos; ball.destination = target.ToVector3Shifted(); ball.flightStart = now; ball.flightTicks = Mathf.Max(18, Mathf.CeilToInt(pawn.Position.DistanceTo(target) * 2.5f));
                GenSpawn.Spawn(ball, pawn.Position, pawn.Map);
                if (!ball.Spawned || ball.Destroyed) throw new InvalidOperationException("Signal ball did not remain spawned.");
            }
            catch (Exception e)
            {
                if (ball != null && !ball.Destroyed) ball.Destroy(DestroyMode.Vanish);
                ReleaseReservation(c, pawn); reason = "Signal ball could not be released; no charge was spent: " + e.Message; return false;
            }
            calls.Add(pending); c.reservation = false; c.reservationBy = null;
            if (kind == StratagemKind.Activate) { c.state = ContractState.Incoming; c.arrivalTick = -1; }
            else if (kind == StratagemKind.Precision) c.precisionReady = now + StratagemDef.For(kind).cooldownTicks;
            else if (kind == StratagemKind.Gatling) c.gatlingReady = now + StratagemDef.For(kind).cooldownTicks;
            else if (kind == StratagemKind.Laser) { c.laserReady = now + StratagemDef.For(kind).cooldownTicks; c.laserCharges--; }
            else if (EagleService.IsEagle(kind)) EagleService.CommitRelease(c, kind, pending.id, now);
            else if (SDService.UsesStoredCooldown(kind)) c.sentryReadyTicks[kind] = ExternalCalls.Deadline(now, StratagemDef.For(kind).cooldownTicks);
            else if (EquipmentCatalogue.IsWeapon(kind)) EquipmentCatalogue.MarkWeaponSpent(c, kind);
            else if (EquipmentCatalogue.IsResupply(kind)) EquipmentCatalogue.MarkResupplySpent(c, kind);
            call = pending; BeaconAudio.StartFlight(ball); return true;
        }
        public void LandCall(int callId, IntVec3 actual)
        {
            CallRecord call = GetCall(callId);
            if (call == null || call.phase != CallPhase.Flight) return;
            ContractRecord c = GetContract(call.contractId);
            if (call.kind == StratagemKind.Activate && (c == null || c.state != ContractState.Incoming || c.owner == null || c.owner.Dead)) { call.phase = CallPhase.Cancelled; call.result = "activation_owner_or_contract_terminal"; return; }
            if (call.map == null || !actual.InBounds(call.map) || !SDCommands.BeaconRoofAllowed(call.map, actual)) { call.phase = CallPhase.Cancelled; call.result = "signal_landed_without_sky_access"; if (call.kind == StratagemKind.Activate) BeginDeparture(c, call.result); return; }
            if (SentrySupport.IsDefensePod(call.kind) && !SentrySupport.ValidateLanding(call.map, actual, out string landingReason)) { call.phase = CallPhase.Cancelled; call.result = "sentry_landing_invalid: " + landingReason; return; }
            if (EquipmentCatalogue.IsEquipment(call.kind) && !EquipmentSupport.ValidateLanding(call.map, actual, out string equipmentLandingReason)) { call.phase = CallPhase.Cancelled; call.result = "equipment_landing_invalid: " + equipmentLandingReason; return; }
            if (StratagemRegistryV1.External(call.kind) && !ExternalCalls.CanLand(c, call, actual)) return;
            if (call.kind == StratagemKind.Pelican && !TransportSupport.ValidateLanding(call.map, actual, out string transportLandingReason)) { call.phase = CallPhase.Cancelled; call.result = transportLandingReason; SDService.Reject(transportLandingReason); return; }
            call.beacon = actual; call.position = actual.ToVector3Shifted(); call.lastPosition = call.position; call.phase = CallPhase.Beacon;
            call.landedTick = SDService.Tick;
            call.startTick = ExternalCalls.Deadline(call.landedTick, StratagemDef.For(call.kind).callInTicks);
            if (call.kind == StratagemKind.Railcannon) OrbitalRailcannon.Acquire(call);
            if (EagleAirstrikes.IsAirstrike(call.kind)) EagleAirstrikes.Prepare(call, call.map);
            if (call.kind == StratagemKind.Bomb500) Eagle500Bombs.Prepare(call, call.map);
            // Freeze the new profile in the landing transaction itself. A save
            //between landing and the registry's next tick must not adopt later
            //geometry/physics. Existing380 timing/legacy preparation is retained.
            if (OrbitalBarrageProfiles.For(call.kind) != null) OrbitalBarrages.Prepare(call, call.map);
            if (call.kind == StratagemKind.Activate) { c.arrivalTick = call.startTick; c.stationAnchor = actual; }
            BeaconAudio.Landing(call);
            if (StratagemRegistryV1.HasProvider(call.kind)) ExternalCalls.Landed(call);
        }
        public bool RequestRearm(ContractRecord c, out string reason)
        {
            reason = null;
            if (c == null || c.state != ContractState.Operational || c.owner == null || c.owner.Dead || SDService.Tick >= c.expiryTick) reason = "Destroyer is not operational.";
            else if (c.fleetOrderId != 0) reason = FleetAssault.Busy;
            else if (!EagleService.HasSelected(c)) reason = "This contract does not include Eagle support.";
            else if (!SDService.Capable(c.owner)) reason = "Operator is unable to request Eagle rearm.";
            else if (c.owner.Map.Tile != c.tile) reason = "Destroyer is assigned to another world tile.";
            if (reason != null) return false;
            return EagleService.RequestRearm(c, out reason);
        }
        public void BeginDeparture(ContractRecord c, string result)
        {
            if (c == null || c.state == ContractState.Withdrawing || c.state == ContractState.Terminated) return;
            // A lost expedition can request departure while the borrowed ship
            // is still firing. Save the request until release, including across loads.
            if (c.fleetOrderId != 0 && c.HoldsCapacity) { c.deferredDeparture = result ?? "departure_requested"; return; }
            if (c.state != ContractState.Operational) { c.state = ContractState.Terminated; c.reservation = false; c.result = result; return; }
            c.state = ContractState.Withdrawing; c.reservation = false; c.departureTick = SDService.Tick; c.result = result;
            if (!c.departureAnnounced) { c.departureAnnounced = true; Messages.Message(c.ShipLabel + " leaving low orbit.", MessageTypeDefOf.NeutralEvent, false); }
        }
        public override void GameComponentTick()
        {
            int now = SDService.Tick;
            SDSequencer.Tick(this);
            foreach (ContractRecord c in contracts)
            {
                if (c.state == ContractState.Terminated) continue;
                if (c.state == ContractState.Withdrawing) { if (now >= c.departureTick + 480) c.state = ContractState.Terminated; continue; }
                if (c.fleetOrderId != 0)
                {
                    if (c.state == ContractState.Operational && !c.reinforcement) EagleService.Tick(c, now);
                    continue;
                }
                if (c.owner == null || c.owner.Dead)
                {
                    if (c.state == ContractState.Queued) { c.state = ContractState.Terminated; c.result = "owner_dead_queued"; }
                    else BeginDeparture(c, "owner_dead");
                    continue;
                }
                if (c.HoldsCapacity && (c.map == null || !Find.Maps.Contains(c.map))) { BeginDeparture(c, "activation_map_removed"); continue; }
                Pawn preparing = c.ReservationOwner;
                if (c.reservation && now > c.reservationTick + 2 && !SDSequencer.OwnsReservation(preparing, c) && (preparing?.CurJob == null || preparing.CurJob.def.defName != "SD_EnterCode" || preparing.CurJob.count != c.id || (StratagemKind)preparing.CurJob.targetB.Cell.x != c.preparedKind)) ReleaseReservation(c, preparing);
                if (c.state == ContractState.Operational)
                {
                    if (now >= c.expiryTick) { BeginDeparture(c, "hire_expired"); continue; }
                    if (!c.warningAnnounced && now >= c.expiryTick - 3600) { c.warningAnnounced = true; Messages.Message(c.ShipLabel + ": one minute of support remaining.", MessageTypeDefOf.NeutralEvent, false); }
                    EagleService.Tick(c, now);
                }
                if (c.state == ContractState.Withdrawing && now >= c.departureTick + 480) c.state = ContractState.Terminated;
            }
            foreach (CallRecord call in calls)
            {
                if (call.phase == CallPhase.Cancelled) continue;
                if (call.phase == CallPhase.Complete)
                {
                    // Near the entry edge the rockets can all land before the
                    // aircraft comes into earshot. Finish only its approach cue.
                    if (call.kind == StratagemKind.RocketPods && call.airstrike?.approachAudioIssued == false
                        && now <= EagleRockets.PassTick(call) && call.map != null && Find.Maps.Contains(call.map))
                        EagleAirstrikes.TickPending(call, call.map);
                    continue;
                }
                if (call.kind == StratagemKind.AbsoluteDemocracy) { FleetAssault.Tick(this, call, now); continue; }
                if (call.map == null || !Find.Maps.Contains(call.map)) { call.phase = CallPhase.Cancelled; call.result = "map_removed"; continue; }
                if (StratagemRegistryV1.HasProvider(call.kind) && call.phase != CallPhase.Flight)
                {
                    ExternalCalls.Tick(call, now);
                    continue;
                }
                if (call.kind == StratagemKind.Railcannon && call.phase == CallPhase.Beacon)
                {
                    OrbitalRailcannon.Track(call, now);
                    continue;
                }
                if (OrbitalBarrages.IsBarrage(call.kind) && (call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect))
                    OrbitalBarrages.TickIncoming(call, call.map);
                if (call.phase == CallPhase.Beacon && (call.fleetOrderId == 0 || now >= call.landedTick))
                    Effects.TickPendingAudio(call, call.map);
                if (call.phase == CallPhase.Beacon && now >= call.startTick)
                {
                    if (call.kind == StratagemKind.Activate)
                    {
                        ContractRecord c = GetContract(call.contractId);
                        if (c != null && c.state == ContractState.Incoming && c.owner != null && !c.owner.Dead)
                        {
                            c.state = ContractState.Operational; c.operationalTick = now; c.expiryTick = now + 20000;
                            if (!call.ftlCueAnnounced) { call.ftlCueAnnounced = true; Effects.PlayCue("FTL", c.map, call.position); }
                            if (!c.arrivalAnnounced) { c.arrivalAnnounced = true; Messages.Message(c.ShipLabel + " on station for " + c.owner.LabelShort + ".", c.owner, MessageTypeDefOf.PositiveEvent, false); }
                            call.phase = CallPhase.Complete; call.result = "service_operational";
                        }
                        else { call.phase = CallPhase.Cancelled; call.result = "activation_no_longer_valid"; }
                    }
                    else { call.phase = CallPhase.Effect; call.endTick = OrbitalBarrages.IsBarrage(call.kind)
                            ? OrbitalBarrages.EffectEndTick(call) : call.startTick + StratagemDef.For(call.kind).effectTicks;
                        if (call.fleetOrderId != 0 && call.kind == StratagemKind.Laser)
                            call.endTick = Math.Min(call.endTick, GetCall(call.fleetOrderId).startTick + FleetAssault.Finale);
                        Effects.OnCallStart(call, call.map); }
                }
                if (call.phase == CallPhase.Effect)
                {
                    Effects.TickCall(call, call.map);
                    if (now >= call.endTick && call.phase == CallPhase.Effect && (!OrbitalBarrages.IsBarrage(call.kind) || OrbitalBarrages.DeliveryComplete(call)) &&
                        ((call.kind != StratagemKind.OrbitalSmoke && !OrbitalFields.IsOrbital(call.kind)) || !Effects.HasLiveProjectiles(call, call.map)) &&
                        (call.kind != StratagemKind.Airburst || AirburstStrike.Complete(call)) &&
                        (!EagleAirstrikes.IsAirstrike(call.kind) || EagleAirstrikes.DeliveryComplete(call)) && (call.kind != StratagemKind.Bomb500 || Eagle500Bombs.DeliveryComplete(call)) && (!SentrySupport.IsDefensePod(call.kind) || SentrySupport.DeliveryComplete(call)) && (!EquipmentCatalogue.IsEquipment(call.kind) || EquipmentSupport.DeliveryComplete(call)) && (call.kind != StratagemKind.Pelican || TransportSupport.Complete(call)))
                    {
                        call.phase = CallPhase.Complete;
                        if (!SentrySupport.IsDefensePod(call.kind) && !EquipmentCatalogue.IsEquipment(call.kind)) call.result = "effect_finished";
                    }
                }
                if (call.phase == CallPhase.Flight && now - call.committedTick > 600 && SentrySupport.SignalFor(call.map, call.id) == null) { call.phase = CallPhase.Cancelled; call.result = "flight_thing_missing"; if (call.kind == StratagemKind.Activate) BeginDeparture(GetContract(call.contractId), call.result); }
            }
            // Physical impacts can commit an offense while iterating calls.
            // Create their saved child strikes only after that enumeration.
            OneTrueFlagSupport.FlushRetaliations(this);
            if (now % 600 == 0) PruneCallHistory();
        }
    }
}
