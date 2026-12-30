using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace SuperDestroyer
{
    // One aircraft belongs to one paid contract. Only its selected Eagle kinds
    // have ammunition; the common sortie/rearm clocks are saved independently.
    public sealed class EagleServiceState : IExposable
    {
        public int version = 1;
        public Dictionary<StratagemKind, int> stocks = new Dictionary<StratagemKind, int>();
        List<StratagemKind> stockKeys;
        List<int> stockValues;
        public StratagemKind sortieKind;
        public int sortieCallId = -1;
        public int returnTick = -1, rearmTick = -1;
        public bool rearmRequested;

        public void ExposeData()
        {
            Scribe_Values.Look(ref version, "version", 1);
            Scribe_Collections.Look(ref stocks, "stocks", LookMode.Value, LookMode.Value, ref stockKeys, ref stockValues);
            Scribe_Values.Look(ref sortieKind, "sortieKind");
            Scribe_Values.Look(ref sortieCallId, "sortieCallId", -1);
            Scribe_Values.Look(ref returnTick, "returnTick", -1);
            Scribe_Values.Look(ref rearmTick, "rearmTick", -1);
            Scribe_Values.Look(ref rearmRequested, "rearmRequested");
            if (Scribe.mode == LoadSaveMode.PostLoadInit) stocks = stocks ?? new Dictionary<StratagemKind, int>();
        }
    }

    public static class EagleService
    {
        public const int RearmTicks = 5400;
        public static bool IsEagle(StratagemKind kind) => kind == StratagemKind.Strafe || EagleAirstrikes.IsAirstrike(kind) || kind == StratagemKind.Bomb500;
        public static int MaximumStock(StratagemKind kind) => kind == StratagemKind.Strafe || kind == StratagemKind.ClusterBomb ? 5 : EagleAirstrikes.IsAirstrike(kind) ? 3 : kind == StratagemKind.Bomb500 ? 2 : 0;
        public static int ReturnTicks(StratagemKind kind) => EagleAirstrikes.IsAirstrike(kind) || kind == StratagemKind.Bomb500 ? 900 : kind == StratagemKind.Strafe ? 660 : 0;
        public static IEnumerable<StratagemKind> SelectedKinds(ContractRecord c)
            => c?.loadout?.Where(IsEagle).Distinct() ?? Enumerable.Empty<StratagemKind>();
        public static bool HasSelected(ContractRecord c) => SelectedKinds(c).Any();

        public static void InitializeNew(ContractRecord c)
        {
            if (!HasSelected(c)) { c.eagle = null; return; }
            c.eagle = new EagleServiceState();
            foreach (StratagemKind kind in SelectedKinds(c)) c.eagle.stocks[kind] = MaximumStock(kind);
            MirrorLegacy(c);
        }

        public static EagleServiceState Ensure(ContractRecord c)
        {
            if (!HasSelected(c)) return null;
            if (c.eagle == null)
            {
                // Absent state means an old save, not a fresh purchase. Preserve
                // exactly its paid Strafe remainder and clocks, including zero.
                c.eagle = new EagleServiceState();
                foreach (StratagemKind kind in SelectedKinds(c))
                    c.eagle.stocks[kind] = kind == StratagemKind.Strafe ? c.eagleStock : 0;
                c.eagle.returnTick = c.eagleReturnTick;
                c.eagle.rearmTick = c.eagleRearmTick;
                c.eagle.rearmRequested = c.eagleRearmRequested;
                c.eagle.sortieKind = c.eagleReturnTick >= 0 ? StratagemKind.Strafe : StratagemKind.Activate;
            }
            c.eagle.stocks = c.eagle.stocks ?? new Dictionary<StratagemKind, int>();
            MirrorLegacy(c);
            return c.eagle;
        }

        // These old fields remain readable for old diagnostics and save tooling.
        // Once a service exists, it is the only authority for gameplay changes.
        static void MirrorLegacy(ContractRecord c)
        {
            if (c?.eagle == null) return;
            c.eagleStock = c.eagle.stocks.TryGetValue(StratagemKind.Strafe, out int stock) ? stock : 0;
            c.eagleReturnTick = c.eagle.returnTick;
            c.eagleRearmTick = c.eagle.rearmTick;
            c.eagleRearmRequested = c.eagle.rearmRequested;
        }

        public static int Stock(ContractRecord c, StratagemKind kind)
        {
            EagleServiceState service = Ensure(c);
            return service != null && SelectedKinds(c).Contains(kind) && service.stocks.TryGetValue(kind, out int stock) ? stock : 0;
        }
        public static bool HasLiveAirstrike(ContractRecord c)
            => c?.eagle != null && EagleAirstrikes.IsAirstrike(c.eagle.sortieKind) && EagleAirstrikes.HasLivePayloadForContract(c.id, true);
        public static bool HasLivePayload(ContractRecord c)
            => HasLiveAirstrike(c) || c?.eagle?.sortieKind == StratagemKind.Bomb500 && Eagle500Bombs.HasLivePayloadForContract(c.id, true);
        public static bool OnSortie(ContractRecord c)
        {
            EagleServiceState service = Ensure(c);
            return service != null && (service.returnTick >= 0 || HasLivePayload(c));
        }
        static bool AllSelectedEmpty(ContractRecord c)
        {
            StratagemKind[] selected = SelectedKinds(c).ToArray();
            return selected.Length > 0 && selected.All(kind => Stock(c, kind) <= 0);
        }

        public static bool CallAllowed(ContractRecord c, StratagemKind kind, out string reason)
        {
            reason = null;
            EagleServiceState service = Ensure(c);
            if (service == null || !SelectedKinds(c).Contains(kind)) reason = "Stratagem is not in this contract.";
            else if (service.rearmTick >= 0) reason = "Eagle rearming: " + SDService.Seconds(service.rearmTick - SDService.Tick) + ".";
            else if (OnSortie(c)) reason = HasLivePayload(c) && SDService.Tick >= service.returnTick ? "Eagle is completing its " + SDCommands.ShortLabel(service.sortieKind) + " payload." : "Eagle on sortie: " + SDService.Seconds(service.returnTick - SDService.Tick) + ".";
            else if (service.rearmRequested) reason = "Eagle awaiting rearm.";
            else if (Stock(c, kind) <= 0) reason = "No " + SDCommands.ShortLabel(kind) + " calls remain before rearm.";
            return reason == null;
        }

        // Caller must successfully spawn the committed physical signal ball first.
        public static void CommitRelease(ContractRecord c, StratagemKind kind, int callId, int now)
        {
            EagleServiceState service = Ensure(c);
            service.stocks[kind] = Stock(c, kind) - 1;
            service.sortieKind = kind; service.sortieCallId = callId;
            service.returnTick = now + ReturnTicks(kind);
            if (AllSelectedEmpty(c)) service.rearmRequested = true;
            MirrorLegacy(c);
        }

        public static bool RequestRearm(ContractRecord c, out string reason)
        {
            reason = null;
            EagleServiceState service = Ensure(c);
            if (service == null) reason = "This contract does not include Eagle support.";
            else if (c.reservation && IsEagle(c.preparedKind)) reason = "Cancel the prepared Eagle call before rearming.";
            else if (service.rearmRequested || service.rearmTick >= 0) reason = "Eagle rearm is already scheduled.";
            if (reason != null) return false;
            service.rearmRequested = true;
            if (!OnSortie(c)) StartRearm(c, SDService.Tick);
            MirrorLegacy(c);
            return true;
        }
        static void StartRearm(ContractRecord c, int now)
        {
            c.eagle.rearmTick = now + RearmTicks;
            c.eagle.rearmRequested = false;
        }

        public static void Tick(ContractRecord c, int now)
        {
            EagleServiceState service = Ensure(c);
            if (service == null) return;
            if (service.returnTick >= 0 && now >= service.returnTick && !HasLivePayload(c))
            {
                service.returnTick = -1; service.sortieKind = StratagemKind.Activate; service.sortieCallId = -1;
            }
            if (!OnSortie(c) && service.rearmTick < 0 && (service.rearmRequested || AllSelectedEmpty(c))) StartRearm(c, now);
            if (service.rearmTick >= 0 && now >= service.rearmTick)
            {
                service.rearmTick = -1; service.rearmRequested = false;
                foreach (StratagemKind kind in SelectedKinds(c)) service.stocks[kind] = MaximumStock(kind);
                Messages.Message("Eagle ready: " + string.Join(", ", SelectedKinds(c).Select(kind => MaximumStock(kind) + " " + SDCommands.ShortLabel(kind) + " calls").ToArray()) + ".", c.owner, MessageTypeDefOf.PositiveEvent, false);
            }
            MirrorLegacy(c);
        }
    }
}
