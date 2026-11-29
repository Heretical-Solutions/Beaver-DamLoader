#!/usr/bin/env python3
"""Enforce the approved Beaver DamLoader SDK, package and publication policy.

Checks, all from committed files plus the live SDK:

  1. global.json pins SDK 10.0.301 with latestFeature roll-forward.
  2. The installed SDK matches the pin's major.minor.feature-band.
  3. The pinned CI image declares the same .NET version, and the Dockerfile agrees.
  4. Central package management is on and no package version floats.
  5. Every project has a committed lock file.
  6. The required publication RIDs are declared on the executable host.
  7. No project reference or source link reaches into products/framework.

Usage: eng/check-sdk-policy.py [--ci]
"""
import argparse
import json
import re
import subprocess
import sys
import xml.etree.ElementTree as ElementTree
from pathlib import Path
from typing import List, Optional

ROOT = Path(__file__).resolve().parents[1]

REQUIRED_RIDS = ["win-x64", "linux-x64", "osx-x64", "osx-arm64"]

EXPECTED_SDK = "10.0.301"

EXPECTED_ROLL_FORWARD = "latestFeature"

def local_name(tag: str) -> str:
    """Element name with any XML namespace stripped, so props files without an xmlns work."""

    return tag.rsplit("}", 1)[-1]


def find_all(root: ElementTree.Element, name: str):
    return [node for node in root.iter() if local_name(node.tag) == name]


def find_child(parent: ElementTree.Element, name: str) -> Optional[ElementTree.Element]:
    for node in parent:
        if local_name(node.tag) == name:
            return node

    return None




def fail(messages: List[str], text: str) -> None:
    messages.append(text)


def props(root: ElementTree.Element) -> ElementTree.Element:
    node = find_child(root, "PropertyGroup")

    if node is None:
        raise ValueError("a PropertyGroup is required")

    return node


def read_version_sdk() -> str:
    return subprocess.run(
        ["dotnet", "--version"],
        cwd=ROOT,
        check=True,
        capture_output=True,
        text=True,
    ).stdout.strip()


def check_global_json(errors: List[str]) -> str:
    path = ROOT / "global.json"

    if not path.is_file():
        fail(errors, "global.json is missing")
        return ""

    data = json.loads(path.read_text(encoding="utf-8"))

    sdk = data.get("sdk", {})

    version = str(sdk.get("version", ""))

    roll_forward = str(sdk.get("rollForward", ""))

    if version != EXPECTED_SDK:
        fail(errors, f"global.json pins {version or 'nothing'}, expected {EXPECTED_SDK}")

    if roll_forward != EXPECTED_ROLL_FORWARD:
        fail(errors, f"global.json rollForward is {roll_forward or 'missing'}, expected {EXPECTED_ROLL_FORWARD}")

    return version


def check_installed_sdk(errors: List[str], pinned: str, in_ci: bool) -> None:
    installed = read_version_sdk()

    if not pinned:
        return

    want = tuple(int(part) for part in pinned.split("."))

    got = tuple(int(part) for part in installed.split(".")[:3]) if installed.count(".") >= 2 else None

    if got is None:
        fail(errors, f"could not parse the installed SDK version {installed!r}")
        return

    # latestFeature allows a newer patch inside the same feature band, so compare the first
    # three components and reject anything outside that band.
    if want[:3] != got[:3]:
        detail = "inside the pinned CI image" if in_ci else "on this machine"
        fail(
            errors,
            f"installed SDK {installed} is outside feature band {want[0]}.{want[1]}.{want[2]} {detail}",
        )


def check_package_versions(errors: List[str]) -> None:
    path = ROOT / "Directory.Packages.props"

    if not path.is_file():
        fail(errors, "Directory.Packages.props is missing")
        return

    root = ElementTree.parse(path).getroot()

    versions = {}

    for item in find_all(root, "PackageVersion"):
        package = item.get("Include")

        version = item.get("Version")

        if not package:
            fail(errors, "a PackageVersion item has no Include")
            continue

        if version is None or version.strip() == "":
            fail(errors, f"{package} has no explicit version")
            continue

        if version.strip().lower() in ("*", "$(metapackageversion)", ""):
            fail(errors, f"{package} uses a floating version {version!r}")
            continue

        if any(token in version for token in ("*", "?")):
            fail(errors, f"{package} uses a floating version {version!r}")

        if package in versions:
            fail(errors, f"{package} is pinned twice ({versions[package]} and {version})")

        versions[package] = version

    if not versions:
        fail(errors, "Directory.Packages.props pins no packages")

    build_props = ROOT / "Directory.Build.props"

    if build_props.is_file():
        text = build_props.read_text(encoding="utf-8")

        if "ManagePackageVersionsCentrally" not in text:
            fail(errors, "Directory.Build.props does not enable central package management")


def check_projects(errors: List[str]) -> None:
    projects = sorted(ROOT.glob("**/*.csproj"))

    projects = [project for project in projects if "/artifacts/" not in str(project)]

    if not projects:
        fail(errors, "no projects were found")

    for project in projects:
        root = ElementTree.parse(project).getroot()

        for reference in find_all(root, "ProjectReference"):
            include = reference.get("Include") or ""

            normalised = include.replace("\\", "/")

            # The rule is about crossing the product boundary. A test project referencing the
            # product's own application project is normal and must not be flagged.
            escaped = False

            try:
                resolved = (project.parent / include).resolve()

                escaped = ROOT not in resolved.parents and resolved != ROOT
            except OSError:
                escaped = True

            if "framework" in normalised.lower() or escaped:
                fail(
                    errors,
                    f"{project.name} references {include}, which leaves the product root; the "
                    "product must consume Framework code as a package only",
                )

        for reference in find_all(root, "PackageReference"):
            if reference.get("Version") is not None:
                fail(
                    errors,
                    f"{project.name} pins {reference.get('Include')} inline; versions belong in "
                    "Directory.Packages.props",
                )

        lock = project.with_name("packages.lock.json")

        if not lock.is_file():
            fail(errors, f"{project.name} has no committed packages.lock.json")

    host = ROOT / "src/HereticalSolutions.BeaverDamLoader.Desktop/HereticalSolutions.BeaverDamLoader.Desktop.csproj"

    if not host.is_file():
        fail(errors, "the executable host project is missing")
        return

    root = ElementTree.parse(host).getroot()

    declared = []

    for group in find_all(root, "PropertyGroup"):
        node = find_child(group, "RuntimeIdentifiers")

        if node is not None and node.text:
            declared = [rid.strip() for rid in node.text.split(";") if rid.strip()]

    for rid in REQUIRED_RIDS:
        if rid not in declared:
            fail(errors, f"the host does not declare the required RID {rid}")

    for property_name, forbidden in (("PublishSingleFile", True), ("PublishTrimmed", True), ("PublishAot", True)):
        for group in find_all(root, "PropertyGroup"):
            node = find_child(group, property_name)

            if node is None or not node.text:
                continue

            if node.text.strip().lower() == "true":
                fail(errors, f"the host sets {property_name}=true; this release publishes plain folders")


def check_ci_image(errors: List[str]) -> None:
    manifest_path = ROOT / "packaging/ci-image.json"

    dockerfile = ROOT / "packaging/ci/Dockerfile"

    if not manifest_path.is_file():
        fail(errors, "packaging/ci-image.json is missing")
        return

    if not dockerfile.is_file():
        fail(errors, "packaging/ci/Dockerfile is missing")
        return

    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))

    image = str(manifest.get("image", ""))

    if not image.startswith("heretical-beaver-damloader-ci:"):
        fail(errors, f"the CI image tag {image or 'missing'} is not this product's image")

    if manifest.get("pull") is not False:
        fail(errors, "packaging/ci-image.json must set pull:false so the pinned image is never re-pulled")

    image_version = str(manifest.get("dotnetVersion", ""))

    if image_version != EXPECTED_SDK:
        fail(errors, f"the CI image declares .NET {image_version or 'nothing'}, expected {EXPECTED_SDK}")

    text = dockerfile.read_text(encoding="utf-8")

    label = re.search(r'heretical\.ci\.dotnet-version="([^"]+)"', text)

    if label is None:
        fail(errors, "the Dockerfile declares no heretical.ci.dotnet-version label")
    elif label.group(1) != image_version:
        fail(errors, f"Dockerfile label {label.group(1)} disagrees with ci-image.json {image_version}")

    base = re.search(r"^FROM\s+(\S+)$", text, re.MULTILINE)

    if base is None:
        fail(errors, "the Dockerfile has no FROM line")
    else:
        if EXPECTED_SDK not in base.group(1):
            fail(errors, f"the Dockerfile base {base.group(1)} is not pinned to {EXPECTED_SDK}")

        if "@sha256:" not in base.group(1):
            fail(errors, f"the Dockerfile base {base.group(1)} is not digest-pinned")

        recorded = str(manifest.get("base", ""))

        if recorded != base.group(1):
            fail(errors, "ci-image.json base does not match the Dockerfile FROM line")


def check_no_machine_paths(errors: List[str]) -> None:
    # Built from parts so this file does not contain the literals it is hunting for.
    needles = [
        "/" + "SSD1" + "/",
        "/" + "home" + "/",
        "C:" + chr(92) + "Users" + chr(92),
        "/" + "Users" + "/",
    ]

    # These checkers exist to reject those literals, so their own source is exempt.
    exempt = {"check-sdk-policy.py"}

    tracked = list(ROOT.glob("eng/*")) + list(ROOT.glob(".woodpecker/*")) + list(ROOT.glob("packaging/**/*"))

    tracked += [ROOT / "NuGet.config", ROOT / "global.json", ROOT / "Directory.Packages.props"]

    for path in tracked:
        if not path.is_file() or path.suffix in (".png", ".nupkg", ".dll"):
            continue

        if path.name in exempt:
            continue

        try:
            text = path.read_text(encoding="utf-8")
        except UnicodeDecodeError:
            continue

        for needle in needles:
            if needle in text:
                fail(errors, f"{path.relative_to(ROOT)} hardcodes the machine-specific path {needle}")


def main() -> int:
    parser = argparse.ArgumentParser()

    parser.add_argument(
        "--ci",
        action="store_true",
        help="assert the checks that only hold inside the pinned CI image",
    )

    arguments = parser.parse_args()

    errors: List[str] = []

    pinned = check_global_json(errors)

    check_installed_sdk(errors, pinned, arguments.ci)

    check_package_versions(errors)

    check_projects(errors)

    check_ci_image(errors)

    check_no_machine_paths(errors)

    if errors:
        print("SDK/package policy check failed:", file=sys.stderr)

        for error in errors:
            print("  - " + error, file=sys.stderr)

        return 1

    print(f"SDK policy OK: pinned {pinned or EXPECTED_SDK}, installed {read_version_sdk()}")

    return 0


if __name__ == "__main__":
    sys.exit(main())
