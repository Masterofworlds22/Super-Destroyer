using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    [StaticConstructorOnStartup]
    internal static class RailcannonBeam
    {
        static readonly Material beam = Layer("Effects/Beam", 2);
        static readonly Material glow = Layer("Effects/LaserGlow", 1);
        static readonly MaterialPropertyBlock tint = new MaterialPropertyBlock();
        static readonly Color Red = new Color(1f, .045f, .013f);
        static readonly Color Ice = new Color(.30f, .78f, 1f);

        internal static void Draw(CallRecord call, Map map, int now)
        {
            if (map != Find.CurrentMap || Find.CameraDriver == null) return;
            bool locked = call.phase == CallPhase.Beacon;
            int age = now - call.endTick;
            if (!locked && (call.phase != CallPhase.Complete || !call.firingAnnounced || age < 0 || age >= 19)) return;

            float altitude = Effects.SignalDrawAltitude + .003f;
            Vector3 source = (locked ? Effects.CallSkySource(call, map) : call.lastPosition).WithY(altitude);
            Vector3 target = (locked ? OrbitalRailcannon.Aim(call) : call.position).WithY(altitude);
            var view = Find.CameraDriver.CurrentViewRect.ExpandedBy(5);
            if (Mathf.Max(source.x, target.x) < view.minX || Mathf.Min(source.x, target.x) > view.maxX + 1 ||
                Mathf.Max(source.z, target.z) < view.minZ || Mathf.Min(source.z, target.z) > view.maxZ + 1) return;

            if (locked)
            {
                float t = Mathf.Clamp01((now - call.landedTick) / (float)Mathf.Max(1, call.startTick - call.landedTick));
                float power = Mathf.SmoothStep(0, 1, t);
                Vector3 point = Vector3.Lerp(call.beacon.ToVector3Shifted().WithY(altitude), target,
                    Mathf.SmoothStep(0, 1, t * 3.25f));
                float pulse = .83f + .17f * Mathf.Sin((now - call.landedTick) * .42f);
                Line(source, point, .65f, Red, .24f * pulse);
                Line(source, point, .14f + .08f * power, Red, .98f);
                Spot(source, .8f + 1.7f * power, Red, .9f);
                Spot(point, 1.3f, Red, .8f * pulse);
                Spot(point, .32f, Color.white, .7f + .3f * power);
                if (call.target != null)
                {
                    // Four contracting ticks point at the same moving center
                    // as the designator without painting over the target.
                    float gap = .42f + (1 - power) * 1.25f;
                    for (int i = 0; i < 4; i++)
                    {
                        Vector3 axis = Effects.OrbitForward(i);
                        Line(point + gap * axis, point + (gap + .35f) * axis, .20f, Red, pulse);
                    }
                }
                return;
            }

            float flare = Mathf.Exp(-age * .29f), ion = 1f - Mathf.SmoothStep(0, 1, age / 19f);
            // The native interceptor owns the shield flash. Do not draw a
            // second, successful-looking streak all the way to the victim.
            if (call.presentationFirstContactTick >= 0)
            {
                Line(source, target, .96f + age * .068f, Ice, ion * .60f);
                Line(source, target, .24f + .57f * flare, Color.white, ion);
            }
            Spot(source, 5f, Ice, flare);
            Spot(source, 2.25f, Color.white, flare);
        }

        static Material Layer(string path, int order) => new Material(ShaderDatabase.TransparentPostLight)
        {
            name = "SD_Rail" + path, mainTexture = ContentFinder<Texture2D>.Get(path),
            renderQueue = Effects.SignalRenderQueue + order
        };

        static void Spot(Vector3 at, float size, Color color, float strength)
            => Paint(glow, at, Quaternion.identity, size, size, color, strength);

        static void Line(Vector3 from, Vector3 to, float width, Color color, float strength)
        {
            Vector3 delta = to - from;
            float length = delta.MagnitudeHorizontal();
            if (length < .005f) return;
            Paint(beam, (from + to) * .5f, Quaternion.AngleAxis(delta.AngleFlat(), Vector3.up),
                width, length, color, strength);
        }

        static void Paint(Material mat, Vector3 at, Quaternion angle, float width, float length, Color color, float alpha)
        {
            if (alpha < .01f) return;
            color.a = alpha;
            tint.Clear();
            tint.SetColor("_Color", color);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(at, angle, new Vector3(width, 1f, length)),
                mat, 0, null, 0, tint);
        }
    }
}
