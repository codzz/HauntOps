# HauntOps test sandbox: runs a repository's own tests for one commit, without network access. Two images come from it:
#   full (the default, and the last stage)  .NET SDK 10, Python 3, Node 22, Go, OpenJDK 21 with Maven and Gradle
#   light (--target light)                  .NET SDK 10 and Python 3 only, for a much smaller download
# Each toolchain's dependencies are pre-cached here while the build still has network access; at run time the caches are
# read-only and the container has no network. See docs/sandbox.md for the cached sets and how to add to them.

# ---- what both images share, so a machine that has one of them downloads only the difference for the other ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS base

RUN apt-get update \
    && apt-get install -y --no-install-recommends python3 python3-pytest python3-pip ca-certificates \
    && rm -rf /var/lib/apt/lists/*

ENV NUGET_PACKAGES=/opt/nuget \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    DOTNET_ROLL_FORWARD=Major

# Each step below makes its cache readable for the sandbox user itself: a chmod in a later step would store every file in
# the image a second time.

# Package registries sometimes refuse downloads for a while; this retries them with a pause.
COPY retry.sh /app/

# .NET: test packages restored into /opt/nuget. At run time the sandbox clears all NuGet sources, so restore can only
# use these. Only the .NET 10 runtime is installed; DOTNET_ROLL_FORWARD lets net8.0 and net9.0 test projects run on it.
# Restore reads the unpacked packages, so the downloaded archives (.nupkg, about 200 MB) are not kept.
COPY warm/Warm.csproj /tmp/warm/dotnet/
RUN for s in xunit xunit-latest nunit3 nunit4 mstest3 mstest4; do \
        dotnet restore /tmp/warm/dotnet/Warm.csproj -p:Stack=$s || exit 1; \
    done \
    && find /opt/nuget -name '*.nupkg' -delete \
    && chmod -R a+rX /opt/nuget \
    && rm -rf /tmp/warm /root/.nuget/v3-cache /root/.local/share/NuGet

# Python: an offline wheelhouse that the sandbox installs a repository's requirements from.
COPY warm/python-requirements.txt /tmp/warm/
RUN PIP_BREAK_SYSTEM_PACKAGES=1 python3 -m pip download --no-cache-dir --only-binary=:all: --dest /opt/wheels \
        -r /tmp/warm/python-requirements.txt \
    && chmod -R a+rX /opt/wheels \
    && rm -rf /tmp/warm

RUN useradd --system --uid 10002 --home /work sandbox \
    && mkdir -p /work \
    && chown sandbox /work

ENV SANDBOX_WORK_DIR=/work \
    SANDBOX_PORT=8090 \
    SANDBOX_CLEANUP=1
EXPOSE 8090
CMD ["python3", "/app/sandbox.py"]

# ---- light ------------------------------------------------------------------------------------------------------
FROM base AS light

COPY *.py /app/
COPY tests/ /app/tests/
# Only the tests in /app/tests read this. The sandbox itself looks for the programs.
ENV SANDBOX_IMAGE=light
USER sandbox

# ---- full: keep it last, so a build without --target makes it -----------------------------------------------------
FROM base AS full

ARG NODE_MAJOR=22
ARG GO_VERSION=1.26.0
ARG MAVEN_VERSION=3.9.9
ARG GRADLE_VERSION=8.14.3

# jmods is only for building custom Java runtimes (jlink); compiling and testing do not read it.
RUN apt-get update \
    && apt-get install -y --no-install-recommends openjdk-21-jdk-headless unzip xz-utils curl \
    && rm -rf /var/lib/apt/lists/* /usr/lib/jvm/*/jmods

# Node, Go, Maven and Gradle come from their official downloads, each checked against its published checksum.
# A dropped connection is tried again. Maven comes from Maven Central, because Apache's archive server is often unreachable.
# Node's C headers and Go's own test suite are left out: nothing here compiles native Node modules or Go itself.
RUN set -eu; arch="$(dpkg --print-architecture)"; \
    case "$arch" in amd64) node_arch=x64; go_arch=amd64 ;; arm64) node_arch=arm64; go_arch=arm64 ;; *) echo "unsupported $arch"; exit 1 ;; esac; \
    get() { curl -fsSL --connect-timeout 20 --retry 5 --retry-all-errors "$@"; }; \
    cd /tmp; \
    base="https://nodejs.org/dist/latest-v${NODE_MAJOR}.x"; \
    file="$(get "$base/SHASUMS256.txt" | grep -E " node-v[0-9.]+-linux-${node_arch}\.tar\.xz$" | awk '{print $2}')"; \
    get -O "$base/$file"; get "$base/SHASUMS256.txt" | grep " $file\$" | sha256sum -c -; \
    tar -xJf "$file" -C /usr/local --strip-components=1 --exclude='*/CHANGELOG.md' --exclude='*/README.md' --exclude='node-*/include'; rm "$file"; \
    go_file="go${GO_VERSION}.linux-${go_arch}.tar.gz"; \
    get -O "https://dl.google.com/go/$go_file"; echo "$(get "https://dl.google.com/go/$go_file.sha256")  $go_file" | sha256sum -c -; \
    tar -xzf "$go_file" -C /usr/local --exclude=go/test --exclude=go/api; rm "$go_file"; \
    mvn_file="apache-maven-${MAVEN_VERSION}-bin.tar.gz"; mvn_url="https://repo.maven.apache.org/maven2/org/apache/maven/apache-maven/${MAVEN_VERSION}/$mvn_file"; \
    get -O "$mvn_url"; echo "$(get "$mvn_url.sha512")  $mvn_file" | sha512sum -c -; \
    tar -xzf "$mvn_file" -C /opt; mv "/opt/apache-maven-${MAVEN_VERSION}" /opt/maven; rm "$mvn_file"; \
    gradle_file="gradle-${GRADLE_VERSION}-bin.zip"; \
    get -O "https://services.gradle.org/distributions/$gradle_file"; \
    echo "$(get "https://services.gradle.org/distributions/$gradle_file.sha256")  $gradle_file" | sha256sum -c -; \
    unzip -q "$gradle_file" -d /opt; mv "/opt/gradle-${GRADLE_VERSION}" /opt/gradle; rm "$gradle_file"

ENV PATH=/usr/local/go/bin:/opt/maven/bin:/opt/gradle/bin:$PATH

# Node: test tools in /opt/node-tools, and every package they and the older majors need in /opt/npm-cache.
COPY warm/node/ /opt/node-tools/
COPY warm/node-old/ /tmp/warm/node-old/
RUN cd /opt/node-tools && npm install --cache /opt/npm-cache --no-audit --no-fund --ignore-scripts \
    && for d in /tmp/warm/node-old/*/; do (cd "$d" && npm install --cache /opt/npm-cache --no-audit --no-fund --ignore-scripts) || exit 1; done \
    && rm -rf /tmp/warm /root/.npm /opt/npm-cache/_logs /opt/npm-cache/_update-notifier-last-checked \
    && chmod -R a+rX /opt/node-tools /opt/npm-cache

# Go: modules in /opt/gomod; the standard library's test dependencies build at run time into each run's own cache.
COPY warm/go/ /tmp/warm/go/
RUN cd /tmp/warm/go && GOMODCACHE=/opt/gomod GOFLAGS=-mod=mod go mod tidy && GOMODCACHE=/opt/gomod go mod download all \
    && chmod -R a+rX /opt/gomod \
    && rm -rf /tmp/warm /root/.cache /root/go

# Java: Maven artifacts in /opt/m2 (read through -Dmaven.repo.local.tail) and Gradle modules in /opt/gradle-ro
# (GRADLE_RO_DEP_CACHE). Running the warm projects' tests also caches the test providers and plugin dependencies.
COPY warm/maven/ /tmp/warm/maven/
COPY warm/gradle/ /tmp/warm/gradle/
# -U makes a retry ask again for artifacts whose last download failed.
RUN for p in junit5 junit4 pinned testng testng-pinned; do \
        sh /app/retry.sh mvn -B -q -U -Dmaven.repo.local=/opt/m2 -f "/tmp/warm/maven/$p/pom.xml" test || exit 1; \
    done \
    && find /opt/m2 -name '*.lastUpdated' -delete \
    && cd /tmp/warm/gradle && GRADLE_USER_HOME=/tmp/gradle-home sh /app/retry.sh gradle test --no-daemon --console=plain -q \
    && mkdir -p /opt/gradle-ro /opt/hauntops && cp -r /tmp/gradle-home/caches/modules-2 /opt/gradle-ro/ \
    && find /opt/gradle-ro -name '*.lock' -delete && rm -f /opt/gradle-ro/modules-2/gc.properties \
    && cp /tmp/warm/gradle/init.gradle /opt/hauntops/init.gradle \
    && chmod -R a+rX /opt/m2 /opt/gradle-ro /opt/hauntops \
    && rm -rf /tmp/warm /tmp/gradle-home /root/.m2 /root/.gradle

COPY *.py /app/
COPY tests/ /app/tests/
ENV SANDBOX_IMAGE=full
USER sandbox
