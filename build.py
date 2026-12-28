"""Compile Super Destroyer and Pelican against locally installed RimWorld 1.7 assemblies."""

import argparse
import os
from pathlib import Path
import shutil
import subprocess

ROOT = Path(__file__).resolve().parent
SOURCE = ROOT / "Source"
BUILD = ROOT / "Build"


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
