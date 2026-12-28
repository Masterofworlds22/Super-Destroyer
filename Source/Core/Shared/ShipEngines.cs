using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Current raster registration, not an invented canonical visible count.
    // Side and stern share ten drive identities. Four bow fittings glow at idle.
    public static class ShipEngines
    {
        public const int SourceCount = 14, AlphaSteps = 128;
        // Side beams must follow map lighting/fog while still preceding the
        // hull3500. Native acceptance verifies the loaded overlay queues;
        // the earlier2990/2991 candidate acquired the warm lighting tint.
        public const int SideHaloQueue = 3490, SideCoreQueue = 3491;
        public const int VisibleHaloQueue = 3580, VisibleCoreQueue = 3581;
        public const float AltitudeOffset = .012f, SideAltitudeOffset = -.012f, CoreAltitudeOffset = .002f;
        public const float NativeUnitCells = ShipPresentation.HullSize / 277.23895263671875f;
        public const float HaloOpacity = .90f;
        // Full mask widths. The bright filament occupies only its middle.
        public const float FullCoreWidthScale = 4.95f, FullHaloWidthScale = 6.55f;
        public const float SideFullCoreWidthScale = 3.52f, SideFullHaloWidthScale = 4.64f;
        public const float FullCoreLengthScale = .74f;
        public const float IdleBulbHaloWidthScale = 2.20f, FullBulbHaloWidthScale = 1.25f;
        public const float IdleBulbCoreWidthScale = 1.10f, FullBulbCoreWidthScale = .70f;
        public const float SideIdleBulbHaloWidthScale = 2.45f, SideFullBulbHaloWidthScale = 1.70f;
        public const float SideIdleBulbCoreWidthScale = 1.15f, SideFullBulbCoreWidthScale = .95f;
        public const float BulbHaloOpacity = .85f, BulbCoreOpacity = 1f;
        public const float SideMainCoreOutward = 0f, SideMainHaloOutward = 0f, SideFrontCoreOutward = 0f, SideFrontHaloOutward = 0f;
        // Local corrections in the 1024-square East painting, indexed by native disc.
        // Positive Y is down. Keep each wing root just inside the painted lip,
        // with the two overlapping central drives (3 and 5) at their native depths.
        // HullMatrix reflects X for West after this adjustment.
        static readonly Vector2[] SideRegistration = {
            new Vector2(-5.5f, 5f), new Vector2(-5.5f, -2f),
            new Vector2(0f, -2f), Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(0f, 6f),
            new Vector2(-3.5f, -8.5f), new Vector2(-1.5f, -2.5f)
        };
        static readonly Vector2[] BowPixels = {
            new Vector2(359, 379), new Vector2(359, 350), new Vector2(665, 379), new Vector2(665, 350)
        };
        static readonly Vector2[] SternPixels = {
            new Vector2(659.3278f, 825.2277f), new Vector2(659.383f, 802.5957f), new Vector2(563.5648f, 814.5745f),
            new Vector2(529.4309f, 830.5414f), new Vector2(529.4658f, 802.4493f), new Vector2(493.723f, 830.5678f),
            new Vector2(493.7521f, 802.4818f), new Vector2(459.8731f, 814.6193f), new Vector2(364.2935f, 802.5923f),
            new Vector2(364.3631f, 825.3072f)
        };
        // Projected diameters from the native emission discs at the 1024 design scale.
        static readonly float[] SideWidthsPixels = { 19.88f, 19.88f, 34.87f, 28.87f, 28.87f, 28.87f, 28.87f, 34.87f, 19.88f, 19.88f };
        static readonly float[] SternWidthsPixels = { 15f, 15f, 28f, 23f, 23f, 23f, 23f, 28f, 15f, 15f };
        static readonly string[] BowIds = { "wing_forward_circular_fitting_6", "wing_forward_circular_fitting_7", "wing_forward_circular_fitting_104", "wing_forward_circular_fitting_105" };
        static readonly string[] SternIds = { "main_drive_disc_0", "main_drive_disc_1", "main_drive_disc_2", "main_drive_disc_3", "main_drive_disc_4", "main_drive_disc_5", "main_drive_disc_6", "main_drive_disc_7", "main_drive_disc_8", "main_drive_disc_9" };
        // Physical projections are distinct from the hand-drawn rim positions.
        static readonly Vector3[] NativePoints = {
            new Vector3(-39.9786739f, 6.8081632f, 65.5801086f), new Vector3(-39.9786739f, 14.4744539f, 65.5801086f),
            new Vector3(-14.4000001f, 14.7295251f, 70.659626f), new Vector3(-4.8999996f, 9.7295258f, 70.659626f),
            new Vector3(-4.8999996f, 19.4295254f, 70.659626f), new Vector3(4.8999996f, 9.7295258f, 70.659626f),
            new Vector3(4.8999996f, 19.4295254f, 70.659626f), new Vector3(14.4000001f, 14.7295251f, 70.659626f),
            new Vector3(39.8721199f, 14.5350184f, 65.5801086f), new Vector3(39.9537182f, 6.8417201f, 65.5801086f),
            new Vector3(-40.5638275f, 4.5458078f, 9.7013416f), new Vector3(-40.5638275f, 16.809165f, 9.7013416f),
            new Vector3(40.5638275f, 4.5458078f, 9.7013416f), new Vector3(40.5638275f, 16.809165f, 9.7013416f)
        };
        // Four bulb materials and three trail pairs. Side and stern need
        // distinct lips. Recessed drives keep the original full-width glow.
        enum TrailShape { Recessed, Stern, Side }
        static readonly Material[] materials = new Material[10];
        static readonly Texture2D[] trails = new Texture2D[6];
        static readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        static Mesh plumeMesh;
        static float drawingVisibility = 1f;
        public static int MaterialCount { get; private set; }
        public static int OwnedMeshCount => plumeMesh == null ? 0 : 1;

        public readonly struct PlumePose
        {
            public readonly Vector3 root, direction, center;
            public readonly float length, width, power;
            public readonly bool compact;
            public readonly int view, index, queue, tick;
            public readonly Matrix4x4 matrix;
            public PlumePose(Vector3 root, Vector3 direction, float length, float width, float power, bool compact, int view, int index, int queue, int tick)
            {
                this.root = root; this.direction = direction; this.length = length; this.width = width; this.power = power; this.compact = compact;
                this.view = view; this.index = index; this.queue = queue; this.tick = tick;
                center = compact ? root : root + direction * (length * .5f);
                matrix = Matrix4x4.TRS(root, Quaternion.LookRotation(direction), new Vector3(width, 1f, length));
            }
        }
        public static int CountFor(ContractRecord c) => ShipPresentation.ViewIndex(c) == 1 ? BowPixels.Length : SternPixels.Length;
        public static int BulbCountFor(ContractRecord c) => CountFor(c);
        // South's ten aft discs are source-projected hidden beam roots. Its
        // four visible forward fittings remain separate compact bulb roots.
        public static int BeamCountFor(ContractRecord c) => ShipPresentation.ViewIndex(c) == 1 ? SternPixels.Length : CountFor(c);
        public static int SourceIndexFor(ContractRecord c, int i) => ShipPresentation.ViewIndex(c) == 1 ? 10 + i : i;
        public static string SourceIdFor(ContractRecord c, int i) => ShipPresentation.ViewIndex(c) == 1 ? BowIds[i] : SternIds[i];
        public static int BeamSourceIndexFor(ContractRecord c, int i) => ShipPresentation.ViewIndex(c) == 1 ? i : SourceIndexFor(c, i);
        public static string BeamSourceIdFor(ContractRecord c, int i) => ShipPresentation.ViewIndex(c) == 1 ? SternIds[i] : SourceIdFor(c, i);
        public static Vector2 RootUvFor(ContractRecord c, int i)
        {
            int view = ShipPresentation.ViewIndex(c);
            if (view == 0)
            {
                // Local UVs are always East. HullMatrix supplies the single West reflection.
                Vector3 offset = (ShipPresentation.EastProjection(NativePoints[i]) + DisplayCorrectionFor(c, i)) / ShipPresentation.HullSize;
                return new Vector2(.5f + offset.x, .5f + offset.z);
            }
            Vector2 p = view == 1 ? BowPixels[i] : SternPixels[i];
            return new Vector2(p.x / 1024f, 1f - p.y / 1024f);
        }
        public static bool TryNativePointFor(ContractRecord c, int i, out Vector3 point)
        {
            if (i < 0 || i >= CountFor(c)) { point = Vector3.zero; return false; }
            point = NativePointFor(c, i);
            return true;
        }
        public static Vector3 NativePointFor(ContractRecord c, int i) => NativePoints[SourceIndexFor(c, i)];
        public static Vector3 BeamNativePointFor(ContractRecord c, int i)
            => ShipPresentation.ViewIndex(c) == 1 ? NativePoints[i] : NativePointFor(c, i);
        public static Vector3 OutwardAxisFor(ContractRecord c, int i) => ShipPresentation.ViewIndex(c) == 1 ? Vector3.back : Vector3.forward;
        public static float OutwardNativeDistanceFor(ContractRecord c, int i, bool core) => 0f;
        public static Vector3 NativeDrawPointFor(ContractRecord c, int i, bool core) => NativePointFor(c, i);
        public static Vector2 DisplayCorrectionPixelsFor(ContractRecord c, int i)
            => ShipPresentation.ViewIndex(c) == 0 ? SideRegistration[i] : Vector2.zero;
        public static Vector3 DisplayCorrectionFor(ContractRecord c, int i)
        {
            Vector2 pixel = DisplayCorrectionPixelsFor(c, i);
            return new Vector3(pixel.x, 0f, -pixel.y) * (ShipPresentation.HullSize / 1024f);
        }
        public static float AltitudeFor(ContractRecord c, bool core)
            => (ShipPresentation.ViewIndex(c) != 2 ? SideAltitudeOffset : AltitudeOffset) + (core ? CoreAltitudeOffset : 0f);
        // Bool-only overloads retain the historical visible/North defaults for
        // old fixture compilation. Production uses the contract-aware forms.
        public static float BulbAltitudeFor(bool core) => AltitudeOffset + (core ? CoreAltitudeOffset : 0f);
        public static float BulbAltitudeFor(ContractRecord c, bool core)
            => ShipPresentation.ViewIndex(c) == 0 ? SideAltitudeOffset + (core ? CoreAltitudeOffset : 0f) : BulbAltitudeFor(core);
        public static Vector3 PointFor(ContractRecord c, Map map, int i) => DrawPointFor(c, map, i, false);
        public static Vector3 DrawPointFor(ContractRecord c, Map map, int i, bool core)
        {
            Vector2 uv = RootUvFor(c, i);
            float altitude = ShipPresentation.ViewIndex(c) == 1 ? BulbAltitudeFor(core) : AltitudeFor(c, core);
            return ShipPresentation.HullMatrix(c, map).MultiplyPoint3x4(new Vector3(uv.x - .5f, 0, uv.y - .5f)) + Vector3.up * altitude;
        }
        public static Vector3 BeamDrawPointFor(ContractRecord c, Map map, int i, bool core)
        {
            if (ShipPresentation.ViewIndex(c) != 1) return DrawPointFor(c, map, i, core);
            // No new visible mouth is painted into the South sprite. Use the
            // audited native aft discs and the existing shared projection;
            // the hull masks each hidden root until its aft beam emerges.
            return ShipPresentation.ProjectNativePointFor(c, map, NativePoints[i]) + Vector3.up * AltitudeFor(c, core);
        }
        public static Vector3 BulbDrawPointFor(ContractRecord c, Map map, int i, bool core)
        {
            Vector2 uv = RootUvFor(c, i);
            return ShipPresentation.HullMatrix(c, map).MultiplyPoint3x4(new Vector3(uv.x - .5f, 0, uv.y - .5f)) + Vector3.up * BulbAltitudeFor(c, core);
        }
        public static int RenderQueueFor(ContractRecord c, bool core)
            => ShipPresentation.ViewIndex(c) != 2 ? (core ? SideCoreQueue : SideHaloQueue) : BulbRenderQueueFor(core);
        public static int BulbRenderQueueFor(bool core) => core ? VisibleCoreQueue : VisibleHaloQueue;
        public static int BulbRenderQueueFor(ContractRecord c, bool core)
            => ShipPresentation.ViewIndex(c) == 0 ? (core ? SideCoreQueue : SideHaloQueue) : BulbRenderQueueFor(core);
        public static Color ColorFor(bool core) => core ? new Color(.90f, .98f, 1f, 1f) : new Color(.16f, .48f, 1f, 1f);
        public static float ShimmerFor(ContractRecord c, int i, int tick)
        {
            int frozen = c.state == ContractState.Terminated && c.departureTick >= 0 ? Mathf.Min(tick, c.departureTick + 480) : tick;
            float age = (float)((long)frozen - Mathf.Max(0, c.operationalTick));
            return .97f + .03f * Mathf.Sin(age / 11f + (c.id & 1023) * 2.39996323f + i * 1.9f);
        }
        static float Fraction(float power) => Mathf.InverseLerp(ShipThrust.IdlePower, ShipThrust.AccelerationPower, power);
        static float MouthWidthFor(ContractRecord c, int i)
            => (ShipPresentation.ViewIndex(c) == 0 ? SideWidthsPixels[i] : SternWidthsPixels[i]) * ShipPresentation.HullSize / 1024f;
        static void Dimensions(ContractRecord c, int i, ShipThrust.Pose thrust, bool core, out float length, out float width)
        {
            int view = ShipPresentation.ViewIndex(c);
            float fraction = Fraction(thrust.power), mouth = MouthWidthFor(c, i);
            // Use the teaser's common reach for wing and centre jets. Port
            // diameters determine how much the inner streams overlap.
            float span = (view == 0 ? 900f : 363f) * ShipPresentation.HullSize / 1024f;
            float run = thrust.outbound ? Mathf.SmoothStep(0f, 1f, (thrust.ageTicks - 42) / 112f) : fraction;
            float reach = view == 0 ? .264f + .074f * run : .61f + .19f * run;
            float throttle = Mathf.Sqrt(fraction);
            length = span * reach * (core ? FullCoreLengthScale : 1f) * Mathf.Lerp(.01f, 1f, throttle);
            float fullWidth = view == 0 ? (core ? SideFullCoreWidthScale : SideFullHaloWidthScale) : (core ? FullCoreWidthScale : FullHaloWidthScale);
            if (i < 2 || i >= 8) fullWidth *= view == 0 ? .84f : .82f;
            width = mouth * fullWidth * Mathf.Lerp(.63f, 1f, throttle);
        }
        static void BulbDimensions(ContractRecord c, int i, float power, bool core, out float length, out float width)
        {
            int view = ShipPresentation.ViewIndex(c);
            if (view == 1) { width = core ? .30f : .76f; length = core ? .24f : .54f; return; }
            float fraction = Fraction(power), mouth = MouthWidthFor(c, i);
            width = view == 2 ? mouth * (core ? IdleBulbCoreWidthScale : IdleBulbHaloWidthScale)
                : mouth * Mathf.Lerp(core ? SideIdleBulbCoreWidthScale : SideIdleBulbHaloWidthScale,
                    core ? SideFullBulbCoreWidthScale : SideFullBulbHaloWidthScale, fraction);
            length = width;
        }
        static Vector3 DirectionFor(ContractRecord c, Map map)
        {
            // HullMatrix performs West reflection once for root AND aft vector.
            int view = ShipPresentation.ViewIndex(c);
            Vector3 localAft = view == 0 ? Vector3.left : view == 1 ? Vector3.forward : Vector3.back;
            return ShipPresentation.HullMatrix(c, map).MultiplyVector(localAft).Yto0().normalized;
        }
        public static Vector3 SizeFor(ContractRecord c, int i, bool core)
        { Dimensions(c, i, ShipThrust.SampleFor(c, c.map, SDService.Tick), core, out float length, out float width); return new Vector3(width, 1, length); }
        public static PlumePose PlumePoseFor(ContractRecord c, Map map, int i, int tick, bool core = false)
            => PlumePoseFor(c, map, i, tick, core, ShipThrust.SampleFor(c, map, tick));
        static PlumePose PlumePoseFor(ContractRecord c, Map map, int i, int tick, bool core, ShipThrust.Pose thrust)
        {
            int view = ShipPresentation.ViewIndex(c);
            float power = thrust.power;
            Dimensions(c, i, thrust, core, out float length, out float width);
            float shimmer = ShimmerFor(c, i, tick); length *= shimmer; width *= shimmer;
            return new PlumePose(BeamDrawPointFor(c, map, i, core), DirectionFor(c, map), length, width, power, false, view, i, RenderQueueFor(c, core), tick);
        }
        public static PlumePose BulbPoseFor(ContractRecord c, Map map, int i, int tick, bool core = false)
            => BulbPoseFor(c, map, i, tick, core, ShipThrust.SampleFor(c, map, tick));
        static PlumePose BulbPoseFor(ContractRecord c, Map map, int i, int tick, bool core, ShipThrust.Pose thrust)
        {
            int view = ShipPresentation.ViewIndex(c);
            float power = view == 1 ? ShipThrust.IdlePower : thrust.power;
            BulbDimensions(c, i, power, core, out float length, out float width);
            float shimmer = ShimmerFor(c, i, tick); length *= shimmer; width *= shimmer;
            return new PlumePose(BulbDrawPointFor(c, map, i, core), DirectionFor(c, map), length, width, power, true,
                view, i, BulbRenderQueueFor(c, core), tick);
        }
        public static float AlphaFor(ContractRecord c, PlumePose pose, bool core, bool bulb)
        {
            if (pose.view == 1 && bulb) return core ? .20f : .12f;
            if (!bulb)
            {
                bool wing = pose.index < 2 || pose.index >= 8;
                float gain = wing ? (pose.view == 0 ? .78f : .64f) : 1f;
                return Mathf.Sqrt(Fraction(pose.power)) * (core ? 1f : HaloOpacity) * gain;
            }
            float alpha = core ? BulbCoreOpacity : BulbHaloOpacity;
            // On the side, multiple plumes overlap in depth. Keep some blue between cores.
            return pose.view == 0 ? alpha * (core ? .88f : .78f) : alpha;
        }
        public static void Draw(ContractRecord c, Map map, float visibility)
        {
            if (c == null || map == null || float.IsNaN(visibility) || visibility <= 0f) return;
            Material bulbHalo = BulbMaterial(c, false), bulbCore = BulbMaterial(c, true);
            int view = ShipPresentation.ViewIndex(c);
            TrailShape shape = view == 2 ? TrailShape.Stern : TrailShape.Recessed;
            Material halo = TrailMaterial(c, false, shape), core = TrailMaterial(c, true, shape);
            if (bulbHalo == null || bulbCore == null || halo == null || core == null) return;
            int tick = SDService.Tick;
            var thrust = ShipThrust.SampleFor(c, map, tick);
            int age = thrust.ftlHardIdle ? thrust.ageTicks : -1;
            drawingVisibility = Mathf.Clamp01(visibility) * (age >= 0 && age < 3 ? .30f : 1f);
            // Ordinary withdrawal stops when the hull clears the map. The last
            // few cells of light should fade before that tick. An expedition
            // keeps travelling off-map for its own clearance interval.
            float bulbVisibility = drawingVisibility;
            if (!thrust.outbound && thrust.motion == DestroyerAudioMotion.Departing)
                drawingVisibility *= Mathf.SmoothStep(0f, 1f, (ShipThrust.DepartureTicks - thrust.ageTicks) / 18f);
            float ignition = thrust.outbound ? ExpeditionDeparture.Ignition(thrust.ageTicks) : 0f;
            Material flash = ignition > 0f ? BulbMaterial(c, false, true) : null;
            int count = thrust.power > ShipThrust.IdlePower || flash != null ? BeamCountFor(c) : 0;
            // The four inboard jets merge into the center of the bank.
            // Only the outer pair (2, 7) and the wing drives have exposed edges.
            bool side = count > 0 && view == 0;
            Material sideHalo = side ? TrailMaterial(c, false, TrailShape.Side) : null;
            Material sideCore = side ? TrailMaterial(c, true, TrailShape.Side) : null;
            for (int i = 0; i < count; i++)
            {
                var sheath = PlumePoseFor(c, map, i, tick, false, thrust);
                var jet = PlumePoseFor(c, map, i, tick, true, thrust);
                if (flash != null) DrawDriveGlow(c, sheath, flash, ignition);
                bool exposed = side && (i <= 2 || i >= 7);
                DrawPlumeMesh(c, map, i, false, sheath, exposed ? sideHalo : halo);
                DrawPlumeMesh(c, map, i, true, jet, exposed ? sideCore : core);
            }
            drawingVisibility = bulbVisibility;
            float bloom = FtlArrival.Bloom(age);
            for (int i = 0; i < BulbCountFor(c); i++)
            {
                var outer = BulbPoseFor(c, map, i, tick, false, thrust);
                var inner = BulbPoseFor(c, map, i, tick, true, thrust);
                DrawBulbMesh(c, map, i, false, outer, bulbHalo);
                DrawBulbMesh(c, map, i, true, inner, bulbCore);
                // Leave the four forward fittings alone on the bow view.
                if (ignition > 0f && outer.view != 1)
                    DrawGlint(inner.root, inner.width, bulbCore, ignition * .84f, true);
                if (bloom > 0)
                {
                    DrawGlint(outer.root, outer.width, bulbHalo, bloom, false);
                    DrawGlint(inner.root, inner.width, bulbCore, bloom, true);
                }
            }
        }
        static void DrawDriveGlow(ContractRecord c, PlumePose jet, Material material, float ignition)
        {
            // The same root, direction and draw queue as the beam. Never
            // paint the side jets over the hull or the wings.
            float mouth = MouthWidthFor(c, jet.index);
            float spread = mouth * (4f + 3f * ignition);
            var center = jet.root + jet.direction * mouth * ignition * .65f;
            var size = new Vector3(spread, 1f, spread + mouth * 2f);
            Color color = ColorFor(false);
            color.a = drawingVisibility * .44f * ignition;
            properties.Clear();
            properties.SetColor("_Color", color);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(center, Quaternion.LookRotation(jet.direction), size), material, 0, null, 0, properties);
        }
        static void DrawGlint(Vector3 root, float diameter, Material material, float bloom, bool core)
        {
            Color color = ColorFor(core);
            color.a = drawingVisibility * bloom * (core ? .75f : .42f);
            properties.Clear();
            properties.SetColor("_Color", color);
            Vector3 size = core ? new Vector3(diameter * 2.2f, 1, diameter * 1.6f)
                : new Vector3(diameter * (2f + 3f * bloom), 1, diameter * 1.35f);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(root, Quaternion.identity, size), material, 0, null, 0, properties);
        }
        // The root stays anchored. A short, feathered cap under the lip
        // removes a square edge where the plate does not cover the halo.
        public static void DrawPlumeMesh(ContractRecord contract, Map map, int engine, bool core, PlumePose pose, Material material)
        {
            DrawLayer(contract, pose, material, core, false);
        }
        public static void DrawBulbMesh(ContractRecord contract, Map map, int engine, bool core, PlumePose pose, Material material)
        {
            DrawLayer(contract, pose, material, core, true);
        }
        static void DrawLayer(ContractRecord contract, PlumePose pose, Material material, bool core, bool bulb)
        {
            float gain = drawingVisibility * AlphaFor(contract, pose, core, bulb);
            Color color = bulb ? ColorFor(core) : Color.white;
            if (!bulb && core) color = new Color(gain, gain, gain, 1f);
            else color.a = gain;
            properties.Clear(); properties.SetColor("_Color", color);
            Graphics.DrawMesh(MeshFor(pose.compact), pose.matrix, material, 0, null, 0, properties);
        }
        public static Mesh MeshFor(bool compact)
        {
            if (compact) return MeshPool.plane10;
            if (plumeMesh != null) return plumeMesh;
            plumeMesh = new Mesh { name = "SD_DestroyerIonTrail",
                vertices = new[] { new Vector3(-.5f,0,-.06f), new Vector3(-.5f,0,1), new Vector3(.5f,0,1), new Vector3(.5f,0,-.06f) },
                uv = new[] { new Vector2(0,0), new Vector2(0,1), new Vector2(1,1), new Vector2(1,0) },
                triangles = new[] { 0,1,2, 2,3,0 } };
            plumeMesh.RecalculateNormals(); plumeMesh.RecalculateBounds(); return plumeMesh;
        }
        static Texture2D TrailFor(bool core, TrailShape shape)
        {
            int index = (int)shape * 2 + (core ? 1 : 0);
            if (trails[index] != null) return trails[index];
            // Same transverse falloff and longitudinal powers as orbit.py.
            // The blue layer suppresses brown daylight terrain underneath
            // the jet. The additive layer lets adjacent emitters share light.
            const int width = 96, length = 256;
            var tex = new Texture2D(width,length,TextureFormat.RGBA32,false) {
                name = (core ? "SD_IonLight" : "SD_IonBlue") + (shape == TrailShape.Side ? "_Side" : shape == TrailShape.Stern ? "_Stern" : ""),
                filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[width*length];
            for (int z=0; z<length; z++)
            {
                float dist = z*1.06f/(length-1f)-.06f;
                float cap = dist >= 0 ? 1f : Mathf.Exp(-8f*dist*dist/(.06f*.06f));
                float t = Mathf.Clamp01(dist);
                float halo = cap*Mathf.Pow(1f-t,1.45f), hot = cap*Mathf.Pow(1f-t,2.2f);
                float throat = cap*Mathf.Pow(1f-t,8f);
                // Hold the broad glow inside the exposed lips at the hull.
                // Let it flare into the original trail just beyond the mouth.
                float spread = shape == TrailShape.Side ? Mathf.SmoothStep(.34f, 1f, (dist+.035f)/.16f)
                    : shape == TrailShape.Stern ? Mathf.SmoothStep(.31f, 1f, (dist+.045f)/.175f) : 1f;
                float edgeSlope = 1f/spread - 1f;
                for (int x=0; x<width; x++)
                {
                    float u = 2f*x/(width-1f)-1f;
                    // Retain the bright centerline, only fading the fringe.
                    if (shape == TrailShape.Side)
                        u = Mathf.Abs(u) + Mathf.Max(0f, Mathf.Abs(u) - .10f) * edgeSlope;
                    else u /= spread;
                    float d = Mathf.Exp(-u*u*(7f+29f*t))*halo;
                    float b = Mathf.Exp(-u*u*52f)*hot;
                    float shine = Mathf.Exp(-u*u*9f)*throat;
                    pixels[z*width+x] = core
                        ? new Color(.105f*d+.39f*b+.255f*shine, .405f*d+.30f*b+.09f*shine, .44f*d+.14f*b, 1f)
                        : new Color(.055f,.165f+.11f*halo,.95f,.84f*d);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false,true);
            return trails[index] = tex;
        }
        static Material BulbMaterial(ContractRecord c, bool core, bool aftFlash = false)
        {
            // Keep the original idle and jump materials separate from the
            // moving trails. The two queues still straddle the hull layer.
            int view = ShipPresentation.ViewIndex(c);
            bool behind = view == 0 || (aftFlash && view == 1);
            int layer = (behind ? 0 : 2) + (core ? 1 : 0);
            if (materials[layer] != null) return materials[layer];
            Texture2D mask = ContentFinder<Texture2D>.Get("Effects/LaserGlow", false);
            if (mask == null || mask == BaseContent.WhiteTex) { Log.ErrorOnce("[SuperDestroyer] Neutral exhaust alpha mask missing.", 813025); return null; }
            materials[layer] = new Material(ShaderDatabase.TransparentPostLight) {
                name = "SuperDestroyerBlueExhaust_" + layer, mainTexture = mask, color = ColorFor(core),
                renderQueue = aftFlash ? RenderQueueFor(c, core) : BulbRenderQueueFor(c, core) };
            MaterialCount++; return materials[layer];
        }
        static Material TrailMaterial(ContractRecord c, bool core, TrailShape shape)
        {
            int layer = 4 + (int)shape * 2 + (core ? 1 : 0);
            if (materials[layer] != null) return materials[layer];
            materials[layer] = new Material(core ? ShaderDatabase.MoteGlow : ShaderDatabase.TransparentPostLight) {
                name = "SuperDestroyerBlueExhaust_" + layer, mainTexture = TrailFor(core, shape), color = Color.white,
                renderQueue = RenderQueueFor(c, core) };
            MaterialCount++; return materials[layer];
        }
    }
}
