using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Each piece owns its world endpoints and game-tick age. It never follows
    // its former projectile, and survives that projectile's impact/removal.
    public sealed class Orbital380TrailSegment : IExposable
    {
        public int id, projectileId, callId, bornTick, lifetimeTicks, styleVersion;
        public float widthScale, opacityScale, expansionScale, fadePower;
        public Vector3 start, end;
        public float AlphaAt(int tick) => (styleVersion == 0 ? .7f : opacityScale)
            * Mathf.Pow(Mathf.Clamp01(1f - (tick - bornTick) / (float)lifetimeTicks), styleVersion == 0 ? 1.35f : fadePower);
        public float WidthAt(int tick) => (styleVersion == 0 ? .7f : widthScale)
            + (styleVersion == 0 ? .25f : expansionScale) * Mathf.Clamp01((tick - bornTick) / (float)lifetimeTicks);
        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id"); Scribe_Values.Look(ref projectileId, "projectileId");
            Scribe_Values.Look(ref callId, "callId"); Scribe_Values.Look(ref bornTick, "bornTick");
            // 0.4.4 omitted its default42 value. Never reinterpret that omission
            // as the newer nominal90-tick lifetime when an old piece is loaded.
            Scribe_Values.Look(ref lifetimeTicks, "lifetimeTicks", Orbital380TrailMap.LegacyLifetimeTicks);
            Scribe_Values.Look(ref styleVersion, "styleVersion", 0);
            Scribe_Values.Look(ref widthScale, "widthScale", 0f);
            Scribe_Values.Look(ref opacityScale, "opacityScale", 0f);
            Scribe_Values.Look(ref expansionScale, "expansionScale", 0f);
            Scribe_Values.Look(ref fadePower, "fadePower", 0f);
            Scribe_Values.Look(ref start, "start"); Scribe_Values.Look(ref end, "end");
        }
    }

    public sealed class Orbital380TrailMap : MapComponent
    {
        public const int LegacyLifetimeTicks = 42, LifetimeTicks = 90, MinLifetimeTicks = 72, MaxLifetimeTicks = 108, MaxSegments = 2048;
        List<Orbital380TrailSegment> segments = new List<Orbital380TrailSegment>();
        int nextId;
        public IReadOnlyList<Orbital380TrailSegment> Segments => segments;
        public Orbital380TrailMap(Map map) : base(map) { }

        public override void MapComponentTick()
        {
            int tick = SDService.Tick;
            segments.RemoveAll(s => tick - s.bornTick >= s.lifetimeTicks);
            foreach (SD380Shell shell in map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).OfType<SD380Shell>())
            {
                SDProjectileVisual visual = shell.Visual;
                if (shell.Destroyed || visual == null || !visual.stationaryTrail || visual.trailSampleTick == tick) continue;
                visual.trailSampleTick = tick;
                Vector3 head = visual.Position(shell);
                Vector3 direction = (visual.source - visual.destination).Yto0().normalized;
                if (direction.sqrMagnitude < .5f) direction = Vector3.forward;
                // Deposit behind the short hot tracer, along positions it has
                // actually passed. No emission or aging occurs from Draw/Update.
                Vector3 point = head + direction * Mathf.Min(visual.tracerLength, (visual.source - head).MagnitudeHorizontal());
                if (visual.trailHasPrevious && (point - visual.trailPrevious).sqrMagnitude > .000001f)
                {
                    if (segments.Count >= MaxSegments) segments.RemoveAt(0);
                    var segment = new Orbital380TrailSegment { id = ++nextId, projectileId = shell.thingIDNumber,
                        callId = visual.callId, bornTick = tick, styleVersion = 1, start = visual.trailPrevious, end = point };
                    segment.lifetimeTicks = Mathf.RoundToInt(Mathf.Lerp(MinLifetimeTicks, MaxLifetimeTicks, StyleNoise(segment, 0x85ebca6bu)));
                    segment.widthScale = Mathf.Lerp(.75f, 1.35f, StyleNoise(segment, 0xc2b2ae35u));
                    segment.opacityScale = Mathf.Lerp(.55f, .85f, StyleNoise(segment, 0x27d4eb2fu));
                    segment.expansionScale = Mathf.Lerp(.2f, .6f, StyleNoise(segment, 0x165667b1u));
                    segment.fadePower = Mathf.Lerp(1.1f, 1.7f, StyleNoise(segment, 0x9e3779b9u));
                    segments.Add(segment);
                }
                visual.trailPrevious = point; visual.trailHasPrevious = true;
            }
        }

        static float StyleNoise(Orbital380TrailSegment segment, uint salt)
        {
            // Neighboring deposits share a six-tick noise interval. Stored
            // samples are deterministic and never consume the game's Rand state.
            int group = segment.bornTick / 6;
            float fraction = (segment.bornTick % 6) / 6f;
            return Mathf.Lerp(Hash(segment.projectileId, group, segment.id / 256, salt),
                Hash(segment.projectileId, group + 1, segment.id / 256, salt), fraction);
        }
        static float Hash(int projectileId, int tickGroup, int idGroup, uint salt)
        {
            unchecked
            {
                uint value = (uint)projectileId * 0x9e3779b9u ^ (uint)tickGroup * 0x85ebca6bu ^ (uint)idGroup * 0xc2b2ae35u ^ salt;
                value ^= value >> 16; value *= 0x7feb352du; value ^= value >> 15; value *= 0x846ca68bu; value ^= value >> 16;
                return (value & 0x00ffffffu) / 16777215f;
            }
        }

        public override void MapComponentDraw()
        {
            int tick = SDService.Tick;
            foreach (Orbital380TrailSegment segment in segments)
            {
                float alpha = segment.AlphaAt(tick);
                if (alpha <= 0) continue;
                Effects.DrawFlatBeam(segment.start, segment.end, segment.WidthAt(tick) * .55f,
                    new Color(1f, .62f, .26f, alpha * .48f), Effects.SignalRenderQueue);
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref nextId, "sd380TrailNextId", 0);
            Scribe_Collections.Look(ref segments, "sd380Trails", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (segments == null) segments = new List<Orbital380TrailSegment>();
                segments.RemoveAll(s => s == null || s.lifetimeTicks <= 0 || SDService.Tick - s.bornTick >= s.lifetimeTicks);
                if (segments.Count > MaxSegments) segments.RemoveRange(0, segments.Count - MaxSegments);
            }
        }
        public override void MapRemoved() => segments.Clear();
    }
}
