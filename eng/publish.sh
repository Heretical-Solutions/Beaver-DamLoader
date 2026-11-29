#!/usr/bin/env bash
# Publish Beaver DamLoader as self-contained executable folders, then bundle archives.
#
#   eng/publish.sh <rid|all> [--no-build]
#
# Required RIDs: win-x64, linux-x64, osx-x64, osx-arm64. `all` processes them sequentially,
# which keeps memory and disk predictable and makes a failure attributable to one RID.
#
# Publication is ordinary self-contained folder output: no single-file, no trimming, no
# NativeAOT. Archives preserve Unix executable bits. Outputs land under ignored artifacts/:
#
#   artifacts/publish/<rid>/      the published folder
#   artifacts/packages/           the .zip (Windows) or .tar.gz (Unix) bundle
#   artifacts/packages/SHA256SUMS
#   artifacts/packages/manifest.json
#
# Cross-publishing from Linux produces the correct payload but is not evidence that a Windows
# or macOS executable launches; the target-OS smoke tests remain separate manual work.
set -euo pipefail

# NuGet writes package ids with their declared casing, so the probe must be case-insensitive.
feed_has_engine() {
	local directory="$1"

	shopt -s nullglob nocaseglob

	local matches=( "$directory"/hereticalsolutions.networking.filetransfer.*.nupkg )

	shopt -u nullglob nocaseglob

	[[ ${#matches[@]} -gt 0 ]]
}

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"

ARTIFACTS="$ROOT/artifacts"
PUBLISH_ROOT="$ARTIFACTS/publish"
PACKAGE_ROOT="$ARTIFACTS/packages"

export NUGET_PACKAGES="${NUGET_PACKAGES:-$ARTIFACTS/nuget-packages}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

export GIT_CONFIG_COUNT=1
export GIT_CONFIG_KEY_0=safe.directory
export GIT_CONFIG_VALUE_0="$ROOT"

HOST_PROJECT="$ROOT/src/HereticalSolutions.BeaverDamLoader.Desktop/HereticalSolutions.BeaverDamLoader.Desktop.csproj"
SOLUTION="$ROOT/BeaverDamLoader.slnx"

ALL_RIDS=(win-x64 linux-x64 osx-x64 osx-arm64)

NO_BUILD=0
TARGET="${1:-}"

shift || true

for argument in "$@"; do
	case "$argument" in
		--no-build) NO_BUILD=1 ;;
		*) printf 'error: unknown option %s\n' "$argument" >&2; exit 2 ;;
	esac
done

if [[ -z "$TARGET" ]]; then
	printf 'usage: eng/publish.sh <rid|all>\n' >&2
	printf 'rids:  %s\n' "${ALL_RIDS[*]}" >&2
	exit 2
fi

if [[ "$TARGET" == "all" ]]; then
	RIDS=("${ALL_RIDS[@]}")
else
	RIDS=("$TARGET")
	found=0
	for rid in "${ALL_RIDS[@]}"; do [[ "$rid" == "$TARGET" ]] && found=1; done
	if [[ $found -eq 0 ]]; then
		printf 'error: %s is not a required RID (expected one of: %s)\n' "$TARGET" "${ALL_RIDS[*]}" >&2
		exit 2
	fi
fi

printf '== Beaver DamLoader publish ==\n'
printf 'root: %s\nsdk:  %s\nrids: %s\n\n' "$ROOT" "$(dotnet --version)" "${RIDS[*]}"

python3 "$ROOT/eng/check-sdk-policy.py"

if [[ ! -d "$ARTIFACTS/local-feed" ]] || ! feed_has_engine "$ARTIFACTS/local-feed" >/dev/null; then
	printf 'error: the local package feed is empty; run eng/pack-framework-feed.sh first\n' >&2
	exit 2
fi

# Restore the complete locked publish target graph ONCE. The host project declares every
# required RID in RuntimeIdentifiers, so a single restore emits a target for each of them and
# the committed lock file describes the whole graph. Restoring per RID would replace
# project.assets.json with only that RID's target and break the subsequent publications.
printf '== restore publish graph (all RIDs) ==\n'

RESTORE_FLAGS=()
if [[ -n "${CI:-}" ]]; then
	RESTORE_FLAGS+=(--locked-mode)
fi

dotnet restore "$HOST_PROJECT" "${RESTORE_FLAGS[@]}"

# Prove the graph really covers every requested RID before publishing.
python3 - "$HOST_PROJECT" "${RIDS[@]}" <<'PY'
import json
import sys
from pathlib import Path

project = Path(sys.argv[1])
rids = sys.argv[2:]

assets = json.loads((project.parent / "obj/project.assets.json").read_text(encoding="utf-8"))

targets = set(assets.get("targets", {}))

missing = [rid for rid in rids if f"net10.0/{rid}" not in targets]

if missing:
    print("error: the restored graph has no target for: " + ", ".join(missing), file=sys.stderr)
    print("       targets present: " + ", ".join(sorted(targets)), file=sys.stderr)
    sys.exit(1)

print("publish graph covers: " + ", ".join(rids))
PY

if [[ $NO_BUILD -eq 0 ]]; then
	printf '\n== build (Release) ==\n'
	dotnet build "$SOLUTION" --configuration Release --no-restore --warnaserror
fi

mkdir -p -- "$PUBLISH_ROOT" "$PACKAGE_ROOT"

for rid in "${RIDS[@]}"; do
	printf '\n== publish %s ==\n' "$rid"

	output="$PUBLISH_ROOT/$rid"

	rm -rf -- "$output"

	dotnet publish "$HOST_PROJECT" \
		--configuration Release \
		--runtime "$rid" \
		--self-contained true \
		--no-restore \
		-p:PublishSingleFile=false \
		-p:PublishTrimmed=false \
		-p:PublishAot=false \
		-p:EnableCompressionInSingleFile=false \
		--output "$output"

	if [[ ! -d "$output" ]]; then
		printf 'error: publication produced no folder for %s\n' "$rid" >&2
		exit 1
	fi

	python3 "$ROOT/eng/inspect-publication.py" "$output" "$rid"
done

printf '\n== bundle, checksum and manifest ==\n'

python3 "$ROOT/eng/package-artifacts.py" --publish-root "$PUBLISH_ROOT" --package-root "$PACKAGE_ROOT" --rids "${RIDS[@]}"

printf '\npublish completed for: %s\n' "${RIDS[*]}"
printf 'archives: %s\n' "$PACKAGE_ROOT"
