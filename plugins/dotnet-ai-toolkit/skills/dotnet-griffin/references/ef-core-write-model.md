| Field | Value |
| --- | --- |
| name | ef-core-write-model |
| description | Griffin.EFCore write model on PostgreSQL: AppDbContextBase, AddCustomDbContext and UseMigration, EfTxBehavior transactions with domain event dispatch, soft delete filter, snake_case naming, seeding with IDataSeeder, and concurrency handling. Use when a service stores its write model in EF Core. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.EFCore, Griffin.Core, Griffin.Polly, Griffin.Web, MediatR |
| source | Griffin src/EFCore/README.md |
| verified_with | Griffin source (local checkout); MediatR; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# EF Core Write Model

## Overview

The write model is the set of tables a command changes. Griffin.EFCore gives each service one `DbContext` derived from `AppDbContextBase`. The context connects to PostgreSQL, applies migrations and seeders at startup, and handles concurrency. `EfTxBehavior` wraps each MediatR request in a transaction and dispatches domain events before saving. Event dispatch is covered in [domain-events-and-mapping](domain-events-and-mapping.md). Aggregate shape is in [ddd-aggregates-and-value-objects](ddd-aggregates-and-value-objects.md). For the event-sourced alternative, see [eventstoredb-aggregates](eventstoredb-aggregates.md).

## Quick Reference

| Item | Use |
| --- | --- |
| Context base | `AppDbContextBase(options, currentUser, logger)` |
| Registration | `builder.AddCustomDbContext<OrdersDbContext>("orders")` |
| Connection string | `ConnectionStrings` section, name converted to kebab-case. Falls back to `PostgresOptions:ConnectionString`. |
| Startup | `app.UseMigration<OrdersDbContext>()` once per process |
| Transactions | `EfTxBehavior<,>` via `cfg.AddOpenBehavior(typeof(EfTxBehavior<,>))` |
| Soft delete | `builder.FilterSoftDeletedProperties()` adds `!IsDeleted` to entities that implement `IEntity` |
| Naming | `builder.ToSnakeCaseTables()` renames tables, columns, and keys |
| Seeding | `IDataSeeder.SeedAllAsync`, run by `ISeedManager`, skipped in `test` |
| Test seeding | `ITestDataSeeder` with `ExecuteTestSeedAsync` |
| Concurrency | `DbUpdateConcurrencyException` refreshes the database values, then rethrows when the row was deleted |

## Decision Guide

| Situation | Action |
| --- | --- |
| Write path loads and changes an aggregate | Track the entity, and let `EfTxBehavior` save |
| Read path returns data only | `AsNoTracking()` |
| Concurrent edits are possible | Use a concurrency token and map the conflict to 409 |
| Schema must match the model at startup | `UseMigration<T>` in the composed host |
| Several databases in one service | One `AddCustomDbContext<T>` per context, each with its own name |

## Structure

```
Orders/
  Infrastructure/Persistence/OrdersDbContext.cs     // AppDbContextBase, model mappings
  Infrastructure/Persistence/Seeders/*.cs           // IDataSeeder and ITestDataSeeder
  Infrastructure/Persistence/Migrations/*.cs        // EF Core migrations
  Models/Order.cs                                   // aggregate, IAggregate
  Program.cs                                        // AddCustomDbContext, UseMigration
```

## Templates

Illustrative template, not sample code.

Context:

```csharp
public sealed class OrdersDbContext(
    DbContextOptions<OrdersDbContext> options,
    ICurrentUserProvider currentUser,
    ILogger<AppDbContextBase> logger)
    : AppDbContextBase(options, currentUser, logger)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.FilterSoftDeletedProperties();
        builder.ToSnakeCaseTables();
    }
}
```

Startup:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.AddCustomDbContext<OrdersDbContext>("orders");

builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<OrdersDbContext>();
    cfg.AddOpenBehavior(typeof(EfTxBehavior<,>));
});

var app = builder.Build();

app.UseMigration<OrdersDbContext>();
app.Run();
```

Handler. It changes tracked entities. The behavior saves them and dispatches events:

```csharp
public sealed record ShipOrder(Guid OrderId) : IRequest;

public sealed class ShipOrderHandler(OrdersDbContext db) : IRequestHandler<ShipOrder>
{
    public async Task Handle(ShipOrder request, CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([request.OrderId], cancellationToken)
            ?? throw new NotFoundException($"Order {request.OrderId} was not found.");

        order.Ship();
    }
}
```

Seeder. `SeedAllAsync` must be idempotent because it runs on every start:

```csharp
public sealed class ItemSeeder(OrdersDbContext db) : IDataSeeder
{
    public async Task SeedAllAsync()
    {
        if (await db.Items.AnyAsync())
        {
            return;
        }

        db.Items.Add(new Item("Standard", "SKU-001"));
        await db.SaveChangesAsync();
    }
}
```

Model configuration for optimistic concurrency. `Version` is on every `IEntity`, but Griffin does not configure it as a concurrency token (verified in `AppDbContextBase.cs`):

```csharp
protected override void OnModelCreating(ModelBuilder builder)
{
    base.OnModelCreating(builder);

    builder.Entity<Order>()
        .Property(o => o.Version)
        .IsConcurrencyToken();

    builder.FilterSoftDeletedProperties();
    builder.ToSnakeCaseTables();
}
```

Manual transaction for an operation that saves more than once. `EfTxBehavior` saves once at the end of the request, so use the context helpers when a handler needs explicit boundaries:

```csharp
public sealed class RebuildLedgerHandler(OrdersDbContext db) : IRequestHandler<RebuildLedger>
{
    public async Task Handle(RebuildLedger request, CancellationToken cancellationToken)
    {
        await db.BeginTransactionAsync(cancellationToken);  // ReadCommitted, no-op when a transaction is open

        try
        {
            // work that saves in several steps
            await db.CommitTransactionAsync(cancellationToken);  // SaveChanges then commit, rolls back on error
        }
        catch
        {
            await db.RollbackTransactionAsync(cancellationToken);
            throw;
        }
    }
}
```

`ExecuteTransactionalAsync` is the other context helper. It runs `SaveChangesAsync` inside an execution strategy and a transaction:

```csharp
await db.ExecuteTransactionalAsync(cancellationToken);
```

Test seeder. `ITestDataSeeder` runs through `TestFixture` setup, while `IDataSeeder` is skipped in the `test` environment:

```csharp
public sealed class OrderTestSeeder(OrdersDbContext db) : ITestDataSeeder
{
    public async Task SeedAllAsync()
    {
        db.Customers.Add(new Customer(Guid.NewGuid(), "Test Customer"));
        await db.SaveChangesAsync();
    }
}
```

## Edge Cases

- A tracked `IAggregate` that is removed during `SaveChangesAsync` becomes a soft delete: `OnBeforeSaving` sets `EntityState.Modified`, `IsDeleted = true`, `LastModifiedBy`, `LastModified`, and increments `Version` (verified in `AppDbContextBase.cs`).
- `OnBeforeSaving` iterates `ChangeTracker.Entries<IAggregate>()`. An entity that implements only `IEntity` gets the soft-delete query filter but no audit fields or version increment.
- `FilterSoftDeletedProperties` adds `!IsDeleted` to types assignable to `IEntity`. An `IAggregate` is an `IEntity`, so soft-deleted aggregates are hidden by default.
- `GetDomainEvents()` reads every tracked `IAggregate` and clears its events. `EfTxBehavior` calls it after `next()`, dispatches the events, saves with `RetryOnFailure`, and completes the scope. With no events, it returns the response without saving or completing the scope.
- `NormalizeDateTimeProperties` converts `DateTime` and `DateTime?` properties to `DateTimeKind.Unspecified` through a value converter. Store UTC and convert explicitly when you read values.
- `AddCustomDbContext` resolves the connection string with `GetConnectionString(connectionName.Kebaberize())`, so `"OrdersDb"` looks for `ConnectionStrings:OrdersDb`.Kebaberize() → `orders-db`. The fallback is `PostgresOptions:ConnectionString`.
- An empty connection string throws `ArgumentException` when the context is first resolved, not during `AddCustomDbContext`.
- `UseMigration<TContext>` applies only pending migrations, logs the count, and then runs `ISeedManager.ExecuteSeedAsync()`, which skips the `test` environment.
- `DesignTimeDbContextFactoryBase` reads `ConnectionStrings:DefaultConnection` and calls `UseSqlServer`. On PostgreSQL, write your own factory that calls `UseNpgsql`.
- `AddCustomDbContext` suppresses `RelationalEventId.PendingModelChangesWarning` and sets the process-wide `Npgsql.EnableLegacyTimestampBehavior` switch.
- On a `DbUpdateConcurrencyException`, the retry calls `base.SaveChangesAsync` directly, so `OnBeforeSaving` does not run a second time and `Version` is bumped once.
- When the row was deleted by another user (`GetDatabaseValuesAsync` returns null), the original exception is rethrown for a 409 mapping.

## Testing

- Use `TestWriteFixture<Program, OrdersDbContext>` from [testbase-integration-tests](testbase-integration-tests.md) to run handlers against a real PostgreSQL container.
- Assert soft delete by querying with `IgnoreQueryFilters()` and checking `IsDeleted`.
- Assert snake_case by reading table names from the model, not from strings in the test.
- Test concurrency with two contexts that load the same row, then save both. The second save should follow the refresh-and-save path, and throw only when the row was deleted.
- Arrange rows with `Fixture.InsertAsync` and assert with `Fixture.ExecuteDbContextAsync`, both on the `TestWriteFixture` used by `TestWriteBase<TEntryPoint, TWContext>`.
- Seed reference data with `ITestDataSeeder`. `IDataSeeder` is skipped in the `test` environment.

### Soft delete and audit fields

```csharp
await Fixture.ExecuteDbContextAsync(async db =>
{
    var order = await db.Orders.FirstAsync();
    db.Orders.Remove(order);
    await db.SaveChangesAsync();

    var stored = await db.Orders.IgnoreQueryFilters().FirstAsync(o => o.Id == order.Id);
    Assert.True(stored.IsDeleted);
    Assert.Equal(1, stored.Version);
    Assert.NotNull(stored.LastModified);
});
```

Assert the audit fields after an update too: `LastModified` is set, `CreatedAt` stays, and `Version` increments.

### Concurrency retry

Force a stale version in the same context, then save. The context refreshes the original values and saves once:

```csharp
await Fixture.ExecuteDbContextAsync(async db =>
{
    var order = await db.Orders.FirstAsync();
    await db.Database.ExecuteSqlRawAsync(
        "UPDATE orders SET version = version + 1 WHERE id = {0}", order.Id);

    order.Ship();
    await db.SaveChangesAsync();  // concurrency token mismatch, then refresh and retry
});
```

### Seeding

- On a fresh fixture, assert that `IDataSeeder` rows are absent, since `SeedManager` skips the `test` environment.
- Assert that `ITestDataSeeder` rows are present after `InitializeAsync`.

## Critical Rules

1. Derive the context from `AppDbContextBase` and pass the three constructor arguments through.
2. Register `EfTxBehavior<,>` with `AddOpenBehavior`. Do not open transactions in handlers.
3. Call `UseMigration<TContext>` once at startup, not per request.
4. Make every `IDataSeeder.SeedAllAsync` idempotent. It runs on every start that is not `test`.
5. Apply `FilterSoftDeletedProperties` and `ToSnakeCaseTables` in `OnModelCreating` after `base.OnModelCreating`.
6. Raise a domain event whenever a command must commit. See the transaction rule below.
7. Keep the connection name in `ConnectionStrings`, and treat its kebab-case form as the key.
8. Use the same EF Core model for production and tests. Do not add test-only mappings to the production context.
9. Keep write-path aggregates tracked. `GetDomainEvents` reads only tracked `IAggregate` entries, so an untracked aggregate raises nothing.
10. Do not use `AsNoTracking()` on a write-path query. An untracked entity is never saved or dispatched.
11. Do not call `GetDomainEvents()` from a handler. It clears the events of the aggregates it returns.
12. Expect one refresh-and-save retry on `DbUpdateConcurrencyException`. A second conflict propagates to the caller.
13. Do not add a retry around `SaveChangesAsync` in a handler. `EfTxBehavior` already wraps the save in `RetryOnFailure`.
14. Treat a remove on a tracked `IAggregate` as a soft delete. Use `ExecuteDeleteAsync` when a hard delete is the requirement.
15. Configure `Version` as a concurrency token in the model if you depend on the concurrency check. Griffin increments the column but does not map it as a token.
16. Derive auditable classes from `Aggregate<TId>` or `Entity<TId>`. `OnBeforeSaving` writes audit fields only for `IAggregate` entries.
17. Use `IgnoreQueryFilters()` only in administration or test queries. Feature queries should see live rows only.
18. Override the design-time factory for PostgreSQL. The base factory reads `ConnectionStrings:DefaultConnection` and uses SQL Server.
19. Run `UseMigration<TContext>` from one deployment step when several replicas start at once.
20. Keep `PostgresOptions:ConnectionString` or the named kebab-case connection string present in every environment. An empty value fails at first resolution.

## Anti-Patterns

❌ WRONG: manual transaction in the handler, next to the behavior.

```csharp
using var tx = await db.Database.BeginTransactionAsync(); // conflicts with EfTxBehavior
```

✅ CORRECT: let `EfTxBehavior` own the transaction, and call `SaveChanges` through the pipeline.

❌ WRONG: `UseMigration` per request or in a background task.

✅ CORRECT: call it once in `Program`, before `app.Run()`.

❌ WRONG: a seeder that inserts the same rows on every start.

✅ CORRECT: check for existing rows first, as in the template.

❌ WRONG: a command that changes data and raises no event, and relies on the behavior to commit.

✅ CORRECT: raise an event, or commit explicitly through the manual transaction methods on `AppDbContextBase`.

❌ WRONG: `FilterSoftDeletedProperties` set without `base.OnModelCreating`.

✅ CORRECT: call `base.OnModelCreating(builder)` first.

❌ WRONG: `AsNoTracking()` on a query that a command then changes.

```csharp
var order = await db.Orders.AsNoTracking().FirstAsync(o => o.Id == id, ct);
order.Ship(); // untracked: no save and no events
```

✅ CORRECT: load the aggregate with tracking, and let `EfTxBehavior` save it.

❌ WRONG: calling `GetDomainEvents()` in a handler.

```csharp
var events = db.GetDomainEvents(); // clears the aggregates' events before the behavior dispatches
```

✅ CORRECT: leave dispatch to `EfTxBehavior`.

❌ WRONG: catching `DbUpdateConcurrencyException` in a handler to retry the command. The context already refreshes the original values and saves once.

```csharp
catch (DbUpdateConcurrencyException) { await RetryCommand(); }
```

✅ CORRECT: let the exception reach the `ProblemDetails` mapping, which handles `DbUpdateConcurrencyException`.

❌ WRONG: a write-path class that implements `IEntity` but not `IAggregate`, expecting its events to dispatch. `GetDomainEvents` reads only `IAggregate` entries.

✅ CORRECT: derive from `Aggregate<TId>` for any class that raises domain events.

❌ WRONG: expecting `Remove` to issue a `DELETE`.

```csharp
db.Orders.Remove(order);  // becomes UPDATE with is_deleted = true
```

✅ CORRECT: `await db.Orders.Where(o => o.Id == id).ExecuteDeleteAsync(ct);` for a hard delete.

❌ WRONG: a `Version` column that is never mapped as a concurrency token, expecting conflicts to throw.

```csharp
// no IsConcurrencyToken(): the version column is just a number
```

✅ CORRECT: `builder.Entity<Order>().Property(o => o.Version).IsConcurrencyToken();`.

❌ WRONG: audit fields on a class that implements `IEntity` only.

```csharp
public sealed class LineItem : IEntity { /* no audit fields written */ }
```

✅ CORRECT: derive from `Entity<Guid>` or map the audit columns with your own `SaveChangesAsync` override.

❌ WRONG: `IgnoreQueryFilters()` in a feature query.

```csharp
var orders = await db.Orders.IgnoreQueryFilters().ToListAsync(ct);  // returns deleted rows
```

✅ CORRECT: use it in admin or test code only.

❌ WRONG: relying on `DesignTimeDbContextFactoryBase` for PostgreSQL migrations.

✅ CORRECT: a factory that calls `UseNpgsql` with your connection string.

## Agent Gotchas

- `EfTxBehavior` runs `SaveChangesAsync` and `scope.Complete()` only when the context holds domain events. A command that changes data and raises none is not saved by the behavior, and its `TransactionScope` rolls back on dispose.
- The behavior dispatches domain events before the final save. Do not describe the dispatch as running after commit.
- `AddCustomDbContext` sets the global Npgsql switch `Npgsql.EnableLegacyTimestampBehavior`. Set it once per process, and check other Npgsql usage in the same process.
- The design-time factory in this package targets SQL Server, so `dotnet ef` commands need an override. Verify this in your environment before you run migrations.
- `UseMigration` blocks and runs on every instance that starts. Run migrations from one deployment step when the service has several replicas.
- `IDataSeeder` runs in every environment except `test`. Use `ITestDataSeeder` for test-only data.
- Concurrency handling refreshes the original values and saves once more. A second conflict propagates. Let `ProblemDetails` map the final exception to 409.
- `GetDomainEvents` reads only `IAggregate` entries in the change tracker. An entity that does not implement `IAggregate` never dispatches events.
- `EfTxBehavior` wraps `SaveChangesAsync` in `RetryOnFailure` from Griffin.Polly. Do not add a second retry in handlers.
- `TestBase` sets the host environment to `test`, so `IDataSeeder` never runs in tests. `TestBase` seeds through `ITestDataSeeder` on fixture setup.
- `OnBeforeSaving` runs for tracked `IAggregate` entries only, so a class that is an `IEntity` and not an `IAggregate` has no audit values and no version increment.
- Removing an `IAggregate` converts it to `EntityState.Modified` with `IsDeleted = true`. A query without `IgnoreQueryFilters()` hides it.
- `DateTime` properties are normalized to `DateTimeKind.Unspecified`. Convert UTC explicitly on read and write.
- `UseMigration` migrates only when migrations are pending, then always seeds. A failed seeder fails startup.
- `BeginTransactionAsync` is a no-op when a transaction is already open on the context. `CommitTransactionAsync` saves before it commits and rolls back on failure.
- The `test` environment skips `IDataSeeder` but still runs `ITestDataSeeder`; the test seeding hook runs in `InitializeAsync`.
- The pending model changes warning is suppressed by `AddCustomDbContext`, so a model change without a migration reaches runtime instead of a warning.

## Prerequisites

- PostgreSQL reachable through `ConnectionStrings` or `PostgresOptions`
- Griffin.EFCore referenced, plus Griffin.Polly for `RetryOnFailure`
- `ICurrentUserProvider` registered (see [jwt-scopes-and-auth](jwt-scopes-and-auth.md))
- `EfTxBehavior` registered, and an `IEventDispatcher` available for domain event dispatch
- A design-time factory that uses `UseNpgsql` if you run `dotnet ef` against PostgreSQL

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/EFCore/README.md` (context, registration, behavior, seeding, concurrency, limitations)
- Microsoft EF Core documentation: https://learn.microsoft.com/ef/core/

## Related Skills

- [domain-events-and-mapping](domain-events-and-mapping.md)
- [ddd-aggregates-and-value-objects](ddd-aggregates-and-value-objects.md)
- [cqrs-pipeline-behaviors](cqrs-pipeline-behaviors.md)
- [problem-details-errors](problem-details-errors.md)
- [../../dotnet-csharp/references/records.md](../../dotnet-csharp/references/records.md)

## Additional Links

- [EF Core documentation](https://learn.microsoft.com/ef/core/)
- [Npgsql EF Core provider](https://www.npgsql.org/efcore/)
