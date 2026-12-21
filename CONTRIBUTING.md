# Contributing

This repository is markdown skills that teach AI coding agents modern .NET (10+) and C# practices. No build step, no dependencies. If you can edit markdown, you can contribute.

## Quick start

1. Fork and clone the repository.
2. Create a branch, for example `docs/fix-async-example`.
3. Edit markdown under `plugins/dotnet-ai-toolkit/skills/`.
4. Run the checks below.
5. Open a pull request with a conventional title such as `docs: fix async example`.

## What to change

| Goal | Edit |
| --- | --- |
| Fix a typo or wrong claim | The matching `skills/<root>/references/<concept>.md` |
| Add a topic to an existing skill | A new reference, its row in `skills/<root>/SKILL.md`, and the root row in `README.md` |
| Add a new skill root | `skills/<root>/SKILL.md` and `"./skills/<root>"` in `plugins/dotnet-ai-toolkit/.claude-plugin/plugin.json` |
| Report a bug or wrong guidance | Open an issue with the file, expected result, and actual result |

Layout:

```text
plugins/dotnet-ai-toolkit/
  plugin.json                  manifests (version lives here, in .claude-plugin/plugin.json, and in .github/plugin/marketplace.json)
  version-awareness.md         shared version-aware workflow for all skills
  release-tracking.json        tracked .NET and package majors for release monitoring
  evals/cases/<case>/          prompt.md plus graders/*.md for claude plugin eval
  skills/<root>/
    SKILL.md                   router: frontmatter, routing table, scope, version-aware pointer
    references/<concept>.md    one concept per file
```

The reference template, section order, research workflow, and full verification script are in [AGENTS.md](AGENTS.md). Read it before adding a file.

## Rules

- Follow the section order in [AGENTS.md](AGENTS.md). References carry no `version` row; the plugin version lives in the three manifests and git tags.
- Keep every rule verifiable. Mark anything you could not check as "unverified".
- Follow the [version-aware workflow](plugins/dotnet-ai-toolkit/version-awareness.md): keep skill descriptions version-neutral, verify APIs against the project's installed versions, and record `verified_with`, `last_verified`, and `verification_status` on every reference.
- Use `+` baselines for framework, language, and library versions (`.NET 10+`, `C# 14+`, `EF Core 10+`) and exact versions only in `verified_with` or version-gated facts. A `+` label is the minimum baseline, not a compatibility guarantee for newer majors.
- Keep examples generic. Cite the source in the `source` row and the Knowledge Sources section.
- ASCII English only, apart from folder-tree arrows and the Anti-Pattern cross/check markers.
- One topic per pull request. Do not add changelog or summary files.
- Never include credentials or personal data.

## Checks

Run from the repository root. Python 3 only; CI runs the same checks.

```bash
# JSON manifests parse
for f in skills.sh.json .claude-plugin/marketplace.json .github/plugin/marketplace.json \
  .agents/plugins/marketplace.json plugins/dotnet-ai-toolkit/plugin.json \
  plugins/dotnet-ai-toolkit/.claude-plugin/plugin.json; do
  python -m json.tool "$f" > /dev/null || echo "BAD $f"
done

# Every reference has source and verification metadata rows, and no version row (no output means OK)
grep -l '^| version |' plugins/dotnet-ai-toolkit/skills/*/references/*.md
grep -L '^| source |' plugins/dotnet-ai-toolkit/skills/*/references/*.md
grep -L '^| verified_with |' plugins/dotnet-ai-toolkit/skills/*/references/*.md
grep -L '^| last_verified | [0-9]\{4\}-[0-9]\{2\}-[0-9]\{2\} |' plugins/dotnet-ai-toolkit/skills/*/references/*.md
grep -L '^| verification_status | \(verified\|partially-verified\|unverified\) |' plugins/dotnet-ai-toolkit/skills/*/references/*.md

# Skill count matches the manifest, and the three manifest versions match
ls plugins/dotnet-ai-toolkit/skills/*/SKILL.md | wc -l
grep -c '"./skills/' plugins/dotnet-ai-toolkit/.claude-plugin/plugin.json
grep -n '"version"' plugins/dotnet-ai-toolkit/plugin.json \
  plugins/dotnet-ai-toolkit/.claude-plugin/plugin.json .github/plugin/marketplace.json
```

Link check (same check as CI):

```python
import os, re
link = re.compile(r'\]\(([^)\s]+\.md)(#[^)]*)?\)')
broken = []
for d, _, fs in os.walk("plugins/dotnet-ai-toolkit/skills"):
    for f in fs:
        if f.endswith(".md"):
            p = os.path.join(d, f)
            for m in link.finditer(open(p, encoding="utf-8").read()):
                t = m.group(1)
                if not t.startswith("http") and not os.path.exists(os.path.normpath(os.path.join(d, t))):
                    broken.append((p, t))
print("BROKEN:", len(broken))
```

Expect `BROKEN: 0`. CI ([ci.yml](.github/workflows/ci.yml)) also validates the plugin with the Claude Code CLI.

Eval suite (optional; calls a paid model): `claude plugin eval plugins/dotnet-ai-toolkit --case route-dotnet-csharp --runs 1 --ablation none --no-publish --trust-plugin --model sonnet`. See [evals/README.md](plugins/dotnet-ai-toolkit/evals/README.md). In GitHub Actions, [evals.yml](.github/workflows/evals.yml) runs the whole suite manually and [evals-pr.yml](.github/workflows/evals-pr.yml) runs the routing cases on pull requests; both need an `ANTHROPIC_API_KEY` secret and skip without one.

## Pull requests

- Conventional title: `feat:`, `fix:`, `docs:`, `ci:`, `test:`, or `chore:`.
- One topic per PR. Say what you verified and what remains unverified.

Questions? Open an issue.
