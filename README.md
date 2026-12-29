# Super Destroyer

**RimWorld 1.7** · **Source snapshot 0.4.95.1** · Vanilla and Combat Extended

[Super Destroyer](https://github.com/Masterofworlds22/Super-Destroyer) by **Masterofworlds22** brings orbital fire support and Pelican expeditions to RimWorld. At a powered Galactic War Table, up to four colonists can assemble individual loadouts and pay for their contracts. Each destroyer arrives over the map and provides a limited window of support.

- Call orbital precision strikes, barrages and lasers, or send an Eagle on a strafing run, airstrike or 500 kg bombing run.
- Drop sentries in Hellpods. With SEAF Weapons Lite, request compatible support weapons and their resupplies.
- Board a Pelican, travel to another surface tile and deploy the crew in personnel Hellpods.
- Spend the entire loadout on **Absolute Democracy** to direct a four-ship assault at one target area.

## Workshop build 0.4.95.1

The public build uses `mow.superdestroyer`, resolves `mow.seafweapons.lite` through the player-facing ID and includes the Pelican under the same ship package. The retired music track is absent from both variants.

After configuring the build environment below, run `python Workshop/build.py ../workshop-overlay` to compile both backends in a temporary copy. Apply the files from that new folder to a clean copy of the pinned player package. The default build still reproduces the original developer package.

[Workshop inputs and hashes](Workshop/manifest.json) identify the player ZIP and the changed files, including the external native icon and preview. The artwork is distributed separately.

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

The [Super Destroyer Attribution License 1.0](LICENSE) is a custom permissive license based on MIT. Keep the license with copies. When publicly distributing a substantial portion of the project, credit the original author and link back in the listing description or repository README. For example, you can use the following line.

> Includes work from [Super Destroyer](https://github.com/Masterofworlds22/Super-Destroyer) by Masterofworlds22.

The license applies to the project's own material. See [third-party notices](THIRD_PARTY_NOTICES.md) for exclusions, data sources and dependency information.

## Unofficial mod

> Portions of the materials used to create this content/mod are trademarks and/or copyrighted works of Ludeon Studios Inc. All rights reserved by Ludeon. This content/mod is not official and is not endorsed by Ludeon.
