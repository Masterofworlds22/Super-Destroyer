using RimWorld;
using Verse;

namespace SuperDestroyer
{
    // Only the armor ratings ask for this factor. No equipment scans, writes to
    // apparel, global damage hooks or cached pawn references. CE may still
    // supply its own fixed rating for a particular body part.
    public sealed class StatPart_SDGasArmor : StatPart
    {
        static bool Exposed(StatRequest request)
        {
            var wearer = request.Thing is Apparel item ? item.Wearer : request.Thing as Pawn;
            return wearer?.health?.hediffSet?.HasHediff<Hediff_SDGassed>() == true;
        }

        public override void TransformValue(StatRequest req, ref float val)
        {
            if (val > 0f && Exposed(req)) val *= .8f;
        }

        public override string ExplanationPart(StatRequest req) =>
            Exposed(req) ? "Gas disorientation  ×80%" : null;
    }
}
