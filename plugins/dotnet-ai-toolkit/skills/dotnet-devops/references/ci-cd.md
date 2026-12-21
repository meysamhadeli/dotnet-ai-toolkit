| Field | Value |
| --- | --- |
| name | dotnet-ci-cd |
| description | Use when creating or reviewing GitHub Actions pipelines that build, test, containerize, and deploy .NET 10+ services in a monorepo. |
| language | YAML, Bash |
| framework | .NET 10+ |
| dependencies | actions/setup-dotnet@v4, actions/upload-artifact@v4, docker/setup-buildx-action@v3, docker/login-action@v3, docker/build-push-action@v6, azure/login@v2, Dependabot |
| source | GitHub Actions docs, actions/setup-dotnet, Microsoft Learn .NET CI guidance, 2026 pipeline guides; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# CI/CD for .NET 10 with GitHub Actions

## Overview

A pipeline for a .NET monorepo has three jobs: build and test, build and push the image, and deploy. The build job restores once, builds once, and tests without rebuilding. The image job consumes the same commit and tags the image with the full commit SHA. The deploy job runs behind a protected `environment:` and authenticates to the cloud with OIDC rather than stored keys. Path filters keep unrelated services from triggering builds, and a concurrency group cancels superseded pull request runs.

## Quick Reference

| Concern | Recommendation |
| --- | --- |
| SDK version | `global.json` read by `actions/setup-dotnet@v4` through `global-json-file` |
| Restore and build | `dotnet restore` once, then `--no-restore` and `--no-build` downstream |
| Test output | TRX files uploaded as artifacts with `if: always()` |
| NuGet cache | `cache: true` with `cache-dependency-path` pointing at `packages.lock.json` |
| Monorepo | `paths:` filters on triggers and per-service matrix entries |
| Image cache | `cache-from` and `cache-to` with `type=gha` |
| Image tag | Full `github.sha`; never `latest` |
| Cloud auth | OIDC with `id-token: write`; no long-lived secrets |
| Production gate | `environment: production` with required reviewers in repository settings |
| Permissions | `contents: read` at workflow level; widen per job only |
| Concurrency | Cancel in-progress runs for pull requests; never cancel deployments |
| Updates | Dependabot for `github-actions`, `nuget`, and `docker` ecosystems |

## Structure

```
.github/
├── workflows/
│   ├── ci.yml                  // Build, test, image, deploy
│   └── codeql.yml              // Optional security scanning
└── dependabot.yml              // Action, NuGet, and Docker update schedule
global.json                     // SDK pin read by setup-dotnet
packages.lock.json              // Per-project lock files for cache keys
```

## Templates

### Complete workflow

Illustrative template, not sample code.

```yaml
name: ci

on:
  push:
    branches: [main]
    paths:
      - "src/MyService/**"
      - "src/BuildingBlocks/**"
      - "Directory.Build.*"
      - "Directory.Packages.props"
      - "global.json"
      - ".github/workflows/ci.yml"
  pull_request:
    paths:
      - "src/MyService/**"
      - "src/BuildingBlocks/**"
      - "Directory.Build.*"
      - "Directory.Packages.props"
      - "global.json"
      - ".github/workflows/ci.yml"

permissions:
  contents: read

concurrency:
  group: ci-${{ github.ref }}
  cancel-in-progress: ${{ github.event_name == 'pull_request' }}

env:
  DOTNET_NOLOGO: "1"
  DOTNET_CLI_TELEMETRY_OPTOUT: "1"

jobs:
  build-test:
    runs-on: ubuntu-latest
    timeout-minutes: 20
    steps:
      - uses: actions/checkout@v4

      - uses: actions/setup-dotnet@v4
        with:
          global-json-file: global.json
          cache: true
          cache-dependency-path: "**/packages.lock.json"

      - name: Restore
        run: dotnet restore MyService.sln --locked-mode

      - name: Build
        run: dotnet build MyService.sln -c Release --no-restore

      - name: Test
        run: >
          dotnet test MyService.sln -c Release --no-build
          --logger "trx;LogFileName=test-results.trx"
          --results-directory TestResults

      - name: Upload test results
        if: always()
        uses: actions/upload-artifact@v4
        with:
          name: test-results
          path: TestResults/**/*.trx
          retention-days: 7

  image:
    needs: build-test
    if: github.event_name == 'push' && github.ref == 'refs/heads/main'
    runs-on: ubuntu-latest
    timeout-minutes: 30
    permissions:
      contents: read
      packages: write
    strategy:
      matrix:
        include:
          - service: myservice-api
            dockerfile: src/MyService/MyService.Api/Dockerfile
    steps:
      - uses: actions/checkout@v4

      - uses: docker/setup-buildx-action@v3

      - uses: docker/login-action@v3
        with:
          registry: ghcr.io
          username: ${{ github.actor }}
          password: ${{ secrets.GITHUB_TOKEN }}

      - uses: docker/build-push-action@v6
        with:
          context: .
          file: ${{ matrix.dockerfile }}
          push: true
          tags: ghcr.io/${{ github.repository_owner }}/${{ matrix.service }}:${{ github.sha }}
          build-args: |
            GIT_SHA=${{ github.sha }}
            APP_VERSION=${{ github.run_number }}
          cache-from: type=gha,scope=${{ matrix.service }}
          cache-to: type=gha,mode=max,scope=${{ matrix.service }}

  deploy:
    needs: image
    runs-on: ubuntu-latest
    timeout-minutes: 15
    environment:
      name: production
      url: https://api.example.com
    permissions:
      contents: read
      id-token: write
    steps:
      - uses: actions/checkout@v4

      - uses: azure/login@v2
        with:
          client-id: ${{ vars.AZURE_CLIENT_ID }}
          tenant-id: ${{ vars.AZURE_TENANT_ID }}
          subscription-id: ${{ vars.AZURE_SUBSCRIPTION_ID }}

      - name: Deploy chart
        run: |
          helm upgrade --install myservice ./deploy/helm/myservice \
            -f deploy/helm/myservice/values-production.yaml \
            --set image.tag=${{ github.sha }} \
            --rollback-on-failure --wait --timeout 5m
```

### Alternative image step: SDK container publish

Use this instead of `docker/build-push-action` when the Dockerfile is not needed:

```yaml
      - name: Publish container image
        run: |
          dotnet publish src/MyService/MyService.Api/MyService.Api.csproj \
            -c Release -t:PublishContainer \
            -p ContainerRegistry=ghcr.io \
            -p ContainerImageTags="${{ github.sha }}"
```

For an Aspire solution, `aspire publish -o <dir>` is an optional step (it runs the AppHost's publishing pipeline and writes artifacts; `--no-build` skips the implicit build when CI already built). `aspire deploy` is preview and needs `DOTNET_ASPIRE_ENABLE_DEPLOY_COMMAND=true`; do not put it in a production pipeline without checking your target.

### Dependabot configuration

Illustrative template, not sample code.

```yaml
version: 2
updates:
  - package-ecosystem: github-actions
    directory: /
    schedule:
      interval: weekly

  - package-ecosystem: nuget
    directory: /
    schedule:
      interval: weekly
    groups:
      microsoft-extensions:
        patterns: ["Microsoft.Extensions.*"]

  - package-ecosystem: docker
    directory: /src/MyService/MyService.Api
    schedule:
      interval: weekly
```

### Per-service change detection

Illustrative template, not sample code.

```yaml
jobs:
  changes:
    runs-on: ubuntu-latest
    outputs:
      api: ${{ steps.filter.outputs.api }}
    steps:
      - uses: actions/checkout@v4
      - uses: dorny/paths-filter@v3
        id: filter
        with:
          filters: |
            api:
              - "src/MyService/**"
              - "src/BuildingBlocks/**"
```

Downstream jobs use `if: needs.changes.outputs.api == 'true'`.

## Testing

- Run the test job on every pull request, including the TRX upload, so failures are visible without downloading logs.
- Run `dotnet test --no-build` only after a build step has succeeded in the same job; a missing build fails fast instead of silently rebuilding.
- Validate workflow syntax locally with `actionlint` before pushing.
- Use a branch protection rule that requires the `build-test` job to pass before merge.
- Confirm that the deploy job fails when `helm upgrade --rollback-on-failure` cannot reach ready state, and that the previous release is restored.
- Verify that the image digest pushed by the image job matches the digest the deploy job reports.

## Critical Rules

1. Pin the SDK in `global.json` with `"rollForward": "disable"` and pass it with `global-json-file`; do not hard-code a version in YAML.
2. Set `RestorePackagesWithLockFile` in each project, commit `packages.lock.json`, and restore once with `--locked-mode`; then build with `--no-restore` and test with `--no-build` so every job works from the same compiled output.
3. Set `permissions: contents: read` at the workflow root and grant `id-token: write` or `packages: write` only to the job that needs it.
4. Authenticate to cloud providers with OIDC federation; do not store long-lived client secrets in repository secrets.
5. Gate production with `environment:` and required reviewers configured in repository settings, which YAML cannot enforce.
6. Tag images with `github.sha` and deploy that exact tag; `latest` makes a deployment non-reproducible.
7. Cancel superseded runs only for pull requests with `cancel-in-progress: ${{ github.event_name == 'pull_request' }}`; cancelling a running deployment leaves the release half-applied.
8. Use `paths:` filters and per-service matrix entries in monorepos so a change to one service does not rebuild the others.

## Anti-Patterns to Avoid

```yaml
# ❌ WRONG: long-lived cloud secret stored in repository secrets
env:
  AZURE_CLIENT_SECRET: ${{ secrets.AZURE_CLIENT_SECRET }}

# ✅ CORRECT: OIDC federation, no stored credential
permissions:
  id-token: write
steps:
  - uses: azure/login@v2
    with:
      client-id: ${{ vars.AZURE_CLIENT_ID }}
```

```yaml
# ❌ WRONG: write-all token for every job
permissions: write-all

# ✅ CORRECT: read-only default, write granted per job
permissions:
  contents: read
```

```yaml
# ❌ WRONG: rebuilds the solution inside the test step
- run: dotnet test MyService.sln

# ✅ CORRECT: tests the output of the earlier build step
- run: dotnet test MyService.sln -c Release --no-build
```

```yaml
# ❌ WRONG: deploys a mutable tag
- run: helm upgrade --install myservice ./chart --set image.tag=latest

# ✅ CORRECT: deploys the immutable commit tag
- run: helm upgrade --install myservice ./chart --set image.tag=${{ github.sha }}
```

```yaml
# ❌ WRONG: action pinned to a moving branch
- uses: actions/checkout@main

# ✅ CORRECT: action pinned to a major version maintained by Dependabot
- uses: actions/checkout@v4
```

## Related Skills

- [dotnet-devops overview](../SKILL.md)
- [Docker images](docker.md) for the Dockerfile the image job builds
- [Helm charts](helm.md) for the chart the deploy job installs
- [Kubernetes manifests](kubernetes.md) for the resources Helm renders
- [dotnet-testing](../../dotnet-testing/SKILL.md) for test strategy and categories

## Additional Links

- [GitHub Actions: Workflow syntax](https://docs.github.com/actions/using-workflows/workflow-syntax-for-github-actions)
- [GitHub Actions: Configuring OpenID Connect in Azure](https://docs.github.com/actions/deployment/security-hardening-your-deployments/configuring-openid-connect-in-azure)
- [GitHub Actions: Caching dependencies](https://docs.github.com/actions/using-workflows/caching-dependencies-to-speed-up-workflows)
- [actions/setup-dotnet](https://github.com/actions/setup-dotnet)
- [Dependabot options reference](https://docs.github.com/code-security/dependabot/working-with-dependabot/dependabot-options-reference)
- [Building and testing .NET with GitHub Actions](https://learn.microsoft.com/dotnet/devops/github-actions-overview)
- [Dotnet test with Microsoft Testing Platform](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-intro)
