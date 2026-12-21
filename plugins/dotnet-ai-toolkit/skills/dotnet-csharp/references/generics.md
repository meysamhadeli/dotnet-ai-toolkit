| Field | Value |
| --- | --- |
| name | generics |
| description | Generic type parameters in C# 14+ and .NET 10+: constraints (notnull, class, struct, unmanaged, new, allows ref struct), static abstract interface members and generic math (INumber of T), and variance (out and in) on interfaces and delegates. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | System.Numerics (shared framework), xunit |
| source | Microsoft Learn - constraints on type parameters, covariance and contravariance, generic math, what's new in C# 13; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Generics

## Overview

Generics let one type or method work over many types while the compiler keeps type safety. For value types the runtime generates specialized code, so `List<int>` stores ints without boxing. Constraints tell the compiler what a type argument must support, which turns runtime failures into compile errors and lets you call members on `T`.

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Type argument must not be null (dictionary key, cache key) | `where T : notnull` | Removes nullable warnings inside the type |
| Need a reference type with non-null annotations | `where T : class` | Excludes value types |
| Need a value type, excluding `Nullable<T>` | `where T : struct` | Non-nullable value type |
| Need blittable memory (stackalloc, pointers) | `where T : unmanaged` | Guarantees no references |
| Need to create `T` | Factory delegate `Func<T>` | Clearer than `new()` activation |
| Numeric algorithm for many number types | `where T : INumber<T>` | One implementation, no overloads |
| Type argument may be a `Span<T>` or other ref struct | `where T : allows ref struct` | C# 13 relaxed rule |
| Interface only returns `T` | `out T` | Covariance |
| Interface only accepts `T` | `in T` | Contravariance |

## Quick Reference

| Concern | Syntax | Notes |
| --- | --- | --- |
| Non-null | `where T : notnull` | Use for keys |
| Reference | `where T : class` | With nullable context, `class?` allows null |
| Value | `where T : struct` | Excludes `Nullable<T>` |
| Blittable | `where T : unmanaged` | Needed for pointers and `stackalloc` |
| Parameterless ctor | `where T : new()` | Prefer factory delegate |
| Ref struct argument | `where T : allows ref struct` | Ref-safety applies to `T` |
| Generic math | `where T : INumber<T>` | Gives `T.Zero`, `T.One`, operators |
| Static abstract | `static abstract T Parse(string s);` | Called as `T.Parse` |
| Covariant | `interface IProducer<out T>` | Output positions only |
| Contravariant | `interface IConsumer<in T>` | Input positions only |

## Constraints

Add the narrowest constraint that makes the body compile and the intent clear.

```csharp
using System.Diagnostics.CodeAnalysis;

public interface IEntity<TId> where TId : notnull, IEquatable<TId>
{
    TId Id { get; }
}

public sealed class IdentityMap<T, TId>
    where T : class, IEntity<TId>
    where TId : notnull, IEquatable<TId>
{
    private readonly Dictionary<TId, T> _items = [];

    public bool TryGet(TId id, [NotNullWhen(true)] out T? item) => _items.TryGetValue(id, out item);

    public void Add(T item) => _items[item.Id] = item;

    public IReadOnlyCollection<T> Items => _items.Values;
}
```

Guidance:

- `notnull` is the right constraint for dictionary keys. Without it, a nullable key type produces warnings inside the class.
- `class` with nullable annotations means non-nullable reference types; use `class?` to allow null.
- Prefer a `Func<T>` parameter over `new()`, because the parameterless constructor constraint hides what construction does.
- Two overloads that differ only by constraint do not compile.

## Static Abstract Members and Generic Math

Interfaces can declare static members. A constrained type parameter calls them as `T.Member`.

```csharp
using System.Numerics;

public static class Statistics
{
    public static T Sum<T>(ReadOnlySpan<T> values) where T : INumber<T>
    {
        var total = T.Zero;
        foreach (var value in values)
            total += value;
        return total;
    }

    public static T Average<T>(ReadOnlySpan<T> values) where T : INumber<T>
        => values.IsEmpty ? T.Zero : Sum(values) / T.CreateChecked(values.Length);
}

var sum = Statistics.Sum<int>([1, 2, 3]);              // 6
var avg = Statistics.Average<decimal>([1.5m, 2.5m]);   // 2.0
```

A custom static abstract contract, used to build instances without reflection:

```csharp
public interface IParsableId<TSelf> where TSelf : IParsableId<TSelf>
{
    static abstract TSelf Parse(string text);
}

public readonly record struct OrderId(long Value) : IParsableId<OrderId>
{
    public static OrderId Parse(string text) => new(long.Parse(text));
}

public static class IdParser
{
    public static IReadOnlyList<TId> ParseAll<TId>(IEnumerable<string> texts) where TId : IParsableId<TId>
        => [.. texts.Select(static t => TId.Parse(t))];
}
```

Notes:

- The self-referencing constraint `TSelf : IParsableId<TSelf>` is required for `static abstract` members to be usable.
- You cannot call a static abstract member through the interface alone (`IParsableId<OrderId>.Parse`); call it through a type parameter or the concrete type.
- Prefer BCL interfaces (`IParsable<T>`, `ISpanParsable<T>`, `INumber<T>`, `IAdditionOperators<,,>`) over inventing your own.

## `allows ref struct`

C# 13 lets a generic type or method accept `Span<T>`, `ReadOnlySpan<T>`, and other ref struct types. The compiler then applies ref-safety rules to every use of the parameter.

```csharp
public delegate TResult SpanFunc<T, out TResult>(T arg) where T : allows ref struct;

public static class Spans
{
    public static TResult With<T, TResult>(T value, SpanFunc<T, TResult> func) where T : allows ref struct
        => func(value);
}

int length = Spans.With<ReadOnlySpan<char>, int>("hello", static s => s.Length);   // 5
```

Rules:

- A type parameter that allows ref structs cannot be converted to an interface or boxed.
- Parameters of such types should be `scoped` when they must not escape.
- Most application code never writes this. It matters to library authors who accept spans in generic helpers.

## Variance

Variance applies to interfaces and delegates, never to classes or structs.

```csharp
IEnumerable<string> names = ["a", "b"];
IEnumerable<object> objects = names;           // covariance: IEnumerable<out T>

Action<object> logAny = o => Console.WriteLine(o);
Action<string> logString = logAny;             // contravariance: Action<in T>
```

| Position | Variance | Examples |
| --- | --- | --- |
| `T` only returned | `out T` | `IEnumerable<out T>`, `IReadOnlyList<out T>`, `Func<out TResult>` |
| `T` only accepted | `in T` | `IComparer<in T>`, `IEqualityComparer<in T>`, `Action<in T>` |
| `T` both | invariant | `IList<T>`, `List<T>` |

Pitfalls:

- `List<string>` is not a `List<object>`. Expose `IReadOnlyList<object>` or `IEnumerable<object>` instead.
- Array covariance is unsound: `object[] a = new string[1]; a[0] = 1;` compiles and throws `ArrayTypeMismatchException`. Avoid it.
- Variance does not apply to value types: `IEnumerable<int>` cannot become `IEnumerable<object>`.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: nullable key type triggers warnings and allows null keys
public sealed class Cache<TKey, TValue> where TKey : class { }

// ✅ CORRECT: notnull expresses that keys cannot be null
public sealed class Cache<TKey, TValue> where TKey : notnull { }

// ❌ WRONG: new() hides how the instance is built
public T Create<T>() where T : new() => new T();

// ✅ CORRECT: the caller supplies the construction
public T Create<T>(Func<T> factory) => factory();

// ❌ WRONG: covariance on a mutable interface is unsound
public interface IStore<out T> { T Get(); void Put(T item); }   // does not compile (CS1961)

// ✅ CORRECT: split read and write interfaces
public interface IReader<out T> { T Get(); }
public interface IWriter<in T> { void Put(T item); }

// ❌ WRONG: hand-written numeric overloads for each type
public static int Sum(int[] v) => v.Sum();
public static decimal Sum(decimal[] v) => v.Sum();

// ✅ CORRECT: one generic-math method
public static T Sum<T>(ReadOnlySpan<T> v) where T : INumber<T> { var t = T.Zero; foreach (var x in v) t += x; return t; }
```

## Agent Gotchas

1. Agents write `where T : class` for dictionary keys and still get nullable warnings; the right constraint is `notnull`.
2. Agents write `where T : new()` where a factory delegate would be clearer and cheaper to test.
3. Agents invent `IAddable<T>` style interfaces instead of `INumber<T>` and the BCL generic-math interfaces.
4. Agents expect variance on classes or on value types; it applies only to interfaces and delegates with `in` or `out` parameters.
5. Agents add `out` to an interface that also takes `T` as input, which does not compile.
6. Agents assume `Array` covariance is safe and write to `object[]` aliased to a `string[]`.

## Prerequisites

- .NET 10+ SDK with C# 14++
- `allows ref struct` requires C# 13 or later

## Knowledge Sources

Paraphrased from Microsoft Learn: "Constraints on type parameters", "Covariance and contravariance", "Generic math", and "What's new in C# 13". Confirm exact compiler messages against the SDK you install.

## Related Skills

- [collections](collections.md) - Collection types and generic collection APIs
- [nullable-reference-types](nullable-reference-types.md) - `notnull`, `class?`, and nullable annotations
- [modern-csharp-features](modern-csharp-features.md) - C# 13 and 14 language additions
- [dependency-injection](dependency-injection.md) - Open generic registrations

## References

- [Microsoft Learn: Constraints on type parameters](https://learn.microsoft.com/dotnet/csharp/programming-guide/generics/constraints-on-type-parameters)
- [Microsoft Learn: Covariance and contravariance](https://learn.microsoft.com/dotnet/standard/generics/covariance-and-contravariance)
- [Microsoft Learn: Generic math](https://learn.microsoft.com/dotnet/standard/generics/math)
