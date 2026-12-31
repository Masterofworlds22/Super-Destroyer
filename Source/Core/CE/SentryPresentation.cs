using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CombatExtended;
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
        static readonly SentryRigPose identityPose = new SentryRigPose();
        static Material glowMaterial, rotorMaterial, tracerGlowMaterial, tracerCoreMaterial;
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
        public static string RootFor(Building_SDSentry sentry) => sentry.Art?.rootPath ?? "Things/Sentries/" + SentrySupport.ShortName(sentry.kind);
        public static bool UsesTopDown(Building_SDSentry sentry) => !string.IsNullOrEmpty(sentry.Art?.topDownPath) && sentry.Art?.topDown != null;
        public static float HeadSizeFor(Building_SDSentry sentry) => UsesTopDown(sentry) && sentry.Art.topDownDrawSize > 0
            ? sentry.Art.topDownDrawSize : sentry.Art?.drawSize ?? 3f;
        public static string HeadPathFor(Building_SDSentry sentry) => UsesTopDown(sentry) ? sentry.Art.topDownPath
            : RootFor(sentry) + "/Head" + HeadingFor(sentry.AimAngle);
        public static float HeadRotationFor(Building_SDSentry sentry) => UsesTopDown(sentry) ? sentry.AimAngle
            : Mathf.DeltaAngle(HeadingFor(sentry.AimAngle) * 45f, sentry.AimAngle);
        public static float HeadExposureFor(Building_SDSentry sentry)
        {
            float phase = sentry.state == SentryState.Deploying
                ? (SDService.Tick - sentry.deployTick - SentrySupport.LidEjectionDelayTicks)
                    / (float)(SentrySupport.SetupTicks - SentrySupport.LidEjectionDelayTicks)
                : sentry.state == SentryState.Retracting ? 1f - (SDService.Tick - sentry.retractTick - 30) / 30f : 1f;
            return Mathf.SmoothStep(0, 1, Mathf.Clamp01(phase));
        }
        public static SentryHeadingArt RegistrationFor(Building_SDSentry sentry)
        {
            if (UsesTopDown(sentry)) return sentry.Art.topDown;
            int heading = HeadingFor(sentry.AimAngle);
            return sentry.Art?.headings?.FirstOrDefault(h => h.heading == heading);
        }
        public static bool FullyRegistered(Building_SDSentry sentry) => UsesTopDown(sentry)
            ? sentry.Art.topDown.heading == 0 && sentry.Art.topDown.muzzles?.Count > 0 && sentry.Art.topDownDrawSize > 0
            : sentry.Art != null && sentry.Art.headings != null
                && Enumerable.Range(0, 8).All(i => sentry.Art.headings.Any(h => h.heading == i && h.muzzles?.Count > 0));
        public static bool NativePosesRegistered(Building_SDSentry sentry) => sentry.Art?.deployPoses?.Count >= 8 && sentry.Art?.retractPoses?.Count >= 8;
        public static Vector3 MuzzleFor(Building_SDSentry sentry, int muzzleIndex)
        {
            if (sentry.kind == StratagemKind.SentryTesla) return Coil(sentry);
            SentryHeadingArt registration = RegistrationFor(sentry);
            float size = HeadSizeFor(sentry);
            Vector3 anchor = sentry.TrueCenter();
            if (registration?.muzzles == null || registration.muzzles.Count == 0)
            {
                // Development-only fallback. Acceptance checks require all eight
                // measured image registrations before shipping the authored art.
                return anchor + Vector3.forward.RotatedBy(sentry.AimAngle) * .9f;
            }
            int index = Math.Abs(muzzleIndex % registration.muzzles.Count);
            Vector2 uv = registration.muzzles[index];
            if (sentry.kind == StratagemKind.SentryGatling && registration.rotorBarrelCount > 0 && registration.rotorBarrelWidth > 0)
            {
                float rotorPhase = (sentry.RotorAngle + (muzzleIndex % registration.rotorBarrelCount) * 360f / registration.rotorBarrelCount) * Mathf.Deg2Rad;
                uv = registration.rotorMuzzle + registration.rotorAxisU * Mathf.Cos(rotorPhase) + registration.rotorAxisV * Mathf.Sin(rotorPhase);
            }
            float delta = Mathf.DeltaAngle(registration.heading * 45f, sentry.AimAngle);
            Vector3 local = new Vector3((uv.x - registration.pivot.x) * size, 0,
                (registration.pivot.y - uv.y) * size);
            if (sentry.kind == StratagemKind.SentryMachineGun && UsesTopDown(sentry))
                local.z *= sentry.MachineGunProjection;
            Vector3 offset = new Vector3(registration.headOffset.x, 0, registration.headOffset.y);
            return anchor + offset + local.RotatedBy(delta);
        }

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
        static SentryRigPose PoseAt(List<SentryRigPose> samples, float phase)
        {
            if (samples == null || samples.Count == 0) return identityPose;
            if (phase <= samples[0].phase) return samples[0];
            for (int n = 1; n < samples.Count; n++)
            {
                SentryRigPose right = samples[n];
                if (phase > right.phase) continue;
                SentryRigPose left = samples[n - 1];
                float fraction = Mathf.InverseLerp(left.phase, right.phase, phase);
                return new SentryRigPose {
                    phase = phase, headAxisX = Vector2.Lerp(left.headAxisX, right.headAxisX, fraction), headAxisY = Vector2.Lerp(left.headAxisY, right.headAxisY, fraction),
                    headOffset = Vector2.Lerp(left.headOffset, right.headOffset, fraction), baseAxisX = Vector2.Lerp(left.baseAxisX, right.baseAxisX, fraction),
                    baseAxisY = Vector2.Lerp(left.baseAxisY, right.baseAxisY, fraction), baseOffset = Vector2.Lerp(left.baseOffset, right.baseOffset, fraction),
                    headOpacity = Mathf.Lerp(left.headOpacity, right.headOpacity, fraction), baseOpacity = Mathf.Lerp(left.baseOpacity, right.baseOpacity, fraction),
                    podOpacity = Mathf.Lerp(left.podOpacity, right.podOpacity, fraction), headClipTop = Mathf.Lerp(left.headClipTop, right.headClipTop, fraction),
                    headClipBottom = Mathf.Lerp(left.headClipBottom, right.headClipBottom, fraction)
                };
            }
            return samples[samples.Count - 1];
        }
        public static void Draw(Building_SDSentry sentry, Vector3 drawLoc)
        {
            // A real closed lid is ejected before any receiver rises through it.
            if (sentry.state == SentryState.Deploying && SDService.Tick < sentry.deployTick + SentrySupport.LidEjectionDelayTicks) return;
            string root = RootFor(sentry);
            float size = sentry.Art?.drawSize ?? 3f;
            SentryRigPose pose = identityPose;
            if (sentry.state == SentryState.Deploying)
                pose = PoseAt(sentry.Art?.deployPoses, Mathf.Clamp01((SDService.Tick - sentry.deployTick - SentrySupport.LidEjectionDelayTicks)
                    / (float)(SentrySupport.SetupTicks - SentrySupport.LidEjectionDelayTicks)));
            else if (sentry.state == SentryState.Retracting)
                pose = PoseAt(sentry.Art?.retractPoses, Mathf.Clamp01((SDService.Tick - sentry.retractTick - 30) / 30f));

            Vector3 center = sentry.TrueCenter().WithY(AltitudeLayer.Building.AltitudeFor());
            DrawSentryBase(sentry, center, MaterialFor(root + "/Base"), pose, size);
            if (sentry.kind == StratagemKind.SentryTesla) { DrawTesla(sentry, center); return; }
            SentryHeadingArt registration = RegistrationFor(sentry);
            float delta = HeadRotationFor(sentry);
            bool topDown = UsesTopDown(sentry);
            float exposure = topDown ? HeadExposureFor(sentry) : 1f;
            float headSize = HeadSizeFor(sentry) * (topDown ? Mathf.Lerp(.72f, 1f, exposure) : 1f);
            Vector2 pivot = registration?.pivot ?? new Vector2(.5f, .5f);
            Vector2 offset = registration?.headOffset ?? Vector2.zero;
            Vector3 registrationOffset = new Vector3((.5f - pivot.x) * headSize, 0, (pivot.y - .5f) * headSize).RotatedBy(delta)
                + new Vector3(offset.x, 0, offset.y);
            Vector3 head = center + registrationOffset;
            head.y += .04f;
            if (SentrySupport.IsMortar(sentry.kind)) MortarKick(sentry, ref head, delta);
            if (!topDown) head += new Vector3(pose.headOffset.x, 0, -pose.headOffset.y).RotatedBy(delta) * size;
            if (topDown && sentry.kind == StratagemKind.SentryMachineGun && pivot.y > MachineGunBody && registration.muzzles?.Count > 0)
                DrawMachineGunHead(sentry, head, pivot, delta, headSize, pose.headOpacity * exposure);
            else if (!topDown || !DrawRecoil(sentry, head, delta, headSize))
                AffinePlane(MaterialFor(HeadPathFor(sentry)), head, delta, headSize,
                    topDown ? Vector2.right : pose.headAxisX, topDown ? Vector2.up : pose.headAxisY,
                    new Color(1, 1, 1, pose.headOpacity * exposure), topDown ? 0 : pose.headClipTop, topDown ? 1 : pose.headClipBottom);
            if (sentry.state == SentryState.Operational || sentry.state == SentryState.Retracting) DrawRotor(sentry);
            if (sentry.state == SentryState.Operational) DrawFiring(sentry);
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

    // The native CE bullet owns travel, collision, damage, secondary explosion
    // and fragments. These saved labels only identify its originating sentry.
    public sealed partial class SDSentryBullet : BulletCE
    {
        public int sentryCallId, sentryContractId, sentryId;
        public StratagemKind sentryKind;
        public Vector3 launchedFrom;
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Values.Look(ref sentryCallId, "sdSentryCall");
            Scribe_Values.Look(ref sentryContractId, "sdSentryContract"); Scribe_Values.Look(ref sentryId, "sdSentryId");
            Scribe_Values.Look(ref sentryKind, "sdSentryKind"); Scribe_Values.Look(ref launchedFrom, "sdSentryOrigin");
            // CE can omit Destination when it matches a computed ballistic
            // default. During LoadingVars that default uses GravityPerWidth
            // before CE restores gravity in PostLoadInit. Preserve the owned
            // projectile's actual launch destination as an explicit primitive.
            Scribe_Values.Look(ref Destination, "sdSentryDestination", Destination, true);
        }
        public override void Launch(Thing launcher, Vector2 origin, float shotAngle, float shotRotation,
            float shotHeight = 0, float shotSpeed = -1, Thing equipment = null, float distance = -1)
        {
            base.Launch(launcher, origin, shotAngle, shotRotation, shotHeight, shotSpeed, equipment, distance);
            launchedFrom = new Vector3(origin.x, shotHeight, origin.y);
            // The barrel's own building remains excluded by native canTargetSelf;
            // nearby friendlies receive no short-flight collision exemption.
            minCollisionDistance = 0;
        }
        // CE resolves shields and roof contacts as Impact(null) inside the
        // collision sweep. A real ground miss uses ImpactSomething afterwards.
        bool checkingObstructions;
        protected override bool CheckForCollisionBetween()
        {
            checkingObstructions = true;
            try { return base.CheckForCollisionBetween(); }
            finally { checkingObstructions = false; }
        }
        public override void InterceptProjectile(object interceptor, Vector3 impactPosition, bool destroyCompletely = false)
        {
            // Some third-party shields intercept during ImpactSomething itself.
            bool previous = checkingObstructions;
            checkingObstructions = true;
            try { base.InterceptProjectile(interceptor, impactPosition, destroyCompletely); }
            finally { checkingObstructions = previous; }
        }
        public override void Impact(Thing hitThing)
        {
            if ((sentryKind == StratagemKind.SentryAutocannon || sentryKind == StratagemKind.SentryRocket) && Map != null)
            {
                var blast = new MapComponent_SDEagleBlast.AirstrikeImpact(Map, this, CE_ThingDefOf.ExplosionCE, velocity);
                base.Impact(hitThing);
                blast.Finish();
                return;
            }
            var contact = SentrySupport.IsMachineGun(sentryKind) &&
                (hitThing != null || (!checkingObstructions && ExactPosition.y <= .15f))
                ? SentryGatlingContact.Capture(Map, ExactPosition, velocity, thingIDNumber, hitThing)
                : default;
            base.Impact(hitThing);
            contact.Emit();
        }
        public override void Tick()
        {
            bool burning = sentryKind == StratagemKind.SentryRocket && fuelTicks > 0;
            Vector3 before = burning ? DrawPos : default;
            base.Tick();
            if (burning && !Destroyed && Spawned)
                MapComponent_SDRocketEffects.Track(this, before, DrawPos);
        }
        public override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            // CE raises the interpolated Gatling shot northward as it flies.
            // Keep the top-down round over its actual path, preserving the draw layer.
            if (SentrySupport.IsMachineGun(sentryKind)) drawLoc = ExactPosition.WithY(drawLoc.y);
            DrawRound(drawLoc, flip, velocity, fuelTicks > 0);
        }
    }
}
