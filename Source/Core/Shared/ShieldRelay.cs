using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentrySupport
    {
        public static bool IsDefensePod(StratagemKind kind) => kind == StratagemKind.ShieldRelay || IsMine(kind) || IsSentry(kind);

        internal static Building_SDShieldRelay RelayAt(Map map, IntVec3 cell, int id)
        {
            if (map == null || !cell.InBounds(map)) return null;
            foreach (var item in map.thingGrid.ThingsListAtFast(cell))
                if (item is Building_SDShieldRelay relay && relay.callId == id && relay.Spawned) return relay;
            return null;
        }

        internal static void SpawnRelay(ThingDef def, Thing_SDSentryDelivery pod)
        {
            var relay = (Building_SDShieldRelay)ThingMaker.MakeThing(def);
            relay.callId = pod.callId;
            relay.impactTick = pod.impactTick;
            // Faction-owned vanilla interceptors exempt friendly launchers.
            // A neutral, unclaimable field blocks inbound shots from either side.
            GenSpawn.Spawn(relay, pod.anchor, pod.Map, Rot4.North);
        }

        internal static void CompleteRelay(int id)
        {
            CallRecord call = SDService.Registry?.GetCall(id);
            if (call == null || Terminal(call)) return;
            call.result = "relay_deployed";
            Deployments++;
        }
    }

    // Use the game's interceptor list, projectile crossings, damage, stun,
    // charge serialization and sustained audio in both ballistics engines.
    public sealed class CompSDRelay : CompProjectileInterceptor
    {
        // Vanilla serializes the tick of the last impact but drops the angle.
        // A save during the brief flash must not move it to another edge.
        internal static readonly AccessTools.FieldRef<CompProjectileInterceptor, float> HitBearing =
            AccessTools.FieldRefAccess<CompProjectileInterceptor, float>("lastInterceptAngle");

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref HitBearing(this), "sdRelayBearing");

            // The base interceptor saves absolute charge. 0.4.103 used a
            // 600-point field and did not record its capacity.
            int savedCapacity = HitPointsMax;
            Scribe_Values.Look(ref savedCapacity, "sdRelayCapacity", 600);
            if (Scribe.mode == LoadSaveMode.LoadingVars && currentHitPoints > 0
                && savedCapacity > 0 && savedCapacity != HitPointsMax)
                currentHitPoints = Mathf.Clamp(Mathf.RoundToInt((float)currentHitPoints * HitPointsMax / savedCapacity), 1, HitPointsMax);
        }

        // Zero is terminal. In particular, never charge before lid ejection.
        protected override int HitPointsPerInterval => currentHitPoints > 0 ? 2 : 0;
        public override void PostDraw() { }
        public override void PostDrawExtraSelectionOverlays() { }
        public override IEnumerable<Gizmo> CompGetGizmosExtra() { yield break; }
        public override string CompInspectStringExtra() => null;
    }

    public sealed class Building_SDShieldRelay : Building
    {
        public const int Lifetime = 2400;
        public static float Radius => DefDatabase<ThingDef>.GetNamed("SD_ShieldRelay")
            .GetCompProperties<CompProperties_ProjectileInterceptor>().radius;

        internal int callId, impactTick;
        internal int activationTick = -1, retractTick = -1;
        internal bool broken;
        CompSDRelay field;
        internal CompSDRelay Field => field ?? (field = GetComp<CompSDRelay>());
        // A projectile can empty the capacitor after this building ticked.
        // Draw the collapse immediately, even in a paused impact frame.
        internal bool Depleted => activationTick >= 0 && retractTick < 0 && Field.currentHitPoints <= 0;
        int Remaining => Mathf.Max(0, activationTick + Lifetime - SDService.Tick);

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref callId, "sdRelayCall");
            Scribe_Values.Look(ref impactTick, "sdRelayImpact");
            Scribe_Values.Look(ref activationTick, "sdRelayActivation", -1);
            Scribe_Values.Look(ref retractTick, "sdRelayRetract", -1);
            Scribe_Values.Look(ref broken, "sdRelayBroken");
        }

        protected override void Tick()
        {
            int tick = SDService.Tick;
            if (activationTick < 0 && tick >= impactTick + SentrySupport.SetupTicks)
            {
                activationTick = tick;
                Field.currentHitPoints = Field.HitPointsMax;
                SentrySupport.CompleteRelay(callId);
                SentrySupport.Cue("SD_RelayStart", Map, DrawPos);
            }
            if (activationTick >= 0 && retractTick < 0 && (Field.currentHitPoints <= 0 || Remaining == 0))
            {
                broken = Field.currentHitPoints <= 0;
                retractTick = tick;
                Field.currentHitPoints = 0;
                SentrySupport.Cue(broken ? "SD_RelayBreak" : "SD_RelayStop", Map, DrawPos);
            }
            base.Tick();
            if (retractTick >= 0 && tick >= retractTick + SentrySupport.RetractionTicks && Spawned)
                Destroy(DestroyMode.Vanish);
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            if (Spawned)
            {
                if (activationTick < 0) SentrySupport.FailCall(callId, "relay_destroyed_during_setup");
                else if (retractTick < 0) SentrySupport.Cue("SD_RelayBreak", Map, DrawPos);
            }
            base.DeSpawn(mode);
        }

        public override string GetInspectString()
        {
            if (retractTick >= 0 || Depleted) return broken || Depleted ? "Shield depleted. Retracting." : "Shield expired. Retracting.";
            if (activationTick < 0) return "Raising shield generator";
            return (Field.Active ? "Field strength " : "Field offline ") + Field.currentHitPoints + " / " + Field.HitPointsMax
                + "\n" + Mathf.CeilToInt(Remaining / 60f) + " s remaining";
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (Spawned) SentryPresentation.DrawRelay(this);
        }
    }
}
