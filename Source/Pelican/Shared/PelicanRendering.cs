using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer.PelicanConcept
{
    public enum PelicanVisualLeg
    {
        Approach, Landing, Opening, Boarding, Closing, Takeoff,
        ReturnApproach, Docking, RecoveryHold, Complete
    }

    // Presentation samples never own passengers, advance phases or spend a call.
    // PhysicalPelican owns the saved clock and snapshots the source/dock anchors.
    public struct PelicanFrame
    {
        public Vector3 GroundPosition;
        // TravelYawDegrees describes the ground trajectory. YawDegrees is only
        // the bounded on-screen bank of this side-elevation illustration.
        public float Height, EngineBlend, RampOpen, Thrust, YawDegrees, TravelYawDegrees;
        public bool MirrorX, Visible;
        public PelicanVisualLeg Leg;
        public int Tick;
        public Vector3 VisualPosition => GroundPosition + Vector3.forward * Height;
    }

    public struct PelicanDrawSample
    {
        public PelicanFrame frame;
        public Matrix4x4 bodyMatrix, engineMatrix, rampMatrix;
        public Vector3 nozzle0, nozzle1, exhaustDirection;
        public Color hullTint;
        public int rasterLayers, plumeLayers;
    }

    public static class PelicanRendering
    {
        // Provisional art-review scale: 788 source-native pixels of opaque hull
        // span nine cells. This does not silently enlarge the landing footprint.
        public const float OpaqueHullWidth = 9f, NativePixelCells = OpaqueHullWidth / 788f;
        // Allow a visible climb along north/south routes. Full VTOL and
        // grounded phases still level the shared hull/engine/ramp transform.
        public const float MaximumBankDegrees = 60f;
        // The projected forward plume can cross painted hull pixels. It must
        // be in front of the body while the nacelle lip still occludes its root.
        public const int RampQueue = 3397, BodyQueue = 3400, ExhaustQueue = 3401, EngineQueue = 3402;
        public const float EngineRotation = -87.8381f, RampRotation = -62.32437366915019f;
        public static readonly Vector2 EnginePivot = new Vector2(555.9119f, 454.6661f);
        public static readonly Vector2 RampPivot = new Vector2(497.7597351074219f, 591.9407958984375f);
        public static readonly Vector2 FootPixel = new Vector2(512f, 624f);
        public static readonly Vector3 BoardingOffset = new Vector3((375f - 512f) * NativePixelCells, 0, (624f - 616f) * NativePixelCells);
        static readonly Vector2[] MouthPixels = { new Vector2(280f, 575f), new Vector2(280f, 748f) };
        // Native mouth bones project to (417.447,455.797)/(419.128,501.884).
        // Generated art drifts by about 8-9 native pixels; the two explicit
        // bitmap mouth fits above keep light out of the painted shroud.
        static readonly Vector3 NativeAft = new Vector3(-.99934f, 0, -.03636f).normalized;
        static readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();
        static readonly Dictionary<string, Material> materials = new Dictionary<string, Material>();
        static readonly HashSet<string> attempted = new HashSet<string>();
        static readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        static Material shadowMaterial;
        static Texture2D shadowTexture;
        public static event Action<PelicanDrawSample> Drawn;
        public static int OwnedTextureCount => textures.Count;
        public static int OwnedMaterialCount => materials.Count + (shadowMaterial == null ? 0 : 1);

        static float Smooth(float value) => Mathf.SmoothStep(0, 1, Mathf.Clamp01(value));
        static float HeightFor(Map map) => Mathf.Clamp(Mathf.Min(map?.Size.x ?? 100, map?.Size.z ?? 100) * .045f, 5f, 9f);
        static Vector3 Flat(Vector3 value) => value.WithY(0);
        static Vector3 Bezier(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
        {
            float s = 1f - t;
            return s * s * s * a + 3f * s * s * t * b + 3f * s * t * t * c + t * t * t * d;
        }
        static Vector3 Tangent(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
            => 3f * (1f - t) * (1f - t) * (b - a) + 6f * (1f - t) * t * (c - b) + 3f * t * t * (d - c);
        static float TurnOffset(float amplitude, float t) => amplitude * 16f * t * t * (1f - t) * (1f - t);
        static float TurnDerivative(float amplitude, float t) => amplitude * 32f * t * (1f - t) * (1f - 2f * t);
        static float Yaw(Vector3 tangent) => tangent.sqrMagnitude > .0001f ? tangent.AngleFlat() - 90f : 0;

        public static Vector3 DockStaging(Map map, Vector3 landingGround, Vector3 dock)
        {
            Vector3 delta = Flat(dock - landingGround);
            Vector3 direction = delta.sqrMagnitude > 1f ? delta.normalized : Vector3.right;
            // Last short segment is a visible controlled docking approach. Its
            // endpoint lies under the destroyer hull, which renders above us.
            return Flat(dock) - direction * Mathf.Min(10f, Mathf.Max(2f, delta.magnitude * .15f));
        }

        public static PelicanFrame Sample(Map map, PelicanVisualLeg leg, float phaseProgress,
            Vector3 landingGround, Vector3 savedLaunchSource, Vector3 currentDockSource,
            int tick, bool faceRight = true, float rampOverride = -1f)
        {
            float t = Mathf.Clamp01(phaseProgress), high = HeightFor(map);
            Vector3 landing = Flat(landingGround), source = Flat(savedLaunchSource), dock = Flat(currentDockSource);
            var f = new PelicanFrame { GroundPosition = landing, EngineBlend = 1, Thrust = .75f,
                Leg = leg, Tick = tick, MirrorX = !faceRight, TravelYawDegrees = faceRight ? 0 : 180f,
                Visible = leg != PelicanVisualLeg.Complete };
            Vector3 forward = faceRight ? Vector3.right : Vector3.left;
            switch (leg)
            {
                case PelicanVisualLeg.Approach:
                    Vector3 delta = landing - source;
                    Vector3 direction = delta.sqrMagnitude > 1 ? delta.normalized : forward;
                    float span = delta.magnitude, lead = Mathf.Clamp(span * .24f, 3f, 20f);
                    Vector3 a = source, b = source + direction * lead, c = landing - forward * lead;
                    // A beacon almost under the source needs a short vertical
                    // transfer, not a decorative loop. A reverse-heading long
                    // approach gets an actual lateral turn rather than a
                    // collinear derivative crossing zero and snapping180deg.
                    if (span < 6f)
                    {
                        f.GroundPosition = Vector3.Lerp(source, landing, Smooth(t));
                        f.Height = high * Smooth(t / .7f); f.EngineBlend = 1;
                        break;
                    }
                    float approachTurn = Vector3.Dot(direction, forward) < -.35f ? Mathf.Clamp(span * .3f, 4f, 18f) : 0;
                    f.GroundPosition = Bezier(a, b, c, landing, t) + Vector3.forward * TurnOffset(approachTurn, t);
                    f.Height = high * Smooth(t / .22f);
                    f.TravelYawDegrees = Yaw(Tangent(a, b, c, landing, t) + Vector3.forward * TurnDerivative(approachTurn, t));
                    f.EngineBlend = Smooth(Mathf.InverseLerp(.64f, 1f, t));
                    f.Thrust = Mathf.Lerp(1f, .7f, t);
                    break;
                case PelicanVisualLeg.Landing:
                    f.Height = high * (1f - Smooth(t));
                    f.Thrust = .78f + .22f * Mathf.Sin(t * Mathf.PI);
                    break;
                case PelicanVisualLeg.Opening:
                    f.RampOpen = Smooth(t); f.Thrust = .12f;
                    break;
                case PelicanVisualLeg.Boarding:
                    f.RampOpen = 1; f.Thrust = .12f;
                    break;
                case PelicanVisualLeg.Closing:
                    f.RampOpen = 1f - Smooth(t); f.Thrust = .28f;
                    break;
                case PelicanVisualLeg.Takeoff:
                    f.Height = high * t * t; f.Thrust = 1;
                    break;
                case PelicanVisualLeg.ReturnApproach:
                    Vector3 end = DockStaging(map, landing, dock);
                    Vector3 dockDirection = Flat(dock - end).normalized;
                    float length = Flat(end - landing).magnitude;
                    float control = Mathf.Clamp(length * .25f, 3f, 20f);
                    Vector3 p1 = landing + forward * control, p2 = end - dockDirection * control;
                    float returnTurn = Vector3.Dot(dockDirection, forward) < -.35f ? Mathf.Clamp(length * .3f, 4f, 18f) : 0;
                    f.GroundPosition = Bezier(landing, p1, p2, end, t) + Vector3.forward * TurnOffset(returnTurn, t);
                    f.Height = high;
                    f.TravelYawDegrees = Yaw(Tangent(landing, p1, p2, end, t) + Vector3.forward * TurnDerivative(returnTurn, t));
                    f.EngineBlend = 1f - Smooth(t / .28f); f.Thrust = 1;
                    break;
                case PelicanVisualLeg.Docking:
                    Vector3 staging = DockStaging(map, landing, dock);
                    f.GroundPosition = Vector3.Lerp(staging, dock, Smooth(t));
                    f.Height = high * (1f - Smooth(t));
                    f.TravelYawDegrees = Yaw(dock - staging);
                    f.EngineBlend = Smooth(t); f.Thrust = Mathf.Lerp(.8f, .4f, t);
                    break;
                case PelicanVisualLeg.RecoveryHold:
                    f.Height = high; f.Thrust = .65f;
                    break;
            }
            if (rampOverride >= 0) f.RampOpen = Mathf.Clamp01(rampOverride);
            OrientSideElevation(ref f, faceRight);
            return f;
        }

        static void OrientSideElevation(ref PelicanFrame frame, bool faceRight)
        {
            // A side illustration cannot follow arbitrary map yaw: rotating it
            // 180 degrees puts the landing gear above the hull. Reflect it for
            // westbound motion instead. North/south travel retains a sensible
            // side view; the true tangent remains available for diagnostics.
            bool directional = frame.Leg == PelicanVisualLeg.Approach
                || frame.Leg == PelicanVisualLeg.ReturnApproach || frame.Leg == PelicanVisualLeg.Docking;
            frame.MirrorX = !faceRight;
            frame.YawDegrees = 0;
            if (!directional) return;
            Vector3 direction = Quaternion.AngleAxis(frame.TravelYawDegrees, Vector3.up) * Vector3.right;
            if (Mathf.Abs(direction.x) > .15f) frame.MirrorX = direction.x < 0;
            float facing = frame.MirrorX ? -1f : 1f;
            float bank = -facing * Mathf.Atan2(direction.z, Mathf.Abs(direction.x)) * Mathf.Rad2Deg;
            // VTOL and every grounded phase are upright so the same transformed
            // nozzle vectors point down and the seated ramp stays flush.
            frame.YawDegrees = Mathf.Clamp(bank, -MaximumBankDegrees, MaximumBankDegrees)
                * (1f - Smooth(frame.EngineBlend));
        }

        static Vector3 Pixel(Vector2 pixel) => new Vector3(pixel.x, 0, -pixel.y);
        static Matrix4x4 Pivot(Vector2 pivot, float angle)
            => Matrix4x4.Translate(Pixel(pivot)) * Matrix4x4.Rotate(Quaternion.AngleAxis(angle, Vector3.up)) * Matrix4x4.Translate(-Pixel(pivot));
        static Matrix4x4 Registration(float scale, Vector2 translation, float width, float height)
            => Matrix4x4.Translate(Pixel(translation)) * Matrix4x4.Scale(new Vector3(scale, 1, scale))
                * Matrix4x4.Translate(new Vector3(width * .5f, 0, -height * .5f)) * Matrix4x4.Scale(new Vector3(width, 1, height));
        static Matrix4x4 EngineNative(float blend) => Pivot(EnginePivot, EngineRotation * Mathf.Clamp01(blend));
        static Matrix4x4 Root(PelicanFrame f)
            => Matrix4x4.TRS(f.VisualPosition.WithY(Effects.SignalDrawAltitude + .01f),
                Quaternion.AngleAxis(f.YawDegrees, Vector3.up), new Vector3(f.MirrorX ? -NativePixelCells : NativePixelCells, 1, NativePixelCells))
                * Matrix4x4.Translate(-Pixel(FootPixel));
        public static Matrix4x4 BodyMatrix(PelicanFrame f)
            => Root(f) * Registration(.6610738255033557f, new Vector2(97.50671140939596f, 67.09731543624162f), 1254, 1254);
        public static Matrix4x4 EngineMatrix(PelicanFrame f)
            => Root(f) * EngineNative(f.EngineBlend) * Registration(.3329048843187661f, new Vector2(318.7763496143959f, 257.95372750642673f), 1254, 1254);
        public static Matrix4x4 RampMatrix(PelicanFrame f)
        {
            float openness = Mathf.Clamp01(f.RampOpen), weight = Smooth(1f - openness / .25f);
            // Accepted ramp-v3: seat only during the last quarter; fully open
            // geometry, source hinge and engine articulation stay unchanged.
            Matrix4x4 seat = Matrix4x4.Translate(new Vector3(5f * weight, 0, 0));
            return Root(f) * seat * Pivot(RampPivot, (openness - 1f) * RampRotation + 17.67562633084981f * weight)
                * Registration(.07896360271437385f, new Vector2(363.48212869162916f, 565.7643615986226f), 1774, 887);
        }
        public static Vector3 Nozzle(PelicanFrame f, int index)
        {
            Vector2 art = MouthPixels[Mathf.Clamp(index, 0, 1)];
            Vector2 native = new Vector2(318.7763496143959f, 257.95372750642673f) + art * .3329048843187661f;
            return (Root(f) * EngineNative(f.EngineBlend)).MultiplyPoint3x4(Pixel(native));
        }
        public static Vector3 ExhaustDirection(PelicanFrame f)
            => (Root(f) * EngineNative(f.EngineBlend)).MultiplyVector(NativeAft).normalized;
        public static bool HullClearedMap(Map map, Vector3 center, Vector3 forward, float margin = 4f)
        {
            if (map == null) return false;
            float half = ShipPresentation.HullSize * .5f + Mathf.Max(0, margin);
            return Mathf.Abs(forward.x) >= Mathf.Abs(forward.z)
                ? forward.x >= 0 ? center.x - half >= map.Size.x : center.x + half <= 0
                : forward.z >= 0 ? center.z - half >= map.Size.z : center.z + half <= 0;
        }

        static string TextureFile(ModContentPack pack, string path)
        {
            if (string.IsNullOrEmpty(path) || Path.IsPathRooted(path)
                || path.Replace('\\', '/').Split('/').Any(part => part.Length == 0 || part == "." || part == ".."))
                throw new InvalidDataException("Pelican texture path must stay relative to its selected content folder.");
            if (pack.foldersToLoadDescendingOrder == null || pack.foldersToLoadDescendingOrder.Count == 0)
                throw new InvalidOperationException("Pelican selected content folders are not initialized.");
            string owner = Path.GetFullPath(pack.RootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            foreach (string selected in pack.foldersToLoadDescendingOrder)
            {
                if (string.IsNullOrEmpty(selected) || !Path.IsPathRooted(selected))
                    throw new InvalidDataException("Pelican selected content folder must be absolute.");
                string root = Path.GetFullPath(selected).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.Equals(root, owner, StringComparison.OrdinalIgnoreCase)
                    && !root.StartsWith(owner + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Pelican selected content folder leaves its owning mod.");
                string file = Path.GetFullPath(Path.Combine(root, "Textures", path.Replace('/', Path.DirectorySeparatorChar) + ".png"));
                if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Pelican texture leaves its selected content folder.");
                if (File.Exists(file)) return file;
            }
            throw new FileNotFoundException("Pelican texture is absent from its selected content folders: " + path);
        }

        static Texture2D Texture(string path)
        {
            if (attempted.Contains(path)) return textures.TryGetValue(path, out Texture2D existing) ? existing : null;
            attempted.Add(path);
            Texture2D decoded = null, owned = null;
            try
            {
                ModContentPack pack = PelicanConceptMod.OwningContent;
                if (pack == null) throw new InvalidOperationException("Pelican owning content pack is not initialized.");
                string file = TextureFile(pack, path);
                decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
                if (!ImageConversion.LoadImage(decoded, File.ReadAllBytes(file), false)) throw new InvalidDataException("PNG decode failed.");
                owned = new Texture2D(decoded.width, decoded.height, TextureFormat.RGBA32, true, false) {
                    name = "SDPC_Lossless_" + path, filterMode = FilterMode.Trilinear,
                    wrapMode = TextureWrapMode.Clamp, anisoLevel = 2, mipMapBias = 0
                };
                owned.SetPixels32(decoded.GetPixels32()); owned.Apply(true, true);
                textures[path] = owned; return owned;
            }
            catch (Exception error)
            {
                if (owned != null) UnityEngine.Object.Destroy(owned);
                Log.ErrorOnce("[SuperDestroyer] Pelican art unavailable: " + path + ": " + error.Message, path.GetHashCode());
                return null;
            }
            finally { if (decoded != null) UnityEngine.Object.Destroy(decoded); }
        }
        static Material MaterialFor(string path, int queue)
        {
            string key = path + "@" + queue;
            if (materials.TryGetValue(key, out Material existing)) return existing;
            Texture2D texture = Texture(path);
            if (texture == null) return null;
            Material result = new Material(ShaderDatabase.TransparentPostLight) { name = "SDPC_" + key,
                mainTexture = texture, color = Color.white, renderQueue = queue };
            materials[key] = result; return result;
        }
        static bool Raster(string path, int queue, Matrix4x4 matrix, Color tint)
        {
            Material material = MaterialFor(path, queue);
            if (material == null) return false;
            properties.Clear(); properties.SetColor("_Color", tint);
            Graphics.DrawMesh(SuperDestroyer.ShipPresentation.SpritePlane(ref matrix), matrix, material, 0, null, 0, properties);
            return true;
        }
        static void Shadow(Map map, PelicanFrame f)
        {
            if (shadowMaterial == null)
            {
                shadowTexture = new Texture2D(32, 32, TextureFormat.RGBA32, true, false) { name = "SDPC_SoftShadow", wrapMode = TextureWrapMode.Clamp };
                var pixels = new Color[1024];
                for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++) {
                    float r = new Vector2((x - 15.5f) / 15.5f, (y - 15.5f) / 15.5f).magnitude;
                    pixels[y * 32 + x] = new Color(0, 0, 0, .24f * Mathf.Pow(Mathf.Clamp01(1f - r), 1.3f));
                }
                shadowTexture.SetPixels(pixels); shadowTexture.Apply(true, true);
                shadowMaterial = new Material(ShaderDatabase.Transparent) { mainTexture = shadowTexture, color = Color.white, renderQueue = 2990 };
            }
            float height = Mathf.Max(0, f.Height), alpha = Mathf.Lerp(.75f, .18f, Mathf.Clamp01(height / 9f));
            Vector3 center = f.GroundPosition.WithY(AltitudeLayer.Shadows.AltitudeFor());
            if (!center.ToIntVec3().InBounds(map) || map.fogGrid.IsFogged(center.ToIntVec3())) return;
            ShipPresentation.ShadowPose sun = ShipPresentation.ShadowInfo(map);
            center += sun.vector * Mathf.Min(12f, height * 1.1f);
            properties.Clear(); properties.SetColor("_Color", new Color(1, 1, 1, alpha));
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(center, Quaternion.AngleAxis(f.YawDegrees, Vector3.up),
                new Vector3(9f + height * .3f, 1, 3.2f + height * .2f)), shadowMaterial, 0, null, 0, properties);
        }
        static void Plume(PelicanFrame f, int index, Vector3 outlet, Vector3 aft)
        {
            float pulse = .97f + .03f * Mathf.Sin(f.Tick * 1.1f + index * 1.7f);
            float power = Mathf.Clamp01(f.Thrust);
            // Same approved white-hot yellow raster and root registration as
            // Eagle; no per-frame material/color cache or synthetic blue glow.
            float length = Mathf.Lerp(.35f, 2.7f, power) * pulse, width = Mathf.Lerp(.24f, .72f, power);
            if (f.EngineBlend >= .85f && aft.z < -.5f && f.Height < 3.5f)
            {
                // Landed mouths sit only a few tenths of a cell above the
                // projected floor. Do not paint a full after-fog flame through
                // that floor. Bound the entire raster tail, including its faint
                // transparent margin; high/forward flight keeps full length.
                float floorClearance = Mathf.Max(.01f, outlet.z - f.GroundPosition.z - .015f);
                float rasterTailFactor = (1f - .08170572917f) / (.9466145833f - .04427083333f);
                length = Mathf.Min(length, floorClearance / (-aft.z * rasterTailFactor));
            }
            Vector3 size = new Vector3(width / (.8046875f - .1953125f), 1, length / (.9466145833f - .04427083333f));
            Quaternion facing = Quaternion.AngleAxis((-aft).AngleFlat(), Vector3.up);
            Vector3 center = outlet - facing * new Vector3(0, 0, (.5f - .08170572917f) * size.z);
            Raster("Pelican/EagleAfterburner", ExhaustQueue, Matrix4x4.TRS(center, facing, size), Color.white);
        }
        public static void Draw(Map map, PelicanFrame f, int seed = 0)
        {
            if (map == null || !f.Visible || map != Find.CurrentMap) return;
            Shadow(map, f);
            Color tint = SDMapLighting.PaintColorFor(map, Color.white);
            Matrix4x4 body = BodyMatrix(f), engine = EngineMatrix(f), ramp = RampMatrix(f);
            int count = 0;
            if (Raster("Pelican/Ramp", RampQueue, ramp, tint)) count++;
            if (Raster("Pelican/Body", BodyQueue, body, tint)) count++;
            Vector3 n0 = Nozzle(f, 0), n1 = Nozzle(f, 1), aft = ExhaustDirection(f);
            if (f.Thrust > .001f) { Plume(f, 0, n0, aft); Plume(f, 1, n1, aft); }
            if (Raster("Pelican/Engine", EngineQueue, engine, tint)) count++;
            Drawn?.Invoke(new PelicanDrawSample { frame = f, bodyMatrix = body, engineMatrix = engine, rampMatrix = ramp,
                nozzle0 = n0, nozzle1 = n1, exhaustDirection = aft, hullTint = tint,
                rasterLayers = count, plumeLayers = f.Thrust > .001f ? 2 : 0 });
        }

        // Called once per native simulation tick by the aircraft, never from
        // Draw/UI. Pausing freezes admission and a loaded save cannot replay a
        // touchdown event. No damage, terrain edits or passenger mutations.
        public static void TickEffects(Map map, PelicanFrame f, int seed, int tick)
        {
            if (map == null || !f.Visible || f.EngineBlend < .65f || f.Height > 3.5f || f.Thrust < .25f
                || (tick + seed) % 8 != 0 || !f.GroundPosition.ToIntVec3().InBounds(map)) return;
            Rand.PushState(seed ^ tick);
            try
            {
                for (int i = 0; i < 3; i++)
                {
                    float angle = Rand.Range(0f, 360f);
                    Vector3 start = f.GroundPosition + Vector3.forward.RotatedBy(angle) * Rand.Range(.6f, 1.8f);
                    if (!start.ToIntVec3().InBounds(map) || map.fogGrid.IsFogged(start.ToIntVec3())) continue;
                    FleckCreationData puff = FleckMaker.GetDataStatic(start, map, FleckDefOf.DustPuffThick, Rand.Range(.7f, 1.2f));
                    puff.velocityAngle = angle; puff.velocitySpeed = Rand.Range(1.8f, 3f); puff.rotationRate = Rand.Range(-20f, 20f);
                    puff.solidTimeOverride = .12f; puff.instanceColor = new Color(.53f, .50f, .43f, .65f);
                    map.flecks.CreateFleck(puff);
                }
            }
            finally { Rand.PopState(); }
        }
    }
}
