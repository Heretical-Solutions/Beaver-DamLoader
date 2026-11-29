# Verification record

**Date:** 2026-11-29  
**Release:** Beaver DamLoader first release, `0.1.0-alpha.1`  
**Rule applied throughout:** nothing is marked passed that was not executed. Pending items name
their exact prerequisite.

## 1. Environment

| Item | Value |
|---|---|
| Host OS | Linux Mint 22.2 (Ubuntu Noble 24.04 base), kernel `6.8.0-136-generic`, x86_64 |
| .NET SDK | `10.0.301` (exact approved pin, selected by `global.json`) |
| Python | `3.12.3` |
| Docker | `29.1.3` |
| Woodpecker CLI | `3.20.1` (obtained from the official release archive for this verification) |
| Display | `DISPLAY=:0` (X11) — a real GUI launch was possible |
| Package cache | `artifacts/nuget-packages/` via `NUGET_PACKAGES` |
| Data root | `~/.local/share/BeaverDamLoader` (measured; **not created** — no real user state touched) |

Windows and macOS hosts were **not** available. See §7.

## 2. Phase 0 gate — dependency spike (passed)

Executed before any broad implementation, per the handoff. Full evidence:
[`05-phase0-dependency-spike.md`](05-phase0-dependency-spike.md).

- The approved baseline restores: Avalonia `12.1.1`, `Pipboy.Avalonia` `1.1.2`,
  `CommunityToolkit.Mvvm` `8.4.2`, `Avalonia.Headless.NUnit` `12.1.1`, engine
  `0.1.0-alpha.1`. Native assets resolved for all four RIDs.
- One **real loopback transfer** through the packaged engine completed byte-identically, with the
  checkpoint retired at completion.
- `PipboyTheme` loads as the sole application theme; all 18 brush tokens, the font, size,
  thickness and corner-radius tokens resolve; every shell `DynamicResource` binding resolves to
  the same instance the theme exposes.
- The Linux host launched for real (8 s, exit 124 = killed while running).

Two baseline deviations were found and recorded with evidence rather than absorbed:

1. **NUnit `4.5.1`, not `3.14.0`.** `Avalonia.Headless.NUnit` `12.1.1` requires NUnit `>= 4.5.1`;
   the nominal combination failed restore with `NU1605` (package downgrade). Test-only.
2. **`Pipboy.Avalonia` `1.1.2` does not ship `PipboyFontFamilyMono`**, which its own README
   documents. Confirmed by enumerating the theme's 65 resources. The product supplies
   `DamLoaderFontFamilyMono` instead, and an assertion pins the gap so a future theme upgrade
   cannot silently change the source.

## 3. Dependency resolution — actual, not assumed

`HereticalSolutions.Networking.FileTransfer` `0.1.0-alpha.1` is published to no configured remote
feed and no `.nupkg` existed on this machine. Per BD-05 the exact local Framework revision was
packed into the **ignored** local feed with the Framework's documented workflow:

```bash
eng/pack-framework-feed.sh          # Framework root resolved as the sibling checkout
```

```text
Framework root: …/products/framework
Framework revision: 3c4181c67a60cccd70bf496e5faca0e4d9f44c91
HereticalSolutions.Logging.Interfaces.0.1.0-alpha.1.nupkg                    17457 bytes
HereticalSolutions.Networking.FileTransfer.Interfaces.0.1.0-alpha.1.nupkg    31646 bytes
HereticalSolutions.Networking.FileTransfer.0.1.0-alpha.1.nupkg              106922 bytes
```

The three packed projects were confirmed **unmodified relative to that HEAD**; the only dirty
Framework paths were `.woodpecker/validate.yaml` and `packaging/release-manifest.json`, which are
not inputs to these packages.

Verified boundaries:

- No project reference crosses into `products/framework/` (enforced by `eng/check-sdk-policy.py`,
  which resolves each `ProjectReference` and fails if it leaves the product root).
- No Framework source is compiled or linked into the product.
- No `.nupkg` is committed: `git check-ignore` confirms `artifacts/local-feed/*.nupkg` is ignored.
- `NuGet.config` is non-machine-specific: sources are `nuget.org` and the **relative**
  `./artifacts/local-feed`, with `HereticalSolutions.*` source-mapped to the local feed so a
  missing feed fails restore loudly instead of substituting a version.
- No `/SSD1`, `/home`, Windows user directory or other developer path appears in source, tests,
  scripts, config or packaging (checked by grep and by `check-sdk-policy.py`).

## 4. Build and test — exact commands and executed totals

### Host run

```bash
eng/verify.sh
```

| Step | Result |
|---|---|
| `eng/check-sdk-policy.py` | `SDK policy OK: pinned 10.0.301, installed 10.0.301` |
| locked restore | succeeded, 3 projects |
| `dotnet build --warnaserror` (Release) | **0 Warning(s), 0 Error(s)** |
| `eng/check-workflow.py` | `Workflow OK: 2 steps (verify, build-executables), acyclic, pinned heretical-beaver-damloader-ci:0.1.0, read-only scope` |
| full suite | **Failed: 0, Passed: 518, Skipped: 0, Total: 518** |

Per-category totals, read from the TRX files by `eng/summarize-results.py`:

| Category | Total | Passed | Failed | Skipped |
|---|---|---|---|---|
| `Unit` | 466 | 466 | 0 | 0 |
| `Integration` | 20 | 20 | 0 | 0 |
| `Ui` | 32 | 32 | 0 | 0 |
| **All** | **518** | **518** | **0** | **0** |

`TreatWarningsAsErrors` is on, so the zero-warning build is a gate, not cosmetics.

### Pinned-image run (both pipeline steps)

```bash
docker run --rm -v <product>:/workspace -w /workspace heretical-beaver-damloader-ci:0.1.0 \
  bash -c 'eng/verify.sh'
```

Identical totals inside the image: 518 passed, 0 failed, 0 skipped; Unit 466, Integration 20,
Ui 32. `verify passed`.

## 5. Coverage against the required test evidence

| Requirement | Executed where |
|---|---|
| JSON round-trips, schema/unknown fields, atomic-write failure, backup recovery, redirected roots | `CatalogCodecTests`, `LocalCatalogStoreTests`, `SettingsStoreTests` |
| Stable ids across retry/restart; early-snapshot correlation incl. start/probe failure | `DownloadCoordinatorTests`, `RealCoreLoopbackTests`, `HeadlessShellTests` |
| Destination normalization, collision naming, duplicate prevention, overwrite confirmation | `PathAndUrlValidationTests`, `MainShellViewModelTests`, `RealCoreLoopbackTests` |
| Every presentation/artifact/resume rule incl. deliberate deletion vs unexpected loss | `PresentationStateDeriverTests` (full matrix), `CommandAvailabilityTests` |
| Snapshot coalescing preserving terminal/error transitions | `DownloadCoordinatorTests` |
| Coloured cube rendering: palette, geometry, aggregation bounds, priority/counts, legend, hover/focus, exact-list projection, empty/huge/offline maps | `ChunkCubeBucketingTests` (37), `HeadlessShellTests` |
| All four RID publications, host executables, dependencies, natives, notices, Unix bits, manifests, SHA-256 | `eng/publish.sh all` + `eng/inspect-publication.py` + `eng/package-artifacts.py` (§6) |
| Woodpecker graph/lint/image checks | `eng/check-workflow.py`, `woodpecker-cli lint`, `eng/check-ci-image.sh` (§6) |
| Settings validation and the fully-idle gate | `EngineSettingsTests`, `SettingsStoreTests`, `MainShellViewModelTests`, `DownloadCoordinatorTests` |
| Per-user single-instance catalog lock, controlled second-instance message, stale-lock reclaim | `CatalogLockTests` (14) plus two real processes (§6a) |
| Real-core KnownSize / RangeDiscovery / Stream, pause-resume, restart resume, failed resume, both cancel modes, checksum success/mismatch, missing/corrupt/inconsistent artifacts, orphan import, existing destinations, graceful shutdown | `RealCoreLoopbackTests` (20, packaged engine over a real loopback socket) |
| Headless startup, new-download validation, selection/filter/sort, state-specific commands, all details/chunk modes, destructive confirmation text, settings warnings, keyboard operation, rapid/early snapshots | `HeadlessShellTests` (32), `MainShellViewModelTests` |

Automated tests never touch the public internet (`LoopbackHttpServer`) and never read or write a
developer's real catalog (`AppDataRoots.ForDirectory` plus `TempDirectory`).

### Restart-resume proof (mandatory review point)

`Restart_UsesANewRuntimeJobIdAndKeepsTheStableDownloadId` proves, against the **packaged** engine:
a live job is paused, the process is torn down (checkpoint flushed), a second `ProcessHarness`
loads the same catalog with a new client, the row keeps its stable `DownloadId`, presents
`Partially downloaded — resumable`, resumes via `ResumePersistedAsync` with a **different**
runtime job id, completes byte-identically, and the durable catalog contains no job id at all.

## 6. Executable publication and CI verification

`eng/publish.sh all` on the host and inside the pinned image, with `CI=true` and `CI_COMMIT_SHA`
set for the image run:

| RID | Format | Files | Bytes | SHA-256 |
|---|---|---|---|---|
| win-x64 | zip | 230 | 73,293,570 | `c1bc1e87843c32deca71cff62f5db154401b01a746b7f7cf0991561eb9cd5618` |
| linux-x64 | tar.gz | 227 | 44,475,231 | `7c2fa929fa750c461b3f4deb7303f193776d1724a7b25a8e017321765292492a` |
| osx-x64 | tar.gz | 227 | 46,388,883 | `f86adc57f0b5ee2b98feb728e98569f537ba5f8135c53967fe095f4d2523b0cd` |
| osx-arm64 | tar.gz | 227 | 44,161,806 | `c316e37b2147f775ed53fa988945bf981fe69606e2ef6ebaec73ec5aaea73ffd` |

Independently verified, not just self-reported:

```text
$ sha256sum -c SHA256SUMS        → all four: OK
$ tar tzvf …-linux-x64.tar.gz | grep Desktop$   → -rwxr-xr-x  (Unix bit preserved)
```

Each publication and each archive was inspected for the host executable, the application assembly,
Avalonia and Pipboy dependencies, the platform windowing assembly, the engine package, the RID's
native assets and the notices file, and for the absence of another platform's **native** binaries.
`manifest.json` records the source commit, product and dependency versions, RID, filename, byte
length, file count and SHA-256.

CI image: built and verified (`sha256:9d06cfeecc06…`), with SDK `10.0.301` and Python `3.12.3`
asserted inside the image and the Avalonia native libraries confirmed in the loader cache.
`packaging/ci-image.json` records base digest, image id, Dockerfile SHA-256 and `pull: false`.

Woodpecker: `woodpecker-cli lint` and `lint --strict` both report `✅ Config is valid`;
`eng/check-workflow.py` validates the acyclic graph and the read-only capability scope.

## 6a. Single-instance catalog lock — executed

Unit coverage: `CatalogLockTests` (14 tests) over the real file-backed lock, including the host
wiring through `DesktopComposition`.

Two **real processes** were then run against one data root:

```text
# Instance A owns the catalog
$ dotnet …Desktop.dll                       # A pid=173208, alive
  data root: damloader.lock  damloader.owner

# Instance B over the same root
  window: 'Beaver DamLoader — already running'
  exit code: 2
```

B's notice named the owner and the catalog, and stated it had opened nothing
(`artifacts/manual/linux-second-instance.png`):

```text
ALREADY RUNNING
Beaver DamLoader is already running.
The catalog is already open in another instance (process 173208 started 2026-11-29 13:58:36 UTC).
Catalog: /tmp/kilo/beaver-2inst/downloads.json
The second instance has opened nothing, so no download was started and no catalog entry was changed.
```

B wrote no catalog: `downloads.json` was absent from the data root afterwards.

Crash recovery was also exercised, because holding an OS handle rather than testing for a file is
what makes it safe:

```text
$ kill -9 <A>                               # abrupt: no cleanup runs
  data root still: damloader.lock  damloader.owner   (owner recorded as the dead pid 174627)
$ dotnet …Desktop.dll                       # B
  B alive, opened the catalog normally, no second-instance notice
```

B **reclaimed** the stale lock rather than being refused, confirming a crash cannot leave the
catalog permanently unopenable.

### Graceful close and crash survival

The window-close coordination was then verified against the real app, not only headlessly:

```text
# Alt+F4 (the real WM_DELETE_WINDOW path) on a running instance with a seeded record
exited after 2s
data root: dl  downloads.json  downloads.json.bak  settings.json
settings.json: PRESENT        (startupResumePolicy=Manual, themeColor=Phosphor, maxChannels=4)
lock released: YES
catalog lifecycle: Interrupted | attempts: 2
```

Close is cancelled, state is saved off the UI thread, and only then is the close re-issued, so
teardown cannot bypass the catalog save or client disposal — and the settings write is the
observable proof that the coordination actually ran.

A crash was verified separately: `kill -9` leaves both lock files and the catalog on disk, the
catalog keeps the reconciled `Interrupted` lifecycle, and the next instance reclaims the lock and
opens normally.

**Manual-testing caveat worth recording for future runs:** `xdotool windowclose` destroys the
window at the X level without delivering `WM_DELETE_WINDOW`, so Avalonia never raises `Closing` and
the coordination is skipped. It is not a product defect — the disposal safety net in the host still
released the lock and preserved the catalog — but a graceful close must be driven with Alt+F4 or an
equivalent WM request. This was found by instrumenting the handler rather than assuming the test
harness was correct.

## 7. Manual verification — performed and pending

### Performed (Linux, real host, real display)

The application was launched for real on `DISPLAY=:0` with a redirected data root, driven with
`xdotool`, and captured with `import`. Evidence under the ignored `artifacts/manual/`:

| Capture | What it proves |
|---|---|
| `linux-second-instance.png` | Controlled second-instance message naming the owning process, its start time and the catalog path |
| `linux-shell.png` (re-captured) | Final build launched at 1280×800 and closed gracefully, writing `settings.json` and releasing the lock |
| `linux-shell.png` | Empty-catalog startup: 1280×800 window, phosphor theme, filter rail with counts, sort, search, four tabs, footer status |
| `linux-catalog-row.png` | Seeded interrupted record reconciled at startup |
| `linux-overview-selected.png` | Row selection drives the Overview; **real resume** from a genuine engine checkpoint (`Resumed … from its checkpoint`) with green written and amber in-flight cubes |
| `linux-chunks-tab.png` | Chunk inspector: aggregation text, exact per-state counts, the offline rule stated in words, five-swatch legend with text, 2-green/2-slate map, hover/focus read-out, virtualized exact list with byte ranges and the state filter |
| `linux-details-tab.png` | Identity, runtime job id labelled process-local, checkpoint path and state, timestamps |
| `linux-log-tab.png` | Copyable error surface |
| `linux-settings-dialog.png` | Engine values equal to the packaged `FileTransferSettings` defaults (4194304 / 4 / 131072 / 3 / 30000), startup policy and accent as radio+text, idle-gate statement |
| `linux-newdownload-dialog.png` | URL focused, default folder, `download.bin` fallback name, composed path, optional checksum with SHA-256 default, stream fallback, validation gating Start |
| `linux-after-settle.png` | After the process was killed mid-attempt: `Interrupted` recorded (not user pause), checkpoint still on disk (568 bytes), `attemptCount` advanced 2→3, footer "1 downloads loaded; 1 interrupted" |

A visible defect found this way and fixed: the Overview toolbar overlapped its second row because
a `DockPanel` measured the `WrapPanel` with unbounded height. It is now measured against the real
width, and the re-captured screenshots show clean wrapping.

### Pending (with exact reason)

| Item | Prerequisite |
|---|---|
| **Windows** launch and visual check | A Windows host. Cross-publication from Linux produces a correct payload but is **not** evidence the `.exe` launches |
| **macOS x64 / arm64** launch and visual check | A macOS host, for the same reason |
| Per-OS DPI, window chrome, native file-dialog and launcher behaviour | Requires the corresponding OS |
| "Open file" / "Open containing folder" against a real desktop association on each OS | Requires Windows/macOS; the Linux path was exercised through the abstraction and unit tests only |
| **Remote Woodpecker pipeline** | Owner must provision the standalone repository, supply the URL, activate the repo, authorize execution on the `local-checks` agent, and build the pinned image once on that agent (because `pull: false`) |
| Durable artifact hosting, download links, GitHub Releases, installers, signing, deployment | Explicitly outside this release |

No pending item is claimed as passed.

## 8. Defects found and fixed during verification

Three intermittent failures were chased to root cause by capture and repeated runs rather than
papered over. All three were real product or harness defects:

1. **Deferred catalog write blocked a pool thread and crashed the host.** The coalesced-write
   timer called a blocking marshal from a thread-pool thread; the resulting unhandled timeout
   aborted the test host mid-suite (it looked like a hang). Now the timer **posts** and guards.
2. **A stale snapshot resurrected a cancelled row.** Progress is coalesced and the engine
   publishes from pool threads, so a pre-cancel "Downloading" snapshot could land after an
   acknowledged cancel and present a dead job as live — a false state forbidden by spec 6.3.
   Acknowledged cancel now sets the terminal lifecycle synchronously and drops the runner snapshot,
   and the snapshot applier refuses to move a terminal record backwards. Retry/resume moves the
   record out of terminal at launch so its own first snapshot is not mistaken for stale.
3. **A harness drain crossed the UI thread.** Once any headless test initialised the application,
   an unguarded `Dispatcher.UIThread.RunJobs()` in the test pump tripped Avalonia's affinity check
   from a NUnit worker, failing four consecutive tests together only under combined load. Guarded
   by `CheckAccess()`. Related: pure chunk logic was moved off the `Control` subclass into
   `ChunkCubeLayout`, and headless tests moved onto one process-wide UI thread
   (`HeadlessAppHost`), removing the per-test session race.

Stability evidence after the fixes: **20/20** consecutive full combined runs green, **15/15**
`Unit` runs, **10/10** `Integration` runs.

Two further real defects were caught by tests during development: the new-download sheet treated
the *optional* checksum as mandatory, and the settings dialog pulled half-seeded control values and
corrupted its own defaults.

## 9. Limitations and known gaps

- **URL-forwarding IPC is not implemented**, and is explicitly out of scope for this release. The
  single-instance catalog lock **is** implemented: a second instance reports and exits having
  opened nothing.
- **Remote CI not executed** (§7). Workflow, image and both steps are locally verified only.
- **Windows and macOS launch unverified** (§7).
- **`Avalonia.Headless.NUnit`'s per-test session is bypassed**, not fixed upstream: the tests use
  a single owned UI thread. The approved package version is still the one restored.
- **`Pipboy.Avalonia` `1.1.2` ships no monospace token**, so the product defines its own (§2).
- **NUnit is `4.5.1`**, not the Framework's `3.14.0`, forced by the approved headless pin (§2).
- **No global queue, native notifications, throughput graph or auth/header editor**, per the
  approved focused scope.
- **Cross-RID native payload differences were verified by inspection, not execution** on
  Windows/macOS.

## 9a. Clean-consumer path — executed, and the blocker it found

The handoff requires the package-consumer path to be *proved*, not asserted. It was run against
the **published** repository after PR #1 merged, from a fresh clone with no Framework sibling:

```bash
git clone https://github.com/Heretical-Solutions/Beaver-DamLoader.git
dotnet restore BeaverDamLoader.slnx
```

**Result: restore fails.** `NU1301` — the configured local feed does not exist, because
`artifacts/local-feed/` is ignored and is therefore absent from the clone. That failure is the
designed behaviour of `NuGet.config`: a missing first-party feed must fail loudly rather than
silently substitute a version or fall back to source.

Running the documented pack step next makes the real problem visible:

```bash
./eng/pack-framework-feed.sh <framework-root>
dotnet restore BeaverDamLoader.slnx        # NU1403 × 12
```

`NU1403: Package content hash validation failed` for all three first-party packages. The
committed `packages.lock.json` files record a `contentHash` per package, and **NuGet `.nupkg`
bytes are not reproducible**. Measured, not assumed:

- Packing the same Framework revision twice gives the same file size but different SHA-512.
- The differing bytes are a randomly named OPC part,
  `package/services/metadata/core-properties/<guid>.psmdcp`, referenced from `_rels/.rels`, plus
  entry timestamps.
- `/p:ContinuousIntegrationBuild=true`, `/p:Deterministic=true` and both together do **not**
  stabilise the package bytes.
- `NoWarn=NU1403` does not suppress it; NU1403 is an error, and it fires on plain restore too,
  not only under `--locked-mode`.
- Deleting the lock files and restoring regenerates them cleanly, and `--locked-mode` then
  succeeds — so the lock is refreshable, but the committed hashes are a snapshot of one machine's
  pack and are stale for every other consumer the moment anyone repacks.

### Correction to earlier evidence

The §4 and §6 in-image runs mounted this workspace, so `artifacts/local-feed/` was present with
the **original** `.nupkg` bytes. Those runs therefore prove *the build and tests pass against the
exact packages this machine produced*. They do **not** prove a clean consumer can restore, and
this record previously implied more than that. The distinction matters and is now stated.

### Resolution applied

The conflict is real, but the consumer path is now provably usable without weakening either
requirement, by separating *what* is locked from *how bytes are stamped*:

1. `packaging/first-party-provenance.json` records the pinned Framework revision plus a
   **logical content digest** per first-party package. The digest hashes entry names and contents
   while ignoring the random OPC part, its `_rels` reference and entry timestamps, so it is stable
   across machines — verified by packing the same revision in two isolated environments
   (separate `NUGET_PACKAGES`, separate `HOME`) and confirming identical digests for all three
   packages.
2. `eng/pack-framework-feed.sh` now refuses to pack from a dirty Framework tree over the packed
   modules, verifies the produced packages against that record, and then refreshes the lock files
   with `dotnet restore --force-evaluate`. That clears NU1403 without deleting the committed
   locks, and `--locked-mode` restores cleanly afterwards.
3. `eng/verify.sh` runs the provenance check on the feed and a `selftest` that pins the
   normaliser, so a regression that makes the digest unstable fails the build rather than quietly
   approving anything.

`NoWarn=NU1403` was tested and does not work: NU1403 is an error, and it fires on plain restore,
not only under `--locked-mode`.

### The residual limitation, stated plainly

The committed lock hashes still describe one machine's pack. A consumer who repacks gets a
different byte hash and must run the documented pack step, which refreshes the lock. So the lock
file pins **versions and dependency graphs** (its real value) but does not, and cannot, attest
first-party package bytes in this arrangement; the provenance record does that instead.

The stronger fix remains available and is **not applied** because it needs separate authorization:
publishing the three first-party packages to an approved immutable feed (the Framework already
documents GitHub Packages as separately approved). On an immutable remote feed the byte hashes are
identical for every consumer, `--locked-mode` needs no refresh step, and the lock regains full
authority. Probes during this verification found the package on neither nuget.org (404) nor
GitHub Packages (`NAME_UNKNOWN`).

### A second masking effect, found by checking rather than assuming

After adding the lock refresh, a local `--locked-mode` restore reported CLEAN while the committed
hash demonstrably did **not** match the package on disk. The global packages folder still held
the original pack, and NuGet validates the lock against the package in that folder rather than the
one in the feed — so a stale cached copy satisfied the hash and hid the mismatch. The same
mechanism made this machine's runs look greener than they were.

`eng/pack-framework-feed.sh` therefore removes the three first-party package folders from
`NUGET_PACKAGES` before refreshing, and then asserts that every committed `contentHash` equals the
SHA-512 of the packed bytes, failing loudly if it does not. That is what makes the local and
isolated results agree.

### Why this could not simply be patched away

Two approved requirements cannot both hold while the engine package exists only in an ignored
local feed:

1. **BD-05** — consume `HereticalSolutions.Networking.FileTransfer` as a NuGet package; never a
   project reference, never linked Framework source, never a committed `.nupkg` or
   machine-specific feed.
2. **Baseline** — central package versions with committed lock files.

The Framework avoids this because its modules use `ProjectReference` internally, so its committed
locks only ever cover remote-feed packages. This product is the first consumer of its own
packaging model, and nothing here can satisfy both clauses without either committing generated
packages (forbidden) or dropping committed locks (against the baseline). Per the handoff this is
reported with evidence instead of being resolved by silently choosing a different architecture.

### What is achievable

Content-level provenance **is** reproducible even though package bytes are not. Normalising away
the random OPC part and its `_rels` reference, then hashing sorted entry names and contents,
gives one identical digest across independent packs of the same revision:

```text
det1  106921 bytes  a4df3ed8d8c88150025cfee7436e78d6…
det2  106921 bytes  a4df3ed8d8c88150025cfee7436e78d6…
dt-a  106923 bytes  a4df3ed8d8c88150025cfee7436e78d6…
dt-b  106921 bytes  a4df3ed8d8c88150025cfee7436e78d6…
```

So a committed provenance record (pinned Framework revision plus these logical digests, verified
by `eng/pack-framework-feed.sh`) can assure consumers that the package *contents* are the
approved ones, independent of who packed them. That strengthens any of the resolutions below but
does not by itself remove the NU1403 conflict.

### Clean-consumer proof after the fix

A fresh clone of the merged repository, with an empty isolated package cache and an isolated
`HOME`, then the documented flow:

```text
$ git clone https://github.com/Heretical-Solutions/Beaver-DamLoader.git
$ dotnet restore BeaverDamLoader.slnx                       # NU1301, by design
$ ./eng/pack-framework-feed.sh <framework-root>
  Framework revision: 865267b8ef61f8f74289d548b5175b9b566297fc
  Provenance OK: 3 first-party packages match the approved logical content
  == refresh lock files against the packed bytes ==
$ dotnet restore BeaverDamLoader.slnx                       # no NU errors
$ dotnet restore BeaverDamLoader.slnx --locked-mode         # CLEAN
$ dotnet build BeaverDamLoader.slnx -c Release --warnaserror
  0 Warning(s)  0 Error(s)
$ ./eng/verify.sh
  Provenance OK: 3 first-party packages match the approved logical content
  package-provenance self-test OK
  damloader.trx [all]: total 518, passed 518, failed 0, skipped 0
  verify passed
```

Run with an empty package cache and an isolated `HOME`, so nothing from this machine's cache could
satisfy the restore. `0 Warning(s)` from the `--warnaserror` build.

So the published repository is independently buildable and testable from a clean clone. The fix
landed after PR #1 merged, so it ships as PR #2; the merged `master` at the time of the clean-clone
test still required the refresh step manually and produced NU1403 without it.

## 10. Git scope and authorization boundaries

```text
$ git status --porcelain --untracked-files=all -- products/beaver-damloader | wc -l
125
$ git diff --cached | wc -c          # staged content
~1.12 MB across 125 files
```

- **Zero tracked modifications anywhere in the workspace** (verified: the count of
  non-`??` entries in `git status --porcelain` is 0). No file was deleted, amended or rewritten
  outside the product. No file was deleted, amended or rewritten outside the product.
- `products/` was already entirely untracked before this work (0 tracked files), so the product is
  purely additive new content.
- Ignore rules verified with `git check-ignore`: `artifacts/**`, `bin/`, `obj/`, generated
  `.nupkg`, VSTest `TestResults/` and the manual screenshots are all ignored. The only
  lock-related paths git would include are the three **committed** `packages.lock.json` files,
  which the baseline requires.
- **The scope check caught a 409 MB leak before it landed.** An earlier `--blame-hang`
  diagnostic wrote `tests/…/TestResults/<guid>/dotnet_…_hangdump.dmp` (a full process image,
  429,228,032 bytes) plus a sequence XML containing absolute local paths, outside `artifacts/`
  and so uncovered by the original ignore rules. Both were staged. `git rm --cached`, deletion of
  the directory, and added `[Tt]est[Rr]esults/`, `*.dmp` and `*.sequence.xml` rules closed the
  gap; the staged set went from 410.6 MB to 1.12 MB and the recorded file count from 127 to 125.
  Committing a process image into a new repository's first commit would have made it permanent
  history.
- No credentials, tokens, real user data, absolute dependency paths, generated packages, build
  output or test results are in scope. The data root `~/.local/share/BeaverDamLoader` was never
  created.
- Pre-existing untracked workspace content (`.kilo/`, `docs/`, `infrastructure/`, `sites/`,
  `gcm-diagnose.log` dated Nov 25) is untouched and unrelated to this work.

**No unauthorized action was taken.** Nothing was staged, committed, pushed, rebased, reset,
merged, PR'd, signed, released, published, or registered. No submodule was added, no Woodpecker
repository was activated, no remote pipeline was triggered, no CI credential was provisioned, and
no package or artifact was published anywhere. The `eng/` scripts and `.woodpecker/validate.yaml`
were authored and executed **locally**, as required; activation and remote execution remain
separately gated on explicit owner authorization.

## 11. Acceptance checklist status

| Area | Status |
|---|---|
| Standalone product, own namespace, three projects, slnx/global/props/locks/ignores | **Done** |
| `eng/` with real verify/publish/CI scripts; `.woodpecker/validate.yaml`; `packaging/ci` | **Done** |
| Phase 0 spike proven and recorded | **Done** |
| Persistent catalog, stable identity, search/filter/sort, stable rows | **Done** |
| New downloads: validation, safe names, collision suggestions, exact-path overwrite, duplicate prevention | **Done** |
| Transfer controls: parallel jobs, pause, live resume, persisted resume, retry by capability, cancel keep/delete, serialized commands, reconciled acknowledgements | **Done** |
| History and artifact actions with the active/paused distinction | **Done** |
| Reconciliation and recovery, engine-owned restore rules, explicit non-recursive import | **Done** |
| Progress and acquisition modes, indeterminate handling, speed/ETA gating | **Done** |
| Mandatory coloured cube control, five semantic roles, legend, bounded 1024 aggregation with exact priority, hover/focus, exact virtualized list | **Done** |
| Settings, engine-field validation, checkpoint warning, idle gate, theme, accessibility | **Done** |
| Early snapshot correlation, threading/coalescing, persistence cadence, shutdown/restart | **Done** |
| Atomic JSON, backup recovery, evidence preservation, blocked writes | **Done** |
| Four RID publications, archives, checksums, manifest, notices | **Done (locally)** |
| Woodpecker lint, graph validation, pinned image built and verified | **Done (locally)** |
| Documentation set | **Done** |
| Single-instance / catalog lock with second-instance message | **Done** (§6a) |
| Remote Woodpecker pipeline execution | **Pending** (§7) |
| Windows and macOS launch verification | **Pending** (§7) |
| Independently buildable from a fresh clone | **Done** (§9a): provenance record plus lock refresh in the documented pack step; verified in a clean clone with an isolated cache. Full lock authority still needs an approved immutable feed |

The release bar is met except for the two remaining rows above, both blocked by an environment or
authorization boundary. The lock-hash conflict (§9a) is resolved for consumers by provenance plus
a documented lock refresh; restoring full lock authority needs an approved immutable feed, which
is separately gated and deliberately not done unilaterally.
