using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Sub-second hits are view-local, cosmetic and deliberately transient.
    // Limit the live set even when many turrets fire into the same area.
    public sealed class MapComponent_SDSentryHits : MapComponent
    {
        const int Lifetime = 23, Capacity = 128;
        internal struct Hit
        {
            internal Vector3 point, forward;
            internal int projectile, tick;
            internal SentryGatlingSurface surface;
        }

        readonly Queue<Hit> hits = new Queue<Hit>(32);
        public MapComponent_SDSentryHits(Map map) : base(map) { }
        public static int CountFor(Map map) => map?.GetComponent<MapComponent_SDSentryHits>()?.hits.Count ?? 0;

        internal static void Impact(Map map, Vector3 position, Vector3 direction, int projectile, SentryGatlingSurface surface)
        {
            // Host game owns flesh hit feedback.
            if (surface == SentryGatlingSurface.Flesh || map == null || map != Find.CurrentMap) return;
            IntVec3 cell = position.ToIntVec3();
            if (!cell.InBounds(map) || cell.Fogged(map)) return;
            var buffer = map.GetComponent<MapComponent_SDSentryHits>()?.hits;
            if (buffer == null) return;
            if (buffer.Count >= Capacity) buffer.Dequeue();
            buffer.Enqueue(new Hit {
                point = position.WithY(Effects.SignalDrawAltitude), forward = direction,
                projectile = projectile, tick = SDService.Tick, surface = surface
            });
        }

        public override void MapComponentTick()
        {
            if (hits.Count == 0) return;
            int oldest = SDService.Tick - Lifetime;
            while (hits.Count != 0 && hits.Peek().tick <= oldest) hits.Dequeue();
        }

        public override void MapComponentDraw()
        {
            if (hits.Count == 0 || map != Find.CurrentMap || Find.CameraDriver == null) return;
            EagleBlastRenderer.SentryContacts(map, hits);
        }

        public override void MapRemoved() => hits.Clear();
    }

    internal static partial class EagleBlastRenderer
    {
        internal static void SentryContacts(Map map, Queue<MapComponent_SDSentryHits.Hit> hits)
        {
            var view = Find.CameraDriver.CurrentViewRect.ExpandedBy(2);
            int now = SDService.Tick;
            Color sky = SDMapLighting.AmbientTintFor(map);
            bool drew = false;
            try
            {
                foreach (var h in hits)
                {
                    IntVec3 cell = h.point.ToIntVec3();
                    if (!view.Contains(cell) || cell.Fogged(map)) continue;
                    if (glow == null) Prepare();
                    drew = true;
                    SentryContact(h, now-h.tick, sky);
                }
            }
            finally { if (drew) light.Flush(); }
        }

        static void SentryContact(MapComponent_SDSentryHits.Hit h, int age, Color sky)
        {
            bool water = h.surface == SentryGatlingSurface.Water;
            bool wood = h.surface == SentryGatlingSurface.Wood;
            bool metal = h.surface == SentryGatlingSurface.Metal;
            bool hard = h.surface == SentryGatlingSurface.Hard;
            int key = h.projectile;
            Vector3 p = h.point;
            Vector3 side = new Vector3(h.forward.z,0,-h.forward.x);
            float a = age, rise = Growth((a+1)*.18f), pulse = Bell(a/1.63f);
            float size = .76f+.44f*Unit(key);
            Color dust = water ? new Color(.77f,.93f,1f) : wood ? new Color(.81f,.56f,.28f)
                : hard || metal ? new Color(.79f,.78f,.73f) : new Color(.88f,.69f,.48f);
            dust *= Color.Lerp(sky,Color.white,.11f+.74f*pulse);
            if (water)
            {
                float w = (.21f+rise*.84f)*size;
                Sheet(shock,p,w,w*.68f,0,dust,.79f*(1-Ease(a/19f)));
            }
            else if (age < 5)
            {
                Sheet(glow,p,.87f*size,.73f*size,0,gold,(metal ? 1.76f : hard ? .98f : .43f)*pulse);
                Sheet(glow,p,.26f,.24f,0,warm,(metal || hard ? 2.4f : .72f)*pulse);
            }
            float width = (.22f+.46f*rise+a*.012f)*size;
            Vector3 kick = h.forward*(rise*(.06f+.22f*Unit(key+1))) + Vector3.forward*(rise*size*(water ? .52f : .32f));
            float fade = 1-Ease((a-2)/20f);
            if (!metal)
                Sheet(ash,p+kick*.62f,width,width*1.48f,kick.AngleFlat(),dust,.74f*fade);
            Sheet(smoke,p+kick,width*.77f,width*1.28f,key%80,dust*1.26f,(metal ? .26f : .49f)*fade);

            if (age>=16) return;
            for (int i=0; i<(metal ? 5 : 3); i++)
            {
                int seed = unchecked(key+391*i);
                float u = Unit(seed+27), f = (a+.35f)/(7+9*u);
                if (f >= 1) continue;
                bool spark = metal || (hard && i==0);
                Vector3 radial = side*(1.4f*Unit(seed+8)-.7f) + h.forward*(Unit(seed+11)-.37f);
                if (spark) radial *= 1.6f;
                float height = (water ? .72f : .43f)*(.51f+.73f*Unit(seed+3));
                Vector3 at = p+radial*f+Vector3.forward*(4*height*f*(1-f));
                float angle = (radial+Vector3.forward*(4*height*(1-2*f))).AngleFlat();
                float opacity = 1-Ease((f-.42f)/.58f);
                if (spark) Sheet(glow,at,.064f+.048f*u,.14f+.49f*Bell(a/4.1f),angle,
                    Color.Lerp(warm,ember,f),2.8f*opacity);
                else Sheet(hard ? slab : grit,at,.051f+.039f*u,(wood ? .18f : .08f)+.13f*Bell(a/4f),angle,
                    water ? dust*1.42f : dust*.58f,opacity);
            }
        }
    }
}
