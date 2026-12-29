using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // CCE loads after SD. Bind once after all mod constructors have run, with
    // no reference to the optional assembly in either combat backend.
    [StaticConstructorOnStartup]
    internal static class GroundEffects
    {
        static readonly Func<int> craterTicks, burnTicks;
        internal static bool Enabled => craterTicks != null;
        internal static readonly Action<Map,Vector3,int,int,bool,bool> DrawEagle500;
        internal static int CraterLifetime => craterTicks?.Invoke() ?? 300000;
        internal static int BurnLifetime => burnTicks?.Invoke() ?? 300000;
        // Match the settling time used by the CCE cleaning workgiver's own craters.
        internal const int Settled = 600;

        delegate bool RegisterProvider(string id, Action<Map, HashSet<IntVec3>> collect,
            Func<Map, IntVec3, bool> has, Func<Map, IntVec3, bool> clear);

        static GroundEffects()
        {
            var pack = LoadedModManager.RunningModsListForReading.FirstOrDefault(m =>
                string.Equals(m.PackageIdPlayerFacing, "mow.fieldeffects", StringComparison.OrdinalIgnoreCase));
            if (pack == null) return;
            try
            {
                Type api = pack.assemblies.loadedAssemblies.Select(a => a.GetType("FieldEffects.GroundMarksV1"))
                    .FirstOrDefault(t => t != null);
                if (api == null) throw new InvalidOperationException("GroundMarksV1 is unavailable. Update Cinematic Combat Effects.");
                var craters = (Func<int>)api.GetProperty("CraterLifetimeTicks").GetMethod.CreateDelegate(typeof(Func<int>));
                var burns = (Func<int>)api.GetProperty("BurnLifetimeTicks").GetMethod.CreateDelegate(typeof(Func<int>));
                var register = (RegisterProvider)api.GetMethod("Register").CreateDelegate(typeof(RegisterProvider));
                if (craters() <= 0 || burns() <= 0 || !register(SDMod.Content.PackageIdPlayerFacing, Collect, Has, Clear))
                    throw new InvalidOperationException("GroundMarksV1 rejected the provider or returned invalid lifetimes.");
                craterTicks = craters;
                burnTicks = burns;
                Log.Message("[SuperDestroyer] Cinematic Combat Effects ground provider registered.");
            }
            catch (Exception e)
            {
                Log.Warning("[SuperDestroyer] Using standard impacts. " + e.Message);
                return;
            }

            // RC 2 has only the ground API. Keep those settings independent of
            // the optional RC 3 drawing call and never enqueue a second explosion.
            try
            {
                var clouds = pack.assemblies.loadedAssemblies.Select(a => a.GetType("FieldEffects.MushroomCloudsV1"))
                    .FirstOrDefault(t => t != null);
                if (clouds == null) return;
                var draw = clouds.GetMethod("DrawEagle500", new[] {
                    typeof(Map), typeof(Vector3), typeof(int), typeof(int), typeof(bool), typeof(bool)
                });
                DrawEagle500 = (Action<Map,Vector3,int,int,bool,bool>)draw.CreateDelegate(
                    typeof(Action<Map,Vector3,int,int,bool,bool>));
            }
            catch (Exception e)
            {
                Log.Warning("[SuperDestroyer] Using the native 500 kg flash. " + e.Message);
            }
        }

        static void Collect(Map map, HashSet<IntVec3> cells)
        {
            map.GetComponent<MapComponent_SDEagleBlast>()?.CollectCraters(cells);
            map.GetComponent<MapComponent_SDLaser>()?.CollectBurns(cells);
        }

        static bool Has(Map map, IntVec3 cell)
            => map.GetComponent<MapComponent_SDLaser>()?.BurnAt(cell, false) == true
            || map.GetComponent<MapComponent_SDEagleBlast>()?.CraterAt(cell, false) == true;

        // A single job must clear every overlapping cosmetic layer at this tile.
        static bool Clear(Map map, IntVec3 cell)
        {
            bool burned = map.GetComponent<MapComponent_SDLaser>()?.BurnAt(cell, true) == true;
            return map.GetComponent<MapComponent_SDEagleBlast>()?.CraterAt(cell, true) == true || burned;
        }
    }
}
