using System;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // The saved cursor belongs to the four carriers. Once the fuse opens,
    // only the live rounds own the remainder of that salvo.
    internal static class AirburstStrike
    {
        internal const string CarrierDef = "SD_AirburstCarrier", PayloadDef = "SD_AirburstRound";
        internal const int Count = 4, Rounds = 12, Interval = 240, CarrierTicks = 26;
        internal const float FuseHeight = 13.5f, Projection = 9.25f;
        const int DropTicks = 16, Ripple = 5;
        internal const int FirstHitTicks = CarrierTicks + DropTicks;
        static int Travel(int round) => DropTicks + Ripple * (round == 0 ? 0 : round <= 4 ? 1 : 2);

        // After a blocked salvo, count down to the next possible contact.
        // Query only our two def lists, never all projectiles on the map.
        internal static void ContactWindow(CallRecord call, Map map, int start, out int first, out int last)
        {
            int earliest = int.MaxValue, latest = -1;
            void Expected(int tick)
            {
                earliest = Math.Min(earliest, tick);
                latest = Math.Max(latest, tick);
            }
            void Carrier(int index)
            {
                int hit = start + index * Interval + FirstHitTicks;
                Expected(hit);
                Expected(hit + 2 * Ripple);
            }
            if (call.phase == CallPhase.Beacon || call.phase == CallPhase.Effect)
                for (int i = call.emissionCursor; i < Count; i++) Carrier(i);
            if (call.emissionCursor > 0 && call.phase == CallPhase.Effect)
            {
                foreach (Thing thing in map.listerThings.ThingsOfDef(ThingDef.Named(CarrierDef)))
                    if (thing is SDAirburstShell parent && parent.Visual?.callId == call.id) Carrier(parent.Salvo);
                foreach (Thing thing in map.listerThings.ThingsOfDef(ThingDef.Named(PayloadDef)))
                    if (thing is SDAirburstShell round && round.Visual?.callId == call.id)
                        Expected(start + Interval * round.Salvo + CarrierTicks + Travel(round.Round));
            }
            first = earliest == int.MaxValue ? -1 : earliest;
            last = latest;
        }

        internal static bool Complete(CallRecord call)
            => call.emissionCursor >= Count && !Effects.HasLiveProjectiles(call, call.map);

        // Do not use the running game RNG, including after loading between shots.
        static IntVec3 Offset(float angle, float radius)
            => new IntVec3(Mathf.RoundToInt(Mathf.Cos(angle) * radius), 0, Mathf.RoundToInt(Mathf.Sin(angle) * radius));

        internal static IntVec3 Center(CallRecord call, int salvo)
        {
            IntVec3 point = call.beacon + Offset(Effects.Hash01(call.seed, salvo, 22) * Mathf.PI * 2f,
                                               Mathf.Sqrt(Effects.Hash01(call.seed, salvo, 41)) * 1.95f);
            // At a map corner aim the carrier back at the valid signal rather
            // than lose a whole salvo. Outgoing rounds still leave the map.
            return point.InBounds(call.map) ? point : call.beacon;
        }

        // One central round, four inner and seven outer. Rotate and vary both
        // rings per burst. Never clamp a shot into a second hit on the map edge.
        internal static IntVec3 Target(IntVec3 center, int seed, int salvo, int round)
        {
            if (round == 0) return center;
            int index = salvo * Rounds + round;
            bool inner = round <= 4;
            float turns = Effects.Hash01(seed, salvo, inner ? 71 : 83)
                + (inner ? (round - 1) / 4f : (round - 5) / 7f);
            float angle = turns * 2f * Mathf.PI + (Effects.Hash01(seed, index, 109) - .5f) * .10f;
            // Even at minimum separation, spacing exceeds CE's three-cell
            // merge radius after up to sqrt(2) cells of combined rounding.
            float radius = (inner ? 3.35f : 5.75f) + Effects.Hash01(seed, index, 127) * .62f;
            return center + Offset(angle, radius);
        }

        internal static void Tick(CallRecord call, Map map)
        {
            while (call.emissionCursor < Count)
            {
                int due = call.startTick + Interval * call.emissionCursor;
                int remaining = due + CarrierTicks - SDService.Tick;
                if (SDService.Tick < due) return;
                int salvo = call.emissionCursor++;
                IntVec3 center = Center(call, salvo);
                if (remaining <= 0 || !center.InBounds(map)) continue;
                Vector3 source = Effects.CallSkySource(call, map);
                var shell = Spawn(call, map, center, center, source, salvo, -1, remaining);
                if (shell == null) continue;
                map.GetComponent<MapComponent_SDStrafe>()?.GatlingLaunch(shell.thingIDNumber, source, shell.SplitPoint);
                Effects.PlayOrbitalCue("SD_AirburstFire", call, map);
                Effects.PlayOrbitalCue("SD_AirburstIncoming", call, map);
            }
        }

        internal static void Split(SDAirburstShell shell)
        {
            Map map = shell.Map;
            CallRecord call = SDService.Registry?.GetCall(shell.Visual.callId);
            if (call?.map != map || call.phase != CallPhase.Effect || call.kind != StratagemKind.Airburst) return;
            IntVec3 center = shell.Visual.destination.ToIntVec3();
            Effects.PlayCue("SD_AirburstSplit", map, shell.Visual.destination);
            map.GetComponent<MapComponent_SDStrafe>()?.Airburst(shell.thingIDNumber, shell.SplitPoint);
            for (int i = 0; i < Rounds; i++)
            {
                IntVec3 target = Target(center, call.seed, shell.Salvo, i);
                if (!target.InBounds(map)) continue;
                // Keep adjacent generations outside CE's three-tick merge window.
                Spawn(call, map, center, target, shell.SplitPoint, shell.Salvo, i, Travel(i));
            }
        }

        internal static SDAirburstShell Spawn(CallRecord call, Map map, IntVec3 from, IntVec3 to, Vector3 source,
                                     int salvo, int round, int ticks)
        {
            var shell = (SDAirburstShell)ThingMaker.MakeThing(ThingDef.Named(
                call.kind == StratagemKind.ClusterBomb ? EagleCluster.PayloadDef : round < 0 ? CarrierDef : PayloadDef));
            try
            {
                shell.Visual = new SDProjectileVisual {
                    callId = call.id, source = source, destination = to.ToVector3Shifted(),
                    initialHeight = round < 0 ? Effects.SkyHeight(map) : FuseHeight
                };
                GenSpawn.Spawn(shell, from, map);
                shell.Release(call, from, to, salvo, round, ticks);
                Effects.NativeProjectiles++;
                return shell;
            }
            catch (Exception error)
            {
                if (shell.Spawned && !shell.Destroyed) shell.Destroy();
                Log.Error("[SuperDestroyer] Airburst launch failed for call " + call.id + ", salvo " + salvo + ", round " + round + ". " + error);
                return null;
            }
        }
    }
}