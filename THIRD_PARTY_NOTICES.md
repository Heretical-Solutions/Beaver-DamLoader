# Third-Party Notices

Beaver DamLoader's first-party source and documentation are licensed under
[MIT](LICENSE).

**Recorded:** 2026-11-29  
**Basis:** the actual restored dependency closure of the Release build, read from each project's
`obj/project.assets.json` and each package's own `.nuspec`. This is generated data, not a
hand-maintained list.

Two artefacts carry this information:

| Artefact | Purpose |
|---|---|
| `THIRD_PARTY_NOTICES.md` | This committed record: the closure by class, with licences. |
| `THIRD-PARTY-NOTICES.txt` inside every published folder and archive | The per-RID record shipped to end users, regenerated on each `eng/publish.sh` run. |

The shipped file is produced by `eng/package-artifacts.py` from the restore graph, so it always
names the versions that were actually resolved and published. It is not hand-edited.

## Classes of dependency

The release distinguishes three classes. Only the first two reach a shipped folder.

1. **Shipped first-party** — built from the same solution's Framework product, consumed strictly
   as NuGet packages from the ignored local feed. Never linked source, never a project
   reference.
2. **Shipped third-party** — external packages that reach the application at runtime.
3. **Test-only** — restored only to build and run the test suite. Absent from every published
   folder and every archive.

## Shipped first-party (3 packages)

| Package | Version | Licence |
|---|---|---|
| `HereticalSolutions.Networking.FileTransfer` | `0.1.0-alpha.1` | bundled `LICENSE` (MIT) |
| `HereticalSolutions.Networking.FileTransfer.Interfaces` | `0.1.0-alpha.1` | bundled `LICENSE` (MIT) |
| `HereticalSolutions.Logging.Interfaces` | `0.1.0-alpha.1` | bundled `LICENSE` (MIT) |

The engine's two dependencies (`…FileTransfer.Interfaces` and `…Logging.Interfaces`) arrive
transitively, exactly as approved; the product declares only
`HereticalSolutions.Networking.FileTransfer`. Each package embeds the Framework's MIT licence
text, which the generated notice reproduces verbatim in the shipped file.

## Shipped third-party (26 packages)

### UI stack

| Package | Version | Licence |
|---|---|---|
| `Avalonia` | `12.1.1` | MIT |
| `Avalonia.Desktop` | `12.1.1` | MIT |
| `Avalonia.Skia` | `12.1.1` | MIT |
| `Avalonia.HarfBuzz` | `12.1.1` | MIT |
| `Avalonia.Win32` | `12.1.1` | MIT |
| `Avalonia.X11` | `12.1.1` | MIT |
| `Avalonia.Native` | `12.1.1` | MIT |
| `Avalonia.FreeDesktop` | `12.1.1` | MIT |
| `Avalonia.FreeDesktop.AtSpi` | `12.1.1` | MIT |
| `Avalonia.Remote.Protocol` | `12.1.1` | MIT |
| `Avalonia.BuildServices` | `11.3.2` | MIT |
| `Pipboy.Avalonia` | `1.1.2` | MIT |
| `CommunityToolkit.Mvvm` | `8.4.2` | MIT |

`Avalonia.Desktop` deliberately carries every managed windowing backend
(`Avalonia.Win32`, `Avalonia.X11`, `Avalonia.Native`, `Avalonia.FreeDesktop`); the runtime
selects one at startup. This is why a publication contains sibling platform backends and why
only **native** assets are RID-specific.

### Rendering natives

| Package | Version | Licence |
|---|---|---|
| `SkiaSharp` | `3.119.4` | MIT |
| `SkiaSharp.NativeAssets.Linux` | `3.119.4` | MIT |
| `SkiaSharp.NativeAssets.Win32` | `3.119.4` | MIT |
| `SkiaSharp.NativeAssets.macOS` | `3.119.4` | MIT |
| `SkiaSharp.NativeAssets.WebAssembly` | `3.119.4` | MIT |
| `HarfBuzzSharp` | `8.3.1.3` | MIT |
| `HarfBuzzSharp.NativeAssets.Linux` | `8.3.1.3` | MIT |
| `HarfBuzzSharp.NativeAssets.Win32` | `8.3.1.3` | MIT |
| `HarfBuzzSharp.NativeAssets.macOS` | `8.3.1.3` | MIT |
| `HarfBuzzSharp.NativeAssets.WebAssembly` | `8.3.1.3` | MIT |
| `Avalonia.Angle.Windows.Natives` | `2.1.27548.20260419` | bundled `LICENSE` |

The WebAssembly native assets are part of the restore graph but contribute nothing to a desktop
publication; no browser-wasm payload is emitted for the four desktop RIDs.

### Interop

| Package | Version | Licence |
|---|---|---|
| `MicroCom.Runtime` | `0.11.6` | MIT |
| `Tmds.DBus.Protocol` | `0.94.1` | MIT |

## Test-only (10 packages, not shipped)

| Package | Version | Licence |
|---|---|---|
| `NUnit` | `4.5.1` | MIT |
| `NUnit3TestAdapter` | `4.6.0` | MIT |
| `Microsoft.NET.Test.Sdk` | `17.14.1` | MIT |
| `Microsoft.CodeCoverage` | `17.14.1` | MIT |
| `Microsoft.TestPlatform.ObjectModel` | `17.14.1` | MIT |
| `Microsoft.TestPlatform.TestHost` | `17.14.1` | MIT |
| `Newtonsoft.Json` | `13.0.3` | MIT |
| `Avalonia.Headless` | `12.1.1` | MIT |
| `Avalonia.Headless.NUnit` | `12.1.1` | MIT |
| `Avalonia.Fonts.Inter` | `12.1.1` | MIT |

`NUnit` is pinned to `4.5.1` rather than the Framework product's `3.14.0` because the approved
`Avalonia.Headless.NUnit` `12.1.1` requires NUnit `>= 4.5.1`; the first restore of the nominal
combination failed with NU1605. See `docs/05-phase0-dependency-spike.md` §5.1. This is a
test-only dependency and appears in no shipped package.

`Avalonia.Fonts.Inter` is pulled transitively by the headless test platform, not by the
application.

## Deliberately excluded

No `ProDataGrid`, `SQLite`, `Pipboy.Avalonia.Fx`, Unity, ImGui.NET or DearImGui package, and no
general DI container, is present in the closure. `HereticalSolutions.*` packages other than the
three engine packages are absent, confirming the product consumes only the approved module
surface.

## Licence posture

Every package in the closure resolves to MIT or to a bundled licence file; none recorded "no
licence". First-party product source is MIT, matching the Framework. Third-party code and
binaries are **not** relicensed as MIT: their own terms govern, and the bundled licence text is
reproduced in the shipped notice file where the package carries it.

## Regenerating

```bash
eng/publish.sh all        # regenerates THIRD-PARTY-NOTICES.txt per RID, plus manifest.json
```

`eng/package-artifacts.py` reads the restore graph from `obj/project.assets.json`, filters to
libraries of type `package` (so the product's own project reference cannot leak into a licence
record), and reads each `.nuspec` namespace-agnostically so `<license type="expression">` and
`<license type="file">` both resolve. A nuspec parse failure degrades to an explicit
"none recorded" line rather than silently omitting the package.
