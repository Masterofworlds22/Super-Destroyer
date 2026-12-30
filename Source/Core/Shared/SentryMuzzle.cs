using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public static partial class SentryPresentation
    {
        // The registered launch points sit inside the top-down sprites.
        // Keep those points for ballistics. Rows are measured on the 512 px art.
        const float BarrelLip = 38f / 512f;
        const float MachineGunLip = 39f / 512f;
        const float TubeLip = 55f / 512f;
        static readonly bool recordTracers = SDArgs.Native;

        // The A/MG head shares the fixed Hellpod rails. Scale the receiver about
        // its bearing without widening the barrel or moving the firing socket.
        // ClipMesh resolves eight-pixel steps on the 512px art. Match both
        // pieces at the same point so no gap opens as the head turns or rises.
        const float MachineGunTubeEnd = 192f / 512f;
        const float MachineGunCollar = 264f / 512f;
        static void DrawMachineGunHead(Building_SDSentry gun, Vector3 head, Vector2 pivot,
            float angle, float size, float opacity)
        {
            Material material = MaterialFor(HeadPathFor(gun));
            Color tint = new Color(1f, 1f, 1f, opacity);
            float scale = (pivot.y - MachineGunTubeEnd) / (pivot.y - MachineGunCollar);
            Vector3 arm = new Vector3(pivot.x - .5f, 0f, .5f - pivot.y).RotatedBy(angle) * size;
            Vector3 receiver = head + arm * (1f - scale);
            AffinePlane(material, head, angle, size, Vector2.right, Vector2.up, tint, 0f, MachineGunTubeEnd);
            AffinePlane(material, receiver, angle, size * scale, Vector2.right, Vector2.up, tint, MachineGunCollar, 1f);
        }

        internal static float LipOffset(Building_SDSentry gun)
        {
            if (!UsesTopDown(gun)) return 0f;
            var reg = RegistrationFor(gun);
            if (reg?.muzzles == null || reg.muzzles.Count == 0) return 0f;
            float row = gun.kind == StratagemKind.SentryGatling ? reg.rotorMuzzle.y
                : reg.muzzles[gun.lastMuzzleIndex % reg.muzzles.Count].y;
            float lip = gun.kind == StratagemKind.SentryRocket ? TubeLip
                : gun.kind == StratagemKind.SentryMachineGun ? MachineGunLip : BarrelLip;
            return (row - lip) * HeadSizeFor(gun);
        }

        internal static Vector3 VisibleMuzzle(Building_SDSentry gun, Vector3 axis)
        {
            float offset = LipOffset(gun);
            if (gun.kind == StratagemKind.SentryAutocannon && gun.IsOperational && UsesTopDown(gun))
                offset -= CannonRecoil(SDService.Tick - gun.lastEmissionTick);
            return MuzzleFor(gun, gun.lastMuzzleIndex) + axis * offset;
        }

        // Clip only while a round is leaving its own barrel. A distant round,
        // or one whose launcher has gone, draws independently of the gun.
        internal readonly struct MuzzleCut
        {
            readonly Vector3 lip, axis;
            readonly float depth, cosine, sine;

            internal MuzzleCut(SDSentryBullet shell, Vector3 p, Vector3 forward)
            {
                this = default;
                // Includes the offset to the lip plus the longest trailing halo.
                float bound = shell.sentryKind == StratagemKind.SentryRocket ? 2.5f : 1.2f;
                if ((p - shell.launchedFrom).Yto0().sqrMagnitude > bound * bound) return;
                var gun = shell.SourceGun;
                if (gun == null || !gun.Spawned ||
                    gun.thingIDNumber != shell.sentryId || gun.Map != shell.Map || !UsesTopDown(gun)) return;
                axis = Vector3.forward.RotatedBy(gun.AimAngle);
                lip = VisibleMuzzle(gun, axis);
                depth = Vector3.Dot(p - lip, axis);
                cosine = Vector3.Dot(forward, axis);
                sine = Mathf.Abs(forward.x * axis.z - forward.z * axis.x);
            }

            // Distance available behind the center along the shot. Include the
            // inside corner of an angled, finite-width quad at the muzzle plane.
            internal float Room(float width)
            {
                if (axis == default) return float.PositiveInfinity;
                float margin = depth - .5f * width * sine;
                if (cosine <= .01f) return margin <= 0 ? float.NegativeInfinity : float.PositiveInfinity;
                return margin / cosine;
            }

            internal bool Clip(ref Vector3 p, Vector3 forward, float width, ref float length)
            {
                float room = Room(width);
                float half = .5f * length;
                if (room >= half) return true;
                length = half + room;
                if (length < .001f) return false;
                // A turning barrel can move sideways between launch and draw.
                // Both centers clear the same plane. Release the lateral pin
                // progressively so the last clipped frame joins the flight line.
                Vector3 attached = lip.WithY(p.y) + axis * (.5f * width * sine) + forward * (.5f * length);
                Vector3 flight = p + forward * (.5f * (half - room));
                p = Vector3.Lerp(attached, flight, room / half);
                return true;
            }
        }

        public static void DrawHotTracer(SDSentryBullet projectile, Vector3 position, Vector3 direction)
        {
            var forward = direction.Yto0().normalized;
            DrawExposedTracer(projectile, position, forward, new MuzzleCut(projectile, position, forward));
        }

        internal static void DrawExposedTracer(SDSentryBullet projectile, Vector3 position, Vector3 forward, MuzzleCut cut)
        {
            bool cannon = projectile.sentryKind == StratagemKind.SentryAutocannon;
            if ((!cannon && !SentrySupport.IsMachineGun(projectile.sentryKind)) || forward.sqrMagnitude < .5f) return;
            float length = cannon ? 1.1f : .9f, core = cannon ? .095f : .065f, glow = cannon ? .28f : .20f;
            float haloLength = length * 1.18f;
            Vector3 p = position.WithY(AltitudeLayer.Projectile.AltitudeFor() + .002f);
            Vector3 halo = p;
            if (!cut.Clip(ref p, forward, core, ref length)) return;
            EnsureGlow();
            if (tracerCoreMaterial == null)
            {
                tracerGlowMaterial = new Material(ShaderDatabase.TransparentPostLight) {
                    mainTexture=glowTexture, color=Color.white, renderQueue=3100 };
                tracerCoreMaterial = new Material(ShaderDatabase.TransparentPostLight) {
                    mainTexture=BaseContent.WhiteTex, color=Color.white, renderQueue=3101 };
            }
            float angle = forward.AngleFlat();
            if (cut.Clip(ref halo, forward, glow, ref haloLength))
                Plane(tracerGlowMaterial,halo,angle,new Vector3(glow,1,haloLength),new Color(1f,.66f,.10f,.82f));
            Plane(tracerCoreMaterial,p+Vector3.up*.001f,angle,new Vector3(core,1,length),new Color(1f,.99f,.79f,1f));
            if (recordTracers && tracerEvidence.Count < 256) tracerEvidence.Add(new TracerDrawSample {
                projectile=projectile.thingIDNumber, kind=projectile.sentryKind, tick=SDService.Tick, frame=Time.frameCount,
                position=p,direction=forward,glowWidth=glow,coreWidth=core,length=length,shader=tracerCoreMaterial.shader.name });
        }
    }

    public sealed partial class SDSentryBullet
    {
        internal Building_SDSentry SourceGun => launcher as Building_SDSentry;

        void DrawRound(Vector3 position, bool flip, Vector3 direction, bool burning)
        {
            Vector3 forward = direction.Yto0().normalized;
            var cut = new SentryPresentation.MuzzleCut(this, position, forward);
            // The native mesh is centered too. Reveal it only when the whole
            // sprite has cleared the lip. The flash and exposed tracer draw first.
            var size = def.graphicData.drawSize;
            if (cut.Room(size.x) >= .5f * size.y) base.DrawAt(position, flip);
            else Comps_PostDraw();
            if (Destroyed) return;
            if (sentryKind == StratagemKind.SentryRocket)
            {
                if (burning) EagleBlastRenderer.RocketMotor(this, position, forward, cut.Room(1.1f));
            }
            else SentryPresentation.DrawExposedTracer(this, position, forward, cut);
        }
    }
}
