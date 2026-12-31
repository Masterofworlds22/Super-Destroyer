using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentryPresentation
    {
        [StaticConstructorOnStartup]
        static class MineArt
        {
            internal sealed class Kit
            {
                public readonly Material body, rotor, device, airborne;
                public Kit(string tag, string plate)
                {
                    body = MaterialFor("Things/Mines/Dispenser" + tag, 2992);
                    rotor = MaterialFor("Things/Mines/Rotor" + tag, 2993);
                    device = MaterialFor("Things/Mines/" + plate, 2986);
                    airborne = MaterialFor("Things/Mines/" + plate, 2997);
                }
            }

            static readonly Kit standard = new Kit("", "MD6");
            static readonly Kit heavy = new Kit("AT", "MD17");
            static readonly Kit fire = new Kit("Fire", "MDI4");
            static readonly Kit gas = new Kit("Gas", "MD8");
            internal static Kit For(StratagemKind kind) => kind switch {
                StratagemKind.MineAT => heavy,
                StratagemKind.MineFire => fire,
                StratagemKind.MineGas => gas,
                _ => standard
            };

            internal static readonly Material lamp = new Material(ShaderDatabase.TransparentPostLight) {
                name = "SD_MineLED", mainTexture = ContentFinder<Texture2D>.Get("Things/Mines/PressureLight"),
                renderQueue = (MatBases.LightOverlay?.renderQueue ?? 3100) + 1
            };
            internal static readonly Material shadow = MaterialFor("Effects/LaserGlow", 2985);
        }

        internal static void DrawDispenser(Building_SDMineDispenser d)
        {
            if (d.Map != Find.CurrentMap || Find.CameraDriver == null
                || !Find.CameraDriver.CurrentViewRect.ExpandedBy(3).Contains(d.Position)) return;
            int now = SDService.Tick, age = now - d.impactTick;
            if (age < SentrySupport.LidEjectionDelayTicks) return;
            float lift = d.retractTick < 0
                ? Mathf.InverseLerp(SentrySupport.LidEjectionDelayTicks, SentrySupport.SetupTicks, age)
                : Mathf.InverseLerp(SentrySupport.RetractionTicks, 5f, now - d.retractTick);
            var center = SentrySupport.Center(d.Position);
            const float width = 1.97f;
            foreach (var item in d.Map.thingGrid.ThingsListAtFast(d.Position))
            {
                if (!(item is Thing_SDSentryDelivery pod) || pod.callId != d.callId) continue;
                if (!pod.lidEjected || pod.Art == null) return;
                var well = center + pod.Art.GroundWellOffset + SentryRimOffset(pod);
                var local = new Vector2(0, .29f - 1.65f * (1f - Mathf.SmoothStep(0, 1, lift)));
                properties.Clear();
                properties.SetColor("_Color", Color.white);
                HellpodAperture.Draw(pod.Art, MineArt.For(d.kind).body, properties, well, local,
                    Vector2.right * width, Vector2.up * width);
                if (lift < 1f) return;

                // Rotate in the plate's plane before projecting it down to an
                // ellipse. Every firing frame puts the sockets over the exits.
                int elapsed = now - d.First;
                int wave = Mathf.Clamp(elapsed / Building_SDMineDispenser.Interval, 0, d.Waves - 1);
                float t = Mathf.SmoothStep(0f, 1f, (elapsed % Building_SDMineDispenser.Interval) / (float)Building_SDMineDispenser.Interval);
                float angle = Mathf.Lerp(d.Bearing(wave), d.Bearing(Mathf.Min(wave + 1, d.Waves - 1)) + 360f / d.Ports, t) * Mathf.Deg2Rad;
                float x = Mathf.Cos(angle), y = Mathf.Sin(angle);
                Vector3 head = well + Vector3.forward * (local.y + .156f * width) + Vector3.up * .003f;
                AffinePlane(MineArt.For(d.kind).rotor, head, 0, width, new Vector2(.742f * x, .481f * y),
                    new Vector2(-.742f * y, .481f * x), Color.white);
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
            Plane(MineArt.lamp, pos, 0, scale, tint);
            tint.a *= mine.pressed ? .84f : .48f + .17f * pulse;
            float size = mine.pressed ? 1.17f : .8f;
            Plane(RelayArt.glow, pos - Vector3.forward * (heavy ? .164f : .13f), 0, new Vector3(size, 1, size), tint);
        }

        internal static void DrawMineFlight(Map map, SDMineFlight shot, int tick)
        {
            float u = Mathf.InverseLerp(shot.start, shot.end, tick);
            Vector3 ground = Vector3.Lerp(shot.from.ToVector3Shifted(), shot.to.ToVector3Shifted(), u);
            var cell = ground.ToIntVec3();
            if (!cell.InBounds(map) || cell.Fogged(map)) return;
            float arc = 4f * u * (1f - u);
            ground.y = AltitudeLayer.FloorEmplacement.AltitudeFor();
            Plane(MineArt.shadow, ground, 0, new Vector3(.82f, 1, .51f), new Color(0, 0, 0, .7f - .32f * arc));
            var pos = ground + Vector3.forward * ((1f - u) * .65f + (shot.end - shot.start) * .067f * arc);
            pos.y = AltitudeLayer.MoteOverhead.AltitudeFor();
            float size = .69f + .19f * u + .19f * arc;
            bool heavy = shot.kind == StratagemKind.MineAT;
            if (heavy) size *= 1.12f / .88f;
            Plane(MineArt.For(shot.kind).airborne, pos, 360f * u, new Vector3(size, 1, size), Color.white);
        }
    }
}
