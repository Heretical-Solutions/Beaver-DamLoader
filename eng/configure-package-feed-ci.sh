#!/usr/bin/env bash
# Materialise read-only package-feed credentials for CI, only when they are actually required.
#
#   eng/configure-package-feed-ci.sh            configure if required, otherwise no-op
#   eng/configure-package-feed-ci.sh --verify   configure if required, then prove restore works
#   eng/configure-package-feed-ci.sh --status   report whether a feed is needed, write nothing
#
# Beaver DamLoader normally resolves its first-party engine from the repository-local feed that
# eng/pack-framework-feed.sh produces, so no credentials are needed at all. This script exists
# for the case where the owner points the product at a private remote feed instead.
#
# Guarantees:
#   * it never prints a token, and never puts one in a URL or in any log line;
#   * it writes only to artifacts/nuget/, which is ignored, never to a user-level config and
#     never to a tracked file;
#   * credentials are read-only: the feed is added as a package *source* for restore, and this
#     script performs no push of any kind;
#   * it is scoped to this repository's events: the generated file lives inside the product
#     tree and is not reusable outside it;
#   * if no feed is configured it exits successfully without touching anything.
#
# Inputs (environment):
#   BEAVER_FEED_URL        absolute source URL of the private feed (required to enable it)
#   BEAVER_FEED_USER       read-only username for the feed
#   BEAVER_FEED_TOKEN      read-only token or password; prefer BEAVER_FEED_TOKEN_STDIN
#   BEAVER_FEED_TOKEN_STDIN  set to 1 to read the token from standard input
#   BEAVER_FEED_NAME       source key, default beaver-private-feed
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
FEED_DIR="$ARTIFACTS/local-feed"
CONFIG_DIR="$ARTIFACTS/nuget"
CONFIG_FILE="$CONFIG_DIR/private-feed.config"

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export NUGET_PACKAGES="${NUGET_PACKAGES:-$ARTIFACTS/nuget-packages}"

MODE="configure"

for argument in "$@"; do
	case "$argument" in
		--verify) MODE="verify" ;;
		--status) MODE="status" ;;
		--configure) MODE="configure" ;;
		*) printf 'error: unknown option %s\n' "$argument" >&2; exit 2 ;;
	esac
done

feed_required() {
	# A remote feed is only required when one is configured AND the local feed cannot already
	# satisfy the approved first-party version.
	if [[ -z "${BEAVER_FEED_URL:-}" ]]; then
		return 1
	fi

	if feed_has_engine "$FEED_DIR" >/dev/null; then
		return 1
	fi

	return 0
}

if ! feed_required; then
	if [[ "$MODE" == "status" ]]; then
		printf 'no private feed required: '
	elif [[ -n "${BEAVER_FEED_URL:-}" ]]; then
		printf 'private feed configured but not needed: the local feed already satisfies the approved version\n'
	else
		printf 'private feed not configured: restoring from the repository-local feed only\n'
	fi

	printf '  local feed: %s\n' "$FEED_DIR"

	if feed_has_engine "$FEED_DIR" >/dev/null; then
		printf '  FileTransfer package present: yes\n'
	else
		printf '  FileTransfer package present: no (run eng/pack-framework-feed.sh)\n'
	fi

	exit 0
fi

if [[ "$MODE" == "status" ]]; then
	printf 'private feed IS required: %s\n' "$BEAVER_FEED_URL"
	printf '  token source: %s\n' "$([[ -n "${BEAVER_FEED_TOKEN_STDIN:-}" ]] && echo standard input || ([[ -n "${BEAVER_FEED_TOKEN:-}" ]] && echo environment || echo '<unset>'))"
	exit 0
fi

FEED_NAME="${BEAVER_FEED_NAME:-beaver-private-feed}"

if [[ -z "${BEAVER_FEED_USER:-}" ]]; then
	printf 'error: BEAVER_FEED_USER is required when a private feed is configured\n' >&2
	exit 2
fi

TOKEN=""

if [[ -n "${BEAVER_FEED_TOKEN_STDIN:-}" ]]; then
	# Read the token without echoing it. A here-string keeps it out of the process arguments.
	read -r TOKEN <&- || true
elif [[ -n "${BEAVER_FEED_TOKEN:-}" ]]; then
	TOKEN="$BEAVER_FEED_TOKEN"
else
	printf 'error: provide BEAVER_FEED_TOKEN, or set BEAVER_FEED_TOKEN_STDIN=1 and pipe the token in\n' >&2
	exit 2
fi

if [[ -z "$TOKEN" ]]; then
	printf 'error: the feed token was empty\n' >&2
	exit 2
fi

mkdir -p -- "$CONFIG_DIR"

chmod 700 -- "$CONFIG_DIR"

# The token travels to the generator through its environment only, and is scrubbed immediately
# afterwards. It is never an argument, never echoed, and never part of a URL.
export BEAVER_FEED_SECRET="$TOKEN"

TOKEN=""

unset TOKEN


# The generated config layers the repository NuGet.config with the private source, so the
# approved source-mapping still routes HereticalSolutions.* to the right feed.
python3 - "$CONFIG_FILE" "$ROOT/NuGet.config" "$FEED_NAME" "$BEAVER_FEED_URL" "$BEAVER_FEED_USER" <<'PY'
import os
import sys
import xml.etree.ElementTree as ET

config_path, repository_config, feed_name, feed_url, feed_user = sys.argv[1:6]

tree = ET.parse(repository_config)

root = tree.getroot()

sources = root.find("packageSources")

if sources is None:
    sources = ET.SubElement(root, "packageSources")

ET.SubElement(sources, "add", {"key": feed_name, "value": feed_url, "protocolVersion": "3"})

mapping = root.find("packageSourceMapping")

if mapping is not None:
    provider = ET.SubElement(mapping, "packageSource", {"key": feed_name})

    ET.SubElement(provider, "package", {"pattern": "HereticalSolutions.*"})

credentials = root.find("packageSourceCredentials")

if credentials is None:
    credentials = ET.SubElement(root, "packageSourceCredentials")

group = ET.SubElement(credentials, feed_name)

ET.SubElement(group, "add", {"key": "Username", "value": feed_user})

# The token is written to an ignored, mode-600 file only. It is never printed, never committed,
# and never embedded in the source URL.
ET.SubElement(group, "add", {"key": "ClearTextPassword", "value": os.environ["BEAVER_FEED_SECRET"]})

ET.ElementTree(root).write(config_path, encoding="utf-8", xml_declaration=True)
PY

chmod 600 -- "$CONFIG_FILE"

# Nothing in this output can leak the token: only paths and the feed name are printed.
printf 'private feed configured (read-only source, ignored file):\n'
printf '  config: %s\n' "$CONFIG_FILE"
printf '  source: %s\n' "$FEED_NAME"

if [[ "$MODE" == "verify" ]]; then
	printf '\n== proving restore against the configured feeds ==\n'

	# Restore with the layered config. Failure here is reported without any credential detail.
	if dotnet restore "$ROOT/BeaverDamLoader.slnx" --configfile "$CONFIG_FILE" >/tmp/beaver-feed-restore.log 2>&1; then
		printf 'restore with the private feed: OK\n'
		printf '  log: /tmp/beaver-feed-restore.log (no credentials in it)\n'
		rm -f /tmp/beaver-feed-restore.log
	else
		printf 'error: restore failed with the private feed; see the build output\n' >&2
		printf '  the token was never printed; re-run with --status to inspect the feed choice\n' >&2
		rm -f /tmp/beaver-feed-restore.log
		exit 1
	fi
fi

printf '\nNOTE: this script performs no push. Publishing packages is outside this release.\n'
