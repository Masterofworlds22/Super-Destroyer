using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    // Rollback metadata only: original contracts remain the sole owners of
    // paid loadouts, ammo, charges, cooldowns and persistent ship identity.
    public sealed class ConceptActiveContractSnapshot : IExposable
    {
        public int id, tile, slot, operational, expiry, arrival, departure;
        public Map map;
        public ContractState state;
        public bool arrivalAnnounced, warningAnnounced, departureAnnounced;
        public static ConceptActiveContractSnapshot Capture(ContractRecord c) => new ConceptActiveContractSnapshot {
            id=c.id, map=c.map, tile=c.tile, slot=c.orbitSlot, state=c.state,
            operational=c.operationalTick, expiry=c.expiryTick, arrival=c.arrivalTick, departure=c.departureTick,
            arrivalAnnounced=c.arrivalAnnounced, warningAnnounced=c.warningAnnounced, departureAnnounced=c.departureAnnounced };
        public void Restore(ContractRecord c)
        {
            if(c==null)return;
            c.map=map;c.tile=tile;c.orbitSlot=slot;c.state=state;c.operationalTick=operational;
            c.expiryTick=expiry;c.arrivalTick=arrival;c.departureTick=departure;c.reservation=false;
            c.arrivalAnnounced=arrivalAnnounced;c.warningAnnounced=warningAnnounced;c.departureAnnounced=departureAnnounced;
        }
        public void ExposeData()
        {
            Scribe_Values.Look(ref id,"id");Scribe_References.Look(ref map,"map");
            Scribe_Values.Look(ref tile,"tile");Scribe_Values.Look(ref slot,"slot");Scribe_Values.Look(ref state,"state");
            Scribe_Values.Look(ref operational,"operational");Scribe_Values.Look(ref expiry,"expiry");
            Scribe_Values.Look(ref arrival,"arrival");Scribe_Values.Look(ref departure,"departure");
            Scribe_Values.Look(ref arrivalAnnounced,"arrivalAnnounced");Scribe_Values.Look(ref warningAnnounced,"warningAnnounced");
            Scribe_Values.Look(ref departureAnnounced,"departureAnnounced");
        }
    }

    public sealed partial class GameComponent_ConceptContracts
    {
        public List<int> activeEscortIds=new List<int>();
        public List<ConceptActiveContractSnapshot> originalActiveContracts=new List<ConceptActiveContractSnapshot>();
        public List<ConceptTransportShip> homeFleet=new List<ConceptTransportShip>();
        internal ConceptTransportShip MainHomeShip(Map map)
            => homeFleet.FirstOrDefault(v=>v!=null&&v.id==mainId&&v.map==map);
        void ExposeActiveFleet()
        {
            Scribe_Collections.Look(ref activeEscortIds,"activeEscortIds",LookMode.Value);
            Scribe_Collections.Look(ref originalActiveContracts,"originalActiveContracts",LookMode.Deep);
            Scribe_Collections.Look(ref homeFleet,"physicalHomeFleet",LookMode.Deep);
            if(Scribe.mode==LoadSaveMode.PostLoadInit)
            {
                activeEscortIds=activeEscortIds??new List<int>();
                originalActiveContracts=originalActiveContracts??new List<ConceptActiveContractSnapshot>();
                homeFleet=homeFleet??new List<ConceptTransportShip>();
                // Older return saves can contain a cosmetic copy of every
                // escort. Retain the main ship's saved pose and clocks only;
                // real contracts and expedition coast-out proxies are untouched.
                if(returning||homePresentation)homeFleet.RemoveAll(v=>v==null||v.id!=mainId);
            }
        }
    }

    public static partial class ConceptContracts
    {
        public static bool ConventionalArrival(int id) => id==State?.mainId || State?.activeEscortIds.Contains(id)==true;
        static List<int> SelectEscortIds(Pawn caller,IEnumerable<Pawn> crew,Map source,out List<int> activeIds,out string reason)
        {
            reason=null;activeIds=new List<int>();var ids=new List<int>();var registry=SDService.Registry;
            foreach(Pawn pawn in crew.Where(p=>p!=caller).Distinct())
            {
                ContractRecord active=registry.Active(pawn);
                if(active!=null)
                {
                    if(active.state!=ContractState.Operational || active.map!=source || SDService.Tick>=active.expiryTick)
                    {reason=pawn.LabelShortCap+" needs an operational destroyer on the pickup map before travelling.";return null;}
                    if(active.reservation)
                    {reason="Cancel "+pawn.LabelShortCap+"'s prepared support call before launching.";return null;}
                    if(LiveCall(active.id))
                    {reason="Wait for "+pawn.LabelShortCap+"'s committed support to finish before launching.";return null;}
                    ids.Add(active.id);activeIds.Add(active.id);continue;
                }
                List<ContractRecord> queue=registry.Queued(pawn).Where(c => !c.Legendary).ToList();
                if(queue.Count>1)
                {reason=pawn.LabelShortCap+" has more than one queued contract; leave a single unambiguous escort contract.";return null;}
                if(queue.Count==1)ids.Add(queue[0].id);
            }
            return ids;
        }
        static void CaptureActiveFleet(ContractRecord main,IEnumerable<int> activeIds)
        {
            var s=State;s.activeEscortIds=activeIds.Distinct().ToList();s.originalActiveContracts.Clear();s.homeFleet.Clear();
            foreach(int id in new[]{main.id}.Concat(s.activeEscortIds))
            {
                ContractRecord c=SDService.Registry.GetContract(id);
                if(c!=null)s.originalActiveContracts.Add(ConceptActiveContractSnapshot.Capture(c));
            }
        }
        static void SuspendActiveFleet()
        {
            foreach(ConceptActiveContractSnapshot saved in State.originalActiveContracts)
            {
                ContractRecord c=SDService.Registry.GetContract(saved.id);if(c==null)continue;
                c.state=ContractState.Incoming;c.reservation=false;
            }
        }
        static void RouteActiveFleet(int tile)
        {
            foreach(int id in new[]{State.mainId}.Concat(State.activeEscortIds))
            {ContractRecord c=SDService.Registry.GetContract(id);if(c!=null)c.tile=tile;}
        }
        static void SnapshotHomeFleet(Map pickup)
        {
            var s=State;s.homeFleet.Clear();if(s.home==null)return;
            var cohort=new[]{s.mainId}.Select(SDService.Registry.GetContract)
                .Where(c=>c?.map==pickup&&c.state==ContractState.Operational&&Effects.ShipVisible(c)).ToList();
            var own=new HashSet<int>(cohort.Select(c=>c.id));
            var residents=SDService.Registry.contracts.Where(c=>!own.Contains(c.id)&&c.map==s.home&&Effects.ShipVisible(c))
                .Select(c=>Effects.ShipCenter(c,s.home).Yto0()).ToArray();
            Vector3[] formation=residents.Length>0?PlanHomeFleetPositions(s.home,residents,cohort.Count):null;
            var slots=new HashSet<int>();
            foreach(ContractRecord c in cohort)
            {
                int id=c.id;
                int preferred=id==s.mainId?0:c.orbitSlot;
                int slot=preferred>=0&&preferred<4&&!slots.Contains(preferred)?preferred:Enumerable.Range(0,4).First(i=>!slots.Contains(i));
                slots.Add(slot);
                s.homeFleet.Add(new ConceptTransportShip {id=c.id,owner=c.owner,shipName=c.shipName,map=s.home,
                    slot=slot,operationalTick=c.operationalTick,arrivalTick=-1,
                    start=formation!=null?formation[s.homeFleet.Count]:id==s.mainId?s.home.Center.ToVector3Shifted():Effects.OrbitSource(s.home,slot),
                    forward=Effects.OrbitForward(slot)});
            }
        }
        public static Vector3[] PlanHomeFleetPositions(Map home,IReadOnlyList<Vector3> occupied,int count)
        {
            if(count<=0)return new Vector3[0];
            // Cosmetic slots hold no gameplay capacity. A busy home gets a
            // bounded separated formation rather than overlapping resident hulls.
            float spacing=ShipPresentation.HullSize+8f,half=ShipPresentation.HullSize*.5f;
            var candidates=new List<Vector3>{home.Center.ToVector3Shifted().Yto0()};
            for(int ring=1;ring<=4;ring++)for(int z=-ring;z<=ring;z++)for(int x=-ring;x<=ring;x++)
                if(Mathf.Abs(x)==ring||Mathf.Abs(z)==ring)candidates.Add(home.Center.ToVector3Shifted().Yto0()+new Vector3(x*spacing,0,z*spacing));
            var selected=new List<Vector3>();
            foreach(Vector3 point in candidates.OrderBy(v=>v.x<half||v.z<half||v.x>home.Size.x-half||v.z>home.Size.z-half?1:0))
            {
                if(occupied.Concat(selected).Any(v=>(v.Yto0()-point).sqrMagnitude<spacing*spacing))continue;
                selected.Add(point);if(selected.Count==count)break;
            }
            return selected.ToArray();
        }
        static void BeginHomeFleetArrival()
        {
            var s=State;
            s.homeFleet.RemoveAll(v=>v==null||v.id!=s.mainId);
            if(s.homeFleet.Count==0||s.homeFleet.All(v=>v.arrivalTick>=0))return;
            // New home hires can arrive during world travel. Revalidate once at
            // actual admission, then save these targets unchanged through ingress.
            var own=new HashSet<int>(s.homeFleet.Select(v=>v.id));
            var residents=SDService.Registry.contracts.Where(c=>!own.Contains(c.id)&&c.map==s.home&&Effects.ShipVisible(c))
                .Select(c=>Effects.ShipCenter(c,s.home).Yto0()).ToArray();
            if(residents.Length>0)
            {
                Vector3[] formation=PlanHomeFleetPositions(s.home,residents,s.homeFleet.Count);
                for(int i=0;i<s.homeFleet.Count;i++)s.homeFleet[i].start=formation[i];
            }
            foreach(ConceptTransportShip ship in s.homeFleet)if(ship.arrivalTick<0)ship.arrivalTick=s.returnEntryTick;
        }
        static bool TryHomeFleetCenter(ContractRecord c,Map map,out Vector3 center)
        {
            var s=State;ConceptTransportShip ship=s?.homePresentation==true&&map==s.home&&c.id==s.mainId
                ?s.MainHomeShip(map):null;
            center=ship?.Center??Vector3.zero;return ship!=null;
        }
    }
}
