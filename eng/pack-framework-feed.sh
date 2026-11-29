#!/usr/bin/env bash
# Packs the exact Heretical Framework Networking.FileTransfer revision into this product's
# ignored local NuGet feed (BD-05). The feed is an artifact, never committed content.
#
# Usage:
#   eng/pack-framework-feed.sh [framework-root]
#
# Resolution order for the Framework root:
#   1. the explicit argument
#   2. $HERETICAL_FRAMEWORK_ROOT
#   3. the ../framework sibling inside the Heretical Development superproject
#
# The product repository is standalone, so after registration the Framework checkout will
# not be a sibling; pass the root explicitly or via the environment variable. This script
# never hardcodes a developer path and never falls back to source or project references.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PRODUCT_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"

FEED_DIR="$PRODUCT_ROOT/artifacts/local-feed"
FRAMEWORK_ROOT="${1:-${HERETICAL_FRAMEWORK_ROOT:-$PRODUCT_ROOT/../framework}}"

if [[ ! -d "$FRAMEWORK_ROOT" ]]; then
	echo "error: Framework root not found: $FRAMEWORK_ROOT" >&2
	echo "       Pass it as an argument or set HERETICAL_FRAMEWORK_ROOT." >&2
	exit 1
fi

FRAMEWORK_ROOT="$(cd "$FRAMEWORK_ROOT" && pwd)"

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export NUGET_PACKAGES="${NUGET_PACKAGES:-$PRODUCT_ROOT/artifacts/nuget-packages}"

FT_MODULE="$FRAMEWORK_ROOT/modules/Networking.FileTransfer"
LOG_MODULE="$FRAMEWORK_ROOT/modules/Logging.Interfaces"

PROJECTS=(
	"$LOG_MODULE/src/HereticalSolutions.Logging.Interfaces/HereticalSolutions.Logging.Interfaces.csproj"
	"$FT_MODULE/src/HereticalSolutions.Networking.FileTransfer.Interfaces/HereticalSolutions.Networking.FileTransfer.Interfaces.csproj"
	"$FT_MODULE/src/HereticalSolutions.Networking.FileTransfer/HereticalSolutions.Networking.FileTransfer.csproj"
)

for project in "${PROJECTS[@]}"; do
	if [[ ! -f "$project" ]]; then
		echo "error: missing Framework project: $project" >&2
		exit 1
	fi
done

mkdir -p "$FEED_DIR"

FRAMEWORK_REVISION="$(git -C "$FRAMEWORK_ROOT" rev-parse HEAD)"

echo "Framework root: $FRAMEWORK_ROOT"
echo "Framework revision: $FRAMEWORK_REVISION"
echo "Feed: $FEED_DIR"

# Provenance only means something if the packed sources are the recorded revision, so refuse to
# pack from a dirty tree covering the two modules.
DIRTY="$(git -C "$FRAMEWORK_ROOT" status --porcelain -- \
	modules/Networking.FileTransfer modules/Logging.Interfaces)"

if [[ -n "$DIRTY" ]]; then
	echo "error: the Framework working tree is dirty over the packed modules:" >&2
	printf '%s\n' "$DIRTY" >&2
	echo "       Pack from a clean checkout of the intended revision." >&2
	exit 1
fi

for project in "${PROJECTS[@]}"; do
	echo "--- pack $(basename "$project")"
	dotnet pack "$project" --configuration Release --output "$FEED_DIR"
done

echo
echo "Local feed contents:"
ls -l "$FEED_DIR"

# .nupkg bytes are not reproducible across machines, so the committed lock contentHash values
# cannot be honoured by a consumer that repacks. Verify the package CONTENT against the
# approved record, then refresh the lock so restore matches the bytes this machine produced.
echo
echo "== provenance =="

if [[ ! -f "$PRODUCT_ROOT/packaging/first-party-provenance.json" ]]; then
	echo "error: packaging/first-party-provenance.json is missing." >&2
	echo "       A maintainer must record it deliberately after an approved Framework change:" >&2
	echo "         eng/package-provenance.py record --framework-revision $FRAMEWORK_REVISION" >&2
	exit 1
fi

python3 "$PRODUCT_ROOT/eng/package-provenance.py" verify --feed "$FEED_DIR"

echo
echo "== refresh lock files against the packed bytes =="

# The global packages folder can still hold an older pack of the same id. NuGet validates the
# lock's contentHash against the package in that folder, not the one in the feed, so a stale
# cached copy satisfies the lock and masks a feed mismatch: restore then "succeeds" while the
# committed hash describes bytes nobody is about to download. Removing the first-party packages
# from the cache forces resolution from the feed, so the refreshed lock really matches it.
for package_id in HereticalSolutions.Logging.Interfaces \
                  HereticalSolutions.Networking.FileTransfer.Interfaces \
                  HereticalSolutions.Networking.FileTransfer; do
	rm -rf -- "$NUGET_PACKAGES/$(printf '%s' "$package_id" | tr 'A-Z' 'a-z')"
done

# --force-evaluate re-resolves and rewrites packages.lock.json, which clears NU1403 without
# deleting the committed locks. After this, --locked-mode restores cleanly.
dotnet restore "$PRODUCT_ROOT/BeaverDamLoader.slnx" --force-evaluate

# Confirm the refreshed lock now describes the feed bytes rather than a cached copy.
python3 - "$PRODUCT_ROOT" "$FEED_DIR" <<'PY'
import base64, hashlib, json, sys
from pathlib import Path

product, feed = Path(sys.argv[1]), Path(sys.argv[2])
lock = product / "src/HereticalSolutions.BeaverDamLoader/packages.lock.json"
document = json.loads(lock.read_text(encoding="utf-8"))

problems = []

for tfm, deps in document.get("dependencies", {}).items():
    for package_id, entry in deps.items():
        if not package_id.startswith("HereticalSolutions."):
            continue

        recorded = entry.get("contentHash")
        candidates = sorted(feed.glob(package_id + "*.nupkg"))

        if not candidates:
            problems.append(package_id + ": absent from the feed")
            continue

        actual = base64.b64encode(
            hashlib.sha512(candidates[0].read_bytes()).digest()).decode()

        if recorded != actual:
            problems.append(
                package_id + ": lock hash does not describe the packed bytes")

if problems:
    print("error: the refreshed lock still does not match the feed:", file=sys.stderr)
    for problem in problems:
        print("  - " + problem, file=sys.stderr)
    sys.exit(1)

print("Lock refresh verified: committed hashes describe the packed bytes.")
PY

echo
echo "Done. The feed holds the approved engine packages and the lock files describe them."
echo "Next: eng/verify.sh"
