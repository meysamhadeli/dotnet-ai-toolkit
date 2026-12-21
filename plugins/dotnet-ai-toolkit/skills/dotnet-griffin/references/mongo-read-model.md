| Field | Value |
| --- | --- |
| name | mongo-read-model |
| description | Griffin.Mongo read model: AddMongoDbContext, MongoDbContext conventions, IMongoRepository reads and writes, transactional commands through AddCommand and IMongoUnitOfWork, and known limits such as DeleteRangeAsync deleting one document and RawQuery not implemented. Use when queries are served from MongoDB. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.Mongo, Griffin.Core, Griffin.Web, MongoDB.Driver |
| source | Griffin src/Mongo/README.md, Extensions.cs, IMongoRepository.cs, MongoDbContext.cs |
| verified_with | Griffin source (local checkout); MongoDB.Driver; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Mongo Read Model

## Overview

A read model is shaped for queries, not for writes. Griffin.Mongo provides a context for a MongoDB database, a generic repository for reads and simple writes, and a unit of work for queued writes. The read model is usually filled by projections from events, as covered in [eventstoredb-aggregates](eventstoredb-aggregates.md) and [event-driven-architecture](event-driven-architecture.md). The write side is in [ef-core-write-model](ef-core-write-model.md).

## Quick Reference

| Item | Use |
| --- | --- |
| Registration | `builder.AddMongoDbContext<OrdersMongoContext>()` |
| Configuration | `MongoOptions:ConnectionString` and `MongoOptions:DatabaseName`. The Aspire `mongo` connection overrides it. |
| Context | Derive from `MongoDbContext(IOptions<MongoOptions>)` |
| Conventions | camelCase element (field) names, `IgnoreExtraElementsConvention(true)`, and `ImmutablePocoConvention`, set by `MongoDbContext` |
| Collection name | `GetCollection<T>()` defaults to the lowercase type name, for example `orderview` |
| Entity | Implements `IAggregate<TId>` |
| Repository | `IMongoRepository<TEntity, TId>`: `FindByIdAsync`, `FindOneAsync`, `FindAsync`, `GetAllAsync`, `AddAsync`, `UpdateAsync`, `DeleteAsync`, `DeleteByIdAsync` |
| Transactional writes | `context.AddCommand(...)` queues a write, and `IMongoUnitOfWork<TContext>.CommitAsync` runs the queue |

## Decision Guide

| Situation | Action |
| --- | --- |
| Query needs a shape the write model does not hold | Projection document in Mongo |
| Projection must rebuild after a bug | Replay the events, do not patch the document |
| Query must read the latest write | Read from the write model, or accept eventual consistency and say so |
| Shape of a read document changes | Add a version field and migrate the projection |

## Structure

```
Orders/
  Infrastructure/Mongo/OrdersMongoContext.cs    // MongoDbContext
  ReadModels/OrderView.cs                       // Aggregate<Guid> read model
  Features/GettingOrder/V1/GetOrder.cs          // query handler reads the repository
  Projections/OrderSummaryProjection.cs         // writes the read model
  Projections/PlaceOrderMongo.cs                // internal command that writes one document
```

## Templates

Illustrative template, not sample code.

Context and read model:

```csharp
public sealed class OrdersMongoContext(IOptions<MongoOptions> options) : MongoDbContext(options)
{
}

public sealed record OrderView : Aggregate<Guid>
{
    public string Status { get; set; } = "Pending";
}
```

Registration:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.AddMongoDbContext<OrdersMongoContext>();

var app = builder.Build();
app.Run();
```

Query handler reading through the repository:

```csharp
public sealed class OrderQueries(IMongoRepository<OrderView, Guid> views)
{
    public Task<OrderView?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        views.FindByIdAsync(id, cancellationToken);
}
```

Transactional write. Queued commands run together on commit:

```csharp
public sealed class RecordOrderViewHandler(
    OrdersMongoContext context,
    IMongoUnitOfWork<OrdersMongoContext> unitOfWork)
{
    public async Task Handle(OrderView view, CancellationToken cancellationToken)
    {
        context.AddCommand(() =>
            context.GetCollection<OrderView>().InsertOneAsync(context.Session!, view));

        await unitOfWork.CommitAsync(cancellationToken);
    }
}
```

Appsettings:

```json
{
  "MongoOptions": {
    "ConnectionString": "mongodb://localhost:27017",
    "DatabaseName": "orders"
  }
}
```

Idempotent projection write. Insert on first delivery, replace after:

```csharp
public sealed class UpsertOrderViewHandler(
    OrdersMongoContext context,
    IMongoRepository<OrderView, Guid> views,
    IMongoUnitOfWork<OrdersMongoContext> unitOfWork)
{
    public async Task Handle(OrderView view, CancellationToken cancellationToken)
    {
        var existing = await views.FindByIdAsync(view.Id, cancellationToken);

        if (existing is null)
            await views.AddAsync(view, cancellationToken);
        else
            await views.UpdateAsync(view, cancellationToken);
    }
}
```

Transaction helper on the context. Use it when a command runs several writes through the session:

```csharp
await context.ExecuteTransactionalAsync(async () =>
{
    await context.GetCollection<OrderView>().InsertOneAsync(context.Session!, view);
    await context.GetCollection<OrderSummaryView>().InsertOneAsync(context.Session!, summary);
});
```

Registration with an options configurator. Passing a configurator calls `services.Configure(nameof(MongoOptions), configurator)` and skips `AddValidateOptions` (verified in `Mongo/Extensions.cs`):

```csharp
builder.AddMongoDbContext<OrdersMongoContext>(options =>
    options.DatabaseName = "orders");
```

Serialization that the context sets up (verified in `MongoDbContext.cs`):

| Setting | Effect |
| --- | --- |
| `CamelCaseElementNameConvention` | Field names are camelCase: `Status` is stored as `status` |
| `IgnoreExtraElementsConvention(true)` | Documents with unknown fields deserialize without an error |
| `EnumRepresentationConvention(BsonType.String)` | Enums are stored as strings, not integers |
| `IgnoreIfDefaultConvention(false)` | Default values are written |
| `ImmutablePocoConvention` | Constructor-based documents map without settable properties |
| `GuidSerializer(BsonType.String)` | `Guid` values are stored as strings, in the static constructor |

## Edge Cases

- `GetCollection<T>()` resolves the name as `typeof(T).Name.ToLower(CultureInfo.CurrentCulture)`, so `OrderView` maps to `orderview`. Passing a name overrides it.
- `FindOneAsync` calls `DbSet.Find(predicate).SingleOrDefaultAsync(...)`. A predicate matching more than one document throws (LINQ `Single` semantics), so use `FindAsync` when several can match.
- `FindByIdAsync` is `FindOneAsync(e => e.Id.Equals(id))`, which uses the same `SingleOrDefaultAsync` path.
- `DeleteRangeAsync` is `DeleteOneAsync(e => entities.Any(i => e.Id.Equals(i.Id)))`: one document is removed, whatever the list size (verified in `MongoRepository.cs`).
- `SaveChangesAsync` returns the number of queued commands, not the number of modified documents.
- `SaveChangesAsync` runs all queued commands with `Task.WhenAll`, so their order is not guaranteed. A dependent write belongs inside one command lambda.
- A failed `SaveChangesAsync` aborts the transaction, clears the queue, and rethrows. Queued commands must be added again before a retry.
- `ExecuteTransactionalAsync` starts a session and a transaction, runs the action, commits, and rolls back on an exception. Use it instead of `AddCommand` when the work already talks to the session directly.
- `Dispose` waits while a session is still in a transaction, sleeping for 100 ms at a time.
- `AddMongoDbContext` binds `MongoOptions`, then the `PostConfigure` overwrites `ConnectionString` with `ConnectionStrings:mongo` when that key exists. An Aspire connection wire name overrides the configured value.
- `IMongoRepository<,>` and `IMongoUnitOfWork<>` are transient; the context and `IMongoDbContext` are scoped.
- `RawQuery` exists on the interface and throws `NotImplementedException` (verified in `MongoRepository.cs`).
- `UpdateAsync` is `ReplaceOneAsync` with a default `ReplaceOptions`, so a missing document is not inserted.
- `MongoRepository<TEntity, TId>` constrains `TEntity : class, IAggregate<TId>`. A read view must implement `IAggregate<TId>`, not just be a POCO.
- The repository reads `_context.GetCollection<TEntity>()` in its constructor and keeps the collection. A context swapped later does not change the repository's target.
- `MongoRepository.Dispose` disposes the injected `IMongoDbContext`. A `using` around a transient repository therefore disposes the scoped context shared with the request.
- `MongoDbContext` has a static constructor that registers `GuidSerializer(BsonType.String)` once per process. Calling it again in a test does not change it.
- `RegisterConventions` applies one pack named `conventions` to every type (`_ => true`), so the conventions apply to read views in other namespaces too.
- `AddMongoDbContext` with a `configurator` calls `services.Configure(nameof(MongoOptions), configurator)` and skips `AddValidateOptions<MongoOptions>`, so DataAnnotations validation does not run.
- `AddMongoDbContext` registers the context service, the implementation, and `IMongoDbContext` as three scoped entries; the repository and the unit of work are transient.
- `MongoUnitOfWork.CommitAsync` flushes queued commands through `SaveChangesAsync`. `CommitTransactionAsync` commits an already open session transaction and disposes the session; the two are not interchangeable.
- `RollbackTransactionAsync` on the context aborts the session and neither clears the command queue nor disposes the session differently from begin. A rollback followed by a commit on the same context is not a safe sequence.
- `MongoOptions` also exposes a static `UniqueId` initialized to a new `Guid`. The context does not read it.
- `FindAsync`, `GetAllAsync`, `DeleteAsync`, and `DeleteByIdAsync` return only a task; a zero-document delete is silent.
- `SaveChangesAsync` assigns the session to the `Session` property before starting the transaction, so the context exposes the active session to code that reads it.
- `DeleteAsync(predicate)` and `DeleteByIdAsync` call `DeleteOneAsync`, so a predicate that matches several documents removes one.

## Testing

- Use `TestReadFixture<Program, OrdersMongoContext>` from [testbase-integration-tests](testbase-integration-tests.md) to insert seed documents and run queries against a MongoDB container.
- Test a projection by delivering the same event twice and asserting one document.
- Assert camelCase field names by reading the raw document, not by deserializing into the entity.
- Assert a single-document delete: queue `DeleteOneAsync` for a predicate that matches several documents and check that one row is left.
- Assert an enum is stored as a string by reading the raw `BsonDocument` and checking its value type.
- Assert `Guid` values are stored as strings in the raw document.

### Read-model test

Illustrative test, not sample code. Base class `TestReadBase<TEntryPoint, TRContext>` takes `TestReadFixture<TEntryPoint, TRContext>`.

```csharp
public sealed class OrderViewProjectionTests(TestReadFixture<Program, OrdersMongoContext> fixture, ITestOutputHelper output)
    : TestReadBase<Program, OrdersMongoContext>(fixture, output)
{
    [Fact]
    public async Task Replaying_an_event_keeps_one_document()
    {
        var id = Guid.NewGuid();
        await Fixture.InsertMongoDbContextAsync("orderview", new OrderView { Id = id });

        var count = await Fixture.ExecuteReadContextAsync(db =>
            db.GetCollection<OrderView>().CountDocumentsAsync(v => v.Id == id));

        Assert.Equal(1L, count);
    }
}
```

### Raw document check

Read the `BsonDocument` to assert the stored shape. This catches convention changes that an entity round-trip hides:

```csharp
var document = await Fixture.ExecuteReadContextAsync(db =>
    db.GetCollection<BsonDocument>("orderview").Find(Builders<BsonDocument>.Filter.Eq("_id", id.ToString())).FirstAsync());

Assert.True(document["status"].IsString);
```

### Concurrent-instruction order

Because `SaveChangesAsync` runs commands with `Task.WhenAll`, assert the outcome of the combined result, not the order of writes. When order matters, put both writes in one `AddCommand` lambda.

## Critical Rules

1. Derive the context from `MongoDbContext` and pass `IOptions<MongoOptions>` through.
2. Implement `IAggregate<TId>` on read model entities.
3. Read through `IMongoRepository<TEntity, TId>`. Do not create a driver client in handlers.
4. Use `AddCommand` and `IMongoUnitOfWork<TContext>.CommitAsync` when several writes must commit together.
5. Make projections idempotent. Use the aggregate id as the document id, so a repeated event rewrites the same document.
6. Do not use `DeleteRangeAsync` as a bulk delete. It removes one document. Use a filtered command for bulk removal.
7. Do not call `RawQuery`. It throws `NotImplementedException`.
8. Keep read models flat and query-shaped. Store only what queries need.
9. Seed with `InsertMongoDbContextAsync` using the same collection name the code uses. The default is the lowercase type name.
10. Use `UpdateAsync` only for documents that already exist. It replaces the document and does not upsert.
11. Pass `context.Session` to each driver call inside an `AddCommand` lambda, so the write joins the transaction. Unverified against the driver version.
12. Use `DeleteAsync(predicate)` only when one document is intended. It calls `DeleteOneAsync`.
13. Use `FindAsync` for a predicate that can match several documents. `FindOneAsync` returns a single result.
14. Put dependent writes in one `AddCommand` lambda. The queue runs commands concurrently with `Task.WhenAll`.
15. Re-add queued commands after a failed commit. `SaveChangesAsync` clears the queue on both success and failure.
16. Use the context's `ExecuteTransactionalAsync` when a command writes directly through the session, and `IMongoUnitOfWork.CommitAsync` when it queues with `AddCommand`.
17. Store ids as the Mongo `_id`. An `Aggregate<TId>` id is written to `_id` and `Guid` values are stored as strings.
18. Use the raw document name from `GetCollection<T>()` in seeding and tests: lowercase type name unless a name is passed.

## Anti-Patterns

❌ WRONG: expecting a repository write to join the unit of work.

```csharp
await views.AddAsync(view, ct);      // runs outside the context transaction
await unitOfWork.CommitAsync(ct);    // does not include the add above
```

✅ CORRECT: queue the write with `AddCommand`, then commit.

❌ WRONG: `DeleteRangeAsync` to remove many documents.

```csharp
await views.DeleteRangeAsync(staleViews, ct);  // deletes one document only
```

✅ CORRECT: queue a filtered delete through `AddCommand`, or delete each id in a loop, and assert the result in tests.

❌ WRONG: calling `RawQuery` for a complex query.

✅ CORRECT: `FindAsync` with a filter, or a dedicated read model that stores the answer.

❌ WRONG: a projection that inserts a new document on every event.

✅ CORRECT: use the aggregate id as the key, and replace or update the existing document.

❌ WRONG: `UpdateAsync` to create a document. No document exists yet, so nothing is written.

```csharp
await views.UpdateAsync(new OrderView { Id = id }, ct);
```

✅ CORRECT: `AddAsync` for the first write, then `UpdateAsync` for later writes.

❌ WRONG: `DeleteAsync` with a predicate to remove many documents. It removes one matching document.

```csharp
await views.DeleteAsync(v => v.Status == "Stale", ct);
```

✅ CORRECT: `context.AddCommand(() => context.GetCollection<OrderView>().DeleteManyAsync(v => v.Status == "Stale"));` then `CommitAsync`. `DeleteManyAsync` is a driver method, unverified in this repo.

❌ WRONG: two collection names for one type.

```csharp
context.GetCollection<OrderView>("OrderView");
context.GetCollection<OrderView>();  // resolves to "orderview"
```

✅ CORRECT: use the default name everywhere, or pass the same name to every call.

❌ WRONG: `FindOneAsync` for a predicate that can match several documents.

```csharp
var view = await views.FindOneAsync(v => v.Status == "Pending", ct);
```

✅ CORRECT: `FindAsync(v => v.Status == "Pending", ct)` and handle the list.

❌ WRONG: `FindOneAsync` with a predicate that matches several documents.

```csharp
var view = await views.FindOneAsync(v => v.CustomerId == id, ct);  // SingleOrDefault throws on 2+ matches
```

✅ CORRECT: `FindAsync(v => v.CustomerId == id, ct)` and decide how to use the list.

❌ WRONG: hanging both writes from a commit on order.

```csharp
context.AddCommand(() => collection.InsertOneAsync(context.Session!, view));
context.AddCommand(() => collection2.InsertOneAsync(context.Session!, summary));  // runs concurrently with the insert
```

✅ CORRECT: one command lambda that awaits both writes in order.

❌ WRONG: expecting a `Guid` id to be stored as a binary UUID.

✅ CORRECT: expect a string `_id`, because `GuidSerializer(BsonType.String)` is registered when the context type loads.

❌ WRONG: a context helper named `RollbackTransactionAsync` on `MongoDbContext`.

✅ CORRECT: `context.RollbackTransaction(ct)` on the context, or `IMongoUnitOfWork<TContext>.RollbackTransactionAsync(ct)`.

## Agent Gotchas

- Repository methods write straight to the collection. Only `AddCommand` joins the context's queued unit of work.
- `DeleteRangeAsync` calls `DeleteOneAsync` with a predicate, so it deletes one document (verified in `MongoRepository.cs`). Its name suggests a range.
- `RawQuery` is not implemented. Calling it throws `NotImplementedException`.
- `MongoDbContext` applies `CamelCaseElementNameConvention`, which changes field names only. Constructor mapping under `ImmutablePocoConvention` is unverified.
- `UpdateAsync` calls `ReplaceOneAsync` with default `ReplaceOptions`, so it does not upsert (verified).
- Members are declared in `IRepository.cs`, which `IMongoRepository<TEntity, TId>` extends (verified).
- `GetCollection<T>()` defaults to the lowercase type name, for example `orderview` (verified in `MongoDbContext.cs`).
- `SaveChangesAsync` starts all queued commands with `Task.WhenAll`. Their order is not guaranteed, so dependent writes belong in one command.
- On a failed commit, `SaveChangesAsync` aborts the transaction, clears the queue, and rethrows. Queue the commands again before a retry.
- A projection's `UpdateAsync` on a missing id is a silent no-op. Add the document with `AddAsync` first.
- `FindOneAsync` throws when a predicate matches more than one document because it uses `SingleOrDefaultAsync`.
- `SaveChangesAsync` returns the number of queued commands, not documents changed; do not use it as a change count.
- `SaveChangesAsync` clears the queue when it succeeds and when it throws. A retry needs the `AddCommand` calls again.
- Enums are stored as strings, and `Guid` as strings. A hand-written BSON filter or raw document read must use those types.
- `MongoDbContext.Dispose` sleeps until an open transaction ends, so an abandoned session blocks disposal.
- The context registers `IMongoDbContext` behind the typed context; resolving `IMongoDbContext` returns the same scoped instance.
- `ConnectionStrings:mongo` overrides `MongoOptions:ConnectionString` when set, so in a test host the Aspire connection name wins.

## Prerequisites

- MongoDB reachable through `MongoOptions` or the `mongo` Aspire connection
- A replica set for multi-document transactions, since `SaveChangesAsync` and `ExecuteTransactionalAsync` open a transaction
- Griffin.Mongo referenced
- Read model types that implement `IAggregate<TId>`

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin with a MongoDB read side.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/Mongo/README.md` (registration, context, repository, unit of work, limitations)
- Griffin `src/Mongo/IMongoRepository.cs` (repository members)
- Griffin `src/Mongo/MongoDbContext.cs` (conventions and command queue)
- MongoDB C# driver documentation: https://www.mongodb.com/docs/drivers/csharp/current/

## Related Skills

- [eventstoredb-aggregates](eventstoredb-aggregates.md)
- [event-driven-architecture](event-driven-architecture.md)
- [caching-behaviors](caching-behaviors.md)
- [../../dotnet-api/references/ef-core-mongo.md](../../dotnet-api/references/ef-core-mongo.md)

## Additional Links

- [MongoDB C# driver](https://www.mongodb.com/docs/drivers/csharp/current/)
