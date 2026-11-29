#!/usr/bin/env bash
# Verify Beaver DamLoader from committed source and produced packages only.
#
# Product-root independent: this script resolves its own repository root, so it behaves the
# same from the product checkout, a superproject submodule path, or a CI workspace.
#
#   eng/verify.sh [--locked] [--quick]
#
#   --locked   force locked-mode restore even outside CI (default: automatic)
#   --quick    skip the real-core loopback integration category (fast edit loop only)
#
# Steps: clean build output, locked restore, SDK/policy checks, Release build of every project,
# the full test suite with TRX results under artifacts/test-results/, and the package-feed
# provenance check. Nothing here publishes, pushes, or touches a remote.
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
FEED="$ARTIFACTS/local-feed"
RESULTS="$ARTIFACTS/test-results"

export NUGET_PACKAGES="${NUGET_PACKAGES:-$ARTIFACTS/nuget-packages}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

# Let Git inspect this checkout without altering global configuration.
export GIT_CONFIG_COUNT=1
export GIT_CONFIG_KEY_0=safe.directory
export GIT_CONFIG_VALUE_0="$ROOT"

LOCKED_MODE=0
SKIP_INTEGRATION=0

for argument in "$@"; do
	case "$argument" in
		--locked) LOCKED_MODE=1 ;;
		--quick) SKIP_INTEGRATION=1 ;;
		*) printf 'error: unknown option %s\n' "$argument" >&2; exit 2 ;;
	esac
done

if [[ -n "${CI:-}" || $LOCKED_MODE -eq 1 ]]; then
	RESTORE_FLAGS=(--locked-mode)
else
	RESTORE_FLAGS=()
fi

SOLUTION="$ROOT/BeaverDamLoader.slnx"

printf '== Beaver DamLoader verify ==\n'
printf 'root:    %s\n' "$ROOT"
printf 'sdk:     %s\n' "$(dotnet --version)"
printf 'cache:   %s\n' "$NUGET_PACKAGES"

# The first-party engine must come from the configured local feed, never from a project
# reference, so prove the feed exists before restoring.
if [[ ! -d "$FEED" ]] || ! feed_has_engine "$FEED" >/dev/null; then
	printf 'error: %s has no FileTransfer package.\n' "$FEED" >&2
	printf '       Pack the Framework revision first: eng/pack-framework-feed.sh [framework-root]\n' >&2
	exit 2
fi

# Confirm the feed holds the approved engine content, not merely some engine package. Package
# bytes are not reproducible, so this checks logical content against the committed record.
python3 "$ROOT/eng/package-provenance.py" verify --feed "$FEED"

printf '\n== clean build output ==\n'

rm -rf -- \
	"$ROOT/src/HereticalSolutions.BeaverDamLoader/bin" \
	"$ROOT/src/HereticalSolutions.BeaverDamLoader/obj" \
	"$ROOT/src/HereticalSolutions.BeaverDamLoader.Desktop/bin" \
	"$ROOT/src/HereticalSolutions.BeaverDamLoader.Desktop/obj" \
	"$ROOT/tests/HereticalSolutions.BeaverDamLoader.Tests/bin" \
	"$ROOT/tests/HereticalSolutions.BeaverDamLoader.Tests/obj" \
	"$RESULTS"

mkdir -p -- "$RESULTS"

printf '\n== SDK and package policy ==\n'

python3 "$ROOT/eng/check-sdk-policy.py"

# The provenance digest must be stable across NuGet's randomised parts and still sensitive to a
# real content change, otherwise the first-party package check is worthless.
python3 "$ROOT/eng/package-provenance.py" selftest

printf '\n== restore (locked: %s) ==\n' "${RESTORE_FLAGS[*]:-no}"

dotnet restore "$SOLUTION" "${RESTORE_FLAGS[@]}"

printf '\n== build (Release) ==\n'

dotnet build "$SOLUTION" --configuration Release --no-restore --warnaserror

printf '\n== Woodpecker workflow graph ==\n'

python3 "$ROOT/eng/check-workflow.py"

printf '\n== tests ==\n'

TEST_FILTER=""

if [[ $SKIP_INTEGRATION -eq 1 ]]; then
	TEST_FILTER="--filter=testcategory!=Integration"
	printf '(skipping the Integration category: --quick)\n'
fi

dotnet test "$SOLUTION" --configuration Release --no-build \
	--results-directory "$RESULTS" \
	--logger "trx;LogFileName=damloader.trx" \
	${TEST_FILTER:+"$TEST_FILTER"}

printf '\n== evidence ==\n'

python3 "$ROOT/eng/summarize-results.py" --label "all" "$RESULTS/damloader.trx"

# The NUnit adapter does not always carry categories into the TRX, so the per-category totals
# come from filtered runs rather than from the combined file. Skipped when --quick removed a
# category from the run.
if [[ $SKIP_INTEGRATION -eq 0 ]]; then
	CATEGORIES=(Unit Integration Ui)
else
	CATEGORIES=(Unit Ui)
fi

printf '\n== per-category evidence ==\n'

for category in "${CATEGORIES[@]}"; do
	dotnet test "$SOLUTION" --configuration Release --no-build \
		--filter "TestCategory=$category" \
		--results-directory "$RESULTS" \
		--logger "trx;LogFileName=damloader-$category.trx" \
		-v minimal > "$RESULTS/$category.log" 2>&1 || {
			printf 'error: the %s category failed; see %s\n' "$category" "$RESULTS/$category.log" >&2
			tail -20 "$RESULTS/$category.log" >&2
			exit 1
		}

	python3 "$ROOT/eng/summarize-results.py" --label "$category" "$RESULTS/damloader-$category.trx"
done

printf '\nverify passed\n'
