using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Presentation only. Native CE owns collisions and gameplay height; this
    // shared transform owns the visible hull and its projected firing origin.
    public static class ShipPresentation
    {
        public const float HullSize = 54f;
        public const int HullRenderQueue = 3500;
        public const float ShadowHeightScale = 120f, MaxShadowAlpha = .06f;
        // Registered native m_turret_aim_03 in each authored camera view.
        // Plane10 local coordinates precede HullSize and the West reflection.
        // This source-backed underside aim point is not a decoded top muzzle.
        static readonly Vector3[] FiringOffsets = {
            new Vector3(.01880700791f, 0, -.03135485817f),
            new Vector3(0, 0, -.05764102849f),
            new Vector3(0, 0, -.03104390284f)
        };
        static readonly string[] Views = { "East", "BowSouth", "SternNorth" };
        static readonly Dictionary<int, Material> HullMaterials = new Dictionary<int, Material>();
        static readonly Dictionary<int, Material> ShadowMaterials = new Dictionary<int, Material>();
        static readonly MaterialPropertyBlock hullProperties = new MaterialPropertyBlock();

        public readonly struct NamePanelPose
        {
            public readonly Vector3 offset;
            public readonly Quaternion rotation;
            public readonly float width, height;
            public readonly Vector3 horizontalTexel, upTexel;
            public readonly float atlasWidth, atlasHeight, fixedAtlasFontScale;
            public readonly bool stripeAtPositiveX;
            public NamePanelPose(Vector3 offset, Vector3 horizontalTexel, Vector3 upTexel, bool stripeAtPositiveX)
            {
                this.offset = offset; this.horizontalTexel = horizontalTexel; this.upTexel = upTexel;
                atlasWidth = 464f; atlasHeight = 28f; fixedAtlasFontScale = .28f;
                this.stripeAtPositiveX = stripeAtPositiveX;
                width = horizontalTexel.magnitude * atlasWidth; height = upTexel.magnitude * atlasHeight;
                rotation = Quaternion.identity;
            }
        }
        // Native UV-to-plane least-squares fits from panel-uv-audit-464.json.
        // Quantized native UVs make this affine projection approximate:
        // maximum source residual is0.131native units (<.5 reference pixel).
        static readonly Vector3[] NameOrigins = {
            new Vector3(16.05537518f, 27.06936943f, -58.69508745f),
            new Vector3(-16.05772778f, 27.06689010f, -152.55031009f)
        };
        static readonly Vector3[] NameRight = {
            new Vector3(.000004404593f, -.000004574992f, -.20227026415f),
            new Vector3(.000005897562f, .000006298303f, .20224481645f)
        };
        static readonly Vector3[] NameDown = {
            new Vector3(.13176693775f, -.15208787268f, .000956133107f),
            new Vector3(-.13175844160f, -.15207806566f, .000801969823f)
        };
        static readonly Vector3 NativeHullCenter = new Vector3(0, 11.84273529f, -49.89160156f);
        const float NativeUnitCells = HullSize * 900f / (1024f * 243.66705322f);
        public static int NamePanelCountFor(ContractRecord contract) => ViewIndex(contract) == 0 ? 1 : 2;
        // Small authored display registration against the final painted faces.
        // Keep it distinct from the native UV projection and fixed font size.
        public static Vector3 NameRegistrationOffsetFor(ContractRecord contract)
            => Vector3.forward * (ViewIndex(contract) == 0 ? -4f : 0f) * HullSize / 1024f;
        // Camera-local East offset, before mirroring, in map cells.
        internal static Vector3 EastProjection(Vector3 point) => EastVector(point - NativeHullCenter);
        static Vector3 EastVector(Vector3 native)
            => new Vector3(-native.z * NativeUnitCells, 0, (-.8660254038f * native.x + .5f * native.y) * NativeUnitCells);
        static Vector3 ProjectNativeVector(ContractRecord contract, Vector3 native)
        {
            int view = ViewIndex(contract);
            if (view == 0)
            {
                var v = EastVector(native);
                if (Slot(contract) == 2) v.x = -v.x;
                return v;
            }
            float right = view == 1 ? native.x : -native.x;
            float up = view == 1 ? .7071067812f * (native.y + native.z) : .7071067812f * (native.y - native.z);
            return new Vector3(right * NativeUnitCells, 0, up * NativeUnitCells);
        }
        public static Vector3 ProjectNativePointFor(ContractRecord contract, Map map, Vector3 nativePoint)
            => RenderCenter(contract, map) + ProjectNativeVector(contract, nativePoint - NativeHullCenter);
        public static NamePanelPose NamePanelPoseFor(ContractRecord contract, int index = 0)
        {
            int field = ViewIndex(contract) == 0 ? 0 : Mathf.Clamp(index, 0, 1);
            Vector3 point = NameOrigins[field] + NameRight[field] * 232f + NameDown[field] * 14f;
            Vector3 offset = ProjectNativeVector(contract, point - NativeHullCenter) + NameRegistrationOffsetFor(contract);
            Vector3 horizontal = ProjectNativeVector(contract, NameRight[field]);
            Vector3 up = ProjectNativeVector(contract, -NameDown[field]);
            // A blank symmetric field supports either horizontal reading
            // direction. Reverse only glyph direction when necessary; retain
            // reflected panel placement and never mirror the letters.
            if (horizontal.x * up.z - horizontal.z * up.x < 0) horizontal = -horizontal;
            offset.y = .016f;
            bool stripeBowward = Vector3.Dot(horizontal, ProjectNativeVector(contract, Vector3.back)) > 0;
            return new NamePanelPose(offset, horizontal, up, stripeBowward);
        }
        static int Slot(ContractRecord contract) => contract.orbitSlot >= 0 ? contract.orbitSlot : ((contract.id - 1) & 3);
        public static int ViewIndex(ContractRecord contract) { int slot = Slot(contract); return slot == 1 ? 1 : slot == 3 ? 2 : 0; }
        public static string ViewName(ContractRecord contract) => Views[ViewIndex(contract)];
        public static Vector3 FiringLocalOffsetFor(ContractRecord contract) => FiringOffsets[ViewIndex(contract)];
        public static Matrix4x4 HullMatrix(ContractRecord contract, Map map)
            => Matrix4x4.TRS(RenderCenter(contract, map), Quaternion.identity, new Vector3(Slot(contract) == 2 ? -HullSize : HullSize, 1f, HullSize));
        // Engine anchors are source-native; view-specific display registration
        // is owned separately by ShipEngines and never affects CE trajectories.
        public static int EngineCountFor(ContractRecord contract) => ShipEngines.CountFor(contract);
        public static Vector3 EnginePoint(ContractRecord contract, Map map, int index)
            => ShipEngines.PointFor(contract, map, index);
        public static Vector3 EngineDrawPoint(ContractRecord contract, Map map, int index, bool core)
            => ShipEngines.DrawPointFor(contract, map, index, core);
        public static Vector3 EngineSizeFor(ContractRecord contract, int index, bool core)
            => ShipEngines.SizeFor(contract, index, core);

        public readonly struct ShadowPose
        {
            public readonly Vector3 vector, offset;
            public readonly float alpha, strength, daylight;
            public readonly bool activeMapShaderVector;
            public ShadowPose(Vector3 vector, float strength, float daylight, bool activeMapShaderVector)
            {
                this.vector = vector; this.strength = strength; this.daylight = daylight;
                this.activeMapShaderVector = activeMapShaderVector;
                offset = vector * ShadowHeightScale;
                alpha = MaxShadowAlpha * Mathf.Clamp01(strength) * Mathf.Clamp01(daylight);
            }
        }

        static float Age(ContractRecord contract)
        {
            int tick = contract.state == ContractState.Terminated && contract.departureTick >= 0
                ? Mathf.Min(SDService.Tick, contract.departureTick + 480) : SDService.Tick;
            return tick - Mathf.Max(0, contract.operationalTick);
        }
        static float Phase(ContractRecord contract) => (contract.id & 1023) * 2.39996323f;
        public static Quaternion Facing(ContractRecord contract)
        {
            return Quaternion.AngleAxis(Effects.OrbitForward(Slot(contract)).AngleFlat(), Vector3.up);
        }
        public static Vector3 RenderCenter(ContractRecord contract, Map map)
        {
            Vector3 station = Effects.ShipCenter(contract, map);
            float age = Age(contract), phase = Phase(contract);
            // Bounded visual corrections around the unchanged saved station.
            // Simulation ticks/identity alone preserve pause and Scribe replay.
            Vector3 localDrift = new Vector3(.28f * Mathf.Sin(age / 53f + phase) + .075f * Mathf.Sin(age / 17f + phase * .7f),
                0, .16f * Mathf.Sin(age / 79f + phase * 1.3f));
            Vector3 bobProjection = Vector3.forward * (.22f * Mathf.Sin(age / 37f + phase * .8f));
            Vector3 center = station + Facing(contract) * localDrift + bobProjection;
            return center.WithY(AltitudeLayer.MoteOverhead.AltitudeFor());
        }
        public static Vector3 FiringPoint(ContractRecord contract, Map map)
            => HullMatrix(contract, map).MultiplyPoint3x4(FiringLocalOffsetFor(contract));

        public static ShadowPose ShadowInfo(Map map)
        {
            if (map == null) return new ShadowPose(Vector3.zero, 0, 0, false);
            GenCelestial.LightInfo shadow = GenCelestial.GetLightSourceInfo(map, GenCelestial.LightType.Shadow);
            GenCelestial.LightInfo sun = GenCelestial.GetLightSourceInfo(map, GenCelestial.LightType.LightingSun);
            Vector3 vector = new Vector3(shadow.vector.x, 0, shadow.vector.y);
            float strength = shadow.intensity;
            bool fromShader = false;
            if (map == Find.CurrentMap)
            {
                // SkyManager.SetSunShadowVector writes this exact X/0/Y vector
                // and native strength, including weather/sky shadow overrides.
                Vector4 native = Shader.GetGlobalVector(ShaderPropertyIDs.MapSunLightDirection);
                if (Finite(native.x) && Finite(native.z) && Finite(native.w)
                    && native.w >= 0 && native.w <= 1.0001f && new Vector2(native.x, native.z).sqrMagnitude > .000001f)
                { vector = new Vector3(native.x, 0, native.z); strength = native.w; fromShader = true; }
            }
            if (!Finite(vector.x) || !Finite(vector.z) || !Finite(strength) || !Finite(sun.intensity))
                return new ShadowPose(Vector3.zero, 0, 0, false);
            // Native Shadow also models moonlight at night. This separate ship
            // ground shadow intentionally follows daylight visibility, using
            // native LightingSun intensity rather than guessed clock headings.
            return new ShadowPose(vector, strength, sun.intensity, fromShader);
        }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        public static void Draw(ContractRecord contract, Map map)
        {
            if (map == null || !Effects.ShipVisible(contract)) return;
            Vector3 center = RenderCenter(contract, map);
            // Withdrawal is visible physical travel. The shared trajectory
            // clears the entire hull beyond the map before service terminates.
            float visibility = 1f;
            Matrix4x4 hullMatrix = HullMatrix(contract, map);
            Vector3 size = new Vector3(Slot(contract) == 2 ? -HullSize : HullSize, 1, HullSize);
            ShadowPose shadow = ShadowInfo(map);
            Vector3 shadowCenter = center.WithY(AltitudeLayer.Shadows.AltitudeFor()) + shadow.offset;
            Material shade = MaterialFor(contract, false, shadow.alpha * visibility);
            if (shade != null && shadow.alpha * visibility > .001f && ShadowIntersectsMap(shadowCenter, map))
                DrawShadowQuad(Matrix4x4.TRS(shadowCenter, Quaternion.identity, size), shade);
            Material hull = MaterialFor(contract, true, visibility);
            if (hull != null && visibility > .001f)
            {
                hullProperties.Clear();
                hullProperties.SetColor("_Color", SDMapLighting.PaintColorFor(map, hull.color));
                DrawHullQuad(hullMatrix, hull);
                hullProperties.Clear();
                ShipEngines.Draw(contract, map, visibility);
                // Strobes are deferred by the current art direction. Keep the
                // source fixtures for a later revisit without submitting flashes.
                ShipNames.DrawHullName(contract, map, center, Facing(contract), visibility);
            }
        }
        public static bool ShadowIntersectsMap(Vector3 projectedCenter, Map map)
        {
            if (map == null || !Finite(projectedCenter.x) || !Finite(projectedCenter.z)) return false;
            float half = HullSize * .5f;
            return projectedCenter.x + half >= 0 && projectedCenter.x - half <= map.Size.x
                && projectedCenter.z + half >= 0 && projectedCenter.z - half <= map.Size.z;
        }
        static Material MaterialFor(ContractRecord contract, bool hull, float alpha)
        {
            int step = Mathf.Clamp(Mathf.RoundToInt(alpha * 128f), 0, 128);
            int key = ViewIndex(contract) * 129 + step;
            Dictionary<int, Material> cache = hull ? HullMaterials : ShadowMaterials;
            if (cache.TryGetValue(key, out Material material)) return material;
            string path = (hull ? "Effects/Destroyer" : "Effects/DestroyerShadow") + ViewName(contract);
            Texture2D texture = hull ? ShipTextures.HullFor(contract) : ContentFinder<Texture2D>.Get(path, false);
            if (texture == null || texture == BaseContent.WhiteTex)
            { Log.ErrorOnce("[SuperDestroyer] Required ship presentation texture missing: " + path, hull ? 813021 : 813022); return null; }
            Color color = hull ? new Color(1, 1, 1, step / 128f) : new Color(0, 0, 0, step / 128f);
            // Explicit ordering keeps visible mouth/strobe light above the
            // painted hull, while edge-on outward engine volumes stay behind
            // its silhouette. Never change a shared MaterialPool entry.
            material = hull ? new Material(ShaderDatabase.TransparentPostLight) {
                name = "SuperDestroyerHull_" + key, mainTexture = texture, color = color,
                renderQueue = HullRenderQueue
            } : MaterialPool.MatFrom(new MaterialRequest(texture, ShaderDatabase.Transparent, color));
            cache[key] = material; return material;
        }
        // Ordinary managed rendering helpers keep one actual transform shared
        // by sprite presentation and native fixture submission observations.
        public static Mesh SpritePlane(ref Matrix4x4 matrix)
        {
            // Waylith culls the reflected hull when we reverse the triangle list.
            // Keep world-space pivots and attachments as authored. For this draw
            // only, put the reflection in RimWorld's UVs and restore front faces.
            if (Vector3.Dot(Vector3.Cross(matrix.MultiplyVector(Vector3.right),
                matrix.MultiplyVector(Vector3.up)), matrix.MultiplyVector(Vector3.forward)) >= 0f) return MeshPool.plane10;
            matrix.SetColumn(0, -matrix.GetColumn(0));
            return MeshPool.plane10Flip;
        }
        public static void DrawHullQuad(Matrix4x4 matrix, Material material)
            => Graphics.DrawMesh(SpritePlane(ref matrix), matrix, material, 0, null, 0, hullProperties);
        public static void DrawShadowQuad(Matrix4x4 matrix, Material material)
            => Graphics.DrawMesh(SpritePlane(ref matrix), matrix, material, 0);
        public static void DrawEngineQuad(Matrix4x4 matrix, Material material, int engine, bool core)
            => Graphics.DrawMesh(MeshPool.plane10, matrix, material, 0);
    }
}
