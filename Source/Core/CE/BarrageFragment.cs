using System;
using CombatExtended;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Only the two SD-owned barrage fragment Defs use this subclass. CE's
    // original fragments and other projectiles retain their native serializer.
    // In the pinned CE build, the omitted Destination default is calculated
    // during LoadingVars before CE initializes its derived gravity axes.
    public sealed class SDBarrageFragment : BulletCE
    {
        const int CurrentStateVersion = 1;
        int savedStateVersion;
        Vector2 savedDestination;
        float savedGravityWidth, savedGravityHeight;

        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        void RequireSnapshot()
        {
            if (savedStateVersion != CurrentStateVersion
                || !Finite(savedDestination.x) || !Finite(savedDestination.y)
                || !Finite(savedGravityWidth) || savedGravityWidth <= 0f
                || !Finite(savedGravityHeight) || savedGravityHeight <= 0f)
                throw new InvalidOperationException("Invalid SD barrage fragment persistence state: "
                    + "expected version1, a finite destination and finite positive gravity axes.");
        }

        public override void ExposeData()
        {
            LoadSaveMode mode = Scribe.mode;
            if (mode == LoadSaveMode.Saving)
            {
                savedStateVersion = CurrentStateVersion;
                savedDestination = Destination;
                savedGravityWidth = GravityPerWidth;
                savedGravityHeight = GravityPerHeight;
                RequireSnapshot();
            }

            // These private keys do not require Thing.def, which native
            // Thing.ExposeData has not restored yet during LoadingVars.
            Scribe_Values.Look(ref savedStateVersion, "sdBarrageFragmentVersion", 0, true);
            Scribe_Values.Look(ref savedDestination, "sdBarrageFragmentDestination", new Vector2(float.NaN, float.NaN), true);
            Scribe_Values.Look(ref savedGravityWidth, "sdBarrageFragmentGravityWidth", 0f, true);
            Scribe_Values.Look(ref savedGravityHeight, "sdBarrageFragmentGravityHeight", 0f, true);
            if (mode == LoadSaveMode.LoadingVars)
            {
                RequireSnapshot();
                // Make CE's own omitted-default calculation finite as well.
                GravityPerWidth = savedGravityWidth;
                GravityPerHeight = savedGravityHeight;
            }

            base.ExposeData();

            if (mode == LoadSaveMode.LoadingVars || mode == LoadSaveMode.PostLoadInit)
            {
                RequireSnapshot();
                // CE PostLoadInit derives axes again from the current Def.
                // Restore the actual launched values and explicit destination.
                Destination = savedDestination;
                GravityPerWidth = savedGravityWidth;
                GravityPerHeight = savedGravityHeight;
            }
        }
    }
}
