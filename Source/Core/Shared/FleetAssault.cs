using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using K = SuperDestroyer.StratagemKind;

namespace SuperDestroyer
{
    // A paid order is the conductor, never a fifth spacecraft. It owns a single
    // saved CallRecord. Every child uses normal saved projectile/pod machinery.
    internal static class FleetAssault
    {
        internal const string Title = "ABSOLUTE DEMOCRACY";
        internal const string Exclusive = "Absolute Democracy requires an entire loadout. Clear the other slots first.";
        internal const string Busy = "Destroyer under fleet command until Absolute Democracy concludes.";
        internal const int Radius = 44, FirstImpact = 404, Finale = 2390, Duration = 2916;
        internal const int BonusTicks = 3600;
        internal static readonly Color Gold = new Color(1f, .77f, .15f);

        // Four instances of the normal UI texture. Its actual mark occupies
        // x=24..231, y=88..166 in a 256-pixel canvas. Trim blank margins
        // through layout UVs so the four symbols remain legible at gizmo size.
        static readonly Vector2[] Formation = {
            new Vector2(.264f, .319f), new Vector2(.688f, .226f),
            new Vector2(.312f, .774f), new Vector2(.736f, .681f)
        };
        internal static void DrawIcon(Rect area, Texture destroyer, Color tint)
        {
            Rect r = SDStratagemButton.FrameRect(area);
            if (r.width <= 0f || r.height <= 0f) return;
            // The rotated texture has opaque corners. Keep its background inside
            // the visible square, including during a partially clipped phase sweep.
            Rect clip = SDStratagemButton.PixelAlignedFrameRect(r);
            r.position -= clip.position;
            Color color = GUI.color;
            GUI.BeginClip(clip);
            Matrix4x4 matrix = GUI.matrix;
            try
            {
                GUI.color = color * tint * new Color(43f / 255f, 43f / 255f, 43f / 255f);
                GUI.DrawTexture(r, BaseContent.WhiteTex);
                GUI.color = color * tint;
                foreach (var v in Formation)
                {
                    var pivot = new Vector2(r.x + v.x * r.width, r.y + v.y * r.height);
                    float width = r.width * .515f, height = width * 88f / 216f;
                    // The ship pivots are in UI units, including inside a clipped phase fill.
                    Verse.UI.RotateAroundPivot(141f, pivot);
                    GUI.DrawTextureWithTexCoords(new Rect(pivot.x - width / 2, pivot.y - height / 2, width, height),
                        destroyer, new Rect(20f/256f, 84f/256f, 216f/256f, 88f/256f));
                    GUI.matrix = matrix;
                }
            }
            finally { GUI.matrix = matrix; GUI.color = color; GUI.EndClip(); }
        }

        internal static void MouseIcon(LocalTargetInfo _)
        {
            Vector2 pos = Event.current.mousePosition;
            DrawIcon(new Rect(pos.x + 8, pos.y + 8, 32, 32), SDCommands.Icon(K.Activate), Gold);
        }

        internal static void DrawMark(IntVec3 center)
        {
            GenDraw.DrawRadiusRing(center, Radius, Gold);
            GenDraw.DrawTargetHighlight(center);
        }

        internal static Command_SDStatus Command(GameComponent_SD registry, Pawn pawn, ContractRecord c)
        {
            const K kind = K.AbsoluteDemocracy;
            bool ready = c.state == ContractState.Queued;
            var order = ready ? null : registry.GetCall(c.fleetOrderId);
            var command = new Command_SDStatus
            {
                defaultLabel = Title, formation = true, icon = SDCommands.Icon(kind), whiteIcon = SDCommands.WhiteIcon(kind), frameColor = Gold,
                defaultDesc = ready ? "Mark one point anywhere on this map. Four destroyers will open fire across a 44-cell radius. The first shell and the final 500 kg bomb aim at the center.\n\nOne use. Friendly fire and blast effects can reach outside the ring.\n\n" + StratagemDef.For(kind).DisplayCode
                    : "Fleet attack in progress. Click to view the target.\n" + (c.reinforcement || c.Legendary ? "" : c.ShipLabel + " will return to your command with an extra minute of service."),
                action = () =>
                {
                    if (ready) SDCommands.BeginTarget(pawn, c, kind);
                    else if (order?.map != null && Find.Maps.Contains(order.map)) CameraJumper.TryJump(new TargetInfo(order.beacon, order.map));
                },
                status = () => ready ? SDCommands.SupportStatus(c, kind) : Progress(order)
            };
            if (ready && !SDSequencer.CanQueue(pawn, c, kind, out string reason)) command.Disable(reason);
            return command;
        }

        static SDCommands.Status Progress(CallRecord order)
        {
            if (order == null) return new SDCommands.Status { badge = "FLEET" };
            int elapsed = SDService.Tick - order.startTick;
            bool inbound = elapsed < FirstImpact;
            int remaining = Math.Max(0, (inbound ? FirstImpact : Duration) - elapsed);
            return new SDCommands.Status { badge = (elapsed < 0 ? "FTL " : inbound ? "IN " : "") + SDCommands.Countdown(remaining),
                presentation = new SDStratagemPresentation(inbound ? SDStratagemPhase.Inbound : SDStratagemPhase.Ongoing,
                    inbound ? Mathf.Clamp01(elapsed / (float)FirstImpact) : 1, remaining, inbound ? FirstImpact : Duration, order.id) };
        }

        internal static bool Available(GameComponent_SD registry, Pawn pawn, ContractRecord ticket, out string reason)
        {
            reason = null;
            if (!ticket.Legendary || ticket.owner != pawn || ticket.state != ContractState.Queued)
                reason = "A prepaid Absolute Democracy order is required.";
            else if (registry.Active(pawn) != null) reason = "Finish this operator's existing hire first.";
            else if (TransportSupport.FleetTransferPending?.Invoke(pawn.Map) == true)
                reason = "Wait for the expedition transfer to finish.";
            else
            {
                int occupied = 0;
                foreach (ContractRecord h in registry.contracts)
                {
                    if (h.tile != pawn.Map.Tile || !h.HoldsCapacity) continue;
                    if (h.fleetOrderId != 0) { reason = Busy; break; }
                    if (h.map != pawn.Map || h.state != ContractState.Operational || h.reservation ||
                        h.orbitSlot < 0 || h.orbitSlot > 3 || (occupied & (1 << h.orbitSlot)) != 0)
                    { reason = "Wait for arriving ships and pending orders to finish."; break; }
                    occupied |= 1 << h.orbitSlot;
                }
                if (reason == null && registry.calls.Any(c => c.map == pawn.Map && c.kind == K.Pelican &&
                    c.phase != CallPhase.Complete && c.phase != CallPhase.Cancelled))
                    reason = "Wait for the Pelican pickup to finish.";
            }
            return reason == null;
        }

        internal static bool TryCommit(GameComponent_SD registry, Pawn pawn, ContractRecord ticket, IntVec3 center,
            out CallRecord order, out string reason)
        {
            order = null;
            if (!Available(registry, pawn, ticket, out reason)) return false;
            var map = pawn.Map;
            int now = SDService.Tick;
            var ships = new ContractRecord[4];
            foreach (var ship in registry.contracts)
                if (ship.HoldsCapacity && ship.map == map && ship.tile == map.Tile) ships[ship.orbitSlot] = ship;
            bool jump = ships.Any(h => h == null);
            int arrive = now + (jump ? Effects.FtlCueLeadTicks : 0);
            int start = jump ? arrive + FtlArrival.TravelTicks :
                Math.Max(now, ships.Max(h => h.operationalTick) + FtlArrival.TravelTicks);
            int id = registry.nextCallId;
            int nextShip = registry.nextContractId;
            var mark = center.ToVector3Shifted();
            var root = new CallRecord { id = id, fleetOrderId = id, owner = pawn, map = map, contractId = ticket.id,
                kind = K.AbsoluteDemocracy, phase = CallPhase.Beacon, requested = center, beacon = center,
                position = mark, lastPosition = mark, seed = Rand.Int, committedTick = now, startTick = start,
                endTick = start + Duration, landedTick = now, beaconLandAudioIssued = true };
            // Resolve the complete plan before publishing any IDs, borrowing
            // contracts, or spending the sole use. No spawn or audio in planning.
            List<CallRecord> children;
            try
            {
                for (int slot = 0; slot < ships.Length; slot++)
                {
                    if (ships[slot] != null) continue;
                    var extra = new ContractRecord { id = nextShip++, reinforcement = true, map = map, tile = map.Tile,
                        state = ContractState.Incoming, stationAnchor = center, orbitSlot = slot, paidValue = 0,
                        loadout = new List<K>(), arrivalTick = arrive, expiryTick = root.endTick,
                        arrivalAnnounced = true, departureAnnounced = true };
                    extra.shipName = ShipNames.Allocate(extra, registry.contracts.Concat(ships));
                    ships[slot] = extra;
                }
                children = FleetSchedule.Plan(root, ships);
            }
            catch (Exception e)
            {
                reason = "The fleet could not assemble. The order is still available.";
                Log.Error("[SuperDestroyer] Fleet planning failed before commit. " + e);
                return false;
            }
            int extension = root.endTick - now + BonusTicks;
            foreach (ContractRecord h in ships)
            {
                h.fleetOrderId = id;
                if (h.reinforcement) registry.contracts.Add(h);
                else
                {
                    h.expiryTick = Math.Max(h.expiryTick, now) + extension;
                    h.warningAnnounced = false;
                }
            }
            ticket.state = ContractState.Directing;
            ticket.fleetOrderId = id;
            ticket.map = map; ticket.tile = map.Tile;
            registry.nextContractId = nextShip;
            registry.nextCallId = id + 1 + children.Count;
            registry.calls.Add(root);
            registry.calls.AddRange(children);
            order = root;
            TransportSupport.FleetExtension?.Invoke(map, id, extension);
            if (jump && map == Find.CurrentMap)
            {
                root.ftlCueAnnounced = true;
                Effects.PlayCue("FTL", map, mark);
            }
            Messages.Message(Title + " · " + ships.Count(h => h.reinforcement) + " jumping in, " +
                ships.Count(h => !h.reinforcement) + " on station.", new TargetInfo(center, map), MessageTypeDefOf.ThreatSmall, false);
            return true;
        }

        internal static void Tick(GameComponent_SD registry, CallRecord root, int now)
        {
            bool gone = root.map == null || !Find.Maps.Contains(root.map);
            if (!gone && now < root.endTick)
            {
                if (root.phase == CallPhase.Beacon)
                {
                    foreach (var h in registry.contracts)
                        if (h.fleetOrderId == root.id && h.state == ContractState.Incoming && now >= h.arrivalTick)
                        { h.state = ContractState.Operational; h.operationalTick = h.arrivalTick; }
                    if (now >= root.startTick) root.phase = CallPhase.Effect;
                }
                return;
            }
            foreach (var h in registry.contracts)
            {
                if (h.fleetOrderId != root.id) continue;
                h.fleetOrderId = 0;
                if (h.id == root.contractId || gone)
                { h.state = ContractState.Terminated; h.result = gone ? "map_removed" : "fleet_completed"; }
                else if (h.reinforcement || h.deferredDeparture != null)
                {
                    registry.BeginDeparture(h, h.deferredDeparture ?? "fleet_departed");
                    h.deferredDeparture = null;
                }
            }
            root.phase = gone ? CallPhase.Cancelled : CallPhase.Complete;
            root.result = gone ? "map_removed" : "fleet_completed";
        }
    }
}
