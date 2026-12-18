# .NET AI Toolkit

> Agent skills for building .NET services: APIs, C#, architecture, testing, DevOps, and AI.

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](../../LICENSE)
[![Version](https://img.shields.io/badge/version-1.0.0-green.svg)](.claude-plugin/plugin.json)

## Overview

**dotnet-ai-toolkit** provides 6 skill roots for .NET development. Each root folder has a `SKILL.md` router and a `references/` folder. Load only the reference that fits the task.

## Skill roots

| Root | Use it when |
|---|---|
| [dotnet-csharp](skills/dotnet-csharp/SKILL.md) | Writing C# language practice such as async programming and LINQ |
| [dotnet-api](skills/dotnet-api/SKILL.md) | Exposing endpoints, middleware, background services, errors, versioning, gRPC, HTTP clients, rate limiting, caching, auth, validation, configuration, EF Core on PostgreSQL or MongoDB, logging, OpenTelemetry, or audit |
| [dotnet-software-architecture](skills/dotnet-software-architecture/SKILL.md) | Choosing system structure, DDD or simple entities, CQRS, MediatR, messaging, or event sourcing |
| [dotnet-devops](skills/dotnet-devops/SKILL.md) | Building pipelines, containers, Kubernetes manifests, running services with Aspire, the YARP API gateway, or the OpenTelemetry Collector with Tempo, Loki, and Grafana |
| [dotnet-testing](skills/dotnet-testing/SKILL.md) | Writing unit, integration, or end-to-end tests |
| [dotnet-ai](skills/dotnet-ai/SKILL.md) | AI features in .NET services: Microsoft Agent Framework, Semantic Kernel, and Microsoft.Extensions.AI |

## Install

### skills.sh

Install all skills:

```bash
npx skills add meysamhadeli/dotnet-ai-toolkit
```

Install a single skill root, for example `dotnet-api`:

```bash
npx skills add meysamhadeli/dotnet-ai-toolkit --skill dotnet-api
```

### Claude Code marketplace

```bash
claude plugin marketplace add meysamhadeli/dotnet-ai-toolkit
claude plugin install dotnet-ai-toolkit@dotnet-ai-toolkit
```

### GitHub Copilot CLI marketplace

```bash
copilot plugin marketplace add meysamhadeli/dotnet-ai-toolkit
copilot plugin install dotnet-ai-toolkit@dotnet-ai-toolkit
```

### OpenAI Codex marketplace

```bash
codex plugin marketplace add meysamhadeli/dotnet-ai-toolkit
```

Then open the Plugins Directory in the Codex app and install `dotnet-ai-toolkit` from this marketplace.

### Supported providers

| Provider | Manifest | Surface |
|---|---|---|
| Claude Code | `.claude-plugin/plugin.json` | Skills listed per root |
| GitHub Copilot CLI | `plugin.json` | Skills listed per root |
| OpenAI Codex | `plugin.json` (`extensions.com.openai`) | `./skills/` directory |

## Usage Examples

**Add a minimal API endpoint with validation:**
> "Add a POST endpoint for creating orders with validation and OpenAPI metadata."

Loads `dotnet-api` and reads [minimal-api-endpoint.md](skills/dotnet-api/references/minimal-api-endpoint.md).

## Contributing

See [CONTRIBUTING.md](../../CONTRIBUTING.md) for the contribution workflow.

## License

This project is licensed under the MIT License. See the [LICENSE](../../LICENSE) file for details.
