# Beaver DamLoader — Technical Implementation Specification

**Document status:** approved for implementation  
**Approval date:** 2026-11-29  
**Implementation status:** no projects or application source have been created

This document defines the approved implementation task. Names and paths here are design targets, not claims that files already exist.

## 1. Architectural boundary

Beaver DamLoader is a consumer of `Networking.FileTransfer`, not a fork of it. The initial implementation must not require changes to framework transfer behavior.

### Product responsibilities

- Persistent catalog and stable application download IDs.
- Download history, settings, UI state, and user intent.
- Mapping stable download IDs to process-local engine job IDs.
- Snapshot marshalling, coalescing, presentation models, and command availability.
- File existence/length and checkpoint inspection for offline status.
- Destination collision and destructive-action confirmation policy.
- Import of checkpoint descriptors into the catalog.
- Application lifecycle, diagnostics, formatting, and Avalonia presentation.

### Framework responsibilities

- HTTP(S) probing and acquisition-mode selection.
- Parallel chunk scheduling, streaming fallback, retry classification, and backoff.
- Positional file writes, final trimming, and flush behavior.
- Pause/resume/cancel command processing.
- `.ftxmeta` serialization, atomic checkpoint writes, discovery, and restore validation.
- Immutable runtime snapshots and sliding-window speed.
- Optional whole-file checksum verification.

### Important engine facts driving this design

- `TransferClient` creates runtime job IDs. A resumed persisted transfer receives a new ID.
- `BeginAsync` can publish queued/probing/failed snapshots before it returns the runtime job ID.
- Snapshot events are raised on thread-pool threads.
- `TransferClient` settings are client-wide and must not be replaced by disposing a client with active or paused jobs.
- `DiscoverPersisted` scans one directory non-recursively and exposes only resumable work.
- Stream transfers have no checkpoint and cannot be resumed.
- Failed ranged jobs keep partial data and checkpoint information.
- Completed jobs delete their checkpoint; the application catalog is therefore the only completed-download history.
- A checksum mismatch deletes the destination file and produces a failed job; the UI must not report that the file remains available.
- Runtime snapshots expose chunk states; checkpoints expose inclusive ranges plus a written flag.

## 2. Approved technology and dependency baseline

| Dependency / choice | Approved baseline | Reason |
|---|---|---|
| Application TFM | `net10.0` | Pipboy.Avalonia `1.0.0` and `1.1.2` both target `net10.0` |
| SDK | `10.0.301`, `latestFeature` roll-forward | Aligns with the Framework product's current SDK selection |
| Avalonia | `12.1.1` | Matches the Pipboy `1.1.2` sample's application baseline; theme itself references Avalonia `12.0.1` |
| Pipboy.Avalonia | `1.1.2` | Latest stable NuGet release observed during research; avoids tracking moving `main` |
| Pipboy.Avalonia.Fx | Excluded from the initial release | Avoids unnecessary effects/native surface; add only with an approved visual feature |
| MVVM helpers | CommunityToolkit.Mvvm `8.4.2` | Standard observable objects and commands without using the Framework's string-keyed MVVM abstraction |
| Catalog/settings serialization | `System.Text.Json` | BCL-only, versionable DTOs, no native database dependency |
| Tests | Existing Framework-style NUnit/test SDK stack | Consistency with the transferred module |
| Headless UI tests | Avalonia.Headless.NUnit `12.1.1` | Same Avalonia train as the application |
| FileTransfer package | `0.1.0-alpha.1` | Current transferred package version |

The approved target operating systems are Windows, Linux, and macOS. Mobile and browser hosts are excluded. A target OS is support-claimable only after its manual verification pass.

All package versions must be centrally pinned and locked when implementation begins. The research above is not a restore/build claim. Any version incompatibility discovered by the initial dependency spike must be resolved explicitly and recorded, not handled by floating versions.

### Framework consumption

The approved standalone-product approach (BD-05) is a pinned NuGet reference to `HereticalSolutions.Networking.FileTransfer` `0.1.0-alpha.1`; its Interfaces and Logging.Interfaces dependencies arrive transitively. No direct source inclusion, sibling `ProjectReference`, or absolute machine path is permitted.

When the first-party package is unavailable from an approved remote feed, local development uses an explicitly configured local NuGet feed populated by packing the exact Framework revision. Generated packages and feeds are ignored artifacts, not committed product content. The implementation must document the exact local-pack/feed commands and prove a clean package consumer rather than silently falling back to source references.

## 3. Approved repository and project structure

```text
products/beaver-damloader/
├── README.md
├── AGENTS.md                         # product build/test rules once implementation exists
├── BeaverDamLoader.slnx
├── global.json
├── Directory.Packages.props
├── NuGet.config                     # explicit package feeds; credentials supplied separately
├── .woodpecker/
│   └── validate.yaml               # verify + publish every executable RID
├── eng/
│   ├── verify.sh                   # locked restore, Release build, and all tests
│   ├── publish.sh                  # one or all RID-specific executable bundles
│   ├── check-sdk-policy.py
│   ├── check-workflow.py
│   ├── build-ci-image.sh           # one-time agent image build, never a pipeline step
│   ├── check-ci-image.sh
│   └── configure-package-feed-ci.sh # ignored read-only feed credentials when required
├── packaging/
│   ├── ci/
│   │   └── Dockerfile
│   └── ci-image.json               # immutable image/toolchain provenance
├── artifacts/                      # ignored packages, test results, publish, archives
├── docs/
│   ├── 01-product-design.md
│   ├── 02-implementation-specification.md
│   ├── 03-approval-decisions.md
│   └── 04-implementation-handoff.md
├── src/
│   ├── HereticalSolutions.BeaverDamLoader/
│   │   ├── HereticalSolutions.BeaverDamLoader.csproj
│   │   ├── App.axaml[.cs]
│   │   ├── Controls/
│   │   ├── Converters/
│   │   ├── Models/
│   │   ├── Services/
│   │   ├── ViewModels/
│   │   └── Views/
│   └── HereticalSolutions.BeaverDamLoader.Desktop/
│       ├── HereticalSolutions.BeaverDamLoader.Desktop.csproj
│       ├── Program.cs
│       └── app.manifest              # Windows metadata where applicable
└── tests/
    └── HereticalSolutions.BeaverDamLoader.Tests/
        ├── HereticalSolutions.BeaverDamLoader.Tests.csproj
        ├── Application/
        ├── Integration/
        └── Ui/
```

The main project contains the Avalonia application, view models, application services, and views. The Desktop project is the small executable host. The test project covers engine-free application tests, loopback integration tests, and headless UI tests with explicit categories. Split test projects later only if Avalonia headless session requirements make a shared project unreliable.

No DI container is required. Constructor injection and a small explicit composition root are sufficient. The application must not reference Unity, ImGui.NET, legacy V1 transfer code, or source files linked from another repository.

## 4. Application model

### 4.1 `DownloadRecord`

One record represents one user-visible download across retries and process lifetimes.

| Field | Persistence / purpose |
|---|---|
| `DownloadId` | Stable GUID generated by the application; primary key |
| `SourceUrl` | Original absolute HTTP(S) URL |
| `DestinationPath` | Normalized absolute destination file path |
| `DisplayName` | Filename or user-safe display override; initially derived from destination |
| `CreatedUtc` | Catalog creation time |
| `UpdatedUtc` | Latest meaningful catalog update |
| `CompletedUtc` | Nullable completion time |
| `LastKnownLifecycle` | Application/core lifecycle value used before reconciliation |
| `LastKnownMode` | Nullable acquisition mode |
| `TotalBytes` | Last known total, `-1` when unknown |
| `BytesDownloaded` | Last known written/received byte count; informational only |
| `ChunksTotal` / `ChunksWritten` | Last known counters for list/detail presentation |
| `Resumable` | Last known engine capability; revalidated against checkpoint/mode |
| `ExpectedChecksum` | Optional expected whole-file checksum; not a credential |
| `ChecksumType` | MD5, SHA-1, SHA-256, or None |
| `AllowStreamFallback` | Original request preference for fresh starts |
| `LastError` | Latest terminal or operation error; nullable |
| `AttemptCount` | Number of fresh/resumed engine starts associated with the record |
| `ArtifactDisposition` | Distinguishes expected, user-deleted, and cancel-deleted artifacts from unexpected loss |

Runtime-only state is not serialized as if durable:

- Current engine `JobId`.
- Latest immutable `TransferSnapshot`.
- Outstanding command flags.
- Live speed and ETA history.
- Exact live `InFlight` state after the process has ended.

`LastKnownLifecycle=Completed` does not by itself prove file integrity or existence. Likewise, a stored byte count never overrides checkpoint restore rules.

### 4.2 Application lifecycle values

Use core `ETransferStatus` values where applicable and a product-owned `Interrupted` value for records that were live when the previous process ended. Do not modify the framework enum.

Presentation state is a separate derived model, for example:

- `DisplayStatus` — user-facing primary label/category.
- `ArtifactHealth` — present, missing, deleted by user, inconsistent, checkpoint unreadable, unknown.
- `ResumeCapability` — live resume, persisted resume, fresh restart only, not applicable.
- `ResumeBlockReason` — human-readable reason from restore evaluation or inspection.

This separation keeps filters, command availability, and error explanations consistent.

### 4.3 Settings records

`AppSettings` contains application/UI preferences and a serializable copy of all supported `FileTransferSettings` fields. Conversion to/from the engine type is explicit and validated. Settings defaults come from a fresh `FileTransferSettings` instance wherever possible so the product does not drift from engine defaults.

Window geometry may be persisted only after normalizing it against current displays. It is not required for initial acceptance.

## 5. Persistence design

### 5.1 Per-user locations

Resolve directories using `Environment.SpecialFolder.ApplicationData` and `LocalApplicationData`, with `BeaverDamLoader` as the product segment:

- **Catalog and settings:** application-data directory.
- **Diagnostics:** local application-data directory.
- **Default downloads:** the OS user Downloads directory when it can be resolved; otherwise a documented user-selected folder.

Support an internal/test-only way to redirect the application-data root so tests never touch a developer's real catalog. No hardcoded `/home`, `/SSD1`, or Windows user path may enter source or configuration.

### 5.2 Files

- `downloads.json` — versioned catalog.
- `settings.json` — versioned application and engine settings.
- `downloads.json.tmp` / `settings.json.tmp` — same-directory write temporary files.
- `downloads.json.bak` — previous valid catalog generation for recovery.
- Engine-owned `<destination>.ftxmeta` and `.ftxmeta.tmp` remain beside the destination and are never treated as the completed-download catalog.

### 5.3 Write policy

- Serialize writes through one catalog/settings writer.
- Write UTF-8 without BOM to a temporary file, flush, then replace the destination.
- Before replacing a valid catalog, preserve its previous valid generation as backup.
- Persist immediately on record creation, lifecycle transitions, pause/cancel/failure/completion, deletion/removal, import, and graceful shutdown.
- Coalesce routine progress persistence to at most once every five seconds per dirty catalog; the engine checkpoint remains authoritative between catalog writes.
- Never rewrite `downloads.json` for every 250 ms snapshot.
- Use invariant machine-readable DTO formats; formatting belongs in the UI.

### 5.4 Read and recovery policy

- Unknown JSON fields are ignored for forward compatibility.
- Missing required fields or unsupported schema versions produce a controlled recoverable error, not an unhandled startup crash.
- If the main catalog is unreadable, attempt the backup and inform the user which source was restored.
- Preserve corrupt source files for diagnosis; never silently delete or overwrite both the main and backup copies.
- A missing catalog means an empty catalog. A missing destination or checkpoint does not delete the corresponding catalog record.

### 5.5 Why JSON rather than SQLite

The initial catalog is a small, single-process document with simple filters and no relational queries. JSON avoids native/runtime database dependencies and is easy to inspect and recover. Repository interfaces hide the storage choice. SQLite is a later migration only if measured catalog size, query, or concurrent-write requirements justify it; it is not part of the initial design.

## 6. Core integration services

### 6.1 `DownloadCoordinator`

The coordinator is the only application service allowed to call `ITransferClient` operations.

Approved operations:

- Start a new download.
- Pause/resume a live item.
- Resume a persisted item.
- Retry/restart an item using its artifact capability.
- Cancel with explicit keep/delete semantics.
- Reconcile catalog records.
- Import persisted descriptors.
- Apply engine settings when idle.
- Shut down cleanly.

It owns or controls the `TransferClient` lifetime, subscribes once to `SnapshotChanged`, maintains `DownloadId ↔ runtime JobId` mappings, and exposes UI-safe state changes. View models never create runners or manipulate checkpoint contents directly.

### 6.2 Early-snapshot correlation

A pending-start mapping by normalized absolute destination must be registered **before** calling `BeginAsync` or `ResumePersistedAsync`.

Reason: the engine generates the job ID internally and can emit snapshots before the start method returns that ID. The snapshot contains destination and URL but no application correlation token.

Algorithm:

1. Create the stable `DownloadRecord` and pending registration keyed by full destination.
2. Reject a duplicate pending/active destination before calling the engine.
3. Forward snapshots onto the UI dispatcher.
4. For an unknown runtime job ID, resolve the pending record by destination and then cache the runtime-job mapping.
5. Confirm the mapping when the start method returns; if it throws, preserve snapshots/error on that same stable record and clean up only the pending registration.
6. Keep terminal job mappings until client rebuild/shutdown so late queued snapshots cannot become orphan catalog entries.

A simple `await BeginAsync(...); then subscribe/map` implementation is explicitly incorrect and must be rejected in review.

### 6.3 Snapshot delivery and UI updates

- Forward engine events using Avalonia's UI dispatcher or an injected dispatcher abstraction.
- Coalesce by stable download ID so a busy job updates one observable row, not an unbounded event queue.
- Lifecycle/error events are never dropped; a coalescer must immediately flush terminal and transition states.
- Update `ObservableCollection` instances only on the UI thread.
- Keep immutable snapshots as the runtime source for live chunk maps.
- Show live data at the engine's approximately 250 ms cadence; avoid additional per-frame UI polling.
- Apply selection, sorting, and filtering without replacing stable row view models unnecessarily.

### 6.4 Command serialization

Serialize control operations per download record. While pause/resume/cancel/retry is outstanding:

- Disable conflicting commands for that row.
- Preserve and display the last valid snapshot.
- Await the acknowledged engine result.
- Reconcile on false/exception and surface a readable error.
- Never assume a requested state is the actual state before a snapshot/acknowledgement confirms it.

Global client settings application and shutdown are serialized against all job starts and controls.

### 6.5 Retry strategy

Retry is a user-visible coordinator operation, not a call to `ResumeAsync` on a terminal runner:

1. Reconcile destination and checkpoint.
2. If a live paused runner exists, use `ResumeAsync`.
3. Otherwise, if a valid checkpoint and destination pass restore evaluation, create a `PersistedTransferDescriptor` and call `ResumePersistedAsync`.
4. Otherwise offer/require a fresh start through `BeginAsync` after existing-file confirmation.
5. Reuse the same stable `DownloadId`, increment `AttemptCount`, clear obsolete runtime-only state, and accept the newly assigned engine job ID.

No automatic whole-job restart loop is included; the engine already handles its defined per-chunk retries.

## 7. Checkpoint inspection and reconciliation

### 7.1 Inspection seam

Use the public `CheckpointStore`, `CheckpointJsonSerializer`, `CheckpointRestoreLogic`, and `ICheckpointStore` seams from the framework package behind a product-owned `ICheckpointInspector`.

For a known destination:

1. Check `File.Exists(destination)` and obtain length when present.
2. Derive `CheckpointStore.GetCheckpointPath(destination)`.
3. Record whether the checkpoint file exists before calling `TryLoad`.
4. `File.Exists=false` means no checkpoint; `exists=true` plus `TryLoad=null` means unreadable/corrupt/unsupported checkpoint.
5. For a loaded checkpoint, call `CheckpointRestoreLogic.Evaluate` and retain its reason.
6. Convert checkpoint entries to offline chunk view items: `Written=true` → Written; otherwise Pending.
7. Verify that checkpoint URL/destination identity matches the catalog record before offering resume.

Do not catch all inspection failures and call the item `Completed`; I/O denial, missing, corrupt, and inconsistent are different user-facing conditions.

### 7.2 Reconciliation triggers

- Application startup, before any optional auto-resume.
- Manual refresh.
- Selecting an item when its artifact state is stale.
- After terminal lifecycle transitions and destructive operations.
- Before resume/retry/delete decisions.

A continuously running `FileSystemWatcher` is not required initially. Manual/on-demand refresh avoids watcher-specific behavior across network drives and operating systems.

### 7.3 Orphan checkpoint import

`Import checkpoints` calls `ITransferClient.DiscoverPersisted(selectedFolder)` and merges by normalized checkpoint/destination identity:

- Existing catalog item: refresh its descriptor association, do not duplicate it.
- Unknown valid descriptor: create a catalog record with restored timestamps/progress where available through inspection.
- Corrupt files skipped by the engine are reported in the operation summary; the engine does not fabricate records for them.
- Discovery is non-recursive, matching the framework contract.

The initial product does not scan all drives or recursively traverse directories in the background.

## 8. UI architecture

### 8.1 Main view models

- `MainWindowViewModel` — catalog view, filters, search, sort, selection, global summary, dialogs.
- `DownloadItemViewModel` — stable row identity, latest record/snapshot, derived presentation, command states.
- `DownloadDetailsViewModel` — overview/details/error presentation for selected item.
- `ChunkMapViewModel` — map projection, legend, aggregation metadata, selected chunk/bucket.
- `NewDownloadViewModel` — input validation and start-request creation.
- `SettingsViewModel` — working settings, validation, dirty state, apply-when-idle state.
- `ImportCheckpointsViewModel` or a focused dialog result model — selected folder and result summary.

Views contain no transfer orchestration or catalog file I/O. Value converters/formatters are pure and testable. Compiled bindings are enabled by default.

### 8.2 Colored chunk-cube control

Implement one custom Avalonia `Control` that renders a grid of colored filled cubes through `DrawingContext`; do not create one `Border`/`Rectangle` per chunk. The control must visually preserve the legacy Dear ImGui cube visualization in both the compact overview and full Chunks tab.

Requirements:

- Draw small filled blocks with narrow gaps and restrained border/highlight treatment so they read as the reference UI's colored cubes, not merely a text list or single progress bar.
- Use semantic theme resources for Pending = muted slate-blue, InFlight = amber/yellow, Written = phosphor green, Failed = red, and Cancelled = dimmed gray. The reference RGB values and visual requirements are normative in `01-product-design.md` §7.3.
- One cube per chunk while the available geometry allows useful inspection.
- Aggregate large maps into bounded buckets (design target up to 1024 visible cubes, tuned by actual width).
- Use the visible priority `Failed > InFlight > Cancelled > Pending > Written` within a bucket and also expose exact per-state counts in the bucket details.
- Show each cube/bucket's chunk index interval and inclusive byte interval on hover/focus when hit testing is meaningful.
- Never imply that an aggregated bucket is one exact chunk; label the aggregation.
- Provide the exact virtualized chunk list for requirements that aggregation cannot satisfy.
- Redraw only when the selected snapshot/map or geometry changes; do not allocate per-chunk controls or rebuild unrelated download rows on every tick.
- Render a color-coded cube legend with textual state names and accessible state descriptions in addition to color.
- Empty maps, unknown-size range discovery, stream mode, completed checkpoint retirement, and offline checkpoint maps each have explicit visuals/text.

The initial UI uses standard controls plus this focused custom control. It does not require ProDataGrid or Pipboy.Avalonia.Fx.

### 8.3 Dialog and platform services

Abstract the following for tests and desktop adaptation:

- Destination/folder picker.
- Confirmation and error dialogs.
- Open-file/open-folder launcher.
- Clipboard.
- UI dispatcher.

Only completed/present files are launchable. Launcher errors are caught and shown in the app. Paths and URLs are passed to platform APIs without shell-command concatenation.

### 8.4 Notifications

Initial notifications are in-app:

- Persistent status/message strip.
- Completion/failure entry remains on the item.
- Optional dismissible activity message for successful starts/imports/removals.

Native toast notifications are excluded from the approved initial release and must not be assumed merely because Avalonia desktop supports windows.

## 9. Validation, safety, and privacy

### 9.1 Input and filesystem safety

- Accept only absolute HTTP(S) URIs for the built-in engine.
- Normalize destination paths and reject empty filenames, invalid characters, and ambiguous directory-only values without a suggested filename.
- Never silently overwrite or delete an existing file.
- Confirm exact paths before artifact deletion and fresh overwrite.
- Keep history removal separate from artifact deletion at both service and UI levels; service methods must not have a misleading `delete` default.
- Only delete the specific destination and its derived checkpoint/temp artifacts owned by the selected record.
- Do not recursively delete directories.
- Do not follow a user-controlled catalog path into arbitrary shell execution.

### 9.2 Integrity limits

- An expected checksum is optional; selecting an algorithm without an expected checksum performs no verification, matching the engine.
- Explain that resume trusts checkpoint-written chunks and whole-file checksum is the integrity backstop when supplied.
- After a checksum mismatch, display that the engine deleted the destination file.
- Do not display an unverified file as `Verified`.

### 9.3 Credentials and diagnostics

Under the approved BD-04 scope, the new-download UI does not accept or persist authorization headers. Redirects and URLs may still contain sensitive query parameters supplied by users; diagnostic exports should offer URL redaction and never invent a claim that all URLs are safe to share.

No telemetry or crash upload is included. Logs are local and size-bounded. A small application log adapter may implement the framework `ILogger` seam so core diagnostics reach the product log; it must not log header values because header support is outside the initial UI.

### 9.4 Multiple application instances

Initial support is one application instance per user catalog. Acquire a product-level single-instance/catalog lock and show a controlled message if another instance owns it. This avoids concurrent JSON replacement and two engines writing the same checkpoint/destination. IPC handoff of URLs to an existing instance is deferred.

## 10. Error handling

Errors are shown at the most useful scope:

- Field validation beside new-download/settings fields.
- Job failures on the item and details pane.
- Catalog/settings recovery as an application-level startup banner/dialog.
- Filesystem picker/launcher/delete errors in the initiating operation and persistent message area.

Preserve the original exception as diagnostic context, but present concise user text. Avoid `async void` except genuine UI event handlers with complete exception handling; coordinator operations return awaitable tasks.

No engine call is fire-and-forget merely because the old editor UI used that convenience.

## 11. Verification plan

### 11.1 Application unit tests

- Catalog and settings round-trip, default values, unknown fields, schema rejection, backup recovery, and atomic-write failure behavior.
- Stable ID survives retry and restart; runtime job ID may change without changing catalog identity.
- Destination normalization, duplicate detection, safe filename generation, and collision naming.
- Every presentation/artifact rule in the product design, including unexpected versus deliberate deletion.
- Resume-capability matrix for live paused, persisted valid, missing destination, missing/corrupt checkpoint, inconsistent length, and Stream.
- Bytes, speed, ETA, percentage, timestamp, and unknown-value formatting.
- Command availability and outstanding-command behavior.
- Snapshot coalescing without dropped terminal/error states.
- Early-snapshot correlation before start-method return, including probe failure.
- Chunk aggregation at bucket boundaries, every state, semantic color mapping, priority/count accuracy, empty/huge maps, hover/focus projection, and offline checkpoint projection.
- Engine settings apply only while fully idle.

### 11.2 Real-core loopback integration tests

Use the transferred module's loopback-server approach or a product-local equivalent; never depend on public internet in automated tests.

1. Known-size ranged download completes byte-identically and retains a completed catalog record after checkpoint deletion.
2. Range discovery grows its map, transitions from unknown to known total, and completes byte-identically.
3. Stream fallback completes with explicit non-resumable presentation and no `.ftxmeta`.
4. Pause/resume does not re-download checkpoint-written chunks and preserves stable catalog identity.
5. Dispose/recreate client and reload catalog; resume persisted transfer with a new runtime job ID.
6. Failed ranged transfer preserves resumable artifacts and can be manually resumed.
7. Cancel keep-partial and delete-partial produce the specified files, statuses, and catalog behavior.
8. Optional checksum success and mismatch; mismatch reports failed plus missing/deleted destination accurately.
9. Missing file, corrupt checkpoint, unsupported checkpoint version, and restore inconsistency produce the correct non-resumable states.
10. Orphan import merges existing records and imports unknown valid checkpoints without duplicates.
11. Existing destination requires safe naming or explicit overwrite.
12. Graceful shutdown flushes resumable state and restart reconciliation marks/interprets interrupted items correctly.

### 11.3 Headless UI tests

- Empty, populated, and recovered-catalog startup.
- New-download validation and destination picker result handling.
- Search/filter/sort/selection stability under updates.
- State-specific command visibility/enabled state.
- Overview and exact chunk tabs for live, offline, stream, completed, missing, and failed items.
- Confirmation text distinguishes remove, clear, cancel-delete, artifact-delete, and overwrite.
- Settings warning and apply-when-idle presentation.
- Keyboard focus and activation of primary commands.
- No unhandled UI-thread exception when snapshots arrive rapidly or before start returns.

### 11.4 Executable and CI verification

- Run `eng/verify.sh` from a clean product checkout and verify locked Release build/test outputs.
- Run `eng/publish.sh all` and inspect all four output folders for the actual native host executable, application assembly, Pipboy/Avalonia managed assemblies, required native assets, and license/notice files.
- Inspect ZIP/tar.gz file contents, Unix executable bits, archive paths, JSON manifest values, and every SHA-256 digest.
- Smoke-launch the Linux x64 bundle on the available Linux host. Smoke-launch Windows/macOS bundles on their respective target hosts during the manual matrix; cross-publication alone is not a launch test.
- Validate `.woodpecker/validate.yaml` with `eng/check-workflow.py` and Woodpecker CLI `3.20.1`; verify the pinned product image with `eng/check-ci-image.sh`.
- After the owner supplies and activates the product repository, run the reviewed `validate` workflow and verify that both `verify` and `build-executables` complete and leave every promised artifact in the CI workspace.
- Record pipeline URL/ID/commit and results only when actually available. Never report YAML lint or local publish as a remote CI pass.

### 11.5 Manual visual/platform matrix

For each approved desktop OS target — Windows, Linux, and macOS:

- Default and minimum window sizes; high DPI and increased text/display scale.
- Colored cube grid and legend: muted slate-blue pending, amber in-flight, green written, red failed, and dimmed cancelled states, including compact and aggregated maps.
- Phosphor green and amber themes; focus, disabled, error, warning, and selection contrast.
- Long filenames, long URLs, large byte counts, unknown sizes, and thousands of chunks.
- Real static HTTP server, redirects, offline server, slow server, and server without range support.
- Open-file/open-folder, path with spaces/unicode, read-only destination, and unavailable network/removable drive.
- Cooperative close while downloading and paused; restart and resume.

Historical Framework test totals are not Beaver DamLoader verification. The handoff must report only newly executed application/integration/UI results.

## 12. Executable build and Woodpecker CI

The product repository owns its build scripts and Woodpecker configuration. `eng/` is a required product folder, not an optional convention or a Framework-only facility. The owner will provide the standalone repository URL later; implementation must create the complete configuration now but must not invent a URL, activate a repository, register a submodule, or claim a remote pipeline run.

### 12.1 Local build entry points

- `eng/verify.sh` — clean the product's generated build/verification outputs as appropriate, perform solution locked restore, Release build without another restore, and run all application/integration/headless UI tests with results under `artifacts/test-results/`.
- `eng/publish.sh <rid|all>` — publish the real `HereticalSolutions.BeaverDamLoader.Desktop` executable in Release mode for one RID or sequentially for all required RIDs. It must not publish only a DLL, stop at a library build, or produce a mock/bootstrap executable.
- `eng/check-sdk-policy.py` — verify the selected SDK against `global.json` and the CI image's exact toolchain.
- `eng/check-workflow.py` — validate the Woodpecker step graph for missing dependencies/cycles; use the Framework's simple checker pattern where applicable.
- `eng/build-ci-image.sh` / `eng/check-ci-image.sh` — build once per agent and subsequently verify the immutable image/toolchain. Image building is never a pipeline step.
- `eng/configure-package-feed-ci.sh` — create an ignored package-feed configuration from protected credentials only when the remote FileTransfer feed requires authentication. Never print or persist secrets in tracked files/URLs.

The scripts resolve the product root from their own location, use `set -euo pipefail` in Bash, set `NUGET_PACKAGES` to a workspace-local default under `artifacts/nuget-packages/`, disable .NET telemetry/logo, and work from any caller directory. Product lock files must cover the publish target graph; `publish.sh` must not bypass locked restore or silently change dependency versions. `eng/verify.sh` is the test/build gate and `eng/publish.sh` is the executable gate; neither publishes a release.

### 12.2 Required executable outputs

Publish self-contained, folder-based application bundles for:

- `win-x64` → `artifacts/publish/win-x64/`, containing the Windows `.exe` and all runtime/native dependencies.
- `linux-x64` → `artifacts/publish/linux-x64/`, containing the Linux executable and dependencies.
- `osx-x64` → `artifacts/publish/osx-x64/`, containing the macOS x64 executable and dependencies.
- `osx-arm64` → `artifacts/publish/osx-arm64/`, containing the macOS Arm64 executable and dependencies.

The initial package format is a ZIP archive for Windows and `.tar.gz` archives for Linux/macOS under `artifacts/packages/`. Preserve executable bits for Unix archives. Generate `artifacts/packages/SHA256SUMS` plus a JSON manifest containing the product version, source commit supplied by CI, dependency/runtime versions, RID, archive filename, byte length, and SHA-256 for each archive.

Use ordinary non-AOT Avalonia Desktop publishing initially. Do not assume that single-file, trimming, or NativeAOT is compatible; those are later measured optimizations. Cross-RID publishing from the Linux image proves package production, not runtime correctness on another OS. Every target OS still requires its manual launch/UI/transfer matrix.

`artifacts/` is ignored. CI must leave the bundles, archives, test results, checksum manifest, and build logs/results in its job workspace. Durable artifact hosting, download links, GitHub Releases, installers, signing, and deployment are not implied and require their own approved retention/publication design.

### 12.3 Woodpecker workflow

Create `.woodpecker/validate.yaml` following the Framework repository's current pattern:

- Events: `manual` and `cron` initially; no unapproved push/PR deployment or release behavior.
- Labels: `platform: linux/amd64`, `backend: docker`, `zone: local-checks`.
- Every step uses the product's pinned prebuilt `heretical-beaver-damloader-ci:0.1.0` image with `pull: false` and the exact .NET SDK `10.0.301` plus Python toolchain. No package-manager/SDK installation occurs inside a job step.
- `verify` invokes `eng/verify.sh`.
- `build-executables` depends on `verify` and invokes `eng/publish.sh all`. The script builds/publishes the RIDs sequentially so no parallel steps overwrite shared outputs or restore state.
- Optional read-only GitHub Packages credentials are repository-scoped, restricted to the image and permitted events, and used solely to restore the private Framework package. No registry-write, release, signing, deployment, or host Docker-socket access is granted.

The image definition lives at `packaging/ci/Dockerfile`; immutable local image ID, base digest, tool versions, and Dockerfile hash live at `packaging/ci-image.json`. Use the Framework's pinned base-image and image-verification approach, with product-specific names/manifests rather than referencing Framework paths from CI.

Before repository activation, validate YAML structurally and lint with Woodpecker CLI `3.20.1`; inspect the workflow and scripts before execution. Build/check the product image once on the trusted agent. After the owner supplies the repository, run the reviewed `validate` workflow and record its actual pipeline/commit/results. Repository activation, pipeline triggering, and any required credential provisioning remain separately authorized operations.

## 13. Delivery phases

### Phase 0 — dependency and product spike

- Create the standalone product skeleton and SDK/central-package/lock configuration.
- Configure the approved pinned FileTransfer NuGet dependency and explicit local-feed workflow if the approved remote feed lacks it.
- Prove a minimal Avalonia Desktop window with Pipboy.Avalonia `1.1.2` on .NET 10.
- Prove construction/disposal of `TransferClient` and one loopback transfer through the pinned package.
- Record actual restored package versions. Stop and report any incompatibility rather than silently changing the approved baseline or introducing a source-reference fallback.

### Phase 1 — durable domain and reconciliation

- Implement records, settings DTOs, repositories, atomic persistence/recovery, status derivation, formatting, and validation.
- Add unit tests for the complete state matrix and persistence failure cases.

### Phase 2 — coordinator and core integration

- Implement client composition, early-snapshot correlation, UI dispatch/coalescing, start/control/retry/shutdown, checkpoint inspection, and import.
- Add the loopback integration suite before building extensive UI over the services.

### Phase 3 — operational UI

- Implement themed shell, catalog list, filters/search/sort, new-download dialog, details, command states, settings, confirmations, and in-app messages.
- Keep row identity stable and test primary workflows headlessly.

### Phase 4 — chunk expertise and recovery polish

- Implement bounded custom chunk rendering, exact virtualized chunk inspector, artifact-health actions, orphan import UI, and recovery messaging.
- Validate large maps and unknown-size/stream/completed cases.

### Phase 5 — executable CI and release-quality verification

- Implement `eng/verify.sh`, `eng/publish.sh`, CI image/check scripts, package-feed bootstrap, `.woodpecker/validate.yaml`, and artifact/checksum manifests.
- Prove executable publication for all four RIDs locally and then in the reviewed Woodpecker workflow after the owner supplies/activates the repository. Do not claim remote execution before that point.
- Run all product unit/integration/headless tests and affected Framework consumer verification.
- Execute the approved manual OS/visual matrix.
- Add build/run/user/developer documentation, third-party notices, packaging instructions, and an actual handoff result.
- No installer signing, store submission, publication, Git commit, or release is implied without separate authorization.

## 14. Initial acceptance checklist

Implementation is complete for the approved initial release only when:

- [ ] The product builds and runs through documented non-machine-specific commands.
- [ ] Repository-local `eng/` scripts and `.woodpecker/validate.yaml` pass lint and produce self-contained executable bundles, archives, checksums, and test results for all four approved RIDs.
- [ ] The reviewed Woodpecker workflow is actually executed after repository activation, or its pending status and missing activation are explicitly reported rather than claimed as passed.
- [ ] The exact approved Framework dependency is used without copied transfer source.
- [ ] Catalog and settings survive restart; history never expires automatically.
- [ ] All three acquisition modes and unknown-size progress are represented correctly.
- [ ] Multiple jobs update concurrently without UI-thread violations or early-snapshot orphaning.
- [ ] Pause/resume, persisted resume, retry, and both cancellation modes follow the engine contract.
- [ ] Stable application IDs survive resume/retry and runtime ID replacement.
- [ ] Live and offline chunk views are correct, including the mandatory five-color filled cube grid, color-coded legend, hover/focus details, and exact inspection for aggregated maps.
- [ ] Completed, missing, deliberately deleted, corrupt, and inconsistent artifacts are distinguishable.
- [ ] Remove history, clear history, delete artifacts, and overwrite are distinct and safe.
- [ ] Optional checksum behavior and mismatch deletion are accurately reported.
- [ ] Settings cannot trigger unsafe client replacement while work is active or paused.
- [ ] Automated application, loopback, and headless UI tests pass; manual target-OS checks are recorded honestly.
- [ ] Third-party licenses/notices and package provenance are recorded.
- [ ] Documentation contains actual commands/results and no unexecuted verification claims.

## 15. Risks and explicit mitigations

| Risk | Mitigation |
|---|---|
| Theme/runtime mismatch | Phase-0 spike; .NET 10 and pinned Avalonia/Pipboy train; no floating versions |
| First-party package unavailable from the configured feed | Pack the exact Framework revision into an explicit ignored local feed; no source-reference fallback or hidden absolute paths |
| Early snapshots cannot be correlated by returned job ID | Pending destination mapping registered before engine start; race tests required |
| Catalog confused with checkpoint | Separate files/responsibilities; checkpoint authoritative only for resumable chunk state |
| UI overload from large chunk maps/snapshots | One drawing control, bounded buckets, virtualized exact list, stable rows, coalescing |
| Settings rebuild destroys active/paused runners | Apply-when-idle gate and coordinator serialization |
| Destructive action ambiguity | Separate service commands, exact-path confirmations, no plain-Delete file removal |
| Cross-platform path/launcher differences | Platform services, conservative destination identity, manual OS matrix |
| Corrupt catalog loses all history | Atomic writes, previous-valid backup, controlled recovery, preserved evidence |
| Scope grows into a full FlashGet clone | BD-03 fixes the approved initial boundary; queue, native notifications, graph, and authentication remain deferred |
