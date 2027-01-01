using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
#if SD_CE
using CombatExtended;
#endif

namespace SuperDestroyer
{
    public sealed partial class Building_SDSentry
    {
        public const int LaserReach = 50;
        public const float LaserBlastRadius = 4.5f;
        // Sixtieths let the heat sink cool at exactly eight units per second.
        const int LaserLimit = 250 * 60, LaserPulseHeat = 75;
        int laserHeat, thermalTick = -1;
        bool overloaded;
        Vector3 laserContact;
        public float LaserHeat => laserHeat / 60f;
        public Vector3 LaserContact => laserContact;
        string LaserStatus => "\nHeat sink: " + laserHeat * 100 / LaserLimit + "%"
            + (laserHeat >= LaserLimit * 4 / 5 ? " · Overload risk" : "");

        void ExposeLaser()
        {
            Scribe_Values.Look(ref laserHeat, "sdLaserHeat");
            Scribe_Values.Look(ref thermalTick, "sdLaserThermalTick", -1);
            Scribe_Values.Look(ref overloaded, "sdLaserOverloaded");
            Scribe_Values.Look(ref laserContact, "sdLaserContact");
        }

        // Resolve a full sink before expiry or EMP. No reload and no preventive
        // shutoff. An interrupted loop or an off-camera hit still counts.
        bool UpdateLaserHeat(int now)
        {
            if (laserHeat >= LaserLimit || overloaded)
            {
                try
                {
                    if (!overloaded)
                    {
                        overloaded = true;
                        terminalReason = "heat_sink_overload";
                        StopStream();
                        var ignore = new List<Thing> { this };
#if SD_CE
                        GenExplosionCE.DoExplosion(Position, Map, LaserBlastRadius, DamageDefOf.Bomb, this,
                            explosionSound: SoundDef.Named("SD_BeamOverload"), damAmount: 300, armorPenetration: 120f, weapon: def, damageFalloff: true,
                            ignoredThings: ignore, falloffCurve: new SimpleCurve {
                                new CurvePoint(0f, 1f), new CurvePoint(1.125f, 1f),
                                new CurvePoint(2.7f, .55f), new CurvePoint(LaserBlastRadius, .2f) });
#else
                        GenExplosion.DoExplosion(Position, Map, LaserBlastRadius, DamageDefOf.Bomb, this,
                            explosionSound: SoundDef.Named("SD_BeamOverload"), damAmount: 300, weapon: def, damageFalloff: true, ignoredThings: ignore);
#endif
                    }
                }
                finally { if (!Destroyed) Destroy(DestroyMode.Vanish); }
                return true;
            }
            if (laserHeat > 0)
            {
                int since = Mathf.Max(thermalTick, lastEmissionTick + 30);
                if (now > since) laserHeat = Mathf.Max(0, laserHeat - (now - since) * 8);
            }
            thermalTick = now;
            return false;
        }

        internal void PaintLaser(int tick, CellRect view)
        {
            if (!IsOperational) return;
            int age = tick - lastEmissionTick;
            // A kill releases tracking on the next tick. Keep the emitted
            // pulse for its full duration, even if no new target is found.
            bool firing = age >= 0 && age < 6 && !SentryStunned;
            if (!view.Contains(Position))
            {
                if (!firing || Mathf.Max(Position.x, laserContact.x) < view.minX ||
                    Mathf.Min(Position.x, laserContact.x) > view.maxX + 1 ||
                    Mathf.Max(Position.z, laserContact.z) < view.minZ ||
                    Mathf.Min(Position.z, laserContact.z) > view.maxZ + 1) return;
            }
            if (!firing && laserHeat == 0) return;
            OrbitalLaserBeam.SentryBeam(this, laserContact, laserHeat / (float)LaserLimit, age, firing);
        }
    }
}
