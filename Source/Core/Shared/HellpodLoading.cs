using Verse;

namespace SuperDestroyer
{
    // Run once after content selection and def loading. Texture creation and
    // procedural masks need Unity's main thread. The normal drawing path still
    // handles missing or replaced art and reuses the exact same resources.
    [StaticConstructorOnStartup]
    static class HellpodLoading
    {
        static HellpodLoading()
        {
            LongEventHandler.ExecuteWhenFinished(Prepare);
        }

        static void Prepare()
        {
            if (!UnityData.IsInMainThread) return;
            EagleBlastRenderer.PreparePod();
            SentryPresentation.PreparePodArt();
        }
    }

    public static partial class SentryPresentation
    {
        internal static void PreparePodArt()
        {
            HellpodArtExtension art = PodArt;
            if (art == null) return;
            void Load(string path, int queue = 3000)
            {
                if (!string.IsNullOrEmpty(path)) MaterialFor(path, queue);
            }
            Load(art.closedPath, ShipPresentation.HullRenderQueue - 10);
            Load(art.brakingPath, ShipPresentation.HullRenderQueue - 10);
            ClipMesh(0, 1, false);
            Load(art.lidPath);
            Load(art.lidPath, 2991);
            Load(art.lidPath, SDMapLighting.PersonnelLidQueue);
            if (art.GroundRegistered)
            {
                Load(art.groundFootPath, 2989);
                Load(art.groundTopPath, 2990);
                Load(art.groundFootPath, 2789);
                Load(art.groundTopPath, 2790);
                Load("Things/Sentries/PersonnelDeck", 2791);
                // Only the first pose. Reuse these three meshes across pods.
                for (int n = 0; n < 3; n++) GroundMeshFor(art, n, 0);
                HellpodAperture.StowedDepth(art);
            }
            foreach (var kind in new[] { StratagemKind.SentryMachineGun, StratagemKind.SentryGatling, StratagemKind.SentryAutocannon, StratagemKind.SentryRocket, StratagemKind.SentryMortar, StratagemKind.SentryMortarEMS, StratagemKind.SentryMortarGas, StratagemKind.SentryFlame, StratagemKind.SentryLaser, StratagemKind.SentryTesla })
            {
                var turret = DefDatabase<ThingDef>.GetNamedSilentFail(SentrySupport.DefName(kind))?.GetModExtension<SentryArtExtension>();
                if (turret == null) continue;
                if (!string.IsNullOrEmpty(turret.rootPath)) Load(turret.rootPath + "/Base");
                Load(turret.topDownPath);
            }
            if (!EquipmentCatalogue.LiteActive) return;
            Load("Things/Equipment/WeaponRack", 2992);
            Load("Things/Equipment/WeaponRack", 2994);
            Load("Things/Equipment/FlagSocket", 2992);
#if SD_CE
            Load("Things/Equipment/ResupplyRack", 2992);
            Load("Things/Equipment/ResupplyRack", 2994);
            Load("Things/Equipment/SupplyPack", 2993);
#endif
        }
    }
}
