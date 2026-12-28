using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed class SentryPodDrawSample
    {
        public int callId, tick, queue, flightPathVersion, launchPlasmaEndTick, launchPlasmaFadeStartTick;
        public bool grounded, submitted, launchPlasmaSubmitted, groundArt, groundClosedLid;
        public string groundTopPath, groundFootPath;
        public int groundFootDrawCount, groundMeshCount;
        public int impactDustDrawCount, impactChunkDrawCount;
        public float groundFootPhase, groundMinSourceZ;
        public Vector3 position, groundMountPosition, groundWellPosition;
        public SentryPodFlightPhase phase;
        public float retroIntensity, pitch, bank, yaw, launchPlasmaIntensity;
        public Color hullTint;
        public bool hullSelfLit;
    }
    // Three bounded art sets. Owned lossless mipmapped textures avoid the native
    // optional DXT/sampler replacement, without touching shared ContentFinder art.
    public static partial class SentryPresentation
    {
        public const int LaunchPlasmaAlignmentLeadTicks = 6, LaunchPlasmaFadeTicks = 12;
        static readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();
        static readonly Dictionary<string, Material> materials = new Dictionary<string, Material>();
        static readonly HashSet<string> attempted = new HashSet<string>();
        static readonly Dictionary<int, Mesh> clippedMeshes = new Dictionary<int, Mesh>();
        static readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        static Material glowMaterial, rotorMaterial;
        public sealed class TracerDrawSample
        {
            public int projectile, tick, frame;
            public StratagemKind kind;
            public Vector3 position, direction;
            public float glowWidth, coreWidth, length;
            public string shader;
        }
        static readonly List<TracerDrawSample> tracerEvidence = new List<TracerDrawSample>();
        public static IReadOnlyList<TracerDrawSample> TracerDraws => tracerEvidence;
        public static void ClearTracerEvidence() => tracerEvidence.Clear();
        static Texture2D glowTexture;
        public static event Action<SentryPodDrawSample> PodDrawn;
        public static int LaunchPlasmaEndTickFor(int flightStartTick, int transferEndTick)
            => flightStartTick < 0 || transferEndTick <= flightStartTick ? flightStartTick
                : Mathf.Max(flightStartTick, transferEndTick - LaunchPlasmaAlignmentLeadTicks);
        public static float LaunchPlasmaIntensityFor(int tick, int flightStartTick, int transferEndTick,
            bool visible, bool grounded, bool braking, bool waiting)
        {
            int age = tick - flightStartTick;
            int end = LaunchPlasmaEndTickFor(flightStartTick, transferEndTick);
            if (flightStartTick < 0 || age < 0 || tick >= end || !visible || grounded || braking || waiting) return 0;
            float attack = Mathf.Clamp01((age + 1f) / 2f);
            int fadeTicks = Mathf.Min(LaunchPlasmaFadeTicks, Mathf.Max(1, end - flightStartTick - 2));
            return attack * (1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(end - fadeTicks, end, tick)));
        }
        public static bool AirborneHullSelfLitFor(Thing_SDSentryDelivery pod)
            => pod != null && !pod.Landed && LaunchPlasmaIntensityFor(SDService.Tick,
                pod.flightStartTick, pod.transferEndTick, pod.FlightVisible, pod.Landed,
                pod.Braking, pod.WaitingForLaunch) > .001f;
        public static Color AirborneHullTintFor(Thing_SDSentryDelivery pod, Map map)
        {
            if (pod == null) return Color.white;
            Color paint = new Color(1, 1, 1, pod.Opacity);
            return pod.Landed || AirborneHullSelfLitFor(pod) ? paint
                : SDMapLighting.PaintColorFor(map ?? pod.Map ?? Find.CurrentMap, paint);
        }
        public static int OwnedTextureCount => textures.Count;
        public static IEnumerable<Texture2D> OwnedTextures => textures.Values;
        public static int HeadingFor(float angle) => ((Mathf.RoundToInt(Mathf.Repeat(angle, 360f) / 45f) % 8) + 8) % 8;
        static Texture2D Texture(string path)
        {
            if (attempted.Contains(path)) return textures.TryGetValue(path, out Texture2D cached) ? cached : null;
            attempted.Add(path);
            Texture2D decoded = null, owned = null;
            try
            {
                if (!OwnedContent.TryPath("Textures/" + path + ".png", out string file)) return null;
                decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
                if (!ImageConversion.LoadImage(decoded, File.ReadAllBytes(file), false)) throw new InvalidDataException("PNG decode failed.");
                owned = new Texture2D(decoded.width, decoded.height, TextureFormat.RGBA32, true, false) {
                    name = "SuperDestroyerLosslessSentry_" + path.Replace('/', '_'),
                    filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp, anisoLevel = 2, mipMapBias = 0
                };
                Color32[] pixels = decoded.GetPixels32();
                owned.SetPixels32(pixels); owned.Apply(true, true);
                if (path == BrakingArt) PrepareBrakeLight(pixels, decoded.width, decoded.height);
                textures[path] = owned; return owned;
            }
            catch (Exception error)
            {
                if (owned != null) UnityEngine.Object.Destroy(owned);
                Log.ErrorOnce("[SuperDestroyer] Sentry image unavailable: " + path + ": " + error.Message, path.GetHashCode());
                return null;
            }
            finally { if (decoded != null) UnityEngine.Object.Destroy(decoded); }
        }
        internal static Material MaterialFor(string path, int queue = 3000)
        {
            string key = path + "@" + queue;
            if (materials.TryGetValue(key, out Material cached)) return cached;
            Texture2D texture = Texture(path);
            if (texture == null) return null;
            Material material = new Material(ShaderDatabase.Transparent) {
                name = "SD_Sentry_" + path, mainTexture = texture, color = Color.white,
                renderQueue = queue
            };
            materials[key] = material; return material;
        }
        static void Plane(Material material, Vector3 center, float yaw, Vector3 size, Color color)
        {
            if (material == null || color.a <= .001f) return;
            properties.Clear(); properties.SetColor("_Color", color);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(center, Quaternion.AngleAxis(yaw, Vector3.up), size), material, 0, null, 0, properties);
        }
        static Mesh ClipMesh(float top, float bottom, bool reversed)
        {
            int low = Mathf.Clamp(Mathf.RoundToInt(top * 64), 0, 64), high = Mathf.Clamp(Mathf.RoundToInt(bottom * 64), low, 64);
            int key = low * 65 + high + (reversed ? 65 * 65 : 0);
            if (clippedMeshes.TryGetValue(key, out Mesh cached)) return cached;
            float t = low / 64f, b = high / 64f;
            Mesh mesh = new Mesh { name = "SD_SentryOcclusion_" + key };
            mesh.vertices = new[] { new Vector3(-.5f, 0, .5f - t), new Vector3(.5f, 0, .5f - t), new Vector3(.5f, 0, .5f - b), new Vector3(-.5f, 0, .5f - b) };
            mesh.uv = new[] { new Vector2(0, 1 - t), new Vector2(1, 1 - t), new Vector2(1, 1 - b), new Vector2(0, 1 - b) };
            mesh.triangles = reversed ? new[] { 2, 1, 0, 3, 2, 0 } : new[] { 0, 1, 2, 0, 2, 3 };
            mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up }; mesh.RecalculateBounds();
            clippedMeshes[key] = mesh; return mesh;
        }
        static bool AffinePlane(Material material, Vector3 center, float yaw, float size, Vector2 axisX, Vector2 axisY,
            Color color, float clipTop = 0, float clipBottom = 1)
        {
            if (material == null || color.a <= .001f || clipBottom <= clipTop) return false;
            float determinant = axisX.x * axisY.y - axisX.y * axisY.x;
            if (Mathf.Abs(determinant) <= .0001f) return false;
            Vector3 x = new Vector3(axisX.x, 0, -axisX.y).RotatedBy(yaw) * size;
            Vector3 z = new Vector3(-axisY.x, 0, axisY.y).RotatedBy(yaw) * size;
            Matrix4x4 matrix = Matrix4x4.identity;
            matrix.SetColumn(0, new Vector4(x.x, x.y, x.z, 0));
            matrix.SetColumn(2, new Vector4(z.x, z.y, z.z, 0));
            matrix.SetColumn(3, new Vector4(center.x, center.y, center.z, 1));
            properties.Clear(); properties.SetColor("_Color", color);
            Graphics.DrawMesh(ClipMesh(clipTop, clipBottom, determinant < 0), matrix, material, 0, null, 0, properties);
            return true;
        }
        static HellpodArtExtension PodArt => DefDatabase<ThingDef>.GetNamedSilentFail("SD_SentryDelivery")?.GetModExtension<HellpodArtExtension>();
        static void EnsureGlow()
        {
            if (glowMaterial != null) return;
            glowTexture = new Texture2D(32, 32, TextureFormat.RGBA32, true, false) {
                name = "SD_SentrySoftFlash",
                filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp, anisoLevel = 2
            };
            Color32[] pixels = new Color32[32 * 32];
            for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++)
            {
                float radius = new Vector2((x - 15.5f) / 15.5f, (y - 15.5f) / 15.5f).magnitude;
                pixels[y * 32 + x] = new Color(1, 1, 1, Mathf.SmoothStep(1, 0, radius));
            }
            glowTexture.SetPixels32(pixels); glowTexture.Apply(true, true);
            glowMaterial = new Material(ShaderDatabase.Transparent) { mainTexture = glowTexture, color = Color.white, renderQueue = 3100 };
            rotorMaterial = new Material(ShaderDatabase.Transparent) { mainTexture = BaseContent.WhiteTex, color = Color.white, renderQueue = 3050 };
        }
    }
}
