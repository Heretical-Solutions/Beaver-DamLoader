# Beaver DamLoader — Phase 0 dependency spike record

**Document status:** executed evidence  
**Date:** 2026-11-29  
**Purpose:** prove the approved baseline restores, builds, runs a real transfer through the
packaged engine, and loads the approved theme before any broad implementation begins
(handoff section 9, Phase 0).

Everything below is actual executed output from this workstation, not a plan.

## 1. Environment

| Item | Value |
|---|---|
| Host OS | Linux Mint 22.2 (Ubuntu Noble 24.04 base), kernel 6.8.0-136-generic, x86_64 |
| .NET SDK | `10.0.301` (exact approved pin, selected by `global.json`) |
| Python | 3.12.3 |
| Package cache | `artifacts/nuget-packages/` (product-local, via `NUGET_PACKAGES`) |
| Display | `DISPLAY=:0` (X11) — a real GUI launch was possible |

`dotnet --version` inside the product root printed `10.0.301`.

## 2. First-party package resolution

`HereticalSolutions.Networking.FileTransfer` `0.1.0-alpha.1` is not published to any
configured remote feed, and no `.nupkg` existed anywhere on this machine. Per BD-05 the
exact local Framework revision was packed into an explicitly configured **ignored** local
feed (`artifacts/local-feed/`), using the Framework's documented pack workflow.

The Framework working tree at pack time was branch `feat/persistence-core`, HEAD
`3c4181c67a60cccd70bf496e5faca0e4d9f44c91`. `git status` confirmed the three packed projects
(`modules/Networking.FileTransfer/src/*`, `modules/Logging.Interfaces/src/*`) were
**unmodified** relative to HEAD; the only dirty Framework paths were
`.woodpecker/validate.yaml` and `packaging/release-manifest.json`, which are not inputs to
these packages.

Commands executed from the Framework root:

```bash
export NUGET_PACKAGES=<framework>/artifacts/nuget-packages
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

dotnet pack modules/Logging.Interfaces/src/HereticalSolutions.Logging.Interfaces/HereticalSolutions.Logging.Interfaces.csproj \
  --configuration Release --output <product>/artifacts/local-feed

dotnet pack modules/Networking.FileTransfer/src/HereticalSolutions.Networking.FileTransfer.Interfaces/HereticalSolutions.Networking.FileTransfer.Interfaces.csproj \
  --configuration Release --output <product>/artifacts/local-feed

dotnet pack modules/Networking.FileTransfer/src/HereticalSolutions.Networking.FileTransfer/HereticalSolutions.Networking.FileTransfer.csproj \
  --configuration Release --output <product>/artifacts/local-feed
```

Actual output: three packages created, each targeting `netstandard2.1` + `net8.0`:

```text
HereticalSolutions.Logging.Interfaces.0.1.0-alpha.1.nupkg                       17459 bytes
HereticalSolutions.Networking.FileTransfer.Interfaces.0.1.0-alpha.1.nupkg       31648 bytes
HereticalSolutions.Networking.FileTransfer.0.1.0-alpha.1.nupkg                 106922 bytes
```

`NuGet.config` maps `HereticalSolutions.*` exclusively to the relative local feed, so a
missing feed fails restore loudly instead of substituting a version or falling back to
source references. No project reference crosses into `products/framework/`, no Framework
source is compiled into the product, and no `.nupkg` is committed.

## 3. Actual restored dependency closure

Locked restore produced `packages.lock.json` for all three projects. Resolved versions:

| Package | Approved baseline | Actually restored |
|---|---|---|
| `Avalonia` | 12.1.1 | **12.1.1** |
| `Avalonia.Desktop` | 12.1.1 | **12.1.1** |
| `Avalonia.Headless` | (transitive) | 12.1.1 |
| `Avalonia.Headless.NUnit` | 12.1.1 | **12.1.1** |
| `Pipboy.Avalonia` | 1.1.2 | **1.1.2** |
| `CommunityToolkit.Mvvm` | 8.4.2 | **8.4.2** |
| `HereticalSolutions.Networking.FileTransfer` | 0.1.0-alpha.1 | **0.1.0-alpha.1** |
| `HereticalSolutions.Networking.FileTransfer.Interfaces` | transitive | 0.1.0-alpha.1 |
| `HereticalSolutions.Logging.Interfaces` | transitive | 0.1.0-alpha.1 |
| `Microsoft.NET.Test.Sdk` | Framework-style | 17.14.1 |
| `NUnit` | Framework-style | **4.5.1** — see §5.1 |
| `NUnit3TestAdapter` | Framework-style | 4.6.0 |
| `SkiaSharp` | transitive | 3.119.4 |
| `HarfBuzzSharp` | transitive | 8.3.1.3 |

Native asset packages resolved for all four approved RIDs, which is what the Phase-5
publications need: `SkiaSharp.NativeAssets.{Linux,Win32,macOS,WebAssembly}`,
`HarfBuzzSharp.NativeAssets.{Linux,Win32,macOS,WebAssembly}`,
`Avalonia.Angle.Windows.Natives` (win-x64), `Avalonia.Native` (osx), `Avalonia.Win32`,
`Avalonia.X11`, `Avalonia.FreeDesktop{,.AtSpi}`, `MicroCom.Runtime`, `Tmds.DBus.Protocol`,
`Avalonia.Remote.Protocol`, `Avalonia.BuildServices`.

`Pipboy.Avalonia` 1.1.2 declares an `Avalonia` 12.0.1 floor; it resolved cleanly against the
pinned 12.1.1 with no downgrade warning. The approved UI train is compatible.

## 4. Executed commands and results

```bash
cd products/beaver-damloader
export NUGET_PACKAGES=$PWD/artifacts/nuget-packages
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

dotnet restore BeaverDamLoader.slnx
dotnet build BeaverDamLoader.slnx --configuration Release --no-restore
dotnet test BeaverDamLoader.slnx --configuration Release --no-build \
  --logger "trx;LogFileName=phase0-spike.trx" --results-directory artifacts/test-results
```

Results:

| Step | Outcome |
|---|---|
| `dotnet restore` | succeeded for all 3 projects |
| `dotnet build` (Release) | **Build succeeded. 0 Warning(s), 0 Error(s)** |
| `dotnet test` (Release) | **Passed! — Failed: 0, Passed: 8, Skipped: 0, Total: 8** |
| TRX | `artifacts/test-results/phase0-spike.trx` |

`TreatWarningsAsErrors` is on, so the zero-warning build is a real gate, not a cosmetic one.

### 4.1 What the eight spike tests prove

`TransferEngineSpikeTests` (category `Integration`):

1. `TransferClient` constructs and disposes (twice, idempotently) against the packaged
   assembly, with `GetSnapshots()`/`DiscoverPersisted()` usable.
2. One **real loopback HTTP transfer** through the NuGet package completes:
   `BeginAsync` → `ETransferStatus.Completed`, mode `KnownSize`, `Resumable=true`,
   262144/262144 bytes, `ChunksWritten == ChunksTotal`, `Error=null`, the downloaded file is
   **byte-identical** to the served payload, and the `.ftxmeta` checkpoint is absent at
   completion (confirming the engine retires completed checkpoints).

   The snapshot subscription is registered **before** `BeginAsync` is called, which is the
   correlation discipline Phase 2 formalises.

`PipboyThemeSpikeTests` (category `Ui`, Avalonia headless):

3. Exactly one application style loads and it is `Pipboy.Avalonia.PipboyTheme`.
4. All 18 Pip-Boy brush tokens resolve as `IBrush`.
5. `PipboyFontFamily`, the four font-size tokens, three thickness tokens and four
   corner-radius tokens resolve with their documented types.
6. The product-owned semantic resources resolve, and the five chunk-cube colours are
   pairwise distinct.
7. `MainWindow` constructs, shows, and every shell `DynamicResource` binding resolves to the
   **same resource instance** the theme exposes (identity assertion, not mere non-null).
8. The Pipboy-1.1.2 mono-token gap in §5.2 is pinned by an assertion so a future theme
   upgrade cannot silently change the intended source.

### 4.2 Real Linux GUI launch

```bash
cd src/HereticalSolutions.BeaverDamLoader.Desktop/bin/Release/net10.0
timeout 8 dotnet HereticalSolutions.BeaverDamLoader.Desktop.dll
```

Exit code `124` with no stderr output: the host started, opened its window on `DISPLAY=:0`,
ran for the full 8 seconds, and was terminated by the timeout. This is an actual Linux
launch, not a cross-compilation claim. The full Linux visual/platform matrix still runs in
Phase 5.

Windows and macOS were **not** launched; cross-platform support claims remain pending.

## 5. Baseline discrepancies found (with evidence)

Two approved-baseline details did not survive contact with the actual packages. Neither is
an architecture change; both are recorded here rather than silently absorbed.

### 5.1 NUnit must be 4.5.1, not the Framework's 3.14.0

The first restore of the approved combination failed:

```text
error NU1605: Warning As Error: Detected package downgrade: NUnit from 4.5.1 to 3.14.0.
  HereticalSolutions.BeaverDamLoader.Tests -> Avalonia.Headless.NUnit 12.1.1 -> NUnit (>= 4.5.1)
  HereticalSolutions.BeaverDamLoader.Tests -> NUnit (>= 3.14.0)
```

`Avalonia.Headless.NUnit` 12.1.1 — an approved pin — requires NUnit >= 4.5.1, so the
Framework's NUnit 3.14.0 and the approved headless version cannot coexist. The exact NUnit
version was never itself an approved baseline number (the baseline says "Framework-style
NUnit stack"), so the approved headless pin wins: **NUnit 4.5.1**, keeping the
Framework-style shape (NUnit + NUnit3TestAdapter 4.6.0 + Microsoft.NET.Test.Sdk 17.14.1,
centrally pinned and locked). `NUnit3TestAdapter` 4.6.0 drives NUnit 4 correctly. This is a
test-only dependency and ships in no product package.

### 5.2 Pipboy.Avalonia 1.1.2 does not ship `PipboyFontFamilyMono`

The design requires monospace for aligned transfer values, URLs, chunk ranges and
identifiers. The Pip-Boy README documents a `PipboyFontFamilyMono` token, but the shipped
1.1.2 theme does not expose it. An enumerated dump of `PipboyTheme.Resources` returned
**65 entries**: 18 brushes, 17 `Pipboy*Color` values, `PipboyFontFamily`, four font-size
tokens, `PipboyControlHeight`, `PipboyTreeViewItemIndent`, `PipboyPickerRowHeight`,
`PipboyPickerItemHeight`, `PipboyPopupMaxHeight`, `PipboyDisabledOpacity`,
`PipboyDimOpacity`, `PipboyIconStrokeThickness`, 11 thickness tokens and 4 corner-radius
tokens — no mono family. `TryGetResource("PipboyFontFamilyMono", …)` returns false.

Resolution: the product defines its own `DamLoaderFontFamilyMono` in
`Application.Resources` with a cross-platform stack (`Cascadia Mono, Consolas, DejaVu Sans
Mono, Liberation Mono, Menlo, Courier New, monospace`). `PipboyTheme` remains the sole base
theme; the added key is a product semantic resource, which the design already requires for
the chunk palette. Upgrading to a Pip-Boy beta to obtain the documented key was rejected:
the approved baseline is stable 1.1.2 and floating/beta versions are prohibited.

### 5.3 Behaviour noted for later phases (not a discrepancy)

Pip-Boy publishes its tokens on the **theme style's own** resource dictionary. A control's
`TryGetResource` walk does not descend into application style nodes, so
`DynamicResource` bindings resolve while a detached control probe returns false. UI tests
therefore read Pip-Boy tokens from the theme node and prove end-to-end wiring through real
bindings; product-owned semantic resources live in `Application.Resources` and resolve
through normal control lookup.

## 6. Gate decision

**Phase 0 passed.** The approved baseline is proven restorable and buildable, the packaged
transfer engine performs a real loopback download, and the approved theme loads and binds.
Implementation proceeded to Phase 1 with the two recorded deviations in §5 applied.
