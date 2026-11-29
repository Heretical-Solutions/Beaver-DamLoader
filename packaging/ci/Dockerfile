# Immutable Beaver DamLoader validation image: the pinned .NET SDK plus Python for the
# provenance, packaging and workflow checkers, plus the native libraries the Avalonia headless
# test platform and the Skia renderer need.
#
# Everything is installed at image build time so no pipeline step installs a toolchain. The
# base is digest-pinned, and the build asserts the exact SDK and Python versions.
FROM mcr.microsoft.com/dotnet/sdk:10.0.301@sha256:ea8bde36c11b6e7eec2656d0e59101d4462f6bd630730f2c8201ed0572b295d5

LABEL org.opencontainers.image.title="Beaver DamLoader CI" \
      org.opencontainers.image.description="Pinned .NET SDK, Python and Avalonia native libraries for Beaver DamLoader validation" \
      org.opencontainers.image.vendor="Heretical Solutions" \
      heretical.ci.dotnet-version="10.0.301" \
      heretical.ci.python-version="3.12.3" \
      heretical.ci.base-digest="sha256:ea8bde36c11b6e7eec2656d0e59101d4462f6bd630730f2c8201ed0572b295d5"

SHELL ["/bin/bash", "-euxo", "pipefail", "-c"]

RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        python3=3.12.3-0ubuntu2.1 \
        python3-minimal=3.12.3-0ubuntu2.1 \
        python3.12=3.12.3-1ubuntu0.17 \
        python3.12-minimal=3.12.3-1ubuntu0.17 \
        libfontconfig1 \
        libfreetype6 \
        libx11-6 \
        libxcursor1 \
        libxrandr2 \
        libxi6 \
        libgl1 \
        libstdc++6 \
    && rm -rf /var/lib/apt/lists/*

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    PYTHONUNBUFFERED=1

RUN test "$(dotnet --version)" = "10.0.301" \
    && test "$(python3 --version)" = "Python 3.12.3" \
    && dotnet --list-sdks | grep -q "^10\.0\.301" \
    && python3 -c "import json, pathlib, hashlib, zipfile, tarfile, xml.etree.ElementTree"
