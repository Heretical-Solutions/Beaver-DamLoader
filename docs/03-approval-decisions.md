# Beaver DamLoader — Approval and Decision Record

**Status:** approved for implementation  
**Approval date:** 2026-11-29  
**Implementation status:** not started

The owner reviewed the draft and approved all recommended decisions. The product design, technical specification, and implementation handoff use the values below as their normative baseline.

## 1. Approved scope decisions

### BD-01 — Initial platform/runtime target

**Approved:** cross-platform desktop on .NET 10: Windows, Linux, and macOS. Desktop-only UI; no mobile or browser application targets.

Each operating system requires an actual manual verification pass before support is claimed. Compilation alone is not cross-platform verification. Pipboy.Avalonia `1.1.2` targets `net10.0`, so the application and Desktop host use that runtime baseline.

### BD-02 — Startup resume policy

**Approved:** manual resume by default, with an opt-in `Automatically resume interrupted resumable downloads` setting.

Automatic resume applies only after startup reconciliation proves that an interrupted ranged item has a valid checkpoint and destination. Stream, missing-file, corrupt-checkpoint, and inconsistent-checkpoint items never auto-resume.

### BD-03 — Initial feature envelope

**Approved:** focused initial release.

Included: persistent catalog, reconciliation, multiple simultaneous engine jobs, filters/search/sort, exact chunk inspector, checkpoint import, settings, and in-app messages.

Deferred: global queue limits and ordering, native notifications, throughput history graph, scheduling, throttling, browser integration, and authentication/header editing.

### BD-04 — HTTP authentication and custom headers

**Approved:** no authentication/custom-header editor in the initial UI. Support public or otherwise directly accessible HTTP(S) URLs and optional checksums.

Although `TransferRequest.Headers` exists, checkpoints do not persist headers. Persisting Authorization values in the JSON catalog is prohibited; secure credential storage requires a separate approved design.

### BD-05 — Framework dependency strategy

**Approved:** consume the pinned `HereticalSolutions.Networking.FileTransfer` NuGet package at `0.1.0-alpha.1`; use an explicit local feed when an approved remote feed does not carry the required package.

Do not link source files, use direct project references into the sibling Framework checkout, or hardcode machine-specific repository/feed paths. Generated packages and local feeds are ignored artifacts, not committed product content.

## 2. Other approved design decisions

| ID | Approved decision |
|---|---|
| BD-06 | Working folder `products/beaver-damloader/`; display name `Beaver DamLoader`; default namespace `HereticalSolutions.BeaverDamLoader`. Renaming the display name later must not require changing transfer checkpoint data. |
| BD-07 | Product-owned JSON catalog and settings with schema versions, atomic writes, backup recovery, and no SQLite dependency initially. |
| BD-08 | Stable application `DownloadId` is separate from process-local engine `JobId`; retries/restarts retain the stable ID. |
| BD-09 | `Remove from history` preserves files; `Delete local artifacts` is separate and confirmed; `Clear history` affects inactive entries only and preserves files. |
| BD-10 | No automatic history retention limit or cleanup. Only deliberate user removal/clear actions erase catalog records. |
| BD-11 | Phosphor green default plus amber option; no mandatory CRT/scanline/Fx layer; status and chunk meaning never rely on color alone. |
| BD-12 | Main window uses a FlashGet-style filter rail, download master list, and selected-item details/chunk area; initial details are not separate unmanaged floating windows. |
| BD-13 | A bounded drawn chunk map plus a virtualized exact chunk list. Aggregation alone is not accepted as a way to see individual chunks. |
| BD-14 | Manual fresh retry only; no automatic terminal-job restart loop. Existing per-chunk retries remain engine-owned. |
| BD-15 | Checkpoint import is explicit and non-recursive. No whole-drive background discovery. |
| BD-16 | New downloads never silently overwrite an existing destination. Safe name suggestion is the default; overwrite requires explicit confirmation. |
| BD-17 | CommunityToolkit.Mvvm helpers, constructor injection, and no general DI container. |
| BD-18 | A per-user single-instance/catalog lock in the initial release; URL forwarding to an existing instance is deferred. |
| BD-19 | In-app notifications only. No telemetry or cloud synchronization. |
| BD-20 | Legacy Dear ImGui and Unity editor source are interaction references only; no legacy UI code or Unity dependency is imported. |
| BD-21 | The colored cube visualization is mandatory in the overview and Chunks tab: slate-blue Pending, amber InFlight, green Written, red Failed, and dimmed Cancelled filled cubes with gaps, a matching legend, hover/focus details, and bounded aggregation plus exact chunk inspection. |
| BD-22 | The product has its own `eng/` scripts, `.woodpecker/validate.yaml`, pinned CI image configuration, and executable publication for `win-x64`, `linux-x64`, `osx-x64`, and `osx-arm64`, producing archives/checksums under ignored `artifacts/`. The owner will provide the repository URL; repository activation, remote execution, artifact hosting, and release publication are not presumed. |

## 3. Approval outcome

| Decision | Approved value | Date / note |
|---|---|---|
| BD-01 | Windows, Linux, and macOS desktop on .NET 10 | Approved 2026-11-29; manual target-OS verification required |
| BD-02 | Manual resume plus opt-in automatic resume | Approved 2026-11-29 |
| BD-03 | Focused initial release | Approved 2026-11-29 |
| BD-04 | No authentication/custom-header editor | Approved 2026-11-29 |
| BD-05 | Pinned NuGet package with explicit local feed when needed | Approved 2026-11-29 |
| BD-06…BD-20 | Approved as recorded above | Approved 2026-11-29 with the draft |
| BD-21 | Mandatory legacy-inspired colored cube grid | Approved by owner correction on 2026-11-29 |
| BD-22 | Product-local `eng/` and Woodpecker executable CI | Approved by owner correction on 2026-11-29; repository URL pending |

## 4. Post-approval completion

- The selected decisions are normative in the product design and technical specification.
- The README identifies the approved baseline and current non-implemented status.
- [The implementation handoff prompt](04-implementation-handoff.md) is a self-contained implementation assignment with constraints, ordered work, verification gates, prohibited actions, and deliverables.
- No application source, project file, Git mutation, package publication, or release is part of this approval record.
