using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Shared by all towers hitting this pawn. Observe the actual end of a
    // stun, including any extension, before starting the recovery window.
    public sealed class Hediff_SDArcCharge : Hediff
    {
        float charge;
        int touched, recovery;
        bool watching;

        public float Stored => Mathf.Max(0f, charge - Mathf.Max(0, SDService.Tick - touched - 30) / 300f);
        public int RecoveryUntil => recovery;
        public override bool Visible => false;
        public override bool ShouldRemove => !watching && Stored <= 0f && SDService.Tick >= recovery;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref charge, "charge");
            Scribe_Values.Look(ref touched, "touched");
            Scribe_Values.Look(ref recovery, "recovery");
            Scribe_Values.Look(ref watching, "watching");
        }

        public override void PostTick()
        {
            base.PostTick();
            Observe(pawn.stances?.stunner);
        }

        public override void PostTickInterval(int delta)
        {
            base.PostTickInterval(delta);
            Observe(pawn.stances?.stunner);
        }

        void Observe(StunHandler handler)
        {
            if (handler?.Stunned == true)
            {
                charge = 0f;
                watching = true;
            }
            else if (watching)
            {
                watching = false;
                recovery = SDService.Tick + 120;
            }
        }

        internal void AddContact(Thing tower, float power)
        {
            var handler = pawn.stances?.stunner;
            if (handler == null || handler.Hypnotized || !float.IsFinite(power) || power <= 0f) return;
            Observe(handler);
            if (watching || SDService.Tick < recovery) return;
            charge = Stored + power / Mathf.Max(1f, pawn.BodySize);
            touched = SDService.Tick;
            if (charge < .99999f) return;
            charge = 0f;
            handler.StunFor(60, tower, false, true, handler.DisableRotation);
            Observe(handler);
        }

        internal static void Register(Pawn pawn, Thing tower, DamageDef type, DamageWorker.DamageResult result, float power)
        {
            // A blunt conversion, deflection or personal shield is not a
            // penetrating arc wound. Ignore secondary/nested damage callbacks.
            if (!pawn.Spawned || pawn.Dead || pawn.Downed || result.deflected || result.hediffs == null) return;
            foreach (var injury in result.hediffs)
            {
                if (!(injury is Hediff_Injury) || injury.pawn != pawn || injury.Severity <= 0f) continue;
                if (injury.def != type.hediff && injury.def != type.hediffSkin && injury.def != type.hediffSolid) continue;
                var state = pawn.health.GetOrAddHediff(DefDatabase<HediffDef>.GetNamed("SD_ArcCharge"));
                (state as Hediff_SDArcCharge)?.AddContact(tower, power);
                return;
            }
        }
    }
}
