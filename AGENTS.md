# Beaver DamLoader — Product Agent Instructions

These instructions extend the Heretical Development workspace rules for this product. They apply
to `products/beaver-damloader/` independently of its eventual standalone repository registration.

Three different repositories share this checkout and must not be confused:

| Scope | Path | What it owns |
|---|---|---|
| Superproject | workspace root | Cross-product integration only. Never a build dependency for this product. |
| Framework product | `products/framework/` | The transfer core as modules and NuGet packages. Owned and versioned separately. |
| This product | `products/beaver-damloader/` | The Avalonia desktop application, its `eng/` scripts and its CI. |

## 1. Identity and status

| Field | Value |
|---|---|
| Canonical repository | Not yet provisioned; the owner will supply the standalone URL |
| Product type | Standalone Avalonia desktop download manager |
| Root namespace | `HereticalSolutions.BeaverDamLoader` |
| Executable host | `src/HereticalSolutions.BeaverDamLoader.Desktop` |
| Runtime | `net10.0`, SDK `10.0.301`, `latestFeature` roll-forward |
| Transfer engine | `HereticalSolutions.Networking.FileTransfer` `0.1.0-alpha.1`, **package only** |
| Current status | Implemented and locally verified 2026-11-29: 518 tests green, four RID publications, both CI steps green inside the pinned image. Remote CI pending |
| Release ownership | This repository; publication, signing and releases require separate approval |

Read before working: `README.md`, `docs/01-product-design.md`,
`docs/02-implementation-specification.md`, `docs/03-approval-decisions.md`,
`docs/05-phase0-dependency-spike.md`, `docs/08-developer-guide.md`,
`docs/06-ci-and-packaging.md` and `docs/09-verification-record.md`.

## 2. Non-negotiable architecture

- **Consume the engine as a NuGet package.** Never add a project reference into
  `products/framework/`, never compile or link Framework source into this product, never commit
  a generated `.nupkg` or a machine-specific feed. `NuGet.config` maps `HereticalSolutions.*`
  exclusively to the ignored `artifacts/local-feed`, so a missing feed fails restore loudly
  instead of silently substituting a version or falling back to source.
- **`DownloadCoordinator` is the only service permitted to call `ITransferClient`** start,
  control or discovery operations. Views and view models never touch the client or catalog files.
- **Correlate snapshots before starting, never after.** The engine assigns job ids itself and may
  publish snapshots before `BeginAsync`/`ResumePersistedAsync` returns, because the client wires
  its publisher before dispatching the runner. Create and save the stable record, register a
  pending mapping keyed on the normalized absolute destination, and subscribe to the client —
  all before the start call. Resolve unknown runtime job ids through that mapping, cache
  `JobId ↔ DownloadId`, confirm on return, and retain terminal mappings until client rebuild or
  shutdown. An implementation that awaits the start call and only then subscribes is wrong.
- **Stable identity is product-owned.** `DownloadId` survives retry, resume and process restart.
  Engine job ids and snapshots are process-local and are never serialized as durable truth.
- **Restore eligibility belongs to the engine.** Use
  `CheckpointRestoreLogic.Evaluate` through `ICheckpointInspector`; never duplicate or invent
  restore rules in the product.
- **The chunk map is one custom drawing control**, not one UI element per chunk, and not a list,
  heat map or progress bar. Bound visible cells to 1024 with the exact priority
  `Failed > InFlight > Cancelled > Pending > Written`, keep the five semantic colour roles
  distinct, always pair colour with text, and keep a virtualized exact chunk list so aggregation
  never hides an individual chunk. Pure bucketing and aggregation logic lives in
  `ChunkCubeLayout`, which has **no Avalonia dependency**: the rendering control is a `Control`
  subclass whose static initializer latches the UI dispatcher, so touching it from a unit-test
  worker thread corrupts the headless UI session.
- **Persistence is versioned JSON with atomic replacement and a backup generation.**
  Same-directory UTF-8-no-BOM temp write, flush, then replace. Only a caller that has just proved
  a document valid may promote the previous generation to `.bak`, so a corrupt main file can
  never silently destroy the last known-good backup. No database without new approval.
- **Manual constructor injection.** `CommunityToolkit.Mvvm` for helpers, no general DI container,
  no `Pipboy.Avalonia.Fx`, no `ProDataGrid`, no SQLite, no Unity, no ImGui.NET, no unrelated
  Framework modules.
- **`PipboyTheme` is the sole base theme.** Product-owned semantic resources may be added in
  `Application.Resources` (the monospace stack and the five cube roles), because Pip-Boy 1.1.2
  does not expose a `PipboyFontFamilyMono` token even though its README documents one. Record
  such gaps in `docs/05-phase0-dependency-spike.md` rather than absorbing them silently.
- **Engine settings apply only through the idle gate.** Client-wide settings take effect when no
  job is queued, probing, downloading, paused, finalizing or verifying, and applying them must
  never dispose an active or paused runner.
- **One instance owns the catalog.** `DesktopComposition` takes a per-user `FileCatalogLock`
  **before** any catalog read or write, because two processes would each hold their own view of
  `downloads.json` and the last writer would silently discard the other's records. Mutual exclusion
  comes from holding an exclusive OS file handle, never from testing whether a lock file exists, so
  a crash cannot poison the lock permanently. Owner identity lives in a separate shared-mode file
  because an exclusively-locked file cannot also be read. A refused second instance shows
  `SecondInstanceWindow` and exits with code 2 having opened nothing; URL-forwarding IPC stays out
  of scope.
- **First-party packages are consumed from an ignored local feed, and package bytes are not
  reproducible.** NuGet stamps a randomly named OPC part into every `.nupkg`, so the same Framework
  revision packed on two machines yields different byte hashes and committed lock `contentHash`
  values cannot be honoured by a consumer that repacks (NU1403, an error `NoWarn` cannot suppress;
  `/p:Deterministic=true` and `/p:ContinuousIntegrationBuild=true` do not help). Therefore
  `eng/pack-framework-feed.sh` refuses to pack from a dirty Framework tree, verifies the produced
  packages against `packaging/first-party-provenance.json` — logical content digests that ignore
  the random part and entry timestamps and therefore *are* stable — and then refreshes the lock
  files with `dotnet restore --force-evaluate`. Do not "fix" NU1403 by dropping committed locks,
  committing `.nupkg` files, or switching to project references; all three are prohibited.
- **Never hardcode a developer path.** No `/SSD1`, `/home`, a Windows user directory, or any
  machine-specific location in source, scripts, config or docs. Data lives under the per-user
  OS application-data directory with `BeaverDamLoader` as the product segment;
  `BEAVER_DAMLOADER_DATA_ROOT` overrides it for isolation and tests redirect it entirely.
- **Platform APIs without shell-command concatenation.** Launching uses `ProcessStartInfo` with
  `ArgumentList`, so a path containing quotes, spaces or metacharacters cannot become a command.
- **Do not modify Framework source to make the UI easier.** If a genuine engine defect blocks
  approved behaviour, stop and report it with a reproduction.

## 3. Approved baseline and recorded deviations

The approved baseline is `net10.0` / SDK `10.0.301`, Avalonia `12.1.1`, `Pipboy.Avalonia`
`1.1.2`, `CommunityToolkit.Mvvm` `8.4.2`, engine `0.1.0-alpha.1`,
`Avalonia.Headless.NUnit` `12.1.1`, central package versions and committed lock files, no
floating versions. Baseline numbers are approved values, not a claim that restore succeeded —
prove restore first (Phase 0).

Two deviations were proven necessary and are recorded with evidence in
`docs/05-phase0-dependency-spike.md`:

1. **NUnit is `4.5.1`, not the Framework's `3.14.0`.** `Avalonia.Headless.NUnit` `12.1.1`
   requires NUnit `>= 4.5.1`; the approved headless pin and `3.14.0` cannot coexist (NU1605).
   The Framework-style stack shape is kept and this is test-only.
2. **The product supplies its own monospace resource.** Pip-Boy `1.1.2` does not ship the
   documented `PipboyFontFamilyMono` token.

Do not "fix" these back to the nominal baseline, and do not upgrade to a Pip-Boy beta to obtain
the missing token: floating and beta versions are prohibited. If a future baseline change removes
either deviation, update the spike record and the assertion that pins the gap.

## 4. Current commands and build contract

All commands run from this product root, resolve their own repository root, default the package
cache to `artifacts/nuget-packages/`, and disable .NET telemetry and the first-run logo.

```bash
eng/pack-framework-feed.sh [framework-root]   # pack + verify provenance + refresh locks (BD-05)
eng/verify.sh                                 # policy + locked restore + Release build + all tests
eng/verify.sh --quick                         # skip the real-core loopback category
eng/publish.sh <rid|all>                      # self-contained folders, archives, SHA256SUMS, manifest
eng/build-ci-image.sh                         # build the pinned image once per agent
eng/check-ci-image.sh                         # verify the immutable image/toolchain
eng/configure-package-feed-ci.sh --status     # report whether a private feed is needed
woodpecker-cli lint .woodpecker/validate.yaml
```

- `eng/verify.sh` runs `eng/check-sdk-policy.py`, restores locked, builds every project with
  `--warnaserror`, runs `eng/check-workflow.py`, executes the whole suite, then re-runs each
  category (`Unit`, `Integration`, `Ui`) so per-category totals are authoritative — the NUnit
  adapter does not reliably write `TestCategory` into TRX. Results land in
  `artifacts/test-results/`.
- `eng/publish.sh` restores the publish graph **once**. The host declares all four RIDs in
  `RuntimeIdentifiers`, so one restore emits a target for each and the committed lock files
  describe the complete graph; restoring per RID would replace `project.assets.json` with only
  that RID's target and break the later publications. Publication is an ordinary self-contained
  folder: no single-file, no trimming, no NativeAOT.
- Publication shape, measured rather than assumed: native assets flatten to the folder root
  (there is no `runtimes/` subtree), Windows carries ANGLE as `av_libglesv2.dll`, macOS carries
  `libAvaloniaNative.dylib`, and the managed windowing backends all ship together because
  `Avalonia.Desktop` selects one at startup. Only **native** assets are RID-specific, so
  `eng/inspect-publication.py` treats a foreign managed backend as normal and a foreign native
  binary as a failure.
- Provenance must not degrade silently: `eng/package-artifacts.py` fails outright when `CI` is
  set and the source commit is unresolvable, and records the reason in the manifest otherwise.
- `eng/verify.sh` runs `eng/package-provenance.py selftest`, which pins the digest normaliser.
  Relationship targets carry a leading slash, so a prefix test written against the entry name
  fails silently and the random part name leaks into the digest, making every pack look like a
  content change. That defect was found and is pinned by the self-test.
- Test categories: `Unit` for application logic, `Integration` for real-core loopback over a
  real socket and real files, `Ui` for headless shell and control tests. Automated tests never
  touch the public internet and never read or write a developer's real catalog: the loopback
  server is `LoopbackHttpServer` and every data root is a redirected temp directory.
- Headless UI tests run on a single process-wide UI thread owned by `HeadlessAppHost`. Do not
  reintroduce Avalonia's per-test `[AvaloniaTest]` session: it recreates the application on
  whichever thread NUnit dispatches, and Avalonia's thread-affinity check then throws
  nondeterministically. Any drain of Avalonia's real dispatcher must be guarded by
  `Dispatcher.UIThread.CheckAccess()`, because after any headless test the dispatcher belongs to
  the host thread rather than a NUnit worker.

## 5. Dependencies and licensing

- First-party product source is MIT, matching the Framework. Third-party code and binaries are
  not relicensed as MIT.
- Every version is centrally pinned in `Directory.Packages.props` with committed
  `packages.lock.json` per project. No floating versions.
- `THIRD_PARTY_NOTICES.md` and the generated `THIRD-PARTY-NOTICES.txt` inside each
  published folder record the **actual restored closure**, distinguishing shipped first-party,
  shipped third-party and test-only dependencies. Regenerate with
  `eng/package-artifacts.py`; do not hand-maintain version tables.
- No Authorization or custom-header persistence, no telemetry, no cloud synchronization. Logs are
  local and size-bounded, with no crash upload. Never claim that URL query strings are safe to
  share.

## 6. Testing, CI, and publication

- Product CI belongs in this repository under `.woodpecker/`; the superproject owns only
  cross-product integration.
- `.woodpecker/validate.yaml` uses the pinned prebuilt `heretical-beaver-damloader-ci:0.1.0`
  image with `pull: false`, labels `platform: linux/amd64`, `backend: docker`,
  `zone: local-checks`, and events `manual` and `cron`. Steps: `verify` →
  `eng/verify.sh`, then `build-executables` depending on `verify` → `eng/publish.sh all`. No
  step installs a toolchain. The image is built once per agent, never as a pipeline step.
- Immutable base, image, toolchain and Dockerfile provenance live in
  `packaging/ci-image.json`.
- Only optional repository-scoped **read-only** package-feed credentials may reach the pipeline,
  restricted to this image and these events. No registry-write, release, signing, deployment or
  Docker-socket access. `eng/configure-package-feed-ci.sh` materialises credentials only when
  actually required, writes them to an ignored mode-600 file, never prints them, never puts one
  in a URL, and performs no push.
- Lint with Woodpecker CLI `3.20.1` and validate the step graph with `eng/check-workflow.py`
  before any activation.
- CI leaves outputs in its workspace. Durable artifact hosting, download links, GitHub Releases,
  installers, signing and deployment are outside this release.
- Cross-publication from Linux is not evidence that a Windows or macOS executable launches.
  Target-OS smoke tests remain separate manual work; never mark an unexecuted OS or manual test
  as passed.
- Do not stage, commit, push, rebase, reset, merge, open a PR, register a submodule, activate or
  register a Woodpecker repository, trigger a remote pipeline, provision CI credentials, publish
  a package or artifact, sign an installer, or release anything without separate explicit owner
  authorization for that specific action. Authoring the reviewed scripts and workflow is
  required; activation and remote execution are separately gated.
- Stop after two unsuccessful attempts to fix the same failure and report the blocker with
  evidence rather than making speculative changes.

## 7. Documentation and completion

Update `README.md`, this file, the `docs/` guides and `docs/09-verification-record.md` when the
state they describe changes. Keep commands real: never document a script that does not exist,
and never present a successful build as functional verification.

Shipped XML documentation and runtime messages are for application consumers. Do not add
migration provenance, decision IDs, status vocabulary or implementation-phase narration to them;
that history belongs in `docs/`.

Before finishing a change:

1. Check this product's status separately from the Framework and the superproject.
2. Confirm no credentials, real user data, absolute dependency paths, generated packages, `bin`,
   `obj`, test results or unintended files are included.
3. Check documentation links and consistency against the approved decisions.
4. Inspect the diff and confirm it stays inside `products/beaver-damloader/`.
5. Verify command, persistence and chunk edge cases against the design, not merely that the
   build succeeded.
6. Report the exact executed totals and environment, and name every pending item.
