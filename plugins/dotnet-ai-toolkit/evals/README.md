# Evals

These cases check that the seven skill roots in this plugin route and answer correctly. They run with `claude plugin eval`, which runs every case with the plugin and, by default, a baseline arm without it, then reports the difference.

## What is covered

| Tag | Cases | What a case checks |
|---|---|---|
| `routing` | 8 | The right skill root fires for a matching task (one case per root), and no `dotnet-ai-toolkit` skill fires for a Python request. |
| `quality` | 26 | A realistic .NET 10 request where the root's guidance should change the answer: C# 14 `field` keyword and async without blocking, RFC 7807 problem details, per-IP rate limiting, OpenAPI + Scalar, modular monolith, Wolverine outbox, chiseled multi-arch containers, Kubernetes restricted PSS, Aspire AppHost, Testcontainers + Respawn fixtures, `TimeProvider`, `IChatClient` middleware, RAG with `VectorStore`, MCP server tools, Griffin problem details, observability, Wolverine, TestBase, EventStoreDB, endpoint/auth/health setup, and version-aware responses. |
| `version` | 5 | Version-compatibility subset: pinned MediatR 12 behavior delegate, `LangVersion` 12 project asked for C# 14 features, EF Core 9 project asked for EF Core 10 APIs, an unverifiable Agent Framework API that must not be invented, and a `net11.0` project where `.NET 10+` is a baseline and newer APIs must be verified. Run just these with `--tag version`. |

Each case is `prompt.md` plus `graders/*.md`. The prompt frontmatter carries `tags`, `runs`, `max_turns`, `timeout_seconds`, `allowed_tools`, and `append_system_prompt`. Graders are regexes on the final answer (free and deterministic), `tool_used: Skill` checks for routing, and a few strict LLM PASS/FAIL rubrics for judgement calls. The agent answers in text and does not edit files, so cases run the same on Windows, macOS, and Linux and need no scaffold project.

## Requirements

- Claude Code CLI with `plugin eval` (checked on 2.1.302).
- A configured model and credential (the CLI uses your own Claude credential).

## Running

```bash
# validate the plugin first
claude plugin validate plugins/dotnet-ai-toolkit

# whole suite with the no-plugin baseline arm and a score threshold
claude plugin eval plugins/dotnet-ai-toolkit --no-publish --trust-plugin --model sonnet -j 3 --threshold 0.7 --max-cost-usd 15

# routing only, one run, no baseline
claude plugin eval plugins/dotnet-ai-toolkit --tag routing --runs 1 --ablation none --no-publish --trust-plugin --model sonnet

# one quality case, one run, no baseline while tuning a skill
claude plugin eval plugins/dotnet-ai-toolkit --case griffin-problem-details --runs 1 --ablation none --no-publish --trust-plugin --model sonnet
```

- `--no-publish` keeps the HTML report local. Omit it to upload the report to claude.ai.
- `--ablation none` skips the no-plugin baseline arm and is faster and cheaper for a single case.
- Results land in `plugins/dotnet-ai-toolkit/evals/results/` (git-ignored).
- `tool_used: Skill` graders are plugin-fired indicators in a two-arm run (the baseline arm cannot fire a plugin skill), so the score and delta come from the answer graders.

## CI

Two workflows run the suite in GitHub Actions; both need an `ANTHROPIC_API_KEY` repository secret and cost model usage.

- `evals.yml`: manual (`workflow_dispatch`). Runs the whole suite with inputs for `tag` and `threshold`, the baseline arm on, and uploads `evals-result.json` plus the `results/` report.
- `evals-pr.yml`: pull request gate for changes under `plugins/dotnet-ai-toolkit/skills/` and `evals/`. Runs only `--tag routing` with `--ablation none` and `--threshold 1`. Skips with a notice when the secret is absent (for example fork pull requests).

## Adding or changing a case

1. Create `evals/cases/<name>/prompt.md` with the frontmatter fields above and a realistic request.
2. Add one file per grader in `evals/cases/<name>/graders/`. Start with `type: 'regex'`; use `type: 'tool_used'` for routing; use `type: 'llm'` only for judgement calls, written as a strict `PASS if ... FAIL if ...` rubric.
3. Use API names that exist in the root's references. Do not grade names that the reference marks unverified.
4. Prefer several narrow regex graders (for example one per API name) over one broad alternation, so a failure shows which part of the answer is missing.
5. When a skill changes, adjust the case that would catch the regression.
