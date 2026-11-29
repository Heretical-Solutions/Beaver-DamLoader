# Developer guide

**Recorded:** 2026-11-29, against the implemented release. This describes what the code actually
does, not what was originally planned. Where the implementation differs from
`docs/02-implementation-specification.md`, the difference is called out.

## 1. Project shape

```
products/beaver-damloader/
├── BeaverDamLoader.slnx
├── global.json                      # SDK 10.0.301, latestFeature
├── Directory.Build.props            # nullable, warnings-as-errors, central versions, locks
├── Directory.Packages.props         # every version pinned centrally
├── NuGet.config                     # nuget.org + ignored local feed, source-mapped
├── src/
│   ├── HereticalSolutions.BeaverDamLoader/            # application: models, services, VMs, views
│   └── HereticalSolutions.BeaverDamLoader.Desktop/    # executable host and composition root
├── tests/HereticalSolutions.BeaverDamLoader.Tests/
├── eng/                             # verify/publish/CI scripts
├── packaging/ci/Dockerfile, packaging/ci-image.json
├── .woodpecker/validate.yaml
└── docs/
```

The application assembly holds everything except `Main`; the Desktop assembly is the only
executable and the only composition root. Tests reference the application assembly, never the
host.

## 2. Layering

| Layer | Types | Rule |
|---|---|---|
| Models | `DownloadRecord`, `EDownloadLifecycle`, `EDisplayStatus`, `EArtifactHealth`, `EResumeCapability`, `ECheckpointProblem`, `AppSettings`, `EngineSettings`, `ArtifactInspection`, `PresentationState` | No Avalonia, no IO. |
| Persistence | `AppDataRoots`, `AtomicJsonFile`, `CatalogCodec`, `SettingsCodec`, `LocalCatalogStore`, `LocalSettingsStore` | Versioned JSON, atomic replace, backup generation. No UI types. |
| Services | `DownloadCoordinator`, `CheckpointInspector`, `PresentationStateDeriver`, `CommandAvailability`, `ChunkMapProjector`, `ChunkDetailProjector`, `SafeFileName`, `SourceUrlValidator`, `DestinationNormalizer`, `TransferFormatting`, `StatusFormat`, `ThemeResources`, `AvaloniaUiDispatcher` | Orchestration and derivation. |
| Interaction | `IConfirmationService`, `IPickerService`, `ILauncherService`, `IClipboardService`, `IThemeService`, `IDialogOpener` | Every host affordance is an interface, so tests script it. |
| View models | `MainShellViewModel`, `CatalogRowViewModel`, `DetailsViewModel`, `NewDownloadViewModel`, `SettingsViewModel` | No catalog IO, no transfer orchestration. |
| Views/controls | `MainWindow`, `App`, `ChunkInspectorView`, `ConfirmDialog`, `NewDownloadDialog`, `SettingsDialog`, `ChunkCubeMap`, `ChunkCubeLayout` | Presentation only. |

`IDownloadService` is the single contract the UI consumes; `DownloadCoordinator` implements it.

## 3. Stable identity and early-snapshot correlation

The engine assigns its own job ids and publishes snapshots before `BeginAsync` or
`ResumePersistedAsync` returns, because `TransferClient` wires the snapshot publisher and
dispatches the runner before handing the id back. So correlation happens **before** the start
call:

1. Validate the request. Nothing may touch the destination before validation succeeds.
2. Create the stable `DownloadRecord`, insert the row, register the normalized destination in
   `downloadByDestination`, add the id to `pendingStarts`, and **persist immediately**.
3. Subscribe to the client (done once, in the coordinator constructor).
4. Call the engine.
5. An arriving snapshot with an unknown job id resolves through `downloadByDestination`; the
   mapping is then cached both ways (`downloadByJobId`, `jobIdByDownload`) and the pending entry
   is cleared.
6. On return, `ConfirmJobId` records the id the engine reported.
7. If the start throws, the same stable record is marked `Failed`, and only the pending
   registration is cleaned up. If an early snapshot already resolved a job id, its mappings are
   **retained**, so later snapshots from that runner cannot orphan. Terminal mappings survive
   until a client rebuild or shutdown.

`ReplaceEntryWithoutRunner` drops the live snapshot on a thrown start and on an acknowledged
cancel. Without it, a pre-failure "Probing" snapshot stays attached to a `Failed` record and the
row keeps presenting as live — a false state.

Runtime job ids are never persisted. `TryJobId` exposes them for diagnostics and the Details tab
labels them as process-local.

## 4. Threading, coalescing and persistence cadence

Engine events arrive on thread-pool threads. `OnSnapshotChanged` correlates and stores the newest
snapshot per `DownloadId` under a lock, then decides significance:

- **Significant** (lifecycle change, any error, terminal): flush immediately.
- **Insignificant** (progress within one status): schedule a coalesced flush.

A coalesced flush **posts** to the UI thread rather than blocking the engine's thread, so a
progress burst cannot stall a transfer. `ApplyPendingSnapshots` takes the pending set under the
lock, which makes it idempotent: a queued flush that runs after teardown has already applied the
same snapshots finds nothing to do instead of overwriting torn-down rows.

Persistence splits the same way:

- Structural change (record creation, lifecycle transition, pause/cancel/failure/completion,
  import, removal, deletion, shutdown) writes immediately.
- Progress-only change coalesces to at most one write per `CatalogProgressThrottleMs` (5 s), so
  catalog JSON is never written per 250 ms snapshot. The in-memory row is always current; only
  the durable write is deferred.

The deferred write timer **posts** rather than invoking. Blocking on `Invoke` from a timer thread
was a real defect: the resulting unhandled timeout crashed the test host mid-suite.

`WriteCatalog` marks a transition structural by comparing the record's lifecycle before and after
applying the snapshot, so pause and resume persist at once while progress within one status does
not.

## 5. Commands

Every operator command runs through `RunCommandAsync`, which holds a per-item
`SemaphoreSlim`, awaits the engine acknowledgement, and reconciles afterwards. A `false`
acknowledgement is reported as a failure with copyable diagnostic context, never as success.

| Command | Route |
|---|---|
| Pause | `PauseAsync(jobId)` — only for a live `Downloading` job |
| Resume, live | `ResumeAsync(jobId)` — only for a live paused runner |
| Resume, offline | reconcile, then `ResumePersistedAsync(descriptor)` only if the engine's restore verdict allows |
| Retry | reconcile; continue from a valid checkpoint, otherwise start fresh |
| Cancel | `CancelAsync(jobId, deletePartialFile)` with keep-partial or delete-partial |
| Remove from history | inactive rows only; preserves files and checkpoints |
| Clear history | all inactive rows; preserves active and paused; never deletes files |
| Delete local artifacts | inactive rows only, exact-path re-checked, non-recursive |

Cancel marks the record `Cancelled` and sets `ArtifactDisposition` synchronously on
acknowledgement. The engine then deletes the partial data **asynchronously on its runner
thread**, so the physical removal is not instantaneous — tests wait for it.

`RetryAsync` never increments the attempt counter itself; `LaunchAsync` does, so every engine
launch is counted whether it continues a checkpoint or starts over.

## 6. Presentation derivation

`PresentationStateDeriver.Derive(record, inspection, snapshot)` produces one row state.

- A live snapshot always wins for the status label: it is the engine's current truth.
- Offline records classify from reconciled evidence. A record left in a live lifecycle with no
  runner is the interrupted case and reconciles from disk, never from the remembered flag.
- A completed record expects no checkpoint (the engine retires it), so an absent checkpoint is
  not corruption.
- Absent artifacts split on the record's own disposition: deliberate deletion by user or cancel
  reports `DeletedByUser` / `DeletedByCancel`, anything else reports unexpected `Missing`.
- Restore eligibility comes only from `CheckpointRestoreLogic.Evaluate`, surfaced through
  `ArtifactInspection.RestorePlan`. The product never encodes a restore rule.
- A checkpoint that loads successfully but whose destination is gone is `FileMissing`, not
  `ResumeBlocked`: losing a file is not the same as files disagreeing.

`CommandAvailability.Derive` then decides which commands are legal, each refusal carrying a
reason. Openability keys on the **record** being completed plus reconciled presence, not on the
display label, so a "Completed record — file missing" row reports the real cause. Cancel is
refused for a live snapshot in a terminal status, where the engine could only answer `false`.

## 7. Chunk rendering: layout separated from drawing

`ChunkCubeLayout` is a plain static class with **no Avalonia dependency**. It owns:

- `BuildBuckets(projection)` — spreads chunks as evenly as possible over
  `min(count, 1024)` cells, so the first `count mod cells` cells carry one extra chunk. A uniform
  span scheme wasted the budget, collapsing 1025 chunks into 513 cells.
- `RepresentativeState(counts)` — the exact priority `Failed > InFlight > Cancelled > Pending >
  Written`.
- `ResourceKeyFor(state)`, `CellSize`, `Columns`, `DescribeAggregation`, `TotalCounts`.

`ChunkCubeMap` is the `Control`. It holds the projection, computes `ComputeCells()` (bounds plus
bucket) and `Render` draws exactly that list, so the mandatory filled-block geometry is directly
assertable. It exposes `HitTest` publicly for hover, tooltips and tests.

The separation is not cosmetic. A `Control` subclass's static initialiser registers Avalonia
properties and latches the UI dispatcher to whichever thread first touches the type. Unit tests
that exercised bucketing through the control therefore corrupted the headless UI session's thread
affinity. Keeping the logic dependency-free removed that failure mode.

`ChunkMapProjector` decides *what* states exist:

| Source | States |
|---|---|
| Live snapshot | all five |
| Offline checkpoint | Written and Pending only; live-only states are never invented |
| Stream mode | none — a sequential statement replaces the grid |
| Completed | none — the checkpoint was retired, so no all-written map is synthesized |
| Unreadable/absent checkpoint | none, with an explicit explanation |

`ChunkDetailProjector` produces one row per chunk regardless of aggregation, so the virtualized
exact list can always inspect an individual chunk.

## 8. Theme resources

`PipboyTheme` publishes its 65 tokens on its **own style resource dictionary**. Two measured
consequences:

- A control's `TryGetResource` walk does not descend into application `Styles`, so
  `DynamicResource` bindings resolve while a detached probe returns false.
- Application-level `Resources` are likewise unreachable from a control by that walk.

`ThemeResources.ResolveBrush` therefore resolves explicitly: ancestor override first, then
`Application.Resources`, then application style nodes. The drawing control and the legend both use
it; code that only used `TryGetResource` rendered nothing.

Product-owned semantic resources (`DamLoaderFontFamilyMono` and the five cube roles) live in
`Application.Resources` and resolve through normal lookup. The cube colours are the legacy Dear
ImGui RGB values converted to sRGB: `#4D617A`, `#F2B833`, `#4DD973`, `#F24D4D`, `#666666`.

## 9. Persistence

`AtomicJsonFile` writes a same-directory temp file, flushes the encoder with `leaveOpen`, forces
`Flush(flushToDisk: true)`, then `File.Move(..., overwrite: true)`, deleting the temp on failure.
Text is UTF-8 without a BOM.

`LocalCatalogStore` keeps a `downloads.json.bak` previous-valid generation. Backup promotion
happens only when the on-disk document is trusted, so a corrupt main can never destroy the last
good backup. Recovery archives the corrupt generation as `*.invalid-<timestamp>` evidence before
adopting the backup. When both generations are unusable, or the main names an unsupported schema,
writes are **blocked** and nothing is overwritten until the operator acknowledges, which archives
both files unchanged.

Both codecs validate explicitly: enum values are strings checked against `Enum.IsDefined`,
timestamps must parse, numeric ranges are enforced, and the first offending entry is reported with
its index. Unknown JSON fields are ignored. A missing `schemaVersion` is corrupt; a present but
non-current one is unsupported. Settings fall back to defaults for an absent preference but treat
a present unrecognised value as an error, because guessing a preference the operator can see would
hide a real mismatch.

Data roots: `LocalApplicationData` with the `BeaverDamLoader` product segment — measured as
`~/.local/share/BeaverDamLoader` on Linux, `%LOCALAPPDATA%\BeaverDamLoader` on Windows.
`BEAVER_DAMLOADER_DATA_ROOT` overrides it; `AppDataRoots.ForDirectory` redirects it in tests.

## 10. Shutdown and restart

`ShutdownAsync` runs in two phases. `BeginTeardown` (calling thread, pure in-memory) lands
coalesced progress, detaches engine events, stops timers, and marks live rows `Interrupted`.
`CompleteTeardown` (thread pool) disposes the engine — which aborts runners and flushes
resumable checkpoints — reconciles each row against disk, writes the catalog, then **posts** the
refreshed rows.

Posting rather than invoking is deliberate and load-bearing: an `Invoke` here would block the
closing UI thread, which is already awaiting the call, deadlocking teardown. `MainWindow` cancels
the first close, coordinates shutdown without blocking the UI thread, then re-issues the close.

Engine shutdown is recorded as `Interrupted`, never relabelled as user pause. At the next
startup every record left in a live lifecycle becomes `Interrupted`, every row reconciles against
disk, and only then may the opt-in policy auto-resume valid interrupted ranged items.

## 11. Single-instance catalog lock

Two processes must never load the same catalog: each holds its own view of `downloads.json`, so
the last writer would silently discard the other's records. `FileCatalogLock` therefore gates the
composition root, and it is taken **before** anything reads or writes the catalog.

Mutual exclusion comes from holding an exclusive file handle for the life of the process, not from
testing whether a file exists. The OS releases the handle when the owning process exits for any
reason, so a crash cannot leave a permanently poisoned lock, and a live owner is detected even if
it never got the chance to clean up.

Two files are used deliberately. The exclusive handle cannot also be readable while held — both
Windows and POSIX refuse every open of a file locked with `FileShare.None` — so the owner identity
lives in a separate `damloader.owner` opened with a shared mode. That is what lets a second
instance name the process it is competing with instead of reporting a bare failure.

`IsProcessAlive` compares the recorded **start time** as well as the pid, because pids are
recycled: a reused pid belonging to an unrelated process must not be reported as the catalog owner.

`DesktopComposition` exposes `MayOpenCatalog`, `Lock` and `SecondInstanceMessage`. When the lock is
not ours the host shows `SecondInstanceWindow` and exits with code
`SecondInstanceWindow.SecondInstanceExitCode` (2), having opened nothing. If no desktop session is
available the notice falls back to stderr, so a launch over SSH still reports the situation
instead of dying in the windowing stack. URL-forwarding IPC is out of scope, so the second instance
reports and exits rather than handing its arguments over.

## 12. Consuming the engine as a package

The product never references Framework source. `NuGet.config` clears sources, adds `nuget.org`
and the relative ignored feed, and source-maps `HereticalSolutions.*` to that feed only. A
missing feed therefore fails restore loudly.

Populating the feed, using the Framework's documented pack workflow:

```bash
eng/pack-framework-feed.sh [framework-root]     # or set HERETICAL_FRAMEWORK_ROOT
```

It packs exactly three projects from the Framework revision — `Logging.Interfaces`,
`FileTransfer.Interfaces`, `FileTransfer` — into `artifacts/local-feed`, printing the Framework
root and revision so the provenance is visible. The feed is an ignored artifact; no `.nupkg` is
committed and no machine-specific feed path is configured.

Because the product repository is standalone, after registration the Framework checkout will not
be a sibling; the root must then be passed explicitly or through the environment variable.

### Why the pack step also refreshes the lock files

`.nupkg` bytes are **not** reproducible. Every pack injects a randomly named OPC part under
`package/services/metadata/core-properties/`, referenced from `_rels/.rels`, and stamps entry
timestamps, so the same Framework revision packed on two machines yields the same file size but a
different SHA-256. `/p:Deterministic=true` and `/p:ContinuousIntegrationBuild=true` do not change
this, and NU1403 is an error that `NoWarn` cannot suppress — it fires on plain restore, not only
under `--locked-mode`.

That makes the committed lock `contentHash` values a snapshot of one machine's pack. So
`eng/pack-framework-feed.sh` does three things in order:

1. **Refuses a dirty tree** over `modules/Networking.FileTransfer` and `modules/Logging.Interfaces`,
   because provenance is meaningless if the packed sources are not the recorded revision.
2. **Verifies logical content** against `packaging/first-party-provenance.json`. The digest hashes
   entry names and bytes while skipping the random OPC part and normalising the `_rels` reference
   that points at it, so it is stable across machines while still sensitive to a real change in
   the packaged assembly. `eng/package-provenance.py selftest` pins both halves of that property.
3. **Refreshes the locks** with `dotnet restore --force-evaluate`, which rewrites
   `packages.lock.json` to describe the bytes just produced. Deleting the locks also works, but
   `--force-evaluate` does not discard the committed files.

The consequence to keep in mind: the lock pins versions and dependency graphs, but first-party
*byte* attestation is the provenance record's job. Publishing the packages to an approved
immutable feed would restore full lock authority and remove the refresh step; that needs separate
authorization and is deliberately not done here.

## 13. Testing structure

| Category | Count | What it proves |
|---|---|---|
| `Unit` | 466 | Codec round-trips and recovery, presentation matrix, availability, formatting, path/URL rules, coordinator policy, catalog lock, shell behaviour, bucketing geometry |
| `Integration` | 20 | The packaged engine over a real loopback socket with real files: all three acquisition modes, pause/resume, restart resume, cancel both ways, checksum pass/fail, missing/corrupt/inconsistent artifacts, orphan import, parallel jobs, graceful shutdown |
| `Ui` | 32 | The real shell window bound to the real view model: catalog, selection, filter/sort, state-specific commands, every details and chunk mode, destructive confirmation gating, settings warnings, keyboard operation, rapid and early snapshots |

Test doubles cover only the process boundary: `FakeTransferClient` (scriptable engine),
`FakeConfirmationService`, `FakePickerService`, `FakeLauncherService`, `FakeClipboardService`,
`FakeThemeService`, `FakeDialogOpener`, `ManualUiDispatcher`, `FakeClock`. The catalog store,
settings store, codec, inspector, projector and deriver are the real implementations over a
redirected temp root.

`Inspections` builds every restore verdict by calling the real `CheckpointRestoreLogic`, so a test
cannot drift from the packaged rules. `LoopbackHttpServer` serves one in-memory payload with
selectable range semantics and an optional per-response and per-slice latency, because loopback
otherwise finishes a small transfer before a pause or cancel can land.

### Headless UI threading

`HeadlessAppHost` owns one thread for the whole process and runs UI work on it. Avalonia's
per-test `[AvaloniaTest]` session recreates the application on whichever thread NUnit dispatches,
and Avalonia enforces thread affinity, so a later test could observe a dispatcher owned by another
thread and throw nondeterministically. `HeadlessStartupFixture` warms the host before any test so
the latch order cannot depend on fixture ordering.

Two rules follow, and both were learned from real flakes:

- Never create an Avalonia object in `[SetUp]`/`[TearDown]`; NUnit runs those on a worker thread.
  All window work happens inside the dispatched body.
- Guard every drain of Avalonia's real dispatcher with `Dispatcher.UIThread.CheckAccess()`. Once
  a headless application exists, `Application.Current` stays non-null process-wide, so a unit test
  on a worker thread that called `RunJobs()` tripped the affinity check.

Pure logic must not live on a `Control` subclass (see §7).

### Flakiness discipline

Intermittent failures were diagnosed by capture, not theory: repeated isolated runs to
characterize, then full stacks under combined load to find the owner. The three defects this
found were all real — a timer callback blocking on a marshal, a stale snapshot resurrecting a
cancelled row, and an unguarded dispatcher drain crossing threads — and each is now covered by a
guard or an assertion rather than a retry.
