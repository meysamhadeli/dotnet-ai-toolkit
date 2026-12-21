| Field | Value |
| --- | --- |
| name | repository |
| description | Data access design for EF Core on .NET 10+: when a repository is worth it versus using DbContext directly, aggregate-scoped repositories, why generic repositories fail, the specification pattern, unit of work, read-side queries that bypass repositories, keyset pagination, and testing against a real database. Use when abstracting persistence for a domain aggregate or deciding whether to. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.EntityFrameworkCore, Ardalis.Specification (optional), Testcontainers.PostgreSql (tests) |
| source | Microsoft Learn persistence layer and pagination docs; meysamhadeli (booking-microservices); CodeWithMukesh; Anton Martyniuk; Ardalis; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Repository

## Overview

`DbContext` already implements the repository and unit of work patterns: each `DbSet<T>` behaves like a collection, and `SaveChangesAsync` commits all tracked changes in one transaction. A repository on top of it is justified only when it adds something: a domain-shaped interface for an aggregate, a boundary that keeps EF Core out of the domain or application layer, a single place for cross-cutting rules, or an easy seam for unit tests.

Microsoft's guidance for DDD services is one repository per aggregate root, with updates flowing only through repositories, while queries may use other channels because queries do not change state. That is the model used here: write side through aggregate repositories, read side straight from the context with projections.

## Quick Reference

| Situation | Choice | Why |
| --- | --- | --- |
| CRUD service, few rules, vertical slices | `DbContext` directly in handlers | No abstraction to maintain, full LINQ power |
| Rich aggregate with invariants | `IOrderRepository` per aggregate root | Loads and saves the whole consistency boundary |
| Many ad hoc filter combinations | Specification pattern | Reusable, testable query objects without bloated repositories |
| List, report, dashboard | Read-side query via `DbContext` or SQL | Projection into DTOs, no aggregate hydration |
| Use case touches several aggregates | One `DbContext`, one `SaveChangesAsync` | Single transaction without a custom unit of work |
| Use case spans two databases | Outbox and messaging | Not a distributed transaction |
| Large lists | Keyset pagination | Stable and fast at depth |
| Generic `IRepository<T>` | Avoid | Mirrors `DbSet`, leaks queries, fits no aggregate |
| Tests | Real PostgreSQL in a container | The in-memory provider hides relational behavior |

## Structure

```
src/Orders/
├── Domain/
│   ├── Order.cs                       // aggregate root
│   └── IOrderRepository.cs            // interface lives with the domain
├── Application/
│   ├── Features/Orders/V1/
│   │   ├── PlaceOrder.cs              // write: uses IOrderRepository
│   │   └── ListOrders.cs              // read: uses OrdersDbContext projection
│   └── Common/
│       ├── Pagination.cs
│       └── Specifications/
│           ├── Specification.cs
│           └── OrdersForCustomerSpec.cs
└── Infrastructure/
    └── Persistence/
        ├── OrdersDbContext.cs
        ├── OrderRepository.cs
        └── SpecificationEvaluator.cs
tests/Orders.IntegrationTests/Persistence/
└── OrderRepositoryTests.cs
```

## Template: Aggregate Repository

Small interface, domain types only, no `IQueryable`, no `SaveChanges`. It stages changes, and the use case commits once.

```csharp
public interface IOrderRepository
{
    Task<Order?> GetAsync(Guid id, CancellationToken ct);
    Task<bool> HasOpenOrderAsync(string customerId, CancellationToken ct);
    Task<IReadOnlyList<Order>> ListAsync(Specification<Order> spec, CancellationToken ct);
    void Add(Order order);
    void Remove(Order order);
}

internal sealed class OrderRepository(OrdersDbContext db) : IOrderRepository
{
    // Load the whole aggregate: root plus lines, as one consistency boundary.
    public Task<Order?> GetAsync(Guid id, CancellationToken ct) =>
        db.Orders.Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id, ct);

    public Task<bool> HasOpenOrderAsync(string customerId, CancellationToken ct) =>
        db.Orders.AnyAsync(o => o.CustomerId == customerId && o.Status == OrderStatus.Open, ct);

    public async Task<IReadOnlyList<Order>> ListAsync(Specification<Order> spec, CancellationToken ct) =>
        await SpecificationEvaluator.Apply(db.Orders, spec).ToListAsync(ct);

    public void Add(Order order) => db.Orders.Add(order);

    public void Remove(Order order) => db.Orders.Remove(order);
}
```

Why `Add` is synchronous: EF Core's `Add` only starts tracking. `AddAsync` exists solely for value generators that call the database (for example some HiLo sequences), which most models do not use. Use the sync `Add` unless a generator requires otherwise.

## Template: Unit of Work and the Use Case

`DbContext` is the unit of work. Expose a narrow interface for the application layer only if you do not want the application layer to reference EF Core.

```csharp
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken ct);
}

public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options), IUnitOfWork
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrdersDbContext).Assembly);
}

internal sealed class PlaceOrderHandler(IOrderRepository orders, IUnitOfWork uow, TimeProvider clock)
    : IRequestHandler<PlaceOrder, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(PlaceOrder request, CancellationToken ct)
    {
        if (await orders.HasOpenOrderAsync(request.CustomerId, ct))
            return Error.Conflict("orders.open_exists", "Customer already has an open order.");

        var order = Order.Place(Guid.CreateVersion7(), request.CustomerId, clock.GetUtcNow());
        foreach (var line in request.Lines) order.AddLine(line.Sku, line.Quantity, line.UnitPrice);

        orders.Add(order);
        await uow.SaveChangesAsync(ct); // one commit per use case

        return order.Id;
    }
}
```

If a transaction behavior already commits (see [mediatr](../../dotnet-api/references/mediatr.md)), omit the explicit `SaveChangesAsync` in handlers. Choose one commit point per service.

Registration, with the same scoped context serving both interfaces:

```csharp
builder.Services.AddDbContext<OrdersDbContext>(o => o.UseNpgsql(connectionString));
builder.Services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<OrdersDbContext>());
builder.Services.AddScoped<IOrderRepository, OrderRepository>();
```

Changes across several aggregates in the same context commit atomically with one `SaveChangesAsync`. A custom unit of work is only needed to coordinate multiple contexts, and in that case prefer one context per service plus messaging between services.

## Template: Specification Pattern

A specification is a reusable, named description of a query: criteria, includes, ordering and paging. It keeps queries out of both handlers and an ever-growing list of repository methods. You can adopt the `Ardalis.Specification` package, or use this minimal in-house version.

```csharp
public abstract class Specification<T> where T : class
{
    public Expression<Func<T, bool>>? Criteria { get; protected init; }
    public List<Func<IQueryable<T>, IQueryable<T>>> Includes { get; } = [];
    public Expression<Func<T, object>>? OrderBy { get; protected set; }
    public Expression<Func<T, object>>? OrderByDescending { get; protected set; }
    public int? Take { get; protected set; }
    public int? Skip { get; protected set; }
}

public sealed class OrdersForCustomerSpec : Specification<Order>
{
    public OrdersForCustomerSpec(string customerId, OrderStatus? status, int take = 50)
    {
        Criteria = o => o.CustomerId == customerId && (status == null || o.Status == status);
        Includes.Add(q => q.Include(o => o.Lines));
        OrderByDescending = o => o.CreatedAt;
        Take = Math.Clamp(take, 1, 200);
    }
}

internal static class SpecificationEvaluator
{
    public static IQueryable<T> Apply<T>(IQueryable<T> source, Specification<T> spec) where T : class
    {
        var query = source;

        if (spec.Criteria is not null) query = query.Where(spec.Criteria);
        query = spec.Includes.Aggregate(query, (q, include) => include(q));
        if (spec.OrderBy is not null) query = query.OrderBy(spec.OrderBy);
        else if (spec.OrderByDescending is not null) query = query.OrderByDescending(spec.OrderByDescending);
        if (spec.Skip is { } skip) query = query.Skip(skip);
        if (spec.Take is { } take) query = query.Take(take);

        return query;
    }
}
```

Specifications are for write-side loads and for reusable filters. For read models that project to DTOs, prefer a direct query. See below.

## Template: Read Side Bypasses Repositories

Queries do not need aggregates. Project straight into DTOs with `AsNoTracking`, or use raw SQL for reports. This avoids hydrating child collections and invariants you never use.

```csharp
public sealed record OrderSummary(Guid Id, long Number, string CustomerId, string Status, decimal Total, DateTimeOffset CreatedAt);

public sealed record ListOrders(string CustomerId, DateTimeOffset? After, long? AfterNumber, int PageSize = 20)
    : IRequest<PagedResult<OrderSummary>>;

internal sealed class ListOrdersHandler(OrdersDbContext db) : IRequestHandler<ListOrders, PagedResult<OrderSummary>>
{
    public async Task<PagedResult<OrderSummary>> Handle(ListOrders request, CancellationToken ct)
    {
        var size = Math.Clamp(request.PageSize, 1, 100);

        var query = db.Orders.AsNoTracking().Where(o => o.CustomerId == request.CustomerId);

        // Keyset: continue strictly after the last row of the previous page.
        if (request.After is { } createdAt && request.AfterNumber is { } lastNumber)
        {
            query = query.Where(o => o.CreatedAt < createdAt || (o.CreatedAt == createdAt && o.Number < lastNumber));
        }

        var rows = await query
            .OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Number)
            .Select(o => new OrderSummary(o.Id, o.Number, o.CustomerId, o.Status.ToString(), o.Lines.Sum(l => l.Quantity * l.UnitPrice), o.CreatedAt))
            .Take(size + 1)
            .ToListAsync(ct);

        var hasMore = rows.Count > size;
        var items = hasMore ? rows[..size] : rows;

        return new PagedResult<OrderSummary>(items, hasMore ? items[^1].CreatedAt : null, hasMore ? items[^1].Number : null);
    }
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, DateTimeOffset? NextAfter, long? NextAfterNumber);
```

`Number` is a database-generated identity column used as the unique tiebreaker; a time-ordered `Guid` also works as a tiebreaker. A composite index on `(customer_id, created_at DESC, number DESC)` makes this query a range scan. See [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md).

### Offset versus keyset pagination

| Aspect | Offset (`Skip`/`Take`) | Keyset (`Where` on last key) |
| --- | --- | --- |
| Cost at deep pages | Database still walks skipped rows | Constant with a supporting index |
| Concurrent inserts | Rows shift, duplicates or gaps | Stable |
| Jump to page N | Yes | No, only next or previous |
| Total count | Needs a second query | Not provided cheaply |
| Best for | Small admin tables, numbered UI | Feeds, APIs, large tables |

Both approaches need a deterministic `OrderBy`. For keyset, order by the filter key and add a unique tiebreaker such as an identity column. Always cap the page size on the server.

## Template: Optimistic Concurrency in Repositories

Repositories load aggregates for modification, so protect them with a concurrency token and surface conflicts as a domain-level result.

```csharp
// Mapping: see ef-core-postgres for the PostgreSQL xmin token.
public async Task<Result> Handle(ConfirmOrder request, CancellationToken ct)
{
    var order = await orders.GetAsync(request.OrderId, ct);
    if (order is null) return Error.NotFound("orders.not_found", "Order not found.");

    order.Confirm();

    try
    {
        await uow.SaveChangesAsync(ct);
    }
    catch (DbUpdateConcurrencyException)
    {
        return Error.Conflict("orders.concurrent_update", "The order was modified by someone else. Reload and retry.");
    }

    return Result.Success; // non-generic Result with a static success value
}
```

## Testing

Handlers are tested with a fake repository. The repository itself is tested against a real PostgreSQL container, because the in-memory provider ignores relational constraints, SQL translation and ordering rules.

```csharp
// Unit test: handler logic with a fake repository, no database
public sealed class PlaceOrderHandlerTests
{
    private sealed class FakeUow : IUnitOfWork
    {
        public int Saves { get; private set; }
        public Task<int> SaveChangesAsync(CancellationToken ct) { Saves++; return Task.FromResult(1); }
    }

    [Fact]
    public async Task NewCustomer_AddsOrderAndSavesOnce()
    {
        var orders = new FakeOrderRepository();
        var uow = new FakeUow();
        var handler = new PlaceOrderHandler(orders, uow, TimeProvider.System);

        var result = await handler.Handle(new PlaceOrder("cust-1", [new("SKU-1", 1, 5m)]), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Single(orders.Added);
        Assert.Equal(1, uow.Saves);
    }
}

// Integration test: repository against real PostgreSQL
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public OrdersDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<OrdersDbContext>().UseNpgsql(ConnectionString).Options);
}

public sealed class OrderRepositoryTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Added_Order_RoundTripsWithLines()
    {
        var order = Order.Place(Guid.CreateVersion7(), "cust-1", DateTimeOffset.UtcNow);
        order.AddLine("SKU-1", 2, 9.99m);

        await using (var write = fixture.CreateContext())
        {
            new OrderRepository(write).Add(order);
            await write.SaveChangesAsync();
        }

        await using var read = fixture.CreateContext();
        var loaded = await new OrderRepository(read).GetAsync(order.Id, CancellationToken.None);

        Assert.NotNull(loaded);
        Assert.Single(loaded.Lines);
    }

    [Fact]
    public async Task Specification_FiltersByCustomerAndOrdersNewestFirst()
    {
        await using var db = fixture.CreateContext();
        var repo = new OrderRepository(db);
        var older = Order.Place(Guid.CreateVersion7(), "cust-spec", DateTimeOffset.UtcNow.AddDays(-2));
        var newer = Order.Place(Guid.CreateVersion7(), "cust-spec", DateTimeOffset.UtcNow);
        repo.Add(older);
        repo.Add(newer);
        repo.Add(Order.Place(Guid.CreateVersion7(), "someone-else", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();

        var result = await repo.ListAsync(new OrdersForCustomerSpec("cust-spec", null), CancellationToken.None);

        Assert.Equal([newer.Id, older.Id], result.Select(o => o.Id));
    }
}
```

Reset data between tests with Respawn when tests share a database. See [integration-testing](../../dotnet-testing/references/integration-testing.md).

## Critical Rules

1. One repository per aggregate root, not per table, so aggregates stay the consistency boundary.
2. Never return `IQueryable` from a repository, because callers would compose queries outside the abstraction.
3. Do not create a generic `IRepository<T>` over EF Core, since it duplicates `DbSet` and fits no aggregate well.
4. Repositories stage changes and do not call `SaveChangesAsync`, so a use case commits once.
5. Keep EF Core types out of repository interfaces in the domain layer (`EntityEntry`, `DbSet`, `IIncludableQueryable`).
6. Queries project into DTOs with `AsNoTracking`, and need not go through repositories.
7. Use keyset pagination for large or growing lists, and cap page size on the server.
8. Add a deterministic `OrderBy` with a unique tiebreaker to every paged query.
9. Test repositories against the real database engine, because translation and constraints differ from in-memory.
10. Do not add a repository just because the architecture diagram has a box for it. Add it when it removes a real coupling or repeated rule.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: IQueryable leaks query logic into callers
IQueryable<Order> Query();

// ✅ CORRECT: Named query that returns materialized domain objects
Task<IReadOnlyList<Order>> ListAsync(Specification<Order> spec, CancellationToken ct);

// ❌ WRONG: Generic repository that mirrors DbSet
public interface IRepository<T> { IQueryable<T> GetAll(); Task<T?> GetByIdAsync(object id); void Update(T e); }

// ✅ CORRECT: Aggregate-specific interface with intention-revealing methods
public interface IOrderRepository { Task<Order?> GetAsync(Guid id, CancellationToken ct); void Add(Order order); }

// ❌ WRONG: Repository commits on every call
public async Task AddAsync(Order order) { db.Add(order); await db.SaveChangesAsync(); }

// ✅ CORRECT: Repository stages, the use case commits once
public void Add(Order order) => db.Orders.Add(order);

// ❌ WRONG: Redundant unit-of-work wrapper that only forwards to DbContext
public sealed class UnitOfWork(AppDbContext db) { public Task Commit() => db.SaveChangesAsync(); } // plus a repository per table

// ✅ CORRECT: DbContext is the unit of work, expose IUnitOfWork only when layering requires it
internal sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> o) : DbContext(o), IUnitOfWork

// ❌ WRONG: Loading aggregates to build a list screen
var orders = await repo.ListAsync(new AllOrdersSpec(), ct);
return orders.Select(o => new OrderSummary(o.Id, o.CustomerId, o.Total)).ToList();

// ✅ CORRECT: Projection query on the read side
await db.Orders.AsNoTracking().Select(o => new OrderSummary(o.Id, o.Number, o.CustomerId, o.Status.ToString(), o.Total, o.CreatedAt)).Take(50).ToListAsync(ct);

// ❌ WRONG: Offset paging deep into a growing table, unstable ordering
await db.Orders.Skip(page * size).Take(size).ToListAsync(ct);

// ✅ CORRECT: Keyset paging with an ordering tiebreaker
await db.Orders.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Number)
    .Where(o => o.CreatedAt < after || (o.CreatedAt == after && o.Number < lastNumber)).Take(size).ToListAsync(ct);

// ❌ WRONG: Testing with the EF Core InMemory provider
options.UseInMemoryDatabase("tests");

// ✅ CORRECT: Real PostgreSQL via Testcontainers
options.UseNpgsql(fixture.ConnectionString);

// ❌ WRONG: EF Core type in the domain interface
Task<EntityEntry<Order>> AddAsync(Order order);

// ✅ CORRECT: Domain types only
void Add(Order order);
```

---

## Agent Gotchas

1. Agents generate `IRepository<T>` and `Repository<T>` with `GetAll`, `Update`, `Delete` by default. Prefer aggregate-specific interfaces, or no repository.
2. Agents wrap `DbContext` in a `UnitOfWork` class that only calls `SaveChangesAsync`. That adds nothing.
3. Agents call `SaveChangesAsync` inside every repository method, then again in the handler.
4. Agents add `Update(entity)` for tracked entities. Loaded entities are already tracked, and calling `Update` marks every column modified.
5. Agents load aggregates for read endpoints. Project to DTOs instead.
6. Agents return `Task<List<T>>` from `GetAll` with no bound. Always bound lists.
7. Agents propose the InMemory provider for repository tests. Use a container.
8. Agents forget `AsNoTracking` on read queries, paying for change tracking they never use.

## Prerequisites

- .NET 10+ SDK
- EF Core 10 with the Npgsql provider. See [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md)
- `Testcontainers.PostgreSql`, xUnit, and Docker for integration tests

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "Designing the infrastructure persistence layer" (.NET microservices architecture guide)
- Microsoft Learn, "Pagination - EF Core" (offset versus keyset)
- meysamhadeli/booking-monolith: repository and data access layout in a monolith (specific pattern details unverified).
- Mukesh Murugan, "Repository Pattern: Do You Really Need It" (codewithmukesh.com)
- Anton Martyniuk, "Why You Don't Need a Repository in EF Core" and specification pattern article (antondevtips.com)
- Steve Smith (Ardalis), Ardalis.Specification (github.com/ardalis/Specification)

## Related Skills

- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - PostgreSQL mapping, indexes, concurrency tokens, migrations
- [ef-core-mongo](../../dotnet-api/references/ef-core-mongo.md) - Document store for read models
- [ddd](../../dotnet-software-architecture/references/ddd.md) - Aggregates and repositories
- [cqrs](../../dotnet-software-architecture/references/cqrs.md) - Write and read side separation
- [data-entity](../../dotnet-software-architecture/references/data-entity.md) - Entity design
- [clean-architecture](../../dotnet-software-architecture/references/clean-architecture.md) - Where interfaces live
- [mediatr](../../dotnet-api/references/mediatr.md) - Handlers that call repositories
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Database tests with containers

## References

- [Designing the infrastructure persistence layer](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/infrastructure-persistence-layer-design)
- [Pagination - EF Core](https://learn.microsoft.com/en-us/ef/core/querying/pagination)
- [Testing EF Core applications](https://learn.microsoft.com/en-us/ef/core/testing/)
- [Ardalis.Specification](https://github.com/ardalis/Specification)
- [Testcontainers for .NET](https://dotnet.testcontainers.org/)
