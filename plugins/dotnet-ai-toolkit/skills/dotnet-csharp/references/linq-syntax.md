| Field | Value |
| --- | --- |
| name | linq-syntax |
| description | LINQ in C# 14+ and .NET 10+: method versus query syntax, deferred and immediate execution, multiple enumeration, Any versus Count, GroupBy/ToLookup/CountBy/AggregateBy, Index/Chunk/Zip/SelectMany, Join/LeftJoin/RightJoin, custom comparers, ToDictionary pitfalls, IEnumerable versus IQueryable with EF Core translation, hot-path allocation costs, async LINQ, PLINQ caution, and testing queries. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | System.Linq (shared framework), System.Linq.AsyncEnumerable (async LINQ over IAsyncEnumerable), Microsoft.EntityFrameworkCore, Microsoft.EntityFrameworkCore.Sqlite (tests), xunit |
| source | Microsoft Learn - LINQ overview, what's new in .NET 9 and .NET 10 libraries, EF Core query translation, client versus server evaluation; Ian Griffiths on System.Linq.AsyncEnumerable; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# LINQ Syntax and Practices

## Overview

LINQ expresses data transformations as a pipeline of small operators over `IEnumerable<T>` (in memory) or `IQueryable<T>` (translated to SQL by a provider). It reads declaratively and composes well, but three facts decide whether LINQ code is correct and fast: most operators are **lazy** (they run when enumerated), every enumeration **re-runs** the pipeline, and `IQueryable` operators are **expression trees** the provider must be able to translate.

### Benefits

✅ Declarative filtering, projection, grouping, and joining in one readable pipeline
✅ Same vocabulary for in-memory collections, EF Core queries, and (in .NET 10) async streams
✅ New operators (`CountBy`, `AggregateBy`, `Index`, `LeftJoin`) replace verbose group-then-select code
✅ EF Core turns the same expression into one SQL statement, with projection to only the needed columns

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Filter, project, sort | Method syntax | Shorter, supports every operator |
| Many `let` variables, multiple `from`, or a join with several range variables | Query syntax | Reads closer to the intent; compiles to the same calls |
| Only need to know whether anything exists | `Any()` | Stops at the first element |
| Need the number | `Count()` or the collection's `Count` property | `Any()` is for existence, `Count` for quantity |
| Use a result twice | `ToList()` / `ToArray()` once | Avoids re-running the query |
| Count items per key | `CountBy` (.NET 9) | One pass, no `IGrouping` allocation per group |
| Aggregate per key | `AggregateBy` (.NET 9) | Folds without materializing groups |
| Lookup of many values per key | `ToLookup` | Missing keys return an empty sequence |
| Unique key to single value | `ToDictionary` | Throws on duplicate keys, so guarantee uniqueness |
| Keep unmatched rows from one side | `LeftJoin` / `RightJoin` (.NET 10) | Replaces `GroupJoin` + `DefaultIfEmpty` |
| Batch work | `Chunk(size)` | Arrays of at most `size` items |
| Query a database | `IQueryable<T>` with `Select` projection and `AsNoTracking` | Server-side filtering, only needed columns |
| Read-only query over rarely changing in-memory data | `FrozenDictionary` / `FrozenSet` | Faster lookups than `Where` scans |
| Operators over `IAsyncEnumerable<T>` | `System.Linq.AsyncEnumerable` (built in on .NET 10) | `await foreach` plus `Where`, `Select`, `ToListAsync` |

## Syntax and Shape

### Domain used in the examples

```csharp
public enum OrderStatus { Pending, Paid, Shipped, Cancelled }

public sealed record OrderLine(string Sku, int Quantity, decimal UnitPrice);

public sealed record Order(
    long Id, string Number, long CustomerId, DateOnly PlacedOn,
    OrderStatus Status, IReadOnlyList<OrderLine> Lines)
{
    public decimal Total => Lines.Sum(l => l.Quantity * l.UnitPrice);
}

public sealed record Customer(long Id, string Name, string Country);
```

### Method syntax and query syntax

Both compile to the same operator calls. Use method syntax by default; switch to query syntax when `let` and several range variables make the method chain noisy.

```csharp
// Method syntax
var topMethod = orders
    .Where(o => o.Status == OrderStatus.Paid)
    .Select(o => new { o.Number, o.Total })
    .OrderByDescending(x => x.Total)
    .Take(10);

// Query syntax with let and a join
var topQuery =
    from o in orders
    where o.Status == OrderStatus.Paid
    join c in customers on o.CustomerId equals c.Id
    let total = o.Total
    where total > 100m
    orderby total descending
    select new { o.Number, Customer = c.Name, total };
```

Operators with no query keyword (`Chunk`, `CountBy`, `Take`, `ToList`) require method syntax, so mixing them in parentheses is normal: `(from ... select ...).Take(10).ToList()`.

### Projection

Project to what the caller needs, as early as it is cheap to do so. Records make DTOs one line.

```csharp
public sealed record OrderSummary(long Id, string Number, decimal Total, int ItemCount);

IEnumerable<OrderSummary> summaries = orders.Select(o =>
    new OrderSummary(o.Id, o.Number, o.Total, o.Lines.Sum(l => l.Quantity)));

// Select with the index
var numbered = orders.Select((o, i) => $"{i + 1}. {o.Number}");
```

`SelectMany` flattens:

```csharp
IEnumerable<string> skus = orders.SelectMany(o => o.Lines).Select(l => l.Sku).Distinct();

// With a result selector to keep the parent
var flat = orders.SelectMany(o => o.Lines, (o, line) => new { o.Number, line.Sku, line.Quantity });
```

## Execution Semantics

### Deferred versus immediate

`Where`, `Select`, `OrderBy`, `Take`, `SelectMany`, and most others only build a pipeline. Work happens when you enumerate it (`foreach`, `ToList`, `Count`, `First`, `Sum`). Immediate operators (`ToList`, `ToArray`, `ToDictionary`, `Count`, `Sum`, `First`, `Any`) execute right away.

```csharp
var numbers = new List<int> { 1, 2, 3 };
var query = numbers.Where(n => n > 1);   // nothing has run

numbers.Add(4);                          // the query sees the change
Console.WriteLine(string.Join(",", query)); // 2,3,4

var snapshot = numbers.Where(n => n > 1).ToList();  // captured now
numbers.Add(5);                          // snapshot does not change
```

Captured variables are read at enumeration time, not at declaration time:

```csharp
var minimum = 10;
var query = orders.Where(o => o.Total > minimum);
minimum = 500;                           // the query now uses 500
```

### Multiple enumeration

Every enumeration runs the whole pipeline again, including database calls and any side effects. Materialize once when you need more than one pass.

```csharp
public Report Build(IEnumerable<Order> source)
{
    var paid = source.Where(o => o.Status == OrderStatus.Paid).ToList();   // one pass

    return new Report(
        Count: paid.Count,
        Revenue: paid.Sum(o => o.Total),
        Largest: paid.MaxBy(o => o.Total));
}

public sealed record Report(int Count, decimal Revenue, Order? Largest);
```

Accept `IEnumerable<T>` as a parameter when you enumerate once; accept `IReadOnlyCollection<T>` or `IReadOnlyList<T>` when you need `Count` or indexing without a hidden second pass. Analyzer CA1851 reports possible multiple enumeration.

### Any versus Count

```csharp
if (orders.Any(o => o.Status == OrderStatus.Pending)) { /* stops at the first match */ }

if (orderList.Count > 0) { /* a List has a Count property: O(1) */ }

// Avoid: counts everything to compare with zero
if (orders.Count(o => o.Status == OrderStatus.Pending) > 0) { }
```

`TryGetNonEnumeratedCount` returns the size only when it is known without iterating:

```csharp
var capacity = source.TryGetNonEnumeratedCount(out var known) ? known : 16;
var buffer = new List<Order>(capacity);
```

## Grouping and Aggregation

### GroupBy and ToLookup

`GroupBy` is deferred and returns groups on enumeration; `ToLookup` is immediate and indexable by key.

```csharp
var byCustomer = orders
    .GroupBy(o => o.CustomerId)
    .Select(g => new { CustomerId = g.Key, Orders = g.Count(), Revenue = g.Sum(o => o.Total) });

var lookup = orders.ToLookup(o => o.CustomerId);
var forCustomer = lookup[42];            // empty sequence when the key is missing, never throws
```

### CountBy and AggregateBy (.NET 9)

When you only need counts or folds, avoid materializing each group.

```csharp
// Number of orders per status
foreach (var (status, count) in orders.CountBy(o => o.Status))
    Console.WriteLine($"{status}: {count}");

// Revenue per customer, folded in one pass
var revenue = orders.AggregateBy(
    keySelector: o => o.CustomerId,
    seed: 0m,
    func: (total, o) => total + o.Total);

Dictionary<long, decimal> revenueByCustomer = revenue.ToDictionary(kv => kv.Key, kv => kv.Value);
```

## Joins

```csharp
// Inner join
var inner = orders.Join(customers, o => o.CustomerId, c => c.Id,
    (o, c) => new { o.Number, c.Name });

// Left join (.NET 10): every customer, with the order or null
var left = customers.LeftJoin(orders,
    c => c.Id, o => o.CustomerId,
    (c, o) => new { c.Name, OrderNumber = o?.Number });

// Right join (.NET 10): every order, with the customer or null
var right = customers.RightJoin(orders,
    c => c.Id, o => o.CustomerId,
    (c, o) => new { Customer = c?.Name, o.Number });
```

Before .NET 10, a left join was written with `GroupJoin` and `DefaultIfEmpty`. Existing code of that shape is still correct; new code should use `LeftJoin`:

```csharp
var legacyLeft = customers
    .GroupJoin(orders, c => c.Id, o => o.CustomerId, (c, os) => new { c, os })
    .SelectMany(x => x.os.DefaultIfEmpty(), (x, o) => new { x.c.Name, OrderNumber = o?.Number });
```

`LeftJoin` and `RightJoin` are also on `Queryable`, and EF Core 10 translates them to SQL `LEFT JOIN` and `RIGHT JOIN`. Earlier EF Core versions require the `GroupJoin` form.

## Comparers

Pass a comparer wherever equality or ordering matters. The default for strings is culture-sensitive in some operators and case-sensitive in others, so be explicit.

```csharp
var caseInsensitive = customers.GroupBy(c => c.Country, StringComparer.OrdinalIgnoreCase);

var distinctSkus = lines.Select(l => l.Sku).Distinct(StringComparer.OrdinalIgnoreCase);

// Custom equality
public sealed class SkuComparer : IEqualityComparer<OrderLine>
{
    public static readonly SkuComparer Instance = new();

    public bool Equals(OrderLine? x, OrderLine? y) =>
        string.Equals(x?.Sku, y?.Sku, StringComparison.OrdinalIgnoreCase);

    public int GetHashCode(OrderLine obj) =>
        StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Sku);
}

var unique = lines.Distinct(SkuComparer.Instance);

// Custom ordering
var byNumberLength = orders.Order(Comparer<Order>.Create(
    (a, b) => a.Number.Length.CompareTo(b.Number.Length)));
```

A comparer must follow the contract: `GetHashCode` equal for equal objects, and ordering that is consistent and transitive. An inconsistent `IComparer` can corrupt sorts without throwing.

### ToDictionary pitfalls

`ToDictionary` throws `ArgumentException` on a duplicate key, and key comparison is case-sensitive by default.

```csharp
// Throws when two customers share an Id
var byId = customers.ToDictionary(c => c.Id);

// Keep the first or last
var firstWins = customers.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

// Many values per key: use a lookup
var customersByCountry = customers.ToLookup(c => c.Country);
```

For a lookup table that is built once and read often, `ToFrozenDictionary` is faster to read than `Dictionary`:

```csharp
using System.Collections.Frozen;

FrozenDictionary<long, Customer> index = customers.ToFrozenDictionary(c => c.Id);
```

## IEnumerable versus IQueryable

`IEnumerable<T>` operators run in your process with delegates. `IQueryable<T>` operators build an expression tree that the provider translates. The static type of the variable decides which operators you call.

```csharp
IQueryable<Order> query = db.Orders;                        // translated to SQL
var result = query.Where(o => o.Total > 100m).ToList();     // WHERE in SQL

IEnumerable<Order> inMemory = db.Orders;                    // careless cast to IEnumerable
var wrong = inMemory.Where(o => o.Total > 100m).ToList();   // loads every row, filters in memory
```

### Translatable queries

EF Core can evaluate arbitrary C# only in the final `Select` projection; elsewhere an untranslatable expression throws `InvalidOperationException` at runtime. Keep filters and ordering to members and methods the provider knows.

```csharp
public sealed class OrderQueries(AppDbContext db)
{
    public async Task<IReadOnlyList<OrderSummary>> RecentAsync(
        long customerId, int take, CancellationToken ct) =>
        await db.Orders
            .AsNoTracking()                                  // read-only: skip change tracking
            .Where(o => o.CustomerId == customerId)
            .OrderByDescending(o => o.PlacedOn)
            .Take(take)
            .Select(o => new OrderSummary(
                o.Id, o.Number,
                o.Lines.Sum(l => l.Quantity * l.UnitPrice),
                o.Lines.Sum(l => l.Quantity)))
            .ToListAsync(ct);
}
```

Rules that keep queries fast and correct:

- **Project before you materialize.** `Select` to a DTO so only needed columns are read; do not `Include` entire graphs for read models.
- **Filter on the server.** Put `Where` before `ToList`; anything after `ToList` runs in memory.
- **Use `AsNoTracking`** for read-only queries.
- **Page with `OrderBy` + `Skip` + `Take`.** Paging without an ordering gives non-deterministic pages.
- **No client evaluation in filters.** `Where(o => IsVip(o))` where `IsVip` is your own method throws, which is better than silently loading the table.
- **Avoid N+1.** Navigate inside the `Select` or use `Include` once; do not query inside a `foreach`.
- **Inspect the SQL** with `query.ToQueryString()` in tests or logs.

Reusable predicates must be expression trees, not delegates:

```csharp
public static class OrderFilters
{
    public static Expression<Func<Order, bool>> OpenFor(long customerId) =>
        o => o.CustomerId == customerId && o.Status != OrderStatus.Cancelled;
}

var open = await db.Orders.Where(OrderFilters.OpenFor(42)).ToListAsync(ct);

// Wrong: a Func<> forces the provider to load rows and filter in memory
public static Func<Order, bool> OpenForFunc(long customerId) => o => o.CustomerId == customerId;
```

For the full EF Core guidance (migrations, indexes, tracking), see [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md).

## Async LINQ

On .NET 10, operators for `IAsyncEnumerable<T>` come from `System.Linq.AsyncEnumerable`, so `Where`, `Select`, `Take`, `ToListAsync`, `FirstOrDefaultAsync`, and friends work on async streams without a third-party package. Terminal operators end in `Async` and take a `CancellationToken`; selectors and predicates have overloads that return `ValueTask` for async work.

```csharp
public async Task<IReadOnlyList<string>> PaidNumbersAsync(
    IAsyncEnumerable<Order> stream, CancellationToken ct)
{
    return await stream
        .Where(o => o.Status == OrderStatus.Paid)
        .Select(o => o.Number)
        .Take(100)
        .ToListAsync(ct);
}

// Async selector
var enriched = stream.Select(async (Order o, CancellationToken token) =>
    await enrichment.LoadAsync(o.Id, token));
```

If a project still references the community `System.Linq.Async` package, remove it when moving to .NET 10; both define the same operators and produce ambiguous calls. EF Core's own `ToListAsync` on `IQueryable<T>` is separate and unchanged. Streaming and cancellation details are in [async-programming](async-programming.md).

## Testing

LINQ logic that is pure is trivial to test in memory; extract the query into a method on collections and assert the result.

```csharp
using Xunit;

public sealed class LinqBehaviorTests
{
    private static readonly OrderLine Widget = new("W-1", 2, 10m);

    private static Order MakeOrder(long id, long customerId, OrderStatus status, params OrderLine[] lines) =>
        new(id, $"ORD-{id}", customerId, new DateOnly(2026, 1, 1), status, lines);

    [Fact]
    public void Deferred_query_sees_items_added_after_it_was_defined()
    {
        var numbers = new List<int> { 1, 2, 3 };
        var query = numbers.Where(n => n > 1);

        numbers.Add(4);

        Assert.Equal(new[] { 2, 3, 4 }, query);
    }

    [Fact]
    public void Each_enumeration_reruns_the_pipeline()
    {
        var runs = 0;
        IEnumerable<int> Source() { runs++; yield return 1; yield return 2; }

        var query = Source();
        _ = query.Any();
        _ = query.Count();

        Assert.Equal(2, runs);
    }

    [Fact]
    public void CountBy_counts_orders_per_status()
    {
        var orders = new[]
        {
            MakeOrder(1, 1, OrderStatus.Paid, Widget),
            MakeOrder(2, 1, OrderStatus.Paid, Widget),
            MakeOrder(3, 2, OrderStatus.Pending, Widget),
        };

        var counts = orders.CountBy(o => o.Status).ToDictionary(kv => kv.Key, kv => kv.Value);

        Assert.Equal(2, counts[OrderStatus.Paid]);
        Assert.Equal(1, counts[OrderStatus.Pending]);
    }

    [Fact]
    public void AggregateBy_sums_revenue_per_customer()
    {
        var orders = new[]
        {
            MakeOrder(1, 1, OrderStatus.Paid, Widget),                 // 20
            MakeOrder(2, 1, OrderStatus.Paid, Widget with { Quantity = 3 }),   // 30
            MakeOrder(3, 2, OrderStatus.Paid, Widget),                 // 20
        };

        var revenue = orders.AggregateBy(o => o.CustomerId, 0m, (sum, o) => sum + o.Total).ToDictionary(kv => kv.Key, kv => kv.Value);

        Assert.Equal(50m, revenue[1]);
        Assert.Equal(20m, revenue[2]);
    }

    [Fact]
    public void LeftJoin_keeps_customers_without_orders()
    {
        var customers = new[] { new Customer(1, "Ada", "UK"), new Customer(2, "Grace", "US") };
        var orders = new[] { MakeOrder(10, 1, OrderStatus.Paid, Widget) };

        var rows = customers
            .LeftJoin(orders, c => c.Id, o => o.CustomerId, (c, o) => (c.Name, Number: o?.Number))
            .ToList();

        Assert.Contains(("Ada", "ORD-10"), rows);
        Assert.Contains(("Grace", (string?)null), rows);
    }

    [Fact]
    public void ToDictionary_throws_on_duplicate_keys_but_ToLookup_does_not()
    {
        var customers = new[] { new Customer(1, "Ada", "UK"), new Customer(2, "Bob", "UK") };

        Assert.Throws<ArgumentException>(() => customers.ToDictionary(c => c.Country));
        Assert.Equal(2, customers.ToLookup(c => c.Country)["UK"].Count());
        Assert.Empty(customers.ToLookup(c => c.Country)["FR"]);
    }

    [Fact]
    public void Second_OrderBy_discards_the_first_sort()
    {
        var items = new[] { (A: 2, B: 1), (A: 1, B: 2), (A: 1, B: 1) };

        var chained = items.OrderBy(x => x.A).ThenBy(x => x.B).ToArray();
        var replaced = items.OrderBy(x => x.A).OrderBy(x => x.B).ToArray();

        Assert.Equal((1, 1), chained[0]);
        Assert.Equal(1, replaced[0].B);
    }
}
```

Test EF Core translation against a real provider, not `UseInMemoryDatabase`, because the in-memory provider happily evaluates untranslatable queries. SQLite in memory is a fast option for translation checks; use Testcontainers when you depend on PostgreSQL behavior (see [integration-testing](../../dotnet-testing/references/integration-testing.md)).

```csharp
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

public sealed class OrderRow
{
    public long Id { get; set; }
    public long CustomerId { get; set; }
    public decimal Total { get; set; }
}

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<OrderRow> Orders => Set<OrderRow>();
}

public sealed class QueryTranslationTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ShopContext _db;

    public QueryTranslationTests()
    {
        _connection.Open();
        _db = new ShopContext(new DbContextOptionsBuilder<ShopContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public void Server_side_filter_and_paging_appear_in_the_sql()
    {
        var sql = _db.Orders.Where(o => o.CustomerId == 1).OrderBy(o => o.Id).Take(5).ToQueryString();

        Assert.Contains("WHERE", sql);
        Assert.Contains("LIMIT", sql);
    }

    [Fact]
    public void Untranslatable_method_in_a_filter_throws_instead_of_loading_the_table()
    {
        Assert.Throws<InvalidOperationException>(() =>
            _db.Orders.Where(o => IsVip(o)).ToList());

        static bool IsVip(OrderRow o) => o.Total > 1_000m;
    }
}
```

## Critical Rules

1. Materialize once (`ToList`, `ToArray`) before enumerating a sequence more than once; deferred pipelines re-run every time.
2. Use `Any()` for existence and the `Count` property for size; never `Count() > 0`.
3. Keep side effects out of `Select` and `Where`; use `foreach`.
4. Declare database queries as `IQueryable<T>` and filter, order, and project before `ToList`; do not cast to `IEnumerable<T>` early.
5. Use `Expression<Func<T, bool>>` for reusable database predicates, never `Func<T, bool>`.
6. Project to DTOs with `Select` and use `AsNoTracking` for read-only queries.
7. Give paging an explicit, deterministic `OrderBy`.
8. Guarantee unique keys before `ToDictionary`, or use `ToLookup` or `GroupBy`.
9. Pass an explicit string comparer (`StringComparer.Ordinal` or `OrdinalIgnoreCase`) for grouping, distinct, and dictionary keys.
10. Do not use LINQ in measured hot paths; use loops over `Span<T>`.
11. Use `CountBy` and `AggregateBy` instead of `GroupBy` followed by `Count` or `Sum` when you do not need the groups.
12. Test EF queries against a real relational provider, not the in-memory provider.

---

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: enumerates the whole sequence just to compare with zero
if (orders.Count(o => o.Status == OrderStatus.Pending) > 0) { }

// ✅ CORRECT: Any stops at the first match
if (orders.Any(o => o.Status == OrderStatus.Pending)) { }

// ❌ WRONG: the deferred query runs twice, hitting the database two times
var pending = db.Orders.Where(o => o.Status == OrderStatus.Pending);
var count = pending.Count();
var list = pending.ToList();

// ✅ CORRECT: materialize once, derive the count from the list
var list = await db.Orders.Where(o => o.Status == OrderStatus.Pending).ToListAsync(ct);
var count = list.Count;

// ❌ WRONG: ToList before Where loads the entire table into memory
var big = db.Orders.ToList().Where(o => o.Total > 1_000m);

// ✅ CORRECT: filter on the server, then materialize
var big = await db.Orders.Where(o => o.Total > 1_000m).ToListAsync(ct);

// ❌ WRONG: a Func<> predicate is invoked in memory; EF Core cannot translate a delegate
Func<Order, bool> isOpen = o => o.Status != OrderStatus.Cancelled;
var open = db.Orders.Where(isOpen).ToList();

// ✅ CORRECT: an Expression<Func<>> is translated to SQL
Expression<Func<Order, bool>> isOpen = o => o.Status != OrderStatus.Cancelled;
var open = await db.Orders.Where(isOpen).ToListAsync(ct);

// ❌ WRONG: a second OrderBy throws away the first sort
var sorted = orders.OrderBy(o => o.CustomerId).OrderBy(o => o.PlacedOn);

// ✅ CORRECT: ThenBy adds a secondary key
var sorted = orders.OrderBy(o => o.CustomerId).ThenBy(o => o.PlacedOn);

// ❌ WRONG: duplicate keys make ToDictionary throw ArgumentException at runtime
var byCountry = customers.ToDictionary(c => c.Country);

// ✅ CORRECT: use a lookup when a key can have many values
var byCountry = customers.ToLookup(c => c.Country);

// ❌ WRONG: side effects in a lazy pipeline run zero, one, or many times
var ids = orders.Select(o => { audit.Record(o.Id); return o.Id; });

// ✅ CORRECT: a loop makes execution explicit
foreach (var o in orders) audit.Record(o.Id);

// ❌ WRONG: N+1: one query per customer inside a loop
foreach (var c in customers) c.Orders = await db.Orders.Where(o => o.CustomerId == c.Id).ToListAsync(ct);

// ✅ CORRECT: one query for all, then group in memory
var ordersByCustomer = (await db.Orders.Where(o => ids.Contains(o.CustomerId)).ToListAsync(ct))
    .ToLookup(o => o.CustomerId);

// ❌ WRONG: First throws InvalidOperationException when nothing matches
var order = orders.First(o => o.Number == number);

// ✅ CORRECT: handle the empty case explicitly
var order = orders.FirstOrDefault(o => o.Number == number)
    ?? throw new KeyNotFoundException($"Order {number} was not found");

// ❌ WRONG: tracked entities loaded only to be shown in a list
var rows = await db.Orders.Include(o => o.Lines).ToListAsync(ct);

// ✅ CORRECT: no-tracking projection to the needed columns
var rows = await db.Orders.AsNoTracking()
    .Select(o => new OrderSummary(o.Id, o.Number, o.Lines.Sum(l => l.Quantity * l.UnitPrice), o.Lines.Count))
    .ToListAsync(ct);

// ❌ WRONG: LINQ in a hot loop with a capturing lambda allocates per call
for (var i = 0; i < 10_000_000; i++) total += lines.Where(l => l.Quantity > i).Count();

// ✅ CORRECT: hoist and use a span loop after measuring
foreach (var l in CollectionsMarshal.AsSpan(lineList)) if (l.Quantity > threshold) total++;
```

---

## Agent Gotchas

1. Agents return `IEnumerable<T>` from repository methods that wrap a live `DbContext` query, so the query runs after the context is disposed or runs many times. Return a materialized `IReadOnlyList<T>`.
2. Agents write `Count() > 0` and `.ToList().Count`; use `Any()` and `Count`.
3. Agents call `ToList()` too early, then filter, group, and page in memory.
4. Agents use `Contains` on a `List` inside a `Where` against large sets; use a `HashSet<T>` in memory or let EF translate `IN`.
5. Agents add `.ToList()` before `.Select` on an `IQueryable`, forcing entity materialization instead of a column projection.
6. Agents call `ToDictionary` on data with possible duplicate keys.
7. Agents use `GroupBy(...).Select(g => new { g.Key, Count = g.Count() })` on .NET 9 and later where `CountBy` is simpler.
8. Agents write `GroupJoin` + `DefaultIfEmpty` for a left join on .NET 10 with EF Core 10; use `LeftJoin` there. Earlier EF Core versions still need the `GroupJoin` form.
9. Agents assume `OrderBy` followed by `OrderBy` combines keys, or sort strings without a comparer when locale differences matter.
10. Agents add the `System.Linq.Async` package on .NET 10 projects, causing ambiguous overloads with the built-in async operators.
11. Agents test EF queries with `UseInMemoryDatabase`, which hides translation failures that appear in production.
12. Agents wrap everything in `AsParallel()` "for speed"; it usually slows request-time code.
13. Agents use `First` where emptiness is possible and `Single` where more than one match is possible; match the operator to the contract.

## Knowledge Sources

Paraphrased from Microsoft Learn (C# language reference, .NET API docs, what's new in C# 14 and .NET 9/10) and well-known community guidance (Stephen Toub, Jon Skeet, Mads Torgersen design notes).

Verified on Learn: `System.Linq.AsyncEnumerable` ships with .NET 10 (the `System.Linq.Async` package causes ambiguity); `LeftJoin` and `RightJoin` are .NET 10 APIs and EF Core 10 translates them. Not verified here: the exact overload set for `Select` with `CancellationToken` and how `array.Reverse()` binds under C# 14 span conversions; confirm against the SDK you install.

## Related Skills

- [async-programming](async-programming.md) - `IAsyncEnumerable<T>`, cancellation, and bounded concurrency
- [nullable-reference-types](nullable-reference-types.md) - Nullable annotations on `FirstOrDefault` and join results
- [records](records.md) - Records as projection targets
- [exceptions](exceptions.md) - `InvalidOperationException` from `First`, `Single`, and translation failures
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - Query tuning, tracking, and migrations
- [repository](../../dotnet-software-architecture/references/repository.md) - Where query composition belongs
- [unit-testing](../../dotnet-testing/references/unit-testing.md) - xUnit conventions
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Real database tests

## References

- [Microsoft Learn: LINQ overview](https://learn.microsoft.com/dotnet/csharp/linq/)
- [Microsoft Learn: What's new in .NET 9 libraries](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-9/libraries)
- [Microsoft Learn: What's new in .NET 10 libraries](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-10/libraries)
