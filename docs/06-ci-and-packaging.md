# CI and packaging

**Recorded:** 2026-11-29. Every command below was executed on this workstation and its output is
quoted. Remote pipeline execution is **pending** — see §8.

## 1. Entry points

All scripts resolve their own repository root, default the package cache to
`artifacts/nuget-packages/`, and set `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `DOTNET_NOLOGO=1` and
`DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1`. Bash scripts use `set -euo pipefail`. None of them
hardcodes a developer path.

| Script | Purpose |
|---|---|
| `eng/pack-framework-feed.sh [framework-root]` | Packs the exact Framework revision into the ignored local feed (BD-05), refuses a dirty Framework tree over the packed modules, verifies the packages against `packaging/first-party-provenance.json`, and refreshes the lock files with `--force-evaluate`. Prints the Framework root and revision. |
| `eng/verify.sh [--locked] [--quick]` | Policy checks, locked restore, Release build, workflow graph validation, all tests, TRX evidence, per-category totals. |
| `eng/publish.sh <rid\|all> [--no-build]` | Restores the publish graph once, builds, publishes self-contained folders, inspects each, then bundles/checksums/manifests. |
| `eng/check-sdk-policy.py [--ci]` | SDK pin, installed SDK, central pinning, no floating versions, committed locks, RID declarations, no single-file/trim/AOT, CI image consistency, no machine-specific paths, no Framework project references. |
| `eng/check-workflow.py [path]` | Parses and validates the Woodpecker workflow offline: events, labels, pinned image with `pull:false`, unique names, existing `depends_on`, acyclic graph, required scripts, and a forbidden-capability scan. |
| `eng/build-ci-image.sh` / `eng/check-ci-image.sh` | Build the pinned image once per agent; verify the cached image, its recorded ID, the Dockerfile digest and the toolchain inside it. |
| `eng/configure-package-feed-ci.sh [--status\|--verify]` | Materialises read-only private-feed credentials **only when required**. |
| `eng/inspect-publication.py <folder> <rid>` | Inspects one published folder against the measured payload. |
| `eng/package-artifacts.py` | Generates notices per RID, builds archives, inspects them, writes `SHA256SUMS` and `manifest.json`. |
| `eng/summarize-results.py [--label NAME <trx>]…` | Totals and per-category counts from TRX. |

`eng/verify.sh` and `eng/publish.sh` are the two pipeline steps. Nothing builds the CI image as a
pipeline step.

## 2. Pinned CI image

`packaging/ci/Dockerfile` builds `heretical-beaver-damloader-ci:0.1.0` from a digest-pinned base:

```text
FROM mcr.microsoft.com/dotnet/sdk:10.0.301@sha256:ea8bde36c11b6e7eec2656d0e59101d4462f6bd630730f2c8201ed0572b295d5
```

It preinstalls Python `3.12.3` (version-pinned) and the native libraries Avalonia's headless test
platform and Skia renderer need (`libfontconfig1`, `libfreetype6`, `libx11-6`, `libxcursor1`,
`libxrandr2`, `libxi6`, `libgl1`, `libstdc++6`), then asserts at build time that
`dotnet --version` is exactly `10.0.301`, `python3 --version` is exactly `Python 3.12.3`, and the
Python standard-library modules the checkers import are present. So no step installs a toolchain.

`packaging/first-party-provenance.json` records the pinned Framework revision and the **logical
content digest** of each first-party package. It exists because `.nupkg` bytes are not
reproducible — every pack stamps a randomly named OPC metadata part — so committed lock
`contentHash` values describe one machine's pack and a consumer that repacks gets NU1403. The
digest ignores the random part and entry timestamps while staying sensitive to a real change in
the packaged assembly, which is what makes it usable as an approval record; `eng/verify.sh` runs
`eng/package-provenance.py selftest` to pin that property and verifies the feed against the record
before restoring. See `docs/08-developer-guide.md` §12.

A pipeline that packs from source must run `eng/pack-framework-feed.sh` before `eng/verify.sh`,
which is why `verify.sh` fails loudly on a missing or unapproved feed instead of restoring
something unexpected.

`packaging/ci-image.json` records the immutable provenance:

```json
{
  "schemaVersion": 1,
  "image": "heretical-beaver-damloader-ci:0.1.0",
  "imageId": "sha256:9d06cfeecc063fb51e01d9b5b10d6765d47291b0176fb585d697a41a1d4c56fd",
  "base": "mcr.microsoft.com/dotnet/sdk:10.0.301@sha256:ea8bde36c11b6e7eec2656d0e59101d4462f6bd630730f2c8201ed0572b295d5",
  "dotnetVersion": "10.0.301",
  "pythonVersion": "3.12.3",
  "dockerfileSha256": "78358a6b8c9850f8fea1bbe8237b88edc84cb691bdcec3fd8abaab06c721420f",
  "pull": false
}
```

The local image ID changes on every rebuild, so it is recorded rather than guessed.
`eng/build-ci-image.sh` regenerates the manifest from the Dockerfile after building;
`eng/check-ci-image.sh` compares tag, image ID and Dockerfile digest and then runs the toolchain
assertions **inside** the image, including `eng/check-sdk-policy.py --ci` and a check that the
Avalonia native libraries are in the loader cache.

The base digest was verified against the locally cached image: its `RepoDigests` entry is exactly
the pinned digest, so `docker build --pull=false` resolves from cache without a network pull.

```text
$ eng/build-ci-image.sh
Successfully built 9d06cfeecc06
Successfully tagged heretical-beaver-damloader-ci:0.1.0
SDK policy OK: pinned 10.0.301, installed 10.0.301
CI image built and verified: heretical-beaver-damloader-ci:0.1.0 (sha256:9d06cfeecc06…)

$ eng/check-ci-image.sh
SDK policy OK: pinned 10.0.301, installed 10.0.301
CI image verified: heretical-beaver-damloader-ci:0.1.0 (sha256:9d06cfeecc06…)
```

## 3. Workflow

`.woodpecker/validate.yaml` declares events `manual` and `cron`, labels
`platform: linux/amd64`, `backend: docker`, `zone: local-checks`, and two steps:

```text
verify              → eng/verify.sh
build-executables   → depends_on: [verify] → eng/publish.sh all
```

Both steps use `heretical-beaver-damloader-ci:0.1.0` with `pull: false`. The only credential hook
is an optional repository-scoped read-only feed source injected as an environment variable, which
§5 describes. There is no registry-write, release, signing, deployment or Docker-socket access.

### Lint

`woodpecker-cli` `3.20.1` was obtained from the official release archive
(`woodpecker-cli_linux_amd64.tar.gz`, verified against the GitHub release asset list) and run
offline against the workflow file:

```text
$ woodpecker-cli lint .woodpecker/validate.yaml
✅ Config is valid

$ woodpecker-cli lint --strict .woodpecker/validate.yaml
✅ Config is valid
```

`eng/check-workflow.py` adds the graph and capability checks the CLI does not perform:

```text
$ python3 eng/check-workflow.py
Workflow OK: 2 steps (verify, build-executables), acyclic, pinned heretical-beaver-damloader-ci:0.1.0, read-only scope
```

Its forbidden-pattern scan rejects Docker-socket access, repository-wide secrets or plugins,
registry or package pushing, release creation, signing, deployment, and any toolchain install
during a step. Any `from_secret` entry that is not a package-feed credential fails the check.

## 4. Running both steps inside the pinned image

The strongest local evidence is running the real steps in the real image. Both were executed with
the product tree mounted, and with `CI=true` plus `CI_COMMIT_SHA` so locked-mode restore and
provenance behave as they would in a pipeline.

### Step 1 — verify

```text
$ docker run --rm -v <product>:/workspace -w /workspace heretical-beaver-damloader-ci:0.1.0 bash -c 'eng/verify.sh'

== evidence ==
damloader.trx [all]: total 518, passed 518, failed 0, skipped 0
== per-category evidence ==
damloader-Unit.trx [Unit]: total 466, passed 466, failed 0, skipped 0
damloader-Integration.trx [Integration]: total 20, passed 20, failed 0, skipped 0
damloader-Ui.trx [Ui]: total 32, passed 32, failed 0, skipped 0
verify passed
```

### Step 2 — publish

```text
$ docker run --rm -v <product>:/workspace -w /workspace -e CI=true -e CI_COMMIT_SHA=<commit> \
    heretical-beaver-damloader-ci:0.1.0 bash -c 'eng/publish.sh all'

publish graph covers: win-x64, linux-x64, osx-x64, osx-arm64
win-x64:   OK — 230 files, host …Desktop.exe, 221 managed assemblies, renderer natives: libSkiaSharp.dll, libHarfBuzzSharp.dll, av_libglesv2.dll
linux-x64: OK — 227 files, host …Desktop (executable), 204 managed assemblies, renderer natives: libSkiaSharp.so, libHarfBuzzSharp.so
osx-x64:   OK — 227 files, host …Desktop (executable), 204 managed assemblies, renderer natives: libSkiaSharp.dylib, libHarfBuzzSharp.dylib, libAvaloniaNative.dylib
osx-arm64: OK — 227 files, host …Desktop (executable), 204 managed assemblies, renderer natives: libSkiaSharp.dylib, libHarfBuzzSharp.dylib, libAvaloniaNative.dylib
bundled 4 archive(s); checksums in SHA256SUMS; manifest.json written
```

## 5. Read-only feed credentials

The product resolves its first-party engine from the ignored local feed, so **no credentials are
required**. `eng/configure-package-feed-ci.sh` exists for the case where the owner points the
product at a private remote feed instead, and it decides that automatically:

```text
$ eng/configure-package-feed-ci.sh --status
no private feed required:
  local feed: <product>/artifacts/local-feed
  FileTransfer package present: yes
```

A feed is only considered required when `BEAVER_FEED_URL` is set **and** the local feed cannot
already satisfy the approved version. Guarantees:

- Credentials are written only to `artifacts/nuget/private-feed.config`, which is ignored, with
  mode `600` in a mode-`700` directory. Never a user-level config, never a tracked file.
- The token travels to the generator through its environment only and is scrubbed immediately;
  it is never a command argument, never echoed, and never part of a source URL.
- The feed is added as a package **source** for restore. The script performs no push of any kind.
- `--verify` proves restore succeeds with the layered config and reports only paths and the feed
  name; the log it writes contains no credential.
- Nothing is committed and no credential is provisioned by this release.

## 6. Artifacts

Everything lands under the ignored `artifacts/` tree. Committed `packages.lock.json` files sit
beside their projects and are not ignored.

| Path | Contents |
|---|---|
| `artifacts/local-feed/` | The three packed first-party `.nupkg` files |
| `artifacts/nuget-packages/` | Package cache (`NUGET_PACKAGES`) |
| `artifacts/test-results/` | `damloader.trx` plus `damloader-<category>.trx` and per-category logs |
| `artifacts/publish/<rid>/` | The self-contained executable folder, including `THIRD-PARTY-NOTICES.txt` |
| `artifacts/packages/` | Four archives, `SHA256SUMS`, `manifest.json` |
| `artifacts/manual/` | Manual visual-capture evidence (screenshots) |
| `artifacts/nuget/` | Generated private-feed config, only if ever needed |

### Publication shape

Ordinary self-contained folders: no single-file, no trimming, no NativeAOT. Measured, not
assumed:

- Native assets flatten to the folder root; there is no `runtimes/` subtree.
- Windows carries ANGLE as `av_libglesv2.dll` plus `libSkiaSharp.dll` and
  `libHarfBuzzSharp.dll`; the host is `…Desktop.exe`.
- Linux carries `libSkiaSharp.so` and `libHarfBuzzSharp.so`; the host is an extension-less
  executable with the user-execute bit set.
- macOS additionally carries `libAvaloniaNative.dylib`.
- The managed windowing backends (`Avalonia.Win32`, `Avalonia.X11`, `Avalonia.Native`,
  `Avalonia.FreeDesktop`) ship on **every** RID because `Avalonia.Desktop` bundles them and the
  runtime chooses one at startup. Only native assets are RID-specific, so the inspector treats a
  foreign native binary as a failure and a sibling managed backend as normal.

### Archives, checksums and manifest

Windows bundles a `.zip`; Unix RIDs bundle a `.tar.gz` that preserves the executable bit.
Independently verified after generation:

```text
$ sha256sum -c SHA256SUMS
BeaverDamLoader-0.1.0-alpha.1-win-x64.zip: OK
BeaverDamLoader-0.1.0-alpha.1-linux-x64.tar.gz: OK
BeaverDamLoader-0.1.0-alpha.1-osx-x64.tar.gz: OK
BeaverDamLoader-0.1.0-alpha.1-osx-arm64.tar.gz: OK

$ tar tzvf BeaverDamLoader-0.1.0-alpha.1-linux-x64.tar.gz | grep Desktop$
-rwxr-xr-x …/HereticalSolutions.BeaverDamLoader.Desktop
```

`manifest.json` records the source commit, product version, target framework, SDK, publication
shape, the full runtime dependency closure split into first-party and third-party, the test-only
closure, and per archive: RID, format, filename, byte length, file count and SHA-256.

Provenance fails loudly: with `CI` set and an unresolvable commit the packaging step exits non-zero
rather than writing `unknown`; outside CI the manifest records `sourceCommit: null` plus a
`sourceCommitNote` explaining why.

Each archive is re-opened after creation and checked for the host executable, the application
assembly, the Avalonia and Pipboy dependencies, the platform windowing assembly, the engine
package, the RID's native assets and the notices file — and for the absence of another platform's
native binaries.

## 7. Local environment result

`eng/verify.sh` on the host (Linux Mint 22.2, SDK `10.0.301`, Python `3.12.3`) produced the same
totals as inside the image: 518 passed, 0 failed, 0 skipped, with zero build warnings under
`--warnaserror`.

## 8. What is pending, and why

Remote CI has **not** run. The prerequisites, in order:

1. The owner provisions the standalone repository and supplies its URL.
2. The product is registered (currently `products/beaver-damloader/` is untracked in the
   superproject, with zero tracked files under `products/`).
3. The owner activates the repository in Woodpecker and authorizes execution on the
   `local-checks` zone agent.
4. The pinned image is built once on that agent (`eng/build-ci-image.sh`), because
   `pull: false` means the pipeline can only use an image already present locally.
5. Optional: read-only feed credentials, only if a private remote feed replaces the local one.

Until then the honest status is: **workflow authored, linted clean, graph validated, image built
and verified, and both steps green when executed locally inside that image.** No remote pipeline,
commit or artifact set exists. Publishing packages or artifacts, hosting downloads, creating
releases, signing installers and deploying remain outside this release and require separate
authorization.

Cross-publication from Linux produces the correct payload but is **not** evidence that a Windows
or macOS executable launches. The Linux host was launched and screenshotted for real; Windows and
macOS visual/platform verification remains pending, with the exact reason recorded in
`docs/09-verification-record.md`.
