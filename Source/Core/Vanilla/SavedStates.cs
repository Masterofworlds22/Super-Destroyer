using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
namespace SuperDestroyer
{
    public sealed class EquipmentManifest : IExposable
    {
        public string weaponDefName = EquipmentCatalogue.WeaponDefName, ammoDefName = EquipmentCatalogue.AmmoDefName;
        public int magazineSize = 175, resupplyAmmoCount = 350, bundleRevision = 1, quotedInclusionCost;
        public QualityCategory quality = QualityCategory.Normal;
        public float condition = 1f;
        public StratagemKind kind = StratagemKind.SupportMG43;
        public string ammoSetDefName, supplyDefName;
        public int supplyCount;
        public int deliveryCount = 1;
        public List<EquipmentManifest> entries;
        public EquipmentManifest Clone() { EquipmentManifest copy = (EquipmentManifest)MemberwiseClone(); copy.entries = entries?.Select(e => e?.Clone()).ToList(); return copy; }
        public void ExposeData()
        {
            Scribe_Values.Look(ref weaponDefName, "weaponDefName", EquipmentCatalogue.WeaponDefName);
            Scribe_Values.Look(ref ammoDefName, "ammoDefName", EquipmentCatalogue.AmmoDefName);
            Scribe_Values.Look(ref magazineSize, "magazineSize", 175); Scribe_Values.Look(ref resupplyAmmoCount, "resupplyAmmoCount", 350);
            Scribe_Values.Look(ref bundleRevision, "bundleRevision", 1); Scribe_Values.Look(ref quotedInclusionCost, "quotedInclusionCost");
            Scribe_Values.Look(ref quality, "quality", QualityCategory.Normal); Scribe_Values.Look(ref condition, "condition", 1f);
            Scribe_Values.Look(ref kind, "kind", StratagemKind.SupportMG43); Scribe_Values.Look(ref ammoSetDefName, "ammoSetDefName");
            Scribe_Values.Look(ref supplyDefName, "supplyDefName"); Scribe_Values.Look(ref supplyCount, "supplyCount");
            Scribe_Values.Look(ref deliveryCount, "deliveryCount", 1);
            Scribe_Collections.Look(ref entries, "entries", LookMode.Deep);
        }
    }

    public enum OrbitalBarrageShotState { Scheduled, InFlight, Impacted, Stopped, OutsideMap, Missing }

    // Freeze the paid call's schedule and scatter once. A later definition update,
    // pawn movement, load, or a different ship's hover cannot reroll this attack.
    public sealed class OrbitalBarrageState : IExposable
    {
        public int version = 3, firstLaunchTick = -1, flightTicks = OrbitalBarrages.FlightTicks;
        public int incomingLeadTicks = OrbitalBarrages.IncomingLeadTicks;
        public float scatterRadius = OrbitalBarrages.ScatterRadius;
        public float launchHeight = OrbitalBarrages.BaseLaunchHeight, launchSpeed = OrbitalBarrages.BaseLaunchSpeed;
        public float gravityPerHeight = 5.6f;
        // Version4 belongs only to new120/Walking calls. Existing380 versions
        // keep their original omitted defaults and are never upgraded on load.
        public string projectileDef = "SD_380Shell";
        public string profileId;
        public int lastEmissionTick = -1;
        public float blastRadius = OrbitalBarrages.BlastRadius;
        public Vector3 patternHeading, patternOrigin;
        public float advancePerSecond;
        // Only new120 plans snapshot this authored request clock. The native
        // +220/+224 trigger semantics are unknown; old profiles keep it absent.
        public int approachDelayTicks = -1;
        public List<OrbitalBarrageShot> shots = new List<OrbitalBarrageShot>();
        public void ExposeData()
        {
            Scribe_Values.Look(ref version, "version", 1);
            bool frozenProfile = version >= 4;
            Scribe_Values.Look(ref firstLaunchTick, "firstLaunchTick", -1);
            // Version 1 omitted its then-default 240/100 values from saves.
            Scribe_Values.Look(ref flightTicks, "flightTicks", version < 2 ? 240 : version < 3 ? 120 : OrbitalBarrages.FlightTicks, frozenProfile);
            Scribe_Values.Look(ref incomingLeadTicks, "incomingLeadTicks", version < 2 ? 0 : version < 3 ? 120 : OrbitalBarrages.IncomingLeadTicks, frozenProfile);
            Scribe_Values.Look(ref scatterRadius, "scatterRadius", OrbitalBarrages.ScatterRadius, frozenProfile);
            Scribe_Values.Look(ref launchHeight, "launchHeight", OrbitalBarrages.BaseLaunchHeight, frozenProfile);
            Scribe_Values.Look(ref launchSpeed, "launchSpeed", version < 2 ? 100f : version < 3 ? 216.85f : OrbitalBarrages.BaseLaunchSpeed, frozenProfile);
            Scribe_Values.Look(ref gravityPerHeight, "gravityPerHeight", 5.6f, frozenProfile);
            Scribe_Values.Look(ref projectileDef, "projectileDef", "SD_380Shell", frozenProfile);
            Scribe_Values.Look(ref profileId, "profileId", null, frozenProfile);
            Scribe_Values.Look(ref lastEmissionTick, "lastEmissionTick", -1, frozenProfile);
            Scribe_Values.Look(ref blastRadius, "blastRadius", OrbitalBarrages.BlastRadius, frozenProfile);
            Scribe_Values.Look(ref patternHeading, "patternHeading", default(Vector3), frozenProfile);
            Scribe_Values.Look(ref patternOrigin, "patternOrigin", default(Vector3), frozenProfile);
            Scribe_Values.Look(ref advancePerSecond, "advancePerSecond", 0f, frozenProfile);
            Scribe_Values.Look(ref approachDelayTicks, "approachDelayTicks", -1, frozenProfile);
            Scribe_Collections.Look(ref shots, "shots", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && shots == null) shots = new List<OrbitalBarrageShot>();
        }
    }

    public sealed class OrbitalBarrageShot : IExposable
    {
        public int index, dueTick, launchTick = -1, terminalTick = -1, projectileId = -1, incomingTick = -1;
        public Vector3 source, destination, patternCenter;
        public float initialHeight, initialSpeed;
        public Thing projectile;
        public OrbitalBarrageShotState state;
        public bool incomingIssued;
        public bool fire120Issued, approach120Issued, stop120Issued;
        public int fire120Tick = -1, approach120Tick = -1, stop120Tick = -1;
        public string result;
        public void ExposeData()
        {
            Scribe_Values.Look(ref index, "index"); Scribe_Values.Look(ref dueTick, "dueTick");
            Scribe_Values.Look(ref launchTick, "launchTick", -1); Scribe_Values.Look(ref terminalTick, "terminalTick", -1);
            Scribe_Values.Look(ref projectileId, "projectileId", -1);
            Scribe_Values.Look(ref source, "source"); Scribe_Values.Look(ref destination, "destination");
            Scribe_Values.Look(ref patternCenter, "patternCenter");
            Scribe_Values.Look(ref initialHeight, "initialHeight"); Scribe_Values.Look(ref initialSpeed, "initialSpeed");
            Scribe_References.Look(ref projectile, "projectile"); Scribe_Values.Look(ref state, "state");
            Scribe_Values.Look(ref incomingIssued, "incomingIssued"); Scribe_Values.Look(ref result, "result");
            Scribe_Values.Look(ref incomingTick, "incomingTick", -1);
            Scribe_Values.Look(ref fire120Issued, "fire120Issued");
            Scribe_Values.Look(ref approach120Issued, "approach120Issued");
            Scribe_Values.Look(ref stop120Issued, "stop120Issued");
            Scribe_Values.Look(ref fire120Tick, "fire120Tick", -1);
            Scribe_Values.Look(ref approach120Tick, "approach120Tick", -1);
            Scribe_Values.Look(ref stop120Tick, "stop120Tick", -1);
        }
    }


    public enum EagleAirstrikeShotState { Scheduled, InFlight, Impacted, Stopped, OutsideMap, Missing, Dispersed }

    // The physical ball's landed center and the committed throw direction own
    // this immutable manifest. Neither a definition edit nor pawn motion can
    // translate, rotate, reroll or replenish already purchased ordnance.
    public sealed class EagleAirstrikeState : IExposable
    {
        public int version = 2, firstReleaseTick = -1, approachStartTick = -1, flightTicks = EagleAirstrikes.FlightTicks;
        public float launchHeight = EagleAirstrikes.BaseLaunchHeight, gravityPerHeight = 5.6f;
        public float aircraftCellsPerTick = EagleAirstrikes.AircraftCellsPerTick, approachDistance;
        public Vector3 frozenCenter, throwHeading, flightHeading;
        public bool approachAudioIssued, releaseAudioIssued;
        public List<EagleAirstrikeShot> shots = new List<EagleAirstrikeShot>();
        public void ExposeData()
        {
            Scribe_Values.Look(ref version, "version", 1);
            Scribe_Values.Look(ref firstReleaseTick, "firstReleaseTick", -1);
            Scribe_Values.Look(ref approachStartTick, "approachStartTick", -1);
            Scribe_Values.Look(ref flightTicks, "flightTicks", EagleAirstrikes.FlightTicks);
            Scribe_Values.Look(ref launchHeight, "launchHeight", EagleAirstrikes.BaseLaunchHeight);
            Scribe_Values.Look(ref gravityPerHeight, "gravityPerHeight", 5.6f);
            Scribe_Values.Look(ref aircraftCellsPerTick, "aircraftCellsPerTick", EagleAirstrikes.AircraftCellsPerTick);
            Scribe_Values.Look(ref approachDistance, "approachDistance");
            Scribe_Values.Look(ref frozenCenter, "frozenCenter");
            Scribe_Values.Look(ref throwHeading, "throwHeading");
            Scribe_Values.Look(ref flightHeading, "flightHeading");
            Scribe_Values.Look(ref releaseAudioIssued, "releaseAudioIssued");
            Scribe_Values.Look(ref approachAudioIssued, "approachAudioIssued");
            Scribe_Collections.Look(ref shots, "shots", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && shots == null) shots = new List<EagleAirstrikeShot>();
        }
    }

    public sealed class EagleAirstrikeShot : IExposable
    {
        public int index, dueTick, launchTick = -1, terminalTick = -1, projectileId = -1;
        public Vector3 source, destination;
        public float initialHeight, initialSpeed;
        public Thing projectile;
        public EagleAirstrikeShotState state;
        public string result;
        public void ExposeData()
        {
            Scribe_Values.Look(ref index, "index"); Scribe_Values.Look(ref dueTick, "dueTick");
            Scribe_Values.Look(ref launchTick, "launchTick", -1); Scribe_Values.Look(ref terminalTick, "terminalTick", -1);
            Scribe_Values.Look(ref projectileId, "projectileId", -1);
            Scribe_Values.Look(ref source, "source"); Scribe_Values.Look(ref destination, "destination");
            Scribe_Values.Look(ref initialHeight, "initialHeight"); Scribe_Values.Look(ref initialSpeed, "initialSpeed");
            Scribe_References.Look(ref projectile, "projectile"); Scribe_Values.Look(ref state, "state");
            Scribe_Values.Look(ref result, "result");
        }
    }


    public enum Eagle500Phase { Scheduled, InFlight, Fusing, Detonated, Stopped, OutsideMap, Missing }

    public sealed class Eagle500State : IExposable
    {
        public int version = 2, firstReleaseTick = -1, approachStartTick = -1, flightTicks = Eagle500Bombs.FlightTicks,
            fuseTicks = Eagle500Bombs.FuseTicks, launchTick = -1, contactTick = -1, detonationTick = -1, terminalTick = -1,
            projectileId = -1, explosionId = -1;
        public float launchHeight = Eagle500Bombs.BaseLaunchHeight, gravityPerHeight = 5.6f,
            aircraftCellsPerTick = Eagle500Bombs.AircraftCellsPerTick, approachDistance;
        public Vector3 frozenCenter, throwHeading, flightHeading, releaseSource, contactPosition;
        public bool approachAudioIssued, releaseAudioIssued, contactAudioIssued, detonationCommitted;
        public Eagle500Phase phase;
        public string result;
        public Thing projectile, explosion;
        public void ExposeData()
        {
            Scribe_Values.Look(ref version, "version", 1);
            Scribe_Values.Look(ref firstReleaseTick, "firstReleaseTick", -1); Scribe_Values.Look(ref approachStartTick, "approachStartTick", -1);
            Scribe_Values.Look(ref flightTicks, "flightTicks", Eagle500Bombs.FlightTicks); Scribe_Values.Look(ref fuseTicks, "fuseTicks", Eagle500Bombs.FuseTicks);
            Scribe_Values.Look(ref launchTick, "launchTick", -1); Scribe_Values.Look(ref contactTick, "contactTick", -1);
            Scribe_Values.Look(ref detonationTick, "detonationTick", -1); Scribe_Values.Look(ref terminalTick, "terminalTick", -1);
            Scribe_Values.Look(ref projectileId, "projectileId", -1); Scribe_Values.Look(ref explosionId, "explosionId", -1);
            Scribe_Values.Look(ref launchHeight, "launchHeight", Eagle500Bombs.BaseLaunchHeight); Scribe_Values.Look(ref gravityPerHeight, "gravityPerHeight", 5.6f);
            Scribe_Values.Look(ref aircraftCellsPerTick, "aircraftCellsPerTick", Eagle500Bombs.AircraftCellsPerTick); Scribe_Values.Look(ref approachDistance, "approachDistance");
            Scribe_Values.Look(ref frozenCenter, "frozenCenter"); Scribe_Values.Look(ref throwHeading, "throwHeading");
            Scribe_Values.Look(ref flightHeading, "flightHeading"); Scribe_Values.Look(ref releaseSource, "releaseSource");
            Scribe_Values.Look(ref contactPosition, "contactPosition"); Scribe_Values.Look(ref phase, "phase"); Scribe_Values.Look(ref result, "result");
            Scribe_Values.Look(ref approachAudioIssued, "approachAudioIssued"); Scribe_Values.Look(ref releaseAudioIssued, "releaseAudioIssued");
            Scribe_Values.Look(ref contactAudioIssued, "contactAudioIssued"); Scribe_Values.Look(ref detonationCommitted, "detonationCommitted");
            Scribe_References.Look(ref projectile, "projectile"); Scribe_References.Look(ref explosion, "explosion");
        }
    }


    public sealed class FlagDesecrationRecord : IExposable
    {
        public int podId, callerId, offenseTick, contractId, orbitSlot = -1;
        public Pawn caller;
        public Map impactMap;
        public IntVec3 callerCell = IntVec3.Invalid;
        public List<int> originalFlagIds = new List<int>(), holderIds = new List<int>();
        public int retaliationCallId = -1;
        public string result = "pending";
        public void ExposeData()
        {
            Scribe_Values.Look(ref podId, "podId"); Scribe_Values.Look(ref callerId, "callerId");
            Scribe_Values.Look(ref offenseTick, "offenseTick");
            Scribe_Values.Look(ref contractId, "contractId"); Scribe_Values.Look(ref orbitSlot, "orbitSlot", -1);
            Scribe_References.Look(ref caller, "caller"); Scribe_References.Look(ref impactMap, "impactMap");
            Scribe_Values.Look(ref callerCell, "callerCell", IntVec3.Invalid);
            Scribe_Collections.Look(ref originalFlagIds, "originalFlagIds", LookMode.Value);
            Scribe_Collections.Look(ref holderIds, "holderIds", LookMode.Value);
            Scribe_Values.Look(ref retaliationCallId, "retaliationCallId", -1);
            Scribe_Values.Look(ref result, "result", "pending");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                originalFlagIds = originalFlagIds ?? new List<int>();
                holderIds = holderIds ?? new List<int>();
            }
        }
    }


}
