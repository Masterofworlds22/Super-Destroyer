using System;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    public sealed class GalacticWarTableArt : DefModExtension
    {
        public float globeRadius = 1.65f;
        public Vector3 socketOffsetNorth = new Vector3(0, 0, .70f);
        public Vector3 socketOffsetEast = new Vector3(0, 0, .70f);
        public Vector3 socketOffsetSouth = new Vector3(0, 0, .70f);
        public Vector3 socketOffsetWest = new Vector3(0, 0, .70f);
        public float projectionGap = -.25f;

        // These are screen/map offsets registered to each authored projection;
        // rotating one anchor with the building would rotate its baked height.
        public Vector3 SocketOffset(Rot4 rotation)
        {
            switch (rotation.AsInt)
            {
                case 0: return socketOffsetNorth;
                case 1: return socketOffsetEast;
                case 2: return socketOffsetSouth;
                case 3: return socketOffsetWest;
                default: return Vector3.zero;
            }
        }
    }

    public sealed class Building_SDWarTable : Building
    {
        public bool HologramPowered => SDService.ContractTablePowered(this);
        public GalacticPlanetHologramSnapshot HologramStatus => GalacticPlanetHologram.Snapshot(this);

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            base.DrawAt(drawLoc, flip);
            GalacticPlanetHologram.Draw(this, drawLoc);
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            ContractTableSessions.For(this)?.Close();
            GalacticPlanetHologram.Forget(this);
            base.DeSpawn(mode);
        }

        public override string GetInspectString()
        {
            string original = base.GetInspectString();
            string projection = !HologramPowered ? "Planet projection: no power"
                : !GalacticPlanetHologram.TryAnchor(this, out _, out _, out _)
                    ? "Planet projection: surface location unavailable"
                    : HologramStatus.geometryReady ? "Planet projection: local colony centered"
                    : "Planet projection: charting world";
            return string.IsNullOrEmpty(original) ? projection : original + Environment.NewLine + projection;
        }
    }
}
