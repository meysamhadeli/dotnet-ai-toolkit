# AGENTS.md: Maintaining the .NET Skills Repository

This file tells AI agents and contributors how to add, edit, research, and verify content in `plugins/dotnet-ai-toolkit/skills/`. Read it before changing any file here. Paths below are relative to the repo root unless stated otherwise.

## 1. Purpose

Topic-based skills for modern .NET (10+) and C# services. Each reference should give the most popular, current best practice, grounded in official docs and well-known open-source projects. Content must be generic: examples must not depend on this booking repository. Skills are version-aware: they follow the consuming project's installed SDK, target framework, language version, and package versions. The shared rules live in [plugins/dotnet-ai-toolkit/version-awareness.md](plugins/dotnet-ai-toolkit/version-awareness.md); do not repeat them in routers or references.

## 2. Layout

```
repo root/
  README.md                         Repo landing page, install steps
  AGENTS.md                         This file
  CLAUDE.md                         Points to this file
  .claude-plugin/marketplace.json   Claude Code and Copilot marketplace (source: ./plugins/dotnet-ai-toolkit)
  .github/plugin/marketplace.json   Copilot CLI marketplace
  .agents/plugins/marketplace.json  Codex marketplace (source.path: ./plugins/dotnet-ai-toolkit)
  plugins/dotnet-ai-toolkit/
    plugin.json                     Portable and Codex manifest (skills: ./skills/)
    .claude-plugin/plugin.json      Claude Code and Copilot manifest (lists ./skills/<root>)
    version-awareness.md            Shared version-aware workflow (single source)
    release-tracking.json           Tracked .NET major and package majors for release monitor
    scripts/release-monitor/        Release monitor C# console app (Program.cs, ReleaseMonitor.csproj)
    evals/                          claude plugin eval suite
      README.md                     coverage, run commands, how to add a case
      cases/<name>/prompt.md        request plus tags and run settings
      cases/<name>/graders/*.md     regex, tool_used, or llm rubric
    skills/
      <root>/                       One topic root per folder
        SKILL.md                    Router: frontmatter, routing table, scope
        references/                 One concept per file
          <concept>.md
```

Plugin rules:
- Adding a root: create `plugins/dotnet-ai-toolkit/skills/<root>/SKILL.md`, then add the path to the `skills` array in `plugins/dotnet-ai-toolkit/.claude-plugin/plugin.json`. Codex picks it up from `skills/` automatically.
- Bump `version` in both plugin manifests (`plugin.json`, `.claude-plugin/plugin.json`) and in the Copilot marketplace entry (`.github/plugin/marketplace.json`) on every release.
- Validate JSON after any manifest edit: `python -m json.tool <file>`.

Current roots:

| Root | Covers |
|---|---|
| dotnet-csharp | Language practice: async, LINQ, collections, generics, nullable, records, pattern matching, DI, exceptions, file I/O, serialization, analyzers, editorconfig |
| dotnet-api | Endpoints and platform: minimal APIs, controllers, middleware, background services, problem details, validation, versioning, gRPC, HTTP clients, rate limiting, caching, auth, authorization, configuration, EF Core (PostgreSQL, MongoDB), logging, OpenTelemetry, audit, OpenAPI, MediatR |
| dotnet-software-architecture | System structure, repository, DDD, CQRS, messaging, event sourcing |
| dotnet-devops | Aspire, CI/CD, Docker, Kubernetes, Helm, YARP, observability (Collector, Tempo, Loki, Grafana) |
| dotnet-testing | Unit, integration, end-to-end tests |
| dotnet-ai | Microsoft Agent Framework, Semantic Kernel, Microsoft.Extensions.AI, MCP, RAG |
| dotnet-griffin | Griffin library: module registration, vertical-slice endpoints, CQRS pipeline behaviors, validation, problem details, domain events, DDD aggregates, EF Core write model, Mongo read model, EventStoreDB aggregates, Wolverine integration events, caching, JWT, OpenTelemetry, health checks, TestBase |

Rules:
- One concept per reference. Do not merge concepts to save files. Split a file that covers two topics.
- Do not create a new root without a clear topic gap. Add a row to the root's router and to `README.md` for any new root.

## 3. Reference file template

Every reference uses this order:

1. YAML-style frontmatter as a table: `| Field | Value |` with `name`, `description`, `language`, `framework`, `dependencies`, `source`, `verified_with`, `last_verified`, `verification_status`. References carry no `version` row: the plugin version lives only in the three manifests (`plugin.json`, `.claude-plugin/plugin.json`, `.github/plugin/marketplace.json`) and git tags. `language`, `framework`, and `dependencies` use `+` baselines (`.NET 10+`, `C# 14+`, `EF Core 10+`); `verified_with` names the exact SDK, framework, and package versions actually checked; `last_verified` is `YYYY-MM-DD`; `verification_status` is `verified`, `partially-verified`, or `unverified`.
2. `# Title`, then `## Overview`
3. `## Quick Reference` (table)
3a. Optional `## Version Compatibility` after Quick Reference, only when APIs differ between versions. State the validated version, the version-gated API shape, and what cannot be assumed on older or newer versions. Link [version-awareness.md](plugins/dotnet-ai-toolkit/version-awareness.md); do not repeat the generic detect-and-verify workflow.
4. `## Structure`
5. `## Templates` with the line "Illustrative template, not sample code." before code.
6. Optional `## Edge Cases` (source-verified behavior that belongs to neither Templates nor Testing)
7. `## Testing`
8. `## Critical Rules` (numbered, short, imperative)
9. `## Anti-Patterns` with `❌ WRONG` and `✅ CORRECT` pairs
10. Optional `## Agent Gotchas` (mistakes agents commonly make)
11. `## Prerequisites`
12. `## Knowledge Sources` (official links, with dates or versions where relevant)
13. `## Related Skills` (relative links)
14. `## Additional Links`

Keep code comments to one short line, and only when the code cannot show the point on its own.

## 4. Router SKILL.md template

- YAML frontmatter: `name`, `description`, `user-invocable: true`. Keep the description version-neutral ("modern .NET (10+)"); exact tested versions live in reference metadata.
- A routing table: task phrase to reference link.
- One `## Version-Aware Workflow` pointer to `../../version-awareness.md`. Do not copy its steps into the router.
- A Scope line that states what the root does not cover.

When you add a reference, add its row to the router and update the root row in `README.md`.

## 5. Research workflow

Use sources in this order of authority. Record the source in the reference's frontmatter and Knowledge Sources section.

1. **Microsoft Learn (official)**: `microsoft_docs_search` for an overview, `microsoft_code_sample_search` for code, `microsoft_docs_fetch` for full pages. Release notes for the current .NET version are the source for "what changed".
2. **Context7**: `resolve-library-id`, then `get-library-docs` for third-party libraries (EF Core providers, YARP, Testcontainers, Aspire packages, OpenTelemetry, MediatR, Semantic Kernel).
3. **Tavily** (`search`, `extract`, `crawl`, `research`): for popular practice and community articles. Prefer results from maintainers, Microsoft engineering blogs, and widely cited guides. Extract full pages when the snippet is not enough.
4. **GitHub**: study well-known projects for real patterns, for example `dotnet/aspire`, `dotnet/aspnetcore`, `dotnet/eShop`, `dotnet/yarp` and `microsoft/reverse-proxy`, `jbogard/MediatR`, `ardalis/CleanArchitecture`, `ardalis/Specification`, `open-telemetry/opentelemetry-dotnet`, `testcontainers/testcontainers-dotnet`, `dotnet/efcore`, `microsoft/semantic-kernel`, `modelcontextprotocol/csharp-sdk`. Cite the repo and path, not a copied block.
5. Blog posts and conference talks are supporting evidence only. Never use them as the sole source for a rule.

Search results can be large. Save them to a file and read the relevant part, rather than pasting them into context.

Rules for claims:
- Mark any fact that you could not verify with "unverified" in the reference. Do not state it as fact.
- Prefer API names checked against source or Learn pages over memory.
- Check package versions on NuGet before pinning them. Mark unchecked versions as unverified.
- Verify APIs against the version in `verified_with` (or the project's installed version when answering a user). Never assume an API from a newer release exists in an older version.
- Update `verified_with`, `last_verified`, and `verification_status` whenever a reference is re-verified. Record the verification in Knowledge Sources.
- When an API is version-gated, state the version explicitly in prose ("EF Core 10+", "MediatR 12.x calls `next()`").
- Treat `.NET 10+`, `C# 14+`, and package `+` labels as minimum supported baselines, never as a compatibility guarantee for newer majors. Skills must not claim support for a framework or package version whose APIs have not been verified; leave that to the agent's detect-and-verify workflow in version-awareness.md.

## 6. Editing rules (for agents)

- `create_file` cannot overwrite. To rewrite a file, delete it first, then create it, then re-read it for stray fences or duplicated sections.
- Use `replace_string_in_file` with 3 to 5 lines of unchanged context before and after the target. Use `multi_replace_string_in_file` for independent edits in one or more files.
- After every batch, check the frontmatter and the heading and fence counts (`^## `, `^` ``` `$`). A read range can look truncated; check with grep first.
- Do not create change-log or summary markdown files. Report changes in the chat.
- Keep each Critical Rule and Anti-Pattern verifiable. Delete rules you cannot support.

## 7. Verification

Run after every batch of edits. It checks all relative `.md` links:

```python
import os, re, sys
pat = re.compile(r'\]\(([^)\s]+\.md)(#[^)]*)?\)')
broken, n = [], 0
for root in sys.argv[1:]:
    for d, _, fs in os.walk(root):
        for f in fs:
            if not f.endswith('.md'):
                continue
            p = os.path.join(d, f)
            n += 1
            for m in pat.finditer(open(p, encoding='utf-8').read()):
                t = m.group(1)
                if t.startswith('http'):
                    continue
                if not os.path.exists(os.path.normpath(os.path.join(d, t))):
                    broken.append((p, t))
print('FILES_CHECKED:', n)
print('BROKEN:', len(broken))
for b in broken:
    print(b)
```

Run from the repository root: `python <script> plugins/dotnet-ai-toolkit`. Expect `BROKEN: 0`. CI walks `plugins/dotnet-ai-toolkit` (skipping `results`, `bin`, `obj`, `node_modules`) and reports the file count.

Eval check: `claude plugin validate plugins/dotnet-ai-toolkit` must pass. The eval suite lives under `plugins/dotnet-ai-toolkit/evals/`; see its `README.md` for run commands. When guidance in a root changes, add or adjust a case under `evals/cases/<name>/` (`prompt.md` plus `graders/*.md`). Version-gated guidance changes must keep the `version` tagged cases passing. Paid eval runs are not part of `ci.yml`: `.github/workflows/evals.yml` runs the full suite on manual dispatch and `.github/workflows/evals-pr.yml` runs the routing cases on pull requests. Both need the `ANTHROPIC_API_KEY` secret and skip without it.

Structure check: all 87 reference files and 7 `SKILL.md` files are covered by that count. For each touched reference, assert an even count from `grep -c '^```' <file>`, no `| version |` row, and no non-ASCII text outside the box-drawing arrows and the `❌`/`✅` markers.

Frontmatter check: each reference has `name`, `source`, `verified_with`, `last_verified`, and `verification_status` rows, and no `version` row. Grep for them across `skills/**/references/*.md`; CI fails on a missing or malformed row.

Release monitor: `.github/workflows/release-monitor.yml` runs weekly and on manual dispatch. It runs the C# console app at `scripts/release-monitor/` (`dotnet run --project plugins/dotnet-ai-toolkit/scripts/release-monitor -- plugins/dotnet-ai-toolkit/release-tracking.json`), which reads `release-tracking.json`, compares .NET and package majors against the latest stable versions, and opens one review issue when a newer major appears. Update `release-tracking.json` when a package is added to or removed from the validated references. The workflow never edits skills or claims compatibility.

## 8. Known open items

Track these in the next research pass. Do not treat them as verified.

- Newer majors than the verified baseline: every reference is verified on .NET SDK 10.0.103 and its listed package majors. `.NET 11`, EF Core 11, MediatR 15, Microsoft.Extensions.AI 11, Aspire 17, and any other newer major are verify-first: the release monitor reports them, and the `version-net11-baseline` eval case checks that agents detect `net11.0`, treat `.NET 10+` as a baseline, and verify APIs before use. Do not claim support for a newer major until a maintainer verifies the APIs and updates the metadata.
- `dotnet-devops/references/aspire.md`: verified on 2026-12-21 with Aspire 13.6.5 (AppHost SDK, Hosting.PostgreSQL/Redis/Docker/Azure.AppContainers, Testing, Npgsql EF, Redis caching) and `Microsoft.Extensions.ServiceDiscovery` 10.8.0 on .NET SDK 10.0.103. Still unverified: artifact formats, and `WaitFor` health-gating runtime behavior.
- `dotnet-devops/references/ci-cd.md`: done in 3.1.0. `-t:PublishContainer` step added. `aspire publish` left as a verify-first note; its options are not confirmed.
- `dotnet-devops/references/docker.md`: done inverifinerRuntimeIdentifiers` multi-arch verified (SDK 8.0.405, 9.0.102). SDK publish default covered by the existing section.
- `dotnet-devops/references/helm.md`: verified on helm.sh: `--rollback-on-failure`, `--wait` strategies (`watcher`, `hookOnly`, `legacy`). `--atomic` deprecation and Helm 5 removal from secondary sources. The schema `$ref` security claim is still unverified.
- `dotnet-devops/references/kubernetes.md`: done in 3.1.0. Default-deny NetworkPolicy and `restricted` PSA namespace label added. The `restricted` profile is confirmed on kubernetes.io.
- `dotnet-devops/references/yarp.md`: passive options, the parameterless `MapReverseProxy()` including passive checks, and the pipeline method names (`UseSessionAffinity`, `UseLoadBalancing`, `UsePassiveHealthChecks`) verified on Learn. Policy names `ConsecutiveFailures` and `TransportFailureRate` verified in YARP 2.2.0.
- `dotnet-api/references/middleware.md`: `IMiddleware` activation and scope rules verified on Learn. The `Map` prefix-stripping behavior is still unverified.
- `dotnet-api/references/minimal-api-endpoint.md`: `public partial class Program { }` matches the Learn sample in all `Program` references. The OpenAPI 3.1 default for .NET 10 is verified on Learn. The cookie-auth redirect rule for typed-result endpoints is still unverified.
- `dotnet-software-architecture/references/repository.md`: `Includes` now uses `Func<IQueryable<T>, IQueryable<T>>`, because `Include` needs a typed `Expression<Func<TEntity, TProperty>>`. Compile check still pending.
- Logging via pipeline (cqrs 1.1.0, vertical-slice, clean-architecture, event-driven, masstransit, wolverine, modular-monolith, `dotnet-api` logging and mediatr): the single `LoggingBehavior` in `cqrs.md` replaces per-feature log classes and handler `ILogger`. Still unverified: `[LoggerMessage]` in a generic partial class with an explicit `ILogger` field; MassTransit `UseConsumeFilter(typeof(...<>), context)` signature and order relative to retry and outbox; `ConsumeContext.GetRetryAttempt()`; Wolverine logging policy method names (`LogMessageStarting`, `MessageSuccessLogLevel`, `MessageExecutionLogLevel`, `HandlerChain.SuccessLogLevel`); `DetectChanges` effect of handlers invoked from a `SavingChanges` interceptor.
- dotnet-griffin: 18 references. Every reference was re-verified against the local Griffin source (`c:\Users\Pc\Desktop\griffin\src`) and expanded to the 369 to 460 line benchmark; each carries an `## Edge Cases` section and cites the four Griffin repositories (`booking-microservices`, `booking-modular-monolith`, `booking-monolith`, `griffin`). Settled from source: `Log`, `Caching`, `Validation`, `ProblemDetails`, `HealthCheck`, `Mongo`, `EFCore`, `Wolverine`, `EventStoreDB`, `OpenApi`, `Jwt`, `TestBase`, `Web` APIs (behavior methods, registration order, options defaults, container setup, checkpoint stream, `SecuritySchemeDocumentTransformer` schemes, `Griffin.Jwt` package versions). Remaining unverified are runtime-only because Docker Desktop was not running (container startup, span names, HTTP status output, RabbitMQ health check across mapped ports) plus unread modules: Polly and Utils. `AddCustomMediatR` is absent from the local source but appears in sample code; the reference marks it unverified. `NewApiVersionSet` builder shape and the Asp.Versioning package version remain unchecked against the installed package. `CachingBehavior` passes `TimeOfDay` to `SetAsync` (read from source); the runtime lifetime it produces is unverified.

## 9. Change checklist

Before finishing a change:

1. Reference metadata updated (`verified_with`, `last_verified`, `verification_status`), and the three plugin manifests bumped only when cutting a release.
2. Sources recorded in frontmatter and Knowledge Sources.
3. Unverified facts marked.
4. Router row and `README.md` row updated if a file or root was added.
5. Link check returns `BROKEN: 0`, fences are even, and no touched reference has a `version` row.
6. Known open items updated if one was resolved or added.
7. Eval case added or updated under `plugins/dotnet-ai-toolkit/evals/cases/` when skill guidance changed.
