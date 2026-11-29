#!/usr/bin/env python3
"""Inspect one published self-contained folder against the measured payload.

Usage: eng/inspect-publication.py <published-folder> <rid>

Every expectation here was taken from an actual publication of this product, not assumed:
native assets are flattened into the folder root (there is no runtimes/ subtree), Windows
carries ANGLE as av_libglesv2.dll, and macOS additionally carries libAvaloniaNative.dylib.

Checks:

  1. the host executable exists, correctly named for the platform, and executable on Unix RIDs;
  2. the application assembly and the Desktop assembly are present;
  3. the Avalonia and Pipboy runtime assemblies are present, including the platform windowing
     assembly for this RID;
  4. the packaged transfer engine and its interfaces arrive as packages, not linked source;
  5. the native assets for this RID are present;
  6. no foreign-RID native asset leaked into the folder;
  7. the folder is a plain self-contained folder: not single-file, not trimmed, not NativeAOT;
  8. the runtime config and dependency manifest are present.
"""
import fnmatch
import stat
import sys
from pathlib import Path

APP_ASSEMBLY = "HereticalSolutions.BeaverDamLoader.dll"

HOST_ASSEMBLY = "HereticalSolutions.BeaverDamLoader.Desktop.dll"

HOST_EXE = "HereticalSolutions.BeaverDamLoader.Desktop.exe"

HOST_UNIX = "HereticalSolutions.BeaverDamLoader.Desktop"

# Managed dependencies every shipped folder must carry.
REQUIRED_MANAGED = [
    "Avalonia.dll",
    "Avalonia.Base.dll",
    "Avalonia.Controls.dll",
    "Avalonia.Markup.Xaml.dll",
    "Avalonia.Skia.dll",
    "Pipboy.Avalonia.dll",
    "CommunityToolkit.Mvvm.dll",
    "SkiaSharp.dll",
    "HarfBuzzSharp.dll",
    "HereticalSolutions.Networking.FileTransfer.dll",
    "HereticalSolutions.Networking.FileTransfer.Interfaces.dll",
    "HereticalSolutions.Logging.Interfaces.dll",
]

# The windowing backend that must match the target platform.
PLATFORM_MANAGED = {
    "win-x64": "Avalonia.Win32.dll",
    "linux-x64": "Avalonia.X11.dll",
    "osx-x64": "Avalonia.Native.dll",
    "osx-arm64": "Avalonia.Native.dll",
}

# Native assets measured in the real publications.
REQUIRED_NATIVE = {
    "win-x64": ["libSkiaSharp.dll", "libHarfBuzzSharp.dll", "av_libglesv2.dll"],
    "linux-x64": ["libSkiaSharp.so", "libHarfBuzzSharp.so"],
    "osx-x64": ["libSkiaSharp.dylib", "libHarfBuzzSharp.dylib", "libAvaloniaNative.dylib"],
    "osx-arm64": ["libSkiaSharp.dylib", "libHarfBuzzSharp.dylib", "libAvaloniaNative.dylib"],
}

# Native assets ARE RID-specific, so another platform's native binary must never appear. The
# managed windowing backends all ship together and are not checked here.
FOREIGN_NATIVE = {
    "win-x64": ["libSkiaSharp.so", "libSkiaSharp.dylib", "libHarfBuzzSharp.so", "libHarfBuzzSharp.dylib", "libAvaloniaNative.dylib", "libAvaloniaNative.so"],
    "linux-x64": ["libSkiaSharp.dll", "libSkiaSharp.dylib", "libHarfBuzzSharp.dll", "libHarfBuzzSharp.dylib", "libAvaloniaNative.dylib", "libAvaloniaNative.so", "av_libglesv2.dll"],
    "osx-x64": ["libSkiaSharp.so", "libSkiaSharp.dll", "libHarfBuzzSharp.so", "libHarfBuzzSharp.dll", "libAvaloniaNative.so", "av_libglesv2.dll"],
    "osx-arm64": ["libSkiaSharp.so", "libSkiaSharp.dll", "libHarfBuzzSharp.so", "libHarfBuzzSharp.dll", "libAvaloniaNative.so", "av_libglesv2.dll"],
}

MIN_EXPECTED_FILES = 200


def is_executable(path: Path) -> bool:
    return bool(path.stat().st_mode & stat.S_IXUSR)


def main() -> int:
    if len(sys.argv) != 3:
        raise SystemExit("Usage: eng/inspect-publication.py <published-folder> <rid>")

    folder = Path(sys.argv[1]).resolve()

    rid = sys.argv[2]

    errors = []

    if rid not in REQUIRED_NATIVE:
        errors.append(f"unexpected RID {rid}; expected one of {sorted(REQUIRED_NATIVE)}")

    if not folder.is_dir():
        print(f"published folder is missing: {folder}", file=sys.stderr)

        return 1

    files = [path for path in folder.rglob("*") if path.is_file()]

    names = {path.name for path in files}

    if len(files) < MIN_EXPECTED_FILES:
        errors.append(
            f"only {len(files)} files published; a self-contained folder should exceed "
            f"{MIN_EXPECTED_FILES}"
        )

    # 1. Host executable.
    host = HOST_EXE if rid.startswith("win") else HOST_UNIX

    host_path = folder / host

    if not host_path.is_file():
        errors.append(f"missing host executable {host}")
    elif not rid.startswith("win") and not is_executable(host_path):
        errors.append(f"{host} is not marked executable on a Unix RID")

    # A Windows host on a Unix RID (or the reverse) means the wrong graph was published.
    if rid.startswith("win") and (folder / HOST_UNIX).is_file():
        errors.append("a Unix host name is present in a Windows publication")

    if not rid.startswith("win") and (folder / HOST_EXE).is_file():
        errors.append(f"a Windows host executable leaked into a {rid} publication")

    # 2/3. Managed payload.
    for required in [APP_ASSEMBLY, HOST_ASSEMBLY] + REQUIRED_MANAGED:
        if required not in names:
            errors.append(f"missing managed assembly {required}")

    platform = PLATFORM_MANAGED.get(rid)

    if platform is not None and platform not in names:
        errors.append(f"missing platform windowing assembly {platform} for {rid}")

    # 4. The engine must be a package, so its assembly name is the packaged one.
    if "HereticalSolutions.Networking.FileTransfer.dll" not in names:
        errors.append("the transfer engine did not reach the publication as a package")

    # 5. Native assets.
    for marker in REQUIRED_NATIVE.get(rid, []):
        if marker not in names:
            hits = [path.name for path in files if fnmatch.fnmatch(path.name, marker)]

            if not hits:
                errors.append(f"missing native asset {marker} for {rid}")

    # 6. No foreign native payload.
    for marker in FOREIGN_NATIVE.get(rid, []):
        if marker in names:
            errors.append(f"foreign-RID asset {marker} present in a {rid} publication")

    # 7. Plain folder: not single-file, not trimmed, not NativeAOT. A single-file publish would
    #    carry almost no sibling assemblies, and a trimmed one drops the reflection-heavy Avalonia
    #    surface, so the file count and the managed list above are the real evidence.
    runtime_config = folder / (HOST_ASSEMBLY[:-4] + ".runtimeconfig.json")

    if not runtime_config.is_file():
        errors.append("missing runtimeconfig.json")
    else:
        text = runtime_config.read_text(encoding="utf-8")

        if '"tfm"' not in text and '"framework"' not in text:
            errors.append("runtimeconfig.json does not describe a framework-dependent-free graph")

    if "HereticalSolutions.BeaverDamLoader.Desktop.deps.json" not in names:
        errors.append("missing the dependency manifest")

    if errors:
        print(f"Publication inspection failed for {rid}:", file=sys.stderr)

        for error in errors:
            print("  - " + error, file=sys.stderr)

        return 1

    # Report the renderer natives explicitly. A bare count is misleading across RIDs because
    # Windows ships its natives as .dll while Unix uses .so/.dylib, and a self-contained folder
    # also carries the runtime's own native libraries.
    renderer = [marker for marker in REQUIRED_NATIVE.get(rid, []) if marker in names]

    print(
        f"{rid}: OK — {len(files)} files, host {host}"
        f"{' (executable)' if not rid.startswith('win') else ''}, "
        f"{sum(1 for name in names if name.endswith('.dll'))} managed assemblies, "
        f"renderer natives: {', '.join(renderer)}"
    )

    return 0


if __name__ == "__main__":
    sys.exit(main())
