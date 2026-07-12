# syntax=docker/dockerfile:1.7

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime-base

# Ubuntu Noble (24.04)-based runtime. FastReport.OpenSource uses System.Drawing
# for rendering, so libgdiplus is installed. SkiaSharp native assets are not
# required separately — FastReport.OpenSource bundles its own rendering.
ENV DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    LANG=C.UTF-8 \
    TZ=America/Mexico_City

RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        ca-certificates \
        curl \
        fontconfig \
        fonts-crosextra-caladea \
        fonts-crosextra-carlito \
        fonts-dejavu-core \
        fonts-liberation2 \
        libgdiplus \
        libharfbuzz0b \
        libicu74 \
        tzdata \
    && rm -rf /var/lib/apt/lists/* \
    && fc-cache -f

# Microsoft Core Fonts (Arial, Times New Roman, Courier New, Verdana, etc.)
# Multiverse is already enabled in the base Ubuntu image; EULA must be pre-accepted.
RUN echo "ttf-mscorefonts-installer msttcorefonts/accepted-mscorefonts-eula select true" | debconf-set-selections \
    && apt-get update \
    && apt-get install -y --no-install-recommends ttf-mscorefonts-installer \
    && rm -rf /var/lib/apt/lists/* \
    && fc-cache -f

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json ./
COPY FrxMcp.sln ./
COPY src/FrxMcp.Server/FrxMcp.Server.csproj src/FrxMcp.Server/
COPY src/FrxMcp.Server.Tests/FrxMcp.Server.Tests.csproj src/FrxMcp.Server.Tests/

# FastReport.OpenSource is publicly available on NuGet.org — no private feed needed.
RUN --mount=type=cache,target=/root/.nuget/packages \
    dotnet restore FrxMcp.sln

COPY . ./

RUN --mount=type=cache,target=/root/.nuget/packages \
    dotnet publish \
        src/FrxMcp.Server/FrxMcp.Server.csproj \
        -c Release \
        -o /app/publish \
        --no-restore

FROM runtime-base AS runtime

WORKDIR /workspace
ENV ASPNETCORE_URLS=http://0.0.0.0:3001
EXPOSE 3001

COPY --from=build /app/publish /app
COPY --from=build /usr/share/dotnet/packs /usr/share/dotnet/packs

# Run as the non-root "app" user (UID 1654) that the .NET base image ships with,
# so a template that executes embedded C# script during Prepare() cannot act as
# root inside the container.
#
# Bind-mount caveat: the server writes the knowledge-base DB and report output
# under /workspace. When /workspace is a host bind mount (see docker-compose.yml),
# that directory must be writable by UID 1654 — otherwise KB indexing and file
# exports fail. On Linux hosts, either grant group/other write on the mounted
# directory or run the container with `--user "$(id -u):$(id -g)"` to match the
# host owner. Docker Desktop (macOS/Windows) handles this transparently.
RUN chown -R app:app /workspace
USER app

ENTRYPOINT ["/app/FrxMcp.Server"]
