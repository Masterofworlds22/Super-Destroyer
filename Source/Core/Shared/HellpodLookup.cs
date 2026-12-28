using System.Collections.Generic;
using Verse;

namespace SuperDestroyer
{
    // Pelican owns the saved field. Core reads it without a reverse assembly
    // reference, including an older completed strike with no UI marker.
    public interface IPersonnelHellpod
    {
        FlagDesecrationRecord FlagJournal { get; }
    }

    public static partial class SentrySupport
    {
        // Remember definitions only. RimWorld maintains the live lists on each
        // map through spawn, despawn, destruction and loading. Include extra
        // definitions using our classes, even when their defNames differ.
        sealed class PodDefs
        {
            internal readonly List<ThingDef> sentries = new(), pods = new(), lids = new(), balls = new(), personnel = new();
            internal readonly int count = DefDatabase<ThingDef>.DefCount;

            internal PodDefs()
            {
                foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
                {
                    var type = def.thingClass;
                    if (type == typeof(Building_SDSentry)) sentries.Add(def);
                    else if (type == typeof(Thing_SDSentryDelivery)) pods.Add(def);
                    else if (type == typeof(Thing_SDHellpodLid)) lids.Add(def);
                    else if (type == typeof(Thing_SDSignalBall)) balls.Add(def);
                    else if (typeof(IPersonnelHellpod).IsAssignableFrom(type)) personnel.Add(def);
                }
            }
        }

        // Refresh on game replacement too, even for a definition reload with
        // the same total count. This is a pure data operation on the load path.
        internal static void RefreshPodDefs() => defs = new PodDefs();
        static PodDefs defs;
        static PodDefs Definitions => defs != null && defs.count == DefDatabase<ThingDef>.DefCount
            ? defs : (defs = new PodDefs());

        public static IEnumerable<Building_SDSentry> SentriesFor(Map map)
        {
            if (map?.listerThings == null) yield break;
            foreach (var def in Definitions.sentries)
                foreach (var item in map.listerThings.ThingsOfDef(def))
                    if (item is Building_SDSentry sentry && !sentry.Destroyed) yield return sentry;
        }

        public static IEnumerable<Thing> PersonnelOn(Map map)
        {
            if (map?.listerThings == null) yield break;
            foreach (var def in Definitions.personnel)
                foreach (var item in map.listerThings.ThingsOfDef(def))
                    if (!item.Destroyed) yield return item;
        }

        // Keep the hot lookups free of LINQ delegates and iterator allocations.
        public static Building_SDSentry SentryFor(CallRecord call)
            => call == null ? null : FindSentry(call.map, call.id);

        internal static Building_SDSentry FindSentry(Map map, int callId)
        {
            if (map?.listerThings == null) return null;
            foreach (var def in Definitions.sentries)
                foreach (var item in map.listerThings.ThingsOfDef(def))
                    if (item is Building_SDSentry s && s.callId == callId && !s.Destroyed) return s;
            return null;
        }

        public static Thing_SDSentryDelivery DeliveryFor(CallRecord call)
        {
            if (call?.map?.listerThings == null) return null;
            foreach (var def in Definitions.pods)
                foreach (var item in call.map.listerThings.ThingsOfDef(def))
                    if (item is Thing_SDSentryDelivery p && p.callId == call.id && !p.Destroyed) return p;
            return null;
        }

        public static Thing_SDHellpodLid LidFor(Map map, int callId)
        {
            if (map?.listerThings == null) return null;
            foreach (var def in Definitions.lids)
                foreach (var item in map.listerThings.ThingsOfDef(def))
                    if (item is Thing_SDHellpodLid l && l.callId == callId && !l.Destroyed) return l;
            return null;
        }

        internal static Thing_SDSignalBall SignalFor(Map map, int callId)
        {
            if (map?.listerThings == null) return null;
            foreach (var def in Definitions.balls)
                foreach (var item in map.listerThings.ThingsOfDef(def))
                    if (item is Thing_SDSignalBall b && b.callId == callId && !b.Destroyed) return b;
            return null;
        }
    }
}
