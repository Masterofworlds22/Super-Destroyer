using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SuperDestroyer
{
    public static partial class SentryPresentation
    {
        sealed class GroundFootMesh
        {
            public Mesh mesh;
            public float minSourceZ;
        }
        struct GroundFootVertex
        {
            public Vector3 source;
            public Vector2 uv;
            public GroundFootVertex(Vector3 source, Vector2 uv) { this.source = source; this.uv = uv; }
        }
        static readonly Dictionary<int, GroundFootMesh> groundFootMeshes = new Dictionary<int, GroundFootMesh>();
        static HellpodArtExtension groundMeshOwner;

        static float LandingPhase(HellpodArtExtension art, int impactTick)
            => Mathf.Clamp01((SDService.Tick - impactTick) / (float)Mathf.Max(1, art.groundFoldTicks));
        public static float GroundFootPhaseFor(Thing_SDSentryDelivery pod)
            => pod.Landed ? LandingPhase(pod.Art, pod.impactTick) : 0f;

        public static float GroundFootAngleFor(float phase)
        {
            // The ground limits downward flex. Rebound twice and lose energy
            // on each return. At the end, both angle and velocity reach zero.
            float t = Mathf.Clamp01(phase);
            return (19f - 26f * Mathf.Cos(4.8f * Mathf.PI * t)) * (1f - t) * (1f - t);
        }

        static Vector3 ProjectGroundSource(Vector3 source, float scale)
            => new Vector3(source.x, 0, .866025404f * source.y + .5f * source.z) * scale;
        static GroundFootMesh GroundMeshFor(HellpodArtExtension art, int foot, float phase)
        {
            if (groundMeshOwner != art)
            {
                foreach (GroundFootMesh old in groundFootMeshes.Values) if (old.mesh != null) UnityEngine.Object.Destroy(old.mesh);
                groundFootMeshes.Clear(); groundMeshOwner = art;
            }
            int frame = Mathf.Clamp(Mathf.RoundToInt(phase * 128), 0, 128), key = frame * 3 + foot;
            if (groundFootMeshes.TryGetValue(key, out GroundFootMesh cached)) return cached;
            // The braking sprite already has open plates. Start from the same
            // deployed rig instead of replaying the buried, folded source poses.
            var poses = art.groundFootPoses;
            HellpodFootTransform rest = poses[poses.Count - 1].feet[foot];
            Vector3 center = rest.center;
            Vector3 u = rest.axisU * art.groundFootCanvasMetres * .5f;
            Vector3 v = rest.axisV * art.groundFootCanvasMetres * .5f;
            if (frame < 128)
            {
                // Pin the painted hinge at row 428 of the 512 px canvas.
                // Rotate the physical plane around its local U axis before
                // projection so each plate foreshortens in its own direction.
                Vector3 raised = Quaternion.AngleAxis(GroundFootAngleFor(frame / 128f), rest.axisU.normalized) * v;
                center += (raised - v) * ((428f - 256f) / 256f);
                v = raised;
            }
            var original = new List<GroundFootVertex> {
                new GroundFootVertex(center - u - v, new Vector2(0, 0)),
                new GroundFootVertex(center + u - v, new Vector2(1, 0)),
                new GroundFootVertex(center + u + v, new Vector2(1, 1)),
                new GroundFootVertex(center - u + v, new Vector2(0, 1))
            };
            // Clip the physical plane at source Z=0, before camera projection.
            // A horizontal image crop cannot represent these independently
            // hinged feet passing through the ground.
            var clipped = new List<GroundFootVertex>();
            GroundFootVertex previous = original[original.Count - 1];
            foreach (GroundFootVertex current in original)
            {
                bool currentAbove = current.source.z >= 0, previousAbove = previous.source.z >= 0;
                if (currentAbove != previousAbove)
                {
                    float fraction = previous.source.z / (previous.source.z - current.source.z);
                    Vector3 crossing = Vector3.Lerp(previous.source, current.source, fraction); crossing.z = 0;
                    clipped.Add(new GroundFootVertex(crossing, Vector2.Lerp(previous.uv, current.uv, fraction)));
                }
                if (currentAbove) clipped.Add(current);
                previous = current;
            }
            cached = new GroundFootMesh { minSourceZ = clipped.Count == 0 ? 0 : clipped.Min(p => p.source.z) };
            if (clipped.Count >= 3)
            {
                Vector3[] vertices = clipped.Select(p => ProjectGroundSource(p.source, art.groundWorldScale)).ToArray();
                float area = 0;
                for (int n = 0; n < vertices.Length; n++)
                { Vector3 next = vertices[(n + 1) % vertices.Length]; area += vertices[n].x * next.z - next.x * vertices[n].z; }
                var triangles = new List<int>();
                for (int n = 1; n + 1 < vertices.Length; n++)
                {
                    triangles.Add(0); triangles.Add(area > 0 ? n + 1 : n); triangles.Add(area > 0 ? n : n + 1);
                }
                cached.mesh = new Mesh { name = "SD_GroundFoot_" + key };
                cached.mesh.vertices = vertices; cached.mesh.uv = clipped.Select(p => p.uv).ToArray();
                cached.mesh.triangles = triangles.ToArray(); cached.mesh.normals = vertices.Select(p => Vector3.up).ToArray();
                cached.mesh.RecalculateBounds();
            }
            groundFootMeshes[key] = cached; return cached;
        }

        // The personnel carrier and equipment/sentry shells share one set of
        // meshes and one impact clock. Keep their original map lighting queues.
        public static int DrawGroundFeet(HellpodArtExtension art, Vector3 anchor, int impactTick,
            float opacity, bool personnel, out float minSourceZ)
        {
            int drawn = 0;
            minSourceZ = 0;
            Color color = new Color(1, 1, 1, opacity);
            Material footMaterial = MaterialFor(art.groundFootPath, personnel ? 2789 : 2989);
            float phase = LandingPhase(art, impactTick);
            for (int n = 0; n < 3; n++)
            {
                GroundFootMesh foot = GroundMeshFor(art, n, phase);
                minSourceZ = Mathf.Min(minSourceZ, foot.minSourceZ);
                if (foot.mesh == null || footMaterial == null || color.a <= .001f) continue;
                properties.Clear(); properties.SetColor("_Color", color);
                Graphics.DrawMesh(foot.mesh, Matrix4x4.Translate(anchor), footMaterial, 0, null, 0, properties); drawn++;
            }
            return drawn;
        }

        // Only the carriage travels inside the well. A deployed gun can aim
        // over the edge, and a standalone sentry has no rim to mask its base.
        static void DrawSentryBase(Building_SDSentry sentry, Vector3 center, Material material, SentryRigPose pose, float size)
        {
            if (material == null || pose.baseOpacity <= .001f) return;
            Color color = new Color(1, 1, 1, pose.baseOpacity);
            Vector3 offset = new Vector3(pose.baseOffset.x, 0, -pose.baseOffset.y) * size;
            if (sentry.Spawned && sentry.callId > 0)
            {
                foreach (var thing in sentry.Map.thingGrid.ThingsListAtFast(sentry.Position))
                {
                    if (!(thing is Thing_SDSentryDelivery pod) || pod.callId != sentry.callId
                        || !pod.Landed || !pod.impactSucceeded || pod.Art?.GroundRegistered != true) continue;
                    Vector3 opening = pod.Art.GroundWellOffset + SentryRimOffset(pod);
                    Vector3 local = offset - opening;
                    // The bases project about .48 cells above their pivot.
                    // Stretch only the below-center travel so even the short
                    // final autocannon pose clears the lip before despawn.
                    if (local.z < 0f) local.z *= 1.75f;
                    properties.Clear(); properties.SetColor("_Color", color);
                    HellpodAperture.Draw(pod.Art, material, properties, center + opening,
                        new Vector2(local.x, local.z),
                        new Vector2(pose.baseAxisX.x, -pose.baseAxisX.y) * size,
                        new Vector2(-pose.baseAxisY.x, pose.baseAxisY.y) * size);
                    return;
                }
            }
            AffinePlane(material, center + offset, 0, size, pose.baseAxisX, pose.baseAxisY, color);
        }

        static bool DrawGroundPod(Thing_SDSentryDelivery pod, Vector3 anchor, out int drawn, out float minSourceZ)
        {
            HellpodArtExtension art = pod.Art;
            Vector3 well = anchor + art.GroundWellOffset;
            anchor += art.GroundMountOffset;
            Color color = new Color(1, 1, 1, pod.Opacity);
            drawn = DrawGroundFeet(art, anchor, pod.impactTick, pod.Opacity, false, out minSourceZ);
            Vector3 center = anchor + new Vector3((.5f - art.groundTopOriginUV.x) * art.groundTopDrawSize,
                0, (art.groundTopOriginUV.y - .5f) * art.groundTopDrawSize);
            bool submitted = AffinePlane(MaterialFor(art.groundTopPath, 2990), center, 0, art.groundTopDrawSize,
                Vector2.right, Vector2.up, color);
            if (!pod.lidEjected)
                Plane(MaterialFor(art.lidPath, 2991), well, 0,
                    new Vector3(art.lidDrawSize, 1, art.lidDrawSize), color);
            return submitted;
        }
    }
}
