# Beaver DamLoader — Implementation Handoff Prompt

**Status:** approved implementation assignment  
**Design approval:** 2026-11-29  
**Current state:** documentation only; no application projects/source exist yet

Copy the prompt below into a new implementation session rooted at the Heretical Development workspace. The referenced documents are part of the task and must be read before implementation.

---

## Prompt

Implement the approved first release of **Beaver DamLoader**, a standalone Avalonia desktop download manager, in:

`products/beaver-damloader/`

Use the default/root namespace:

`HereticalSolutions.BeaverDamLoader`

Work iteratively and create the real projects, source, tests, and supporting documentation. Do not stop at advice, a skeleton, or a mock-only UI. Do not reopen approved product decisions unless a concrete technical blocker makes one impossible; in that case stop and report the evidence rather than silently choosing a different architecture.

### 1. Read first

Read and follow all applicable `AGENTS.md` files discovered in the workspace. In particular, respect the distinction between the superproject, the Framework product at `products/framework/`, and this new product.

Read these approved documents completely:

1. `products/beaver-damloader/README.md`
2. `products/beaver-damloader/docs/01-product-design.md`
3. `products/beaver-damloader/docs/02-implementation-specification.md`
4. `products/beaver-damloader/docs/03-approval-decisions.md`
5. `products/framework/modules/Networking.FileTransfer/README.md`

Inspect the current public contracts before coding, especially:

- `ITransferClient`
- `TransferRequest`
- `TransferSnapshot`
- `TransferCheckpoint` and `CheckpointChunkEntry`
- `PersistedTransferDescriptor`
- `FileTransferSettings`
- `ETransferStatus`, `EAcquisitionMode`, `EChunkState`, and `EChecksumType`
- `CheckpointStore`, `CheckpointJsonSerializer`, and `CheckpointRestoreLogic`

The legacy UI references below are interaction references only; do not import their source or dependencies:

- `Networking.File transfer.Unity/UI/Editor/ImGuiFileDownloaderContent.cs`
- `Networking.FileTransferV2.Unity/UI/Editor/FileTransferEditorWindow.cs`
- `Networking.FileTransferV2.Unity/UI/Editor/TransferFormatting.cs`

### 2. Approved baseline — do not substitute

| Item | Required baseline |
|---|---|
| Product | Standalone desktop application, independently buildable from `products/beaver-damloader/` |
| Operating systems | Windows, Linux, and macOS; claim each only after actual manual verification |
| Runtime | `net10.0`; SDK `10.0.301` with `latestFeature` roll-forward |
| UI | Avalonia `12.1.1`, Pipboy.Avalonia `1.1.2`, compiled bindings |
| MVVM | CommunityToolkit.Mvvm `8.4.2`, constructor injection, no general DI container |
| Transfer engine | `HereticalSolutions.Networking.FileTransfer` NuGet `0.1.0-alpha.1` |
| Catalog/settings | Versioned JSON through `System.Text.Json`; atomic writes and backup recovery |
| Startup | Manual resume by default; opt-in automatic resume of valid interrupted ranged downloads |
| Test stack | Framework-style NUnit stack plus Avalonia.Headless.NUnit `12.1.1` |
| Theme | Phosphor green default, amber option; no mandatory CRT/Fx effects |
| Initial scope | Focused release; no global queue, native notifications, throughput graph, or auth/header editor |

Use central package versions and committed lock files. Do not use floating versions. The package versions above are an approved baseline, not a claim that restore has already succeeded. Run the dependency spike first. If a baseline is incompatible, stop and report the exact restore/build evidence.

Consume FileTransfer as a NuGet package. Its Interfaces and Logging.Interfaces dependencies may arrive transitively. Do **not**:

- Add direct project references into `products/framework/`.
- Compile/link Framework source files into the product.
- Commit generated `.nupkg` files or a machine-specific local feed.
- Hardcode `/SSD1`, `/home`, a Windows user directory, or another developer path.

If the required first-party package is unavailable from an approved configured feed, pack the exact local Framework revision into an explicitly configured ignored local feed using the Framework's documented workflow. Prove the clean package-consumer path and document the actual commands. Never silently switch to source/project references.

### 3. Required project shape

Create the approved structure from `02-implementation-specification.md`, including:

- `HereticalSolutions.BeaverDamLoader` — Avalonia application, models, services, view models, views, controls, and resources.
- `HereticalSolutions.BeaverDamLoader.Desktop` — minimal executable host/composition root.
- `HereticalSolutions.BeaverDamLoader.Tests` — application unit tests, real-core loopback integration tests, and headless UI tests with clear categories.
- `BeaverDamLoader.slnx`, `global.json`, `Directory.Packages.props`, package locks, appropriate ignore rules, and non-machine-specific NuGet configuration.
- `eng/` with real verify/publish/CI-support scripts. This folder is mandatory.
- `.woodpecker/validate.yaml`, `packaging/ci/Dockerfile`, and `packaging/ci-image.json` following the Framework's pinned local-checks CI pattern.
- Ignored `artifacts/` outputs for test results, RID-specific published executables, archives, checksums, and build manifests.
- Product `AGENTS.md` once actual build/test/run/CI commands exist; keep it accurate.

Do not add Pipboy.Avalonia.Fx, ProDataGrid, SQLite, Unity, ImGui.NET, a general DI container, or unrelated Framework modules.

### 4. Required user-facing functionality

Implement the complete focused release:

#### Persistent catalog

- Show all retained downloads at startup, including completed and failed entries.
- Never expire or automatically clear history.
- Give each catalog entry a stable application `DownloadId` that survives retry, resume, and process restart.
- Treat runtime engine job IDs as replaceable process-local state.
- Search by name/URL/destination/status; filter by All, Active, Paused, Completed, Failed, and Missing; sort by recent update, name, progress, size, and creation date.
- Preserve stable row view models during updates.

#### New downloads

- URL, destination folder, filename, optional expected checksum, checksum algorithm (SHA-256 default), and stream-fallback option.
- Accept only absolute HTTP(S) URLs for the built-in engine.
- Suggest a safe filename from the URL, sanitize invalid filename characters, and fall back to `download.bin`.
- Do not touch the destination before validation.
- Never silently overwrite. Suggest `name (1).ext`-style safe names; require exact-path confirmation for explicit overwrite.
- Prevent duplicate active operations to the same normalized full destination, conservatively using case-insensitive comparison to match the engine.

#### Transfer controls

- Multiple simultaneous engine jobs, with configured channels per job.
- Pause a live downloading job.
- Resume a live paused job with `ResumeAsync`.
- Resume a valid persisted item with `ResumePersistedAsync`.
- Retry/restart failed, interrupted, cancelled, or missing items according to their actual resume capability.
- Cancel with separate `keep partial` and `delete partial` actions.
- Serialize conflicting commands per item, await acknowledgements, and reconcile false/exception results rather than displaying false success.
- No automatic terminal-job retry loop and no persistent global queue.

#### History and artifact actions

- `Remove from history` removes only an inactive catalog entry and preserves files/checkpoints.
- `Clear history` removes all inactive entries after confirmation, preserves active/paused entries, and never deletes files.
- `Delete local artifacts` is a separate exact-path-confirmed operation for an inactive item. Only delete the specific destination and derived `.ftxmeta`/temporary artifacts; never recursively delete directories.
- Paused jobs count as active and cannot be removed/deleted through inactive-only actions.
- Distinguish deliberate cancel/delete from unexpected file loss.
- `Open file` only for a completed present file; `Open containing folder` only for an existing parent; `Copy URL` for any sourced item.

#### Reconciliation and recovery

- On startup, manual refresh, stale selection, terminal transitions, and before resume/retry/delete, inspect destination existence/length and checkpoint state.
- Use `CheckpointRestoreLogic.Evaluate` for restore eligibility; do not duplicate/invent restore rules.
- Distinguish missing file, no checkpoint, unreadable/unsupported checkpoint, inconsistent checkpoint/file, deliberately deleted data, and non-resumable Stream transfers.
- Keep records when artifacts disappear or are corrupt.
- Implement explicit non-recursive checkpoint import from a user-selected folder via `DiscoverPersisted`; merge existing identities without duplicates and summarize skipped/corrupt discoveries.
- Do not add recursive disk scans, background whole-drive discovery, or partial-download relinking.

#### Progress and chunks

- Correctly present KnownSize, RangeDiscovery, and Stream acquisition modes.
- Determinate progress only for nonnegative known progress; indeterminate display and byte count otherwise.
- Show current sliding-window speed and ETA only when meaningful.
- Show live immutable-snapshot chunk states: Pending, InFlight, Written, Failed, Cancelled.
- For offline checkpoints, show only Written versus Pending; never fabricate live in-flight states.
- Stream mode gets an explicit sequential/non-resumable view, not a fake chunk map.
- Completed items state that the checkpoint was retired; do not synthesize an all-written checkpoint map.

The colored cube visualization from the Dear ImGui UI is **mandatory**, not optional. Show it in both the compact overview and full Chunks tab. Implement it as one custom Avalonia drawing control, not one UI control per chunk. Draw visible filled blocks/cubes with narrow gaps and restrained borders/highlights:

- Pending: muted slate-blue, based on legacy RGB `(0.30, 0.38, 0.48)`.
- InFlight: amber/yellow, based on legacy RGB `(0.95, 0.72, 0.20)`.
- Written: phosphor green, based on legacy RGB `(0.30, 0.85, 0.45)`.
- Failed: red, based on legacy RGB `(0.95, 0.30, 0.30)`.
- Cancelled: dimmed gray, based on legacy RGB `(0.40, 0.40, 0.40)`.

Expose semantic theme resources, preserve these five distinct color roles, and show a matching color-coded cube legend with text. Do not replace the grid with a list, monochromatic heat map, or generic progress bar.

Bound large maps to the approved design target of up to 1024 visible cubes/buckets, using the exact priority:

`Failed > InFlight > Cancelled > Pending > Written`

Show cube/bucket index/byte intervals on hover/focus and exact per-state counts. Label aggregation. Provide a virtualized exact chunk list with index, inclusive byte range, length, state, and state filter so aggregation never prevents inspection of individual chunks. Avoid per-frame polling and unrelated row rebuilds.

#### Settings and theme

- Persist default download directory, startup resume policy, theme color, selected filter, and sort preference.
- Expose and validate all supported `FileTransferSettings` fields listed in the specification: chunk size, channels, I/O buffer, retries, retry-delay cap, connect timeout, stream fallback, checkpoint writes/interval, User-Agent, and checksum default.
- Default engine values should come from `FileTransferSettings` where possible.
- Warn clearly when disabling checkpoints destroys restart-resume capability.
- Do not add a whole-body timeout setting.
- Apply client-wide engine settings only when no job is queued, probing, downloading, paused, finalizing, or verifying. Support apply-when-idle/restart semantics without disposing active or paused runners.
- Use `PipboyTheme` as the sole base theme and Pipboy dynamic resources. Include textual labels/patterns and visible keyboard focus; color alone is insufficient.

### 5. Critical core-integration requirements

These are mandatory review points, not optional improvements.

#### Early snapshot correlation

`TransferClient` assigns job IDs, and `BeginAsync`/`ResumePersistedAsync` may publish snapshots before returning the ID.

Before calling either start method:

1. Create/save the stable catalog record.
2. Register a pending-start mapping by normalized absolute destination.
3. Reject duplicate pending/active destinations.

Subscribe to the client before starting. Forward events to the UI dispatcher. Resolve unknown runtime job IDs through the pending destination mapping, then cache `runtime JobId ↔ stable DownloadId`. Confirm on method return. On a thrown start/probe error, update that same stable record and clean up only the pending registration. Retain terminal mappings until client rebuild/shutdown so late snapshots cannot become orphans.

An implementation that awaits `BeginAsync` and only then subscribes or maps the job is incorrect.

#### Snapshot threading and persistence

- Engine events arrive on thread-pool threads; marshal before touching UI state.
- Coalesce high-frequency progress by stable download ID, but never drop lifecycle, terminal, or error transitions.
- Update observable collections only on the UI thread.
- Keep immutable snapshots as live chunk-map input.
- Persist record creation, lifecycle transitions, pause/cancel/failure/completion, import/removal/delete, and graceful shutdown immediately.
- Coalesce ordinary progress catalog writes to at most once per five seconds; never write catalog JSON for every 250 ms snapshot.

#### Shutdown and restart

- Coordinate window close so process teardown cannot bypass catalog save/client disposal.
- Show a short saving-state indication and avoid blocking the UI thread while disposing.
- Engine shutdown aborts runners and flushes resumable checkpoints; do not relabel this as user pause.
- At next startup, mark previously live records as product-owned `Interrupted` and reconcile before allowing optional auto-resume.
- Auto-resume only valid interrupted ranged items when the user opted in. Never auto-resume Stream, missing-file, unreadable-checkpoint, or inconsistent items.
- Acquire a per-user single-instance/catalog lock and show a controlled second-instance message. URL forwarding IPC is out of scope.

### 6. Persistence requirements

Use per-user OS application-data/local-application-data directories with `BeaverDamLoader` as the product segment. Tests must redirect these roots and never touch real user state.

Implement:

- `downloads.json` and `settings.json` with explicit schema versions and DTO validation.
- Same-directory UTF-8-no-BOM temporary writes, flush, and replacement.
- A previous-valid `downloads.json.bak` recovery generation.
- Serialized writes and controlled startup recovery from backup.
- Unknown-field tolerance and explicit unsupported-schema handling.
- Preservation of corrupt evidence; never silently delete/overwrite both main and backup catalog data.
- Product records containing the fields in the specification, including source/destination, timestamps, last-known lifecycle/mode/progress/chunks, checksum request, stream fallback, latest error, attempt count, and artifact disposition.
- No runtime job/snapshot/in-flight state serialized as durable truth.
- No Authorization/custom-header persistence, telemetry, or cloud synchronization.

Keep catalog storage behind an interface, but do not add a database without new approval.

### 7. Executable build and Woodpecker CI

Create and verify the product-local build/CI configuration; do not omit `eng/` or treat compilation as only a developer-machine command.

Required scripts:

- `eng/verify.sh`: product-root-independent locked restore, Release build, all tests, and TRX results under `artifacts/test-results/`.
- `eng/publish.sh <rid|all>`: actual `HereticalSolutions.BeaverDamLoader.Desktop` self-contained Release publication for one or all required RIDs. `all` processes RIDs sequentially.
- `eng/check-sdk-policy.py` and `eng/check-workflow.py`: enforce SDK/image consistency and acyclic valid Woodpecker step references.
- `eng/build-ci-image.sh` and `eng/check-ci-image.sh`: build once per agent, then verify the immutable product image/toolchain. Do not build the image as a pipeline step.
- `eng/configure-package-feed-ci.sh`: generate ignored read-only private-feed credentials only when required; never print tokens or commit them.

Follow the Framework conventions: scripts resolve their own repository root, use strict Bash settings, use `artifacts/nuget-packages/` as the default package cache, and disable .NET telemetry/logo. Restore the complete locked publish target graph without floating versions.

Publish actual self-contained executable folders for:

- `win-x64` → `artifacts/publish/win-x64/`, including the `.exe`.
- `linux-x64` → `artifacts/publish/linux-x64/`.
- `osx-x64` → `artifacts/publish/osx-x64/`.
- `osx-arm64` → `artifacts/publish/osx-arm64/`.

Create a Windows ZIP and Unix `.tar.gz` bundles under `artifacts/packages/`, preserving Unix executable bits. Generate `SHA256SUMS` and a JSON manifest with source commit, product/dependency versions, RID, filename, byte length, and SHA-256. Inspect every archive for the actual host executable, application assembly, Avalonia/Pipboy dependencies, native assets, and notices. Use ordinary non-AOT folder publication; do not introduce single-file, trimming, or NativeAOT assumptions.

Create `.woodpecker/validate.yaml` with:

- `manual` and `cron` events.
- Labels `platform: linux/amd64`, `backend: docker`, `zone: local-checks`.
- The product's pinned prebuilt `heretical-beaver-damloader-ci:0.1.0` image with `pull: false`, exact .NET SDK `10.0.301` and Python preinstalled; no SDK/Python installation during steps.
- `verify` → `eng/verify.sh`.
- `build-executables` depending on `verify` → `eng/publish.sh all`.
- Only optional repository-scoped read-only package-feed credentials restricted to this image/events. No registry-write, release, signing, deployment, or Docker-socket access.

Keep the immutable base/image/toolchain/Dockerfile provenance in `packaging/ci-image.json`; use product-specific configuration rather than Framework paths. Lint with Woodpecker CLI `3.20.1`, check the step graph, verify the cached image, run the local scripts, and inspect outputs. Cross-publication from Linux is not evidence that Windows/macOS executables launch; retain the target-OS smoke tests.

The owner will provide the standalone repository URL. Do not invent it, register a submodule, activate Woodpecker, or claim a remote CI result before repository provisioning and execution authorization. Once provisioned and authorized, run the reviewed workflow, verify both steps and all artifacts, and record the actual pipeline/commit/results. CI leaves outputs in its workspace; durable artifact hosting, download links, GitHub Releases, installers, signing, and deployment are outside this release task.

### 8. Architecture and safety constraints

- `DownloadCoordinator` is the only product service permitted to invoke `ITransferClient` control/start/discovery operations.
- Put checkpoint loading/restore inspection behind `ICheckpointInspector` using the public Framework primitives.
- Abstract file/folder pickers, confirmation/error dialogs, launcher, clipboard, filesystem/data-root access where needed, and UI dispatch for deterministic tests.
- Views do not perform catalog I/O or transfer orchestration.
- Avoid `async void` except genuine UI event handlers with complete exception handling. Do not fire-and-forget engine commands.
- Preserve full copyable job errors; use concise user-facing summaries plus diagnostic context.
- Logs are local and size-bounded. No crash upload. Do not claim that URL query strings are safe to share.
- Use platform APIs without shell-command concatenation.
- Keep changes scoped to `products/beaver-damloader/`; do not modify Framework source to make the UI easier. If a genuine engine defect blocks the approved behavior, stop and report it with a reproduction.

### 9. Execution order and gates

#### Phase 0 — prove dependencies

Create the product build configuration and a minimal Desktop/UI host. Restore locked dependencies, display PipboyTheme, construct/dispose TransferClient, and run one real loopback transfer through the NuGet package.

Do not proceed into broad implementation until this spike builds and the package path is proven. Record the actual commands/results in the documentation.

#### Phase 1 — domain and persistence

Implement records, settings, repositories, recovery, formatting, filename/path validation, presentation-state derivation, command-availability logic, and unit tests. Cover the full artifact/resume matrix before adding UI complexity.

#### Phase 2 — coordinator and integration

Implement client composition, early-snapshot race handling, dispatch/coalescing, controls, retry, shutdown, checkpoint inspection, import, and real-core loopback tests. Prove restart resume changes runtime job ID without changing stable DownloadId.

#### Phase 3 — operational UI

Implement the 1280×800 default / 900×600 minimum responsive shell, filter rail, list, details tabs, dialogs, settings, theme selection, notifications, and safe action confirmations. Use the approved product-design wireframe and behavior.

#### Phase 4 — chunk inspector and recovery polish

Implement the bounded drawing control, exact virtualized chunk list, all offline/live/empty/stream/completed states, orphan-import UI, and large-map/rapid-update tests.

#### Phase 5 — executable CI, verification, and documentation

Implement and run `eng/verify.sh` and `eng/publish.sh all`, the CI image checks, workflow graph validation, and Woodpecker CLI lint. Inspect all four RID bundles and archives/checksums. After the owner provides/activates the repository and authorizes CI execution, run the reviewed Woodpecker `validate` workflow and record the actual pipeline/commit/artifacts; otherwise report remote CI as pending with the exact prerequisite.

Run clean restore, Release builds, all product tests, real-core integration tests, and headless UI tests. Run affected Framework package/consumer verification without unrelated migration work. Record exact executed totals and environment.

Add/update:

- Product README with actual build/run/test/publish commands.
- Product `AGENTS.md` with maintained project/build/test/executable-publication/CI guidance.
- CI documentation covering the `eng/` entry points, pinned image setup, workflow lint/execution, artifact contents/locations, read-only feed credentials, and the distinction between local publishing and an actual Woodpecker pass.
- User documentation covering catalog, status meanings, resume, cancellation, deletion, checksum, and startup behavior.
- Developer documentation reflecting actual architecture and package/local-feed workflow.
- Third-party notices/license records for the actual restored runtime/test dependency closure, including Pipboy.Avalonia and Avalonia; distinguish test-only dependencies.
- A verification record with actual evidence and explicit unexecuted/manual items.

Run the manual Windows/Linux/macOS visual/platform matrix where the host/environment permits. Never mark an unexecuted OS/manual test as passed. If a manual target cannot be exercised, report it as pending with the exact reason.

### 10. Required test evidence

At minimum, execute tests covering:

- JSON round-trips, schema/unknown fields, atomic-write failures, backup recovery, and redirected test data roots.
- Stable IDs across retry/restart and early-snapshot correlation, including start/probe failure.
- Destination normalization, collision naming, duplicate prevention, and overwrite confirmation policy.
- Every presentation/artifact/resume rule, including deliberate deletion versus unexpected missing file.
- Snapshot coalescing that preserves terminal/error transitions.
- Colored cube rendering: semantic palette mapping for all five states, filled-block/grid geometry, aggregation boundaries, state priority/counts, legend and hover/focus projection, exact-list projection, empty/huge maps, and offline maps.
- All four RID publications, actual native host executables/dependencies/notices in archives, Unix executable bits, archive manifests, and SHA-256 verification.
- Woodpecker graph/lint/image checks and, once the owner-provided repository is active and execution is authorized, an actual `validate` pipeline producing every executable artifact.
- Settings validation and the fully idle application gate.
- Real-core KnownSize, RangeDiscovery, Stream, pause/resume, restart resume, failed resume, both cancel modes, checksum success/mismatch, missing/corrupt/inconsistent artifacts, orphan import, existing destinations, and graceful shutdown.
- Headless startup, new-download validation, selection/filter/sort updates, state-specific commands, all details/chunk modes, destructive confirmation text, settings warnings, keyboard operation, and rapid/early snapshots.

Automated tests must not use the public internet or a developer's real download/catalog directories.

### 11. Git, publication, and completion boundaries

Do not stage, commit, push, rebase, reset, merge, create a PR, add submodules, activate/register Woodpecker repositories, trigger remote pipelines, provision CI credentials, publish packages/artifacts, sign installers, or release anything without separate explicit owner authorization for that action. Creating the reviewed product-local scripts/workflow is required; activation and remote execution are separately gated.

Do not add migration provenance/status vocabulary to shipped XML documentation or runtime messages. Keep product documentation truthful about what is implemented and verified.

Before the final report:

1. Inspect status and diff for this product separately from Framework/superproject state.
2. Confirm no credentials, real user data, absolute dependency paths, generated packages, `bin`, `obj`, test results, or unintended files are included.
3. Check documentation links and consistency with the approved decisions.
4. Inspect command/state/persistence/chunk edge cases against the design rather than merely reporting a successful build.

Finish with a concise report containing:

- Created/changed project and document paths.
- Actual dependency/local-feed resolution.
- Implemented features and architecture summary.
- Exact build/test commands and executed pass/fail/skip totals.
- Manual OS/visual checks actually performed and those still pending.
- Any limitations/blockers.
- `git status` scope and confirmation that no unauthorized Git/publication action occurred.

The approved specification's acceptance checklist is the release bar. If environment limitations prevent full completion, deliver the verified work and clearly identify the remaining acceptance items rather than claiming completion.
