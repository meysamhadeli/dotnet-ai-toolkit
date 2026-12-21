| Field | Value |
| --- | --- |
| name | dotnet-docker |
| description | Use when writing or reviewing Dockerfiles, container publish settings, or Compose services for .NET 10+ ASP.NET Core apps. |
| language | Dockerfile, YAML, Bash |
| framework | .NET 10+ |
| dependencies | mcr.microsoft.com/dotnet/sdk:10.0, mcr.microsoft.com/dotnet/aspnet:10.0, Docker Compose, BuildKit |
| source | Microsoft Learn .NET container docs, Docker docs, 2026 .NET container guides; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Docker for .NET 10 Services

## Overview

Each service ships as one OCI image. A multi-stage Dockerfile restores and publishes in the SDK image, then copies only the published output into the ASP.NET runtime image. The runtime image runs as the non-root `app` user (UID 1654) and listens on port 8080. Restore runs before source is copied so the dependency layer is reused across code edits. Images are built from the repository root because the build needs `global.json` and `Directory.Build.*` files that sit above the service folder.

## Quick Reference

| Concern | Recommendation |
| --- | --- |
| Build stage | `mcr.microsoft.com/dotnet/sdk:10.0` |
| Runtime stage | `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled` (or `10.0` when a shell is needed) |
| User | `USER app` (UID 1654); numeric UID is required by Kubernetes `runAsNonRoot` |
| Port | `ASPNETCORE_HTTP_PORTS=8080` and `EXPOSE 8080` |
| Restore cache | `RUN --mount=type=cache,target=/root/.nuget/packages` |
| Health | Probed by the orchestrator; chiseled images have no shell or curl |
| Context | `.dockerignore` excludes `bin`, `obj`, `.git`, `.vs`, and local env files |
| Versions | Pin a patch tag or digest; never `latest` |
| Tagging | Full git SHA plus an optional semantic version |
| Secrets | Never in `ENV` or `ARG`; use BuildKit secret mounts for build-time credentials |

## Structure

```
repo-root/
├── global.json                       // SDK pin, used by restore and publish
├── Directory.Build.props             // Shared build settings
├── Directory.Build.targets
├── .dockerignore                     // Keeps the build context small and secret-free
└── src/
    └── MyService/
        ├── MyService.Api/
        │   ├── Dockerfile            // Multi-stage build for the API host
        │   └── MyService.Api.csproj
        └── MyService.Application/
            └── MyService.Application.csproj
docker-compose.yaml                   // Local run: service image, env, dependencies
```

## Templates

### Multi-stage Dockerfile

Illustrative template, not sample code.

```dockerfile
# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore layer: changes only when shared build files or project files change
COPY global.json Directory.Build.props Directory.Build.targets ./
COPY src/MyService/MyService.Api/MyService.Api.csproj src/MyService/MyService.Api/
COPY src/MyService/MyService.Application/MyService.Application.csproj src/MyService/MyService.Application/
RUN --mount=type=cache,target=/root/.nuget/packages \
    dotnet restore src/MyService/MyService.Api/MyService.Api.csproj

COPY src/MyService/ src/MyService/
RUN --mount=type=cache,target=/root/.nuget/packages \
    dotnet publish src/MyService/MyService.Api/MyService.Api.csproj \
        -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS final
ARG GIT_SHA=unknown
ARG APP_VERSION=0.0.0
LABEL org.opencontainers.image.title="myservice-api" \
      org.opencontainers.image.revision="${GIT_SHA}" \
      org.opencontainers.image.version="${APP_VERSION}"

WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "MyService.Api.dll"]
```

### Build and tag from the repository root

Illustrative template, not sample code.

```bash
SHA="$(git rev-parse HEAD)"
docker build \
  -f src/MyService/MyService.Api/Dockerfile \
  --build-arg GIT_SHA="$SHA" \
  --build-arg APP_VERSION=1.4.2 \
  -t myservice-api:"$SHA" \
  -t myservice-api:1.4.2 \
  .
```

### Build-time private feed credentials (secret mount)

Illustrative template, not sample code.

```dockerfile
# syntax=docker/dockerfile:1
RUN --mount=type=secret,id=nuget_token \
    NUGET_TOKEN="$(cat /run/secrets/nuget_token)" \
    dotnet restore src/MyService/MyService.Api/MyService.Api.csproj
```

```bash
DOCKER_BUILDKIT=1 docker build --secret id=nuget_token,env=NUGET_TOKEN -f src/MyService/MyService.Api/Dockerfile .
```

The secret is mounted only for that `RUN` step and never written to a layer.

### Dockerignore

Illustrative template, not sample code.

```text
**/bin
**/obj
**/.vs
**/.git
**/.idea
**/*.user
**/TestResults
**/.env
**/*.local.json
**/secrets
**/Dockerfile*
**/.dockerignore
```

### Alternative: SDK container publish

Illustrative template, not sample code.

Set the properties in the project file:

```xml
<PropertyGroup>
  <EnableSdkContainerSupport>true</EnableSdkContainerSupport>
  <ContainerRepository>myorg/myservice-api</ContainerRepository>
  <ContainerFamily>noble-chiseled</ContainerFamily>
</PropertyGroup>
```

Publish without a Dockerfile:

```bash
dotnet publish src/MyService/MyService.Api/MyService.Api.csproj \
  -c Release -t:PublishContainer \
  -p ContainerRegistry=ghcr.io \
  -p ContainerImageTags="1.4.2;${GITHUB_SHA}"
```

Use `ContainerArchiveOutputPath` when a scanner must inspect the image before it is pushed. Use `ContainerPublishInParallel=false` only for multi-RID publishing that fails intermittently.

For a multi-architecture image, set `ContainerRuntimeIdentifiers` to a subset of `RuntimeIdentifiers` (SDK 8.0.405, 9.0.102, or later). The SDK combines the per-RID images into one OCI image index:

```xml
<PropertyGroup>
  <RuntimeIdentifiers>linux-x64;linux-arm64</RuntimeIdentifiers>
  <ContainerRuntimeIdentifiers>linux-x64;linux-arm64</ContainerRuntimeIdentifiers>
</PropertyGroup>
```

### Compose service for local runs

Illustrative template, not sample code.

```yaml
services:
  myservice-api:
    build:
      context: ../..
      dockerfile: src/MyService/MyService.Api/Dockerfile
      args:
        GIT_SHA: ${GIT_SHA:-dev}
    image: myservice-api:local
    ports:
      - "8080:8080"
    environment:
      ASPNETCORE_ENVIRONMENT: Development
      ConnectionStrings__Default: Host=postgres;Database=myservice;Username=app;Password=${POSTGRES_PASSWORD:?set POSTGRES_PASSWORD}
    depends_on:
      postgres:
        condition: service_healthy
    restart: unless-stopped
```

Secrets come from the shell or an untracked `.env` file, never from the Compose file itself.

## Testing

- Lint the Dockerfile with `hadolint` before merging.
- Build with `--no-cache` at least once per release branch to catch missing `COPY` paths.
- Confirm the runtime user with `docker inspect --format '{{.Config.User}}' <image>`; expect `app`.
- Run the container with `docker run --rm --read-only --tmpfs /tmp -p 8080:8080 <image>` to verify it starts without a writable root filesystem.
- Probe the health endpoint from the host: `curl -fsS http://localhost:8080/health/ready`.
- Scan the image for CVEs with `docker scout cves` or Trivy before pushing.
- Verify that `docker history <image>` shows no secret values in any layer.

## Critical Rules

1. Use multi-stage builds; the runtime image must not contain the SDK, source, or `obj` folders.
2. Copy project files and restore before copying source so the restore layer survives code edits.
3. Run as `USER app` (UID 1654). Kubernetes `runAsNonRoot` rejects named users unless `runAsUser` is set.
4. Listen on 8080 with `ASPNETCORE_HTTP_PORTS`. Port 80 cannot be bound by a non-root user.
5. Pin base images to a patch tag or digest. A floating tag changes the runtime under a build that passed tests.
6. Keep secrets out of `ENV`, `ARG`, and `LABEL`. Values in those instructions are stored in image metadata.
7. Exclude `bin`, `obj`, `.git`, and local env files with `.dockerignore` so they never enter the build context.
8. Chiseled images have no shell, package manager, or curl. Health checks belong to the orchestrator, not a Dockerfile `HEALTHCHECK`.

## Anti-Patterns to Avoid

```dockerfile
# ❌ WRONG: secret passed as build ARG, stored in image history
ARG NUGET_TOKEN
ENV NUGET_TOKEN=${NUGET_TOKEN}
RUN dotnet restore

# ✅ CORRECT: BuildKit secret mount, value never written to a layer
RUN --mount=type=secret,id=nuget_token \
    NUGET_TOKEN="$(cat /run/secrets/nuget_token)" dotnet restore
```

```dockerfile
# ❌ WRONG: source copied before restore, so every code edit reruns restore
COPY . .
RUN dotnet restore
RUN dotnet publish -c Release -o /app

# ✅ CORRECT: restore from project files first, then copy source
COPY src/MyService/MyService.Api/MyService.Api.csproj src/MyService/MyService.Api/
RUN dotnet restore src/MyService/MyService.Api/MyService.Api.csproj
COPY src/MyService/ src/MyService/
RUN dotnet publish src/MyService/MyService.Api/MyService.Api.csproj -c Release -o /app --no-restore
```

```dockerfile
# ❌ WRONG: floating tag, runtime changes without a code change
FROM mcr.microsoft.com/dotnet/aspnet:latest

# ✅ CORRECT: pinned tag, changed only by an explicit edit
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
```

```dockerfile
# ❌ WRONG: runs as root and binds privileged port 80
ENV ASPNETCORE_URLS=http://+:80
ENTRYPOINT ["dotnet", "MyService.Api.dll"]

# ✅ CORRECT: non-root user, unprivileged port 8080
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "MyService.Api.dll"]
```

```yaml
# ❌ WRONG: Compose file holds a literal password
environment:
  ConnectionStrings__Default: Host=postgres;Password=P@ssw0rd

# ✅ CORRECT: required variable supplied by the shell or untracked .env
environment:
  ConnectionStrings__Default: Host=postgres;Password=${POSTGRES_PASSWORD:?set POSTGRES_PASSWORD}
```

## Related Skills

- [dotnet-devops overview](../SKILL.md)
- [CI/CD pipelines](ci-cd.md)
- [Kubernetes manifests](kubernetes.md)
- [Helm charts](helm.md)
- [Aspire local orchestration](aspire.md)
- [observability](observability.md) for health and telemetry endpoints
- [dotnet-testing](../../dotnet-testing/SKILL.md) for container-based integration tests

## Additional Links

- [Containerize a .NET app](https://learn.microsoft.com/dotnet/core/docker/build-container)
- [.NET container images](https://learn.microsoft.com/dotnet/core/docker/container-images)
- [Publish a .NET app as a container](https://learn.microsoft.com/dotnet/core/containers/sdk-publish)
- [Containerize a .NET app reference](https://learn.microsoft.com/dotnet/core/containers/publish-configuration)
- [Default ASP.NET Core port changed to 8080](https://learn.microsoft.com/dotnet/core/compatibility/containers/8.0/aspnet-port)
- [New non-root app user in Linux images](https://learn.microsoft.com/dotnet/core/compatibility/containers/8.0/app-user)
- [Docker BuildKit cache mounts](https://docs.docker.com/build/cache/optimize/)
- [Docker build secrets](https://docs.docker.com/build/building/secrets/)
