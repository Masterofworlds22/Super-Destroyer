using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace SuperDestroyer
{
    public sealed partial class Building_SDSentry
    {
        public const int MortarDeadZone = 15, MortarBlindRange = 50, MortarMaximum = 70;
        const int MortarPoll = 15, MortarSettle = 32, MortarSpacing = 60;
        int mortarNext, mortarSalvo, mortarLeft, mortarSettled, mortarId = -1;
        IntVec3 mortarAim = IntVec3.Invalid;
        Thing mortarTracking;
        bool suppressAcquisition, retrying;

        void ExposeMortar()
        {
            Scribe_Values.Look(ref retrying, "sdMortarIdle");
            Scribe_Values.Look(ref mortarNext, "sdMortarNext");
            Scribe_Values.Look(ref mortarSalvo, "sdMortarSalvo");
            Scribe_Values.Look(ref mortarLeft, "sdMortarLeft");
            Scribe_Values.Look(ref mortarSettled, "sdMortarSettled");
            Scribe_Values.Look(ref mortarId, "sdMortarId", -1);
            Scribe_Values.Look(ref mortarAim, "sdMortarAim", IntVec3.Invalid);
            Scribe_References.Look(ref mortarTracking, "sdMortarTracking");
        }

        int MortarRounds => kind == StratagemKind.SentryMortar ? 4 : 1;

        bool MortarReach(Thing t)
        {
            int d = Position.DistanceToSquared(t.Position);
            if (d < MortarDeadZone * MortarDeadZone || d > MortarMaximum * MortarMaximum ||
                t.Position.GetRoof(Map)?.isThickRoof == true || t is Pawn flyer && flyer.Flying) return false;
            if (kind != StratagemKind.SentryMortar && (!(t is Pawn) || !OrbitalFields.Open(Map, t.Position))) return false;
            if (kind == StratagemKind.SentryMortarGas && t is Pawn pawn && Hediff_SDGassed.Susceptibility(pawn) <= 0f)
                return false;
            return d <= MortarBlindRange * MortarBlindRange || SentrySmokeVisibility.CanTrack(this, t);
        }

        LocalTargetInfo MortarTarget()
        {
            if (!IsOperational || SentryStunned || Position.Roofed(Map)) return LocalTargetInfo.Invalid;
            Thing best = null;
            int lowest = int.MaxValue;
            foreach (IAttackTarget contact in Map.attackTargetsCache.GetPotentialTargetsFor(this))
            {
                Thing t = contact.Thing;
                if (t == null || !t.Spawned || t.Map != Map) continue;
                int score = Position.DistanceToSquared(t.Position);
                if (score > lowest || score < MortarDeadZone * MortarDeadZone || score > MortarMaximum * MortarMaximum) continue;
                if (!(t is Pawn pawn)) score += 20000;
                else if (kind == StratagemKind.SentryMortarGas && pawn.health.hediffSet.HasHediff<Hediff_SDGassed>())
                    score += MortarMaximum * MortarMaximum; // Prefer any legal unexposed target, then the closest.
                if (score > lowest || score == lowest && best != null && t.thingIDNumber >= best.thingIDNumber) continue;
                if (!Eligible(t)) continue;
                lowest = score;
                best = t;
            }
            return best == null ? LocalTargetInfo.Invalid : new LocalTargetInfo(best);
        }

        void SetControlledBearing(float yaw)
        {
#if SD_CE
            NonSnapTurretRot = Mathf.Repeat(yaw, 360f);
#else
            OwnedAim = yaw;
#endif
        }

        void MortarTick(int now, float bearing)
        {
            SetControlledBearing(bearing);
            if (SentryStunned) return;
            if (Position.Roofed(Map))
            {
                mortarTracking = null;
                mortarSettled = 0;
                // A newly built roof blocks the tube. Never bank an instant
                // stream of shots to discharge when the roof is removed.
                if (mortarLeft != 0)
                {
                    mortarLeft = 0;
                    mortarNext = now + SentrySupport.CycleTicks(kind);
                }
                return;
            }

            if (mortarLeft == 0)
            {
                if (now < mortarNext)
                {
                    if (retrying || mortarSalvo == 0 || now - lastEmissionTick > 75 && mortarNext - now > 120)
                        SetControlledBearing(SentryIdleScan.NextAim(idleScan, bearing));
                    return;
                }
                if (mortarTracking == null)
                {
                    mortarTracking = MortarTarget().Thing;
                    mortarSettled = 0;
                }
                // Repeat expensive distant LOS tests only on the scan clock and
                // at commitment. A lost or invalid pawn is dropped immediately.
                if (mortarTracking == null || !mortarTracking.Spawned || mortarTracking.Map != Map ||
                    ((now % MortarPoll == 0 || mortarSettled + 1 >= MortarSettle) && !Eligible(mortarTracking)))
                {
                    mortarTracking = null;
                    retrying = true;
                    mortarNext = now + MortarPoll;
                    return;
                }
                retrying = false;
                SentryIdleScan.NotifyBusy(idleScan);
                currentTargetInt = mortarTracking;
                float wanted = (mortarTracking.Position - Position).ToVector3().AngleFlat();
                float aim = Mathf.MoveTowardsAngle(bearing, wanted, SentrySupport.TurnSpeed(kind));
                SetControlledBearing(aim);
                if (Mathf.Abs(Mathf.DeltaAngle(aim, wanted)) > 2f) { mortarSettled = 0; return; }
                if (++mortarSettled < MortarSettle) return;
                // Commit to ground once. Later rounds do not home or swing to a
                // new target if this one dies, flees or closes with friendlies.
                mortarAim = mortarTracking.Position;
                mortarId = mortarTracking.thingIDNumber;
                mortarTracking = null;
                mortarSettled = 0;
                mortarLeft = MortarRounds;
                mortarSalvo++;
            }
            currentTargetInt = mortarAim;
            if (now < mortarNext) return;
            if (!mortarAim.InBounds(Map) || mortarAim.GetRoof(Map)?.isThickRoof == true)
            {
                mortarLeft = 0;
                mortarNext = now + SentrySupport.CycleTicks(kind);
                return;
            }
            int round = MortarRounds - mortarLeft;
            var source = SentryPresentation.MuzzleFor(this, 0);
            var point = MortarScatter(round);
            SDMortarShell shell = null;
            try
            {
                shell = (SDMortarShell)ThingMaker.MakeThing(AttackVerb.verbProps.defaultProjectile);
                GenSpawn.Spawn(shell, source.ToIntVec3(), Map);
                shell.Lob(this, source, point);
            }
            catch
            {
                if (shell?.Destroyed == false) shell.Destroy();
                mortarLeft = 0;
                mortarNext = now + SentrySupport.CycleTicks(kind);
                throw;
            }
            ammo--;
            emittedShots++;
            mortarLeft--;
            lastEmissionTick = now;
            lastEmissionSource = source;
            // Credit the setup for the next volley against the reload, but
            // don't let a stun shorten the spacing between individual rounds.
            mortarNext = now + (mortarLeft > 0 ? MortarSpacing :
                SentrySupport.CycleTicks(kind) - (MortarRounds - 1) * MortarSpacing - (MortarSettle - 1));
            SentrySupport.Cue("SD_MortarLaunch", Map, source);
            SentrySupport.ObserveEmission(this, new SentryEmission {
                tick = now, sentryId = thingIDNumber, callId = callId, kind = kind, projectileId = shell.thingIDNumber,
                targetId = mortarId, engagementTargetId = mortarId, ammoRemaining = ammo, source = source,
                shotHeight = ShotHeight, aimCell = mortarAim, headAngle = AimAngle, shotRotation = shell.Heading.AngleFlat(),
                shotAngle = shell.Elevation, volleySerial = mortarSalvo, volleyShot = round + 1
            });
        }

        IntVec3 MortarScatter(int round)
        {
            // A single control shell has to find open ground, even by a wall.
            if (MortarRounds == 1) return mortarAim;
            // Stable local dispersion. No random state consumed by the renderer
            // or by restoring a volley. The first shell is the ranging shot.
            uint h = unchecked((uint)(thingIDNumber * 15731 + mortarSalvo * 786433 + round * 31337));
            h = unchecked((h ^ (h >> 16)) * 0x7feb352d);
            h = unchecked((h ^ (h >> 15)) * 0x846ca68b);
            h ^= h >> 16;
            float radius = round == 0 ? .84f : Mathf.Lerp(1.6f, 4f, (h & 65535) / 65535f);
            var c = (mortarAim.ToVector3Shifted() + Vector3.forward.RotatedBy((h >> 16) * (360f / 65536f)) * radius).ToIntVec3();
            return c.InBounds(Map) ? c : mortarAim;
        }
    }
}
