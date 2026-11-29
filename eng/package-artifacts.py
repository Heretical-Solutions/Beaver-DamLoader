#!/usr/bin/env python3
"""Bundle published folders into archives, generate notices, checksums and a manifest.

Usage:
  eng/package-artifacts.py --publish-root DIR --package-root DIR [--rids rid ...]

Steps, all against real files:

  1. Generate THIRD-PARTY-NOTICES.txt inside each published folder from the actual restored
     runtime dependency closure, distinguishing runtime from test-only packages.
  2. Archive each RID: a .zip for Windows and a .tar.gz for Unix RIDs. Unix archives preserve
     the executable bit; Windows archives carry no POSIX mode.
  3. Inspect every archive for the host executable, the application assembly, the Avalonia and
     Pipboy dependencies, the native assets for that RID, and the notices file.
  4. Write SHA256SUMS covering every archive.
  5. Write manifest.json with the source commit, the product version, every dependency version
     in the shipped closure, and per archive: RID, filename, byte length and SHA-256.
"""
import argparse
import hashlib
import json
import os
import stat
import subprocess
import sys
import tarfile
import zipfile
import xml.etree.ElementTree as ElementTree
from pathlib import Path
from typing import Dict, List, Optional

ROOT = Path(__file__).resolve().parents[1]

ALL_RIDS = ["win-x64", "linux-x64", "osx-x64", "osx-arm64"]

PRODUCT_PROJECT = ROOT / "src/HereticalSolutions.BeaverDamLoader/HereticalSolutions.BeaverDamLoader.csproj"

TEST_PROJECT = ROOT / "tests/HereticalSolutions.BeaverDamLoader.Tests/HereticalSolutions.BeaverDamLoader.Tests.csproj"

PRODUCT_VERSION = "0.1.0-alpha.1"

NOTICES_NAME = "THIRD-PARTY-NOTICES.txt"

# What every archive must contain, matched by substring on the archive member name. Every entry
# was taken from an actual publication of this product: native assets are flattened to the folder
# root, Windows carries ANGLE as av_libglesv2.dll, and macOS adds libAvaloniaNative.dylib.
ARCHIVE_REQUIREMENTS = {
    "win-x64": [
        "HereticalSolutions.BeaverDamLoader.Desktop.exe",
        "HereticalSolutions.BeaverDamLoader.dll",
        "Avalonia.dll",
        "Avalonia.Win32.dll",
        "Pipboy.Avalonia.dll",
        "HereticalSolutions.Networking.FileTransfer.dll",
        "libSkiaSharp.dll",
        "av_libglesv2.dll",
        NOTICES_NAME,
    ],
    "linux-x64": [
        "HereticalSolutions.BeaverDamLoader.Desktop",
        "HereticalSolutions.BeaverDamLoader.dll",
        "Avalonia.dll",
        "Avalonia.X11.dll",
        "Pipboy.Avalonia.dll",
        "HereticalSolutions.Networking.FileTransfer.dll",
        "libSkiaSharp.so",
        NOTICES_NAME,
    ],
    "osx-x64": [
        "HereticalSolutions.BeaverDamLoader.Desktop",
        "HereticalSolutions.BeaverDamLoader.dll",
        "Avalonia.dll",
        "Avalonia.Native.dll",
        "Pipboy.Avalonia.dll",
        "HereticalSolutions.Networking.FileTransfer.dll",
        "libSkiaSharp.dylib",
        "libAvaloniaNative.dylib",
        NOTICES_NAME,
    ],
    "osx-arm64": [
        "HereticalSolutions.BeaverDamLoader.Desktop",
        "HereticalSolutions.BeaverDamLoader.dll",
        "Avalonia.dll",
        "Avalonia.Native.dll",
        "Pipboy.Avalonia.dll",
        "HereticalSolutions.Networking.FileTransfer.dll",
        "libSkiaSharp.dylib",
        "libAvaloniaNative.dylib",
        NOTICES_NAME,
    ],
}

# A shipped archive must never carry another platform's binaries.
ARCHIVE_FOREIGN = {
    # Only native assets are RID-specific; the managed windowing backends ship together by design.
    "win-x64": ["libSkiaSharp.so", "libSkiaSharp.dylib", "libAvaloniaNative.dylib", "libAvaloniaNative.so"],
    "linux-x64": ["libSkiaSharp.dll", "libSkiaSharp.dylib", "libAvaloniaNative.dylib", "av_libglesv2.dll"],
    "osx-x64": ["libSkiaSharp.so", "libSkiaSharp.dll", "libAvaloniaNative.so", "av_libglesv2.dll"],
    "osx-arm64": ["libSkiaSharp.so", "libSkiaSharp.dll", "libAvaloniaNative.so", "av_libglesv2.dll"],
}


def source_commit() -> tuple:
    """Resolve the source commit, or explain why it could not be resolved.

    Provenance must never degrade silently: a CI run fails outright, while a local run records
    the reason in the manifest so an unattributed archive is always visibly unattributed.
    """
    override = os.environ.get("CI_COMMIT_SHA")

    if override and override.strip():
        return override.strip(), None

    try:
        result = subprocess.run(
            ["git", "-C", str(ROOT), "rev-parse", "HEAD"],
            check=True,
            capture_output=True,
            text=True,
            env={
                **os.environ,
                "GIT_CONFIG_COUNT": "1",
                "GIT_CONFIG_KEY_0": "safe.directory",
                "GIT_CONFIG_VALUE_0": str(ROOT),
            },
        )

        commit = result.stdout.strip()

        if commit:
            return commit, None

        reason = "git rev-parse HEAD returned no output"
    except (subprocess.CalledProcessError, OSError) as ex:
        reason = f"git could not resolve HEAD: {type(ex).__name__}"

    if os.environ.get("CI"):
        raise SystemExit(
            "error: " + reason + ". A CI publication must record the source commit; set "
            "CI_COMMIT_SHA or run inside the repository checkout."
        )

    return None, reason


def packages_of(project: Path) -> Dict[str, str]:
    """Every restored package id/version for a project, across all its targets.

    Libraries of type "project" are excluded: the product's own application assembly is a
    project reference, not a dependency, and must never appear in a licence record.
    """
    assets = project.parent / "obj" / "project.assets.json"

    if not assets.is_file():
        raise FileNotFoundError(f"{assets} is missing; restore the project first")

    document = json.loads(assets.read_text(encoding="utf-8"))

    libraries = document.get("libraries", {})

    result: Dict[str, str] = {}

    for target in document.get("targets", {}).values():
        for key in target:
            if "/" not in key:
                continue

            entry = libraries.get(key)

            if entry is not None and entry.get("type") != "package":
                continue

            package_id, _, version = key.partition("/")

            result[package_id] = version

    for key, value in libraries.items():
        if "/" not in key or value.get("type") != "package":
            continue

        package_id, _, version = key.partition("/")

        result.setdefault(package_id, version)

    return result


def _local_name(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


def nuspec_license(package_id: str, version: str) -> Optional[Dict[str, str]]:
    """Read licence metadata from a restored nuspec, whatever nuspec namespace it declares."""
    cache = os.environ.get("NUGET_PACKAGES") or str(Path.home() / ".nuget" / "packages")

    directory = Path(cache) / package_id.lower() / version

    if not directory.is_dir():
        return None

    candidates = sorted(directory.glob("*.nuspec"))

    if not candidates:
        return None

    try:
        root = ElementTree.parse(candidates[0]).getroot()
    except ElementTree.ParseError:
        return None

    metadata = None

    for node in root:
        if _local_name(node.tag) == "metadata":
            metadata = node

            break

    if metadata is None:
        return None

    def child(name: str) -> str:
        for node in metadata:
            if _local_name(node.tag) == name:
                return (node.text or "").strip()

        return ""

    expression = ""

    license_file = ""

    for node in metadata:
        if _local_name(node.tag) != "license":
            continue

        expression = (node.text or "").strip()

        if not expression:
            # Some manifests carry the SPDX id only in an attribute.
            expression = node.get("type") or node.get("expression") or ""

        if node.get("type") == "file":
            license_file = expression

            expression = ""

        break

    info: Dict[str, str] = {
        "authors": child("authors"),
        "projectUrl": child("projectUrl"),
        "copyright": child("copyright"),
        "requireLicenseAcceptance": child("requireLicenseAcceptance"),
    }

    if license_file:
        info["licenseFile"] = license_file

        # A file licence ships the actual text inside the package; record it so the notice is
        # self-contained rather than only pointing at a URL.
        licence_path = directory / license_file

        if licence_path.is_file():
            text = licence_path.read_text(encoding="utf-8", errors="replace").strip()

            info["licenseTextHead"] = text[:600]

    if expression:
        info["license"] = expression
    else:
        url = child("licenseUrl")

        if url:
            info["licenseUrl"] = url

    return {key: value for key, value in info.items() if value}


def write_notices(folder: Path, runtime: Dict[str, str], test_only: Dict[str, str], rid: str) -> Path:
    lines: List[str] = [
        "Beaver DamLoader third-party notices",
        "=" * 78,
        "",
        f"Runtime identifier: {rid}",
        f"Product version:    {PRODUCT_VERSION}",
        "",
        "This file records the licence metadata of every third-party package that reaches the",
        "shipped application, plus the test-only packages that are used to verify it but are not",
        "shipped. It is generated from the actual restored dependency closure, so the versions",
        "below are the ones that were resolved and published, not a hand-maintained list.",
        "",
        "",
        "SHIPPED FIRST-PARTY DEPENDENCIES",
        "-" * 78,
        "",
        "Built from the same solution's Framework product and consumed here strictly as NuGet",
        "packages, never as linked source or project references.",
        "",
    ]

    def emit(package_id: str) -> None:
        meta = nuspec_license(package_id, runtime[package_id]) or {}

        lines.append(f"{package_id} {runtime[package_id]}")

        if meta.get("authors"):
            lines.append(f"  author(s): {meta['authors']}")

        if meta.get("license"):
            lines.append(f"  licence: {meta['license']}")
        elif meta.get("licenseFile"):
            lines.append(f"  licence: file {meta['licenseFile']} (bundled in the package)")
        elif meta.get("licenseUrl"):
            lines.append(f"  licence: see {meta['licenseUrl']}")
        else:
            lines.append("  licence: none recorded in the package manifest")

        if meta.get("copyright"):
            lines.append(f"  copyright: {meta['copyright']}")

        if meta.get("projectUrl"):
            lines.append(f"  project: {meta['projectUrl']}")

        if meta.get("requireLicenseAcceptance", "").lower() == "true":
            lines.append("  note:    the package requires licence acceptance")

        if meta.get("licenseTextHead"):
            lines.append("  bundled licence text (first lines):")

            for line in meta["licenseTextHead"].splitlines()[:12]:
                lines.append("    " + line.rstrip())

        lines.append("")

    shipped = sorted(runtime)

    for package_id in shipped:
        if package_id.startswith("HereticalSolutions."):
            emit(package_id)

    lines += [
        "",
        "SHIPPED THIRD-PARTY DEPENDENCIES",
        "-" * 78,
        "",
    ]

    for package_id in shipped:
        if not package_id.startswith("HereticalSolutions."):
            emit(package_id)

    lines += [
        "",
        "TEST-ONLY DEPENDENCIES (NOT SHIPPED)",
        "-" * 78,
        "",
        "These packages are restored only to build and run the test suite. They are absent from",
        "every published folder and every archive.",
        "",
    ]

    for package_id in sorted(test_only):
        meta = nuspec_license(package_id, test_only[package_id]) or {}

        licence = (
            meta.get("license")
            or (f"file {meta['licenseFile']}" if meta.get("licenseFile") else None)
            or meta.get("licenseUrl")
            or "no licence recorded"
        )
        lines.append(f"{package_id} {test_only[package_id]} — {licence}")

    lines.append("")

    path = folder / NOTICES_NAME

    path.write_text("\n".join(lines), encoding="utf-8")

    return path


def archive_name(rid: str) -> str:
    extension = ".zip" if rid.startswith("win") else ".tar.gz"

    return f"BeaverDamLoader-{PRODUCT_VERSION}-{rid}{extension}"


def archive_stem(archive: Path) -> str:
    name = archive.name

    for extension in (".tar.gz", ".zip"):
        if name.endswith(extension):
            return name[: -len(extension)]

    return archive.stem


def create_archive(folder: Path, archive: Path, rid: str) -> None:
    stem = archive_stem(archive)

    if rid.startswith("win"):
        with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED) as bundle:
            for path in sorted(folder.rglob("*")):
                if path.is_dir():
                    continue

                bundle.write(path, f"{stem}/{path.relative_to(folder).as_posix()}")

        return

    # Preserve the executable bit: tarfile copies st_mode through, so the published Unix host
    # executable stays launchable after extraction.
    with tarfile.open(archive, "w:gz") as bundle:
        for path in sorted(folder.rglob("*")):
            if path.is_dir():
                continue

            bundle.add(path, arcname=f"{stem}/{path.relative_to(folder).as_posix()}")


def archive_entries(archive: Path) -> List[tuple]:
    """(name, mode, size) for every file member of an archive."""
    if archive.name.endswith(".zip"):
        with zipfile.ZipFile(archive) as bundle:
            return [
                (info.filename, info.external_attr >> 16, info.file_size)
                for info in bundle.infolist()
                if not info.is_dir()
            ]

    with tarfile.open(archive, "r:gz") as bundle:
        return [
            (member.name, member.mode, member.size)
            for member in bundle.getmembers()
            if member.isfile()
        ]


def inspect_archive(archive: Path, rid: str) -> List[str]:
    problems: List[str] = []

    entries = archive_entries(archive)

    names = [name for name, _, _ in entries]

    for requirement in ARCHIVE_REQUIREMENTS.get(rid, []):
        if not any(requirement in name for name in names):
            problems.append(f"missing {requirement}")

    for marker in ARCHIVE_FOREIGN.get(rid, []):
        if any(marker in name for name in names):
            problems.append(f"foreign-RID asset {marker} present in a {rid} archive")

    if not rid.startswith("win"):
        host = "HereticalSolutions.BeaverDamLoader.Desktop"

        for name, mode, _ in entries:
            if name.endswith("/" + host) or name == host:
                if not mode & stat.S_IXUSR:
                    problems.append(f"{name} lost its executable bit (mode {oct(mode)})")

                break
        else:
            problems.append("no host executable member found")

    return problems


def sha256_of(path: Path) -> str:
    digest = hashlib.sha256()

    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)

    return digest.hexdigest()


def main() -> int:
    parser = argparse.ArgumentParser()

    parser.add_argument("--publish-root", required=True)
    parser.add_argument("--package-root", required=True)
    parser.add_argument("--rids", nargs="*", default=ALL_RIDS)

    arguments = parser.parse_args()

    publish_root = Path(arguments.publish_root).resolve()

    package_root = Path(arguments.package_root).resolve()

    package_root.mkdir(parents=True, exist_ok=True)

    runtime_packages = packages_of(PRODUCT_PROJECT)

    test_closure = packages_of(TEST_PROJECT)

    test_only = {
        key: value for key, value in test_closure.items() if key not in runtime_packages
    }

    commit, commit_note = source_commit()

    if commit_note:
        print(
            "warning: " + commit_note + " — the manifest will record no source commit.",
            file=sys.stderr,
        )

    archives: List[Dict[str, object]] = []

    problems: List[str] = []

    for rid in arguments.rids:
        folder = publish_root / rid

        if not folder.is_dir():
            problems.append(f"{rid}: no published folder at {folder}")

            continue

        notices = write_notices(folder, runtime_packages, test_only, rid)

        archive = package_root / archive_name(rid)

        if archive.exists():
            archive.unlink()

        create_archive(folder, archive, rid)

        failures = inspect_archive(archive, rid)

        if failures:
            problems.append(f"{rid}: {archive.name} — " + "; ".join(failures))

            continue

        archives.append({
            "rid": rid,
            "filename": archive.name,
            "byteLength": archive.stat().st_size,
            "sha256": sha256_of(archive),
            "fileCount": len(archive_entries(archive)),
            "notices": NOTICES_NAME,
            "format": "zip" if rid.startswith("win") else "tar.gz",
        })

        print(f"{rid}: bundled {archive.name} ({archive.stat().st_size:,} bytes)")

    if problems:
        print("Packaging failed:", file=sys.stderr)

        for problem in problems:
            print("  - " + problem, file=sys.stderr)

        return 1

    checksums = package_root / "SHA256SUMS"

    checksums.write_text(
        "".join(f"{item['sha256']}  {item['filename']}\n" for item in archives),
        encoding="utf-8",
    )

    manifest = {
        "schemaVersion": 1,
        "product": "Beaver DamLoader",
        "assemblyRootNamespace": "HereticalSolutions.BeaverDamLoader",
        "productVersion": PRODUCT_VERSION,
        "sourceCommit": commit,
        "sourceCommitNote": commit_note,
        "targetFramework": "net10.0",
        "sdk": "10.0.301",
        "publicationShape": "self-contained folder, no single-file, no trimming, no NativeAOT",
        "runtimeDependencies": {key: runtime_packages[key] for key in sorted(runtime_packages)},
        "firstPartyShipped": [
            key for key in sorted(runtime_packages) if key.startswith("HereticalSolutions.")
        ],
        "thirdPartyShipped": [
            key for key in sorted(runtime_packages) if not key.startswith("HereticalSolutions.")
        ],
        "testOnlyDependencies": {key: test_only[key] for key in sorted(test_only)},
        "archives": archives,
        "notes": [
            "Cross-publication from Linux produces the correct payload but is not evidence that",
            "a Windows or macOS executable launches; those remain separate manual checks.",
            "Artifacts stay in the pipeline workspace. No durable artifact hosting, download",
            "link, installer, signing or deployment is part of this release.",
        ],
    }

    (package_root / "manifest.json").write_text(
        json.dumps(manifest, indent=2) + "\n",
        encoding="utf-8",
    )

    print(f"bundled {len(archives)} archive(s); checksums in {checksums.name}; manifest.json written")

    return 0


if __name__ == "__main__":
    sys.exit(main())
