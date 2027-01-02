# Super Destroyer

**RimWorld 1.7** · **Unstable source snapshot 0.4.120** · Vanilla and Combat Extended

[Super Destroyer](https://github.com/Masterofworlds22/Super-Destroyer) by **Masterofworlds22** brings orbital fire support and Pelican expeditions to RimWorld. At a powered Galactic War Table, up to four colonists can assemble individual loadouts and pay for their contracts. Each destroyer arrives over the map and provides a limited window of support.

- Call orbital precision strikes, barrages and lasers, or send an Eagle on a strafing run, airstrike or 500 kg bombing run.
- Cover a rescue or retreat with Orbital Smoke, or cut across a firing lane with Eagle Smoke.
- Drop sentries in Hellpods. With SEAF Weapons Lite, request compatible support weapons and their resupplies.
- Board a Pelican, travel to another surface tile and deploy the crew in personnel Hellpods.
- Spend the entire loadout on **Absolute Democracy** to direct a four-ship assault at one target area.

## Workshop build 0.4.120

The production-identity test build uses `mow.superdestroyer`, resolves `mow.seafweapons.lite` through the player-facing ID and includes the Pelican under the same ship package. The retired music track is absent from both variants.

After configuring the build environment below, run `python Workshop/build.py ../workshop-overlay` to compile both backends in a temporary copy. Apply the files from that new folder to a clean copy of the pinned player package. The default build still reproduces the original developer package.

[Workshop inputs and hashes](Workshop/manifest.json) identify the player ZIP and the changed files, including the external native icon and preview. The artwork is distributed separately.

## Changes in 0.4.120

Companion mods can add a standard targeted stratagem with a definition and a [V1 provider](STRATAGEM_API.md). Super Destroyer handles the War Table, payment, orders, throw, call timer and stock. A conflicting external ID disables the conflicting entries and reports their owners. Paid slots remember which definition they belong to.

All existing Super Destroyer numbers stay fixed. **45** stays with EXO-45. SEAF Vehicles owns **20000–20999**. Use the updated factory integration with 20001, 20002 and 20003 for its other three models. The earlier factory build that used 49, 51 and 55 conflicts with Orbital Gas, Eagle Napalm and Gas Mortar. Keep a copy of the original save and follow the vehicle mod's migration instructions. Stable Patriot can keep using its existing integration.

## Changes in 0.4.119

Eagle 110mm Rocket Pods now release both wings simultaneously in three pairs, eight ticks apart. A pair shares a firing report and a single heavy impact beat. Each rocket still has its own contact, damage and blast wave, including when Combat Extended merges other explosions. New passes fly at 90% of Strafing Run speed and cross the beacon 56 ticks after the first volley. The flyby sound follows that crossing. Already planned passes retain their saved speed and firing schedule.

The 23 additions on the unstable branch now use edited effects from the supplied audio banks and four command textures per choice. The three mortar sentries share the launch mechanism and use distinct impacts. The flame, laser and shield loops follow their emitters. Incendiary strikes use their own samples in the existing barrage and airstrike mixers.

The sentry heads, shield projector, four mines, two launchers, rocket pods and Eagle payloads use orthographic renders of supplied models. The machine gun retains the lower deck and 1.12-cell reach. Each mine leaves a separate socket on a rotating panel. Existing saves can resume a mine in flight without the new visual offset. The source tree excludes third-party media.

## Changes in 0.4.118

**MD-8 Gas Mines** cost 550 silver before scaling. Enter **↓ ← ← →** for six waves of up to eight mines. An armed plate vents corrosive gas when damaged or when the last occupant leaves it. The cloud spreads up to six cells across connected open ground for 15 seconds. Gas can affect allies. Unprotected targets lose 35% movement speed and 20% of their armor ratings while disoriented. All Super Destroyer gas shares a single injury timer per pawn. Disarm recalls unused plates. Cooldown is two minutes.

## Changes in 0.4.117

**MD-I4 Incendiary Mines** cost 500 silver before scaling. Enter **↓ ← ← ↓** to scatter up to 48 charges. Damage or a foot lifting off the plate can ignite the ground, including under allies. A small blast leaves up to 15 seconds of burning fuel. Rain shortens the burn, firefoam puts it out, and overlapping fuel shares one heat pulse. Fires that catch on pawns and vegetation follow RimWorld’s own rules. Disarming a field recalls unused charges only. Cooldown is two minutes.

## Changes in 0.4.116

**MD-17 Anti-Tank Mines** cost 600 silver before scaling. Enter **↓ ← ↑ ↑** to scatter 18 mines across two rings. Infantry and light or medium mechs can cross undamaged plates. Heavy and ultra-heavy mechs, large animals and multicell hulls can set them off, including friendlies. Damage and landings directly on an allied sentry can also detonate a charge. Each mine produces one armor-piercing blast with no secondary fragments. Disarm unused mines from any plate in that field. Cooldown is two minutes.

Vanilla now plays the firing, incoming and impact sounds for all 30 rounds of Orbital Napalm Barrage. The 120 mm HE limit remains 18.

## Changes in 0.4.115

**MD-6 Anti-Personnel Minefield** costs 400 silver before scaling. Enter **↓ ← ↑ →** to send a dispenser. Six waves scatter up to 48 mines in a 14-cell radius. They arm after landing and explode on damage or pressure release. Allies and wildlife can set them off. Select a mine to disarm that field’s unused mines. Unused devices deactivate after one day. A mine that lands on an allied sentry explodes. Each MD-6 charge deals up to 84 blast damage in vanilla or 48 with four small fragments in Combat Extended.

## Changes in 0.4.114

**A/ARC-3 Tesla Tower** costs 500 silver before scaling. Enter **↓ ↑ → ↑ ← →** to deploy it. The tower charges for one second before striking a standing hostile within 12 cells. An arc can hit up to six targets, including allies, with six cells per jump and an 18-cell outer limit. The tower remains on station for two minutes and takes 90 seconds to recharge the call.

## Changes in 0.4.113

**A/LAS-98 Laser Sentry** costs 700 silver before scaling. Enter **↓ ↑ → ↓ ↑ →** to deploy it. The beam reaches 50 cells and favors smaller targets. It cools between engagements. Twenty seconds of continuous fire overloads it in a 4.5-cell blast. Deployment and cooldown each last two minutes.

## Changes in 0.4.112

**A/FLAM-40 Flame Sentry** costs 550 silver before scaling. Enter **↓ ↑ → ↓ ↑ ↑** to deploy it. It takes a second to ignite and can spray for 90 seconds within a 14-cell radius. It retracts after two minutes or when its fuel runs out. Allies can get burned. The call has a 90-second cooldown.

## Changes in 0.4.111

**A/GM-17 Gas Mortar Sentry** costs 550 silver before scaling. Enter **↓ ↑ → ↓ ←** to call it in. It prefers enemies unaffected by gas. Each shell creates a seven-cell gas field for 15 seconds. It fires one of its 23 shells every 4.5 seconds, with 15 to 70 cells of range and a 50-cell limit through cover. The cooldown is 120 seconds.

## Changes in 0.4.110

**A/M-23 EMS Mortar Sentry** costs 500 silver before scaling. Enter **↓ ↑ → ↓ →** to call it in. A single round every three seconds leaves an eight-second stun field, five cells in radius. It fires from 15 to 70 cells away, with a 50-cell limit through cover. It carries 36 rounds, lasts up to two minutes and recharges in 90 seconds.

## Changes in 0.4.109

**A/M-12 Mortar Sentry** costs 650 silver before scaling. Enter **↓ ↑ → → ↓** to drop it. Each four-shell volley commits to a patch of ground. Keep allies outside the blast area. Minimum range is 15 cells, with up to 50 cells through cover and 70 cells in clear sight. It carries 96 shells, lasts up to two minutes, and recharges in 120 seconds.

## Changes in 0.4.108

**Orbital Napalm Barrage** costs 1,000 silver before scaling. Enter **→ → ↓ ← → ↑** for six five-shell volleys over 22 seconds. The first shell reaches open ground about 7.45 seconds after the beacon lands. Keep friendlies clear of the 30-cell target radius. Burning fuel lasts up to 45 seconds per hit and the cooldown is 150 seconds.

## Changes in 0.4.107

**Eagle Napalm Airstrike** costs 650 silver before scaling. Enter **↑ → ↓ ↑** to drop six incendiary bombs across your throw. Burning fuel threatens friend and foe for up to 40 seconds. The aircraft carries three passes, returns in 15 seconds and rearms all selected Eagle weapons together in 90 seconds.

## Changes in 0.4.106

**Eagle Gas Airstrike** costs 650 silver before scaling. Enter **↑ → ← →** to lay four gas clouds across the direction of the throw. Each covers up to 12 cells from its center and lasts 15 seconds. The Eagle carries three passes and returns 15 seconds after a call. All selected Eagle payloads share a 90-second rearm.

Gas disorientation now also reduces natural and worn armor ratings by 20% alongside its 35% movement penalty. This applies to both gas strikes and clears with the disorientation. Gas does not reduce an item’s durability. CE can still specify a fixed rating for a body part.

## Changes in 0.4.105

**Orbital Gas Strike** costs 450 silver before scaling. Enter **→ → ↓ →** to cover open ground within 15 cells in corrosive gas for 15 seconds. Unprotected creatures and mechs suffer injuries, slower movement and impaired aim. Leave the cloud to recover your bearings. Existing injuries still need treatment. Overlapping clouds cannot multiply the damage rate. Recharges in 75 seconds.

## Changes in 0.4.104

**Orbital EMS Strike** costs 350 silver before the price multiplier. Enter **→ → ← ↓** and mark open ground. One shell blankets a 13-cell radius in static for 15 seconds. Allies and enemies can both be stunned. Walls and roofs shelter pawns, and resistant targets can recover between pulses. The strike deals no direct damage and recharges in 75 seconds.

## Changes in 0.4.103.1

**FX-12 Shield Generator Relay** costs 450 silver before the price multiplier. Choose it under Defensive, enter **↓ ↓ ← → ← →** and aim the pod. The gold ring previews a 15-cell field. It comes online one second after touchdown, lasts up to 40 seconds and can be called again after 90 seconds.

Defenders can fire out. The dome blocks incoming projectiles from either side, so move supporting shooters inside. Enemies can walk through, and blast damage near the rim can still reach you. The shield now holds 6,000 charge, up from 600, and restores 120 points per second, up from 60. Loading a 0.4.103 save preserves the percentage of charge remaining. An exhausted shield stays down. Losing the 450 HP generator also ends protection.

## Changes in 0.4.102

**Eagle Cluster Bomb** costs 600 silver before the price multiplier. Throw **↑ → ↓ ↓ →** toward the middle of the target line. The Eagle crosses the throw, releasing nine canisters that split into eight bomblets each. Keep friendly troops clear of the whole strip. Light charges do little damage to buildings.

Five passes per rearm. All Eagle weapons share the turnaround and the 90-second rearm. Map edges discard off-map drops. Shields can intercept an intact canister or individual bomblets. Vanilla and Combat Extended use their own native projectiles and explosions. The new saved ID is 46. Use the matching 0.4.102 player package for the icon and active saves.

## Changes in 0.4.101

**Orbital Airburst Strike** is an Offensive choice for 550 silver. Enter **→ → →** to send four shells over the beacon, four seconds apart. Each shell opens in flight and spreads twelve small explosive rounds across the area. The first rounds land about 3.45 seconds after the signal lands. Stay clear of the 13-cell warning ring until the last salvo. The 90-second cooldown starts when the operator throws the signal.

Both backends use native projectiles. High shields can intercept the carrier or individual rounds. Thick mountain roofs block the bomblets. A carrier aimed outside the map falls back to the beacon and any bomblet leaving the map is discarded. Cinematic Combat Effects is optional. Airburst uses saved ID 44 and leaves 45 for Patriot. Use the matching 0.4.101 player package for its four icon layers and for saves with active Airburst shells.

## Changes in 0.4.100

**Eagle 110mm Rocket Pods** joins Offensive under Eagles. It costs 700 silver and takes one slot. Enter **↑ → ↑ ←**. The pilot follows the direction of the throw and locks onto the largest visible hostile pawn or turret within 12 cells of the beacon. A targetless pass strikes the signal. The orange ring includes the four-cell blast and one cell of spread. CE fragments can travel farther.

The Eagle fires three pairs from its wing mounts. Each rocket commits to an aim point at launch, so fast targets can evade the later impact. The first rocket lands 3.4 seconds after the beacon on an unobstructed pass. Three uses share the Eagle's 15-second return and 90-second rearm. A loadout containing just this strike costs 1,700 silver at the default multiplier.

Saved ID 43 preserves the previous assignments. The 0.4.100 media package supplies the four new icon layers. Use the matching game package for a save with active Rocket Pods.

## Changes in 0.4.99

Use **Orbital Smoke Strike** (→ → ↓ ↑) to cover a position or **Eagle Smoke Strike** (↑ → ↑ ↓) to lay a crossing screen perpendicular to the throw. The first costs 250 silver and recharges after 45 seconds. The second costs 300 silver for three uses before the shared Eagle rearm. Both appear in Offensive. Their saved IDs are 41 and 42. First smoke arrives about 3.43 seconds after the signal lands for Orbital and 2.70 seconds for Eagle.

Both deliver six non-damaging canisters. Roofs and overhead interception stop individual rounds. Smoke spreads through connected cells around each open landing, then RimWorld handles concealment and dissipation. Expect about 40 seconds outdoors. Overlap refreshes cover. Smoke interrupts sentry tracking for both sides. Ordinary aimed fire becomes less reliable. Cinematic Combat Effects is optional.

The matching 0.4.99 media package includes four icon layers per strike. The release sounds reference Core directly. Keep these references separate from the explosive Airstrike and its impact audio.

## Changes in 0.4.98

**Orbital Railcannon Strike** joins the Offensive picker. At default prices it adds 1,000 silver to a contract. Enter **→ ↑ ↓ ↓ →** and put the beacon within 30 cells of a heavy target. A red designator tracks the largest visible, exposed hostile pawn or turret for 75 ticks. Once locked, it changes targets only if the original becomes ineligible. With no lock, the shot lands at the signal and can damage an enemy structure there.

The single round delivers 3,000 armor-piercing damage to the core of a pawn or directly to the structure. There is no blast radius. The round pierces personal shield belts and thin roofs. Mountains block targeting and overhead shields can intercept. Native damage rules still apply. The cooldown is 90 seconds at normal speed. Cinematic Combat Effects adds a kinetic hit and temporary mark. Without it, the shot uses stock impact effects.

The save ID is 40. The four new icon layers ship in the matching 0.4.98 package. The charge, discharge and strike use existing sound clips with their own tuning.

## Changes in 0.4.97.2

All four sentries use lower, rounder mounts without the upright brackets. The A/MG-43 now turns around its painted hub. The thin barrel reaches 1.12 cells from the hub and aims down to 0.82 cells for a target in the next cardinal cell. The shot, flash and heat meet at the same tip.

## Changes in 0.4.97.1

The A/MG-43 has a slim barrel and a larger receiver sized to the Hellpod rails. The muzzle reach follows measurements of the deployed sentry. The tracer, flash and heat follow the exposed tube. Each shot selects one of four original reports. A separate decay plays once after the last shot, including a burst interrupted by loss of aim. The carriage, ammunition, burst timing and price are unchanged. Use the matching 0.4.97.1 media archive with this source.

## Changes in 0.4.97

**A/MG-43 Machine Gun Sentry** is the first option under Defensive. Its eight-round bursts conserve ammunition between contacts. The sealed 600-round gun retracts after two minutes of service or when empty. The default inclusion price is 300 silver on top of the ship fee. Its 75-second cooldown starts at throw and allows overlapping deployments.

Enter ↓ ↑ → → ↑ to call the sentry. Leave the line of fire clear. Smoke interrupts aim and allies can still get caught in a burst. The sentry works independently of the hand-held MG-43 and its resupply. It uses the existing Hellpod carriage with a new single-barrel head, four UI textures and two original gun reports. Get these assets from the matching test archive. Code and XML here build for vanilla and Combat Extended.

## Changes in 0.4.96.1

Super Destroyer now prepares hull lettering during loading, avoiding a pause when the first ship arrives. On Windows, the mod registers the installed Arial file directly with RimWorld 1.7 to avoid scanning every installed font. When that file is unavailable, RimWorld looks for Arial, Liberation Sans or DejaVu Sans during loading. No font files are bundled. Existing ship names and saves carry over.

## Changes in 0.4.96

Open **Options → Mod settings → Super Destroyer** to set the price of new loadouts from free to 10× in steps of 0.05×. The default is 1×. Each stratagem and the ship or fleet fee round up separately to whole silver. Absolute Democracy costs 28,000 silver at 1× and 280,000 at 10×. A free contract still requires a pawn at a powered War Table and follows the usual loadout, delivery and cooldown rules. Changing the price leaves existing contracts and item market values alone.

The War Table closes about one real second after everyone at the table is ready, including while the game is paused. Open slots do not count. An incoming operator or an open Join menu keeps the table open.

### Optional cinematic impacts

Without **Cinematic Combat Effects**, strikes use standard RimWorld or Combat Extended impacts. Ships, aircraft, pods, projectiles, targeting beams, laser paths, audio and damage still work. The enhanced blast effects, landing prints and persistent scorch trails require a version of Cinematic Combat Effects that provides FieldEffects.GroundMarksV1 (1.0.0 RC 2 or compatible). Load it after Super Destroyer. Keep only one copy of each mod active.

For mushroom clouds, use Cinematic Combat Effects 1.0.0 RC 3 or later with the MushroomCloudsV1 interface. It draws the Eagle 500 kg explosion and the compatible Patriot Hellbomb as separate effects. A Hellbomb never requests the Eagle cloud. Without this interface the 500 kg bomb keeps its ordinary explosion.

In **Mod settings → Cinematic Combat Effects**, set crater and burn lifetimes independently. The default is five dry days each. Marks hold full strength for the first fifth of their lifetime, then fade. Rain speeds up outdoor weathering. The same settings cover compatible Patriot Hellbomb craters. The short-lived strafing pits, landing dust, real fires and flammable debris have their own timers.

Home area cleaning starts off. When enabled, pawns assigned to Cleaning can remove settled cosmetic marks one tile at a time. Physical craters still need filling. To remove Cinematic Combat Effects, switch off Home cleaning, let time run until pending ground-cleaning jobs end, then save to a new slot before disabling the mod. Loading without it hides the old cosmetic overlays. A subsequent save discards them. Keep the original if you want to restore them.

## Changes in 0.4.95.1

The Absolute Democracy icon clips the corners of the rotated ship backgrounds to the frame. The formation, size and phase timings are unchanged.

## Changes in 0.4.95

Pelican commands and boarding menus use distinct blue and ivory icons. The call icon tracks descent to touchdown and shows when the ramp is opening. The four gold ships on Absolute Democracy stay inside their frame at different UI scales. Loadout portraits use the same scaling correction.

## Changes in 0.4.94

Absolute Democracy leaves RimWorld music on its normal schedule. The fleet remix has been removed. The War Table theme, picker sounds, combat effects and strike timings are unchanged.

## What you can build

This repository contains the C# source, RimWorld XML and a build script for both combat backends. **A checkout alone cannot be played.** This repository excludes the textures, sound effects and music required at runtime. Do not install this checkout in your active Mods folder.

The core and Pelican assemblies ship together. Harmony is required. Combat Extended is optional, and the game selects the matching backend using [LoadFolders.xml](Mod/LoadFolders.xml). Keep the same backend when continuing a save. Disable any older standalone Pelican add-on.

## Build on Windows

Use Python 3.11 or later, a .NET SDK with C# 10 support, and a local RimWorld 1.7 installation. The original build used RimWorld 1.7.5041 rev1065 and SDK 6.0.202. The script uses the installed game and mod assemblies as compiler references. It does not download or modify them.

Set the paths in PowerShell to match your installation. If your game and Workshop folders use different Steam libraries, adjust them separately.

```powershell
$steamApps = 'C:\Program Files (x86)\Steam\steamapps'
$env:RIMWORLD17 = Join-Path $steamApps 'common\RimWorld'
$env:HARMONY17 = Join-Path $steamApps 'workshop\content\294100\2009463077\1.7\Assemblies\0Harmony.dll'
python .\build.py --backend Vanilla
```

For Combat Extended, set `CE17` to the mod root that contains the `Assemblies` directory.

```powershell
$env:CE17 = Join-Path $steamApps 'workshop\content\294100\2890901044'
python .\build.py --backend CE
```

Run `python .\build.py` with all three paths set to compile both backends. Each build produces `SuperDestroyer.dll`, `PelicanConcept.dll` and their debug symbols in `Build/Vanilla/` or `Build/CE/`. Only use assemblies with the matching version of the game data and media.

## Finding the code

| Area | Source |
| --- | --- |
| Contract handling and loadouts | [Contracts](Source/Core/Shared/Contracts.cs) · [War Table UI](Source/Core/Shared/ContractLoadoutWindow.cs) |
| Absolute Democracy | [Assault](Source/Core/Shared/FleetAssault.cs) · [Timing](Source/Core/Shared/FleetSchedule.cs) · [Laser paths](Source/Core/Shared/FleetGlobe.cs) |
| Combat backends | [Vanilla](Source/Core/Vanilla/) · [Combat Extended](Source/Core/CE/) |
| Deployment and transport | [Pelican](Source/Pelican/Shared/) |
| Stratagem costs and definitions | [Shared XML](Mod/Common/Defs/StratagemDefs/) |

## Reuse and credit

[Super Destroyer](https://github.com/Masterofworlds22/Super-Destroyer) by **Masterofworlds22** uses [CC BY-NC-ND 4.0 with additional permissions](LICENSE) for the original material covered by the license. You can share it unchanged for noncommercial purposes with credit and the required notices.

You can publish free translations, compatibility patches and original add-ons that require this mod. Freely accessible monetized gameplay videos, livestreams and voluntary tips are welcome. Paid copies, paywalls and paid early access are outside these permissions.

The license applies to the project's own material. See [third-party notices](THIRD_PARTY_NOTICES.md) for exclusions, data sources and dependency information.

## Unofficial mod

> Portions of the materials used to create this content/mod are trademarks and/or copyrighted works of Ludeon Studios Inc. All rights reserved by Ludeon. This content/mod is not official and is not endorsed by Ludeon.
