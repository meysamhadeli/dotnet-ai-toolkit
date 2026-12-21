| Field | Value |
| --- | --- |
| name | dotnet-ef-core-postgres |
| description | EF Core 10+ with PostgreSQL (Npgsql) as the write-side store: per-service DbContext, IEntityTypeConfiguration mappings, snake_case naming, named soft-delete query filter, xmin optimistic concurrency, JSON complex types, ExecuteUpdate, compiled and split queries, SaveChanges interceptors, NpgsqlDataSource, retries, context pooling, migration bundles, and Testcontainers tests. Use when building or reviewing PostgreSQL persistence in a .NET service. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Npgsql.EntityFrameworkCore.PostgreSQL (EF Core 10+), EFCore.NamingConventions, Microsoft.EntityFrameworkCore.Design, Testcontainers.PostgreSql (tests) |
| source | Microsoft Learn "What's New in EF Core 10"; Npgsql EF Core provider docs; EFCore.NamingConventions; Milan Jovanovic on xmin and NpgsqlDataSource; paraphrased guidance |
| verified_with | Microsoft.EntityFrameworkCore 10.0.16; Npgsql.EntityFrameworkCore.PostgreSQL 10.0.4; EFCore.NamingConventions 10.0.1; .NET SDK 10.0.103 |
| last_verified | 2026-12-21 |
| verification_status | verified |

# PostgreSQL EF Core Persistence

## Overview

EF Core with the Npgsql provider is the relational write-side store. Each service owns one `DbContext` and one database, maps entities with `IEntityTypeConfiguration<T>`, and applies its own migrations. Reads that need speed or document shape go to a separate read store (see [ef-core-mongo](ef-core-mongo.md)).

### Version Compatibility

See [version-aware workflow](../../../version-awareness.md) before changing persistence packages. Keep the project's EF Core and Npgsql provider versions aligned (the provider major must match the EF Core major). The templates here were verified against EF Core 10.0.16 with Npgsql 10.0.4 and EFCore.NamingConventions 10.0.1; NuGet listed EF Core 11.0.1 and Npgsql 11.0.0 as latest stable on 2026-12-21. Named query filters and the conditional `ExecuteUpdate` lambda are EF Core 10+ APIs; do not use them in an EF Core 8 or 9 project.

What this skill gives you:

- Mappings in one configuration class per entity, not in the context.
- Snake_case names so SQL needs no quoting.
- Soft delete through a named query filter that can be bypassed alone.
- Optimistic concurrency with PostgreSQL's `xmin`, with no extra column.
- Structured values in `jsonb` through complex types, with bulk updates.
- Transient-failure retries, pooling, and migrations that deploy safely.

## Quick Reference

| Concern | Choice | Why |
| --- | --- | --- |
| Mapping | `IEntityTypeConfiguration<T>` + `ApplyConfigurationsFromAssembly` | Short `OnModelCreating` |
| Naming | `UseSnakeCaseNamingConvention()` (EFCore.NamingConventions) | Unquoted lower-case identifiers |
| Soft delete | Named filter `HasQueryFilter("SoftDelete", ...)` | `IgnoreQueryFilters(["SoftDelete"])` keeps tenant filters on |
| Concurrency | `uint` property, `IsRowVersion()` mapped to `xmin` | No schema cost; detects lost updates |
| Structured value | `ComplexProperty(...).ToJson()` | `jsonb`, queryable, bulk-updatable |
| Single-field bulk change | `ExecuteUpdateAsync` | One statement, no loading |
| Hot read path | `EF.CompileAsyncQuery` | Skips repeated query compilation |
| Graph with several collections | `AsSplitQuery()` | Avoids cartesian explosion |
| Audit fields | `SaveChangesInterceptor` + `TimeProvider` | One place, testable clock |
| Connections | `NpgsqlDataSource` from DI | One pool, one config |
| Transient faults | `EnableRetryOnFailure` | Retries deadlocks and dropped connections |
| Deployment | `dotnet ef migrations bundle` | No SDK needed in the pipeline |
| Tests | Real PostgreSQL via Testcontainers | In-memory provider hides relational behavior |

## Structure

```
src/Orders/Infrastructure/Persistence/
├── OrdersDbContext.cs
├── OrdersDbContextFactory.cs          // design-time only
├── PersistenceExtensions.cs           // DI registration
├── SoftDelete.cs                      // ISoftDelete + filter helper
├── AuditInterceptor.cs                // timestamps and soft delete
├── Configurations/
│   └── OrderConfiguration.cs
├── Queries/
│   └── CompiledOrderQueries.cs
└── Migrations/
```

## Entity

```csharp
public sealed class Order : ISoftDelete
{
    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public string CustomerId { get; private set; } = string.Empty;
    public OrderStatus Status { get; private set; }
    public decimal Total { get; private set; }
    public ShippingAddress Shipping { get; private set; } = new("", "", "");
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public bool IsDeleted { get; private set; }
    public DateTimeOffset? DeletedAt { get; private set; }
    public uint Version { get; private set; }               // maps to xmin
    public List<OrderLine> Lines { get; private set; } = [];

    public static Order Place(string customerId, ShippingAddress shipping) =>
        new() { CustomerId = customerId, Shipping = shipping, Status = OrderStatus.Placed };

    public void Confirm() => Status = OrderStatus.Confirmed;
    public void Cancel() => Status = OrderStatus.Cancelled;

    public void SoftDelete(DateTimeOffset now) => (IsDeleted, DeletedAt) = (true, now);
}

public enum OrderStatus { Placed, Confirmed, Shipped, Cancelled }
public sealed record ShippingAddress(string Street, string City, string PostalCode);
public sealed class OrderLine { public Guid Id { get; set; } public string ProductId { get; set; } = ""; public int Quantity { get; set; } }
```

## DbContext and Configuration

```csharp
public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrdersDbContext).Assembly);
}

public interface ISoftDelete
{
    bool IsDeleted { get; }
    DateTimeOffset? DeletedAt { get; }
    void SoftDelete(DateTimeOffset now);
}

public static class SoftDeleteExtensions
{
    public const string FilterName = "SoftDelete";

    // EF Core 10 named query filter: can be ignored without disabling other filters.
    public static EntityTypeBuilder<T> HasSoftDeleteFilter<T>(this EntityTypeBuilder<T> builder)
        where T : class, ISoftDelete =>
        builder.HasQueryFilter(FilterName, e => !e.IsDeleted);
}

public sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("orders");
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();                 // generated in the domain
        builder.Property(o => o.CustomerId).HasMaxLength(64).IsRequired();
        builder.Property(o => o.Status).HasConversion<string>().HasMaxLength(32);
        builder.Property(o => o.Total).HasPrecision(18, 2);

        // Optimistic concurrency on the xmin system column. The explicit column name matters
        // when a naming convention is active, otherwise a real "version" column is created.
        builder.Property(o => o.Version)
            .HasColumnName("xmin").HasColumnType("xid").IsRowVersion();

        builder.ComplexProperty(o => o.Shipping, p => p.ToJson());          // jsonb column
        builder.OwnsMany(o => o.Lines, l =>
        {
            l.ToTable("order_lines");
            l.WithOwner().HasForeignKey("order_id");
            l.HasKey(x => x.Id);
            l.Property(x => x.ProductId).HasMaxLength(64);
        });

        builder.HasSoftDeleteFilter();
        builder.HasIndex(o => new { o.CustomerId, o.CreatedAt });
    }
}
```

Notes:

- The `uint` row version replaces the older `UseXminAsConcurrencyToken()` helper, which was removed from the provider. Use the standard EF API.
- Store enums as strings for readable data and safe reordering. Use PostgreSQL native enums only when you accept the extra data-source mapping.
- `timestamptz` columns require UTC `DateTimeOffset` values with a zero offset. Take time from `TimeProvider`, not from local clocks.

## Registration

One `NpgsqlDataSource` per connection string gives one pool. Register it once and hand it to EF Core.

```csharp
public static class PersistenceExtensions
{
    public static IServiceCollection AddOrdersPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Database")
            ?? throw new InvalidOperationException("ConnectionStrings:Database is not configured.");

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(_ => new NpgsqlDataSourceBuilder(connectionString).Build());
        services.AddSingleton<AuditInterceptor>();

        // Pooling reuses context instances: the context must hold no per-request state.
        services.AddDbContextPool<OrdersDbContext>((sp, options) => options
            .UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>(), npgsql => npgsql
                .EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(5), errorCodesToAdd: null)
                .MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(sp.GetRequiredService<AuditInterceptor>()));

        return services;
    }
}
```

With `EnableRetryOnFailure`, a user-started transaction must run inside the execution strategy, or EF throws because it cannot replay it:

```csharp
var strategy = db.Database.CreateExecutionStrategy();
await strategy.ExecuteAsync(async () =>
{
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    // ... several SaveChanges or ExecuteUpdate calls ...
    await tx.CommitAsync(ct);
});
```

Query splitting can be made the default per context with `npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)`, or applied per query with `AsSplitQuery()`.

## SaveChanges Interceptor

Timestamps and soft delete are cross-cutting. Put them in one interceptor.

```csharp
public sealed class AuditInterceptor(TimeProvider clock) : SaveChangesInterceptor
{
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        if (eventData.Context is { } context) Apply(context);
        return ValueTask.FromResult(result);
    }

    private void Apply(DbContext context)
    {
        var now = clock.GetUtcNow();

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry is { Entity: Order order })
            {
                if (entry.State == EntityState.Added) order.CreatedAt = now;
                if (entry.State is EntityState.Added or EntityState.Modified) order.UpdatedAt = now;
            }

            if (entry is { State: EntityState.Deleted, Entity: ISoftDelete softDelete })
            {
                softDelete.SoftDelete(now);
                entry.State = EntityState.Modified;      // UPDATE instead of DELETE
            }
        }
    }
}
```

`ExecuteDeleteAsync` and `ExecuteUpdateAsync` do not go through the change tracker, so interceptors and the soft-delete conversion do not run for them.

## Queries

### Reads

```csharp
// Projection, no tracking, cancellation honored.
var rows = await db.Orders
    .AsNoTracking()
    .Where(o => o.CustomerId == customerId)
    .OrderByDescending(o => o.CreatedAt)
    .Select(o => new OrderRow(o.Id, o.Status, o.Total, o.CreatedAt))
    .Take(50)
    .ToListAsync(ct);

// Admin view: bypass only the soft-delete filter. Other named filters (for example tenant) stay on.
var withDeleted = await db.Orders.IgnoreQueryFilters([SoftDeleteExtensions.FilterName]).ToListAsync(ct);

// JSON property predicate translates to a jsonb operator.
var london = await db.Orders.Where(o => o.Shipping.City == "London").ToListAsync(ct);
```

### Compiled queries for hot paths

```csharp
public static class CompiledOrderQueries
{
    public static readonly Func<OrdersDbContext, Guid, CancellationToken, Task<Order?>> ById =
        EF.CompileAsyncQuery((OrdersDbContext db, Guid id) =>
            db.Orders.Include(o => o.Lines).FirstOrDefault(o => o.Id == id));
}

var order = await CompiledOrderQueries.ById(db, id, ct);
```

Measure first. Compilation caching already helps most queries; compiled queries pay off on very hot, stable shapes.

### Bulk changes without loading

```csharp
// EF Core 10: regular lambda body, so conditional setters are possible.
await db.Orders
    .Where(o => o.Status == OrderStatus.Placed && o.CreatedAt < cutoff)
    .ExecuteUpdateAsync(s =>
    {
        s.SetProperty(o => o.Status, OrderStatus.Cancelled);
        if (stampTime) s.SetProperty(o => o.UpdatedAt, clock.GetUtcNow());
    }, ct);

// Update one key inside the jsonb column. Requires a complex type, not an owned entity.
await db.Orders
    .Where(o => o.Id == id)
    .ExecuteUpdateAsync(s => s.SetProperty(o => o.Shipping.City, "Paris"), ct);
```

Both run immediately and skip change tracking, interceptors, and concurrency tokens. Tracked entities you already loaded do not see the change.

## Concurrency

```csharp
try
{
    order.Confirm();
    await db.SaveChangesAsync(ct);
}
catch (DbUpdateConcurrencyException)
{
    // Another transaction changed the row since it was read: reload and retry, or return 409.
    return Result.Conflict("Order was modified by someone else.");
}
```

When `SaveChanges` rewrites a JSON complex type, it writes the whole document. Two requests changing different keys can overwrite each other, so rely on `xmin` or use `ExecuteUpdate` for single-key edits.

## Migrations

Design-time factory so `dotnet ef` runs without the host. Placeholder values only.

```csharp
public sealed class OrdersDbContextFactory : IDesignTimeDbContextFactory<OrdersDbContext>
{
    public OrdersDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<OrdersDbContext>()
            .UseNpgsql("Host=localhost;Port=5432;Database=orders;Username=postgres;Password=postgres")
            .UseSnakeCaseNamingConvention()
            .Options);
}
```

```bash
# Create a migration for the owning service
dotnet ef migrations add AddOrders --project src/Orders --context OrdersDbContext --output-dir Infrastructure/Persistence/Migrations

# Local only: apply directly
dotnet ef database update --project src/Orders --context OrdersDbContext

# Pipelines: build a self-contained bundle once, run it against each environment
dotnet ef migrations bundle --project src/Orders --context OrdersDbContext --self-contained -r linux-x64 --output efbundle --force
./efbundle --connection "$ORDERS_DB_CONNECTION"
```

Run the bundle as a deployment step or Kubernetes init job, not from every app instance at startup, so replicas never race to migrate. Enabling snake_case on an existing PascalCase database renames every table and column, so plan that as an explicit migration.

## Testing

Use a real PostgreSQL container. These tests cover migrations, naming, the xmin token, the soft-delete filter, and `ExecuteUpdate`.

```csharp
public sealed class OrdersPersistenceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero));

    public async Task InitializeAsync()
    {
        await _pg.StartAsync();
        await using var db = NewContext();
        await db.Database.MigrateAsync();                  // same migrations as production
    }

    public Task DisposeAsync() => _pg.DisposeAsync().AsTask();

    private OrdersDbContext NewContext() => new(new DbContextOptionsBuilder<OrdersDbContext>()
        .UseNpgsql(_pg.GetConnectionString())
        .UseSnakeCaseNamingConvention()
        .AddInterceptors(new AuditInterceptor(_clock))
        .Options);

    [Fact]
    public async Task Tables_UseSnakeCase()
    {
        await using var db = NewContext();
        var exists = await db.Database
            .SqlQuery<int>($"SELECT 1 AS \"Value\" FROM information_schema.tables WHERE table_name = 'orders'")
            .AnyAsync();
        Assert.True(exists);
    }

    [Fact]
    public async Task Save_SetsAuditTimestamps_FromClock()
    {
        await using var db = NewContext();
        var order = NewOrder();
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        Assert.Equal(_clock.GetUtcNow(), order.CreatedAt);
    }

    [Fact]
    public async Task ConcurrentUpdate_ThrowsConcurrencyException()
    {
        await using var seed = NewContext();
        var created = NewOrder();
        seed.Orders.Add(created);
        await seed.SaveChangesAsync();

        await using var a = NewContext();
        await using var b = NewContext();
        var first = await a.Orders.SingleAsync(o => o.Id == created.Id);
        var second = await b.Orders.SingleAsync(o => o.Id == created.Id);

        first.Confirm();
        await a.SaveChangesAsync();

        second.Cancel();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => b.SaveChangesAsync());
    }

    [Fact]
    public async Task Remove_SoftDeletes_AndFilterHidesRow()
    {
        await using var db = NewContext();
        var order = NewOrder();
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        db.Orders.Remove(order);
        await db.SaveChangesAsync();

        Assert.Empty(await db.Orders.Where(o => o.Id == order.Id).ToListAsync());
        Assert.Single(await db.Orders.IgnoreQueryFilters([SoftDeleteExtensions.FilterName])
            .Where(o => o.Id == order.Id).ToListAsync());
    }

    [Fact]
    public async Task ExecuteUpdate_ChangesJsonProperty()
    {
        await using var db = NewContext();
        var order = NewOrder();
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var changed = await db.Orders.Where(o => o.Id == order.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Shipping.City, "Paris"));

        Assert.Equal(1, changed);
        await using var verify = NewContext();
        Assert.Equal("Paris", (await verify.Orders.SingleAsync(o => o.Id == order.Id)).Shipping.City);
    }

    private static Order NewOrder() => Order.Place("customer-1", new ShippingAddress("1 Main St", "London", "N1"));
}
```

Reset data between tests with Respawn when tests share a database. See [integration-testing](../../dotnet-testing/references/integration-testing.md).

## Critical Rules

1. One `DbContext` and one database per service. Sharing a context couples deployments and schemas.
2. Put each mapping in an `IEntityTypeConfiguration<T>` class. Large `OnModelCreating` bodies are unreviewable.
3. Map `xmin` with a `uint` and `IsRowVersion()`, and set the column name explicitly. A naming convention otherwise creates a dead `version` column and the check always passes.
4. Use a named query filter for soft delete. `IgnoreQueryFilters()` without names also drops tenant isolation.
5. Take time from `TimeProvider`, never `DateTime.Now`. Npgsql rejects non-UTC `DateTimeOffset` for `timestamptz` and tests need a fake clock.
6. Use `AsNoTracking()` and projections for reads. Tracking and full entities cost memory for no benefit.
7. Pass `CancellationToken` to every async EF call. Abandoned requests would keep running queries.
8. Wrap user transactions in `CreateExecutionStrategy().ExecuteAsync` when retries are enabled. EF cannot replay a manual transaction otherwise.
9. Apply migrations with a bundle or job in deployment. Startup migration from many replicas races.
10. Never call `EnsureCreated()` on a real database. It bypasses migration history.
11. Read connection strings from configuration or secrets. Hardcoded credentials leak.
12. Test against real PostgreSQL. The in-memory provider skips constraints, `jsonb`, and naming.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: all mappings inside OnModelCreating
modelBuilder.Entity<Order>().Property(x => x.CustomerId).HasMaxLength(64); // hundreds of lines

// ✅ CORRECT: one configuration class per entity
modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrdersDbContext).Assembly);

---

// ❌ WRONG: xmin mapped but column renamed by the snake_case convention
b.Property(o => o.Version).IsRowVersion();   // may create a "version" column nothing updates

// ✅ CORRECT: explicit system column
b.Property(o => o.Version).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();

---

// ❌ WRONG: bypass every filter to see deleted rows
db.Orders.IgnoreQueryFilters()

// ✅ CORRECT: bypass only the soft-delete filter
db.Orders.IgnoreQueryFilters(["SoftDelete"])

---

// ❌ WRONG: blocking, tracked, uncancellable read
var order = db.Orders.FirstOrDefault(o => o.Id == id);

// ✅ CORRECT: async, read-only, cancellable
var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);

---

// ❌ WRONG: manual transaction with retries enabled and no execution strategy
await using var tx = await db.Database.BeginTransactionAsync(ct);

// ✅ CORRECT: transaction inside the strategy
await db.Database.CreateExecutionStrategy().ExecuteAsync(async () => { /* BeginTransactionAsync ... */ });

---

// ❌ WRONG: JSON complex type changed through SaveChanges by concurrent requests
order.Shipping = order.Shipping with { City = "Paris" };   // rewrites the whole document

// ✅ CORRECT: single-key update
await db.Orders.Where(o => o.Id == id).ExecuteUpdateAsync(s => s.SetProperty(o => o.Shipping.City, "Paris"), ct);

---

// ❌ WRONG: wall-clock time
order.UpdatedAt = DateTimeOffset.Now;

// ✅ CORRECT: injected clock in UTC
order.UpdatedAt = clock.GetUtcNow();

---

// ❌ WRONG: schema without migrations
await db.Database.EnsureCreatedAsync();

// ✅ CORRECT: versioned migrations, applied by a bundle in deployment
await db.Database.MigrateAsync();
```

## Agent Gotchas

1. Agents write `UseXminAsConcurrencyToken()`. It was removed. Use a `uint` property with `IsRowVersion()`.
2. Agents use `HasQueryFilter(expr)` for several filters and lose all but one. EF Core 10 supports named filters; use the name overload.
3. Agents expect `ExecuteUpdate` and `ExecuteDelete` to fire interceptors and concurrency checks. They do not.
4. Agents map JSON with `OwnsOne(...).ToJson()` and then try bulk `ExecuteUpdate` on it. Bulk JSON updates need complex types.
5. Agents add `Database.Migrate()` to app startup. In multi-replica deployments use a bundle or init job.
6. Agents call `BeginTransactionAsync` with retries on and hit "does not support user-initiated transactions". Use the execution strategy.
7. Agents pass `DateTime.Now` or a non-UTC `DateTimeOffset` and see Npgsql exceptions on write.
8. Agents enable `AddDbContextPool` and then add per-request state fields to the context. Pooled contexts are reused, so state leaks.

## Prerequisites

- .NET 10+ SDK, PostgreSQL 15+ (17 used in tests), Docker for Testcontainers.
- Packages: `Npgsql.EntityFrameworkCore.PostgreSQL` (EF Core 10 release), `EFCore.NamingConventions`, `Microsoft.EntityFrameworkCore.Design`, `Testcontainers.PostgreSql`, `Microsoft.Extensions.TimeProvider.Testing`.
- `dotnet-ef` tool installed matching the EF Core major version.

## Knowledge Sources

This skill paraphrases these sources and does not copy them.

- Microsoft EF team: "What's New in EF Core 10" (named query filters, ExecuteUpdate lambdas, JSON complex types). https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-10.0/whatsnew
- Shay Rojansky and the Npgsql team: Npgsql EF Core provider docs and 10.0 release notes. https://www.npgsql.org/efcore/
- Milan Jovanovic: "EF Core PostgreSQL concurrency token with xmin" and "NpgsqlDataSource connection pooling in .NET". https://milanjovanovic.tech/blog/ef-core-postgresql-xmin-concurrency
- Shay Rojansky: EFCore.NamingConventions. https://github.com/efcore/EFCore.NamingConventions

Verified on 2026-12-21 with `Microsoft.EntityFrameworkCore` 10.0.16, `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4, and `EFCore.NamingConventions` 10.0.1: named `HasQueryFilter("SoftDelete", ...)`, `IgnoreQueryFilters(["SoftDelete"])`, `ComplexProperty(...).ToJson()`, `HasColumnName("xmin").HasColumnType("xid").IsRowVersion()`, `ExecuteUpdateAsync` with a lambda body, `EnableRetryOnFailure`, and `UseSnakeCaseNamingConvention`.

## Related Skills

- [repository](../../dotnet-software-architecture/references/repository.md): aggregate repositories and read-side queries over this context
- [ef-core-mongo](ef-core-mongo.md): read-side store paired with this write store
- [ddd](../../dotnet-software-architecture/references/ddd.md): aggregates mapped by these configurations
- [clean-architecture](../../dotnet-software-architecture/references/clean-architecture.md): placement of persistence in the layers
- [microservice](../../dotnet-software-architecture/references/microservice.md): service that owns this database
- [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md): outbox tables stored in the same database
- [integration-testing](../../dotnet-testing/references/integration-testing.md): fixtures and Respawn

## References

- [EF Core documentation](https://learn.microsoft.com/en-us/ef/core/)
- [What's new in EF Core 10](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-10.0/whatsnew)
- [Npgsql EF Core provider](https://www.npgsql.org/efcore/index.html)
- [EF Core migrations bundles](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying#bundles)
- [EFCore.NamingConventions on GitHub](https://github.com/efcore/EFCore.NamingConventions)
