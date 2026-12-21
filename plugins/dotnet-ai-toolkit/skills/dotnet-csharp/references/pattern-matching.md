| Field | Value |
| --- | --- |
| name | pattern-matching |
| description | Pattern matching in C# 14+ and .NET 10+: type, constant, declaration, property, extended property, relational, logical, positional, tuple, and list patterns; switch expressions, when guards, exhaustiveness, sealed record hierarchies as discriminated-union style models, and deconstruction. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | System.Diagnostics (UnreachableException, shared framework), xunit |
| source | Microsoft Learn - pattern matching, patterns reference, switch expression, deconstruction; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Pattern Matching

## Overview

Pattern matching tests the shape of a value and extracts parts of it in one expression. It replaces casts, `GetType()` checks, and nested `if` blocks. Switch expressions are checked for exhaustiveness where the compiler can prove it.

## Decision Guide

| Situation | Use |
| --- | --- |
| One type or null test | `is` pattern |
| Branch on several shapes | `switch` expression |
| Condition the pattern cannot express (method call, two members compared) | `when` guard |
| Parse a sequence by length and elements | List pattern |
| Closed set of result cases | Sealed record hierarchy plus switch |
| Pull values out of a tuple or record | Positional pattern or deconstruction |

## Quick Reference

| Pattern | Example | Matches |
| --- | --- | --- |
| Type | `int` | Value of that type |
| Constant | `null`, `0`, `OrderStatus.Paid` | Equal value |
| Declaration | `string s` | Type and binds a variable |
| Property | `{ Status: OrderStatus.Paid }` | Member values |
| Extended property | `{ Customer.Address.Country: "US" }` | Nested member without braces |
| Relational | `> 0 and < 100` | Comparison |
| Logical | `not null`, `"US" or "CA"` | Combination |
| Positional | `(0, 0)` | `Deconstruct` values |
| List | `[1, .., 9]` | Sequence length and elements |

## Domain Used Below

```csharp
public sealed record Address(string City, string Country);
public sealed record Customer(long Id, string Name, Address Address);
public sealed record Invoice(long Id, Customer Customer, IReadOnlyList<decimal> Lines, InvoiceStatus Status)
{
    public decimal Total => Lines.Sum();
}
public enum InvoiceStatus { Pending, Paid, Cancelled }
```

## Type, Constant, and Declaration Patterns

```csharp
static string Describe(object? value) => value switch
{
    null => "nothing",
    int i when i < 0 => "negative int",
    int i => $"int {i}",
    string { Length: 0 } => "empty string",
    string s => $"string '{s}'",
    IEnumerable<int> numbers => $"{numbers.Count()} numbers",
    _ => value.GetType().Name
};
```

Arms are evaluated top to bottom and the first match wins. The compiler reports an arm that can never match (CS8510) as an error.

## Property, Extended Property, and Relational Patterns

```csharp
static string Classify(Invoice invoice) => invoice switch
{
    { Status: InvoiceStatus.Cancelled } => "cancelled",
    { Lines.Count: 0 } => "empty",
    { Total: >= 1_000m, Customer.Address.Country: "US" or "CA" } => "large North America",
    { Total: > 0 and < 100m } => "small",
    _ => "standard"
};
```

Use `not` to exclude values: `{ Customer.Address.Country: not ("US" or "CA") }`.

## Positional and Tuple Patterns

```csharp
public enum Region { Domestic, International }

static decimal ShippingFee(Region region, bool express) => (region, express) switch
{
    (Region.Domestic, false) => 5m,
    (Region.Domestic, true) => 15m,
    (Region.International, _) => 40m,
    _ => throw new ArgumentOutOfRangeException(nameof(region))
};

static bool IsOrigin(Point p) => p is (0, 0);   // Point is a positional record
```

Positional patterns need a `Deconstruct` method, which positional records and tuples provide.

## List Patterns

```csharp
static string Summarize(int[] values) => values switch
{
    [] => "empty",
    [var only] => $"one: {only}",
    [var first, .., var last] => $"{first} to {last}",
};
```

Use `..` for a slice of any length. The compiler verifies coverage for list patterns the same way as for other patterns.

## `when` Guards

```csharp
static string Review(Invoice invoice, decimal limit) => invoice switch
{
    { Status: InvoiceStatus.Paid } when invoice.Total > limit => "needs manual review",
    { Status: InvoiceStatus.Paid } => "auto approve",
    _ => "ignore"
};
```

Prefer a pattern over a guard when both work: guards disable some exhaustiveness reasoning for that arm. Keep guards free of side effects.

## Exhaustiveness

| Input | Compiler behavior |
| --- | --- |
| `bool`, tuple of enums or bools | Warns when a case is missing (CS8509) |
| `enum` | Warns for missing named values (CS8509); CS8524 covers unnamed values from casts |
| Class hierarchy | Cannot prove closure; add `_` |
| `string`, numbers | Always add `_` |

For enums, end with a throwing arm so new values fail loudly:

```csharp
static decimal Surcharge(InvoiceStatus status) => status switch
{
    InvoiceStatus.Pending => 0m,
    InvoiceStatus.Paid => 0m,
    InvoiceStatus.Cancelled => 0m,
    _ => throw new UnreachableException($"Unknown status {status}")
};
```

Enable the IDE0072 analyzer to be notified when an enum switch is missing cases.

## Discriminated-Union Style Hierarchies

C# has no native sum type on C# 14. A sealed record hierarchy with a private base constructor closes the set to the declaring type:

```csharp
public abstract record PaymentResult
{
    private PaymentResult() { }

    public sealed record Approved(string AuthorizationCode) : PaymentResult;
    public sealed record Declined(string Reason) : PaymentResult;
    public sealed record RequiresAction(Uri ChallengeUrl) : PaymentResult;
}

public static string Message(PaymentResult result) => result switch
{
    PaymentResult.Approved(var code) => $"Approved: {code}",
    PaymentResult.Declined { Reason: var reason } => $"Declined: {reason}",
    PaymentResult.RequiresAction(var url) => $"Continue at {url}",
    _ => throw new UnreachableException()
};
```

The `_` arm is required because the compiler cannot prove the hierarchy is closed. Language proposals for a native `union` declaration exist in preview discussions; they are not verified here for C# 14, so use this pattern until the feature ships.

## Deconstruction

```csharp
var (id, name, country) = new CustomerDto(1, "Ada", "UK");   // positional record
var (min, max) = (items.Min(), items.Max());                 // tuple
foreach (var (key, value) in dictionary) { }                 // KeyValuePair
var (_, _, c) = new CustomerDto(1, "Ada", "UK");             // discard unused values

public sealed class Range2(int start, int end)
{
    public void Deconstruct(out int s, out int e) => (s, e) = (start, end);
}
```

Extension `Deconstruct` methods work for types you do not own.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: general arm first makes the next arm unreachable (CS8510)
var text = n switch { int => "int", > 5 => "big", _ => "other" };

// ✅ CORRECT: most specific first
var text = n switch { > 5 => "big", int => "int", _ => "other" };

// ❌ WRONG: casts and nested ifs
if (shape is Circle) { var c = (Circle)shape; if (c.Radius > 10) Handle(c); }

// ✅ CORRECT: one pattern
if (shape is Circle { Radius: > 10 } c) Handle(c);

// ❌ WRONG: default arm returns a benign value and hides new enum members
return status switch { InvoiceStatus.Paid => 1m, _ => 0m };

// ✅ CORRECT: list every case, throw for unknown values
return status switch
{
    InvoiceStatus.Paid => 1m,
    InvoiceStatus.Pending => 0m,
    InvoiceStatus.Cancelled => 0m,
    _ => throw new UnreachableException()
};

// ❌ WRONG: null check chain
if (customer != null && customer.Address != null && customer.Address.Country == "US") { }

// ✅ CORRECT: nested property pattern
if (customer is { Address.Country: "US" }) { }

// ❌ WRONG: side effects inside a guard
var result = invoice switch { _ when Save(invoice) => "saved", _ => "skipped" };

// ✅ CORRECT: pure condition in the guard, effect in the arm
var result = invoice switch { { Total: > 0 } => Save(invoice) ? "saved" : "skipped", _ => "skipped" };
```

## Agent Gotchas

1. Agents write `default` or `_` arms that silently return a value for new enum members; throw instead.
2. Agents place broad type arms before specific ones, causing CS8510 errors.
3. Agents use `== null` where `is null` is correct for patterns.
4. Agents put expensive or side-effecting calls in `when` guards.
5. Agents claim C# has native discriminated unions; on C# 14 use sealed record hierarchies.
6. Agents use `as` and then check for null; use `is Type name`.
7. Agents write `if (x is Foo) { var f = (Foo)x; }`; use `is Foo f`.

## Prerequisites

- .NET 10+ SDK with C# 14++

## Knowledge Sources

Paraphrased from Microsoft Learn: "Pattern matching", "Patterns reference", "Switch expression", and "Deconstruct". Not verified here: the exact warning coverage of IDE0072 and any native union syntax in a preview compiler.

## Related Skills

- [records](records.md) - Records used as pattern targets and result hierarchies
- [exceptions](exceptions.md) - Result types instead of exceptions for expected failures
- [modern-csharp-features](modern-csharp-features.md) - C# 14 language additions

## References

- [Microsoft Learn: Pattern matching](https://learn.microsoft.com/dotnet/csharp/fundamentals/functional/pattern-matching)
- [Microsoft Learn: Patterns reference](https://learn.microsoft.com/dotnet/csharp/language-reference/operators/patterns)
