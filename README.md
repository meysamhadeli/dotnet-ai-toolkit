# .NET AI Toolkit

> Agent skills for building .NET services: APIs, C#, architecture, testing, DevOps, and AI.

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Version](https://img.shields.io/badge/version-1.0.0-green.svg)](plugins/dotnet-ai-toolkit/.claude-plugin/plugin.json)

Skill roots for .NET 10 and C# 14. Each root has a `SKILL.md` router and a `references/` folder. Agents load only the reference that fits the task.

## Skill roots

| Root | Use it when |
|---|---|
| [dotnet-csharp](plugins/dotnet-ai-toolkit/skills/dotnet-csharp/SKILL.md) | Writing C# language practice such as async programming and LINQ |
| [dotnet-api](plugins/dotnet-ai-toolkit/skills/dotnet-api/SKILL.md) | Exposing endpoints, middleware, background services, errors, versioning, gRPC, HTTP clients, rate limiting, caching, auth, validation, configuration, EF Core, logging, OpenTelemetry, or audit |
| [dotnet-software-architecture](plugins/dotnet-ai-toolkit/skills/dotnet-software-architecture/SKILL.md) | Choosing system structure, DDD or simple entities, CQRS, MediatR, messaging, or event sourcing |
| [dotnet-devops](plugins/dotnet-ai-toolkit/skills/dotnet-devops/SKILL.md) | Building pipelines, containers, Kubernetes manifests, running services with Aspire, the YARP API gateway, or observability |
| [dotnet-testing](plugins/dotnet-ai-toolkit/skills/dotnet-testing/SKILL.md) | Writing unit, integration, or end-to-end tests |
| [dotnet-ai](plugins/dotnet-ai-toolkit/skills/dotnet-ai/SKILL.md) | AI features in .NET services: Microsoft Agent Framework, Semantic Kernel, and Microsoft.Extensions.AI |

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

## Documentation

- [Plugin README](plugins/dotnet-ai-toolkit/README.md): usage examples and supported providers.
- [AGENTS.md](AGENTS.md): how to add, edit, and verify skill content.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for the contribution workflow.

## License

MIT License. See [LICENSE](LICENSE).
