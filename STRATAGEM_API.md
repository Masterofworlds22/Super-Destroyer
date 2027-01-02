# Companion stratagems in Super Destroyer 0.4.120

Use this API for a War Table purchase that an operator can call by throwing a signal ball. A companion supplies its own definition and a stateless [StratagemProviderV1](Source/Core/Shared/StratagemProviderV1.cs). The ship handles the catalogue, silver, loadout, arrow input, reservations, target preview, throw, beacon, timing, command and saved stock on both combat backends. The companion owns its payload.

## Permanent allocations

| Decimal kind | Owner | Rule |
| --- | --- | --- |
| 0–999 except 45 | Super Destroyer | Existing enum values stay fixed. Append new built-ins and update the saved-ID check in [build.py](build.py). |
| 45 | `mow.seafvehicles.patriot` | `SEAF_EXO45_Deployment` |
| 1000–19999 | Other companions | Coordinate a free block before shipping. |
| 20000–20999 | `mow.seafvehicles.patriot` | SEAF Vehicles, including the three assignments below. |
| 21000–2147483647 | Other companions | Coordinate a free block before shipping. |

| Model | Kind | defName |
| --- | ---: | --- |
| EXO-49 Emancipator | 20001 | `SEAF_EXO49_Deployment` |
| EXO-51 Lumberer | 20002 | `SEAF_EXO51_Deployment` |
| EXO-55 Breakthrough | 20003 | `SEAF_EXO55_Deployment` |

Propose a block with the player-facing package ID, definitions and numbers to the ship maintainer. Record the agreed allocation here before release. Keep retired slots reserved. Use the same positive decimal integer, package ID and globally unique, case-sensitive defName on every backend and in every version. Never allocate by load order, list position, name hash, model number or first available slot. Keep vehicle models in an explicit mapping. Leave companion numbers unnamed in `StratagemKind`.

Native 49, 51 and 55 always mean Orbital Gas, Eagle Napalm and Gas Mortar. Earlier experimental vehicle saves need the vehicle mod's migration before RimWorld parses the affected tokens. Preserve the original save. The ship cannot safely infer a former model from an ambiguous integer.

## Add a provider

Reference the matching RimWorld 1.7 assemblies and `SuperDestroyer.dll` at build time. Load the companion after `mow.superdestroyer` and ship only your own code and content. For example, put the following definition in your mod's active Defs folder. **70001 is an example for a local test.** Agree on a permanent number before distribution.

```xml
<Defs>
  <SuperDestroyer.StratagemDef>
    <defName>Example_SteelDelivery</defName>
    <label>steel delivery</label>
    <kind>70001</kind>
    <code>DURRLLUD</code>
    <iconPath>UI/Destroyer</iconPath>
    <role>Deliver a small stack of steel near the beacon.</role>
    <category>cargo</category>
    <inclusionCost>250</inclusionCost>
    <cooldownTicks>3600</cooldownTicks>
    <callInTicks>120</callInTicks>
    <effectTicks>1</effectTicks>
    <footprintRadius>1</footprintRadius>
    <modExtensions>
      <li Class="Example.SteelDelivery">
        <group>Supply</group>
        <shortLabel>Steel</shortLabel>
        <oncePerHire>false</oncePerHire>
      </li>
    </modExtensions>
  </SuperDestroyer.StratagemDef>
</Defs>
```

```csharp
using RimWorld;
using SuperDestroyer;
using Verse;

namespace Example
{
    public sealed class SteelDelivery : StratagemProviderV1
    {
        public override bool Deploy(CallRecord call, out string reason)
        {
            Thing cargo = ThingMaker.MakeThing(ThingDefOf.Steel);
            cargo.stackCount = 7;
            if (!GenPlace.TryPlaceThing(cargo, call.beacon, call.map,
                                        ThingPlaceMode.Near, out Thing placed))
            {
                reason = "No space for the delivery.";
                return false;
            }
            call.target = placed;
            reason = null;
            return true;
        }
    }
}
```

The extension on the definition is the registration. Use exactly one. Select `Supply`, `Defensive` or `Offensive` for the group. Supply and Defensive have friendly blue beacons. Use a unique icon path and filename for your mod. An optional `UI/White/<filename>` provides a white command layer. The original icon is the fallback. Label, role, icon path, a nonempty code made of U/D/L/R and a positive base cost are required. The player's price multiplier and normal contract fee apply.

Call-in and cooldown are nonnegative ticks. Effect duration is at least one tick. The sum of call-in and duration must fit a signed 32-bit counter. At normal speed 60 ticks is one second. Keep the radius between zero and RimWorld's radial grid maximum. Set `oncePerHire` for one release per contract. Otherwise the call becomes available again after its cooldown.

## Lifecycle

1. [StratagemRegistryV1](Source/Core/Shared/StratagemRegistryV1.cs) builds a read-only view after RimWorld loads definitions. Early probes return false or an empty catalogue. After `IsReady`, use `TryGet(kind, out def)` for a unique definition, `HasProvider(kind)` for V1 and `SDService.CatalogueKinds` for effective purchase choices. Additional providers sort by numeric ID. Use `SDService.TryQuote` for a selection. A bare definition alone never adds a new offer.
2. `Unavailable(pawn, contract)` gates use of a paid slot. Return null to allow use or a short reason to block it. Omit the definition from the active mod configuration when a required payload is absent. The availability callback runs after purchase.
3. `Footprint(map, cell, heading)` returns preview cells or null for the radial default. `InvalidTarget(map, cell, heading, callId)` returns null to allow or a reason to reject. Expect repeated calls, including ID −1 before release, the actual cell at contact and a final check before deployment. Normal outdoor, range, roof and path rules still apply. Keep all these queries cheap and free of side effects.
4. The ship commits cooldown and stock once the signal spawns. A later obstruction, rejection or callback failure consumes that use. `OnBeacon(call)` runs at valid contact. Use `call.beacon` for the actual destination. `call.requested` holds the original aim.
5. `Deploy(call, out reason)` runs once on the first processing tick at or after `startTick`. Return false with a reason to cancel. Validate before causing irreversible changes. The ship cannot roll back partial work done by a callback. The saved phase prevents repeating a completed deployment.
6. `Tick(call)` runs during Beacon and Effect, including the last effect tick at `endTick`. `Draw(call)` is for the displayed map only. Use game ticks for simulation and keep drawing free of game state changes. Avoid mutating ship timers, phases, queues or the registry. Store additional per-call state in a companion-owned saved component keyed by call ID. Never store it on the shared definition.

## Saves, conflicts and older companions

RimWorld keeps native enum names and external decimal IDs. The existing positive Int32 job field, lists and keyed cooldowns can carry sparse IDs. The paid contract also stores `sdExternalOwnersV1`, a map from each external ID to `lowercasePackageId:ExactDefName`. Orders and live calls resolve through their contract. Renaming or moving that identity needs an explicit migration. A missing owner, another package reusing the number or an unrecognized bare number leaves the slot disabled. On load the ship releases affected reservations, prunes only invalid orders and cancels affected live calls. The slot and recorded stock survive. Restoring a provider does not replay cancelled deliveries. Restore the original mod set and load the backup to resume the original call. Companion-specific objects and saves still need the owning mod.

Duplicate IDs or defNames produce a `[SuperDestroyer]` warning with the packages, definitions, labels and numbers. The ship disables all competing external entries and preserves a unique built-in definition. Check the log for rejected fields or reserved allocations. Resolve conflicts in the mods before loading a valued save. Neither registration order nor automatic reassignment is a tie-breaker.

Existing Patriot builds may retain their catalogue, charge, presentation and delivery hooks. Four direct reads of `SDService.SupportedKinds` remain for the legacy patches in `NewPurchaseAllowed`, `get_CatalogueKinds`, `GameComponent_SD.AvailableCore` and `CommitRelease`. The ship recognizes the four exact vehicle identities above in older untagged saves. No other bare number gets an inferred owner.

For older ship support, probe `Type.GetType("SuperDestroyer.StratagemRegistryV1, SuperDestroyer", false)` from code that can load without V1. Keep V1-dependent types and XML in an adapter loaded only on supported ship versions or require 0.4.120 or newer. Skip legacy dispatch for any definition handled through V1. Specialized systems such as mounted throws, vehicle tracking, shared Eagle rearm, unique loadout rules and resupply manifests may still need their own integration. The ship has no required dependency on a companion mod.
