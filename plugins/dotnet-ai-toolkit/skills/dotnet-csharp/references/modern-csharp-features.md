| Field | Value |
| --- | --- |
| name | modern-csharp-features |
| description | Modern C# language features through C# 13 and C# 14+ on .NET 10+: params collections, lock object, collection expressions, primary constructors, field keyword, null-conditional assignment, extension members, partial properties, implicit span conversions, and first-class span usage, with guidance on when each helps. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | xunit |
| source | Microsoft Learn - What's new in C# 13, What's new in C# 14; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Modern C# Features

## Overview

C# 13 and C# 14 add small features that remove boilerplate and make intent explicit. Adopt them where they make code clearer. Do not rewrite stable code only to use the newest syntax.

## Decision Guide

| Need | Feature | Version |
| --- | --- | --- |
| Variadic helper that accepts any collection | `params` collections | C# 13 |
| Mutual exclusion on a field | `System.Threading.Lock` | C# 13 with .NET 9+ |
| Build any collection in one expression | Collection expressions | C# 12 |
| Constructor parameters captured in a class | Primary constructors | C# 12 |
| Add behavior to a type you do not own | Extension members | C# 14 |
| Auto-property with custom logic in setter | `field` keyword | C# 14 |
| Assign to a property only when the receiver is not null | `?.` assignment | C# 14 |
| Implicit conversion to span types | Implicit span conversions | C# 14 |
| Declare a property split across files (source generators) | Partial properties | C# 14 |

## Quick Reference

| Feature | Example |
| --- | --- |
| `params` collection | `void Log(params ReadOnlySpan<string> parts)` |
| `Lock` object | `private readonly Lock _gate = new();` |
| Primary constructor | `public sealed class Svc(IRepo repo)` |
| `field` keyword | `public string Name { get => field; set => field = value.Trim(); }` |
| `?.` assignment | `customer?.Address = newAddress;` |
| Extension member | `extension(IEnumerable<int> source) { public int Sum2() => ...; }` |

## `params` Collections (C# 13)

`params` is no longer limited to arrays. It accepts `ReadOnlySpan<T>`, `Span<T>`, `IEnumerable<T>`, and collection types.

```csharp
public static class Paths
{
    public static string Join(params ReadOnlySpan<string> parts) => string.Join('/', parts.ToArray());
}

var path = Paths.Join("api", "v1", "orders");
```

Span-based `params` avoids an allocation at the call site. The method body still must handle empty input.

## `Lock` Object (C# 13 with .NET 9+)

`System.Threading.Lock` is a dedicated lock type. The compiler recognizes it in `lock` statements, and it is faster than locking on `object`.

```csharp
using System.Threading;

public sealed class Counter
{
    private readonly Lock _gate = new();
    private int _value;

    public int Increment()
    {
        lock (_gate)
        {
            return ++_value;
        }
    }
}
```

Lock on a private `Lock` field only. Never lock on `this`, a type, or a string.

## Primary Constructors (C# 12, Used Widely in C# 14 Code)

```csharp
public sealed class OrderService(IOrderStore store, ILogger<OrderService> logger)
{
    public async Task<OrderDto?> GetAsync(long id, CancellationToken ct)
    {
        logger.LogDebug("Loading order {Id}", id);
        return await store.FindAsync(id, ct);
    }
}
```

Parameters are captured only where used. Do not use primary constructor parameters as mutable state; assign a field when you need a value to persist and to be validated.

## `field` Keyword (C# 14)

`field` refers to the compiler-generated backing field inside a property accessor. Use it to add validation or normalization without declaring a field.

```csharp
public sealed class Customer
{
    public string Name
    {
        get => field;
        set => field = string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("Name is required", nameof(value))
            : value.Trim();
    } = "";
}
```

Do not combine `field` with an explicitly declared field of the same name; the compiler reports a conflict.

## Null-Conditional Assignment (C# 14)

```csharp
customer?.Address = await addresses.LoadAsync(customerId, ct);
order?.Notes ??= "pending";
```

The right side is evaluated only when the receiver is not null. Use it for side effects you would otherwise guard with an `if`. Works on reference-type targets; `++` and `--` are not allowed.

## Extension Members (C# 14)

C# 14 adds extension blocks, which can declare extension properties, static members, and operators, not only extension methods.

```csharp
public static class EnumerableExtensions
{
    extension<T>(IEnumerable<T> source)
    {
        public bool IsEmpty => !source.Any();
    }
}

if (orders.IsEmpty) return;
```

Keep extension members in `static` classes under the namespace that consumers import. Prefer them for fluent helpers over utility classes with long names.

## Implicit Span Conversions (C# 14)

Arrays, `Span<T>`, `ReadOnlySpan<T>`, and `string` (to `ReadOnlySpan<char>`) convert implicitly in more places: as extension receivers, in generic inference, and composed with other conversions. `List<T>` has no implicit span conversion; call `CollectionsMarshal.AsSpan` or `AsSpan()` on arrays and spans only where needed.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: locking on object when a Lock is available
private readonly object _gate = new();

// ✅ CORRECT: dedicated Lock type
private readonly Lock _gate = new();

// ❌ WRONG: params array allocates per call when a span would do
public static string Join(params string[] parts) => string.Join('/', parts);

// ✅ CORRECT: span parameter (or keep the array if callers already own one)
public static string Join(params ReadOnlySpan<string> parts) => string.Join('/', parts.ToArray());

// ❌ WRONG: rewriting working code only for new syntax
// ✅ CORRECT: change code when it becomes clearer, not for novelty

// ❌ WRONG: explicit backing field duplicates the state the field keyword already owns
private string _name = "";
public string Name { get => field; set => field = value; }

// ✅ CORRECT: use the field keyword alone
public string Name { get => field; set => field = value; } = "";
```

## Agent Gotchas

1. Agents write `lock (this)` or lock on `object` instead of `Lock`.
2. Agents assume `params` only accepts arrays; C# 13 accepts spans and collection types.
3. Agents add `AsSpan()` everywhere; C# 14 converts implicitly in many cases.
4. Agents treat primary-constructor parameters as mutable fields.
5. Agents keep an explicit `_name` backing field next to a `field`-keyword property, duplicating state.
6. Agents rewrite stable code to newer syntax with no clarity gain.

## Prerequisites

- .NET 10+ SDK with C# 14++ (`<LangVersion>` defaults to 14 for .NET 10+ projects)
- Extension members and `field` require C# 14

## Knowledge Sources

Paraphrased from Microsoft Learn: "What's new in C# 13", "What's new in C# 14", and "The lock statement". Implicit span conversion scope verified on Learn ("What's new in C# 14", "Built-in types", language spec 10.2.24). Extension block syntax (`extension<T>(...)`) follows the C# 14 docs; confirm the exact grammar with the SDK you install.

## Related Skills

- [generics](generics.md) - Generic constraints and generic math
- [pattern-matching](pattern-matching.md) - Pattern features
- [records](records.md) - Records and primary-constructor types
- [async-programming](async-programming.md) - Concurrency and locks

## References

- [Microsoft Learn: What's new in C# 13](https://learn.microsoft.com/dotnet/csharp/whats-new/csharp-13)
- [Microsoft Learn: What's new in C# 14](https://learn.microsoft.com/dotnet/csharp/whats-new/csharp-14)
