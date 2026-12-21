# Version-Aware Skill Maintenance

Single source for how agents detect project versions, verify APIs, and read reference metadata. Every skill router links here instead of repeating these rules. See [AGENTS.md](../../AGENTS.md) for contributor rules and the maintenance checklist.

## 1. Detect the project's versions before writing code

Read the project files instead of assuming the latest release:

- `global.json`: SDK version and roll-forward policy.
- `*.csproj`: `TargetFramework`, `LangVersion`, package references, and SDK attributes such as `Aspire.AppHost.Sdk`.
- `Directory.Packages.props`: central package versions.
- `Directory.Build.props` (and `Directory.Build.targets`): shared settings and analyzers.
- Other pins when present: `packages.lock.json`, `NuGet.config`, Dockerfiles, `.nvmrc` or other runtime pins.

Identify the .NET SDK, target framework, C# language version, and installed NuGet package versions. Prefer the project's existing versions over the latest available versions. Never upgrade dependencies, target frameworks, or language versions unless the user asks or the task requires it. In a multi-project solution, inspect the project being changed.

## 2. Verify APIs against the installed version

- Official documentation (Microsoft Learn and the library's own docs) is the primary source of truth.
- Check release notes and migration guides for breaking changes between the docs version and the project version.
- Use Context7 for third-party library documentation when appropriate.
- Verify API signatures against the actual package versions used by the project; use the package assembly or IntelliSense when the docs page covers a different version.
- Never assume an API from a newer release exists in an older version.
- When an API cannot be verified for the project's version, say so explicitly and point to the matching docs or package instead of inventing a signature.
- Keep retrieval focused on version-sensitive tasks. Purely conceptual questions about patterns, architecture, or language style do not need an external lookup.

## 3. Read reference metadata

Every reference file carries three compatibility rows in its frontmatter table:

| Row | Meaning |
| --- | --- |
| `verified_with` | Framework, package, and SDK versions the reference was actually checked against |
| `last_verified` | Date (YYYY-MM-DD) of the last technical verification |
| `verification_status` | `verified`, `partially-verified`, or `unverified` |

- `verified`: the reference's examples and claims were checked against the listed versions.
- `partially-verified`: the core guidance was checked, and the reference marks specific APIs or behaviors as unverified; confirm those items against the project's version.
- `unverified`: not checked; verify before use.

References carry no `version` row. The plugin version lives in the three manifests (`plugin.json`, `.claude-plugin/plugin.json`, `.github/plugin/marketplace.json`) and git tags.

Metadata records the last check, not a guarantee for other versions. Never invent package versions, and never claim compatibility without verification. When an item cannot be checked, mark it "unverified" in the reference text.

Compare the detected versions with the reference's `verified_with`. If the project's framework or package major is newer than the verified major (for example `net11.0` on an SDK 11 project against a reference verified on SDK 10.0.103), verification is mandatory before writing version-specific code: read that version's release notes and migration guides, confirm the API in official documentation, and fall back to the verified guidance when an API cannot be confirmed. Never describe a skill as verified on a newer major; a one-off check does not change metadata, and only maintainers update `verified_with` and `last_verified` after following section 6.

## 4. Skill-specific version notes

| Skill | Version-sensitive points |
| --- | --- |
| `dotnet-ai` | `Microsoft.Agents.AI.*` packages move in lockstep; a newer agent package can require a newer `Microsoft.Extensions.AI` (1.29.0 requires `Microsoft.Extensions.AI.Abstractions` >= 11.0.1, checked 2026-12-21). Prefer the project's installed versions. |
| `dotnet-api` | The EF Core provider major must match the EF Core major. Named query filters and the conditional `ExecuteUpdate` lambda are EF Core 10+; do not use them on EF Core 8 or 9. MediatR 12.x behavior delegates call `next()`; 13+ passes a token with `next(ct)` and adds a license decision. |
| `dotnet-csharp` | Check `LangVersion` and target framework before using C# 14 syntax such as `field` or extension blocks; older language versions cannot compile them. |
| `dotnet-devops` | Keep the Aspire AppHost SDK and `Aspire.Hosting.*` packages on the project's Aspire major version; Aspire majors change hosting and publish APIs. |
| `dotnet-griffin` | Griffin modules pin dependencies such as MediatR, Wolverine, EasyCaching, and Duende; match the project's referenced versions and do not mix signatures from different majors. |
| `dotnet-software-architecture` | MediatR, Wolverine, MassTransit, and EventStoreDB clients change APIs across majors; check the project's installed versions and migration guides. |
| `dotnet-testing` | Match the test project's xUnit major (2.x or v3; lifecycle methods return `Task` vs `ValueTask`), Testcontainers major, and Aspire version; never mix samples written for a different major. |

## 5. Version baselines and wording

Treat the framework version specified in a skill as its minimum supported baseline, not a guarantee that every future version is supported. When working with a newer target framework, detect the project's actual version and verify API availability against the corresponding official documentation. Use newer APIs only when their availability and compatibility are verified.

| Project targets | Agent behavior |
| --- | --- |
| `.NET 8` | Use .NET 8-compatible APIs |
| `.NET 9` | Use .NET 9-compatible APIs |
| `.NET 10` | Use .NET 10-compatible APIs |
| `.NET 11` or newer | Detect the actual version, verify APIs against the .NET docs for that version, use newer APIs only when verified and compatible with the project's dependencies |

- A `.NET 10+` or `EF Core 10+` label selects the reference; it does not make .NET 11 or EF Core 11 APIs available on its own. Verify first.
- Hardcoded framework, language, and library baselines in metadata use a `+` suffix: `.NET 10+`, `C# 14+`, `EF Core 10+`, `Aspire 13+`, `MediatR 13+`. A bare `10` or `13` reads as an exact version claim and goes stale as soon as the next major ships.
- `verified_with` keeps exact versions (for example `.NET SDK 10.0.103`, `Microsoft.EntityFrameworkCore 10.0.16`). It records what was actually checked, so it never uses `+`.
- Skill descriptions and router scope lines describe capabilities, not a fixed release. Use the baseline form and record the exact tested versions in `verified_with`.
- In templates and prerequisites, use the baseline form for minimum requirements: `.NET 10+ SDK`, `C# 14+`, `PostgreSQL 15+`. Keep an exact version where the instruction is historical or API-specific: "In .NET 10, the middleware stopped logging handled exceptions", "MediatR 12.5.0 uses `next()`", "verified against Aspire 13.6.5".
- Do not create separate skill copies for different .NET or package versions. Update metadata and version-gated notes in the existing reference.

## 6. Staying in step with new releases

Maintainers, after a framework or package release:

1. Check the scheduled release-monitoring issue for affected references.
2. Review release notes and migration guides for the new version.
3. Verify the affected APIs against official docs for the new version, and compile a small scratch project when the API shape changed.
4. Update the reference's version-gated guidance, `verified_with`, `last_verified`, `verification_status`, and `source` only after the docs and your checks agree.
5. Run the checks in [AGENTS.md](../../AGENTS.md).

Do not rewrite skills or claim compatibility with a new release without verification.
