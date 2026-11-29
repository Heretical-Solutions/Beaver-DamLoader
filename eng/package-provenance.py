#!/usr/bin/env python3
"""Verify locally packed first-party packages against committed provenance.

Why this exists: NuGet `.nupkg` bytes are not reproducible. Every pack injects a randomly named
OPC part under `package/services/metadata/core-properties/`, referenced from `_rels/.rels`, and
stamps entry timestamps. So the same Framework revision packed on two machines yields different
SHA-256 values, and the `contentHash` recorded in `packages.lock.json` cannot be honoured by a
consumer that repacks. `/p:Deterministic=true` and `/p:ContinuousIntegrationBuild=true` do not
change this, and NU1403 is an error that `NoWarn` cannot suppress.

Logical content, however, IS reproducible. Hashing the package's entry names and bytes while
ignoring the random OPC part and its relationship reference gives one digest per package
regardless of who packed it. This script compares those digests against
`packaging/first-party-provenance.json`, so a consumer can confirm the package contents are the
approved ones even though the container bytes can never match.

Usage:
    eng/package-provenance.py verify [--feed DIR]
    eng/package-provenance.py record [--feed DIR]     # rewrite the record from the feed
    eng/package-provenance.py digest <package.nupkg>

`record` is for a maintainer deliberately re-baselining after an approved Framework change; it
prints what changed and refuses to silently overwrite.
"""
import argparse
import hashlib
import json
import re
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]

DEFAULT_FEED = ROOT / "artifacts" / "local-feed"

RECORD = ROOT / "packaging" / "first-party-provenance.json"

SCHEMA_VERSION = 1

# NuGet's random per-pack OPC metadata part and the relationship that points at it.
RANDOM_PREFIX = "package/services/metadata/core-properties/"
RANDOM_PART = re.compile("^" + re.escape(RANDOM_PREFIX) + r"[0-9a-f]+\.psmdcp$")
RELS = "_rels/.rels"

PACKAGES = [
    "HereticalSolutions.Logging.Interfaces",
    "HereticalSolutions.Networking.FileTransfer.Interfaces",
    "HereticalSolutions.Networking.FileTransfer",
]


def logical_digest(package_path: Path) -> str:
    """SHA-256 over the package's logical content: sorted entry names and bytes, excluding the
    randomly named OPC core-properties part and normalising the relationship that references it.
    Entry timestamps are ignored, so the digest depends only on what is packaged."""
    digest = hashlib.sha256()

    with zipfile.ZipFile(package_path) as archive:
        for name in sorted(archive.namelist()):
            if RANDOM_PART.match(name):
                continue

            if name == RELS:
                # _rels/.rels carries the random part's URI. Relationship targets are written
                # with a leading slash, so normalise before filtering or the random name leaks
                # into the digest and every pack looks like a content change.
                text = archive.read(name).decode("utf-8", errors="replace")

                stable = [
                    match.lstrip("/")
                    for match in re.findall(r'Target="([^"]+)"', text)
                    if not match.lstrip("/").startswith(RANDOM_PREFIX)
                ]

                payload = "\n".join(sorted(stable)).encode("utf-8")
            else:
                payload = archive.read(name)

            digest.update(name.encode("utf-8"))
            digest.update(b"\0")
            digest.update(payload)
            digest.update(b"\0")

    return digest.hexdigest()


def feed_packages(feed: Path) -> dict:
    """Every expected package id -> (path, digest) in the feed, by declared casing."""
    found = {}

    if not feed.is_dir():
        return found

    for path in sorted(feed.glob("*.nupkg")):
        for package_id in PACKAGES:
            if path.name.lower().startswith(package_id.lower() + "."):
                found[package_id] = (path, logical_digest(path))
                break

    return found


def load_record() -> dict:
    if not RECORD.is_file():
        raise SystemExit(f"error: {RECORD} is missing; run eng/package-provenance.py record")

    return json.loads(RECORD.read_text(encoding="utf-8"))


def verify(feed: Path) -> int:
    record = load_record()
    expected = record.get("packages", {})

    problems = []
    found = feed_packages(feed)

    for package_id in PACKAGES:
        entry = expected.get(package_id)

        if entry is None:
            problems.append(f"{package_id}: no provenance recorded")
            continue

        if package_id not in found:
            problems.append(f"{package_id}: not present in {feed}")
            continue

        path, actual = found[package_id]

        if actual != entry["logicalSha256"]:
            problems.append(
                f"{package_id}: logical content does not match the approved record\n"
                f"    expected {entry['logicalSha256']}\n"
                f"    actual   {actual}\n"
                f"    file     {path}"
            )

    if problems:
        print("Provenance verification failed:", file=sys.stderr)

        for problem in problems:
            print("  - " + problem, file=sys.stderr)

        print(
            "\nA mismatch means the packed engine is not the approved Framework revision. Stop and\n"
            "re-pack from the intended revision rather than accepting the difference.",
            file=sys.stderr,
        )

        return 1

    print(
        f"Provenance OK: {len(PACKAGES)} first-party packages match the approved logical content "
        f"(Framework {record.get('frameworkRevision', '?')[:7]})."
    )

    return 0


def record(feed: Path, framework_revision: str, note: str) -> int:
    found = feed_packages(feed)

    missing = [package_id for package_id in PACKAGES if package_id not in found]

    if missing:
        print("error: feed is missing: " + ", ".join(missing), file=sys.stderr)
        return 1

    previous = json.loads(RECORD.read_text(encoding="utf-8")) if RECORD.is_file() else {}
    previous_packages = previous.get("packages", {})

    payload = {
        "schemaVersion": SCHEMA_VERSION,
        "purpose": (
            "Logical content digests for the first-party packages this product consumes from an "
            "ignored local feed. .nupkg bytes are not reproducible across machines, so lock-file "
            "contentHash values cannot be honoured by a consumer that repacks. These digests "
            "ignore the random OPC metadata part and entry timestamps and therefore are."
        ),
        "frameworkRevision": framework_revision,
        "note": note,
        "packages": {},
    }

    changes = []

    for package_id in PACKAGES:
        path, digest = found[package_id]

        payload["packages"][package_id] = {
            "version": path.name[len(package_id) + 1 : -len(".nupkg")],
            "logicalSha256": digest,
            "byteSize": path.stat().st_size,
        }

        old = previous_packages.get(package_id, {}).get("logicalSha256")

        if old is None:
            changes.append(f"+ {package_id}: new record {digest[:16]}…")
        elif old != digest:
            changes.append(f"~ {package_id}: {old[:16]}… -> {digest[:16]}…")

    if not changes:
        print(f"Provenance record already matches {feed}; nothing to do.")
        return 0

    print("Re-baselining the provenance record:")

    for change in changes:
        print("  " + change)

    RECORD.parent.mkdir(parents=True, exist_ok=True)

    RECORD.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")

    print(f"written {RECORD}")

    return 0


def selftest() -> int:
    """Prove the digest ignores what NuGet randomises and catches what it must not.

    Pins a real defect: relationship targets carry a leading slash, so a prefix test written
    against the entry name silently fails and the random part name leaks into the digest,
    making every pack look like a content change.
    """
    import io
    import tempfile

    def build(random_guid: str, extra_payload: bytes = b"") -> bytes:
        buffer = io.BytesIO()

        with zipfile.ZipFile(buffer, "w") as archive:
            archive.writestr("[Content_Types].xml", "<?xml version='1.0'?><Types/>")
            archive.writestr("lib/net8.0/Example.dll", b"MZ" + extra_payload)
            archive.writestr("Example.nuspec", "<package><metadata/></package>")
            archive.writestr(
                RANDOM_PREFIX + random_guid + ".psmdcp",
                "<core-properties>" + random_guid + "</core-properties>",
            )
            archive.writestr(
                RELS,
                '<?xml version="1.0"?>'
                "<Relationships>"
                '<Relationship Target="/' + RANDOM_PREFIX + random_guid + '.psmdcp" '
                'Type="http://schemas.packages/2011/metadata/relationships/core-properties"/>'
                '<Relationship Target="/Example.nuspec" '
                'Type="http://schemas.packages/2011/relationships/manifest"/>'
                "</Relationships>",
            )

        return buffer.getvalue()

    failures = []

    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)

        first = root / "a.nupkg"
        second = root / "b.nupkg"
        altered = root / "c.nupkg"

        first.write_bytes(build("76a83d5dfb654614886644726249adb7"))
        second.write_bytes(build("40808409de574d84bd236adaa54f349b"))
        altered.write_bytes(build("40808409de574d84bd236adaa54f349b", extra_payload=b"MZ-changed"))

        digest_first = logical_digest(first)
        digest_second = logical_digest(second)
        digest_altered = logical_digest(altered)

        if digest_first != digest_second:
            failures.append(
                "two packs differing only in the random OPC part name produced different digests "
                f"({digest_first[:16]}… vs {digest_second[:16]}…); the random name is leaking in"
            )

        if digest_first == digest_altered:
            failures.append("a changed assembly produced the same digest; the check is too loose")

    if failures:
        print("package-provenance self-test failed:", file=sys.stderr)

        for failure in failures:
            print("  - " + failure, file=sys.stderr)

        return 1

    print("package-provenance self-test OK: digests are stable across random parts and "
          "sensitive to real content changes")

    return 0


def main() -> int:
    parser = argparse.ArgumentParser()

    sub = parser.add_subparsers(dest="command", required=True)

    for name in ("verify", "record"):
        p = sub.add_parser(name)

        p.add_argument("--feed", default=str(DEFAULT_FEED))

        if name == "record":
            p.add_argument("--framework-revision", default="unknown")
            p.add_argument("--note", default="")

    d = sub.add_parser("digest")

    d.add_argument("package")

    sub.add_parser("selftest")

    arguments = parser.parse_args()

    if arguments.command == "selftest":
        return selftest()

    if arguments.command == "digest":
        print(logical_digest(Path(arguments.package)))

        return 0

    feed = Path(arguments.feed)

    if arguments.command == "verify":
        return verify(feed)

    return record(feed, arguments.framework_revision, arguments.note)


if __name__ == "__main__":
    sys.exit(main())
