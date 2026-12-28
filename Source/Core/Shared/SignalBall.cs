using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // A saved moving entity, rather than a delayed teleport. Its swept cells are checked each tick.
    [StaticConstructorOnStartup]
    public sealed class Thing_SDSignalBall : Thing
    {
        public int callId, flightStart, flightTicks;
        public Vector3 origin, destination, current;
        public bool landingOnRoof;
        public bool flightAudioIssued;
        bool landed;
        static readonly Material[,] flightMaterials = new Material[16, 129];
        public readonly struct FlightPose
        {
            public readonly int frameIndex, nextFrame;
            public readonly float blend;
            public readonly Vector3 scale;
            public FlightPose(int frameIndex, int nextFrame, float blend)
            {
                this.frameIndex = frameIndex; this.nextFrame = nextFrame; this.blend = blend;
                scale = new Vector3(Effects.BeaconSpriteSize, 1, Effects.BeaconSpriteSize);
            }
        }
        public static string FlightFramePath(int index) => index == 0 ? "Things/BallClosed" : "Things/BallTumble" + index.ToString("00");
        public Quaternion FlightFacing
        {
            get
            {
                Vector3 heading = (destination - origin).Yto0();
                // The existing authored sequence visibly rolls toward image-right.
                // Rotate that reference direction onto the saved throw direction.
                return heading.sqrMagnitude < .0001f ? Quaternion.identity
                    : Quaternion.AngleAxis(heading.AngleFlat() - 90f, Vector3.up);
            }
        }
        // Sixteen generated sprites follow sampled 3D views of the source model;
        // runtime pixels are stylized artwork, not original model renders. Keep
        // the registered planes together so the changing views reveal other sides.
        // Saved identity/time owns phase.
        public FlightPose TumbleAtTick(int tick)
        {
            float elapsed = Mathf.Max(0, tick - flightStart);
            float duration = Mathf.Max(1f, flightTicks), initial = (callId & 15) / 16f;
            float phase = initial + elapsed / 24f;
            float settleStart = initial + duration * .8f / 24f;
            if (elapsed >= duration * .8f)
                phase = Mathf.Lerp(settleStart, Mathf.Ceil(settleStart), Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(duration * .8f, duration, elapsed)));
            float sample = Mathf.Repeat(phase, 1f) * 16f;
            int frame = Mathf.FloorToInt(sample);
            return new FlightPose(frame, (frame + 1) % 16, sample - frame);
        }
        static Material FlightFrameMaterial(int frame, float alpha)
        {
            int opacity = Mathf.Clamp(Mathf.RoundToInt(alpha * 128f), 0, 128);
            if (flightMaterials[frame, opacity] == null)
            {
                Texture2D texture = ContentFinder<Texture2D>.Get(FlightFramePath(frame), false) ?? BaseContent.WhiteTex;
                Material pooled = MaterialPool.MatFrom(new MaterialRequest(texture, ShaderDatabase.Transparent, new Color(1, 1, 1, opacity / 128f)));
                flightMaterials[frame, opacity] = new Material(pooled) {
                    name = "SD_SignalBall_Flight_" + frame + "_" + opacity,
                    renderQueue = Effects.SignalRenderQueue
                };
            }
            return flightMaterials[frame, opacity];
        }
        // Physical collision height is separate from the top-down sprite offset.
        // Both ground and rooftop throws are lobs. The swept physical height,
        // rather than ordinary line of sight, decides whether a wall is cleared.
        // Authored overhead release lets a pawn lob from immediately behind cover.
        const float ReleaseHeight = 2.2f, RoofHeight = 2f, ArcRise = 2.5f;
        public static float PhysicalHeight(float fraction, bool roofLanding) => Mathf.Lerp(ReleaseHeight, roofLanding ? RoofHeight : 0f, Mathf.Clamp01(fraction)) + Mathf.Sin(Mathf.Clamp01(fraction) * Mathf.PI) * ArcRise;
        public static float PathHeight(Vector3 from, Vector3 to, float fraction, bool roofLanding)
        {
            fraction = Mathf.Clamp01(fraction);
            float loft = PhysicalHeight(fraction, true);
            if (roofLanding) return loft;
            Vector3 span = (to - from).Yto0();
            float distance = span.magnitude;
            if (distance <= .001f) return 0f;
            // Carry the lob over the final wall, then descend inside the actual
            // destination cell. A shallow multi-cell descent prevented landing
            // immediately beyond cover. This is a continuous authored trajectory,
            // not a collision exemption: a new wall can still block an already
            // airborne ball whose saved destination was on the ground.
            Vector3 direction = span / distance;
            float descentDistance = Mathf.Min(distance, .5f / Mathf.Max(Mathf.Abs(direction.x), Mathf.Abs(direction.z)));
            return loft * Mathf.Clamp01((1f - fraction) * distance / descentDistance);
        }
        public static float FractionAt(Vector3 from, Vector3 to, IntVec3 cell)
        {
            Vector3 span = to - from; span.y = 0;
            Vector3 delta = cell.ToVector3Shifted() - from; delta.y = 0;
            return span.sqrMagnitude <= .001f ? 1f : Mathf.Clamp01(Vector3.Dot(delta, span) / span.sqrMagnitude);
        }
        public static bool CellBlocksArc(Map map, IntVec3 cell, Vector3 from, Vector3 to, bool roofLanding, bool solidLanding = false)
        {
            if (!cell.InBounds(map)) return true;
            if (cell.GetRoof(map)?.isThickRoof == true) return true;
            if (cell.GetEdifice(map)?.def.Fillage != FillCategory.Full) return false;
            // At the endpoint the ball rests on a wall's roof rather than trying
            // to pass through the wall. All earlier full cells need real clearance.
            if (roofLanding && cell == to.ToIntVec3() && (cell.GetRoof(map)?.isThickRoof == false
                || solidLanding && cell.GetEdifice(map)?.def.Fillage == FillCategory.Full)) return false;
            CellInterval(from, to, cell, out float enter, out float exit);
            return Mathf.Min(PathHeight(from, to, enter, roofLanding), PathHeight(from, to, exit, roofLanding)) <= RoofHeight + .05f;
        }
        public static void CellInterval(Vector3 from, Vector3 to, IntVec3 cell, out float enter, out float exit)
        {
            enter = 0f; exit = 1f;
            Vector3 span = to - from;
            ClipAxis(from.x, span.x, cell.x, cell.x + 1f, ref enter, ref exit);
            ClipAxis(from.z, span.z, cell.z, cell.z + 1f, ref enter, ref exit);
            // Native line-of-sight cells should intersect this segment. Retain a
            // conservative finite center sample for a numerical corner mismatch.
            if (enter > exit) enter = exit = FractionAt(from, to, cell);
        }
        static void ClipAxis(float start, float delta, float low, float high, ref float enter, ref float exit)
        {
            if (Mathf.Abs(delta) <= .0001f)
            {
                if (start < low || start > high) { enter = 1f; exit = 0f; }
                return;
            }
            float a = (low - start) / delta, b = (high - start) / delta;
            enter = Mathf.Max(enter, Mathf.Min(a, b)); exit = Mathf.Min(exit, Mathf.Max(a, b));
        }
        public static bool ClearThrowPath(Map map, Vector3 from, Vector3 to, bool roofLanding, bool solidLanding = false)
        {
            IntVec3 first = from.ToIntVec3();
            foreach (IntVec3 cell in GenSight.PointsOnLineOfSight(first, to.ToIntVec3()))
                if (cell != first && CellBlocksArc(map, cell, from, to, roofLanding, solidLanding)) return false;
            return true;
        }
        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            // Loading an already airborne ball does not replay its throw onset,
            // including legacy saves that predate the explicit once-only flag.
            if (respawningAfterLoad) flightAudioIssued = true;
            if (!respawningAfterLoad)
            {
                IntVec3 endpoint = destination.ToIntVec3();
                landingOnRoof = SDCommands.BeaconRoofAllowed(map, endpoint) && (endpoint.Roofed(map)
                    || endpoint.GetEdifice(map)?.def.Fillage == FillCategory.Full);
            }
        }
        public override Vector3 DrawPos
        {
            get
            {
                float fraction = Mathf.Clamp01((SDService.Tick - flightStart) / (float)Mathf.Max(1, flightTicks));
                Vector3 p = Vector3.Lerp(origin, destination, fraction);
                // Only the rendered quad clears the fog layer; swept cells and
                // the physical lob still use their original saved trajectory.
                p.y = Effects.SignalDrawAltitude;
                // Project the same loft and steep terminal drop used by collision.
                // Rooftop sprites finish at their authored map-cell registration.
                float roofRegistration = landingOnRoof ? RoofHeight * fraction : 0f;
                p.z += Mathf.Max(0f, PathHeight(origin, destination, fraction, landingOnRoof) - roofRegistration) * .5f;
                return p;
            }
        }
        public override void ExposeData()
        {
            base.ExposeData(); Scribe_Values.Look(ref callId, "callId"); Scribe_Values.Look(ref flightStart, "flightStart"); Scribe_Values.Look(ref flightTicks, "flightTicks");
            Scribe_Values.Look(ref origin, "origin"); Scribe_Values.Look(ref destination, "destination"); Scribe_Values.Look(ref current, "current"); Scribe_Values.Look(ref landed, "landed");
            Scribe_Values.Look(ref landingOnRoof, "landingOnRoof");
            Scribe_Values.Look(ref flightAudioIssued, "flightAudioIssued");
        }
        protected override void Tick()
        {
            base.Tick(); if (landed) return;
            CallRecord call = SDService.Registry?.GetCall(callId);
            if (call == null || call.phase != CallPhase.Flight) { Destroy(); return; }
            int elapsed = SDService.Tick - flightStart;
            Vector3 next = Vector3.Lerp(origin, destination, Mathf.Clamp01(elapsed / (float)Mathf.Max(1, flightTicks)));
            IntVec3 oldCell = Position, nextCell = next.ToIntVec3();
            IntVec3 lastClear = oldCell;
            foreach (IntVec3 cell in GenSight.PointsOnLineOfSight(oldCell, nextCell))
            {
                if (!cell.InBounds(Map)) { Finish(lastClear); return; }
                if (cell != oldCell && CellBlocksArc(Map, cell, origin, destination, landingOnRoof, true)) { Finish(lastClear); return; }
                lastClear = cell;
            }
            Position = nextCell; current = next; call.position = next;
            if (elapsed >= flightTicks) Finish(nextCell);
        }
        void Finish(IntVec3 cell)
        {
            landed = true; SDService.Registry?.LandCall(callId, cell); Destroy(DestroyMode.Vanish);
        }
        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            BeaconAudio.EndFlight(callId, landed ? "contact" : "ball_despawned");
            base.DeSpawn(mode);
        }
        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            BeaconAudio.EndFlight(callId, landed ? "contact" : "ball_destroyed");
            base.Destroy(mode);
        }
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            FlightPose pose = TumbleAtTick(SDService.Tick);
            Quaternion facing = FlightFacing;
            DrawFlightFrame(Matrix4x4.TRS(DrawPos, facing, pose.scale), pose.frameIndex, 1f - pose.blend);
            if (pose.blend > 0f)
                DrawFlightFrame(Matrix4x4.TRS(DrawPos + new Vector3(0, .0005f, 0), facing, pose.scale), pose.nextFrame, pose.blend);
        }
        static void DrawFlightFrame(Matrix4x4 matrix, int frame, float alpha)
            => Graphics.DrawMesh(MeshPool.plane10, matrix, FlightFrameMaterial(frame, alpha), 0);
    }
}
