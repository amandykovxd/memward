#!/usr/bin/env python3
"""Create or verify Unity .meta files for the UPM package.

Packages installed from a git URL are immutable: Unity cannot write .meta files into them and
ignores any asset that lacks one. Every file and folder in the package therefore needs a
committed .meta with a stable, unique GUID. Unity skips folders ending in '~' and hidden
entries, so those are excluded.

    python3 tools/unity_meta.py check     # CI: fail on missing, orphaned or duplicate metas
    python3 tools/unity_meta.py generate  # create missing metas with random GUIDs
"""
import pathlib
import re
import sys
import uuid

PACKAGE = pathlib.Path(__file__).resolve().parent.parent / "Packages" / "com.amandykovxd.memward"

IMPORTERS = {
    ".cs": "MonoImporter:\n  externalObjects: {}\n  serializedVersion: 2\n  defaultReferences: []\n"
           "  executionOrder: 0\n  icon: {instanceID: 0}\n",
    ".asmdef": "AssemblyDefinitionImporter:\n  externalObjects: {}\n",
    ".md": "TextScriptImporter:\n  externalObjects: {}\n",
}
TRAILER = "  userData: \n  assetBundleName: \n  assetBundleVariant: \n"


def skipped(path: pathlib.Path) -> bool:
    rel = path.relative_to(PACKAGE)
    return any(part.startswith(".") or part.endswith("~") for part in rel.parts)


def assets():
    for path in sorted(PACKAGE.rglob("*")):
        if path.suffix == ".meta" or skipped(path):
            continue
        yield path


def meta_text(path: pathlib.Path) -> str:
    guid = uuid.uuid4().hex
    if path.is_dir():
        body = "folderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n"
    elif path.name == "package.json":
        body = "PackageManifestImporter:\n  externalObjects: {}\n"
    else:
        body = IMPORTERS.get(path.suffix, "DefaultImporter:\n  externalObjects: {}\n")
    return f"fileFormatVersion: 2\nguid: {guid}\n{body}{TRAILER}"


def main(mode: str) -> int:
    problems = []
    guids = {}
    expected = set()
    for asset in assets():
        meta = asset.with_name(asset.name + ".meta")
        expected.add(meta)
        if not meta.exists():
            if mode == "generate":
                meta.write_bytes(meta_text(asset).encode("utf-8"))
                print(f"created {meta.relative_to(PACKAGE)}")
            else:
                problems.append(f"missing {meta.relative_to(PACKAGE)}")
                continue
        match = re.search(r"^guid: ([0-9a-f]{32})$", meta.read_text(), re.MULTILINE)
        if not match:
            problems.append(f"no valid guid in {meta.relative_to(PACKAGE)}")
            continue
        other = guids.setdefault(match.group(1), meta)
        if other != meta:
            problems.append(f"duplicate guid in {meta.relative_to(PACKAGE)} and {other.relative_to(PACKAGE)}")

    for meta in PACKAGE.rglob("*.meta"):
        if not skipped(meta) and meta not in expected:
            problems.append(f"orphaned {meta.relative_to(PACKAGE)}")

    for problem in problems:
        print(problem, file=sys.stderr)
    if not problems:
        print(f"ok: {len(expected)} assets have unique .meta files")
    return 1 if problems else 0


if __name__ == "__main__":
    if len(sys.argv) != 2 or sys.argv[1] not in ("check", "generate"):
        print(__doc__, file=sys.stderr)
        sys.exit(2)
    sys.exit(main(sys.argv[1]))
