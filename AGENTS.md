# AGENTS.md: Maintaining the .NET Skills Repository

This file tells AI agents and contributors how to add, edit, research, and verify content in `plugins/dotnet-ai-toolkit/skills/`. Read it before changing any file here. Paths below are relative to the repo root unless stated otherwise.

## 1. Purpose

Topic-based skills for .NET 10 and C# 14 services. Each reference should give the most popular, current best practice, grounded in official docs and well-known open-source projects. Content must be generic: examples must not depend on this booking repository.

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
    README.md                       Plugin docs, skill index, install steps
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

Rules:
- One concept per reference. Do not merge concepts to save files. Split a file that covers two topics.
- Do not create a new root without a clear topic gap. Add a row to the root's router and to `README.md` for any new root.

## 3. Reference file template

Every reference uses this order:

1. YAML-style frontmatter as a table: `| Field | Value |` with `name`, `description`, `version`, `language`, `framework`, `dependencies`, `source`. Bump `version` on every content change.
2. `# Title`, then `## Overview`
3. `## Quick Reference` (table)
4. `## Structure`
5. `## Templates` with the line "Illustrative template, not sample code." before code.
6. `## Testing`
7. `## Critical Rules` (numbered, short, imperative)
8. `## Anti-Patterns` with `❌ WRONG` and `✅ CORRECT` pairs
9. Optional `## Agent Gotchas` (mistakes agents commonly make)
10. `## Prerequisites`
11. `## Knowledge Sources` (official links, with dates or versions where relevant)
12. `## Related Skills` (relative links)
13. `## Additional Links`

Keep code comments to one short line, and only when the code cannot show the point on its own.

## 4. Router SKILL.md template

- YAML frontmatter: `name`, `description`, `user-invocable: true`.
- A routing table: task phrase to reference link.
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

Run from the repository root: `python <script> plugins/dotnet-ai-toolkit/skills`. Expect `BROKEN: 0`. The last full run reported 76 files and 0 broken.

Frontmatter check: each reference has `name`, `version`, and `source` rows. Grep for them across `skills/**/references/*.md`.

## 8. Known open items

Track these in the next research pass. Do not treat them as verified.

- `dotnet-devops/references/aspire.md`: done in 3.1.0. `Aspire.AppHost.Sdk/13.0.0` project form and file-based `#:sdk`/`#:package` form verified on Learn. Still unverified: `PublishWithContainerFiles`, the exact 13.5.x package versions on NuGet, and `WaitFor` health-gating notes.
- `dotnet-devops/references/ci-cd.md`: done in 3.1.0. `-t:PublishContainer` step added. `aspire publish` left as a verify-first note; its options are not confirmed.
- `dotnet-devops/references/docker.md`: done in 3.1.0. `ContainerRuntimeIdentifiers` multi-arch verified (SDK 8.0.405, 9.0.102). SDK publish default covered by the existing section.
- `dotnet-devops/references/helm.md`: done in 3.1.0. `--atomic` is absent from Helm 4.3.3 (`helm install`/`upgrade` docs); use `--rollback-on-failure`. `--cleanup-on-fail` exists on `upgrade` only; not added.
- `dotnet-devops/references/kubernetes.md`: done in 3.1.0. Default-deny NetworkPolicy and `restricted` PSA namespace label added. The `restricted` profile is confirmed on kubernetes.io.
- `dotnet-devops/references/yarp.md`: done in 1.1.0. `UsePassiveHealthChecks` is an `IReverseProxyApplicationBuilder` extension, and the default `MapReverseProxy()` includes passive checks. Policy names `ConsecutiveFailures` and `TransportFailureRate` verified in YARP 2.2.0.
- `dotnet-api/references/middleware.md`: not re-verified against live docs.
- `dotnet-api/references/minimal-api-endpoint.md`: `public partial class Program { }` now matches the Learn sample in all `Program` references (also api-controller, grpc, integration-testing, monolith, modular-monolith, vertical-slice). The OpenAPI 3.1 statement is still unverified.
- `dotnet-software-architecture/references/repository.md`: `Includes` now uses `Func<IQueryable<T>, IQueryable<T>>`, because `Include` needs a typed `Expression<Func<TEntity, TProperty>>`. Compile check still pending.

## 9. Change checklist

Before finishing a change:

1. Frontmatter updated and `version` bumped.
2. Sources recorded in frontmatter and Knowledge Sources.
3. Unverified facts marked.
4. Router row and `README.md` row updated if a file or root was added.
5. Link check returns `BROKEN: 0`.
6. Known open items updated if one was resolved or added.
