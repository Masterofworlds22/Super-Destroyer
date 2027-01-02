using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;
namespace SuperDestroyer
{
    public readonly struct SDBeaconLabelLayout
    {
        public Rect Bounds { get; }
        public Rect IconSquare { get; }
        public Rect IconArt { get; }
        public Rect Title { get; }
        public Rect Status { get; }
        public SDBeaconLabelLayout(Rect bounds, Rect iconSquare, Rect iconArt, Rect title, Rect status)
        { Bounds = bounds; IconSquare = iconSquare; IconArt = iconArt; Title = title; Status = status; }
    }

    public static partial class Effects
    {
        private static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
        static Material beaconCoreMaterial;
        static readonly Dictionary<int, Material> queuedBeaconCoreMaterials = new Dictionary<int, Material>();
        static GUIStyle beaconTitleStyle, beaconStatusStyle;
        public const int ArrivalShadowTicks = FtlArrival.TravelTicks, OrbitalFireLeadTicks = 120, BeaconOpenTicks = 60, FtlCueLeadTicks = 78;
        public const float BeaconSpriteSize = .86f, BeaconBeamHeight = 60f;
        public const int BeaconTitleFontSize = 18, BeaconStatusFontSize = 17;
        public const float BeaconIconSquareSize = 44f, BeaconIconInset = 2f, BeaconLabelLineHeight = 22f, BeaconLabelOutline = 1f;
        public static int NativeProjectiles, NativeImpacts, RoofsMelted;
        public static int Tick => SDService.Tick;
        public static int SignalRenderQueue => Mathf.Max(3180, (MatBases.FogOfWar?.renderQueue ?? 3175) + 1);
        public static float SignalDrawAltitude => AltitudeLayer.FogOfWar.AltitudeFor() + .01f;
        public static Color BeaconStatusColor => SDStratagemButton.Hd2IvoryColor;
        static readonly string[] BeaconPoses = { "Things/BallClosed", "Things/BallDeploy01", "Things/BallDeploy02", "Things/BallDeploy03", "Things/BallDeploy04", "Things/BallDeploy05", "Things/BallDeploy06", "Things/BallOpen" };
        public static string BeaconPosePath(int index) => BeaconPoses[Mathf.Clamp(index, 0, 7)];
        public static readonly Vector2 BeaconEmitterAnchor = new Vector2(.5027103917f, .4560434355f);
        public static Color BeaconColor(StratagemKind kind) => EquipmentCatalogue.IsResupply(kind) ? new Color(1f, .9f, .62f)
            : StratagemRegistryV1.FriendlySignal(kind) || kind == StratagemKind.Activate || kind == StratagemKind.Pelican || SentrySupport.IsDefensePod(kind) || EquipmentCatalogue.IsWeapon(kind)
                ? new Color(.12f, .55f, 1f) : new Color(1f, .08f, .025f);
        public static int BeaconLandingTick(CallRecord call) => call.landedTick >= 0 ? call.landedTick : call.startTick >= 0 ? call.startTick - StratagemDef.For(call.kind).callInTicks : call.committedTick;
        public static float BeaconOpening(CallRecord call, int tick) => Mathf.Clamp01((tick - BeaconLandingTick(call)) / (float)BeaconOpenTicks);
        public static bool BeaconVisible(CallRecord call, Map map)
        {
            if (call == null || call.map != map || call.fleetOrderId != 0 || call.flagRetaliation) return false;
            // The physical capsule buries the signal on contact. Deployment
            // continues for another second with no beam through the hardware.
            if (SentrySupport.IsDefensePod(call.kind) || EquipmentCatalogue.IsEquipment(call.kind))
            {
                if (call.phase == CallPhase.Complete) return false;
                if (call.startTick >= 0 && Tick >= call.startTick &&
                    SentrySupport.DeliveryFor(call)?.impactCommitted == true) return false;
            }
            return call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect ||
                call.phase == CallPhase.Complete && (HasLiveProjectiles(call, map) || EagleInFlight(call, map) ||
                    StratagemPhases.ImpactVisible(call, map));
        }
        private static Material Mat(string path, Color color) => MatQueued(path, color, -1);
        public static int CallSlot(CallRecord call) => call.orbitSlot >= 0 ? call.orbitSlot : (SDService.Registry?.GetContract(call.contractId)?.orbitSlot >= 0 ? SDService.Registry.GetContract(call.contractId).orbitSlot : ((call.contractId - 1) & 3));
        public static Vector3 OrbitForward(int slot) { switch (slot & 3) { case 0: return Vector3.right; case 1: return Vector3.back; case 2: return Vector3.left; default: return Vector3.forward; } }
        public static bool ShipVisible(ContractRecord contract) => contract != null && (contract.state == ContractState.Operational || contract.state == ContractState.Withdrawing);
        public static bool HasLiveProjectiles(CallRecord call, Map map) => map != null && map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile)
            .Any(p => !p.Destroyed && p is ISDOrbitalVisual orbital && orbital.Visual?.callId == call.id);
        public static void ResetAudio() { BeaconAudio.Reset(); VanillaGatlingAudio.Reset(); ResetLaserAudio(); VanillaBarrageAudio.Reset(); VanillaStrafeAudio.Reset(); OrbitalBarrages.ResetEvidence(); EagleAirstrikes.ResetEvidence(); Eagle500Bombs.ResetEvidence(); }
        public static void MaintainAudio(CallRecord call, Map map)
        { if (call.kind == StratagemKind.Gatling) VanillaGatlingAudio.MaintainIncoming(call, map); MaintainLaserAudio(call, map); }
        public static void PruneAudio(IEnumerable<CallRecord> calls) { VanillaGatlingAudio.Prune(calls); PruneLaserAudio(calls); VanillaBarrageAudio.Prune(calls); }
        public static void OnCallStart(CallRecord call, Map map)
        { call.position = call.lastPosition = call.beacon.ToVector3Shifted(); if (call.kind == StratagemKind.Pelican) { TransportSupport.Begin(call); return; } if (SentrySupport.IsDefensePod(call.kind)) { SentrySupport.BeginDelivery(call); return; } if (EquipmentCatalogue.IsEquipment(call.kind)) { EquipmentSupport.BeginDelivery(call); return; } if (Eagle500Bombs.IsBomb500(call.kind)) { Eagle500Bombs.TickPending(call, map); return; } if (EagleAirstrikes.IsAirstrike(call.kind)) { EagleAirstrikes.TickPending(call, map); return; } if (OrbitalBarrages.IsBarrage(call.kind)) { OrbitalBarrages.Prepare(call, map); return; } if (call.kind == StratagemKind.Strafe) { PlayCue("SD_EagleGun", map, call.position); return; } if (call.kind == StratagemKind.Laser) { StartLaser(call, map); return; } if (call.kind != StratagemKind.Precision && call.kind != StratagemKind.Gatling && !OrbitalFields.IsOrbital(call.kind) && call.kind != StratagemKind.OrbitalSmoke && call.kind != StratagemKind.Airburst) VanillaSpike.RequireUnsupportedNeverDispatched(); }
        public static void TickPendingAudio(CallRecord call, Map map)
        {
            if (SentrySupport.IsDefensePod(call.kind)) { SentrySupport.BeginDelivery(call); return; } if (EquipmentCatalogue.IsEquipment(call.kind)) { EquipmentSupport.BeginDelivery(call); return; }
            if (Eagle500Bombs.IsBomb500(call.kind)) { Eagle500Bombs.TickPending(call, map); return; } if (EagleAirstrikes.IsAirstrike(call.kind)) { EagleAirstrikes.TickPending(call, map); return; }
            if (call.kind == StratagemKind.Activate)
            {
                ContractRecord hire = SDService.Registry.GetContract(call.contractId);
                if (!call.ftlCueAnnounced && Tick >= call.startTick - FtlCueLeadTicks && hire != null && hire.state == ContractState.Incoming && hire.owner != null && !hire.owner.Dead)
                { call.ftlCueAnnounced = true; PlayCue("FTL", map, call.position); }
                return;
            }
            if (call.kind == StratagemKind.Gatling) { VanillaGatlingAudio.MaintainIncoming(call, map); return; }
            if (call.kind != StratagemKind.Precision) return;
            if (!call.firingAnnounced && Tick >= call.startTick - OrbitalFireLeadTicks) { call.firingAnnounced = true; PlayOrbitalCue("SD_PrecisionFire", call, map); }
            if (!call.incomingAnnounced && Tick >= call.startTick - 60) { call.incomingAnnounced = true; PlayOrbitalCue("SD_PrecisionIncoming", call, map); }
        }
        public static void TickCall(CallRecord call, Map map)
        {
            if (call.kind == StratagemKind.Pelican) return;
            if (SentrySupport.IsDefensePod(call.kind)) { SentrySupport.TickDelivery(call); return; }
            if (EquipmentCatalogue.IsEquipment(call.kind)) { EquipmentSupport.TickDelivery(call); return; }
            if (Eagle500Bombs.IsBomb500(call.kind)) { Eagle500Bombs.Tick(call, map); return; }
            if (call.kind == StratagemKind.Airburst) { AirburstStrike.Tick(call, map); return; }
            if (call.kind == StratagemKind.OrbitalSmoke || OrbitalFields.IsOrbital(call.kind)) { SmokeStrike.Tick(call, map); return; }
            if (EagleAirstrikes.IsAirstrike(call.kind)) { EagleAirstrikes.Tick(call, map); return; }
            if (OrbitalBarrages.IsBarrage(call.kind)) { OrbitalBarrages.Tick(call, map); return; }
            if (call.kind == StratagemKind.Strafe) { TickStrafe(call, map); return; }
            if (call.kind == StratagemKind.Laser) { TickLaser(call, map); return; }
            if (call.kind == StratagemKind.Gatling) { TickGatling(call, map); return; }
            if (call.kind != StratagemKind.Precision) { call.phase = CallPhase.Cancelled; call.result = VanillaSpike.Unavailable; return; }
            if (call.emissionCursor != 0) return;
            // Consume the saved emission cursor before dispatch; loading never
            // replenishes an already committed payload.
            call.emissionCursor = 1;
            Vector3 source = CallSkySource(call, map), target = call.beacon.ToVector3Shifted();
            var projectile = (SDPrecisionShell)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_PrecisionShell"));
            projectile.Visual = new SDProjectileVisual { callId = call.id, source = source, destination = target, initialHeight = SkyHeight(map), precision = true, compactShell = true };
            IntVec3 entry = source.ToIntVec3().ClampInsideMap(map);
            GenSpawn.Spawn(projectile, entry, map);
            projectile.Launch(call.owner ?? (Thing)projectile, entry.ToVector3Shifted(), new LocalTargetInfo(call.beacon), new LocalTargetInfo(call.beacon), ProjectileHitFlags.IntendedTarget, false, null, null);
            NativeProjectiles++;
            call.result = "vanilla_ops_native_projectile";
        }
        public const int GatlingRoundCount = 180, GatlingDurationTicks = 1200;
        public static int GatlingNativeLaunches, GatlingNativeContacts, GatlingDirectDispatches, GatlingBlastDispatches, GatlingOffMapSkipped, GatlingIntercepts;
        public static int GatlingGunEndTick(CallRecord call) => call.startTick + GatlingDurationTicks - OrbitalFireLeadTicks;
        public static bool GatlingIncomingPlaying(int callId) => VanillaGatlingAudio.IncomingPlaying(callId);
        public static int GatlingEmissionOffset(int index) => (index * GatlingDurationTicks + GatlingRoundCount - 1) / GatlingRoundCount;
        public static Vector3 GatlingDestination(CallRecord call, int index) => call.beacon.ToVector3Shifted() + SeededScatter(call.seed, index, 10f);
        public static int GatlingExpectedContactTick(CallRecord call, Map map, int index, int emissionStart)
        {
            Vector3 source = CallSkySource(call, map).ToIntVec3().ClampInsideMap(map).ToVector3Shifted();
            float speed = DefDatabase<ThingDef>.GetNamed("SD_GatlingRound").projectile.SpeedTilesPerTick;
            int flight = Mathf.Max(1, Mathf.CeilToInt((GatlingDestination(call, index) - source).magnitude / Mathf.Max(.001f, speed)));
            return emissionStart + GatlingEmissionOffset(index) + flight;
        }
        static void TickGatling(CallRecord call, Map map)
        {
            int elapsed = Math.Max(0, Tick - call.startTick);
            GatlingMuzzleAudio.Maintain(call, map);
            int due = Math.Min(GatlingRoundCount, (elapsed * GatlingRoundCount / GatlingDurationTicks) + 1);
            while (call.emissionCursor < due)
            {
                int index = call.emissionCursor++;
                // Consume the persisted index before dispatch, including misses
                // outside the map. A loaded live stream never reissues that index.
                Vector3 target = GatlingDestination(call, index);
                if (!target.ToIntVec3().InBounds(map)) { GatlingOffMapSkipped++; continue; }
                Vector3 source = CallSkySource(call, map);
                IntVec3 entry = source.ToIntVec3().ClampInsideMap(map);
                var round = (SDGatlingRound)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SD_GatlingRound"));
                round.emissionIndex = index; round.launchTick = Tick;
                round.Visual = new SDProjectileVisual { callId = call.id, source = source, destination = target, initialHeight = 38f };
                GenSpawn.Spawn(round, entry, map);
                round.Launch(call.owner ?? (Thing)round, entry.ToVector3Shifted(), new LocalTargetInfo(target.ToIntVec3()),
                    new LocalTargetInfo(target.ToIntVec3()), ProjectileHitFlags.All, false, null, null);
                NativeProjectiles++; GatlingNativeLaunches++;
                map.GetComponent<MapComponent_SDStrafe>()?.GatlingLaunch(round.thingIDNumber, source, target);
            }
            call.result = "vanilla_gatling_native_stream";
        }
        static Vector3 SeededScatter(int seed, int n, float radius)
        {
            float angle = Hash01(seed, n, 31) * Mathf.PI * 2;
            float r = Mathf.Sqrt(Hash01(seed, n, 73)) * radius;
            return new Vector3(Mathf.Cos(angle) * r, 0, Mathf.Sin(angle) * r);
        }
        internal static float Hash01(int seed, int n, int salt)
        {
            unchecked
            {
                uint x = (uint)(seed * 747796405 + n * 289133645 + salt * 1013904223);
                x = (x ^ (x >> 16)) * 2246822519u;
                x = (x ^ (x >> 13)) * 3266489917u;
                return (x ^ (x >> 16)) / (float)uint.MaxValue;
            }
        }
        internal static void RecordPresentationContact(int callId)
        { CallRecord call = SDService.Registry?.GetCall(callId); if (call == null || call.phase == CallPhase.Cancelled) return; if (call.presentationFirstContactTick < 0) call.presentationFirstContactTick = Tick; call.presentationLastContactTick = Tick; }
        public static void PlayCue(string name, Map map, Vector3 position)
        {
            if (name == "FTL") name = "SD_FTLArrival";
            else if (!name.StartsWith("SD_", StringComparison.Ordinal)) name = "SD_" + name;
            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail(name);
            if (sound == null) return;
            if (name == "SD_FTLArrival")
                sound.PlayOneShotOnCamera();
            else if (map != null && map == Find.CurrentMap && position.ToIntVec3().InBounds(map))
                sound.PlayOneShot(new TargetInfo(position.ToIntVec3(), map));
        }
        public static void PlayOrbitalCue(string name, CallRecord call, Map map)
        {
            if (call == null || map == null || map != Find.CurrentMap || call.map != map) return;
            if (!name.StartsWith("SD_", StringComparison.Ordinal)) name = "SD_" + name;
            // Visible ship sockets may coast outside the map. Native positional
            // audio still attenuates from their actual firing cell.
            DefDatabase<SoundDef>.GetNamedSilentFail(name)?.PlayOneShot(
                new TargetInfo(CallSkySource(call, map).Yto0().ToIntVec3(), map));
        }
        public static int DestroyRoofs(Map map, IntVec3 center, float radius)
        {
            if (map == null) return 0;
            int removed = 0;
            foreach (IntVec3 cell in GenRadial.RadialCellsAround(center, radius, true))
                if (cell.InBounds(map) && cell.GetRoof(map) is RoofDef roof && !roof.isThickRoof)
                { map.roofGrid.SetRoof(cell, null); removed++; }
            RoofsMelted += removed;
            return removed;
        }
        public static Vector3 OrbitSource(Map map, int slot)
        {
            float inset = Mathf.Min(35f, Mathf.Min(map.Size.x, map.Size.z) * .16f);
            switch (slot & 3)
            {
                case 0: return new Vector3(map.Size.x * .5f, 0, map.Size.z - inset);
                case 1: return new Vector3(map.Size.x - inset, 0, map.Size.z * .5f);
                case 2: return new Vector3(map.Size.x * .5f, 0, inset);
                default: return new Vector3(inset, 0, map.Size.z * .5f);
            }
        }
        public static Vector3 OrbitSkySource(Map map, int slot, Vector3 target)
        {
            ContractRecord ship = SDService.Registry?.contracts.FirstOrDefault(c => c.map == map
                && c.orbitSlot == (slot & 3) && ShipVisible(c));
            return ship == null ? OrbitSource(map, slot) : ShipPresentation.FiringPoint(ship, map);
        }
        public static Vector3 CallSkySource(CallRecord call, Map map)
        {
            ContractRecord ship = SDService.Registry?.GetContract(call.contractId);
            // Each new round snapshots the current visible hull pose. This vector
            // is saved on that round; later hovering cannot bend an in-flight shot.
            return ship != null && ship.map == map ? ShipPresentation.FiringPoint(ship, map)
                : OrbitSkySource(map, CallSlot(call), call.position);
        }
        private static Material MatQueued(string path, Color color, int queue)
        {
            // Quantize animated opacity so withdrawing ships cannot allocate an unbounded material cache.
            color.a = Mathf.Round(color.a * 128f) / 128f;
            string key = path + color + "@" + queue;
            if (!Materials.TryGetValue(key, out Material mat))
            {
                Texture2D tex = ContentFinder<Texture2D>.Get(path, false) ?? BaseContent.WhiteTex;
                // Emissive beams must retain their color after RimWorld's time-of-day
                // lighting overlay; ordinary Transparent turns yellow orange at dusk.
                Shader shader = path == "Effects/Beam" || path == "Effects/LaserGlow" || path == "Effects/EagleAfterburner" || path == "Things/BallLens"
                    ? ShaderDatabase.TransparentPostLight : ShaderDatabase.Transparent;
                mat = MaterialPool.MatFrom(new MaterialRequest(tex, shader, color));
                if (queue >= 0)
                    mat = new Material(mat) { name = "SD_Effect_" + path + "@" + queue, renderQueue = queue };
                Materials[key] = mat;
            }
            return mat;
        }
        public static Vector3 BeaconEmitter(CallRecord call)
        {
            Vector3 p = call.beacon.ToVector3ShiftedWithAltitude(AltitudeLayer.MoteOverhead);
            return p + new Vector3((BeaconEmitterAnchor.x - .5f) * BeaconSpriteSize, .001f, (.5f - BeaconEmitterAnchor.y) * BeaconSpriteSize);
        }
        static void EnsureBeaconLabelStyles()
        {
            if (beaconTitleStyle != null) return;
            GameFont previousFont = Text.Font;
            try
            {
                Text.Font = GameFont.Small;
                // Ordinary-size copies own all style changes. There are no
                // native Font/material edits or explicit atlas requests.
                beaconTitleStyle = BeaconStyle(Text.CurFontStyle, BeaconTitleFontSize, FontStyle.Bold);
                beaconStatusStyle = BeaconStyle(Text.CurFontStyle, BeaconStatusFontSize, FontStyle.Normal);
            }
            finally { Text.Font = previousFont; }
        }
        static GUIStyle BeaconStyle(GUIStyle native, int size, FontStyle weight)
        {
            GUIStyle style = new GUIStyle(native) { fontSize = size, fontStyle = weight, alignment = TextAnchor.UpperLeft,
                wordWrap = false, clipping = TextClipping.Overflow, fixedWidth = 0f, fixedHeight = 0f,
                padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0), contentOffset = Vector2.zero };
            style.normal.textColor = Color.white;
            return style;
        }
        public static SDBeaconLabelLayout BeaconLabelRects(Vector2 beamUi, string title, string status)
        {
            EnsureBeaconLabelStyles();
            Vector2 center = beamUi + new Vector2(0f, -20f);
            Rect square = new Rect(center.x - BeaconIconSquareSize / 2f, center.y - BeaconIconSquareSize / 2f, BeaconIconSquareSize, BeaconIconSquareSize);
            Rect art = square.ContractedBy(BeaconIconInset);
            float x = square.xMax + 10f;
            Rect titleRect = new Rect(x, square.y, beaconTitleStyle.CalcSize(new GUIContent(title ?? "")).x + BeaconLabelOutline * 2f, BeaconLabelLineHeight);
            Rect statusRect = new Rect(x, square.y + BeaconLabelLineHeight, beaconStatusStyle.CalcSize(new GUIContent(status ?? "")).x + BeaconLabelOutline * 2f, BeaconLabelLineHeight);
            Rect bounds = Rect.MinMaxRect(square.x, square.y - BeaconLabelOutline,
                Mathf.Max(square.xMax, Mathf.Max(titleRect.xMax, statusRect.xMax)) + BeaconLabelOutline, square.yMax + BeaconLabelOutline);
            return new SDBeaconLabelLayout(bounds, square, art, titleRect, statusRect);
        }
        static void DrawBeaconText(Rect rect, string text, GUIStyle style, Color color)
        {
            GUI.color = new Color(0f, 0f, 0f, .9f);
            for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
                if (x != 0 || y != 0) GUI.Label(new Rect(rect.x + x * BeaconLabelOutline, rect.y + y * BeaconLabelOutline, rect.width, rect.height), text, style);
            GUI.color = color; GUI.Label(rect, text, style);
        }
        public static void DrawBeaconLabels(Map map)
        {
            if (map == null || map != Find.CurrentMap || Find.Camera == null || SDService.Registry == null || Event.current?.type != EventType.Repaint) return;
            Color previousColor = GUI.color;
            try
            {
                foreach (CallRecord call in SDService.Registry.calls)
                {
                    if (call.map != map || call.fleetOrderId != 0 || call.phase == CallPhase.Flight || call.phase == CallPhase.Cancelled || OneTrueFlagSupport.IsRetaliation(call) || !call.beacon.InBounds(map)) continue;
                    SDStratagemPresentation presentation = StratagemPhases.ForCall(call, map);
                    string status = StratagemPhases.PhaseLabel(presentation);
                    if (status == null || !BeaconVisible(call, map) && presentation.Phase != SDStratagemPhase.Impact) continue;
                    Vector3 screen = Find.Camera.WorldToScreenPoint(call.beacon.ToVector3Shifted() + Vector3.forward * 2f);
                    if (screen.z <= 0 || Screen.width <= 0 || Screen.height <= 0) continue;
                    string name = (StratagemDef.For(call.kind).label ?? SDCommands.ShortLabel(call.kind)).ToUpperInvariant();
                    SDBeaconLabelLayout layout = BeaconLabelRects(new Vector2(screen.x * UI.screenWidth / Screen.width, (Screen.height - screen.y) * UI.screenHeight / Screen.height), name, status);
                    if (layout.Bounds.xMax < 0 || layout.Bounds.x > UI.screenWidth || layout.Bounds.yMax < 0 || layout.Bounds.y > UI.screenHeight) continue;
                    GUI.color = Color.white; Widgets.DrawBoxSolid(layout.IconSquare, new Color(.025f, .03f, .025f, .55f));
                    GUI.color = BeaconStatusColor; Widgets.DrawTextureFitted(layout.IconArt, SDCommands.WhiteIcon(call.kind), 1f);
                    SDStratagemButton.DrawIconFrame(layout.IconArt, BeaconStatusColor);
                    DrawBeaconText(layout.Title, name, beaconTitleStyle, StratagemPhases.PhaseColor(call.kind));
                    DrawBeaconText(layout.Status, status, beaconStatusStyle, BeaconStatusColor);
                }
            }
            finally { GUI.color = previousColor; }
        }
        static void DrawBeaconColumn(Vector3 emitter, Vector3 top, float pulse, Color color, int queue)
        {
            DrawFlatBeam(emitter, top, 3.6f * pulse, new Color(color.r, color.g, color.b, .28f), queue);
            DrawFlatBeam(emitter, top, 2f * pulse, new Color(color.r, color.g, color.b, .95f), queue);
            DrawBeaconCore(emitter, top, .24f, queue);
        }
        static void DrawBeaconCore(Vector3 a, Vector3 b, float width, int queue = -1)
        {
            // The soft Beam texture's opaque strip is subpixel at ordinary zoom.
            // A solid white center stays legible inside the broad source-textured
            // red/blue column, whose shaded surround is wider than the beacon body.
            if (beaconCoreMaterial == null)
                beaconCoreMaterial = MaterialPool.MatFrom(new MaterialRequest(BaseContent.WhiteTex, ShaderDatabase.TransparentPostLight, Color.white));
            Material material = beaconCoreMaterial;
            if (queue >= 0 && !queuedBeaconCoreMaterials.TryGetValue(queue, out material))
            {
                material = new Material(beaconCoreMaterial) { name = "SD_BeaconWhiteCore@" + queue, renderQueue = queue };
                queuedBeaconCoreMaterials.Add(queue, material);
            }
            if (queue >= SignalRenderQueue) { a.y = SignalDrawAltitude; b.y = SignalDrawAltitude; }
            Vector3 delta = b - a;
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS((a + b) * .5f + Vector3.up * .002f,
                Quaternion.AngleAxis(delta.AngleFlat(), Vector3.up), new Vector3(width, 1, delta.MagnitudeHorizontal())),
                material, 0);
        }
        public static void DrawFlatBeam(Vector3 a, Vector3 b, float width, Color color, int queue = -1)
        {
            if (queue >= SignalRenderQueue) { a.y = SignalDrawAltitude; b.y = SignalDrawAltitude; }
            Vector3 delta = b - a;
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS((a + b) * .5f,
                Quaternion.AngleAxis(delta.AngleFlat(), Vector3.up), new Vector3(width, 1, delta.MagnitudeHorizontal())),
                queue >= 0 ? MatQueued("Effects/Beam", color, queue) : Mat("Effects/Beam", color), 0);
        }
        public static void DrawShips(Map map)
        {
            GameComponent_SD registry = SDService.Registry;
            if (registry == null) return;
            foreach (ContractRecord contract in registry.contracts.Where(c => c.map == map && ShipVisible(c)))
            {
                ShipPresentation.Draw(contract, map);
            }
        }
        public static Vector3 ShipCenter(ContractRecord contract, Map map)
        {
            int slot = contract.orbitSlot >= 0 ? contract.orbitSlot : ((contract.id - 1) & 3);
            Vector3 p = OrbitSource(map, slot);
            bool departed = contract.departureTick >= 0
                && (contract.state == ContractState.Withdrawing || contract.state == ContractState.Terminated);
            int arrivalPoseTick = departed ? contract.departureTick : Tick;
            if ((contract.state == ContractState.Operational || departed) && contract.operationalTick >= 0
                && arrivalPoseTick < contract.operationalTick + ArrivalShadowTicks)
            {
                // If the hire terminates during ingress, withdraw from the actual
                // arrival pose instead of snapping forward to the station first.
                p = FtlArrival.Center(map, slot, arrivalPoseTick - contract.operationalTick);
            }
            // Already committed support can outlast service expiry. Preserve the
            // clamped departed source instead of snapping it to the empty station
            // when the registry changes Withdrawing to Terminated.
            if (departed)
            {
                Vector3 forward = OrbitForward(slot);
                p += forward * (DepartureDistance(map, p, forward)
                    * Mathf.Pow(Mathf.Clamp01((Tick - contract.departureTick) / 480f), 1.35f));
            }
            return p;
        }
        public static float DepartureDistance(Map map, Vector3 start, Vector3 forward)
        {
            if (map == null) return 0;
            float margin = ShipPresentation.HullSize * .5f + 4f;
            if (Mathf.Abs(forward.x) >= Mathf.Abs(forward.z))
                return Mathf.Max(0f, forward.x >= 0 ? map.Size.x + margin - start.x : start.x + margin);
            return Mathf.Max(0f, forward.z >= 0 ? map.Size.z + margin - start.z : start.z + margin);
        }
        public static void DrawCall(CallRecord call, Map map)
        {
            if (call.map == map && map == Find.CurrentMap && StratagemRegistryV1.HasProvider(call.kind)) ExternalCalls.Draw(call);
            if (call.kind == StratagemKind.Railcannon) RailcannonBeam.Draw(call, map, Tick);
            if (OrbitalBarrages.IsBarrage(call.kind)) OrbitalBarrages.DrawMuzzleFlashes(call, map);
            else if (call.kind==StratagemKind.Precision && call.firingAnnounced && call.phase==CallPhase.Beacon)
                EagleBlastRenderer.PrecisionMuzzle(call,map,Tick-(call.startTick-OrbitalFireLeadTicks));
            if (BeaconVisible(call, map))
            {
                Vector3 p = call.beacon.ToVector3ShiftedWithAltitude(AltitudeLayer.MoteOverhead);
                bool fogged = call.beacon.Fogged(map);
                int baseQueue = fogged ? SignalRenderQueue : -1;
                if (fogged) p.y = SignalDrawAltitude;
                float opening = BeaconOpening(call, Tick);
                float pulse = .9f + .1f * Mathf.Sin(Tick * .15f);
                Color beaconColor = BeaconColor(call.kind);
                float sample = opening * 7f;
                int lower = Mathf.FloorToInt(sample);
                float blend = sample - lower;
                // Eight registered generated sprites follow native Deploy pose
                // references. They approximate the source lid motion, with an
                // upright body and blends only between neighboring pose images.
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p, Quaternion.identity, new Vector3(BeaconSpriteSize, 1, BeaconSpriteSize)),
                    MatQueued(BeaconPosePath(lower), new Color(1, 1, 1, 1f - blend), baseQueue), 0);
                if (blend > 0f)
                {
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p + new Vector3(0, .0005f, 0), Quaternion.identity, new Vector3(BeaconSpriteSize, 1, BeaconSpriteSize)),
                        MatQueued(BeaconPosePath(lower + 1), new Color(1, 1, 1, blend), baseQueue), 0);
                }
                // The single measured emitter mask/anchor belongs to the fully
                // deployed source pose, so no light can float over a moving lid.
                if (opening >= 1f)
                {
                    Vector3 emitter = BeaconEmitter(call), top = emitter + Vector3.forward * BeaconBeamHeight;
                    if (fogged) { emitter.y = SignalDrawAltitude; top.y = SignalDrawAltitude; }
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p + new Vector3(0, .0015f, 0), Quaternion.identity, new Vector3(BeaconSpriteSize, 1, BeaconSpriteSize)),
                        MatQueued("Things/BallLens", new Color(beaconColor.r, beaconColor.g, beaconColor.b, 1f), baseQueue), 0);
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(emitter, Quaternion.identity, new Vector3(1.5f, 1, 1.5f)),
                        MatQueued("Effects/LaserGlow", new Color(beaconColor.r, beaconColor.g, beaconColor.b, .16f * pulse), baseQueue), 0);
                    // One emissive column after map lighting and under the airborne pod.
                    // BeaconVisible retires it on impact before any ground hardware rises.
                    DrawBeaconColumn(emitter, top, pulse, beaconColor, SignalRenderQueue);
                }
                if (call.phase == CallPhase.Beacon && (call.kind == StratagemKind.Precision || call.kind == StratagemKind.Activate)) return;
            }
            DrawStrafe(call, map);
            DrawLaser(call, map);
        }
    }
    public interface ISDOrbitalVisual { SDProjectileVisual Visual { get; set; } }
    public sealed class SDProjectileVisual : IExposable
    {
        public int callId;
        public Vector3 source, destination;
        public float initialHeight;
        public float tracerLength;
        public float tracerWidth, tracerGlowWidth;
        public bool stationaryTrail, trailHasPrevious, compactShell;
        public Vector3 trailPrevious;
        public int trailSampleTick = -1;
        public bool precision;
        public void ExposeData()
        {
            Scribe_Values.Look(ref callId, "sdCallId", 0);
            Scribe_Values.Look(ref source, "source"); Scribe_Values.Look(ref destination, "destination");
            Scribe_Values.Look(ref initialHeight, "initialHeight"); Scribe_Values.Look(ref precision, "precision");
            Scribe_Values.Look(ref tracerLength, "tracerLength", 0f);
            Scribe_Values.Look(ref tracerWidth, "tracerWidth", 0f);
            Scribe_Values.Look(ref tracerGlowWidth, "tracerGlowWidth", 0f);
            Scribe_Values.Look(ref stationaryTrail, "stationaryTrail", false);
            Scribe_Values.Look(ref compactShell, "compactShell", false);
            Scribe_Values.Look(ref trailHasPrevious, "trailHasPrevious", false);
            Scribe_Values.Look(ref trailPrevious, "trailPrevious");
            Scribe_Values.Look(ref trailSampleTick, "trailSampleTick", -1);
        }
        public Vector3 Position(SD380Shell projectile)
            => Vector3.Lerp(destination, source, projectile.HeightFraction).WithY(Effects.SignalDrawAltitude);
        public void Draw(SD380Shell projectile)
        {
            Vector3 head = Position(projectile), direction = (source - destination).Yto0().normalized;
            if (direction.sqrMagnitude < .5f) direction = Vector3.forward;
            if (compactShell)
            {
                OrbitalStreak.Draw(head, direction, (source - head).MagnitudeHorizontal());
                return;
            }
            float length = Mathf.Min(tracerLength > 0f ? tracerLength : 1.1f, (source - head).MagnitudeHorizontal());
            Vector3 tail = head + direction * length;
            Effects.DrawFlatBeam(head, tail, tracerGlowWidth, new Color(1, .27f, .02f, .3f), Effects.SignalRenderQueue);
            Effects.DrawFlatBeam(head, tail, tracerWidth, new Color(1, .87f, .5f, .95f), Effects.SignalRenderQueue);
        }
        public Vector3 Position(SDPrecisionShell projectile)
        {
            float f = Mathf.Clamp01(projectile.RemainingTicks / (float)Math.Max(1, projectile.InitialTicks));
            return Vector3.Lerp(destination, source, f).WithY(Effects.SignalDrawAltitude);
        }
        public void Draw(SDPrecisionShell projectile)
        {
            Vector3 head = Position(projectile), direction = (source - destination).Yto0().normalized;
            if (direction.sqrMagnitude < .5f) direction = Vector3.forward;
            if (compactShell)
            {
                OrbitalStreak.Draw(head, direction, (source - head).MagnitudeHorizontal());
                return;
            }
            // A newly emitted streak begins at the muzzle, rather than extending
            // behind the visible ship while its head is still near that muzzle.
            float length = Mathf.Min(tracerLength > 0f ? tracerLength : precision ? 14f : 6f,
                (source - head).MagnitudeHorizontal());
            Vector3 tail = head + direction * length;
            float coreWidth = tracerWidth > 0 ? tracerWidth : precision ? .26f : .13f;
            float glowWidth = tracerGlowWidth > 0 ? tracerGlowWidth : precision ? .8f : .4f;
            if (stationaryTrail)
            {
                Effects.DrawFlatBeam(head, tail, glowWidth, new Color(1, .27f, .02f, .3f), Effects.SignalRenderQueue);
                Effects.DrawFlatBeam(head, tail, coreWidth, new Color(1, .87f, .5f, .95f), Effects.SignalRenderQueue);
            }
            else
            {
                Effects.DrawFlatBeam(head, tail, coreWidth, new Color(1, .87f, .5f, .95f), Effects.SignalRenderQueue);
                Effects.DrawFlatBeam(head, tail, glowWidth, new Color(1, .27f, .02f, .3f), Effects.SignalRenderQueue);
            }
        }
    }

    public sealed class SDPrecisionShell : Projectile_Explosive, ISDOrbitalVisual
    {
        SDProjectileVisual visual;
        int initialTicks;
        bool descentClock;
        public SDProjectileVisual Visual { get => visual; set => visual = value; }
        public int RemainingTicks => Math.Max(0, ticksToImpact);
        public int InitialTicks => initialTicks > 0 ? initialTicks : Math.Max(1, Mathf.CeilToInt(StartingTicksToImpact));
        public override void Launch(Thing launcher, Vector3 origin, LocalTargetInfo usedTarget, LocalTargetInfo intendedTarget, ProjectileHitFlags hitFlags, bool preventFriendlyFire = false, Thing equipment = null, ThingDef targetCoverDef = null)
        {
            base.Launch(launcher, origin, usedTarget, intendedTarget, hitFlags, preventFriendlyFire, equipment, targetCoverDef);
            initialTicks = Math.Max(1, ticksToImpact);
            if (visual?.precision != true || visual.initialHeight <= 0f) return;
            // CE descends at 100 units/s. The ship's map distance affects the
            // angle of the streak, never the duration of this overhead shot.
            destination = visual.destination;
            descentClock = true;
            ticksToImpact = lifetime = initialTicks = DescentTicks(visual.initialHeight);
        }
        internal static int DescentTicks(float height) => SDStrafeRound.DescentTicks(height, 100f);
        protected override int MaxTickIntervalRate => 1;
        // Native interception and the streak must advance together. Preserve
        // base movement and the saved timer on shots fired before 0.4.57.
        public override Vector3 ExactPosition => descentClock
            ? Vector3.Lerp(destination, origin, RemainingTicks / (float)InitialTicks).WithY(def.Altitude)
            : base.ExactPosition;
        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref visual, "sdOrbitalVisual");
            Scribe_Values.Look(ref initialTicks, "sdVanillaInitialTicks", 0);
            Scribe_Values.Look(ref descentClock, "sdPrecisionDescent", false);
        }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false) { if (visual == null) base.DrawAt(drawLoc, flip); else visual.Draw(this); }
        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            bool reached=!blockedByShield && Map != null && Position.InBounds(Map) && Position.GetRoof(Map)?.isThickRoof != true;
            if (reached)
            { Effects.RecordPresentationContact(visual?.callId ?? -1); Effects.DestroyRoofs(Map, Position, 7f); }
            Effects.NativeImpacts++;
            var strike=reached ? new MapComponent_SDEagleBlast.AirstrikeImpact(this, ThingDefOf.Explosion) : default;
            base.Impact(hitThing, blockedByShield);
            if (reached) strike.Finish();
        }
    }
    public sealed class MapComponent_SDEffects : MapComponent
    {
        public MapComponent_SDEffects(Map map) : base(map) { }
        public override void MapComponentDraw()
        {
            Effects.DrawShips(map);
            if (SDService.Registry == null) return;
            foreach (CallRecord call in SDService.Registry.calls.Where(c => c.map == map)) Effects.DrawCall(call, map);
        }
        public override void MapComponentUpdate()
        {
            VanillaGatlingAudio.Tick();
            if (SDService.Registry == null) return;
            foreach (CallRecord call in SDService.Registry.calls.Where(c => c.map == map)) Effects.MaintainAudio(call, map);
            Effects.PruneAudio(SDService.Registry.calls);
        }
        public override void MapComponentOnGUI() => Effects.DrawBeaconLabels(map);
        public override void MapRemoved() { Effects.ResetAudio(); }
    }
}

