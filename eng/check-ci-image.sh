#!/usr/bin/env bash
# Verify the pinned CI image used by every validation and publication step.
#
# The image is built once per agent by eng/build-ci-image.sh and is never built as a pipeline
# step, so this check is what a pipeline relies on: the tag, the recorded local image ID, the
# Dockerfile digest and the toolchain inside the image must all agree with
# packaging/ci-image.json.
set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"

"$ROOT/eng/build-ci-image.sh" --check
