# Beaver DamLoader — Product and Interaction Design

**Document status:** approved for implementation  
**Approval date:** 2026-11-29  
**Implementation status:** not started

## 1. Vision

Beaver DamLoader is a desktop download manager built around the existing `Networking.FileTransfer` engine. Its identity is a compact operations console: a persistent catalog of downloads, immediate control over each transfer, and an unusually clear view of what has actually reached disk.

The design takes the useful interaction patterns from FlashGet and the existing Heretical downloader windows without carrying over their Unity or ImGui implementation:

- FlashGet-style master list, filters, transfer controls, and chunk visualization.
- The Dear ImGui window's URL/destination workflow, automatic acquisition-mode label, progress display, chunk legend, and pause/resume/cancel operations.
- The newer editor window's immutable-snapshot rendering, bounded chunk-map aggregation, checkpoint discovery, settings persistence, and explicit main-thread marshalling.
- Pipboy.Avalonia's phosphor palette, terminal typography, borders, standard control themes, and design tokens.

The product should be useful for ordinary downloads even when the user never opens the chunk inspector. The chunk inspector is the differentiating expert feature, not a prerequisite for basic use.

## 2. Goals

1. Start and monitor multiple HTTP(S) downloads through the transferred framework engine.
2. Preserve a user-controlled download catalog across application restarts.
3. Show current and historical status, including missing files and partial downloads.
4. Visualize pending, in-flight, written, failed, and cancelled chunks.
5. Pause and resume resumable jobs in the same process.
6. Resume valid persisted jobs after application restart without losing catalog identity.
7. Support known-size parallel ranges, growing range discovery, and non-resumable stream fallback honestly.
8. Verify an optional user-supplied MD5, SHA-1, or SHA-256 checksum.
9. Make removal, cancellation, and destructive file operations unambiguous.
10. Keep transfer policy in the framework and presentation/policy orchestration in the product.

## 3. Approved initial scope

### 3.1 Included

- Windows, Linux, and macOS desktop targets on .NET 10, with actual manual verification on each before support is claimed.
- Persistent download catalog with no automatic history expiry.
- New-download dialog with URL, destination folder, filename, optional checksum, and stream-fallback option.
- Automatic safe filename suggestion from the URL, with invalid-path-character handling and `download.bin` fallback.
- Multiple simultaneous engine jobs; each job uses the configured per-job channel count.
- Master download list with search, status filters, sorting, selection, and multi-selection for non-destructive batch actions where practical.
- Details area with overview, exact chunk inspector, request/integrity information, and latest error.
- Start, pause, resume, retry/restart, cancel-and-keep-partial, cancel-and-delete-partial, remove-from-history, delete-local-artifacts, open-file, open-containing-folder, and copy-URL commands, constrained by state.
- Startup and on-demand reconciliation between catalog records, destination files, and `.ftxmeta` checkpoints.
- Import of existing checkpoints from a user-selected folder using the engine's non-recursive discovery API.
- Application and engine settings persisted in the product's per-user data directory.
- In-app completion/failure notifications and a persistent status/message area.
- Phosphor green default theme, optional amber primary color, keyboard navigation, textual status labels, and a non-color-only chunk legend.
- Deterministic loopback integration tests and headless UI tests.
- Repository-local `eng/` build/test/publish/validation scripts and Woodpecker CI that produces executable bundles for every approved desktop RID.

### 3.2 Deferred from the approved initial release (BD-03)

- A global download queue with a maximum number of active jobs.
- Reordering a queue and scheduled start times.
- Native operating-system notifications.
- A historical throughput graph; the initial UI shows current speed and ETA only.
- Authentication/header editing and persisted credentials.
- Automatic clipboard URL detection, browser integration, and browser extensions.
- Batch URL import/export and downloadable playlist/page parsing.
- FTP, SFTP, BitTorrent, Metalink, or other protocols without an approved `IProtocolHandler` implementation.
- Bandwidth throttling, per-site rules, proxy configuration, and automatic retry of terminal jobs.
- Moving or relinking partial downloads. Moving a checkpointed item requires rewriting checkpoint data consistently and is not treated as a simple catalog edit.
- Recursive disk scanning, telemetry, accounts, cloud synchronization, and automatic updates.
- Mobile and browser application targets. Local arbitrary file access and long-running background transfers make desktop the appropriate initial boundary.

## 4. Source UI assessment

### 4.1 Dear ImGui reference

The legacy `ImGuiFileDownloaderContent` provides these patterns worth retaining:

- URL and save-path input at the top, followed by controls, progress, chunk visualization, and a status bar.
- Read-only acquisition-mode explanations: known-size parallel chunks, growing range discovery, and non-resumable streaming.
- Indeterminate marquee progress when total size is unknown.
- Small colored chunk cubes with visible gaps, a persistent color-coded legend, hover information, and aggregate counts. This cube map is a required visual feature, not an optional diagnostic view.
- Separate active-session and persisted-on-disk job sections.

Its single-selected-job presentation and directory-oriented persisted picker are not sufficient for the new product. The Avalonia application instead makes every catalog item selectable and keeps completed/failed/history entries as well as resumable checkpoints.

### 4.2 Newer editor-window reference

The former V2 editor window contributes:

- Rendering only immutable `TransferSnapshot` instances.
- Main-thread dispatch of snapshot events.
- Byte, speed, and ETA formatting.
- A bounded chunk map (its implementation samples to 512 cells).
- Checkpoint resume and forget operations.
- Client-wide settings with an active-job application guard.

Beaver DamLoader keeps these principles but changes the visual hierarchy to a standalone master/detail application and adds exact chunk inspection when aggregation hides individual entries.

## 5. Main application shell

### 5.1 Approved layout

Default window: **1280 × 800**. Minimum supported layout: **900 × 600**. The details pane may collapse or move below the list at narrow widths rather than clipping commands.

```text
┌──────────────────────────────────────────────────────────────────────────────┐
│ BEAVER DAMLOADER / DOWNLOAD OPERATIONS              [THEME] [SETTINGS]      │
├──────────────────────────────────────────────────────────────────────────────┤
│ [+ NEW DOWNLOAD] [PAUSE] [RESUME] [CANCEL] [MORE ▾]    SEARCH: [__________] │
├───────────────┬──────────────────────────────────────────────────────────────┤
│ ALL       (n) │ NAME              STATUS       PROGRESS   SIZE   SPEED  ETA │
│ ACTIVE    (n) │ ▸ release.iso     DOWNLOADING   43.2%     4.7 GB  8 MB/s ...│
│ PAUSED    (n) │ ▸ asset-pack.zip  PAUSED        71.0%     820 MB   —      — │
│ COMPLETED (n) │ ▸ notes.pdf       FILE MISSING    —       1.2 MB   —      — │
│ FAILED    (n) │                                                              │
│ MISSING   (n) ├──────────────────────────────────────────────────────────────┤
│               │ SELECTED / release.iso          [OVERVIEW] [CHUNKS] [DETAILS]│
│               │ Known size · parallel ranges · resumable                     │
│               │ 2.03 / 4.70 GB · 8.2 MB/s · ETA 00:05:26                     │
│               │ [#####################...............................] 43.2%│
│               │ CHUNKS  512 / 1184 written                                   │
│               │ [▣][▣][▣][▣][▣][▣][▣][▣][▣][▣][▢][▢][▢][▢][▢][▢][▢][▢]      │
│               │ ■ WRITTEN  ■ IN FLIGHT  ■ PENDING  ■ FAILED  ■ CANCELLED     │
├───────────────┴──────────────────────────────────────────────────────────────┤
│ 3 ACTIVE · 18.4 MB/s TOTAL       Last message / error summary       READY   │
└──────────────────────────────────────────────────────────────────────────────┘
```

### 5.2 Filter rail

Filters are derived views over one catalog, not separate storage buckets:

- **All** — every retained record.
- **Active** — queued, probing, downloading, finalizing, and verifying.
- **Paused** — explicitly paused items.
- **Completed** — completed items whose file is currently present.
- **Failed** — terminal engine failures.
- **Missing** — files unexpectedly absent or no longer matching the catalog/checkpoint.

A record caused by an interrupted non-resumable stream is shown under Failed or All with the explicit text `Interrupted — restart required`; it is never presented as resumable. Filter counts update on the UI thread.

The rail can collapse to a drop-down at the minimum width. Search matches display name, URL, destination path, and status text. Sorting supports recently updated, name, progress, size, and created date; recently updated is the default.

### 5.3 Download list

Each row contains, at minimum:

- Display filename.
- Primary status label and short artifact qualifier.
- Determinate percentage or indeterminate indicator.
- Downloaded bytes and total bytes when known.
- Current speed and ETA only when meaningful.
- Last-updated timestamp in a tooltip or details view.
- Small acquisition/resumability marker with text available in the tooltip.

Selection does not start, open, pause, or resume the item. Double-click opens the details pane; it does not execute a downloaded file. `Open file` is a separate explicit command available only for a completed, present file.

### 5.4 Details tabs

**Overview**

- Large status and progress indicator.
- Bytes transferred, total size, current sliding-window speed, and ETA.
- Human-readable acquisition mode and resumability.
- Compact chunk map for chunked transfers.
- Primary state-appropriate commands.
- Last error, with full copyable text rather than a truncated tooltip.

**Chunks**

- The same compact **colored cube map**, matching the Dear ImGui visualization: small filled blocks/cubes in a wrapped grid, separated by narrow gaps, with a persistent color-coded legend. This is a mandatory part of the overview and chunk inspector, not an optional alternate representation.
- A virtualized exact chunk list for the selected item: index, inclusive byte range, length, and state.
- State filtering (`All`, `Pending`, `In flight`, `Written`, `Failed`, `Cancelled`).
- Selecting a map cell selects or reveals the corresponding exact chunk/range where feasible.
- Counts by state and a clear label when the map is aggregated.

**Details**

- Original source URL and, when available from a checkpoint, resolved URL.
- Absolute destination path and derived checkpoint path.
- Created, updated, and completed timestamps.
- Stable application download ID and current runtime job ID for diagnostics.
- Checksum algorithm and expected value, if supplied.
- Attempt count and latest error.

The UI does not invent a completed chunk map after the engine deletes the completed checkpoint. A completed item instead states `Complete file — checkpoint retired`.

## 6. New-download workflow

### 6.1 Dialog fields

1. **URL** — required absolute `http://` or `https://` URI.
2. **Destination folder** — defaults to the configured download directory; folder picker provided.
3. **Filename** — suggested from the URL path, editable, and validated as a filename rather than accepting an unintended directory traversal.
4. **Advanced** (collapsed):
   - Optional expected checksum.
   - Checksum algorithm, default SHA-256.
   - Allow non-resumable stream fallback, default from settings.
5. An informational line explains that the engine automatically selects the acquisition mode after probing the server.

The primary action is `Start download`. Validation occurs before touching the destination. URL normalization does not silently change the meaning of the resource.

### 6.2 Existing destination policy

No silent overwrite is allowed.

- If the destination belongs to a resumable catalog item, offer to select/resume that item instead of creating an ambiguous duplicate.
- If an unrelated file exists, the default safe action is to suggest a non-colliding name such as `name (1).ext`.
- An explicit `Overwrite` choice may start a fresh transfer only after confirmation naming the exact file. The application must not assume that the engine's `OpenOrCreate` behavior is an overwrite safeguard.
- Only one active catalog/runtime operation may target a given full destination path. The app applies a conservative case-insensitive comparison to match the engine's active-destination guard across platforms.

### 6.3 Start behavior

`BeginAsync` is called only after the catalog record and pending destination mapping exist. The new entry appears immediately as `Queued`/`Probing`, even before `BeginAsync` returns. A probe failure updates that same entry; it never creates a duplicate or disappears merely because `BeginAsync` throws.

The initial focused scope has no persistent app-level queue. `Queued` is therefore a transient engine state, not a promise of scheduled queue behavior.

## 7. Status and artifact model

The engine lifecycle and on-disk health are separate concerns. The catalog stores the last known engine/application lifecycle; the UI derives a presentation status after inspecting the file and checkpoint. This avoids misleading values such as treating a missing completed file as still successfully openable.

### 7.1 Presentation rules

| Condition | Display | Resume behavior |
|---|---|---|
| Live engine snapshot exists | Core status, plus any known artifact warning | Use current runtime job controls |
| Previous process ended while queued/probing/downloading/finalizing/verifying | `Interrupted` | Resume from valid checkpoint when possible |
| Paused in the current process | `Paused — partially downloaded` | `ResumeAsync` on the current runtime job |
| Paused/failed/interrupted after restart, valid checkpoint and destination | `Partially downloaded — resumable` | `ResumePersistedAsync` with a new runtime job ID |
| Destination expected but absent | `File missing` | A checkpoint alone is not sufficient; offer fresh restart after confirmation |
| Partial destination exists but checkpoint is absent | `Partial file — not resumable` | Fresh restart only |
| Checkpoint exists but cannot be loaded or has an unsupported schema | `Checkpoint unreadable` | Fresh restart only; preserve the bad artifact until user action |
| Checkpoint and destination fail restore consistency checks | `Resume blocked — files differ` | Show restore reason and offer fresh restart |
| Stream transfer paused/failed/interrupted | `Not resumable — stream transfer` | Fresh restart only |
| Completed, destination present | `Completed` | Open file/folder; redownload requires confirmation |
| Completed, destination unexpectedly absent | `Completed record — file missing` | Offer fresh restart; do not claim open-file availability |
| Cancelled with delete-partial | `Cancelled — local data deleted` | Fresh start only; this is not reported as unexpected file loss |
| Cancelled with keep-partial | `Cancelled — partial data kept` | Resume if a valid checkpoint exists |

The `CheckpointRestoreLogic` result is used for resume eligibility; the application does not invent a second set of restore rules.

### 7.2 Chunk meaning

| Engine state | Presentation |
|---|---|
| `Pending` | Not written; awaiting dispatch or re-fetch after pause |
| `InFlight` | Currently being fetched; not yet durable as a completed chunk |
| `Written` | Engine/checkpoint records the complete chunk as written |
| `Failed` | Chunk failed; job failure follows retry exhaustion |
| `Cancelled` | Chunk cancelled/pruned; not treated as downloaded |

An offline checkpoint can only prove `Written` versus not-written. Offline cells must not claim to show live `InFlight` or partial-byte progress.

### 7.3 Colored cube visualization

The Avalonia application deliberately retains the Dear ImGui downloader's colored-cube visualization. The cube map must not be replaced by a plain list, a monochromatic heat map, or a generic progress bar.

| State | Required color and appearance |
|---|---|
| Pending | Muted slate-blue filled cube, corresponding to the legacy RGB `(0.30, 0.38, 0.48)` |
| In flight | Amber/yellow filled cube, corresponding to legacy RGB `(0.95, 0.72, 0.20)` |
| Written | Phosphor green filled cube, corresponding to legacy RGB `(0.30, 0.85, 0.45)` |
| Failed | Red filled cube, corresponding to legacy RGB `(0.95, 0.30, 0.30)` |
| Cancelled | Dimmed gray filled cube, corresponding to legacy RGB `(0.40, 0.40, 0.40)` |

These semantic roles must be exposed as theme resources so they remain coherent in the Pip-Boy theme. The legacy RGB values define the intended visual relationship; implementation may make contrast-adjusted equivalents while preserving the five distinct colors and obtaining contrast review.

Each cube is a visible filled block, not just a colored character. Small gaps and a restrained border/highlight give the grid the tactile block/cube appearance of the reference UI; expensive 3D rendering, glow, and CRT effects are not required. At sizes large enough for individual hit testing, hovering or focusing a cube shows its chunk index, inclusive byte range, and state. Very large maps aggregate neighboring chunks into visible buckets, label the aggregation, and retain the exact virtualized chunk list. The overview shows the same cube map at compact size, and the Chunks tab provides the larger interactive grid.

### 7.4 Progress semantics

- `Progress >= 0` produces a determinate bar and percentage.
- `Progress < 0` produces an indeterminate indicator and downloaded-byte count.
- `RangeDiscovery` is labelled `discovering size` until its terminator establishes the total.
- `Stream` always explains that it is sequential and non-resumable; it does not show a fake chunk map.
- ETA is hidden/dashed when size is unknown, speed is zero, or the item is not actively downloading.

## 8. Command behavior

| Command | Availability and behavior |
|---|---|
| New download | Always available; validates and creates one catalog item |
| Pause | Live `Downloading` job only; awaits the engine acknowledgement |
| Resume | Live `Paused` job uses `ResumeAsync`; valid persisted item uses `ResumePersistedAsync` |
| Retry / restart | Failed, interrupted, missing, or cancelled item; resumes valid chunks or explicitly starts fresh according to artifact state |
| Cancel and keep partial | Non-terminal live job; calls `CancelAsync(jobId, false)` and preserves resumable data when supported |
| Cancel and delete partial | Non-terminal live job; confirmation, then `CancelAsync(jobId, true)` |
| Remove from history | Inactive item only; deletes the catalog record but preserves destination and checkpoint |
| Delete local artifacts | Inactive item only; separately confirmed and names destination plus `.ftxmeta`; does not implicitly remove unrelated files |
| Clear history | Removes all inactive entries after confirmation; active/paused entries remain; files and checkpoints remain |
| Open file | Completed and present only |
| Open containing folder | Existing parent directory only |
| Copy URL | Any item with a source URL |
| Refresh status | Reconciles selected item or all catalog items without starting network work |
| Import checkpoints | User selects a folder; imports non-recursive `.ftxmeta` discoveries not already represented |

Paused jobs count as active for purposes of client disposal and settings application. Removing a paused item from history is disabled until it is resumed to a terminal state or cancelled, because silently disposing its runner would change its lifecycle.

Command buttons disable while their asynchronous operation is outstanding. A `false` acknowledgement triggers status reconciliation and a useful message rather than displaying a false success.

## 9. Shutdown and restart experience

1. Closing the window requests cooperative application shutdown.
2. The app prevents immediate process teardown while it saves the latest catalog state and disposes the transfer client on a background path with a visible short `Saving transfer state…` indication.
3. Engine shutdown aborts runners and flushes resumable checkpoints. The app does not relabel this as a user pause.
4. On next startup, previously live records become `Interrupted` until file/checkpoint reconciliation determines the exact display state.
5. Manual resume is the default. When the user enables `Automatically resume interrupted resumable downloads`, startup first reconciles every item and then resumes only valid interrupted ranged downloads.
6. Stream jobs never auto-resume because the engine cannot checkpoint them.

A crash cannot guarantee a final catalog write. The checkpoint is authoritative for resumable chunk data; catalog values are only last-known presentation data.

## 10. Settings design

### 10.1 Application settings

- Default download directory.
- Startup resume policy: manual by default, with opt-in automatic resume for valid interrupted ranged downloads (BD-02).
- Primary theme color: phosphor green or amber.
- Selected filter and sort preference.
- Confirmation preferences may suppress only non-destructive history removal, never artifact deletion or overwrite.

### 10.2 Engine settings

Expose the supported `FileTransferSettings` fields with validation and units:

- Chunk size.
- Maximum channels per job.
- I/O buffer size.
- Per-chunk retries and maximum retry delay.
- Connect/probe timeout.
- Stream fallback default.
- Checkpoint writes and minimum checkpoint interval.
- User-Agent.
- Default checksum algorithm.

Disabling checkpoints displays a clear warning: ranged transfers will not be resumable after restart. There is no whole-body timeout setting because the engine deliberately does not have one.

Engine settings are client-wide. Changes are saved immediately but applied only when no job is queued, probing, downloading, paused, finalizing, or verifying. The UI offers `Apply when idle` and explains `Applies after restart / when all transfers are idle`; it never disposes a client with paused or active work merely to apply settings.

## 11. Visual and accessibility language

- Use `PipboyTheme` as the sole base application theme.
- Default primary color is phosphor green; amber is a built-in alternative.
- Use Pipboy dynamic resources for backgrounds, surfaces, text, borders, focus, errors, warnings, and success rather than hardcoded per-control palettes.
- Use monospace for aligned transfer values, URLs, chunk ranges, and identifiers; ordinary explanatory text may use the theme's UI font where available.
- Status labels and icons/patterns accompany all colors. Failed chunks, for example, require both an error treatment and the text `Failed` in the legend/inspector.
- Keep scanlines, flicker, glow, and CRT distortion out of the initial scope. `Pipboy.Avalonia.Fx` is optional later, not required to make the application identifiable.
- Maintain visible focus, full keyboard access to commands and tabs, useful accessible names, and readable layouts at the minimum size and 200% text/display scaling where supported.
- Error messages are selectable/copyable and do not rely on transient toast visibility.

## 12. Approved keyboard model

- `Ctrl+N`: new download.
- `F5`: refresh/reconcile catalog artifacts.
- `Ctrl+F`: focus search.
- `Enter`: open selected details.
- `Delete`: request removal from history, with confirmation and no file deletion.
- `Ctrl+C`: copy selected source URL when focus is not in an editable text control.

Pause/resume/cancel shortcuts are not assigned initially; accidental transfer control is worse than using explicit labelled buttons. Destructive artifact deletion never shares the plain `Delete` shortcut.

## 13. Success criteria for the product experience

The design is successful when a user can perform all of the following without external tools or implementation knowledge:

1. Add a URL, choose a safe destination, and understand the detected transfer mode.
2. Find any retained download after restarting the app.
3. Distinguish a completed file, an unexpectedly missing file, and an intentionally deleted partial file.
4. See exactly which chunks are written and which remain in the colored cube grid, with pending, in-flight, written, failed, and cancelled states visually distinguished.
5. Pause/resume a live ranged transfer and resume it after an app restart.
6. Understand why a stream transfer cannot resume.
7. Recover from a failed or inconsistent transfer without silently deleting data.
8. Remove history without deleting files, or delete files through a separate explicit action.
9. Operate the primary workflow with keyboard and without interpreting color alone.
