| Field | Value |
| --- | --- |
| name | collections |
| description | Choosing and using collections in C# 14+ and .NET 10+: List, Dictionary, HashSet, SortedSet, Queue, Stack, PriorityQueue, OrderedDictionary, ImmutableArray, FrozenDictionary, ConcurrentDictionary, collection expressions and spread, read-only return types, capacity, equality comparers, and thread safety. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | System.Collections.Immutable, System.Collections.Frozen, System.Collections.Concurrent (shared framework), xunit |
| source | Microsoft Learn - collections overview, collection expressions, frozen collections, thread-safe collections; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Collections

## Overview

Each collection trades lookup cost, insertion cost, ordering, memory, mutability, and thread safety against the others. Most collection mistakes fall into four groups: wrong structure (a `List<T>.Contains` in a loop), leaky mutability (returning an internal list), bad keys (mutable or inconsistent equality), and unsafe sharing (a plain `Dictionary` written from several threads).

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Ordered, growable sequence with index access | `List<T>` | Default choice |
| Fixed size known at creation | `T[]` or `ImmutableArray<T>` | No resize |
| Look up by key | `Dictionary<TKey, TValue>` | O(1) average |
| Membership test, uniqueness | `HashSet<T>` | O(1) `Contains`, set algebra |
| Sorted iteration, range queries | `SortedSet<T>`, `SortedDictionary<,>` | O(log n), ordered |
| Insertion order plus key lookup | `OrderedDictionary<TKey, TValue>` (.NET 9+) | Ordered, indexable |
| FIFO work items | `Queue<T>` | O(1) enqueue and dequeue |
| LIFO, undo, DFS | `Stack<T>` | O(1) push and pop |
| Always take the smallest priority next | `PriorityQueue<TElement, TPriority>` | Binary heap, not stable |
| Built once at startup, read forever | `FrozenDictionary`, `FrozenSet` | Slow to build, fastest to read |
| Small immutable snapshot shared across threads | `ImmutableArray<T>` | Cheap reads |
| Frequent versioned immutable updates | `ImmutableDictionary`, `ImmutableList` | Structural sharing, slower |
| Many threads read and write one map | `ConcurrentDictionary<TKey, TValue>` | Atomic `GetOrAdd`, `AddOrUpdate` |
| Public API returns a sequence callers must not mutate | `IReadOnlyList<T>`, `IReadOnlyCollection<T>`, `IReadOnlyDictionary<,>` | Enforces read-only intent |
| Method reads a sequence once | `IEnumerable<T>` or `ReadOnlySpan<T>` | Widest input type |

## Quick Reference

| Concern | Syntax or type | Notes |
| --- | --- | --- |
| Collection expression | `[1, 2, ..others]` | Target typed; `[]` is empty |
| Capacity | `new List<T>(n)`, `EnsureCapacity` | Avoids repeated growth |
| Span over list | `CollectionsMarshal.AsSpan(list)` | Invalid after structural change |
| Freeze | `dict.ToFrozenDictionary()` | Build cost paid once |
| Alternate lookup | `GetAlternateLookup<ReadOnlySpan<char>>()` | Ordinal string keys without allocation |
| Case-insensitive keys | `StringComparer.OrdinalIgnoreCase` | Culture-independent |

## Collection Expressions and Spread

A collection expression is target typed: the same syntax builds an array, `List<T>`, span, or immutable collection, depending on the declared type.

```csharp
int[] array = [1, 2, 3];
List<int> list = [1, 2, 3];
ReadOnlySpan<int> span = [1, 2, 3];
ImmutableArray<int> immutable = [1, 2, 3];
IReadOnlyList<int> readOnly = [1, 2, 3];
HashSet<string> set = ["a", "b"];
List<int> empty = [];

int[] more = [0, .. array, 99];
List<string> all = [.. first, .. second, "tail"];
```

Rules:

- For `IEnumerable<T>`, `IReadOnlyList<T>`, and `IReadOnlyCollection<T>` the compiler picks a read-only implementation. Do not cast the result to a mutable type.
- `var x = [1, 2];` does not compile because there is no natural type. Give the target a type.
- Dictionaries have no collection-expression form; use `new Dictionary<K, V> { [k] = v }`.
- Custom types opt in with `[CollectionBuilder(typeof(Builder), nameof(Builder.Create))]`.

## Return Read-Only Types, Accept Wide Types

```csharp
public sealed class Order
{
    private readonly List<OrderLine> _lines = [];

    // Read-only view: callers cannot Add or Clear the private list.
    public IReadOnlyList<OrderLine> Lines => _lines;

    public void AddLine(OrderLine line) => _lines.Add(line);
}

public sealed record OrderLine(string Sku, int Quantity);
```

| Return type | Meaning | Use when |
| --- | --- | --- |
| `IEnumerable<T>` | Possibly deferred, one pass | Streaming; document it is lazy |
| `IReadOnlyCollection<T>` | Materialized, has `Count` | Callers need the size |
| `IReadOnlyList<T>` | Materialized, indexed | Callers need index access |
| `T[]` / `List<T>` | Caller owns a fresh mutable copy | Explicit ownership handoff |
| `ImmutableArray<T>` | Immutable snapshot | Cross-thread sharing |

A read-only interface over a `List<T>` is a view, not a snapshot. Return a copy (`[.. _lines]`) when callers need a stable result.

## Capacity and Growth

`List<T>` and `Dictionary<,>` copy their storage when full. Size them when you know the count.

```csharp
var ids = new List<long>(capacity: orders.Count);
foreach (var o in orders) ids.Add(o.Id);

var index = new Dictionary<long, Order>(orders.Count);
foreach (var o in orders) index[o.Id] = o;
```

`Count` is the number of elements; `Capacity` is the storage size. Do not call `TrimExcess` in a loop; it reallocates.

## Equality Comparers and Keys

A hashed collection depends on `GetHashCode` and `Equals` agreeing and staying constant while the item is in the collection.

```csharp
var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
byName["ACME"] = "Acme Corp";
bool found = byName.ContainsKey("acme");      // true
```

Rules:

- Use `StringComparer.Ordinal` or `OrdinalIgnoreCase` for identifiers; culture comparers are slower and vary by machine.
- Records give value equality by default, which makes them good keys. Keep equality members immutable.
- Never mutate a property used in `GetHashCode` while the object is in a set or dictionary.
- Override `Equals` and `GetHashCode` together; use `HashCode.Combine`.

Alternate lookup avoids allocating a string key when you parse from a span:

```csharp
var map = new Dictionary<string, int>(StringComparer.Ordinal) { ["alpha"] = 1, ["beta"] = 2 };
var lookup = map.GetAlternateLookup<ReadOnlySpan<char>>();

ReadOnlySpan<char> line = "alpha=1";
bool ok = lookup.TryGetValue(line[..line.IndexOf('=')], out var value);   // no key string allocated
```

## Frozen Collections

`FrozenDictionary<,>` and `FrozenSet<T>` analyze keys once and choose an optimized layout. Creation is slower; reads are faster. Build once and keep the instance.

```csharp
using System.Collections.Frozen;

public static class CountryLookup
{
    private static readonly FrozenDictionary<string, string> NameByCode =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DE"] = "Germany", ["FR"] = "France", ["ES"] = "Spain"
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static string? Name(string code) => NameByCode.GetValueOrDefault(code);
}
```

Use them for data computed at startup or on a rare reload (swap the whole reference). Never rebuild per request.

## Immutable Collections

```csharp
using System.Collections.Immutable;

ImmutableArray<string> tags = ["a", "b"];
ImmutableArray<string> more = tags.Add("c");          // new array; original unchanged

var builder = ImmutableArray.CreateBuilder<string>(initialCapacity: 100);
foreach (var item in source) builder.Add(item);
ImmutableArray<string> result = builder.ToImmutable();
```

- `ImmutableArray<T>` is a struct. `default` is uninitialized; check `IsDefaultOrEmpty` for values that may be default.
- `ImmutableList<T>` is a tree; indexing is much slower than `ImmutableArray<T>`.
- Adding in a loop with `Add` is O(n²); use a builder.

## Concurrent Collections

```csharp
using System.Collections.Concurrent;

public sealed class ProductCache
{
    private readonly ConcurrentDictionary<long, Lazy<Task<string?>>> _items = new();

    public Task<string?> GetAsync(long id, Func<long, Task<string?>> load)
        => _items.GetOrAdd(id, static (key, loader) => new Lazy<Task<string?>>(() => loader(key)), load).Value;

    public void Invalidate(long id) => _items.TryRemove(id, out _);
}
```

Rules:

- `GetOrAdd` can run the factory more than once under contention. Wrap expensive work in `Lazy<T>`.
- Use the overload that takes an argument with a `static` lambda to avoid closure allocations.
- `Count`, `Keys`, and `Values` are expensive snapshots; avoid them on hot paths.
- For async hand-off between producers and consumers use `Channel<T>` (see [async-programming](async-programming.md)).

A plain `Dictionary` or `List` written by several threads can corrupt internal state. Use a concurrent or immutable type, or guard access with a lock.

## Priority Queue and Ordered Structures

```csharp
var queue = new PriorityQueue<string, int>();
queue.Enqueue("email", priority: 5);
queue.Enqueue("payment", priority: 1);

while (queue.TryDequeue(out var item, out var priority))   // lowest number first
    Console.WriteLine($"{priority}: {item}");
```

- `PriorityQueue` is not stable. Add a sequence number to the priority when order among equals matters.
- `SortedSet<T>.GetViewBetween` supports range queries.
- `OrderedDictionary<TKey, TValue>` (.NET 9+) keeps insertion order with O(1) key lookup and O(n) middle removal.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: List.Contains inside a loop is O(n*m)
foreach (var id in requestedIds)
    if (allowedIds.Contains(id)) Process(id);

// ✅ CORRECT: hash lookup
var allowed = allowedIds.ToHashSet();
foreach (var id in requestedIds)
    if (allowed.Contains(id)) Process(id);

// ❌ WRONG: exposes the private mutable list
public List<OrderLine> Lines => _lines;

// ✅ CORRECT: read-only view
public IReadOnlyList<OrderLine> Lines => _lines;

// ❌ WRONG: plain Dictionary written from many threads
Parallel.ForEach(ids, id => Cache[id] = Load(id));

// ✅ CORRECT: concurrent dictionary
Parallel.ForEach(ids, id => ConcurrentCache.GetOrAdd(id, Load));

// ❌ WRONG: modifying a list while enumerating it throws
foreach (var item in items)
    if (item.Expired) items.Remove(item);

// ✅ CORRECT: single pass
items.RemoveAll(static item => item.Expired);

// ❌ WRONG: culture-sensitive string ordering varies by machine
var first = products.OrderBy(p => p.Code).First();

// ✅ CORRECT: explicit comparer
var first = products.OrderBy(p => p.Code, StringComparer.Ordinal).First();

// ❌ WRONG: building an immutable array with Add in a loop copies each time
var result = ImmutableArray<int>.Empty;
foreach (var x in source) result = result.Add(x);

// ✅ CORRECT: builder
var builder = ImmutableArray.CreateBuilder<int>();
foreach (var x in source) builder.Add(x);
var result = builder.ToImmutable();

// ❌ WRONG: frozen collection rebuilt per request
app.MapGet("/country/{code}", (string code) => countries.ToFrozenDictionary()[code]);

// ✅ CORRECT: build once, read many
static readonly FrozenDictionary<string, Country> Countries = LoadCountries().ToFrozenDictionary(c => c.Code);
```

## Agent Gotchas

1. Agents return `List<T>` from public APIs; return `IReadOnlyList<T>` and keep the list private.
2. Agents call `.ToList()` before every `foreach` "to be safe", allocating for no reason.
3. Agents use `ConcurrentDictionary` everywhere; a request-scoped dictionary is simpler and faster.
4. Agents call `ConcurrentDictionary.Count` or `.Keys` on hot paths.
5. Agents use `ImmutableList<T>` where `ImmutableArray<T>` is faster.
6. Agents forget `StringComparer` when keying by strings, then get accidental case-sensitive matches or culture-dependent sorting.
7. Agents cast `IReadOnlyList<T>` back to `List<T>` to mutate it.
8. Agents assume `PriorityQueue` is stable and `Dictionary` enumerates in insertion order; neither is guaranteed.
9. Agents write `ContainsKey` followed by an indexer read, doing two lookups; use `TryGetValue`.

## Prerequisites

- .NET 10+ SDK with C# 14++
- `System.Collections.Immutable` and `System.Collections.Frozen` ship in the shared framework for modern targets; older targets need the NuGet package

## Knowledge Sources

Paraphrased from Microsoft Learn: "Collections and data structures", "Collection expressions", "Thread-safe collections", and "What's new in .NET 9 and .NET 10 libraries". Benchmark numbers between frozen and regular dictionaries are not verified here; measure your own data.

## Related Skills

- [generics](generics.md) - Constraints and generic math
- [linq-syntax](linq-syntax.md) - Querying and projecting sequences
- [records](records.md) - Records as value-equal keys
- [nullable-reference-types](nullable-reference-types.md) - Nullable keys and values
- [caching](../../dotnet-api/references/caching.md) - Distributed and in-memory caches beyond local dictionaries

## References

- [Microsoft Learn: Collections and data structures](https://learn.microsoft.com/dotnet/standard/collections/)
- [Microsoft Learn: Collection expressions](https://learn.microsoft.com/dotnet/csharp/language-reference/operators/collection-expressions)
- [Microsoft Learn: Thread-safe collections](https://learn.microsoft.com/dotnet/standard/collections/thread-safe/)
