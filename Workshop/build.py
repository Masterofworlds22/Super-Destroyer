"""Compile the Workshop variant in a scratch tree, leaving the developer build intact."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
PLAN = json.loads((HERE / "manifest.json").read_bytes())


def verify(path, expected):
    if hashlib.sha256(path.read_bytes()).hexdigest() != expected:
        raise SystemExit(f"Unexpected SHA-256 for {path}")


def prepare(tree):
    for directory in ("Mod", "Source"):
        shutil.copytree(ROOT / directory, tree / directory,
                        ignore=shutil.ignore_patterns("Assemblies", "Textures", "Sounds", "Music"))
    shutil.copyfile(ROOT / "build.py", tree / "build.py")
    if (ROOT / "Build/manifest.json").is_file():
        (tree / "Build").mkdir()
        shutil.copyfile(ROOT / "Build/manifest.json", tree / "Build/manifest.json")
    for relative, patch in PLAN["sources"].items():
        path = tree / relative
        verify(path, patch["original"])
        source = path.read_bytes()
        for old, new, expected in patch["replace"]:
            if source.count(old.encode()) != expected:
                raise SystemExit(f"Review the Workshop integration in {relative}")
            source = source.replace(old.encode(), new.encode())
        path.write_bytes(source)
        verify(path, patch["patched"])
    shutil.copyfile(HERE / "About.xml", tree / "Mod/About/About.xml")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="New folder for the compiled Workshop overlay")
    args = parser.parse_args()
    if args.output.exists():
        parser.error("Choose a new empty destination")
    with tempfile.TemporaryDirectory(prefix="rw-workshop-") as temp:
        tree = Path(temp)
        prepare(tree)
        subprocess.run([sys.executable, "-B", "build.py"], cwd=tree, check=True)
        for relative, source in PLAN["outputs"].items():
            verify(tree / source, PLAN["files"][relative])
        notices = ("LICENSE", "THIRD_PARTY_NOTICES.md")
        for name in notices:
            verify(ROOT / name, PLAN["notices"][name])
        for relative, source in PLAN["outputs"].items():
            target = args.output / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(tree / source, target)
        for name in notices:
            shutil.copyfile(ROOT / name, args.output / name)


if __name__ == "__main__":
    main()
