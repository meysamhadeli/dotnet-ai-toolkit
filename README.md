# .NET AI Toolkit

> Agent skills for building .NET services: APIs, C#, architecture, testing, DevOps, and AI.

[![Validate plugin](https://img.shields.io/github/actions/workflow/status/meysamhadeli/dotnet-ai-toolkit/ci.yml?label=validate%20plugin)](https://github.com/meysamhadeli/dotnet-ai-toolkit/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Version](https://img.shields.io/badge/version-1.2.0-green.svg)](plugins/dotnet-ai-toolkit/.claude-plugin/plugin.json)

Each skill root has a `SKILL.md` router and a `references/` folder; agents load only the reference that fits the task.

## Skill roots

| Root | Use it when |
|---|---|
| [dotnet-csharp](plugins/dotnet-ai-toolkit/skills/dotnet-csharp/SKILL.md) | Writing C# language practice such as async programming and LINQ |
| [dotnet-api](plugins/dotnet-ai-toolkit/skills/dotnet-api/SKILL.md) | Exposing endpoints, middleware, background services, errors, versioning, gRPC, HTTP clients, rate limiting, caching, auth, validation, configuration, EF Core, logging, OpenTelemetry, or audit |
| [dotnet-software-architecture](plugins/dotnet-ai-toolkit/skills/dotnet-software-architecture/SKILL.md) | Choosing system structure, DDD or simple entities, CQRS, MediatR, messaging, or event sourcing |
| [dotnet-devops](plugins/dotnet-ai-toolkit/skills/dotnet-devops/SKILL.md) | Building pipelines, containers, Kubernetes manifests, running services with Aspire, the YARP API gateway, or observability |
| [dotnet-testing](plugins/dotnet-ai-toolkit/skills/dotnet-testing/SKILL.md) | Writing unit, integration, or end-to-end tests |
| [dotnet-ai](plugins/dotnet-ai-toolkit/skills/dotnet-ai/SKILL.md) | AI features in .NET services: Microsoft Agent Framework, Semantic Kernel, and Microsoft.Extensions.AI |
| [dotnet-griffin](plugins/dotnet-ai-toolkit/skills/dotnet-griffin/SKILL.md) | Building services on the Griffin library: module registration, vertical-slice endpoints, CQRS behaviors, EF Core, Mongo, EventStoreDB, Wolverine, caching, JWT, observability, health checks, and integration tests |

## Version-aware skills

Skills follow the project's installed versions instead of assuming the latest release.

- **Detect.** Read `global.json`, `*.csproj`, `Directory.Packages.props`, and `Directory.Build.props` for the SDK, target framework, `LangVersion`, and package versions. Never upgrade unless asked or required.
- **Verify.** Official docs first, then release notes and migration guides. Never assume a newer API exists in an older version; say when an API cannot be verified. `.NET 10+` and `C# 14+` are minimum baselines, not compatibility guarantees, so newer targets are verified before use.
- **Track.** Each reference records `verified_with`, `last_verified`, and `verification_status` (baseline: .NET SDK 10.0.103), and [release-monitor.yml](.github/workflows/release-monitor.yml) opens an issue when a newer major appears without changing skills. The plugin version lives only in the manifests and git tags, not in each reference.

> [!IMPORTANT]
> `.NET 10+` and `C# 14+` are minimum baselines, not guarantees. A project on a newer target framework is verified against that version's docs before newer APIs are used.

These rules live once in [version-awareness.md](plugins/dotnet-ai-toolkit/version-awareness.md). Every skill router (`SKILL.md`) points to that file only; no router or reference duplicates the workflow.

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

> [!NOTE]
> Then open the Plugins Directory in the Codex app and install `dotnet-ai-toolkit` from this marketplace.

## Evals

The plugin ships a `claude plugin eval` suite under [plugins/dotnet-ai-toolkit/evals](plugins/dotnet-ai-toolkit/evals/README.md): 8 routing cases (one per skill root plus a negative case) and 26 quality cases, including 5 version-compatibility cases, with regex, rubric, and skill-fired graders.

```bash
# validate the plugin, then run the eval suite with a baseline arm
claude plugin validate plugins/dotnet-ai-toolkit
claude plugin eval plugins/dotnet-ai-toolkit --no-publish --trust-plugin --model sonnet -j 3 --threshold 0.7 --max-cost-usd 15

# one case, one run, no baseline while tuning a skill
claude plugin eval plugins/dotnet-ai-toolkit --case csharp-modern-field --runs 1 --ablation none --no-publish --trust-plugin --model sonnet
```

> [!NOTE]
> Evals call a paid model. The [evals README](plugins/dotnet-ai-toolkit/evals/README.md) covers single cases, tag filters, and how to add a case.

> [!TIP]
> In GitHub Actions, [evals.yml](.github/workflows/evals.yml) runs the full suite manually and [evals-pr.yml](.github/workflows/evals-pr.yml) runs the routing cases on pull requests; both need an `ANTHROPIC_API_KEY` repository secret.

## Documentation

- [Version-aware workflow](plugins/dotnet-ai-toolkit/version-awareness.md): project version detection, API verification, metadata, and release maintenance.
- [Evals](plugins/dotnet-ai-toolkit/evals/README.md): eval cases, graders, and run commands.
- [AGENTS.md](AGENTS.md): how to add, edit, and verify skill content.
- [CONTRIBUTING.md](CONTRIBUTING.md): contribution workflow and checks.

## Support

If you like my work, feel free to:

- ⭐ this repository. And we will be happy together :)

Thanks a bunch for supporting me!

## Contributing

Bug reports, feature requests and pull requests are welcome. Start with
[CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT © 2026 dotnet-ai-toolkit contributors](./LICENSE)
