| Field | Value |
| --- | --- |
| name | roslyn-analyzers |
| description | Roslyn analyzers and code fixes for C# 14+ and .NET 10+: enabling built-in analyzers, analysis levels, severity configuration through .editorconfig, Microsoft.CodeAnalysis.NetAnalyzers, custom analyzers and code fixes, diagnostic IDs, suppression rules, and CI enforcement. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.CodeAnalysis.CSharp (Roslyn), Microsoft.CodeAnalysis.Analyzers, Microsoft.CodeAnalysis.Testing, xunit |
| source | Microsoft Learn - .NET code analysis overview, Roslyn analyzer and code fix tutorial; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Roslyn Analyzers

## Overview

Analyzers run during compilation and report diagnostics as warnings or errors. Code fixes offer one-click corrections in the IDE. The .NET SDK ships analyzers for correctness, performance, and API use. You can add your own to enforce team rules that the SDK cannot know.

## Decision Guide

| Need | Use |
| --- | --- |
| Catch common bugs and API misuse | Built-in .NET analyzers (enabled by default) |
| Stricter rules across the solution | `AnalysisLevel` and `AnalysisMode` |
| Set severity per rule | `.editorconfig` `dotnet_diagnostic.<id>.severity` |
| Enforce a team convention | Custom analyzer with a code fix |
| Ban a specific API | `RS0030` banned API analyzer with `BannedApiAnalyzers.txt` |
| Third-party rules | Analyzer NuGet package (for example SonarAnalyzer.CSharp) |

## Quick Reference

| Setting | Where | Effect |
| --- | --- | --- |
| `AnalysisLevel` | Project | Rule set version (for example `latest-recommended`) |
| `AnalysisMode` | Project | Which rule categories are on (`Recommended`, `All`) |
| `EnforceCodeStyleInBuild` | Project | Runs IDE style rules during build |
| `TreatWarningsAsErrors` | Project or `Directory.Build.props` | Warnings fail the build |
| `dotnet_diagnostic.CA1822.severity` | `.editorconfig` | Per-rule severity |
| `CodeAnalysisTreatWarningsAsErrors` | Project | Only analyzer warnings become errors |

## Enabling Analyzers in a Project

```xml
<PropertyGroup>
  <TargetFramework>net10.0</TargetFramework>
  <LangVersion>latest</LangVersion>
  <Nullable>enable</Nullable>
  <AnalysisLevel>latest-recommended</AnalysisLevel>
  <AnalysisMode>Recommended</AnalysisMode>
  <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
  <CodeAnalysisTreatWarningsAsErrors>true</CodeAnalysisTreatWarningsAsErrors>
</PropertyGroup>
```

Put shared settings in `Directory.Build.props` so every project inherits them. Use `AnalysisMode=All` only for a short cleanup pass; it produces many findings.

## Severity in `.editorconfig`

```ini
root = true

[*.cs]
dotnet_diagnostic.CA1822.severity = suggestion
dotnet_diagnostic.CA2007.severity = none
dotnet_diagnostic.CA1062.severity = none
dotnet_diagnostic.CA2000.severity = warning
dotnet_diagnostic.CA2200.severity = error
dotnet_diagnostic.IDE0072.severity = warning
```

| Value | Meaning |
| --- | --- |
| `error` | Build fails |
| `warning` | Visible, build continues unless warnings are errors |
| `suggestion` | IDE hint only |
| `silent` | Not shown |
| `none` | Disabled |

See [editorconfig](editorconfig.md) for full setup.

## Common Built-in Rules

| Rule | Catches |
| --- | --- |
| CA1822 | Member can be `static` |
| CA2007 | `ConfigureAwait` missing in library code |
| CA2000 | Disposable not disposed on all paths |
| CA2200 | `throw ex;` resets the stack |
| CA2016 | `CancellationToken` not forwarded |
| CA1849 | Sync call inside async method |
| CA1307 / CA1309 | Missing `StringComparison` (CA1307) or non-ordinal comparison where ordinal is intended (CA1309) |
| CA1305 | Missing `IFormatProvider` |
| IDE0072 | Missing switch cases on enum |
| IDE0051 / IDE0052 | Unused private members |

## Suppression

Suppress only with a reason, and only at the narrowest scope.

```csharp
[SuppressMessage("Performance", "CA1822:Mark members as static",
    Justification = "Overridden by generated partial in the build")]
public int Compute() => 42;
```

For one line, use `#pragma warning disable CA1822` and restore afterward. Never disable a rule globally to silence one call site.

## Writing a Custom Analyzer

An analyzer is a class that inherits `DiagnosticAnalyzer` and registers actions on syntax or symbols.

```csharp
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoDateTimeNowAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "TEAM0001";

    private static readonly DiagnosticDescriptor Rule = new(
        id: Id,
        title: "Use TimeProvider instead of DateTime.UtcNow",
        messageFormat: "Inject TimeProvider instead of calling DateTime.UtcNow",
        category: "Design",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.SimpleMemberAccessExpression);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var access = (MemberAccessExpressionSyntax)context.Node;
        if (access.Name.Identifier.ValueText != "UtcNow") return;

        var symbol = context.SemanticModel.GetSymbolInfo(access).Symbol;
        if (symbol?.ContainingType?.ToDisplayString() != "System.DateTime") return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, access.GetLocation()));
    }
}
```

Rules for analyzers:

- Keep analysis cheap; avoid walking the whole tree per node.
- Use the semantic model to check symbols, not text matching on names alone.
- Ship a code fix for mechanical corrections; for `TEAM0001` a fix would inject `TimeProvider`, which is a refactor, so report only.
- Test with `Microsoft.CodeAnalysis.Testing`; the example uses `CSharpAnalyzerTest<TAnalyzer, DefaultVerifier>`.

## Testing an Analyzer

```csharp
using Microsoft.CodeAnalysis.Testing;
using Xunit;

public sealed class NoDateTimeNowAnalyzerTests
{
    [Fact]
    public async Task Reports_utc_now()
    {
        const string source = """
            using System;
            class C { void M() { var t = {|#0:DateTime.UtcNow|}; } }
            """;

        var test = new CSharpAnalyzerTest<NoDateTimeNowAnalyzer, DefaultVerifier>
        {
            TestCode = source,
            ExpectedDiagnostics = { new DiagnosticResult("TEAM0001", DiagnosticSeverity.Warning).WithLocation(0) },
        };
        test.TestState.AdditionalReferences.Add(typeof(object).Assembly);
        await test.RunAsync();
    }
}
```

Analyzers ship as a `netstandard2.0` library referenced with `ReferenceOutputAssembly="false"` and `Analyzer` item type.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: disabling a category to silence noise
<NoWarn>$(NoWarn);CA</NoWarn>

// ✅ CORRECT: disable one rule with a reason in .editorconfig
dotnet_diagnostic.CA1822.severity = suggestion

// ❌ WRONG: suppressing a correctness warning to get the build green
#pragma warning disable CA2000
var stream = File.OpenWrite(path);
#pragma warning restore CA2000

// ✅ CORRECT: fix the disposal
using var stream = File.OpenWrite(path);

// ❌ WRONG: analyzer reports on generated code and noise
context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.SimpleMemberAccessExpression);

// ✅ CORRECT: skip generated code; ConfigureGeneratedCodeAnalysis controls the flags
context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);

// ❌ WRONG: analyzer uses string matching on type names
if (node.ToString().Contains("DateTime.UtcNow")) report();

// ✅ CORRECT: symbol-based check
```

## Agent Gotchas

1. Agents add `NoWarn` globally to silence analyzers; they should fix or suppress one rule at one site.
2. Agents write `#pragma warning disable` without a restore, silencing the rest of the file.
3. Agents assume `AnalysisMode=All` is a CI default; it is a noisy audit mode.
4. Agents write analyzers that match text instead of symbols.
5. Agents ship analyzers without tests.
6. Agents forget `Nullable` and `LangVersion` settings, which change which diagnostics appear.

## Prerequisites

- .NET 10+ SDK with the built-in analyzers enabled by default
- For custom analyzers: `Microsoft.CodeAnalysis.CSharp` and an analyzer project targeting `netstandard2.0`

## Knowledge Sources

Paraphrased from Microsoft Learn: ".NET code analysis overview", "Analyzer configuration", and "Tutorial: Write your first analyzer and code fix". Rule IDs and defaults can change between SDK versions; check the rule documentation for the SDK you use.

## Related Skills

- [editorconfig](editorconfig.md) - Severity and style configuration
- [coding-standards](coding-standards.md) - Rules the team enforces
- [coding-smells](coding-smells.md) - Smells that analyzers can catch
- [nullable-reference-types](nullable-reference-types.md) - Nullable analysis

## References

- [Microsoft Learn: .NET code analysis overview](https://learn.microsoft.com/dotnet/fundamentals/code-analysis/overview)
- [Microsoft Learn: Analyzer configuration](https://learn.microsoft.com/dotnet/fundamentals/code-analysis/configuration-options)
- [Microsoft Learn: Write your first analyzer and code fix](https://learn.microsoft.com/dotnet/csharp/roslyn-sdk/tutorials/how-to-write-csharp-analyzer-code-fix)
