namespace SuperDestroyer
{
    public sealed partial class Thing_SDSupplyPack
    {
        public override string GetInspectString()
        {
            string original = base.GetInspectString()?.TrimEnd();
            string status = contentsUnavailable
                ? "Saved supplies unavailable. " + RemainingAmmoCount + " original units are preserved; restore the source mod and reload."
                : spent ? "Empty supply case."
                : RemainingAmmoCount + " supply units. Taking supplies adds physical ammunition or replacement supplies to inventory; it does not refill a weapon.";
            return string.IsNullOrEmpty(original) ? status : original + "\n" + status;
        }
    }
}
