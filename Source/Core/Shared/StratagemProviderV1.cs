using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // One stateless extension on the companion's own StratagemDef is the registration.
    // Saved values belong to the contract, the call or a companion-owned map component.
    public abstract class StratagemProviderV1 : DefModExtension
    {
        public SDLoadoutCategory group = SDLoadoutCategory.Supply;
        public string shortLabel;
        public bool oncePerHire;

        // Return null to allow. These queries can run repeatedly during UI and validation.
        public virtual string Unavailable(Pawn pawn, ContractRecord contract) => null;
        public virtual string InvalidTarget(Map map, IntVec3 cell, Vector3 heading, int callId) => null;
        public virtual IEnumerable<IntVec3> Footprint(Map map, IntVec3 cell, Vector3 heading) => null;

        // Inbound starts at physical contact. Deploy runs exactly once at startTick.
        // Tick and Draw receive Beacon or Effect. No replay of earlier events on load.
        public virtual void OnBeacon(CallRecord call) { }
        public abstract bool Deploy(CallRecord call, out string reason);
        public virtual void Tick(CallRecord call) { }
        public virtual void Draw(CallRecord call) { }
    }
}
