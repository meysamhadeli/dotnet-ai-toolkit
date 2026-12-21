---
name: dotnet-csharp
description: "C# language practices for modern .NET (10+) and C# 14+, one concept per reference: generics, collections, records, pattern matching, exceptions, resources and disposal, async, LINQ, nullable reference types, dependency injection, serialization, modern features, SOLID, Roslyn analyzers, globalization, file I/O, editorconfig, coding smells, and coding standards. Use when writing or reviewing C# code."
user-invocable: true
---

# dotnet-csharp

Routes C# language questions to the matching reference file. Load only the file that fits the task.

## Routing

| Reference | Use when |
| --- | --- |
| [async-programming.md](references/async-programming.md) | Writing or reviewing `async`/`await`, cancellation, `ValueTask`, concurrency limits, or `IAsyncEnumerable<T>` |
| [linq-syntax.md](references/linq-syntax.md) | Writing LINQ queries, choosing `Any` or `Count`, handling deferred execution, or projecting EF Core queries |
| [nullable-reference-types.md](references/nullable-reference-types.md) | Declaring nullable annotations, adding guard clauses, using `required` members, or reviewing `!` usage |
| [generics.md](references/generics.md) | Writing generic constraints, static abstract members, generic math, or variance |
| [collections.md](references/collections.md) | Choosing collection types, collection expressions, comparers, or frozen and immutable collections |
| [records.md](references/records.md) | Choosing `class`, `record`, `record struct`, or `struct`, or modeling value objects |
| [pattern-matching.md](references/pattern-matching.md) | Writing switch expressions, property, relational, list, or positional patterns |
| [exceptions.md](references/exceptions.md) | Designing exceptions, returning results for expected failures, or mapping exceptions to ProblemDetails |
| [resources-and-disposal.md](references/resources-and-disposal.md) | Disposing resources with `using`, `SafeHandle`, or `HttpClient` lifetime |
| [dependency-injection.md](references/dependency-injection.md) | Registering services, choosing lifetimes, or avoiding captive dependencies |
| [serialization.md](references/serialization.md) | Using System.Text.Json source generation, AOT-safe JSON, or polymorphism |
| [modern-csharp-features.md](references/modern-csharp-features.md) | Using C# 13 and C# 14 features such as `params` collections, `Lock`, `field`, or extension members |
| [solid-principles.md](references/solid-principles.md) | Reviewing class responsibilities, abstractions, or dependency direction |
| [roslyn-analyzers.md](references/roslyn-analyzers.md) | Enabling analyzers, setting severities, or writing a custom analyzer and code fix |
| [globalization.md](references/globalization.md) | Comparing strings, formatting or parsing culture-specific values, time zones, or localization |
| [file-io.md](references/file-io.md) | Reading or writing files and streams, atomic writes, or safe path handling |
| [editorconfig.md](references/editorconfig.md) | Configuring `.editorconfig` rules, severities, or `dotnet format` checks |
| [coding-smells.md](references/coding-smells.md) | Spotting long methods, god classes, primitive obsession, or feature envy in review |
| [coding-standards.md](references/coding-standards.md) | Applying team naming, layout, async, nullable, and documentation conventions |

## Version-Aware Workflow

For version-sensitive work, follow the shared [version-aware workflow](../../version-awareness.md). It covers project version detection, API verification, reference metadata, and the version notes for this skill.

## Scope

In scope: C# language practices for modern .NET (10+) and C# 14+.
Out of scope: HTTP, validation, EF Core, logging, and telemetry (see dotnet-api), test harnesses (see dotnet-testing), architecture and entity design (see dotnet-software-architecture), and deployment (see dotnet-devops).
