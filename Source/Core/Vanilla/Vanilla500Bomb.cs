using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed class SDEagle500Bomb : Projectile_Explosive, ISDOrbitalVisual
    {
        SDProjectileVisual visual;
        public EagleBombBallistics ballistics;
        public int contractId, fuseTicks = Eagle500Bombs.FuseTicks, contactTick = -1, detonationTick = -1;
        public int flightTicks = Eagle500Bombs.FlightTicks, fragmentSeed;
        public float initialSpeed, gravityPerHeight = 5.6f;
        public bool scheduled, contactCommitted, detonationCommitted, contactCrushCommitted;
        public int contactCrushTick = -1, contactCrushFailures;
        public List<int> contactCrushedPawnIds = new List<int>(), contactCrushedBuildingIds = new List<int>();
        public Vector3 contactPosition;
        bool fragmentBurstCommitted;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        public int RemainingTicks => Math.Max(0, ticksToImpact);
        public int InitialTicks => Math.Max(1, flightTicks);
        public bool FragmentsCommitted => fragmentBurstCommitted;
        protected override int MaxTickIntervalRate => 1;
        public float HeightFraction
        {
            get
            {
                float h = Mathf.Max(1f, visual?.initialHeight ?? Eagle500Bombs.BaseLaunchHeight), age = InitialTicks - RemainingTicks;
                return Mathf.Clamp01((h - initialSpeed * age / 60f - gravityPerHeight * age * (age + 1f) / 7200f) / h);
            }
        }
        public override Vector3 ExactPosition => contactCommitted ? contactPosition.WithY(def.Altitude)
            : Vector3.Lerp(origin, destination, 1f - HeightFraction).WithY(def.Altitude);
        public override void Launch(Thing launcher, Vector3 origin, LocalTargetInfo usedTarget, LocalTargetInfo intendedTarget,
            ProjectileHitFlags hitFlags, bool preventFriendlyFire = false, Thing equipment = null, ThingDef targetCoverDef = null)
        {
            base.Launch(launcher, origin, usedTarget, intendedTarget, hitFlags, preventFriendlyFire, equipment, targetCoverDef);
            destination = visual?.destination ?? destination; ticksToImpact = InitialTicks; lifetime = InitialTicks;
        }
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Deep.Look(ref visual, "sdOrbitalVisual"); Scribe_Deep.Look(ref ballistics, "sd500Ballistics");
            Scribe_Values.Look(ref contractId, "sd500ContractId"); Scribe_Values.Look(ref scheduled, "sd500Scheduled");
            Scribe_Values.Look(ref fuseTicks, "sd500FuseTicks", Eagle500Bombs.FuseTicks);
            Scribe_Values.Look(ref contactTick, "sd500ContactTick", -1); Scribe_Values.Look(ref detonationTick, "sd500DetonationTick", -1);
            Scribe_Values.Look(ref contactCommitted, "sd500ContactCommitted"); Scribe_Values.Look(ref detonationCommitted, "sd500DetonationCommitted");
            Scribe_Values.Look(ref contactPosition, "sd500ContactPosition"); Scribe_Values.Look(ref contactCrushCommitted, "sd500ContactCrushCommitted");
            Scribe_Values.Look(ref contactCrushTick, "sd500ContactCrushTick", -1); Scribe_Values.Look(ref contactCrushFailures, "sd500ContactCrushFailures");
            Scribe_Collections.Look(ref contactCrushedPawnIds, "sd500ContactCrushedPawnIds", LookMode.Value);
            Scribe_Collections.Look(ref contactCrushedBuildingIds, "sd500ContactCrushedBuildingIds", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            { contactCrushedPawnIds = contactCrushedPawnIds ?? new List<int>(); contactCrushedBuildingIds = contactCrushedBuildingIds ?? new List<int>(); }
            Scribe_Values.Look(ref flightTicks, "sdVanilla500FlightTicks", Eagle500Bombs.FlightTicks);
            Scribe_Values.Look(ref initialSpeed, "sdVanilla500InitialSpeed"); Scribe_Values.Look(ref gravityPerHeight, "sd500GravityPerHeight", 5.6f);
            Scribe_Values.Look(ref fragmentSeed, "sdVanilla500FragmentSeed"); Scribe_Values.Look(ref fragmentBurstCommitted, "sdVanilla500FragmentsCommitted");
        }
        protected override void TickInterval(int delta)
        {
            if (!contactCommitted) { base.TickInterval(delta); return; }
            if (detonationCommitted) { if (!Destroyed) Destroy(); return; }
            // Native base Impact arms its actual landed/private-fuse state.
            // Do not advance that private counter; the saved absolute deadline
            // remains exact across a during-fuse load and native tick batching.
            if (SDService.Tick >= detonationTick) Explode();
        }
        protected override void ImpactSomething()
        {
            // Native overhead ImpactSomething drops ordinary roofs before its
            // contact callback. Bypass that collapse; retain its thick-roof stop.
            if (Map != null && Position.GetRoof(Map)?.isThickRoof == true) { base.ImpactSomething(); return; }
            Impact(null, false);
        }
        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            if (contactCommitted || detonationCommitted || Destroyed || Map == null) return;
            IntVec3 cell = Position;
            if (blockedByShield || !cell.InBounds(Map) || cell.GetRoof(Map)?.isThickRoof == true)
            { Effects.ShieldOrRoofStops++; Eagle500Bombs.Stopped(this, "native_shield_or_thick_roof"); Destroy(); return; }
            contactPosition = ExactPosition;
            contactCommitted = true; contactTick = SDService.Tick; detonationTick = contactTick + Math.Max(1, fuseTicks);
            CrushContactCell(cell, hitThing);
            // Genuine native arming retains landed and ticksToDetonation in
            // native Scribe. It does not dispatch a blast at this boundary.
            base.Impact(null, false);
            Eagle500Bombs.Contact(this);
        }
        protected override void Explode()
        {
            if (!contactCommitted || detonationCommitted || Destroyed || Map == null || SDService.Tick < detonationTick) return;
            Map map = Map;
            detonationCommitted = true; Eagle500Bombs.CommitDetonation(this); Effects.NativeImpacts++;
            // Retain the legacy save flag; native explosions emit no fragments.
            fragmentBurstCommitted = true;
            var before = new HashSet<int>(map.listerThings.AllThings.OfType<Explosion>().Select(e => e.thingIDNumber));
            try { VanillaBarrageAudio.StopEagle500ContactBody(visual?.callId ?? 0, map); }
            catch (Exception error) { Log.Error("[SuperDestroyer]500kg contact-body stop failed: " + error); }
            using (VanillaBarrageAudio.EnterEagle500Impact(visual?.callId ?? -1, map, thingIDNumber)) base.Explode();
            Explosion explosion = map.listerThings.AllThings.OfType<Explosion>().FirstOrDefault(e => !before.Contains(e.thingIDNumber) && e.projectile == def);
            Eagle500Bombs.Detonated(this, explosion);
        }
        void CrushContactCell(IntVec3 cell,Thing hitThing)
        {
            if(contactCrushCommitted)return;contactCrushCommitted=true;contactCrushTick=SDService.Tick;
            OneTrueFlagSupport.ImpactContext flagImpact=OneTrueFlagSupport.CaptureEagle500Impact(this,Map);
            var victims=cell.GetThingList(Map).Where(t=>t is Pawn||t is Building||OneTrueFlagSupport.IsFlag(t)).ToList();
            if((hitThing is Pawn||hitThing is Building)&&!victims.Contains(hitThing))victims.Add(hitThing);
            foreach(Thing victim in victims.Distinct().OrderBy(t=>t is Pawn?0:1).ThenBy(t=>t.thingIDNumber))
            {
                if(victim==null||victim.Destroyed||!victim.Spawned||victim.Map!=Map||victim is Pawn dead&&dead.Dead)continue;
                // Only the actual contact cell receives LITE's scoped physical
                // loss permit. Explosion and fragments never enter this path.
                if(OneTrueFlagSupport.IsFlag(victim)&&OneTrueFlagSupport.TryCrushEagle500Flag(victim,this,Map,cell,flagImpact))
                {
                    if(victim is Building&&!contactCrushedBuildingIds.Contains(victim.thingIDNumber))contactCrushedBuildingIds.Add(victim.thingIDNumber);
                    continue;
                }
                if(!(victim is Pawn)&&!(victim is Building))
                {contactCrushFailures++;Log.Error("[SuperDestroyer]500kg Flag contact did not destroy original "+victim.thingIDNumber);continue;}
                List<int> journal=victim is Pawn?contactCrushedPawnIds:contactCrushedBuildingIds;
                if(journal.Contains(victim.thingIDNumber))continue;journal.Add(victim.thingIDNumber);
                try
                {
                    // Kill is the requested unconditional direct-hit policy;
                    // the zero amount carries Crush/launcher attribution only.
                    // No additional radial or randomized damage packet is added.
                    victim.Kill(new DamageInfo(DamageDefOf.Crush,0f,0f,-1f,launcher,null,def));
                    if(victim is Pawn pawn ? !pawn.Dead : !victim.Destroyed)
                    {contactCrushFailures++;Log.Error("[SuperDestroyer]500kg native contact Kill did not finish victim "+victim.thingIDNumber);}
                }
                catch(Exception error){contactCrushFailures++;Log.Error("[SuperDestroyer]500kg native contact Kill failed for "+victim.thingIDNumber+": "+error);}
            }
        }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        { if (!detonationCommitted) Eagle500Bombs.Stopped(this, "native_destroyed_without_detonation"); base.Destroy(mode); }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (visual == null) { base.DrawAt(drawLoc, flip); return; }
            Vector3 aft = (visual.source - visual.destination).Yto0().normalized;
            if (aft.sqrMagnitude < .5f) aft = Vector3.forward;
            if (ballistics != null) aft = ballistics.AftAt(contactCommitted ? contactTick : SDService.Tick);
            Vector3 nose = contactCommitted ? contactPosition.WithY(Effects.SignalDrawAltitude)
                : ballistics != null ? ballistics.PositionAt(SDService.Tick)
                : Vector3.Lerp(visual.destination, visual.source, HeightFraction).WithY(Effects.SignalDrawAltitude);
            Eagle500Presentation.Draw(nose, aft, Map, contactCommitted ? contactTick : -1);
        }
    }
}
