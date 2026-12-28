using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Source-backed small upper fixtures; cadence and visible glow sizes are
    // authored approximations. No native flashing timing has been extracted.
    // Long strips/windows, steady front fittings and engines are excluded.
    public static class ShipStrobes
    {
        public static bool Enabled => false;
        public const int CycleTicks = 110, PulseTicks = 3, SecondPulseOffset = 10;
        public const int AlphaSteps = 128, RenderQueue = 3590;
        public const float CoreSize = .20f, HaloSize = .80f, HaloOpacity = .58f;
        public const float AltitudeOffset = .020f;
        static readonly string[] FixtureIds = {
            "sd_light_n68_p1_c34", "sd_light_n68_p1_c38", "sd_light_n68_p1_c40", "sd_light_n68_p1_c41",
            "sd_light_n68_p1_c55", "sd_light_n68_p1_c59", "sd_light_n68_p1_c60", "sd_light_n68_p1_c82"
        };
        // Exact centers from strobe-runtime-subset.json, rounded only to the
        // native Vector3 float representation. Native glTF +Y up, bow -Z.
        static readonly Vector3[] NativePoints = {
            new Vector3(-4.6911914348602295f, 34.79147148132324f, 48.92413330078125f),
            new Vector3(-4.084082841873169f, 33.059513092041016f, -45.25058937072754f),
            new Vector3(-3.900065302848816f, 34.086185455322266f, 20.85413360595703f),
            new Vector3(-3.8454216718673706f, 33.243709564208984f, -42.39530563354492f),
            new Vector3(-2.1800655126571655f, 34.045204162597656f, 19.544124603271484f),
            new Vector3(1.7999347448349f, 33.51423454284668f, 26.17413330078125f),
            new Vector3(2.1599345207214355f, 33.51423263549805f, 29.314136505126953f),
            new Vector3(10.599934101104736f, 34.098228454589844f, 48.96413040161133f)
        };
        static readonly int[] VisibleViewBits = { 7, 7, 7, 7, 7, 7, 7, 7 };
        // Fore, mid and aft grouping keeps paired fixtures synchronized.
        static readonly int[] FixtureGroups = { 2, 0, 1, 0, 1, 1, 1, 2 };
        static readonly int[] GroupPhases = { 0, 36, 73 };
        static readonly Color NativeColor = new Color(.9302f, .918f, .8089f, 1f);
        static readonly Dictionary<int, Material> Materials = new Dictionary<int, Material>();

        public static int Count => NativePoints.Length;
        public static string FixtureIdFor(int index) => FixtureIds[index];
        public static Vector3 NativePointFor(int index) => NativePoints[index];
        public static int VisibleViewBitsFor(int index) => VisibleViewBits[index];
        public static int FixtureGroupFor(int index) => FixtureGroups[index];
        public static Color ColorFor(bool core) => core ? Color.Lerp(NativeColor, Color.white, .72f) : NativeColor;
        public static bool VisibleFor(ContractRecord contract, int index)
            => contract != null && (VisibleViewBits[index] & (1 << ShipPresentation.ViewIndex(contract))) != 0;
        public static Vector3 PointFor(ContractRecord contract, Map map, int index)
            => ShipPresentation.ProjectNativePointFor(contract, map, NativePointFor(index)) + Vector3.up * AltitudeOffset;

        public static float IntensityFor(ContractRecord contract, int index, int tick)
        {
            if (contract == null || contract.operationalTick < 0 || tick < contract.operationalTick) return 0f;
            // Integer identity plus saved operational time preserves pause and
            // reload behavior, without touching game Rand or saved state.
            int contractPhase = (int)(unchecked((uint)contract.id * 2654435761u) % CycleTicks);
            int phase = (int)(((long)tick - contract.operationalTick + contractPhase
                + GroupPhases[FixtureGroups[index]]) % CycleTicks);
            int pulseTick = phase >= SecondPulseOffset ? phase - SecondPulseOffset : phase;
            if (pulseTick < 0 || pulseTick >= PulseTicks) return 0f;
            return pulseTick == 1 ? 1f : .65f;
        }

        public static void Draw(ContractRecord contract, Map map, float visibility)
        {
            if (!Enabled || contract == null || map == null || float.IsNaN(visibility) || visibility <= 0f) return;
            visibility = Mathf.Clamp01(visibility);
            int tick = SDService.Tick;
            for (int fixture = 0; fixture < Count; fixture++)
            {
                if (!VisibleFor(contract, fixture)) continue;
                float alpha = IntensityFor(contract, fixture, tick) * visibility;
                if (alpha <= 0f) continue;
                Material halo = MaterialFor(false, alpha * HaloOpacity), core = MaterialFor(true, alpha);
                if (halo == null || core == null) return;
                Vector3 point = PointFor(contract, map, fixture);
                DrawStrobeQuad(Matrix4x4.TRS(point, Quaternion.identity, new Vector3(HaloSize, 1f, HaloSize)),
                    halo, fixture, false);
                DrawStrobeQuad(Matrix4x4.TRS(point + Vector3.up * .002f, Quaternion.identity,
                    new Vector3(CoreSize, 1f, CoreSize)), core, fixture, true);
            }
        }

        static Material MaterialFor(bool core, float alpha)
        {
            int step = Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp01(alpha) * AlphaSteps), 0, AlphaSteps);
            int key = (core ? AlphaSteps + 1 : 0) + step;
            if (Materials.TryGetValue(key, out Material material)) return material;
            Texture2D texture = ContentFinder<Texture2D>.Get("Effects/LaserGlow", false);
            if (texture == null || texture == BaseContent.WhiteTex)
            {
                Log.ErrorOnce("[SuperDestroyer] Required ship strobe mask missing: Effects/LaserGlow", 813024);
                return null;
            }
            Color color = ColorFor(core); color.a = step / (float)AlphaSteps;
            // Owned materials prevent queue changes from mutating MaterialPool
            // entries used by other effects. At most 2 * (AlphaSteps + 1).
            material = new Material(ShaderDatabase.TransparentPostLight) {
                name = "SuperDestroyerStrobe_" + (core ? "Core_" : "Halo_") + step,
                mainTexture = texture, color = color, renderQueue = RenderQueue
            };
            Materials.Add(key, material);
            return material;
        }

        // Positive world scales preserve native plane front-face winding. This
        // wrapper exposes actual submissions to the native presentation observer.
        public static void DrawStrobeQuad(Matrix4x4 matrix, Material material, int fixture, bool core)
            => Graphics.DrawMesh(MeshPool.plane10, matrix, material, 0);
    }
}
