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
    public sealed class CompProperties_SDConsole : CompProperties
    {
        public CompProperties_SDConsole() { compClass = typeof(CompSDConsole); }
    }
    public sealed class CompSDConsole : ThingComp
    {
        void RequestContract(Pawn operatorPawn)
        {
            SDContractAccess.RequestSelection(parent, operatorPawn);
        }
        public override IEnumerable<FloatMenuOption> CompFloatMenuOptions(Pawn selPawn)
        {
            // Keep the legacy comms-console component loadable but inert.
            if (!SDService.IsContractTable(parent) || selPawn?.Faction != Faction.OfPlayer) yield break;
            bool ready = GameComponent_SD.ConsoleReady(selPawn, parent);
            string reason = SDService.Registry != null && !SDService.Registry.CanQueueContract(selPawn, out string contractReason)
                ? contractReason : "Requires a powered Galactic War table and capable operator.";
            yield return new FloatMenuOption(ready ? "Plan Super Destroyer loadouts" : "Cannot plan loadouts: " + reason, ready ? (Action)(() => RequestContract(selPawn)) : null);
        }
        public override IEnumerable<FloatMenuOption> CompMultiSelectFloatMenuOptions(IEnumerable<Pawn> selPawns)
        {
            if (!SDService.IsContractTable(parent)) yield break;
            Pawn[] pawns = selPawns?.Where(p => p != null).Distinct().ToArray() ?? Array.Empty<Pawn>();
            if (pawns.Length < 2) yield break;
            bool reviewOrder = SDContractSelection.Snapshot().requiresOrderReview;
            Pawn contracted = pawns.FirstOrDefault(p => SDService.Registry != null && !SDService.Registry.CanQueueContract(p, out _));
            string reason = pawns.Length > 4 ? "Select at most four operators."
                : !SDService.ContractTablePowered(parent) ? "The Galactic War table requires power."
                : contracted != null ? contracted.LabelShort + " already has a contract."
                : pawns.Any(p => !GameComponent_SD.ConsoleReady(p, parent)) ? "Every selected pawn must be a capable operator on this map, and the table must be allowed."
                : null;
            yield return new FloatMenuOption(reason == null ? "Plan Super Destroyer loadouts (" + pawns.Length + " selected)" : "Cannot plan loadouts: " + reason,
                reason == null ? (Action)(() => SDContractAccess.RequestGroupSelection(parent, pawns, reviewOrder)) : null);
        }
        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            if (!SDService.IsContractTable(parent)) yield break;
            Command_SDStatus command = new Command_SDStatus
            {
                defaultLabel = "Plan loadouts",
                defaultDesc = "Choose up to four operators and plan their prepaid Super Destroyer loadouts at this Galactic War table.",
                icon = SDCommands.Icon(StratagemKind.Activate),
                whiteIcon = SDCommands.WhiteIcon(StratagemKind.Activate),
                frameColor = SDCommands.IconFrameColor(StratagemKind.Activate),
                action = () =>
                {
                    if (!SDService.ContractTablePowered(parent)) { SDService.Reject("The Galactic War table requires power."); return; }
                    List<FloatMenuOption> options = parent.Map.mapPawns.FreeColonistsSpawned.Where(p => GameComponent_SD.ConsoleReady(p, parent)).Select(p => new FloatMenuOption(p.LabelShort, () => RequestContract(p))).ToList();
                    if (options.Count == 0) SDService.Reject("No capable operator can use this Galactic War table."); else Find.WindowStack.Add(new FloatMenu(options) { forcePause = false });
                }
            };
            if (!SDService.ContractTablePowered(parent)) command.Disable("The Galactic War table requires power.");
            yield return command;
        }
    }
    public sealed class JobDriver_SDRequestContract : JobDriver
    {
        // Keep the saved legacy driver type resolvable. New requests enter the
        // transient session before dispatch; an old saved request has no draft.
        public override bool TryMakePreToilReservations(bool errorOnFailed) => false;
        protected override IEnumerable<Toil> MakeNewToils()
        {
            yield break;
        }
    }
    [HarmonyPatch(typeof(Pawn), "GetGizmos")]
    public static class PawnGizmos_SD
    {
        static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, Pawn __instance)
        {
            foreach (Gizmo g in __result) yield return g;
            if (__instance.Faction != Faction.OfPlayer || !__instance.Spawned || SDService.Registry == null) yield break;
            foreach (Gizmo g in SDCommands.Gizmos(__instance)) yield return g;
        }
    }
    public static class SDCommands
    {
        public const float ThrowRange = 45f;
        public sealed class Status
        {
            public string badge;
            public int remaining, duration;
            public bool ready;
            public SDStratagemPresentation presentation;
            public float Progress => duration <= 0 ? (ready ? 1f : 0f) : 1f - Mathf.Clamp01(remaining / (float)duration);
        }
        public static string Countdown(int ticks)
        {
            int seconds = Mathf.CeilToInt(Mathf.Max(0, ticks) / 60f);
            return seconds >= 60 ? (seconds / 60) + ":" + (seconds % 60).ToString("00") : seconds + "s";
        }
        public static Status SupportStatus(ContractRecord c, StratagemKind kind)
        {
            return SupportStatusFor(c.owner, c, kind);
        }
        public static Status SupportStatusFor(Pawn caller, ContractRecord c, StratagemKind kind)
        {
            Status current = AvailabilityStatus(caller, c, kind);
            current.presentation = StratagemPhases.For(c, kind);
            if (current.ready && current.presentation.Phase == SDStratagemPhase.Unavailable && StratagemRegistryV1.HasProvider(kind))
            {
                current.ready = false;
                current.badge = "UNAVAILABLE";
            }
            return current;
        }
        static Status AvailabilityStatus(Pawn caller, ContractRecord c, StratagemKind kind)
        {
            int now = SDService.Tick;
            if (!ExternalCalls.Valid(c, kind)) return new Status { badge = "UNAVAILABLE" };
            if (ExternalCalls.Spent(c, kind)) return new Status { badge = "USED" };
            if (EquipmentCatalogue.IsEquipment(kind))
            {
                if ((EquipmentCatalogue.IsWeapon(kind) && !EquipmentCatalogue.IsRepeatableWeapon(kind) && EquipmentCatalogue.WeaponSpent(c, kind)) || (EquipmentCatalogue.IsResupply(kind) && EquipmentCatalogue.ResupplySpent(c, kind))) return new Status { badge = "USED" };
                if (!EquipmentCatalogue.CallAllowed(c, kind, out _)) return new Status { badge = "UNAVAILABLE" };
            }
            if (kind == StratagemKind.Laser && c.laserCharges <= 0) return new Status { badge = "EMPTY" };
            if (EagleService.IsEagle(kind))
            {
                EagleServiceState eagle = EagleService.Ensure(c);
                if (eagle == null) return new Status { badge = "UNAVAILABLE" };
                if (eagle.rearmTick >= 0) return new Status { badge = "R " + Countdown(eagle.rearmTick - now), remaining = Mathf.Max(0, eagle.rearmTick - now), duration = EagleService.RearmTicks };
                if (EagleService.OnSortie(c)) return new Status { badge = EagleService.HasLivePayload(c) && now >= eagle.returnTick ? "PAYLOAD" : "OUT " + Countdown(eagle.returnTick - now), remaining = Mathf.Max(0, eagle.returnTick - now), duration = EagleService.ReturnTicks(eagle.sortieKind) };
                if (eagle.rearmRequested) return new Status { badge = "REARM" };
                if (EagleService.Stock(c, kind) <= 0) return new Status { badge = "EMPTY" };
            }
            int readyTick = c.ReadyTick(kind);
            if (now < readyTick) return new Status { badge = "CD " + Countdown(readyTick - now), remaining = readyTick - now, duration = StratagemDef.For(kind).cooldownTicks };
            if (c.reservation && c.preparedKind == kind) return new Status { badge = "ENTERING" };
            int position = SDSequencer.QueuePosition(caller, c, kind);
            if (position > 0) return new Status { badge = "QUEUED " + position };
            return new Status { badge = "READY", ready = true };
        }
        public static string ShortLabel(StratagemKind kind)
        {
            if (StratagemRegistryV1.External(kind))
                return StratagemRegistryV1.Provider(kind)?.shortLabel ?? (StratagemRegistryV1.TryGet(kind, out var def) ? def.label : "Unavailable #" + (int)kind);
            if (kind == StratagemKind.Airburst) return "Airburst";
            if (kind == StratagemKind.OrbitalEMS) return "Orbital EMS";
            if (kind == StratagemKind.OrbitalGas) return "Orbital gas";
            if (kind == StratagemKind.EagleGas) return "Eagle gas";
            if (kind == StratagemKind.EagleNapalm) return "Eagle napalm";
            if (kind == StratagemKind.OrbitalNapalm) return "Napalm barrage";
            if (kind == StratagemKind.SentryMortar) return "Mortar sentry";
            if (kind == StratagemKind.SentryMortarEMS) return "EMS mortar";
            if (kind == StratagemKind.SentryMortarGas) return "Gas mortar";
            if (kind == StratagemKind.SentryFlame) return "Flame sentry";
            if (kind == StratagemKind.SentryLaser) return "Laser sentry";
            if (kind == StratagemKind.SentryTesla) return "Tesla tower";
            if (kind == StratagemKind.MineAP) return "AP mines";
            if (kind == StratagemKind.MineAT) return "AT mines";
            if (kind == StratagemKind.MineFire) return "Fire mines";
            if (kind == StratagemKind.MineGas) return "Gas mines";
            if (kind == StratagemKind.OrbitalSmoke) return "Orbital smoke";
            if (kind == StratagemKind.RocketPods) return "110mm pods";
            if (kind == StratagemKind.ClusterBomb) return "Cluster bomb";
            if (kind == StratagemKind.EagleSmoke) return "Eagle smoke";
            if (kind == StratagemKind.Railcannon) return "Railcannon";
            if (kind == StratagemKind.ShieldRelay) return "Shield relay";
            if (kind == StratagemKind.SentryMachineGun) return "MG sentry";
            if (kind == StratagemKind.AbsoluteDemocracy) return FleetAssault.Title;
            if (kind == StratagemKind.Barrage120) return "120 mm barrage";
            if (kind == StratagemKind.BarrageWalking) return "Walking barrage";
            if (kind == StratagemKind.SupportLAS99) return "LAS-99 Quasar Cannon";
            if (kind == StratagemKind.SupportM105) return "M-105 Stalwart";
            if (kind == StratagemKind.SupportCQC1) return "One True Flag";
            if (kind == StratagemKind.SupportMLS4X) return "MLS-4X Commando";
            if (kind == StratagemKind.ResupplyM105) return "M-105 Resupply";
            return kind == StratagemKind.Bomb500 ? "Eagle 500kg" : kind == StratagemKind.Airstrike ? "Eagle airstrike" : kind == StratagemKind.ResupplyMG43 ? "MG-43 Resupply" : kind == StratagemKind.ResupplyGR8 ? "GR-8 Resupply" : kind == StratagemKind.ResupplyAC8 ? "AC-8 Resupply" : kind == StratagemKind.ResupplyAPW1 ? "APW-1 Resupply" : kind == StratagemKind.ResupplyLAS98 ? "LAS-98 Resupply" : kind == StratagemKind.ResupplyGL21 ? "GL-21 Resupply" : kind == StratagemKind.ResupplyMG206 ? "MG-206 Resupply" : kind == StratagemKind.ResupplyFLAM40 ? "FLAM-40 Resupply" : kind == StratagemKind.Precision ? "Precision strike" : kind == StratagemKind.Gatling ? "Gatling barrage" : kind == StratagemKind.Barrage380 ? "380 mm barrage" : kind == StratagemKind.Laser ? "Orbital laser" : kind == StratagemKind.Strafe ? "Eagle strafe" : kind == StratagemKind.SentryGatling ? "Gatling sentry" : kind == StratagemKind.SentryAutocannon ? "Autocannon sentry" : kind == StratagemKind.SentryRocket ? "Rocket sentry" : kind == StratagemKind.SupportMG43 ? "MG-43 support" : kind == StratagemKind.SupportGR8 ? "GR-8 Recoilless" : kind == StratagemKind.SupportEAT17 ? "EAT-17 support" : kind == StratagemKind.SupportAC8 ? "AC-8 Autocannon" : kind == StratagemKind.SupportAPW1 ? "APW-1 AMR" : kind == StratagemKind.SupportLAS98 ? "LAS-98 Laser Cannon" : kind == StratagemKind.SupportGL21 ? "GL-21 support" : kind == StratagemKind.SupportMG206 ? "MG-206 HMG" : kind == StratagemKind.SupportFLAM40 ? "FLAM-40 support" : kind == StratagemKind.SupportARC3 ? "ARC-3 Arc Thrower" : kind == StratagemKind.Resupply ? "Resupply" : kind == StratagemKind.Pelican ? "Call Pelican" : "Call destroyer";
        }
        public static string LoadoutLabel(ContractRecord contract) => string.Join(", ", (contract.loadout ?? new List<StratagemKind>()).Select(k =>
            ExternalCalls.Valid(contract, k) ? ShortLabel(k) : "Unavailable #" + (int)k).ToArray());
        public static Texture2D Icon(StratagemKind kind)
        {
            if (!StratagemRegistryV1.TryGet(kind, out var def)) return BaseContent.BadTex;
            string path = EquipmentCatalogue.IsResupply(kind) ? "UI/Resupply" : def.iconPath;
            return (path.NullOrEmpty() ? null : ContentFinder<Texture2D>.Get(path, false)) ?? BaseContent.WhiteTex;
        }
        public static void DrawCatalogueIcon(Rect rect, StratagemKind kind)
        {
            if (kind == StratagemKind.AbsoluteDemocracy) FleetAssault.DrawIcon(rect, Icon(kind), FleetAssault.Gold);
            else GUI.DrawTexture(rect, Icon(kind), ScaleMode.ScaleToFit);
        }
        public static Color IconFrameColor(StratagemKind kind)
        {
            if (kind == StratagemKind.AbsoluteDemocracy) return FleetAssault.Gold;
            if (EquipmentCatalogue.IsResupply(kind)) return new Color(204f / 255f, 189f / 255f, 102f / 255f);
            if (StratagemRegistryV1.Provider(kind)?.group == SDLoadoutCategory.Supply ||
                EquipmentCatalogue.IsWeapon(kind) || kind == StratagemKind.Pelican) return new Color(69f / 255f, 172f / 255f, 199f / 255f);
            if (StratagemRegistryV1.Provider(kind)?.group == SDLoadoutCategory.Defensive ||
                SentrySupport.IsDefensePod(kind)) return new Color(102f / 255f, 151f / 255f, 70f / 255f);
            if (kind == StratagemKind.Activate) return SDStratagemButton.Hd2IvoryColor;
            return new Color(203f / 255f, 87f / 255f, 70f / 255f);
        }
        public static Texture2D WhiteIcon(StratagemKind kind)
        {
            if (kind == StratagemKind.Activate || kind == StratagemKind.AbsoluteDemocracy) return Icon(kind);
            if (!StratagemRegistryV1.TryGet(kind, out var def)) return BaseContent.BadTex;
            string path = EquipmentCatalogue.IsResupply(kind) ? "UI/Resupply" : def.iconPath;
            string name = path.NullOrEmpty() ? null : path.Substring(path.LastIndexOf('/') + 1);
            return name == null ? BaseContent.BadTex : ContentFinder<Texture2D>.Get("UI/White/" + name, false)
                ?? (StratagemRegistryV1.HasProvider(kind) ? Icon(kind) : BaseContent.BadTex);
        }
        public static IEnumerable<Gizmo> Gizmos(Pawn pawn)
        {
            // Keep the existing action prefix stable when the optional queue
            // control appears, including rearm and activation-only states.
            foreach (Gizmo command in LoadoutGizmos(pawn)) yield return command;
            if (TransportSupport.PawnCommands != null)
                foreach (Gizmo command in TransportSupport.PawnCommands(pawn)) yield return command;
            StratagemQueueSnapshot preparation = SDSequencer.Inspect(pawn);
            if (preparation.Count > 0)
            {
                yield return new Command_SDStatus {
                    defaultLabel = "Stratagem queue (" + preparation.Count + ")",
                    defaultDesc = preparation.Kind == StratagemKind.AbsoluteDemocracy
                        ? SDSequencer.QueueDescription(pawn) + "\nClick to abort before the last input. The contract stays queued."
                        : SDSequencer.QueueDescription(pawn) + "\nClick to cancel all unthrown calls. Already released balls keep their calls.\nShooting 10 unlocks code entry and throwing while moving; other actions interrupt preparation.",
                    formation = preparation.Kind == StratagemKind.AbsoluteDemocracy, icon = Icon(preparation.Kind), whiteIcon = WhiteIcon(preparation.Kind), frameColor = IconFrameColor(preparation.Kind), action = () => SDSequencer.Cancel(pawn),
                    status = () => {
                        StratagemQueueSnapshot current = SDSequencer.Inspect(pawn);
                        int remaining = current.Phase == StratagemPreparationPhase.Handling ? SDSequencer.HandlingTicks - current.HandlingElapsed : current.EntryTicks - current.EntryElapsed;
                        int duration = current.Phase == StratagemPreparationPhase.Handling ? SDSequencer.HandlingTicks : current.EntryTicks;
                        return new Status { badge = current.Count == 0 ? "CLEAR" : current.Phase == StratagemPreparationPhase.Queued ? "QUEUED" : current.Phase == StratagemPreparationPhase.Input ? "CODE " + current.InputAudioCursor + "/" + StratagemDef.For(current.Kind).InputCount : "THROWING",
                            remaining = remaining, duration = duration,
                            presentation = new SDStratagemPresentation(current.Count == 0 ? SDStratagemPhase.Ready : SDStratagemPhase.Activating,
                                duration <= 0 ? 0f : 1f - Mathf.Clamp01(remaining / (float)duration), remaining, duration) };
                    }
                };
            }
        }
        static IEnumerable<Gizmo> LoadoutGizmos(Pawn pawn)
        {
            GameComponent_SD registry = SDService.Registry;
            foreach (ContractRecord order in registry.contracts.Where(c => c.owner == pawn && c.Legendary &&
                (c.state == ContractState.Queued || c.state == ContractState.Directing)))
                yield return FleetAssault.Command(registry, pawn, order);
            List<ContractRecord> queue = registry.Queued(pawn).Where(c => !c.Legendary).ToList();
            ContractRecord active = registry.Active(pawn);
            if (queue.Count > 0)
            {
                Command_SDStatus activate = new Command_SDStatus { defaultLabel = "Call destroyer (" + queue.Count + " queued)", defaultDesc = "Enter the activation code and throw its signal ball. No support time is used while queued.\n" + string.Join("\n", queue.Select(c => c.ShipLabel + ": " + LoadoutLabel(c)).ToArray()), icon = Icon(StratagemKind.Activate), whiteIcon = WhiteIcon(StratagemKind.Activate), frameColor = IconFrameColor(StratagemKind.Activate), status = () => SupportStatus(queue[0], StratagemKind.Activate), action = () =>
                {
                    if (queue.Count == 1) BeginTarget(pawn, queue[0], StratagemKind.Activate);
                    else Find.WindowStack.Add(new FloatMenu(queue.Select(c => new FloatMenuOption(c.ShipLabel + " · #" + c.id + " · " + LoadoutLabel(c), () => BeginTarget(pawn, c, StratagemKind.Activate))).ToList()));
                } };
                if (!SDService.Capable(pawn)) activate.Disable("Operator is unable to enter codes.");
                else if (active != null) activate.Disable("Operator already has an incoming/active destroyer.");
                else if (pawn.Position.Roofed(pawn.Map)) activate.Disable("Move the operator outside before throwing a signal ball.");
                yield return activate;
            }
            if (active == null) yield break;
            if (active.fleetOrderId != 0)
            {
                yield return FleetAssault.Command(registry, pawn, active);
                yield break;
            }
            if (active.state != ContractState.Operational)
            {
                Command_SDStatus status = new Command_SDStatus { defaultLabel = "Destroyer " + active.state.ToString().ToLowerInvariant(), defaultDesc = active.ShipLabel + " · " + active.state + ". Support starts when the ship becomes operational.", icon = Icon(StratagemKind.Activate), whiteIcon = WhiteIcon(StratagemKind.Activate), frameColor = IconFrameColor(StratagemKind.Activate), status = () => SupportStatus(active, StratagemKind.Activate), action = () => { } };
                status.Disable("Destroyer is " + active.state.ToString().ToLowerInvariant() + "."); yield return status; yield break;
            }
            IEnumerable<StratagemKind> commands = EquipmentCatalogue.CommandKinds(active);
            foreach (StratagemKind kind in commands.Distinct())
            {
                if (!ExternalCalls.Valid(active, kind))
                {
                    string missing = ExternalCalls.Missing(active, kind);
                    var blocked = new Command_Action { defaultLabel = "Unavailable #" + (int)kind, defaultDesc = missing, icon = BaseContent.BadTex };
                    blocked.Disable(missing);
                    yield return blocked;
                    continue;
                }
                StratagemKind captured = kind; StratagemDef def = StratagemDef.For(kind);
                Status shown = SupportStatus(active, kind);
                int shownAt = Time.frameCount;
                Command_SDStatus cmd = new Command_SDStatus
                {
                    defaultLabel = ShortLabel(kind),
                    defaultDesc = SupportDescription(active, def, shown),
                    icon = Icon(kind), whiteIcon = WhiteIcon(kind), frameColor = IconFrameColor(kind), action = () => BeginTarget(pawn, active, captured),
                    status = () => shownAt == Time.frameCount && StratagemRegistryV1.HasProvider(captured) ? shown : SupportStatus(active, captured),
                    stock = () => StratagemRegistryV1.Provider(captured)?.oncePerHire == true ? (ExternalCalls.Spent(active, captured) ? "0/1" : "1/1")
                        : captured == StratagemKind.Laser ? active.laserCharges + "/3" : EagleService.IsEagle(captured) ? EagleService.Stock(active, captured) + "/" + EagleService.MaximumStock(captured) : EquipmentCatalogue.IsRepeatableWeapon(captured) ? "∞" : EquipmentCatalogue.IsWeapon(captured) ? (EquipmentCatalogue.WeaponSpent(active, captured) ? "0/1" : "1/1") : EquipmentCatalogue.IsResupply(captured) ? (EquipmentCatalogue.ResupplySpent(active, captured) ? "0/1" : "1/1") : null
                };
                if (!SDSequencer.CanQueue(pawn, active, kind, out string why)) cmd.Disable(why);
                else if (pawn.Position.Roofed(pawn.Map)) cmd.Disable("Move the operator outside before throwing a signal ball.");
                yield return cmd;
            }
            EagleServiceState service = EagleService.Ensure(active);
            if (service == null) yield break;
            Command_SDStatus rearm = new Command_SDStatus { defaultLabel = service.rearmTick >= 0 ? "Rearming " + SDService.Seconds(service.rearmTick - SDService.Tick) : service.rearmRequested ? "Rearm on return" : "Eagle rearm", defaultDesc = "Return to the destroyer and refill every selected Eagle payload. Rearm takes " + SDService.Seconds(EagleService.RearmTicks) + ". Destroyer service time continues.", icon = ContentFinder<Texture2D>.Get("UI/Rearm", false) ?? Icon(EagleService.SelectedKinds(active).First()), whiteIcon = ContentFinder<Texture2D>.Get("UI/White/Rearm", false) ?? WhiteIcon(EagleService.SelectedKinds(active).First()), frameColor = SDStratagemButton.Hd2IvoryColor, status = () => RearmStatus(service), action = () => { if (!registry.RequestRearm(active, out string reason)) SDService.Reject(reason); } };
            if (!SDService.Capable(pawn)) rearm.Disable("Operator is unable to request Eagle rearm.");
            else if (pawn.Map.Tile != active.tile) rearm.Disable("Destroyer is assigned to another world tile.");
            else if (active.reservation && EagleService.IsEagle(active.preparedKind)) rearm.Disable("Cancel the prepared Eagle call before rearming.");
            else if (service.rearmTick >= 0 || service.rearmRequested) rearm.Disable("Rearm already scheduled.");
            yield return rearm;
        }
        static string SupportDescription(ContractRecord contract, StratagemDef def, Status shown)
        {
            string landing = SentrySupport.IsDefensePod(def.kind) || EquipmentCatalogue.IsEquipment(def.kind)
                ? "Pods breach constructed roofs. Choose a landing cell without natural roofing."
                : "Thick mountain roofs block signal balls.";
#if SD_VANILLA
            string extra = def.kind == StratagemKind.SupportCQC1 ? "\nDirect pod or 500kg impacts can destroy the Flag and trigger an orbital strike at the caller." : "";
#else
            string extra = def.kind == StratagemKind.Precision ? "\nFragments can travel beyond the orange ring."
                : def.kind == StratagemKind.SupportCQC1 ? "\nDirect pod or 500kg impacts can destroy the Flag and trigger an orbital strike at the caller." : "";
#endif
            if (SentrySupport.IsMine(def.kind))
                extra = "\nThe amber ring marks the spread. Keep allies clear. Select a mine to disarm unused devices.";
            if (def.kind == StratagemKind.ShieldRelay)
                extra = "\nThe gold ring shows the field boundary. Pawns inside can shoot out. Enemies can walk inside.";
            if (def.kind == StratagemKind.ClusterBomb)
                extra = "\nThe bomb line crosses the throw direction. Keep friendlies clear of the entire red zone.";
            if (def.kind == StratagemKind.OrbitalNapalm)
                extra = "\n30 incendiary rounds over 22 seconds. Keep clear for up to 45 seconds after the last hit.";
            if (def.kind == StratagemKind.EagleNapalm)
                extra = "\nBurning fuel lasts up to 40 seconds. Rain shortens it and firefoam puts it out.";
            if (def.kind == StratagemKind.EagleGas || def.kind == StratagemKind.OrbitalGas)
                extra = "\nA gas mask protects the wearer. Clouds do not stack. Seek shelter or leave the area.";
            if (def.kind == StratagemKind.OrbitalEMS)
                extra = "\nAffects allies and machines. A roof or high shield can intercept the shell.";
            if (def.kind == StratagemKind.Airburst)
                extra = "\nFour salvos, four seconds apart. Keep clear until the last burst.";
            if (def.kind == StratagemKind.Railcannon)
                extra = "\nThe red ring shows search range. High shields intercept the shot.";
            if (def.kind == StratagemKind.RocketPods)
            {
                extra = "\nRed search ring, orange blast limit. With no lock, rockets strike the signal.";
#if SD_CE
                extra += " Fragments can travel farther.";
#endif
            }
            return Dialog_SDContract.DescriptionText(def) + "\n\n" + SDStratagemButton.HeaderText(shown, false)
                + " · " + contract.ShipLabel + " · " + SDService.Seconds(contract.expiryTick - SDService.Tick) + " service remaining"
                + "\nCode: " + def.DisplayCode
                + (StratagemRegistryV1.HasProvider(def.kind) ? "\nThrow outdoors. " : SmokeStrike.IsSmoke(def.kind)
                    ? "\nThrow outdoors. Smoke affects both sides and blocks sentry tracking. Roofs stop canisters.\n"
                    : "\nFriendly fire. Throw outdoors.\n") + landing + extra;
        }
        static Status RearmStatus(EagleServiceState service)
        {
            int remaining = service.rearmTick < 0 ? 0 : Mathf.Max(0, service.rearmTick - SDService.Tick);
            SDStratagemPhase phase = service.rearmTick >= 0 ? SDStratagemPhase.Cooldown : service.rearmRequested ? SDStratagemPhase.Activating : SDStratagemPhase.Ready;
            return new Status { ready = phase == SDStratagemPhase.Ready, badge = service.rearmRequested ? "ON RETURN" : "READY", remaining = remaining,
                duration = service.rearmTick >= 0 ? EagleService.RearmTicks : 0,
                presentation = new SDStratagemPresentation(phase, service.rearmTick >= 0 ? 1f - Mathf.Clamp01(remaining / (float)EagleService.RearmTicks) : 0f,
                    remaining, service.rearmTick >= 0 ? EagleService.RearmTicks : 0) };
        }
        public static TargetingParameters BeaconTargetParameters() => new TargetingParameters {
            canTargetLocations = true, canTargetPawns = false, canTargetBuildings = true, canTargetItems = false
        };
        public static void BeginTarget(Pawn pawn, ContractRecord c, StratagemKind kind)
        {
            if (!SDSequencer.CanQueue(pawn, c, kind, out string why)) { SDService.Reject(why); return; }
            if (kind != StratagemKind.AbsoluteDemocracy && pawn.Position.Roofed(pawn.Map)) { SDService.Reject("Move the operator outside before throwing a signal ball."); return; }
            TargetingParameters parms = BeaconTargetParameters();
            if (kind == StratagemKind.AbsoluteDemocracy) parms.canTargetBuildings = false;
            Find.Targeter.BeginTargeting(parms, target =>
            {
                Vector3 heading = Heading(pawn, target.Cell);
                if (!ValidateTarget(pawn, kind, target.Cell, heading, out string reason)) { SDService.Reject(reason); return; }
                IssueJob(pawn, c, kind, target.Cell);
            }, highlightAction: target => DrawPreview(pawn, kind, target.Cell), targetValidator: target =>
            {
                // Native Targeter invokes this callback on an attempted left
                // click, before action. A rejection never reaches action, so
                // report here while leaving hover/preview validation silent.
                if (kind == StratagemKind.AbsoluteDemocracy && pawn.Map != Find.CurrentMap) return false;
                bool valid = ValidateTarget(pawn, kind, target.Cell, Heading(pawn, target.Cell), out string reason);
                if (!valid) SDService.Reject(reason);
                return valid;
            },
                caster: pawn, actionWhenFinished: null, mouseAttachment: kind == StratagemKind.AbsoluteDemocracy ? BaseContent.ClearTex : Icon(kind),
                playSoundOnAction: true, onGuiAction: kind == StratagemKind.AbsoluteDemocracy ? FleetAssault.MouseIcon : null, onUpdateAction: null);
        }
        public static Vector3 Heading(Pawn pawn, IntVec3 target)
        {
            Vector3 heading = target.ToVector3Shifted() - pawn.DrawPos; heading.y = 0;
            return heading.sqrMagnitude < .01f ? Vector3.forward : heading.normalized;
        }
        public static void IssueJob(Pawn pawn, ContractRecord c, StratagemKind kind, IntVec3 target)
        {
            if (!SDSequencer.TryEnqueue(pawn, c, kind, target, out string reason)) SDService.Reject(reason);
        }
        public static void StopActiveWeaponVerbs(Pawn pawn)
        {
            // A stance cancellation does not clear Verb.Bursting: equipment verbs tick
            // independently of the current job. Reset only actions already shooting/aiming.
            HashSet<Verb> active = new HashSet<Verb>();
            if (pawn.equipment != null) foreach (Verb verb in pawn.equipment.AllEquipmentVerbs)
                if (verb.Bursting || verb.WarmingUp) active.Add(verb);
            if (pawn.stances?.curStance is Stance_Busy busy && busy.verb != null && (busy.verb.Bursting || busy.verb.WarmingUp)) active.Add(busy.verb);
            foreach (Verb verb in active) verb.Reset();
        }
        public static bool ValidateTarget(Pawn pawn, StratagemKind kind, IntVec3 target, Vector3 heading, out string reason)
        {
            reason = null;
            if (!SDService.Capable(pawn)) reason = "Operator is unable to enter codes.";
            else if (kind == StratagemKind.AbsoluteDemocracy)
            {
                if (!target.InBounds(pawn.Map)) reason = "Mark a cell on the operator's map.";
            }
            else if (pawn.Position.Roofed(pawn.Map)) reason = "Signal balls must be thrown from outdoors; move out from under the roof.";
            else if (!target.InBounds(pawn.Map)) reason = "Target is outside the map.";
            else if (pawn.Position.DistanceTo(target) > ThrowRange) reason = "Signal-ball throw range is 45 cells.";
            else if (!BeaconRoofAllowed(pawn.Map, target)) reason = "A beacon cannot land on thick mountain roofing. Choose an open cell, a thin natural roof or a constructed roof.";
            else if (OrbitalFields.IsOrbital(kind) && !OrbitalFields.Open(pawn.Map, target))
                reason = "Aim the field at open ground. Roofs and walls block the shell.";
            else if (kind == StratagemKind.EagleGas && !EagleGas.HasLanding(pawn.Map, target, heading))
                reason = "No gas canister has a clear landing. Aim at open ground.";
            else if (SmokeStrike.IsSmoke(kind) && !SmokeStrike.HasOpenCenter(pawn.Map, kind, target, heading))
                reason = "No smoke canister has a clear landing. Aim at open ground.";
            else if (SentrySupport.IsDefensePod(kind) && !SentrySupport.ValidateLanding(pawn.Map, target, out reason)) { }
            else if (EquipmentCatalogue.IsEquipment(kind) && !EquipmentSupport.ValidateLanding(pawn.Map, target, out reason)) { }
            else if (kind == StratagemKind.Pelican && !TransportSupport.ValidateLanding(pawn.Map, target, out reason)) { }
            else if (!Thing_SDSignalBall.ClearThrowPath(pawn.Map, pawn.DrawPos, target.ToVector3Shifted(),
                target.Roofed(pawn.Map) || target.GetEdifice(pawn.Map)?.def.Fillage == FillCategory.Full,
                true)) reason = ThrowObstructionReason(pawn, target);
            else if (StratagemRegistryV1.External(kind))
                reason = !StratagemRegistryV1.TryGet(kind, out _) ? "Stratagem registration unavailable."
                    : ExternalCalls.InvalidTarget(kind, pawn.Map, target, heading, -1);
            return reason == null;
        }
        static string ThrowObstructionReason(Pawn pawn, IntVec3 target)
        {
            Vector3 from = pawn.DrawPos, to = target.ToVector3Shifted();
            IntVec3 first = from.ToIntVec3();
            bool roofLanding = target.Roofed(pawn.Map) || target.GetEdifice(pawn.Map)?.def.Fillage == FillCategory.Full;
            foreach (IntVec3 cell in GenSight.PointsOnLineOfSight(first, target))
            {
                if (cell == first || !Thing_SDSignalBall.CellBlocksArc(pawn.Map, cell, from, to, roofLanding, true)) continue;
                RoofDef roof = cell.InBounds(pawn.Map) ? cell.GetRoof(pawn.Map) : null;
                if (roof?.isThickRoof == true) return "Signal-ball arc is blocked by thick mountain roofing between the operator and target. Choose a route clear of thick mountain roofs.";
                return "Signal-ball arc is blocked by a solid obstruction between the operator and target.";
            }
            return "Signal-ball arc is obstructed.";
        }
        // A signal ball can clear or rest on thin roofing, including natural
        // rock. Thick mountain roofing remains an impenetrable obstruction.
        public static bool BeaconRoofAllowed(Map map, IntVec3 cell) => map != null && cell.InBounds(map) && cell.GetRoof(map)?.isThickRoof != true;
        public static List<IntVec3> Footprint(Map map, StratagemKind kind, IntVec3 target, Vector3 heading, bool clip = true)
        {
            List<IntVec3> cells;
            if (StratagemRegistryV1.HasProvider(kind)) cells = ExternalCalls.Footprint(kind, map, target, heading);
            else if (kind == StratagemKind.Pelican) cells = CellRect.CenteredOn(target, 9, 3).Cells.ToList();
            else if (SentrySupport.IsDefensePod(kind)) cells = SentrySupport.Footprint(target).Cells.ToList();
            else if (EquipmentCatalogue.IsEquipment(kind)) cells = EquipmentSupport.Footprint(target).Cells.ToList();
            else if (OrbitalFields.IsOrbital(kind)) return OrbitalFields.Footprint(map, target, StratagemDef.For(kind).footprintRadius, clip);
            else if (SmokeStrike.IsSmoke(kind)) return SmokeStrike.Footprint(map, kind, target, heading, clip);
            else if (kind == StratagemKind.EagleNapalm) return MapComponent_SDNapalm.Preview(map, target, heading, clip);
            else if (kind == StratagemKind.EagleGas) return EagleGas.Preview(map, target, heading, clip);
            else if (kind == StratagemKind.ClusterBomb) return EagleCluster.Preview(map, target, heading, clip);
            else if (kind == StratagemKind.Airstrike) cells = EagleAirstrikes.PreviewCells(map, target, heading).ToList();
            else if (kind == StratagemKind.RocketPods) cells = GenRadial.RadialCellsAround(target, EagleRockets.HazardRadius, true).ToList();
            else if (kind == StratagemKind.Airburst) cells = GenRadial.RadialCellsAround(target, StratagemDef.For(kind).footprintRadius, true).ToList();
            else if (kind == StratagemKind.Railcannon) cells = GenRadial.RadialCellsAround(target, OrbitalRailcannon.Radius, true).ToList();
            else if (OrbitalBarrageProfiles.For(kind) != null) cells = OrbitalBarrageProfiles.PreviewCells(map, kind, target, heading, clip);
            else if (kind == StratagemKind.Strafe)
            {
                Vector3 start = target.ToVector3Shifted(), finish = start + heading * 30f;
                cells = new List<IntVec3>();
                int minx = Mathf.FloorToInt(Math.Min(start.x, finish.x) - 4), maxx = Mathf.CeilToInt(Math.Max(start.x, finish.x) + 4);
                int minz = Mathf.FloorToInt(Math.Min(start.z, finish.z) - 4), maxz = Mathf.CeilToInt(Math.Max(start.z, finish.z) + 4);
                for (int x = minx; x <= maxx; x++) for (int z = minz; z <= maxz; z++)
                {
                    IntVec3 cell = new IntVec3(x, 0, z); Vector3 delta = cell.ToVector3Shifted() - start;
                    float along = Mathf.Clamp(Vector3.Dot(delta, heading), 0, 30);
                    if ((delta - heading * along).sqrMagnitude <= 16) cells.Add(cell);
                }
            }
            else { float radius = kind == StratagemKind.Bomb500 ? Eagle500Bombs.BlastRadius : kind == StratagemKind.Barrage380 ? 44f : kind == StratagemKind.Gatling ? 11.5f : kind == StratagemKind.Laser ? 25f : kind == StratagemKind.Precision ? 7f : 1.5f; cells = GenRadial.RadialCellsAround(target, radius, true).ToList(); }
            return clip ? cells.Where(cell => cell.InBounds(map)).ToList() : cells;
        }
        public static void DrawPreview(Pawn pawn, StratagemKind kind, IntVec3 target)
        {
            if (pawn == null || !pawn.Spawned || pawn.Map != Find.CurrentMap) return;
            if (kind == StratagemKind.AbsoluteDemocracy)
            {
                if (pawn.Map == Find.CurrentMap && target.InBounds(pawn.Map)) FleetAssault.DrawMark(target);
                return;
            }
            GenDraw.DrawRadiusRing(pawn.Position, ThrowRange, new Color(.3f, .8f, 1f));
            if (!target.InBounds(pawn.Map)) return;
            if (kind == StratagemKind.Railcannon)
            {
                GenDraw.DrawRadiusRing(target, OrbitalRailcannon.Radius, Color.red);
                return;
            }
            if (StratagemRegistryV1.HasProvider(kind))
            {
                Vector3 heading = Heading(pawn, target);
                bool valid = ValidateTarget(pawn, kind, target, heading, out _);
                GenDraw.DrawFieldEdges(Footprint(pawn.Map, kind, target, heading),
                    !valid ? Color.red : StratagemRegistryV1.FriendlySignal(kind) ? Color.cyan : new Color(1, .54f, .07f));
                return;
            }
            if (kind != StratagemKind.RocketPods) GenDraw.DrawFieldEdges(Footprint(pawn.Map, kind, target, Heading(pawn, target)), kind == StratagemKind.Activate || kind == StratagemKind.Pelican || SentrySupport.IsDefensePod(kind) || EquipmentCatalogue.IsEquipment(kind) ? Color.cyan : Color.red);
            if (kind == StratagemKind.SentryFlame)
                GenDraw.DrawRadiusRing(target, SDFlameJet.Reach, new Color(.97f, .49f, .16f));
            if (kind == StratagemKind.SentryTesla)
            {
                GenDraw.DrawRadiusRing(target, Building_SDSentry.TeslaRadius, new Color(.63f, .85f, 1f));
                GenDraw.DrawRadiusRing(target, Building_SDSentry.TeslaLimit, new Color(1f, .54f, .22f));
            }
            if (kind == StratagemKind.SentryLaser)
            {
                GenDraw.DrawRadiusRing(target, Building_SDSentry.LaserBlastRadius, new Color(1f, .4f, .09f));
                GenDraw.DrawRadiusRing(target, Building_SDSentry.LaserReach, new Color(1f, .89f, .24f));
            }
            if (SentrySupport.IsMortar(kind))
            {
                GenDraw.DrawRadiusRing(target, Building_SDSentry.MortarDeadZone, new Color(1f, .57f, .13f));
                GenDraw.DrawRadiusRing(target, Building_SDSentry.MortarBlindRange, new Color(.36f, .86f, .53f));
            }
            if (SentrySupport.IsMine(kind))
                GenDraw.DrawRadiusRing(target, Building_SDMineDispenser.Spread, new Color(1f, .65f, .14f));
            if (kind == StratagemKind.ShieldRelay)
                GenDraw.DrawRadiusRing(target, Building_SDShieldRelay.Radius, new Color(1f, .77f, .21f));
            if (kind == StratagemKind.RocketPods)
            {
                GenDraw.DrawRadiusRing(target, EagleRockets.SearchRadius, Color.red);
                GenDraw.DrawRadiusRing(target, EagleRockets.HazardRadius, new Color(1f, .58f, .16f));
            }
            else if (EagleAirstrikes.IsAirstrike(kind))
            {
                Vector3 heading = Heading(pawn, target), side = new Vector3(heading.z, 0, -heading.x);
                Vector3 center = target.ToVector3Shifted();
                float span = kind == StratagemKind.ClusterBomb ? EagleCluster.HalfSpan : kind == StratagemKind.EagleGas ? EagleGas.HalfSpan : 18f;
                Vector3 from = center - side * span, to = center + side * span;
                GenDraw.DrawLineBetween(from, to, SimpleColor.Red);
                GenDraw.DrawLineBetween(to, to - side * 3 + heading * 2, SimpleColor.Red);
                GenDraw.DrawLineBetween(to, to - side * 3 - heading * 2, SimpleColor.Red);
            }
            if (kind == StratagemKind.Bomb500 || kind == StratagemKind.RocketPods)
            {
                Vector3 heading = Heading(pawn, target), side = new Vector3(heading.z, 0, -heading.x);
                Vector3 center = target.ToVector3Shifted(), from = center - heading * 8, to = center + heading * 8;
                GenDraw.DrawLineBetween(from, to, SimpleColor.Red);
                GenDraw.DrawLineBetween(to, to - heading * 3 + side * 2, SimpleColor.Red);
                GenDraw.DrawLineBetween(to, to - heading * 3 - side * 2, SimpleColor.Red);
            }
            if (kind == StratagemKind.BarrageWalking)
            {
                Vector3 heading = OrbitalBarrageProfiles.Heading(Heading(pawn, target));
                Vector3 side = new Vector3(heading.z, 0, -heading.x), from = target.ToVector3Shifted();
                Vector3 to = from + heading * OrbitalBarrageProfiles.Walking.AdvanceDistance;
                GenDraw.DrawLineBetween(from, to, SimpleColor.Red);
                GenDraw.DrawLineBetween(to, to - heading * 5 + side * 3, SimpleColor.Red);
                GenDraw.DrawLineBetween(to, to - heading * 5 - side * 3, SimpleColor.Red);
            }
#if !SD_VANILLA
            if (kind == StratagemKind.Precision) GenDraw.DrawRadiusRing(target, 12f, new Color(1f, .6f, .15f)); // Fragment hazard extends beyond pressure; not a safety boundary.
#endif
#if !SD_VANILLA
            if (kind == StratagemKind.Barrage380) GenDraw.DrawRadiusRing(target, 60f, new Color(1f, .6f, .15f)); // Illustrative wider fragment hazard; never a safe boundary.
#endif
            if (kind == StratagemKind.Laser) GenDraw.DrawFieldEdges(CellRect.CenteredOn(target, 2).Cells.Where(c => c.InBounds(pawn.Map)).ToList(), new Color(1f, .55f, .1f));
        }
    }
    // Native Command still owns input, grouping, hotkeys, labels and tooltips.
    // Only its virtual icon draw and the clear header carry our readiness UI.
    public sealed class Command_SDStatus : Command_Action
    {
        public Func<SDCommands.Status> status;
        public Func<string> stock;
        public Texture whiteIcon;
        public bool formation;
        public Color frameColor = SDStratagemButton.Hd2IvoryColor;
        SDCommands.Status drawingStatus;
        bool drawing, externalLowLight;
        public override string TopRightLabel => stock?.Invoke();
        public override void DrawIcon(Rect rect, Material buttonMat, GizmoRenderParms parms)
        {
            SDCommands.Status current = drawing ? drawingStatus : status?.Invoke();
            Rect art = SDStratagemButton.IconRect(rect, LabelCap, parms.shrunk);
            art.position += new Vector2(iconOffset.x * art.width, iconOffset.y * art.height);
            SDStratagemButton.DrawIcon(art, icon ?? BaseContent.BadTex, current, disabled,
                drawing ? externalLowLight : parms.lowLight, IconDrawColor, iconDrawScale,
                iconProportions, iconTexCoords, iconAngle, whiteIcon, frameColor, formation);
        }
        protected override GizmoResult GizmoOnGUIInt(Rect rect, GizmoRenderParms parms)
        {
            SDCommands.Status current = status?.Invoke();
            drawingStatus = current; externalLowLight = parms.lowLight; drawing = true;
            GizmoResult result;
            try
            {
                result = base.GizmoOnGUIInt(rect, parms);
            }
            finally { drawing = false; drawingStatus = null; }
            if (current != null && !parms.shrunk)
                SDStratagemButton.DrawHeader(rect, current, disabled, TopRightLabel, hotKey);
            return result;
        }
    }
    public sealed class JobDriver_SDEnterCode : JobDriver
    {
        int entryTicks;
        bool released;
        int inputAudioCursor;
        bool entryAudioCompleted;
        Vector3 frozenHeading;
        ContractRecord Contract => SDService.Registry?.GetContract(job.count);
        StratagemKind Kind => (StratagemKind)job.targetB.Cell.x;
        public int CurrentToilDuration => SDSequencer.IsHoldJob(job) ? (SDSequencer.Inspect(pawn).Phase == StratagemPreparationPhase.Handling ? SDSequencer.HandlingTicks : SDSequencer.Inspect(pawn).EntryTicks) : CurToil?.defaultDuration ?? 0;
        public override bool TryMakePreToilReservations(bool errorOnFailed) => SDSequencer.IsHoldJob(job) ? SDSequencer.OwnsHoldJob(pawn, job) : Contract != null && Contract.reservation;
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Values.Look(ref entryTicks, "entryTicks"); Scribe_Values.Look(ref released, "released"); Scribe_Values.Look(ref frozenHeading, "frozenHeading");
            Scribe_Values.Look(ref inputAudioCursor, "inputAudioCursor"); Scribe_Values.Look(ref entryAudioCompleted, "entryAudioCompleted");
        }
        public override string GetReport()
        {
            if (SDSequencer.IsHoldJob(job)) return SDSequencer.Report(pawn);
            if (released) return "Signal ball released.";
            if (!ExternalCalls.Valid(Contract, Kind)) return "Stratagem unavailable.";
            StratagemDef def = StratagemDef.For(Kind);
            if (CurToilIndex >= 2) return "Throwing " + def.label + " signal ball.";
            int complete = entryTicks <= 0 ? 0 : Mathf.Clamp(Mathf.FloorToInt((1f - ticksLeftThisToil / (float)entryTicks) * def.InputCount), 0, def.InputCount);
            return "Entering " + def.label + " code (" + complete + "/" + def.InputCount + "): " + def.DisplayCode;
        }
        protected override IEnumerable<Toil> MakeNewToils()
        {
            if (SDSequencer.IsHoldJob(job))
            {
                this.FailOn(() => !SDService.Capable(pawn) || !SDSequencer.OwnsHoldJob(pawn, job));
                Toil hold = ToilMaker.MakeToil("PrepareStratagemQueue");
                hold.defaultCompleteMode = ToilCompleteMode.Never;
                hold.initAction = () => pawn.pather.StopDead();
                yield return hold;
                yield break;
            }
            this.FailOn(() => !SDService.Capable(pawn) || Contract == null || (!released && (!Contract.reservation || !ExternalCalls.Valid(Contract, Kind))));
            AddFinishAction(_ => { if (!released) SDService.Registry?.ReleaseReservation(Contract, pawn); });
            yield return Toils_General.Do(() =>
            {
                if (entryTicks <= 0) entryTicks = SDService.EntryTicks(pawn, StratagemDef.For(Kind).InputCount);
                frozenHeading = SDCommands.Heading(pawn, job.targetA.Cell);
                SDCommands.StopActiveWeaponVerbs(pawn);
                pawn.pather.StopDead(); pawn.stances.CancelBusyStanceHard(); Effects.PlayCue("CodeStart", pawn.Map, pawn.DrawPos);
            });
            Toil input = Toils_General.Wait(entryTicks > 0 ? entryTicks : SDService.EntryTicks(pawn, StratagemRegistryV1.TryGet(Kind, out var inputDef) ? inputDef.InputCount : 0));
            input.WithProgressBarToilDelay(TargetIndex.A, true, -.5f);
            input.activeSkill = () => SkillDefOf.Shooting;
            input.tickAction = () =>
            {
                pawn.rotationTracker.FaceTarget(job.targetA);
                int due = Mathf.Clamp(Mathf.FloorToInt((1f - ticksLeftThisToil / (float)Mathf.Max(1, entryTicks)) * StratagemDef.For(Kind).InputCount), 0, StratagemDef.For(Kind).InputCount);
                EmitInputAudio(due);
            };
            yield return input;
            Toil handling = Toils_General.Wait(21); handling.WithProgressBarToilDelay(TargetIndex.A);
            handling.AddPreInitAction(() =>
            {
                EmitInputAudio(StratagemDef.For(Kind).InputCount);
                if (!entryAudioCompleted) { entryAudioCompleted = true; BeaconAudio.Activation(pawn); }
            });
            yield return handling;
            yield return Toils_General.Do(() =>
            {
                if (SDService.Registry.CommitRelease(pawn, Contract, Kind, job.targetA.Cell, frozenHeading, out CallRecord call, out string reason)) released = true;
                else { SDService.Reject(reason); EndJobWith(JobCondition.Incompletable); }
            });
        }
        void EmitInputAudio(int due)
        {
            string code = StratagemDef.For(Kind).code ?? "";
            while (inputAudioCursor < due && inputAudioCursor < code.Length)
            {
                char direction = code[inputAudioCursor++];
                Effects.PlayCue(direction == 'U' ? "SD_CodeUp" : direction == 'D' ? "SD_CodeDown" : direction == 'L' ? "SD_CodeLeft" : "SD_CodeRight", pawn.Map, pawn.DrawPos);
            }
        }
    }
}
