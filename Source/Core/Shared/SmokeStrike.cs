using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // Each physical canister deposits blind smoke once. Verse owns the gas,
    // targeting penalties, drawing, persistence and weathering from then on.
    internal static class SmokeStrike
    {
        internal const string EagleDef = "SD_EagleSmokeBomb";
        internal const int FlightTicks = 26;
        const int Interval = 8;
        const int Density = 152; // 38 native outdoor dissipation passes, about 40 s.
        const float Radius = 5.2f;

        // Start at the signal and spread out. Never reroll saved shots or
        // shift a center inward to accommodate an edge, wall or roof.
        static readonly IntVec3[] Offsets = {
            IntVec3.Zero, new IntVec3(-5,0,1), new IntVec3(5,0,1),
            new IntVec3(-3,0,-4), new IntVec3(3,0,-4), new IntVec3(0,0,5)
        };
        internal static int Count => Offsets.Length;
        internal static int Due(CallRecord call, int i) => call.startTick + i * Interval;
        internal static IntVec3 Center(IntVec3 signal, int i) => signal + Offsets[i];
        internal static bool IsSmoke(StratagemKind kind)
            => kind == StratagemKind.OrbitalSmoke || kind == StratagemKind.EagleSmoke;

        static bool Open(Map map, IntVec3 cell)
            => cell.InBounds(map) && !cell.Roofed(map) && map.gasGrid.GasCanMoveTo(cell);

        internal static bool HasOpenCenter(Map map, StratagemKind kind, IntVec3 signal, Vector3 heading)
        {
            if (kind == StratagemKind.EagleSmoke)
            {
                foreach (Vector3 point in EagleAirstrikes.PlannedCenters(signal, heading))
                    if (point.InBounds(map) && Open(map, point.ToIntVec3())) return true;
            }
            else
            {
                for (int i = 0; i < Count; i++)
                    if (Open(map, Center(signal, i))) return true;
            }
            return false;
        }

        static void Spread(Map map, IntVec3 origin, Action<IntVec3> visit)
        {
            if (!Open(map, origin)) return;
            // Flood within one disc. No filling through sealed walls or diagonally
            // across corners, no map-wide scan, no full-density overflow.
            map.floodFiller.FloodFill(origin,
                c => c.DistanceToSquared(origin) <= Radius * Radius && map.gasGrid.GasCanMoveTo(c), visit);
        }

        internal static List<IntVec3> Footprint(Map map, StratagemKind kind, IntVec3 signal, Vector3 heading, bool clip)
        {
            var cells = new HashSet<IntVec3>();
            void Add(IntVec3 center)
            {
                if (clip) Spread(map, center, cell => cells.Add(cell));
                else foreach (IntVec3 cell in GenRadial.RadialCellsAround(center, Radius, true)) cells.Add(cell);
            }
            if (kind == StratagemKind.EagleSmoke)
            {
                foreach (Vector3 point in EagleAirstrikes.PlannedCenters(signal, heading))
                    if (!clip || point.InBounds(map)) Add(new IntVec3(Mathf.FloorToInt(point.x), 0, Mathf.FloorToInt(point.z)));
            }
            else for (int i = 0; i < Count; i++) Add(Center(signal, i));
            return new List<IntVec3>(cells);
        }

        internal static void Tick(CallRecord call, Map map)
        {
            bool field = OrbitalFields.IsOrbital(call.kind);
            int rounds = field ? 1 : Count;
            while (call.emissionCursor < rounds && SDService.Tick >= Due(call, call.emissionCursor))
            {
                int index = call.emissionCursor++;
                IntVec3 cell = Center(call.beacon, index);
                if (!cell.InBounds(map) || SDService.Tick >= Due(call, index) + FlightTicks) continue;
                var shell = (SDOrbitalSmokeShell)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(field ? OrbitalFields.Shell(call.kind) : "SD_OrbitalSmokeShell"));
                try
                {
                    Vector3 source = Effects.CallSkySource(call, map);
                    shell.Visual = new SDProjectileVisual {
                        source = source, destination = cell.ToVector3Shifted(), callId = call.id,
                        initialHeight = Effects.SkyHeight(map)
                    };
                    GenSpawn.Spawn(shell, cell, map);
                    shell.Release(call, cell, Due(call, index) + FlightTicks - SDService.Tick);
                    Effects.NativeProjectiles++;
                    map.GetComponent<MapComponent_SDStrafe>()?.GatlingLaunch(shell.thingIDNumber, source, shell.Visual.destination);
                    Effects.PlayOrbitalCue("SD_SmokeFire", call, map);
                    Effects.PlayOrbitalCue(call.kind switch {
                        StratagemKind.OrbitalEMS => "SD_EMSFlight",
                        StratagemKind.OrbitalGas => "SD_GasFlight",
                        _ => "SD_SmokeFlight"
                    }, call, map);
                }
                catch (Exception error)
                {
                    if (shell.Spawned && !shell.Destroyed) shell.Destroy();
                    Log.Error("[SuperDestroyer] Canister launch failed for call " + call.id + ", round " + index + ". " + error);
                }
            }
        }

        internal static void Vent(SDAirstrikeBomb bomb)
        {
            try
            {
                bool released = Release(bomb.Map, bomb.Visual.destination.ToIntVec3(), bomb.Visual.callId);
                if (!released) Effects.ShieldOrRoofStops++;
                EagleAirstrikes.Terminal(bomb, released, released ? "smoke_released" : "smoke_blocked");
            }
            finally { if (!bomb.Destroyed) bomb.Destroy(); }
        }

        // All blockers, including overhead shields, resolve before this handoff.
        // Only add the deficit. A second canister refreshes cover, never doubles
        // its life, erases another mod's denser smoke or overwrites other gases.
        internal static bool Release(Map map, IntVec3 center, int callId)
        {
            bool reached = false;
            Spread(map, center, c => {
                reached = true;
                int add = Density - map.gasGrid.DensityAt(c, GasType.BlindSmoke);
                if (add > 0) map.gasGrid.AddGas(c, GasType.BlindSmoke, add, false);
            });
            if (!reached) return false;
            // The first successful round owns the sustained release sound.
            // This contact tick is already saved, including halfway through a pass.
            bool first = SDService.Registry?.GetCall(callId)?.presentationFirstContactTick < 0;
            Effects.NativeImpacts++;
            Effects.RecordPresentationContact(callId);
            if (map == Find.CurrentMap)
            {
                var point = new TargetInfo(center, map);
                DefDatabase<SoundDef>.GetNamed("SD_SmokeVent").PlayOneShot(point);
                if (first) DefDatabase<SoundDef>.GetNamed("SD_SmokeRelease").PlayOneShot(point);
                if (!center.Fogged(map) && Find.CameraDriver != null && Find.CameraDriver.CurrentViewRect.ExpandedBy(6).Contains(center))
                {
                    // The initial vent is cosmetic. Keep it out of simulation RNG.
                    Rand.PushState(unchecked(callId * 397 ^ center.GetHashCode()));
                    try
                    {
                        Vector3 p = center.ToVector3Shifted();
                        FleckMaker.ThrowDustPuffThick(p, map, 2.6f, new Color(.82f, .86f, .9f));
                        FleckMaker.ThrowSmoke(p, map, 2.6f);
                        for (int i = 0; i < 6; i++)
                        {
                            float angle = i * 60f + Rand.Range(-12f, 12f);
                            Vector3 at = p + Quaternion.AngleAxis(angle, Vector3.up) * Vector3.forward * 1.1f;
                            if (!at.InBounds(map) || !map.gasGrid.GasCanMoveTo(at.ToIntVec3())) continue;
                            var puff = FleckMaker.GetDataStatic(at, map, FleckDefOf.Smoke, Rand.Range(4.2f, 5.8f));
                            puff.velocityAngle = angle;
                            puff.velocitySpeed = Rand.Range(.42f, .78f);
                            puff.rotationRate = Rand.Range(-28f, 28f);
                            puff.solidTimeOverride = 1.8f;
                            map.flecks.CreateFleck(puff);
                        }
                    }
                    finally { Rand.PopState(); }
                }
            }
            return true;
        }
    }
}
