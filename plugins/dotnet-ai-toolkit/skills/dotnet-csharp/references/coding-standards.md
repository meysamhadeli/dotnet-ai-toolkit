| Field | Value |
| --- | --- |
| name | coding-standards |
| description | Team coding standards for C# 14+ and .NET 10+: naming conventions, file and type layout, async method suffix, nullable and warning policy, public API documentation, error and logging conventions, and how standards are enforced through .editorconfig, analyzers, and CI. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | .NET SDK, Roslyn analyzers, dotnet format |
| source | Microsoft Learn - .NET naming guidelines, C# coding conventions; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Coding Standards

## Overview

Coding standards are the team's shared decisions about how code looks and behaves. Keep them few, write them down, and enforce the mechanical ones with tools. A standard that no tool or reviewer checks drifts. Prefer Microsoft's conventions as the default, then record every deviation.

## Decision Guide

| Question | Standard |
| --- | --- |
| Name of a type or member | PascalCase per .NET naming guidelines |
| Name of a private field | `_camelCase` (team choice, enforced in `.editorconfig`) |
| Name of an async method | Suffix `Async` when it returns a `Task` |
| Null handling | Nullable enabled; no `!` without a comment |
| Warnings | Zero warnings on main branch |
| One type per file | Yes, except nested types and small private helpers |
| Public API docs | XML doc comments on public members |
| Cancellation token | Last parameter, defaults to `default`, forwarded to every async call |
| Where a rule lives | Tool first (analyzer or `.editorconfig`), review second |

## Quick Reference

| Element | Convention | Example |
| --- | --- | --- |
| Namespace | PascalCase, matches folder | `Booking.Flights.Domain` |
| Type | PascalCase noun | `FlightSchedule` |
| Interface | `I` prefix | `IFlightRepository` |
| Method | PascalCase verb | `ReserveSeat` |
| Async method | `Async` suffix | `ReserveSeatAsync` |
| Parameter and local | camelCase | `seatCount` |
| Private field | `_camelCase` | `_clock` |
| Constant | PascalCase | `MaxSeats` |
| Generic type parameter | `T` or descriptive `TKey` | `TValue` |
| Enum | PascalCase singular, flags plural | `SeatClass`, `Permissions` |

## Naming

Follow the .NET naming guidelines, with these team specifics:

- Use full words. Avoid abbreviations except widely known ones (`Id`, `Http`, `Url`).
- Name booleans as questions or states: `IsActive`, `HasSeats`, `CanCancel`.
- Name collections in the plural: `orders`, `flights`.
- Avoid Hungarian notation and type names in identifiers (`strName`, `listOrders`).
- Name a method after what it does, not how: `FindByNumber`, not `LinearSearchOrders`.

## File and Type Layout

- One top-level type per file, named after the type.
- File-scoped namespaces (`namespace X;`).
- Order members: constants, fields, constructors, properties, public methods, private methods, nested types. Keep the same order in every file.
- Use `using` directives at the top of the file, outside the namespace, sorted with `System` first.
- Use primary constructors for simple dependency injection (see [modern-csharp-features](modern-csharp-features.md)).

```csharp
using System.Collections.Immutable;
using Microsoft.Extensions.Logging;

namespace Booking.Flights.Application;

public sealed class SeatReservationService(
    IFlightRepository flights,
    ILogger<SeatReservationService> logger)
{
    private const int MaxSeatsPerBooking = 9;

    public async Task<ReservationResult> ReserveAsync(
        FlightId flightId,
        int seatCount,
        CancellationToken cancellationToken)
    {
        if (seatCount is < 1 or > MaxSeatsPerBooking)
        {
            return ReservationResult.Rejected("seat-count-out-of-range");
        }

        var flight = await flights.FindAsync(flightId, cancellationToken)
            ?? throw new FlightNotFoundException(flightId);

        logger.LogInformation("Reserving {SeatCount} seats on {FlightId}", seatCount, flightId);
        return flight.Reserve(seatCount);
    }
}
```

## Code Style

- Always use braces for control flow, even for a single-line body.
- Write explicit access modifiers on every member. Do not rely on the default.
- Seal classes that are not designed for inheritance.
- Compare with `is null` and `is not null`, not `== null` or `!= null`.
- Use an expression body for a member that is a single expression.
- Use `var` when the type is obvious from the right-hand side; write the type otherwise.
- Use string interpolation for ordinary strings. Log messages use templates (see Errors and Logging).

## Nullable and Warnings

- Set `<Nullable>enable</Nullable>` and `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` in `Directory.Build.props` for all projects.
- Treat the null-forgiving operator `!` as a claim to review. Add a comment that explains why the value cannot be null.
- Use `ArgumentNullException.ThrowIfNull` at public boundaries.
- Suppress a warning only with a narrow `#pragma warning disable <code>` plus `restore`, or `[SuppressMessage]` with a `Justification`. Never invoke an event with `null` or assign dummy variables to silence CS0067 or CS0219; use a discard (`_ = expr;`) or remove the dead code.

## Async Conventions

- Public async methods end in `Async` and return `Task`, `Task<T>`, or `ValueTask`.
- Accept a `CancellationToken` as the last parameter, default it to `default`, and forward it.
- Do not use `async void` except for event handlers.
- Do not block with `.Result` or `.Wait()`.

See [async-programming](async-programming.md) for the reasoning.

## Public API Documentation

Document every public type and member with an XML summary. Describe the contract: preconditions, exceptions, and nullability. Do not restate the name. Skip XML docs on private members, self-evident members, and test methods.

```csharp
/// <summary>
/// Reserves seats on a flight if capacity allows.
/// </summary>
/// <param name="flightId">Flight to reserve on.</param>
/// <param name="seatCount">Number of seats, from 1 to 9.</param>
/// <param name="cancellationToken">Cancels the lookup.</param>
/// <returns>The reservation outcome; never null.</returns>
/// <exception cref="FlightNotFoundException">The flight does not exist.</exception>
public Task<ReservationResult> ReserveAsync(FlightId flightId, int seatCount, CancellationToken cancellationToken)
```

## Errors and Logging

- Use exceptions for unexpected failures. Use result types for expected business outcomes (see [exceptions](exceptions.md)).
- Never swallow exceptions silently. Log with context or rethrow.
- Use structured logging with message templates; never interpolate into the message string (see [logging](../../dotnet-api/references/logging.md)).

## Enforcement

| Rule type | Enforced by |
| --- | --- |
| Formatting and spacing | `dotnet format --verify-no-changes` in CI |
| Naming and style | `.editorconfig` severities (see [editorconfig](editorconfig.md)) |
| Correctness and API misuse | Built-in analyzers (see [roslyn-analyzers](roslyn-analyzers.md)) |
| Team-specific bans | Custom analyzer or `BannedApiAnalyzers` |
| Design and judgment | Code review |

Set these in `Directory.Build.props` so analyzers run on every build:

```xml
<PropertyGroup>
  <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
  <AnalysisLevel>latest-all</AnalysisLevel>
</PropertyGroup>
```

Keep the list of standards in the repository (for example `CONTRIBUTING.md`) and link to the `.editorconfig` as the source of truth.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: Hungarian notation and abbreviations
string strNm; List<Ord> lstOrd;

// ✅ CORRECT
string name; List<Order> orders;

// ❌ WRONG: async method without suffix
public Task<Order> GetOrder(long id) => ...

// ✅ CORRECT
public Task<Order> GetOrderAsync(long id, CancellationToken ct) => ...

// ❌ WRONG: null-forgiving with no reason
var customer = repo.Find(id)!;

// ✅ CORRECT: state the guarantee and check it
var customer = repo.Find(id) ?? throw new CustomerNotFoundException(id);

// ❌ WRONG: string interpolation in log messages
logger.LogInformation($"Order {id} shipped");

// ✅ CORRECT: message template
logger.LogInformation("Order {OrderId} shipped", id);

// ❌ WRONG: null check with ==
if (order == null) return;

// ✅ CORRECT
if (order is null) return;

// ❌ WRONG: warnings suppressed to merge
#pragma warning disable CS8602

// ✅ CORRECT: fix the warning or justify a narrow suppression
```

## Agent Gotchas

1. Agents rename existing public APIs for style and break callers; new code only unless a rename is planned.
2. Agents add `Async` to event handlers and controller actions where the framework expects the old name.
3. Agents use `!` to silence nullable warnings.
4. Agents write comments that restate the code.
5. Agents reorder members in an existing file and produce a large diff.
6. Agents invent conventions that the repository does not follow; check neighboring files first.
7. Agents silence a build warning instead of fixing its cause.

## Prerequisites

- A written list of team decisions, stored in the repository
- `.editorconfig` and analyzers configured to match the decisions

## Knowledge Sources

Paraphrased from Microsoft Learn: ".NET naming guidelines", "C# coding conventions", and "XML documentation comments". Team-specific rules in this document are examples to adapt, not requirements from Microsoft.

## Related Skills

- [editorconfig](editorconfig.md) - Enforced style settings
- [roslyn-analyzers](roslyn-analyzers.md) - Analyzer enforcement
- [coding-smells](coding-smells.md) - Problems that standards should prevent
- [nullable-reference-types](nullable-reference-types.md) - Nullable policy
- [async-programming](async-programming.md) - Async rules in depth

## References

- [Microsoft Learn: .NET naming guidelines](https://learn.microsoft.com/dotnet/standard/design-guidelines/naming-guidelines)
- [Microsoft Learn: C# coding conventions](https://learn.microsoft.com/dotnet/csharp/fundamentals/coding-style/coding-conventions)
- [Microsoft Learn: XML documentation comments](https://learn.microsoft.com/dotnet/csharp/language-reference/xmldoc/)
- [Microsoft Learn: Code analysis settings (AnalysisLevel, EnforceCodeStyleInBuild)](https://learn.microsoft.com/dotnet/fundamentals/code-analysis/overview)
