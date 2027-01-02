"""Compile Super Destroyer and Pelican against locally installed RimWorld 1.7 assemblies."""

import argparse
from collections import Counter
import os
from pathlib import Path
import re
import shutil
import subprocess
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parent
SOURCE = ROOT / "Source"
BUILD = ROOT / "Build"


# On disk the enum name, numeric job field and matching XML definition all
# matter. Append new allocations here. The dash is a permanent companion slot.
SAVED_KINDS = """
Activate Precision Gatling Laser Strafe SentryGatling SentryAutocannon SentryRocket SupportMG43
Resupply Pelican Barrage380 SupportGR8 SupportEAT17 SupportAC8 SupportAPW1 SupportLAS98
SupportGL21 SupportMG206 SupportFLAM40 SupportARC3 ResupplyMG43 ResupplyGR8 ResupplyAC8
ResupplyAPW1 ResupplyLAS98 ResupplyGL21 ResupplyMG206 ResupplyFLAM40 Airstrike Bomb500
Barrage120 BarrageWalking SupportLAS99 SupportM105 ResupplyM105 SupportCQC1 SupportMLS4X
AbsoluteDemocracy SentryMachineGun Railcannon OrbitalSmoke EagleSmoke RocketPods Airburst -
ClusterBomb ShieldRelay OrbitalEMS OrbitalGas EagleGas EagleNapalm OrbitalNapalm SentryMortar
SentryMortarEMS SentryMortarGas SentryFlame SentryLaser SentryTesla MineAP MineAT MineFire
MineGas
""".split()


def check_stratagem_ids(root=ROOT):
    source = (root / "Source/Core/Shared/Contracts.cs").read_text(encoding="utf-8-sig")
    body = re.search(r"public enum StratagemKind\s*\{([^}]+)\}", source)
    if not body:
        raise SystemExit("Cannot verify saved StratagemKind allocations.")
    actual, slot = {}, -1
    for token in re.sub(r"//[^\n]*", "", body[1]).strip().rstrip(",").split(","):
        name, _, value = token.partition("=")
        slot = int(value) if value else slot + 1
        if slot < 0 or slot >= 1000 or slot == 45 or slot in actual:
            raise SystemExit(f"Reserved or duplicate Super Destroyer ID {slot} for {name.strip()}")
        actual[slot] = name.strip()
    if actual != {i: name for i, name in enumerate(SAVED_KINDS) if name != "-"}:
        raise SystemExit("Saved IDs changed. Preserve existing names and numbers and append new IDs to SAVED_KINDS.")
    xml = [(node.findtext("kind"), node.findtext("defName"))
           for path in (root / "Mod").glob("*/Defs/**/*.xml")
           for node in ET.parse(path).getroot().iter("SuperDestroyer.StratagemDef")]
    expected = {(name, "SD_" + name) for name in actual.values()}
    if len(xml) != len(expected) or set(xml) != expected:
        repeated = [entry for entry, count in Counter(xml).items() if count > 1]
        raise SystemExit(f"Expected one shipped StratagemDef per saved ID. Duplicates {repeated}, "
                         f"missing {expected - set(xml)}, unexpected {set(xml) - expected}.")


def required_path(name, suffix=""):
    setting = os.environ.get(name)
    if not setting:
        raise SystemExit(f"Set {name} as described in README.md.")
    path = Path(setting).expanduser().resolve() / suffix
    if not path.is_file():
        raise SystemExit(f"Missing file for {name}: {path}")
    return path


def compiler():
    if not shutil.which("dotnet"):
        raise SystemExit("Install a .NET SDK with C# 10 support and put dotnet on PATH.")
    installed = subprocess.check_output(["dotnet", "--list-sdks"], text=True).splitlines()
    candidates = []
    for line in installed:
        version, sep, directory = line.partition(" [")
        major = version.split(".")[0]
        if sep and major.isdigit() and int(major) >= 6:
            path = Path(directory.rstrip("]")) / version / "Roslyn" / "bincore" / "csc.dll"
            if path.is_file():
                candidates.append((int(major), path))
    if not candidates:
        raise SystemExit("No usable .NET SDK found. A runtime alone cannot compile the mod.")
    # Prefer the compiler family used by the 0.4.93 playtest when available.
    return next((path for major, path in reversed(candidates) if major == 6), candidates[-1][1])


def game_references():
    version = required_path("RIMWORLD17", "Version.txt")
    if not version.read_text(encoding="utf-8-sig").strip().startswith("1.7."):
        raise SystemExit("RIMWORLD17 must point to a RimWorld 1.7 installation.")
    game = version.parent
    required_path("RIMWORLD17", "Assembly-CSharp.dll")
    names = {"mscorlib", "netstandard", "Assembly-CSharp", "UnityStubs",
             "Waylith", "Waylith.UnityCompat", "Microsoft.CSharp"}
    return sorted(
        p for p in game.glob("*.dll")
        if not p.name.endswith(".Native.dll")
        and (p.name.startswith(("System.", "Brutal.Core.")) or p.stem in names)
    )


def compile_dll(csc, backend, component, assembly, libraries):
    sources = sorted(
        file for subfolder in ("Shared", backend)
        for file in (SOURCE / component / subfolder).glob("*.cs")
    )
    if not sources:
        raise SystemExit(f"No sources found for {component} ({backend}).")
    target = BUILD / backend / assembly
    target.parent.mkdir(parents=True, exist_ok=True)
    args = [
        "-nostdlib+", "-nologo", "-target:library", "-langversion:10", "-parallel-",
        "-optimize+", "-deterministic+", "-debug:portable",
        f"-define:RIMWORLD_1_7;SD_{backend.upper()}",
        f'-pathmap:"{ROOT}=/SuperDestroyer"', f'-out:"{target}"',
        *(f'-r:"{ref}"' for ref in libraries), *(f'"{file}"' for file in sources),
    ]
    response = BUILD / f"{backend}-{target.stem}.rsp"
    response.write_text("\n".join(args), encoding="utf-8")
    print(f"Building {backend}/{assembly} from {len(sources)} files", flush=True)
    result = subprocess.run(["dotnet", str(csc), "-noconfig", "@" + str(response)], cwd=ROOT)
    if result.returncode:
        raise SystemExit(result.returncode)
    return target


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--backend", choices=["Vanilla", "CE", "both"], default="both")
    args = parser.parse_args()
    check_stratagem_ids()
    backends = ["Vanilla", "CE"] if args.backend == "both" else [args.backend]
    common = [*game_references(), required_path("HARMONY17")]
    ce = [required_path("CE17", "Assemblies/CombatExtended.dll")] if "CE" in backends else []
    csc = compiler()
    for backend in backends:
        extra = ce if backend == "CE" else []
        # Preserve the reference order used for the deterministic playtest assemblies.
        core = compile_dll(csc, backend, "Core", "SuperDestroyer.dll", [*common, *extra])
        pelican = compile_dll(csc, backend, "Pelican", "PelicanConcept.dll", [*common, core, *extra])
        print(f"Wrote {core.name} and {pelican.name} to {core.parent.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
