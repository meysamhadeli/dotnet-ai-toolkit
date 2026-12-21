| Field | Value |
| --- | --- |
| name | ef-core-mongo |
| description | MongoDB as a read store on .NET 10+: the official EF Core provider and its documented limits, when to drop to MongoDB.Driver for projections and indexes, document modeling (embed vs reference), idempotent read models projected from events, transactions and the replica-set requirement, and Testcontainers tests. Use when persisting query-side documents or read models in MongoDB. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | MongoDB.EntityFrameworkCore, MongoDB.Driver, Testcontainers.MongoDb (tests) |
| source | MongoDB EF Core provider docs (limitations, transactions); MongoDB blog on the GA provider; MongoDB schema design guidance; Testcontainers .NET docs; paraphrased guidance |
| verified_with | MongoDB.EntityFrameworkCore 10.1.0; MongoDB.Driver 3.14.2; Microsoft.EntityFrameworkCore 10.0.15; .NET SDK 10.0.103 |
| last_verified | 2026-12-21 |
| verification_status | partially-verified |

# EF Core and MongoDB

## Overview

MongoDB fits the query side of a CQRS system: documents shaped exactly like the responses they serve, no joins at read time, and horizontal read scaling. Writes stay in the relational store (see [ef-core-postgres](ef-core-postgres.md)); events from the write side update the Mongo documents.

Two access options exist and they are complementary:

- **MongoDB EF Core provider** (`MongoDB.EntityFrameworkCore`): familiar `DbContext` and LINQ, change tracking, optimistic concurrency, embedded documents through owned types. Its major version tracks EF Core (the 8.0 release was the first GA).
- **MongoDB.Driver** directly: full Query API, projections, index management, aggregation, bulk writes, sessions. Use it where the provider documents a gap.

The provider is official but not feature-equal to relational EF Core. The docs list these as unsupported: migrations, database-first, foreign keys, table splitting, temporal tables, spatial data, time series collections, and Atlas Search. The same page lists `Select()` projections as unsupported. Re-check that limits page against your provider version before designing around either route.

### Version Compatibility

See [version-aware workflow](../../../version-awareness.md) before changing persistence packages. The `DbContext` template here was verified against `MongoDB.EntityFrameworkCore` 10.1.0 (which brought `Microsoft.EntityFrameworkCore` 10.0.15) and `MongoDB.Driver` 3.14.2; NuGet listed `MongoDB.EntityFrameworkCore` 11.0.0 and `MongoDB.Driver` 3.14.2 as latest on 2026-12-21. The provider major tracks the EF Core major; match the provider to the project's EF Core version and confirm provider limitations on the docs page for that version.

## Quick Reference

| Need | Choice | Why |
| --- | --- | --- |
| Simple document CRUD, tracked entities | EF Core provider | Familiar API, concurrency tokens |
| Projections, aggregation, bulk upsert | `IMongoCollection<T>` | Full Query API, no provider gap |
| Schema evolution | Additive fields plus a version field | No migrations exist |
| Indexes | `CreateIndexesAsync` at startup | Idempotent, explicit, reviewable |
| Related data read together and bounded | Embed | One read, atomic single-document write |
| Related data large, unbounded, or shared | Reference | Avoids oversized documents and fan-out writes |
| Multi-document atomicity | Transaction on a replica set | Standalone servers cannot do it |
| Applying events twice | Version-guarded upsert | Idempotent consumers |
| Tests | Real MongoDB in a container, replica set when transactions are used | Fake providers hide translation and index behavior |

## Structure

```
src/Orders/Infrastructure/ReadStore/
├── MongoOptions.cs                 // connection string, database name
├── OrderReadModel.cs               // document shape
├── OrderReadStore.cs               // driver-based reads and upserts
├── MongoIndexInitializer.cs        // IHostedService creating indexes
├── OrdersReadDbContext.cs          // optional EF Core context for tracked CRUD
└── Projections/
    └── OrderPlacedProjection.cs    // event consumer
```

## Document Model

A document is a query result, not a normalized entity. Embed the data a screen needs together; keep the unbounded or independently changing parts outside.

```csharp
public sealed class OrderReadModel
{
    public required string Id { get; init; }            // order id as string, stable across systems
    public required string CustomerId { get; init; }
    public required string CustomerName { get; set; }   // extended reference: copied snapshot
    public required string Status { get; set; }
    public decimal Total { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public long Version { get; set; }                   // source aggregate version, drives idempotency
    public List<OrderLineReadModel> Lines { get; init; } = [];
}

public sealed class OrderLineReadModel
{
    public required string ProductId { get; init; }
    public required string ProductName { get; init; }   // snapshot at order time
    public int Quantity { get; init; }
    public decimal UnitPrice { get; init; }
}
```

Modeling rules of thumb:

- **Embed** when the child is read with the parent, has a small bounded count, and changes with the parent. Order lines fit.
- **Reference** when the child set can grow without bound, is shared by many parents, or changes on its own schedule. An unbounded embedded array eventually hits the 16 MB document size limit.
- **Extended reference**: embed a small snapshot (customer name) next to the reference and reconcile it asynchronously when the source changes.
- Store the source version on every document so duplicate and out-of-order events can be rejected.

## EF Core Provider

Use the provider for tracked reads and writes when LINQ over whole documents is enough.

```csharp
using MongoDB.EntityFrameworkCore.Extensions;

public sealed class OrdersReadDbContext(DbContextOptions<OrdersReadDbContext> options) : DbContext(options)
{
    public DbSet<OrderReadModel> Orders => Set<OrderReadModel>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OrderReadModel>(b =>
        {
            b.ToCollection("orders");
            b.HasKey(o => o.Id);
            b.Property(o => o.Version).IsConcurrencyToken();   // optimistic concurrency
            b.OwnsMany(o => o.Lines);                          // embedded array of subdocuments
        });
    }
}
```

Queries stay whole-document and bounded:

```csharp
var page = await db.Orders
    .AsNoTracking()
    .Where(o => o.CustomerId == customerId)
    .OrderByDescending(o => o.CreatedAt)
    .Take(50)
    .ToListAsync(ct);
```

Notes:

- Primary keys use `ObjectId`, or a type with a converter. A `string` key is common because it serializes cleanly to JSON. EF requires a non-null key on insert, so generate it in code (the order id here).
- No migrations: `Database.MigrateAsync()` does not apply. Collections appear on first write; indexes are your job (see below).
- Whether `HasIndex` creates indexes automatically depends on provider version. Unverified here, so create indexes explicitly with the driver.

## Driver-Based Read Store

Projections, bulk upserts, and sorted bounded pages are clearest with the driver. Register one `IMongoClient` per process; it is thread-safe and pools connections.

```csharp
public sealed class MongoOptions
{
    public const string SectionName = "Mongo";

    [Required] public string ConnectionString { get; init; } = string.Empty;
    [Required] public string Database { get; init; } = "orders-read";
}

public interface IOrderReadStore
{
    Task UpsertAsync(OrderReadModel model, CancellationToken ct);
    Task<IReadOnlyList<OrderListItem>> ListByCustomerAsync(string customerId, DateTimeOffset? before, int pageSize, CancellationToken ct);
}

public sealed record OrderListItem(string Id, string Status, decimal Total, DateTimeOffset CreatedAt);

public sealed class OrderReadStore(IMongoDatabase database) : IOrderReadStore
{
    private readonly IMongoCollection<OrderReadModel> _orders = database.GetCollection<OrderReadModel>("orders");

    public async Task UpsertAsync(OrderReadModel model, CancellationToken ct)
    {
        // Apply only if the stored document is older. Duplicates and stale events are no-ops.
        var filter = Builders<OrderReadModel>.Filter.And(
            Builders<OrderReadModel>.Filter.Eq(o => o.Id, model.Id),
            Builders<OrderReadModel>.Filter.Lt(o => o.Version, model.Version));

        var result = await _orders.ReplaceOneAsync(filter, model, cancellationToken: ct);   // replaces when version is newer
        if (result.MatchedCount > 0) return;

        try
        {
            await _orders.InsertOneAsync(model, cancellationToken: ct);  // first time seen
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            // Document exists with an equal or newer version: nothing to do.
        }
    }

    public async Task<IReadOnlyList<OrderListItem>> ListByCustomerAsync(
        string customerId, DateTimeOffset? before, int pageSize, CancellationToken ct)
    {
        var filter = Builders<OrderReadModel>.Filter.Eq(o => o.CustomerId, customerId);
        if (before is { } cursor)
            filter &= Builders<OrderReadModel>.Filter.Lt(o => o.CreatedAt, cursor);

        return await _orders
            .Find(filter)
            .SortByDescending(o => o.CreatedAt)
            .Limit(Math.Clamp(pageSize, 1, 100))
            .Project(o => new OrderListItem(o.Id, o.Status, o.Total, o.CreatedAt))   // server-side projection
            .ToListAsync(ct);
    }
}
```

The `Project` expression makes the server return only the four fields, not the line array.

## Indexes at Startup

Without migrations, index creation belongs in a hosted service. `CreateManyAsync` is idempotent when the definitions match existing indexes.

```csharp
public sealed class MongoIndexInitializer(IMongoDatabase database, ILogger<MongoIndexInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        var orders = database.GetCollection<OrderReadModel>("orders");
        var keys = Builders<OrderReadModel>.IndexKeys;

        await orders.Indexes.CreateManyAsync(
        [
            // Equality field first, then the sort field (equality, sort, range order).
            new CreateIndexModel<OrderReadModel>(
                keys.Ascending(o => o.CustomerId).Descending(o => o.CreatedAt),
                new CreateIndexOptions { Name = "ix_orders_customer_created" }),
            new CreateIndexModel<OrderReadModel>(
                keys.Ascending(o => o.Status),
                new CreateIndexOptions { Name = "ix_orders_status" })
        ], ct);

        logger.LogInformation("Mongo indexes ensured for orders");
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
```

Changing an existing index definition with the same name fails. Add the new index, deploy, then drop the old one.

## Registration

```csharp
public static class MongoServiceExtensions
{
    public static IServiceCollection AddMongoReadStore(this IServiceCollection services)
    {
        services.AddOptions<MongoOptions>()
            .BindConfiguration(MongoOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IMongoClient>(sp =>
            new MongoClient(sp.GetRequiredService<IOptions<MongoOptions>>().Value.ConnectionString));

        services.AddSingleton(sp =>
            sp.GetRequiredService<IMongoClient>()
              .GetDatabase(sp.GetRequiredService<IOptions<MongoOptions>>().Value.Database));

        services.AddSingleton<IOrderReadStore, OrderReadStore>();
        services.AddHostedService<MongoIndexInitializer>();

        // Optional: EF Core provider sharing the same client.
        services.AddDbContext<OrdersReadDbContext>((sp, options) =>
            options.UseMongoDB(
                sp.GetRequiredService<IMongoClient>(),
                sp.GetRequiredService<IOptions<MongoOptions>>().Value.Database));

        return services;
    }
}
```

Both stores are singletons: `IMongoClient` and `IMongoCollection<T>` are thread-safe. The `DbContext` stays scoped through `AddDbContext`.

## Projecting Events into Read Models

A consumer builds or updates the document when a write-side event arrives. It must tolerate duplicate delivery, because outbox-based messaging is at-least-once (see [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md)).

```csharp
public sealed record OrderPlaced(Guid OrderId, string CustomerId, string CustomerName,
    decimal Total, DateTimeOffset PlacedAt, long Version, IReadOnlyList<OrderPlacedLine> Lines);

public sealed record OrderPlacedLine(string ProductId, string ProductName, int Quantity, decimal UnitPrice);

public static class OrderPlacedProjection
{
    // Wolverine handler convention: static Handle(message, dependencies).
    public static Task Handle(OrderPlaced message, IOrderReadStore store, CancellationToken ct) =>
        store.UpsertAsync(new OrderReadModel
        {
            Id = message.OrderId.ToString(),
            CustomerId = message.CustomerId,
            CustomerName = message.CustomerName,
            Status = "Placed",
            Total = message.Total,
            CreatedAt = message.PlacedAt,
            Version = message.Version,
            Lines = [.. message.Lines.Select(l => new OrderLineReadModel
            {
                ProductId = l.ProductId, ProductName = l.ProductName,
                Quantity = l.Quantity, UnitPrice = l.UnitPrice
            })]
        }, ct);
}
```

Status changes use a targeted update, not a full replace, still guarded by version:

```csharp
public async Task MarkConfirmedAsync(string orderId, long version, CancellationToken ct)
{
    var filter = Builders<OrderReadModel>.Filter.And(
        Builders<OrderReadModel>.Filter.Eq(o => o.Id, orderId),
        Builders<OrderReadModel>.Filter.Lt(o => o.Version, version));

    await _orders.UpdateOneAsync(filter,
        Builders<OrderReadModel>.Update.Set(o => o.Status, "Confirmed").Set(o => o.Version, version),
        cancellationToken: ct);
}
```

If a status event arrives before the placement event, the update matches nothing. Either let the broker retry, or upsert a stub document and fill it in later.

## Transactions

Single-document writes are atomic without any transaction. Multi-document atomicity needs a replica set or sharded cluster. Per the provider docs:

- `SaveChanges` uses an implicit transaction by default. A standalone server throws `NotSupportedException`; set `AutoTransactionBehavior.Never` only if the deployment cannot support transactions, accepting weaker consistency and no optimistic concurrency.
- Explicit `BeginTransactionAsync` works, but nested transactions throw `InvalidOperationException` and savepoints do not exist.
- Ambient `System.Transactions.TransactionScope` is not supported.

Driver equivalent:

```csharp
using var session = await client.StartSessionAsync(cancellationToken: ct);
await session.WithTransactionAsync(async (s, token) =>
{
    await orders.ReplaceOneAsync(s, filter, order, cancellationToken: token);
    await audit.InsertOneAsync(s, entry, cancellationToken: token);
    return true;
}, cancellationToken: ct);
```

`WithTransactionAsync` retries transient transaction errors, so keep the callback free of external side effects. Prefer designing documents so that one aggregate update touches one document.

## Testing

Use a replica set container so transaction and concurrency paths run for real. The Testcontainers builder exposes `WithReplicaSet()`.

```csharp
public sealed class OrderReadStoreTests : IAsyncLifetime
{
    private readonly MongoDbContainer _mongo = new MongoDbBuilder("mongo:8.0").WithReplicaSet().Build();
    private IMongoDatabase _db = null!;
    private OrderReadStore _store = null!;

    public async Task InitializeAsync()
    {
        await _mongo.StartAsync();
        _db = new MongoClient(_mongo.GetConnectionString()).GetDatabase("orders-read-tests");
        await new MongoIndexInitializer(_db, NullLogger<MongoIndexInitializer>.Instance)
            .StartAsync(CancellationToken.None);
        _store = new OrderReadStore(_db);
    }

    public Task DisposeAsync() => _mongo.DisposeAsync().AsTask();

    [Fact]
    public async Task Upsert_IgnoresStaleVersion()
    {
        await _store.UpsertAsync(Order("o-1", version: 2, status: "Confirmed"), CancellationToken.None);
        await _store.UpsertAsync(Order("o-1", version: 1, status: "Placed"), CancellationToken.None);

        var doc = await _db.GetCollection<OrderReadModel>("orders")
            .Find(o => o.Id == "o-1").SingleAsync();

        Assert.Equal("Confirmed", doc.Status);
        Assert.Equal(2, doc.Version);
    }

    [Fact]
    public async Task Upsert_SameVersionTwice_KeepsOneDocument()
    {
        await _store.UpsertAsync(Order("o-2", 1, "Placed"), CancellationToken.None);
        await _store.UpsertAsync(Order("o-2", 1, "Placed"), CancellationToken.None);

        var count = await _db.GetCollection<OrderReadModel>("orders").CountDocumentsAsync(o => o.Id == "o-2");
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ListByCustomer_ReturnsNewestFirst_AndRespectsPageSize()
    {
        var t0 = DateTimeOffset.UtcNow;
        for (var i = 0; i < 5; i++)
            await _store.UpsertAsync(Order($"p-{i}", 1, "Placed", "c-9", t0.AddMinutes(i)), CancellationToken.None);

        var page = await _store.ListByCustomerAsync("c-9", before: null, pageSize: 3, CancellationToken.None);

        Assert.Equal(["p-4", "p-3", "p-2"], page.Select(p => p.Id));
    }

    [Fact]
    public async Task Indexes_AreCreated()
    {
        var names = (await _db.GetCollection<OrderReadModel>("orders").Indexes.ListAsync())
            .ToList().Select(i => i["name"].AsString);

        Assert.Contains("ix_orders_customer_created", names);
    }

    private static OrderReadModel Order(string id, long version, string status,
        string customerId = "c-1", DateTimeOffset? createdAt = null) => new()
    {
        Id = id, CustomerId = customerId, CustomerName = "Ada", Status = status,
        Version = version, CreatedAt = createdAt ?? DateTimeOffset.UtcNow
    };
}
```

## Critical Rules

1. Model documents for the query they serve. They are projections, not copies of the relational schema.
2. Never embed an unbounded array. Documents have a 16 MB size limit and large arrays make every write expensive.
3. Create indexes explicitly in a startup service. No migrations exist, and unindexed filters scan the collection.
4. Order compound index keys as equality, then sort, then range. The query planner can then avoid an in-memory sort.
5. Keep a source version on each document and reject older events. Messaging is at-least-once and can reorder.
6. Reuse one `IMongoClient` per process. It owns the connection pool and creating one per request exhausts sockets.
7. Always bound result sets with `Limit` or `Take`. Unbounded reads move the whole collection into memory.
8. Project server-side with the driver when you need only some fields. Whole-document reads waste bandwidth.
9. Run transaction code against a replica set in dev and tests. Standalone servers reject multi-document transactions.
10. Do not call relational EF APIs such as `MigrateAsync`. The provider has no migrations.
11. Treat the Mongo store as rebuildable. It must be fully recoverable from events or the write store.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: unbounded query
var all = await db.Orders.ToListAsync(ct);

// ✅ CORRECT: filtered by an indexed field and bounded
var page = await db.Orders.Where(o => o.CustomerId == customerId).Take(50).ToListAsync(ct);

---

// ❌ WRONG: one MongoClient per request
var client = new MongoClient(connectionString);

// ✅ CORRECT: singleton client from DI
public sealed class OrderReadStore(IMongoDatabase database) { }

---

// ❌ WRONG: unbounded embedded array
public List<OrderEventEntry> History { get; init; } = [];   // grows forever

// ✅ CORRECT: separate collection keyed by order id
IMongoCollection<OrderEventEntry> history = database.GetCollection<OrderEventEntry>("order_history");

---

// ❌ WRONG: blind upsert, stale event overwrites newer state
await orders.ReplaceOneAsync(o => o.Id == model.Id, model, new ReplaceOptions { IsUpsert = true }, ct);

// ✅ CORRECT: version-guarded write, duplicates are no-ops
var filter = Builders<OrderReadModel>.Filter.And(
    Builders<OrderReadModel>.Filter.Eq(o => o.Id, model.Id),
    Builders<OrderReadModel>.Filter.Lt(o => o.Version, model.Version));

---

// ❌ WRONG: relational migration on a document store
await db.Database.MigrateAsync(ct);

// ✅ CORRECT: indexes created by a hosted service
services.AddHostedService<MongoIndexInitializer>();

---

// ❌ WRONG: whole document loaded to show a list row
var orders = await db.Orders.Where(o => o.CustomerId == id).ToListAsync(ct);

// ✅ CORRECT: server-side projection with the driver
.Find(filter).Project(o => new OrderListItem(o.Id, o.Status, o.Total, o.CreatedAt))

---

// ❌ WRONG: TransactionScope around Mongo writes
using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);

// ✅ CORRECT: provider or driver transaction
await using var tx = await db.Database.BeginTransactionAsync(ct);

---

// ❌ WRONG: tests on a standalone container when code uses transactions
new MongoDbBuilder("mongo:8.0").Build();

// ✅ CORRECT: single-node replica set
new MongoDbBuilder("mongo:8.0").WithReplicaSet().Build();
```

## Agent Gotchas

1. Agents reach for `Include` and joins across collections. Embed or denormalize instead; relational joins are not the model here.
2. Agents add `Database.MigrateAsync()` or `EnsureCreated()` from relational habits. Create indexes with the driver.
3. Agents assume every LINQ operator translates. The provider docs list `Select()` projections as unsupported; check the limits page and use the driver for projections.
4. Agents use `Guid` keys without checking how they serialize. Prefer string ids or an explicit representation and keep it consistent across services.
5. Agents register `IMongoClient` as scoped or transient. Register it as a singleton.
6. Agents write blind upserts in event consumers. Without a version guard, redelivered or reordered events corrupt state.
7. Agents write transaction tests against a standalone container and see failures that look like code bugs. Use a replica set.
8. Agents copy the relational entity into Mongo unchanged. The document should match the read, not the normalized table.

## Prerequisites

- .NET 10+ SDK and a MongoDB 6+ deployment (replica set if you use transactions).
- Packages: `MongoDB.EntityFrameworkCore` (version matching your EF Core major), `MongoDB.Driver`, `Testcontainers.MongoDb`.
- Docker for container-based tests.

## Knowledge Sources

This skill paraphrases these sources and does not copy them.

- MongoDB documentation team: EF Core Provider docs, including Feature Limitations and Transactions pages. https://www.mongodb.com/docs/entity-framework/current/
- MongoDB .NET/C# team: "MongoDB Provider for EF Core: The Latest Updates", GA and value-converter notes. https://mongodb.com/company/blog/technical/mongodb-provider-ef-core-latest-updates
- MongoDB documentation team: C# driver docs for indexes, projections, and sessions. https://www.mongodb.com/docs/drivers/csharp/current/
- Testcontainers for .NET maintainers: MongoDB module and `WithReplicaSet()`. https://dotnet.testcontainers.org/modules/mongodb/

Verified on 2026-12-21 with `MongoDB.EntityFrameworkCore` 10.1.0 and `MongoDB.Driver` 3.14.2: `UseMongoDB`, `ToCollection` (requires `using MongoDB.EntityFrameworkCore.Extensions;`), `HasKey`, `IsConcurrencyToken`, and `OwnsMany`. Runtime behavior of `HasIndex` and provider limitations were not checked against a live MongoDB instance in this pass.

## Related Skills

- [repository](../../dotnet-software-architecture/references/repository.md): write-side aggregate repositories and read-side queries
- [ef-core-postgres](ef-core-postgres.md): relational write store
- [event-driven-architecture](../../dotnet-software-architecture/references/event-driven-architecture.md): events feeding read models
- [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md): at-least-once delivery
- [integration-testing](../../dotnet-testing/references/integration-testing.md): container-backed tests

## References

- [MongoDB EF Core provider](https://www.mongodb.com/docs/entity-framework/current/)
- [Feature limitations](https://www.mongodb.com/docs/entity-framework/current/limitations/)
- [Transactions](https://www.mongodb.com/docs/entity-framework/current/fundamentals/transactions/)
- [MongoDB C# driver](https://www.mongodb.com/docs/drivers/csharp/current/)
- [Testcontainers for .NET MongoDB module](https://dotnet.testcontainers.org/modules/mongodb/)
