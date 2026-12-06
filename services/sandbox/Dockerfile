# HauntOps test sandbox: runs a repository's own tests for one commit, without network access.
# Toolchains: .NET SDK 10 (dotnet test) and Python 3 with pytest. See docs/sandbox.md.
FROM mcr.microsoft.com/dotnet/sdk:11.0

RUN apt-get update \
    && apt-get install -y --no-install-recommends python3 python3-pytest \
    && rm -rf /var/lib/apt/lists/*

# Only the .NET 10 runtime is installed (8 and 9 are out of support): DOTNET_ROLL_FORWARD lets the tests of net8.0 and
# net9.0 projects run on it.
ENV NUGET_PACKAGES=/opt/nuget \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    DOTNET_ROLL_FORWARD=Major

# Test packages are restored at build time, while the build still has network access. At run time the
# sandbox clears all NuGet sources, so restore can only use these.
COPY warm/ /tmp/warm/
RUN dotnet restore /tmp/warm/Warm.csproj \
    && rm -rf /tmp/warm /root/.nuget/v3-cache /root/.local/share/NuGet \
    && chmod -R a+rX /opt/nuget

RUN useradd --system --uid 10002 --home /work sandbox \
    && mkdir -p /work \
    && chown sandbox /work
COPY sandbox.py /app/sandbox.py

ENV SANDBOX_WORK_DIR=/work \
    SANDBOX_PORT=8090
USER sandbox
EXPOSE 8090
CMD ["python3", "/app/sandbox.py"]
