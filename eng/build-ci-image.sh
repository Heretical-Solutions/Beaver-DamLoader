#!/usr/bin/env bash
# Build or verify this product's immutable CI image. No service or pipeline is started.
#
#   eng/build-ci-image.sh            build the image and record its local image ID
#   eng/build-ci-image.sh --check    verify the cached image matches packaging/ci-image.json
#
# The image is built once per agent, never as a pipeline step: the workflow pins it with
# pull:false so a pipeline can only ever run inside the exact toolchain recorded here.
set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"
IMAGE_NAME="${HERETICAL_CI_IMAGE:-heretical-beaver-damloader-ci:0.1.0}"
MANIFEST="$ROOT/packaging/ci-image.json"
DOCKERFILE="$ROOT/packaging/ci/Dockerfile"

manifest_value() {
  python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))[sys.argv[2]])' "$MANIFEST" "$1"
}

image_id() {
  docker image inspect "$IMAGE_NAME" --format '{{.Id}}'
}

write_manifest() {
  local id="$1"
  python3 - "$MANIFEST" "$IMAGE_NAME" "$id" "$DOCKERFILE" <<'PY'
import hashlib
import json
import re
from pathlib import Path
import sys

manifest_path, image, image_id, dockerfile_path = sys.argv[1:]
dockerfile = Path(dockerfile_path).read_text(encoding="utf-8")
base = re.search(r"^FROM\s+(\S+)$", dockerfile, re.MULTILINE).group(1)
dotnet_version = re.search(r'heretical\.ci\.dotnet-version="([^"]+)"', dockerfile).group(1)
python_version = re.search(r'heretical\.ci\.python-version="([^"]+)"', dockerfile).group(1)
manifest = {
    "schemaVersion": 1,
    "image": image,
    "imageId": image_id,
    "base": base,
    "dotnetVersion": dotnet_version,
    "pythonVersion": python_version,
    "dockerfileSha256": hashlib.sha256(dockerfile.encode("utf-8")).hexdigest(),
    "pull": False,
}
Path(manifest_path).write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
PY
}

check_tools() {
  docker run --rm --volume "$ROOT:/workspace:ro" --workdir /workspace \
    "$IMAGE_NAME" bash -euo pipefail -c '
    test "$(dotnet --version)" = "$1"
    test "$(python3 --version)" = "Python $2"
    dotnet --info >/dev/null
    python3 -c "import json, pathlib, hashlib, zipfile, tarfile, xml.etree.ElementTree"
    python3 eng/check-sdk-policy.py --ci
    test "$(sha256sum packaging/ci/Dockerfile | cut -d" " -f1)" = "$3"
    # The Avalonia headless test platform needs these at run time.
    for library in libfontconfig.so.1 libfreetype.so.6 libX11.so.6; do
      ldconfig -p | grep -q "$library"
    done
  ' bash "$(manifest_value dotnetVersion)" "$(manifest_value pythonVersion)" "$(manifest_value dockerfileSha256)"
}

if [[ ! -f "$DOCKERFILE" ]]; then
  printf 'error: %s is missing\n' "$DOCKERFILE" >&2
  exit 2
fi

if [[ "${1:-}" == "--check" ]]; then
  if [[ ! -f "$MANIFEST" ]]; then
    printf 'error: %s is missing; run eng/build-ci-image.sh first\n' "$MANIFEST" >&2
    exit 2
  fi

  if [[ "$(manifest_value image)" != "$IMAGE_NAME" ]]; then
    printf 'error: cached CI image tag mismatch: expected %s, selected %s\n' "$(manifest_value image)" "$IMAGE_NAME" >&2
    exit 2
  fi

  expected="$(manifest_value imageId)"
  actual="$(image_id)"

  if [[ "$actual" != "$expected" ]]; then
    printf 'error: cached CI image ID mismatch: expected %s, got %s\n' "$expected" "$actual" >&2
    printf 'Run eng/build-ci-image.sh and review packaging/ci-image.json\n' >&2
    exit 2
  fi

  check_tools

  printf 'CI image verified: %s (%s)\n' "$IMAGE_NAME" "$actual"
else
  docker build --pull=false --file "$DOCKERFILE" \
    --tag "$IMAGE_NAME" "$ROOT/packaging/ci"

  id="$(image_id)"

  write_manifest "$id"

  check_tools

  printf 'CI image built and verified: %s (%s)\n' "$IMAGE_NAME" "$id"
  printf 'Recorded immutable local image ID in %s\n' "$MANIFEST"
fi
