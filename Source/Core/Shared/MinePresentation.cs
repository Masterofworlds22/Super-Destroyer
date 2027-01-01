using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentryPresentation
    {
        const float DispenserWidth = 1.97f, ScanUnit = DispenserWidth * (167f / 512f);
        const int FoldTicks = 18, SpinFrames = 12;
        const float ExtendedHeight = .595f, WellOffset = -.2544f;

        [StaticConstructorOnStartup]
        static class MineArt
        {
            internal sealed class Launcher
            {
                readonly Material[] lift = new Material[6], spin = new Material[SpinFrames];

                public Launcher(string tag)
                {
                    string[] names = { "Dispenser" + tag, "Fold" + tag + "25", "Fold" + tag + "27",
                        "Fold" + tag + "29", "Fold" + tag + "31", "Fold" + tag + "33" };
                    for (int i = 0; i < names.Length; i++) lift[i] = MaterialFor("Things/Mines/" + names[i], 2992);
                    for (int i = 0; i < spin.Length; i++)
                        spin[i] = MaterialFor("Things/Mines/Rotor" + tag + (i == 0 ? "" : i.ToString()), 2992);
                }

                public Material Pose(int ticks, float degrees)
                {
                    if (ticks < -6) return lift[Mathf.Clamp((FoldTicks + ticks) / 2, 0, lift.Length - 1)];
                    return spin[Mathf.RoundToInt(Mathf.Repeat(degrees, 60f) / 5f) % SpinFrames];
                }
            }

            internal sealed class Kit
            {
                public readonly Material device, airborne;
                public readonly float led;
                public Kit(string plate, float row)
                {
                    device = MaterialFor("Things/Mines/" + plate, 2986);
                    airborne = MaterialFor("Things/Mines/" + plate, 2997);
                    led = .5f - row / 256f;
                }
            }

            internal static readonly Launcher standard = new Launcher(""), heavy = new Launcher("AT");
            static readonly Kit ap = new Kit("MD6", 124), at = new Kit("MD17", 90),
                fire = new Kit("MDI4", 134), gas = new Kit("MD8", 97);
            internal static Kit For(StratagemKind kind) => kind switch {
                StratagemKind.MineAT => at,
                StratagemKind.MineFire => fire,
                StratagemKind.MineGas => gas,
                _ => ap
            };

            internal static readonly Material lamp = new Material(ShaderDatabase.TransparentPostLight) {
                name = "SD_MineLED", mainTexture = ContentFinder<Texture2D>.Get("Things/Mines/PressureLight"),
                renderQueue = (MatBases.LightOverlay?.renderQueue ?? 3100) + 1
            };
            internal static readonly Material shadow = MaterialFor("Effects/LaserGlow", 2985);
        }

        // The six panels and their pistons rotate with the spindle. One repeating
        // sector contains twelve five-degree views rendered around the vertical axis.
        static float Spin(Building_SDMineDispenser d, int wave)
        {
            bool heavy = d.kind == StratagemKind.MineAT;
            float offset = heavy ? -30f : -22.5f;
            return 5f * Mathf.Round((d.Bearing(wave) + offset) / 5f) + wave * 60f;
        }

        // AT's inner pattern restarts at 15 degrees after the 90 degree outer salvo.
        // Unwrap that turn for animation only. The physical outlets retain their aim.
        static float RotorYaw(Building_SDMineDispenser d, int wave) =>
            Spin(d, wave) + (d.kind == StratagemKind.MineAT && wave >= 4 ? 120f : 0f);

        // The 48 light sockets are six 2x4 grids. Fire eight separate apertures
        // per wave and advance one physical panel. The AT dispenser uses one of
        // three sockets on alternate panels. Only visual origins use this mapping.
        static readonly int[] panel = { 0, 1, 1, 2, 3, 4, 4, 5 };
        static readonly int[] socket = { 0, 6, 7, 1, 2, 4, 5, 3 };
        static readonly Vector2[] smallRack = { new(1.238f, 1.046f), new(1.050f, 1.236f),
            new(.802f, 1.484f), new(.613f, 1.674f) };
        static readonly Vector2[] largeRack = { new(1.187f, 1.054f), new(.917f, 1.325f), new(.653f, 1.590f) };

        internal static Vector3 MineOutlet(Building_SDMineDispenser d, int port)
        {
            bool heavy = d.kind == StratagemKind.MineAT;
            int wave = d.volleys;
            Vector2 rz = heavy ? largeRack[wave / 2] : smallRack[socket[port] / 2];
            float side = heavy ? -.011f : (socket[port] % 2 == 0 ? -.11f : .11f);
            float theta = (Spin(d, wave) + 30f + 60f * ((heavy ? port * 2 : panel[port]) - wave)) * Mathf.Deg2Rad;
            float x = rz.x * Mathf.Sin(theta) + side * Mathf.Cos(theta);
            float y = rz.x * Mathf.Cos(theta) - side * Mathf.Sin(theta);
            // Same 50-degree orthographic projection and center as the frames.
            // Raised center offset includes the registered rim and well position.
            return new Vector3(ScanUnit * x, 0, WellOffset + ExtendedHeight + ScanUnit * (.642788f * y + .766044f * (rz.y - 1.24f)));
        }

        internal static void DrawDispenser(Building_SDMineDispenser d)
        {
            if (d.Map != Find.CurrentMap || Find.CameraDriver == null
                || !Find.CameraDriver.CurrentViewRect.ExpandedBy(3).Contains(d.Position)) return;
            int now = SDService.Tick, elapsed = now - d.First;
            if (now - d.impactTick < SentrySupport.LidEjectionDelayTicks) return;
            int spinTick = elapsed;
            if (d.retractTick >= 0)
            {
                spinTick = d.retractTick - d.First;
                elapsed = Mathf.Min(spinTick, -(now - d.retractTick));
            }
            float lift = Mathf.InverseLerp(SentrySupport.LidEjectionDelayTicks - SentrySupport.SetupTicks, -FoldTicks, elapsed);
            int interval = Building_SDMineDispenser.Interval;
            int wave = Mathf.Clamp(spinTick / interval, 0, d.Waves - 1);
            float t = Mathf.SmoothStep(0, 1, Mathf.Clamp01((spinTick - wave * interval) / (float)interval));
            float yaw = Mathf.Lerp(RotorYaw(d, wave), RotorYaw(d, Mathf.Min(wave + 1, d.Waves - 1)), t);
            if (spinTick < 0)
                yaw = Mathf.Lerp(60f * Mathf.Round(yaw / 60f), yaw, Mathf.SmoothStep(0, 1, 1f + spinTick / 6f));
            if (d.retractTick >= 0)
            {
                // Ease to the nearest matching folded view before lowering.
                float home = 60f * Mathf.Round(yaw / 60f);
                yaw = Mathf.Lerp(yaw, home, Mathf.SmoothStep(0, 1, (now - d.retractTick) / 6f));
            }
            var art = d.kind == StratagemKind.MineAT ? MineArt.heavy : MineArt.standard;
            foreach (var item in d.Map.thingGrid.ThingsListAtFast(d.Position))
            {
                if (!(item is Thing_SDSentryDelivery pod) || pod.callId != d.callId) continue;
                if (!pod.lidEjected || pod.Art == null) return;
                var well = SentrySupport.Center(d.Position) + pod.Art.GroundWellOffset + SentryRimOffset(pod);
                var local = new Vector2(0, ExtendedHeight - 1.85f * (1f - Mathf.SmoothStep(0, 1, lift)));
                properties.Clear();
                properties.SetColor("_Color", Color.white);
                HellpodAperture.Draw(pod.Art, art.Pose(elapsed, yaw), properties, well, local,
                    Vector2.right * DispenserWidth, Vector2.up * DispenserWidth);
                return;
            }
        }

        internal static void DrawMine(Building_SDMine mine)
        {
            Vector3 pos = mine.DrawPos;
            bool heavy = mine.kind == StratagemKind.MineAT;
            float width = heavy ? 1.12f : .88f;
            Vector3 scale = new Vector3(width, 1, width);
            Plane(MineArt.For(mine.kind).device, pos, 0, scale, Color.white);
            float pulse = Mathf.Sin((SDService.Tick - mine.armTick) * .132f);
            Color tint = !mine.Armed ? new Color(1f, .72f, .15f) : mine.pressed
                ? new Color(1f, .94f, .74f) : new Color(1f, .055f, .025f, .87f + pulse * .13f);
            pos.y += .005f;
            Vector3 indicator = pos + Vector3.forward * (MineArt.For(mine.kind).led * width);
            Plane(MineArt.lamp, indicator, 0, scale, tint);
            tint.a *= mine.pressed ? .84f : .48f + .17f * pulse;
            float size = mine.pressed ? 1.17f : .8f;
            Plane(RelayArt.glow, indicator, 0, new Vector3(size, 1, size), tint);
        }

        internal static void DrawMineFlight(Map map, SDMineFlight shot, int tick)
        {
            float u = Mathf.InverseLerp(shot.start, shot.end, tick);
            Vector3 ground = Vector3.Lerp(shot.from.ToVector3Shifted(), shot.to.ToVector3Shifted(), u);
            var cell = ground.ToIntVec3();
            if (!cell.InBounds(map) || cell.Fogged(map)) return;
            float arc = 4f * u * (1f - u);
            ground.y = AltitudeLayer.FloorEmplacement.AltitudeFor();
            // Preserve the old visual start for flights saved before the socket was recorded.
            Vector3 origin = shot.outlet == Vector3.zero ? Vector3.forward * .65f : shot.outlet;
            ground.x += origin.x * (1f - u);
            Plane(MineArt.shadow, ground, 0, new Vector3(.82f, 1, .51f), new Color(0, 0, 0, .7f - .32f * arc));
            var pos = ground + Vector3.forward * (origin.z * (1f - u) + (shot.end - shot.start) * .067f * arc);
            pos.y = AltitudeLayer.MoteOverhead.AltitudeFor();
            float size = Mathf.Lerp(.22f, .69f + .19f * u + .19f * arc, Mathf.SmoothStep(0, 1, u * 5f));
            bool heavy = shot.kind == StratagemKind.MineAT;
            if (heavy) size *= 1.12f / .88f;
            Plane(MineArt.For(shot.kind).airborne, pos, 360f * u, new Vector3(size, 1, size), Color.white);
        }
    }
}
