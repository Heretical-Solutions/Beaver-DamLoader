# Beaver DamLoader

**Status:** first release implemented and verified locally on 2026-11-29. The application, its
tests, its build scripts and its CI configuration all exist and run. Remote CI is **pending**:
the standalone repository has not been provisioned and no pipeline has been executed against a
remote. See [docs/09-verification-record.md](docs/09-verification-record.md) for exactly what
was executed and what was not.

Beaver DamLoader is a standalone desktop download manager built on `HereticalSolutions.Networking.FileTransfer`. It combines a persistent download catalog with parallel chunked HTTP(S) downloads, pause/resume, restart recovery, integrity verification, and a detailed chunk-level view.

The working product name remains reversible without changing the transfer engine or checkpoint format. The approved working identifiers are:

| Item | Value |
|---|---|
| Product folder | `products/beaver-damloader/` |
| Display name | `Beaver DamLoader` |
| Short UI name | `DamLoader` |
| Root/default namespace | `HereticalSolutions.BeaverDamLoader` |
| Product type | Independently buildable Avalonia desktop application |
| Desktop targets | Windows, Linux, and macOS |
| Runtime | .NET 10 (`net10.0`, SDK `10.0.301`) |
| Transfer engine | `HereticalSolutions.Networking.FileTransfer` `0.1.0-alpha.1` NuGet package |
| UI theme | `Pipboy.Avalonia` `1.1.2` on Avalonia `12.1.1` |
| MVVM | `CommunityToolkit.Mvvm` `8.4.2`, constructor injection, no DI container |
| Startup policy | Manual resume by default; opt-in automatic resume for valid interrupted ranged downloads |
| Initial scope | Focused release without a global queue, native notifications, speed graph, or authentication editor |
| Chunk visualization | Mandatory colored filled-cube grid with state legend and exact chunk inspector |
| Build and CI | Product-local `eng/` scripts, pinned CI image, Woodpecker executable builds for all four RIDs |
| Repository | Owner will provide the standalone repository URL; activation/remote CI are not yet performed |

## Build, run, test and publish

All commands are run from this product root and are independent of where the checkout lives.
They resolve their own repository root, use `artifacts/nuget-packages/` as the package cache and
disable .NET telemetry.

```bash
# 1. Make the first-party engine available as a package (BD-05). The Framework revision is
#    packed into an ignored local feed; the product never uses a project or source reference.
#    This also verifies the packages against packaging/first-party-provenance.json and refreshes
#    the lock files, because .nupkg bytes are not reproducible across machines.
eng/pack-framework-feed.sh [framework-root]     # or set HERETICAL_FRAMEWORK_ROOT

# 2. Full verification: policy checks, locked restore, Release build, workflow graph check,
#    and every test with TRX evidence under artifacts/test-results/.
eng/verify.sh                                    # add --quick to skip the loopback category

# 3. Run the application.
dotnet run --project src/HereticalSolutions.BeaverDamLoader.Desktop

# 4. Publish self-contained executables for one RID, or all four, then bundle and checksum.
eng/publish.sh linux-x64
eng/publish.sh all

# 5. CI image: build once per agent, then verify the immutable toolchain. Never a pipeline step.
eng/build-ci-image.sh
eng/check-ci-image.sh
```

The executable host is `src/HereticalSolutions.BeaverDamLoader.Desktop`. Publications land in
`artifacts/publish/<rid>/`, and archives, `SHA256SUMS` and `manifest.json` in
`artifacts/packages/`. Everything under `artifacts/` is ignored; committed `packages.lock.json`
files sit beside their projects.

Verified on Linux Mint 22.2 with SDK `10.0.301`: `eng/verify.sh` reports **518 tests passing**
(Unit 466, Integration 20, Ui 32), zero warnings under `--warnaserror`, and `eng/publish.sh all`
produces all four RID bundles. Both pipeline steps also run green inside the pinned CI image.

## Product thesis

The application should feel like a focused, modern FlashGet-style download manager, not like an editor debug window:

- Opening the application restores the download catalog until the user deliberately removes entries or clears history.
- Active, paused, interrupted, completed, failed, cancelled, missing, and partially downloaded items remain understandable without reading log files.
- Selecting an item reveals its source, destination, acquisition mode, progress, speed, ETA, error, and a grid of colored chunk cubes: slate-blue pending, amber in flight, green written, red failed, and dimmed cancelled.
- Pause/resume works both within the current process and from valid `.ftxmeta` checkpoints after restart.
- Removing history and deleting local data are separate, explicit operations.
- The Pip-Boy presentation remains readable and operational: status is never communicated by color alone, and decorative CRT effects are not required for the core experience.

## Documentation

Approved design and specification:

1. [Product and interaction design](docs/01-product-design.md) — vision, screens, workflows, status semantics, commands, visual language, and scope.
2. [Technical implementation specification](docs/02-implementation-specification.md) — architecture, catalog model, core integration, persistence, colored cube rendering, executable publication, Woodpecker CI, testing, delivery phases, and acceptance criteria.
3. [Approval and decision record](docs/03-approval-decisions.md) — approved decisions and review outcome.
4. [Implementation handoff prompt](docs/04-implementation-handoff.md) — self-contained task prompt for the implementation agent.
5. [Phase 0 dependency spike record](docs/05-phase0-dependency-spike.md) — executed evidence that the approved baseline restores, builds and runs, with the two baseline deviations found and why.

Implementation and operations:

6. [CI and packaging](docs/06-ci-and-packaging.md) — `eng/` entry points, the pinned CI image, workflow lint, artifact contents and locations, read-only feed credentials, and the distinction between local publishing and an actual Woodpecker pass.
7. [User guide](docs/07-user-guide.md) — catalog, status meanings, resume, cancellation, deletion, checksums and startup behaviour.
8. [Developer guide](docs/08-developer-guide.md) — the actual architecture, correlation and threading design, and the package/local-feed consumer workflow.
9. [Verification record](docs/09-verification-record.md) — what was executed with evidence, and every item still pending.

Repository-root records, following the product-repository convention:

- [LICENSE](LICENSE) — MIT, matching the Framework product.
- [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) — the licence record of the actual restored runtime and test dependency closure, split into shipped first-party, shipped third-party and test-only.
- [AGENTS.md](AGENTS.md) — architecture invariants, the approved baseline and its two recorded deviations, build/CI contract, and completion boundaries.

The handoff prompt authorizes implementation work only when the owner supplies it to an implementation agent. It does not authorize Git mutations, package publication, installer signing, or releases.

## Source references inspected

- Current transfer core: `products/framework/modules/Networking.FileTransfer/`.
- Legacy Dear ImGui interface: `Networking.File transfer.Unity/UI/Editor/ImGuiFileDownloaderContent.cs` in `Heretical-Unity-Projects`.
- Current transfer module's former Unity editor interface: `Networking.FileTransferV2.Unity/UI/Editor/FileTransferEditorWindow.cs` and `TransferFormatting.cs` in the same source repository.
- Theme source and packages: [NeverMorewd/Pipboy.Avalonia](https://github.com/NeverMorewd/Pipboy.Avalonia), with stable release `1.1.2` as the approved baseline rather than the moving `main` branch.

The legacy interfaces are design references only. No Unity, ImGui.NET, DearImGui, or legacy V1 source dependency is included in the approved product design.
