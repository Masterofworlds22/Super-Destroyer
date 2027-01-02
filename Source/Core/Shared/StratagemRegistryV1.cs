using System;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace SuperDestroyer
{
    [StaticConstructorOnStartup]
    internal static class StratagemRegistryStartup
    {
        static StratagemRegistryStartup() => StratagemRegistryV1.TryGet(StratagemKind.Activate, out _);
    }

    public static class StratagemRegistryV1
    {
        public const int FirstExternalId = 1000;
        const string Vehicles = "mow.seafvehicles.patriot";
        // Only these pairs can safely recover identities from pre-registry saves.
        // The vehicle mod resolves earlier ambiguous numeric tokens before Scribe.
        internal static string LegacyKey(StratagemKind kind) => (int)kind switch
        {
            45 => Vehicles + ":SEAF_EXO45_Deployment",
            20001 => Vehicles + ":SEAF_EXO49_Deployment",
            20002 => Vehicles + ":SEAF_EXO51_Deployment",
            20003 => Vehicles + ":SEAF_EXO55_Deployment",
            _ => null
        };
        static readonly HashSet<StratagemKind> builtIn = new(Enum.GetValues<StratagemKind>());
        static readonly Dictionary<StratagemKind, StratagemDef> definitions = new();
        static readonly Dictionary<StratagemKind, StratagemProviderV1> providers = new();
        static readonly Dictionary<StratagemKind, string> owners = new();
        // A Mod constructor may probe for API support before XML even exists.
        // Never cache that partial view. Build at most once after play data loads.
        static readonly Lazy<StratagemKind[]> registered = new(Build);
        public static bool IsReady => PlayDataLoader.Loaded && registered.Value != null;

        static StratagemKind[] Build()
        {
            var loaded = DefDatabase<StratagemDef>.AllDefsListForReading;
            // Def.Equals compares the name hash. Two packs using the same name
            // must remain distinct here, even if DefDatabase replaced one.
            var declared = LoadedModManager.RunningModsListForReading.SelectMany(m => m.AllDefs.OfType<StratagemDef>())
                .Concat(loaded).Distinct<StratagemDef>(ReferenceEqualityComparer.Instance).ToList();

            var conflicts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in declared.GroupBy(d => d.defName, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                conflicts.Add(group.Key);
                Conflict("defName " + group.Key, group);
            }
            foreach (var group in declared.GroupBy(d => d.kind).OrderBy(g => (int)g.Key))
            {
                int id = (int)group.Key;
                if (group.Count() > 1) Conflict("ID " + id, group);
                if (builtIn.Contains(group.Key))
                {
                    var core = group.Where(d => ReferenceEquals(d.modContentPack, SDMod.Content)).ToArray();
                    if (core.Length == 1) definitions.Add(group.Key, core[0]);
                    else Reject(group.First(), "expected exactly one owning Super Destroyer definition");
                    continue;
                }
                if (group.Count() != 1) continue;
                var def = group.First();
                if (conflicts.Contains(def.defName)) continue;
                var handlers = def.modExtensions?.OfType<StratagemProviderV1>().ToArray() ?? Array.Empty<StratagemProviderV1>();
                string owner = Owner(def);
                if (id < FirstExternalId && id != 45)
                    Reject(def, "IDs below 1000 are reserved for Super Destroyer and the original EXO-45");
                else if (owner == null || string.IsNullOrWhiteSpace(def.defName))
                    Reject(def, "a named, package-owned StratagemDef is required");
                else if ((id == 45 || id >= 20000 && id <= 20999) && owner != Vehicles)
                    Reject(def, "reserved for " + Vehicles);
                else if (LegacyKey(group.Key) is string assigned && assigned != owner + ":" + def.defName)
                    Reject(def, "permanently assigned to " + assigned);
                else if (handlers.Length > 1)
                    Reject(def, "only one StratagemProviderV1 can own a definition");
                else if (handlers.Length == 1 && Invalid(def, handlers[0]) is string why)
                    Reject(def, why);
                else
                {
                    definitions.Add(group.Key, def);
                    owners.Add(group.Key, owner + ":" + def.defName);
                    // A plain def still needs the old companion's catalogue
                    // and effect hooks. Never sell an XML-only placeholder.
                    if (handlers.Length == 1) providers.Add(group.Key, handlers[0]);
                }
            }
            return providers.Keys.OrderBy(kind => (int)kind).ToArray();
        }

        static string Owner(StratagemDef def) => def.modContentPack?.PackageIdPlayerFacing?.ToLowerInvariant();
        static string Describe(StratagemDef def) => $"{Owner(def) ?? "<unknown>"}:{def.defName} ({def.label}, ID {(int)def.kind})";
        static void Conflict(string key, IEnumerable<StratagemDef> defs)
            => Log.Warning("[SuperDestroyer] Conflicting stratagem " + key + ": "
                + string.Join(" and ", defs.Select(Describe).OrderBy(x => x, StringComparer.Ordinal))
                + ". Conflicting external entries disabled. Core IDs are protected. Update the companions or correct their allocations.");
        static void Reject(StratagemDef def, string reason) =>
            Log.Warning("[SuperDestroyer] Rejected " + Describe(def) + ": " + reason + ".");
        static string Invalid(StratagemDef def, StratagemProviderV1 handler)
        {
            if (handler.group is not (SDLoadoutCategory.Supply or SDLoadoutCategory.Defensive or SDLoadoutCategory.Offensive))
                return "choose Supply, Defensive or Offensive";
            if (string.IsNullOrWhiteSpace(def.label) || string.IsNullOrWhiteSpace(def.iconPath) || string.IsNullOrWhiteSpace(def.role))
                return "supply label, role and iconPath";
            if (def.code.NullOrEmpty() || def.code.Any(c => !"UDLR".Contains(c))) return "use a nonempty UDLR code";
            if (def.inclusionCost <= 0 || def.cooldownTicks < 0 || def.callInTicks < 0 || def.effectTicks < 1)
                return "use a positive base price and duration, and nonnegative call-in and cooldown";
            if ((long)def.callInTicks + def.effectTicks > int.MaxValue)
                return "the call-in and effect durations exceed the tick counter";
            if (!(def.footprintRadius >= 0 && def.footprintRadius <= GenRadial.MaxRadialPatternRadius))
                return "footprint radius is outside the radial grid";
            return null;
        }

        public static bool TryGet(StratagemKind kind, out StratagemDef def)
        {
            def = null;
            return IsReady && definitions.TryGetValue(kind, out def);
        }
        public static bool HasProvider(StratagemKind kind) => IsReady && providers.ContainsKey(kind);
        internal static StratagemProviderV1 Provider(StratagemKind kind) => IsReady && providers.TryGetValue(kind, out var p) ? p : null;
        internal static bool FriendlySignal(StratagemKind kind) => Provider(kind)?.group is SDLoadoutCategory.Supply or SDLoadoutCategory.Defensive;
        internal static IEnumerable<StratagemKind> Catalogue(IReadOnlyList<StratagemKind> legacy)
            => !IsReady ? Array.Empty<StratagemKind>() : registered.Value.Length == 0 ? legacy : legacy.Concat(registered.Value).Distinct();
        internal static bool Supports(IReadOnlyList<StratagemKind> legacy, StratagemKind kind)
            => IsReady && definitions.ContainsKey(kind) && (providers.ContainsKey(kind) || legacy.Contains(kind));
        internal static bool External(StratagemKind kind) => !builtIn.Contains(kind);
        internal static string Key(StratagemKind kind) => IsReady && owners.TryGetValue(kind, out string key) ? key : null;
    }
}
