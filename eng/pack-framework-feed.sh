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

echo "Framework root: $FRAMEWORK_ROOT"
echo "Framework revision: $(git -C "$FRAMEWORK_ROOT" rev-parse HEAD)"
echo "Feed: $FEED_DIR"

for project in "${PROJECTS[@]}"; do
	echo "--- pack $(basename "$project")"
	dotnet pack "$project" --configuration Release --output "$FEED_DIR"
done

echo
echo "Local feed contents:"
ls -l "$FEED_DIR"
