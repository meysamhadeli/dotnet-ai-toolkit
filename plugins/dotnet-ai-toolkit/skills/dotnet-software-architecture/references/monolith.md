| Field | Value |
| --- | --- |
| name | monolith |
| description | Well-structured monolith for .NET 10+: one deployable, one database, layered or vertical-slice organization inside, module boundaries enforced by architecture tests (NetArchTest, ArchUnitNET), schema discipline per module, background jobs, HybridCache, horizontal scaling, performance tuning, migration-safe deployment, and the evolution path to a modular monolith. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.AspNetCore.App, Microsoft.EntityFrameworkCore, Npgsql.EntityFrameworkCore.PostgreSQL, Microsoft.Extensions.Caching.Hybrid, Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore, NetArchTest.Rules, TngTech.ArchUnitNET.xUnit, Microsoft.AspNetCore.Mvc.Testing |
| source | Microsoft Learn - common web application architectures, HybridCache, EF Core, hosted services, health checks, data protection; Martin Fowler (MonolithFirst); meysamhadeli (booking-monolith, ecommerce-monolith); paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Monolith

## Overview

A monolith is one deployable application: one process image, one codebase, usually one database. Calls between features are method calls, a business operation is one database transaction, and the whole thing runs, tests, and deploys as a unit. That makes it the cheapest architecture to build, debug, and operate, and it scales further than most teams expect.

A monolith is not a synonym for a big ball of mud. A **well-structured** monolith has clear feature boundaries, a dependency direction that is enforced by tests, a single database with ownership rules, and a deployment process that is safe with several replicas. Structure inside the process is what keeps later options (a modular monolith, then services) open.

### Benefits

✅ One build, one deployment, one thing to monitor and debug end to end
✅ In-process calls: no network, no serialization, no partial failure between features
✅ ACID transactions across features without sagas or outbox
✅ Fast refactoring: the compiler and tests see every caller
✅ Lowest infrastructure and operational cost; easy local development
✅ Scales horizontally behind a load balancer when kept stateless

### What a monolith is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Many autonomous teams blocked by one release cadence | Deploys and merges contend | [modular-monolith](modular-monolith.md), then [microservice](microservice.md) |
| One component needs radically different scaling or runtime | All-or-nothing scaling wastes resources | Extract that component |
| A deliberate "no structure" codebase | Coupling grows silently until nothing can change | Boundaries plus architecture tests (this skill) |
| Strict fault isolation between unrelated features | One crash or memory leak affects everyone | Separate deployable for the risky part |
| Independent compliance or data residency per area | One database, one deployment region | Separate services and stores |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| New product, small team, domain not yet understood | Monolith | Boundaries are cheap to move while you learn |
| Code is tangling across features | Modules plus architecture tests | Enforce direction without leaving the process |
| Need transactions across features | Keep them in one process and database | ACID instead of sagas |
| Code organization by technical layer is slowing feature work | Vertical slices | A change touches one folder |
| Business rules are complex | Domain model inside the application (see [ddd](ddd.md)) | Rules live in one place |
| Need work off the request path | `BackgroundService` or a job library | Same process, same codebase |
| Read-heavy hot endpoints | `HybridCache` or output caching | Cut database load |
| Need more throughput | Scale replicas out, keep the app stateless | No architecture change needed |
| Several replicas run scheduled jobs | Distributed lock or a worker role | Prevents duplicate execution |
| Different release cadence per team is a real pain | Evolve to a modular monolith, then extract | Measure before splitting |
| One component must scale or fail independently | Extract that component only | Targeted split |

## Quick Reference

| Concern | Approach | Notes |
| --- | --- | --- |
| Deployment | One container, one pipeline | Multiple replicas behind a load balancer |
| Database | One database, one schema per module | One `DbContext` per module is a good rule |
| Internal calls | Method calls, mediator, or module public APIs | Never call your own HTTP endpoints |
| Organization | Feature (vertical slice) folders, or layers per module | See [vertical-slice-architecture](vertical-slice-architecture.md) |
| Boundary enforcement | Project references, `internal`, architecture tests | NetArchTest or ArchUnitNET |
| Background work | `BackgroundService`, `Channel<T>`, job library | Lock or role when scaled out |
| Caching | `HybridCache` (L1 memory, optional L2 Redis) | Tag-based invalidation |
| Migrations | Idempotent bundle or script, separate deploy step | Expand and contract |
| Health | `/health/live` and `/health/ready` | Readiness checks the database |
| Scaling | Stateless replicas | Shared data-protection keys, shared cache for coordination |
| Testing | Unit, architecture, `WebApplicationFactory` with a real database | See [integration-testing](../../dotnet-testing/references/integration-testing.md) |

## Structure

A monolith organized by module, each module internally by feature. Modules are projects so the compiler enforces visibility.

```
src/
├── Shop.Host/                          # Composition root: Program.cs, middleware, endpoint mapping
│   ├── Program.cs
│   └── appsettings.json
├── Shop.SharedKernel/                  # Tiny: Result type, IClock helpers, base types (no business rules)
├── Modules/
│   ├── Sales/
│   │   ├── Shop.Sales/                 # Internal: features, domain, data
│   │   │   ├── Features/
│   │   │   │   ├── PlacingOrder/v1/    # Endpoint, command, handler, validator in one folder
│   │   │   │   └── GettingOrder/v1/
│   │   │   ├── Domain/
│   │   │   ├── Data/                   # SalesDbContext (schema "sales"), migrations
│   │   │   └── SalesModule.cs          # AddSalesModule(), MapSalesEndpoints()
│   │   └── Shop.Sales.PublicApi/       # Interfaces and DTOs other modules may use
│   └── Inventory/
│       ├── Shop.Inventory/
│       └── Shop.Inventory.PublicApi/
tests/
├── Shop.Sales.Tests/                   # Unit tests per module
├── Shop.ArchitectureTests/             # Dependency rules
└── Shop.IntegrationTests/              # WebApplicationFactory + real database
```

For a smaller app, one project with folders `Features/`, `Domain/`, `Data/` is fine; the architecture tests then enforce the same rules through namespaces instead of project references. See [modular-monolith](modular-monolith.md) for module contracts and [clean-architecture](clean-architecture.md) for layering within a project.

## Templates

### Program setup

The host is a composition root. Modules register themselves; the host knows nothing about their internals.

```csharp
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddSalesModule(builder.Configuration);
builder.Services.AddInventoryModule(builder.Configuration);

builder.Services.AddHybridCache(o =>
{
    o.DefaultEntryOptions = new HybridCacheEntryOptions
    {
        Expiration = TimeSpan.FromMinutes(5),
        LocalCacheExpiration = TimeSpan.FromMinutes(1)
    };
});

builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
    .AddDbContextCheck<SalesDbContext>("sales-db", tags: ["ready"])
    .AddDbContextCheck<InventoryDbContext>("inventory-db", tags: ["ready"]);

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapSalesEndpoints();
app.MapInventoryEndpoints();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") });

app.Run();

public partial class Program { }   // enables WebApplicationFactory<Program>
```

### Layered or vertical slices inside

Both work inside a monolith. Choose by how change arrives.

| Criterion | Layered (Api, Application, Domain, Data) | Vertical slices |
| --- | --- | --- |
| A typical change touches | Several folders or projects | One feature folder |
| Cross-cutting rules (validation, logging) | Shared pipeline or filters | MediatR pipeline behaviors (one `LoggingBehavior`, `ValidationBehavior`, see [cqrs](cqrs.md)); endpoint filters without a mediator |
| Domain richness | Good for a shared rich domain model | Good when features have little shared logic |
| Risk | Folders by technical type hide the features | Duplicated logic between slices |
| Fit | Complex shared domain | CRUD-heavy or evolving features |

A pragmatic mix: modules are the top-level boundary; inside a module use vertical slices, and pull shared invariants into a small domain model. See [vertical-slice-architecture](vertical-slice-architecture.md) and [clean-architecture](clean-architecture.md).

A feature slice, everything in one place:

```csharp
namespace Shop.Sales.Features.PlacingOrder.V1;

public sealed record PlaceOrderRequest(Guid CustomerId, IReadOnlyList<PlaceOrderLine> Lines);
public sealed record PlaceOrderLine(Guid ProductId, int Quantity);
public sealed record PlaceOrderResponse(Guid OrderId);

internal static class PlaceOrderEndpoint
{
    public static void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/v1/orders", Handle).WithName("PlaceOrder");

    private static async Task<Results<Created<PlaceOrderResponse>, ValidationProblem, Conflict<string>>> Handle(
        PlaceOrderRequest request,
        IInventoryApi inventory,         // another module's public API, not its DbContext
        SalesDbContext db,
        TimeProvider clock,
        CancellationToken ct)
    {
        if (request.Lines.Count == 0)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["lines"] = ["At least one line is required."]
            });

        var reserved = await inventory.ReserveAsync(
            [.. request.Lines.Select(l => new ReserveItem(l.ProductId, l.Quantity))], ct);

        if (!reserved)
            return TypedResults.Conflict("Insufficient stock.");

        var order = Order.Place(request.CustomerId, request.Lines, clock.GetUtcNow());
        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);

        return TypedResults.Created($"/api/v1/orders/{order.Id}", new PlaceOrderResponse(order.Id));
    }
}
```

When two modules each have their own `DbContext`, a transaction spanning both needs a shared connection and transaction (or a single `DbContext` for that unit). Better: make one module's public API accept an ambient transaction, or keep the cross-module step eventually consistent through in-process events and the outbox pattern; see [event-driven-architecture](event-driven-architecture.md).

### Transactional multi-step work

Inside one module, one `SaveChangesAsync` is already a transaction. For explicit multi-statement work or retry-safe execution, use the execution strategy:

```csharp
public sealed class PlaceOrderService(SalesDbContext db, TimeProvider clock)
{
    public Task<Guid> HandleAsync(PlaceOrderCommand cmd, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();

        return strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var stock = await db.Stock
                .Where(s => cmd.Lines.Select(l => l.ProductId).Contains(s.ProductId))
                .ToListAsync(ct);

            foreach (var line in cmd.Lines)
                stock.Single(s => s.ProductId == line.ProductId).Reserve(line.Quantity);

            var order = Order.Place(cmd.CustomerId, cmd.Lines, clock.GetUtcNow());
            db.Orders.Add(order);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return order.Id;
        });
    }
}
```

Use a concurrency token (`xmin` in PostgreSQL via `IsRowVersion`, or a version column) on contended rows so two replicas cannot oversell silently. See [ddd](ddd.md) for aggregate boundaries.

### Calling another module without leaking internals

Expose a narrow interface and DTOs in a `PublicApi` project. The implementation stays `internal` to the owning module.

```csharp
// Shop.Inventory.PublicApi
namespace Shop.Inventory.PublicApi;

public interface IInventoryApi
{
    Task<bool> ReserveAsync(IReadOnlyList<ReserveItem> items, CancellationToken ct);
    Task<int> GetAvailableAsync(Guid productId, CancellationToken ct);
}

public sealed record ReserveItem(Guid ProductId, int Quantity);

// Shop.Inventory (internal implementation)
namespace Shop.Inventory;

internal sealed class InventoryApi(InventoryDbContext db) : IInventoryApi
{
    public async Task<bool> ReserveAsync(IReadOnlyList<ReserveItem> items, CancellationToken ct)
    {
        // Uses its own DbContext; the caller never sees entities.
        var ids = items.Select(i => i.ProductId).ToArray();
        var stock = await db.Stock.Where(s => ids.Contains(s.ProductId)).ToListAsync(ct);

        if (items.Any(i => stock.SingleOrDefault(s => s.ProductId == i.ProductId)?.Available < i.Quantity))
            return false;

        foreach (var item in items)
            stock.Single(s => s.ProductId == item.ProductId).Reserve(item.Quantity);

        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<int> GetAvailableAsync(Guid productId, CancellationToken ct) =>
        await db.Stock.Where(s => s.ProductId == productId).Select(s => s.Available).SingleOrDefaultAsync(ct);
}

public static class InventoryModule
{
    public static IServiceCollection AddInventoryModule(this IServiceCollection services, IConfiguration config)
    {
        services.AddDbContext<InventoryDbContext>(o => o.UseNpgsql(
            config.GetConnectionString("Default"),
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "inventory")));

        services.AddScoped<IInventoryApi, InventoryApi>();
        return services;
    }
}
```

### Enforcing boundaries with architecture tests

A boundary that is not tested decays. Architecture tests run in CI and fail the build when a dependency crosses a line. Prefer the compiler first (separate projects, `internal` types, a `PublicApi` project); use tests for what the compiler cannot see, such as namespace rules inside a project, "handlers must be internal", "domain must not use EF Core", and module-to-module references.

| Tool | Strength | Notes |
| --- | --- | --- |
| NetArchTest | Small fluent API for namespace and dependency rules | Original repo is quiet; community forks (for example `NetArchTest.eNhancedEdition`) exist; check which one you need |
| ArchUnitNET | Richer: layers, slices, members, attributes, inheritance | C# port of ArchUnit; more setup; xUnit and NUnit helpers |

NetArchTest:

```csharp
using NetArchTest.Rules;

public sealed class ModuleBoundaryTests
{
    private static readonly System.Reflection.Assembly SalesAssembly = typeof(SalesModule).Assembly;

    [Fact]
    public void Sales_must_not_depend_on_Inventory_internals()
    {
        var result = Types.InAssembly(SalesAssembly)
            .That().ResideInNamespace("Shop.Sales")
            .ShouldNot().HaveDependencyOn("Shop.Inventory")   // only Shop.Inventory.PublicApi allowed
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(result));
    }

    [Fact]
    public void Domain_must_not_depend_on_EF_Core_or_AspNetCore()
    {
        var result = Types.InAssembly(SalesAssembly)
            .That().ResideInNamespace("Shop.Sales.Domain")
            .ShouldNot().HaveDependencyOnAny(
                "Microsoft.EntityFrameworkCore",
                "Microsoft.AspNetCore")
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(result));
    }

    [Fact]
    public void Handlers_must_be_internal()
    {
        var result = Types.InAssembly(SalesAssembly)
            .That().HaveNameEndingWith("Handler")
            .Should().NotBePublic()
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(result));
    }

    private static string Describe(TestResult result) =>
        "Violations: " + string.Join(", ", result.FailingTypeNames ?? []);
}
```

Note: `HaveDependencyOn("Shop.Inventory")` is a prefix match on the namespace, so it would also flag `Shop.Inventory.PublicApi`. Use a precise namespace such as `Shop.Inventory.Data`, or invert the rule with `HaveDependencyOnAny` against a list of forbidden internal namespaces, or use the `PublicApi` split so the dependency target is a different root.

ArchUnitNET (layers and slices):

```csharp
using ArchUnitNET.Domain;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;

public sealed class LayerRulesTests
{
    private static readonly Architecture Architecture = new ArchLoader()
        .LoadAssemblies(
            typeof(SalesModule).Assembly,
            typeof(InventoryModule).Assembly)
        .Build();

    [Fact]
    public void Sales_domain_does_not_depend_on_sales_data()
    {
        Types().That().ResideInNamespace("Shop.Sales.Domain", useRegularExpressions: false)
            .Should().NotDependOnAny(
                Types().That().ResideInNamespace("Shop.Sales.Data", useRegularExpressions: false))
            .Check(Architecture);
    }

    [Fact]
    public void Sales_does_not_use_inventory_data_layer()
    {
        Types().That().ResideInNamespace("Shop.Sales", useRegularExpressions: false)
            .Should().NotDependOnAny(
                Types().That().ResideInNamespace("Shop.Inventory.Data", useRegularExpressions: false))
            .Check(Architecture);
    }
}
```

Rule ideas that pay off:

- A module does not reference another module except through its `PublicApi`.
- Domain does not reference EF Core, ASP.NET Core, or `HttpClient`.
- Feature folders do not reference each other (use shared domain or module API).
- Entities and `DbContext` types are `internal`.
- Controllers or endpoints do not reference `DbContext` of another module.
- No cycles between modules (ArchUnitNET slice rules can express this; check the slice API for your version).

Run these in the main test job; a boundary break should be a failing PR, not a code review comment. For deeper module guidance see [modular-monolith](modular-monolith.md).

### Single database with schema discipline

One database does not mean one free-for-all schema. Give each module a schema and an owner, and restrict cross-module reads.

```csharp
public sealed class SalesDbContext(DbContextOptions<SalesDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("sales");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SalesDbContext).Assembly);
    }
}
```

```csharp
services.AddDbContext<SalesDbContext>(o => o.UseNpgsql(
    config.GetConnectionString("Default"),
    npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "sales")));
```

Rules that keep the database separable:

- One schema per module; module migrations only touch their schema (separate migrations history table per module).
- **No foreign keys across schemas.** Store the other module's ID as a plain value and validate through its public API. Cross-schema FKs weld modules together at the data level.
- No joins across module schemas in application code; query through the owning module's API or a read model.
- Use database roles per module in production if you want the database to enforce the rule (a role per schema with grants only on its own schema).
- Keep migration history readable: `dotnet ef migrations add Init --context SalesDbContext --output-dir Data/Migrations`.
- Reporting that needs cross-module data uses a dedicated read model, a view in a `reporting` schema, or a replica; keep it explicit and read-only.

### Background jobs

Start with in-process hosted services. They share the DI container, configuration, and deploy with the app.

```csharp
public sealed class ExpiredReservationCleaner(
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<ExpiredReservationCleaner> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();

                var cutoff = clock.GetUtcNow().AddMinutes(-15);
                var released = await db.Reservations
                    .Where(r => r.ExpiresAt < cutoff && !r.Confirmed)
                    .ExecuteDeleteAsync(stoppingToken);

                if (released > 0)
                    logger.LogInformation("Released {Count} expired reservations", released);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Reservation cleanup failed; will retry next tick");
            }
        }
    }
}
```

Work queued from requests goes through a bounded `Channel<T>` so the request returns quickly and memory stays bounded:

```csharp
public sealed class EmailQueue
{
    private readonly Channel<EmailMessage> _channel =
        Channel.CreateBounded<EmailMessage>(new BoundedChannelOptions(1000)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true
        });

    public ValueTask EnqueueAsync(EmailMessage message, CancellationToken ct) =>
        _channel.Writer.WriteAsync(message, ct);

    public IAsyncEnumerable<EmailMessage> ReadAllAsync(CancellationToken ct) =>
        _channel.Reader.ReadAllAsync(ct);
}
```

An in-memory channel loses queued items on restart. For work that must not be lost (emails the customer expects, payments), persist it: write a row (outbox or job table) in the same transaction as the business change and let the worker process the table. Libraries such as Hangfire or Quartz.NET add persistence, retries, and dashboards when you need them; their configuration and license terms should be checked for your version.

**Several replicas, one job.** Each replica runs every `BackgroundService`. Choose one of:

| Option | How | Notes |
| --- | --- | --- |
| Distributed lock | PostgreSQL advisory lock or a lease row; replica that wins runs the job | Simple; handle lock loss |
| Worker role | Same image; enable jobs only when `Roles:Worker=true` | Clear separation; scale web and workers independently |
| Idempotent work | Every replica may run it; the operation is safe to repeat | Best when possible |
| Job library | Persistent storage and server coordination | More moving parts |

Worker role switch:

```csharp
if (builder.Configuration.GetValue<bool>("Roles:Worker"))
{
    builder.Services.AddHostedService<ExpiredReservationCleaner>();
    builder.Services.AddHostedService<EmailSender>();
}
```

PostgreSQL advisory lock held for the duration of the job on one connection:

```csharp
public sealed class AdvisoryLock(NpgsqlDataSource dataSource)
{
    public async Task<IAsyncDisposable?> TryAcquireAsync(long key, CancellationToken ct)
    {
        var conn = await dataSource.OpenConnectionAsync(ct);

        await using var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", conn);
        cmd.Parameters.AddWithValue("key", key);

        if ((bool)(await cmd.ExecuteScalarAsync(ct))!)
            return new Handle(conn, key);

        await conn.DisposeAsync();
        return null;
    }

    private sealed class Handle(NpgsqlConnection conn, long key) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", conn);
            cmd.Parameters.AddWithValue("key", key);
            await cmd.ExecuteNonQueryAsync();
            await conn.DisposeAsync();
        }
    }
}
```

The lock is session-scoped: if the connection drops, the lock is released, so the job must tolerate being run twice in rare cases.

Honor `stoppingToken` and finish or hand back work on shutdown; configure `HostOptions.ShutdownTimeout` to fit your longest safe step.

### Caching

Cache reads that are expensive and tolerant of slight staleness. `HybridCache` combines an in-memory (L1) cache with an optional distributed (L2, for example Redis) cache and prevents stampedes: concurrent requests for the same missing key share one factory call.

```csharp
public sealed class ProductQueries(HybridCache cache, CatalogDbContext db)
{
    public ValueTask<ProductDto?> GetAsync(Guid id, CancellationToken ct) =>
        cache.GetOrCreateAsync(
            $"product:{id}",
            async token => await db.Products.AsNoTracking()
                .Where(p => p.Id == id)
                .Select(p => new ProductDto(p.Id, p.Name, p.Price))
                .SingleOrDefaultAsync(token),
            new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromMinutes(10),
                LocalCacheExpiration = TimeSpan.FromMinutes(2)
            },
            tags: ["products", $"product:{id}"],
            cancellationToken: ct);

    public ValueTask InvalidateAsync(Guid id, CancellationToken ct) =>
        cache.RemoveByTagAsync($"product:{id}", ct);
}
```

Rules:

- Cache serializable DTOs, not EF entities or tracked objects.
- Key by everything that changes the result (tenant, culture, version).
- Invalidate on write, via a tag or key, and also set an expiry as a safety net.
- With several replicas and no L2, each replica has its own L1; after a write the others serve stale data until expiry. Add a distributed L2 (and keep L1 expirations short) when staleness matters.
- Never cache per-user or authorization-dependent data under a shared key.
- Use output caching for whole-response caching of public GET endpoints, and keep it separate from data caching.

### Scaling horizontally

A monolith scales out by running more identical instances behind a load balancer. Make each instance stateless.

| Concern | Problem when scaled out | Fix |
| --- | --- | --- |
| In-memory session or cache | Each replica has different state | Stateless auth (JWT or cookie with shared keys), `HybridCache` with L2 |
| Data protection keys | Cookies or antiforgery tokens fail on other replicas | Persist and share keys (database or Redis) |
| Local files | Uploads exist on one replica | Blob or object storage |
| Background jobs | Run N times | Lock, worker role, or idempotent jobs |
| SignalR | Connections tied to one server | Backplane (Redis) or managed service |
| Scheduled migrations | Run N times at startup | Separate deployment step |
| Forwarded headers | Wrong scheme or client IP behind proxy | `UseForwardedHeaders` configured for known proxies |
| Rate limiting counters | Per-replica limits | Distributed limiter or edge limiter |

```csharp
builder.Services.AddDataProtection()
    .SetApplicationName("shop")
    .PersistKeysToDbContext<SalesDbContext>();   // Microsoft.AspNetCore.DataProtection.EntityFrameworkCore

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Trust only your load balancer; do not clear KnownProxies unless the network guarantees it.
});
```

The database is usually the scaling limit before the web tier. Add read replicas for reporting reads, tune connection pool size so replicas times pool size stays under the database connection limit, and put PgBouncer (or equivalent) in front when it does not.

### Performance

Measure first with traces and metrics (see [open-telemetry](../../dotnet-api/references/open-telemetry.md)). Typical monolith wins:

```csharp
// Pooled contexts reduce per-request allocation.
builder.Services.AddDbContextPool<SalesDbContext>(o => o.UseNpgsql(cs), poolSize: 256);

// Read paths: no tracking, project only what you need, page with keyset.
var page = await db.Orders.AsNoTracking()
    .Where(o => o.CustomerId == customerId && o.CreatedAt < cursor)
    .OrderByDescending(o => o.CreatedAt)
    .Select(o => new OrderListItem(o.Id, o.Total, o.CreatedAt))
    .Take(50)
    .ToListAsync(ct);

// Set-based writes avoid loading rows.
await db.Orders.Where(o => o.Status == OrderStatus.Pending && o.CreatedAt < cutoff)
    .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Expired), ct);
```

- Avoid N+1: project or `Include` deliberately; log slow queries; check query counts in tests.
- Async all the way; never `.Result` or `.Wait()` on request paths (thread pool starvation).
- Add indexes for the queries you actually run; verify with `EXPLAIN`.
- Compress responses and cache public GETs; prefer `System.Text.Json` source generation for hot DTOs.
- Use `HybridCache` for hot reads; keep entries small.
- Do not call your own HTTP endpoints; call the application code.
- Container sizing: set CPU and memory limits and let the runtime see them; keep an eye on GC pauses and thread pool queue length.

### Deployment

A monolith deploys as one unit; make that safe.

- One container image per commit; run the same image in every environment.
- Run 2+ replicas with rolling deployment and a readiness probe, so a release has no downtime.
- Apply migrations as a **separate, explicit step**, never from every replica at startup:

```bash
# Build once in CI
dotnet ef migrations bundle --project src/Modules/Sales/Shop.Sales --startup-project src/Shop.Host \
  --context SalesDbContext --self-contained -r linux-x64 --output artifacts/sales-migrate

# Run as a job before the rollout
./artifacts/sales-migrate --connection "$CONNECTION_STRING"
```

- Migrations must be backward compatible with the **previous** app version because old and new replicas overlap during a rolling deploy. Use expand and contract: add the nullable column, deploy code that writes both, backfill, deploy code that reads the new one, then drop the old column in a later release.
- Use feature flags to separate deploy from release and to switch off a risky feature without redeploying.
- Keep rollback simple: a previous image plus backward-compatible schema.
- Config from environment and a secret store; no secrets in the image.

See [docker](../../dotnet-devops/references/docker.md) and [kubernetes](../../dotnet-devops/references/kubernetes.md).

### Evolution path

Do not leap from a monolith to microservices. Add structure first, and split only when a measured need appears.

| Stage | What changes | Trigger |
| --- | --- | --- |
| 1. Folder-organized monolith | Feature folders, internal types | Starting out |
| 2. Modules in one project | Namespaces per module, architecture tests | Features start tangling |
| 3. Modules as projects | Project references, `PublicApi` projects, schema per module | Team grows; need compiler-enforced boundaries |
| 4. Module events | In-process events and outbox between modules | Remove direct cross-module calls |
| 5. Extract one module | Move it to its own deployable and database; replace the in-process call with HTTP/gRPC or events | A measured need: independent scaling, release cadence, or isolation |

Preparation checklist before extracting:

1. No other module reads the candidate's tables or entities.
2. Its public API is the only way in; calls are already asynchronous-tolerant.
3. Cross-module effects use events with an outbox.
4. It has its own schema and no foreign keys across schemas.
5. It has tests that run without the rest of the system.

Then follow [microservice](microservice.md) for the extraction (strangler fig, contract tests, resilience) and [modular-monolith](modular-monolith.md) for the intermediate boundaries.

### When a monolith is the right choice

- A single team (or a few teams that talk daily) owns the product.
- The domain is young and boundaries change often.
- Features need transactional consistency across entities.
- You want fast onboarding, simple debugging, and low operating cost.
- Load is within what a few replicas and a tuned database can serve.
- You cannot yet afford distributed tracing, per-service pipelines, and on-call per service.

Write down the **split triggers** now (team size, scaling limit, release-cadence conflict, compliance isolation) and review them periodically. A monolith with explicit triggers is a decision; a monolith without them is drift.

## Testing

### Unit tests of domain and handlers

Test business rules directly, with no HTTP and no database. See [unit-testing](../../dotnet-testing/references/unit-testing.md).

```csharp
public sealed class OrderTests
{
    [Fact]
    public void Placing_an_order_with_no_lines_is_rejected()
    {
        var act = () => Order.Place(Guid.NewGuid(), [], DateTimeOffset.UnixEpoch);

        Assert.Throws<DomainException>(act);
    }

    [Fact]
    public void Total_is_the_sum_of_line_totals()
    {
        var order = Order.Place(Guid.NewGuid(),
            [new PlaceOrderLine(Guid.NewGuid(), 2, 10m), new PlaceOrderLine(Guid.NewGuid(), 1, 5m)],
            DateTimeOffset.UnixEpoch);

        Assert.Equal(25m, order.Total);
    }
}
```

### Architecture tests

Covered above; run them with every build. Add a test that fails when someone creates a public `DbContext` or an entity in a module's public API.

### Integration tests with a real database

```csharp
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder().WithImage("postgres:17").Build();

    public async ValueTask InitializeAsync() => await _db.StartAsync();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Default", _db.GetConnectionString());
        builder.UseSetting("Roles:Worker", "false");   // keep jobs out of API tests
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _db.DisposeAsync();
    }
}

public sealed class PlaceOrderTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Placing_an_order_reserves_stock_in_one_transaction()
    {
        var client = factory.CreateClient();
        await SeedAsync(factory.Services, productId: ProductIds.Widget, available: 5);

        var response = await client.PostAsJsonAsync("/api/v1/orders",
            new PlaceOrderRequest(Guid.NewGuid(), [new PlaceOrderLine(ProductIds.Widget, 3)]));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var scope = factory.Services.CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<IInventoryApi>();
        Assert.Equal(2, await inventory.GetAvailableAsync(ProductIds.Widget, CancellationToken.None));
    }

    [Fact]
    public async Task Concurrent_orders_cannot_oversell()
    {
        var client = factory.CreateClient();
        await SeedAsync(factory.Services, ProductIds.Gadget, available: 1);

        var attempts = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            client.PostAsJsonAsync("/api/v1/orders",
                new PlaceOrderRequest(Guid.NewGuid(), [new PlaceOrderLine(ProductIds.Gadget, 1)]))));

        Assert.Single(attempts, r => r.StatusCode == HttpStatusCode.Created);
    }
}
```

See [integration-testing](../../dotnet-testing/references/integration-testing.md) for the container and reset setup and [end-to-end-testing](../../dotnet-testing/references/end-to-end-testing.md) for whole-app journeys. Test job exclusivity by running two job instances against one database and asserting one effect.

### Migration tests

Apply all migrations to an empty database in CI and compare the model to the snapshot so drift fails the build:

```csharp
[Fact]
public async Task Model_has_no_pending_changes()
{
    await using var db = fixture.CreateSalesContext();
    Assert.False(db.Database.HasPendingModelChanges());
    await db.Database.MigrateAsync();
}
```

## Critical Rules

1. Keep one deployable unit until a measured need forces a split; write down the triggers.
2. Organize by module and feature, not only by technical layer, so a change touches few places.
3. Enforce boundaries with project references, `internal` visibility, and architecture tests in CI.
4. Modules talk through a small public API or in-process events, never through each other's entities or `DbContext`.
5. Give each module its own schema, migrations history, and owner; no foreign keys across modules.
6. Wrap multi-step changes in one transaction and protect contended rows with concurrency tokens.
7. Call application logic in process; never call your own HTTP endpoints.
8. Run migrations as a separate step before the app starts, and keep them backward compatible with the previous version.
9. Keep the app stateless so replicas scale out; share data-protection keys and use a distributed cache where state matters.
10. Make background work safe with multiple replicas (lock, worker role, or idempotent job) and persist work that must not be lost.
11. Cache DTOs with expiry plus explicit invalidation; never cache user-specific data under a shared key.
12. Measure before optimizing; fix N+1 and indexes before adding infrastructure.
13. Test with a real database; mocks hide transaction, concurrency, and query behavior.

---

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: in-process feature calls routed through its own HTTP endpoint
await httpClient.PostAsync("http://localhost/api/items", content);

// ✅ CORRECT: call the feature or module API in process
await mediator.Send(new CreateItemCommand(name), ct);

// ❌ WRONG: one DbContext with every table; any feature can touch any entity
public class AppDbContext : DbContext
{
    public DbSet<Item> Items { get; set; }
    public DbSet<Invoice> Invoices { get; set; }
    public DbSet<Employee> Employees { get; set; }
}

// ✅ CORRECT: one context per module with its own schema and ownership
public class CatalogDbContext : DbContext
{
    public DbSet<Item> Items => Set<Item>();
    protected override void OnModelCreating(ModelBuilder b) => b.HasDefaultSchema("catalog");
}

// ❌ WRONG: every replica migrates at startup and they race on the schema
app.Services.CreateScope().ServiceProvider.GetRequiredService<ShopDbContext>().Database.Migrate();

// ✅ CORRECT: apply migrations in a separate deployment step (bundle or script) before rollout
// ./sales-migrate --connection "$CONNECTION_STRING"

// ❌ WRONG: one module reads another module's entities through its DbContext
var stock = await inventoryDb.Stock.Where(s => s.ProductId == id).SingleAsync();   // from Sales

// ✅ CORRECT: go through the owning module's public API
var available = await inventoryApi.GetAvailableAsync(id, ct);

// ❌ WRONG: foreign key across module schemas welds the modules at the data level
builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId);   // Product lives in "catalog"

// ✅ CORRECT: keep the ID as a value and validate through the module API
builder.Property(l => l.ProductId);   // no navigation, no FK to another schema

// ❌ WRONG: scheduled job runs on every replica, so emails are sent N times
builder.Services.AddHostedService<DailyDigestSender>();

// ✅ CORRECT: run on a worker role or behind a lock; make the operation idempotent
if (builder.Configuration.GetValue<bool>("Roles:Worker"))
    builder.Services.AddHostedService<DailyDigestSender>();

// ❌ WRONG: per-instance memory cache used as shared state; replicas disagree
memoryCache.Set("feature-flags", flags);   // invalidated on one replica only

// ✅ CORRECT: HybridCache with a distributed L2 and tag invalidation
await cache.RemoveByTagAsync("feature-flags", ct);

// ❌ WRONG: fire-and-forget work in a request; lost on restart and unobserved on failure
_ = Task.Run(() => SendEmailAsync(order));

// ✅ CORRECT: persist the work (outbox or job row) and let a hosted service process it
db.Outbox.Add(OutboxMessage.From(new OrderConfirmationRequested(order.Id)));
await db.SaveChangesAsync(ct);

// ❌ WRONG: blocking on async code starves the thread pool under load
var order = orderService.GetAsync(id).Result;

// ✅ CORRECT: async all the way with the request cancellation token
var order = await orderService.GetAsync(id, ct);

// ❌ WRONG: architecture rules only in a wiki; nothing fails when they are broken
// "Domain must not reference Infrastructure"

// ✅ CORRECT: the rule is a test that fails the build
var result = Types.InAssembly(typeof(Order).Assembly)
    .That().ResideInNamespace("Shop.Sales.Domain")
    .ShouldNot().HaveDependencyOn("Microsoft.EntityFrameworkCore")
    .GetResult();
Assert.True(result.IsSuccessful);

// ❌ WRONG: splitting into services because the code feels messy
// "The Orders folder is huge, let's make an Orders microservice"

// ✅ CORRECT: add module boundaries and tests first; split only on a measured trigger
// Extract when: independent scaling, release cadence, or isolation is needed and measured
```

---

## Agent Gotchas

1. Agents propose microservices for a small system; default to a monolith or modular monolith and ask for the split trigger.
2. Agents create one giant `DbContext` and share entities across modules; use a context and schema per module.
3. Agents call `Database.Migrate()` in `Program.cs`, which races when several replicas start together.
4. Agents add `HttpClient` calls to the same app's endpoints; call the handler or module API directly.
5. Agents add cross-schema foreign keys and navigation properties between modules.
6. Agents register `BackgroundService` jobs without thinking about N replicas running them.
7. Agents cache EF entities or tracked objects; cache DTOs and set expiry plus invalidation.
8. Agents use `IMemoryCache` and assume it is shared across instances.
9. Agents forget to persist data-protection keys, so cookies and antiforgery fail after a scale-out or restart.
10. Agents mock `DbContext` or use the EF in-memory provider for transaction and concurrency tests; use a real database container.
11. Agents write `NetArchTest` rules with prefix namespaces that accidentally flag the allowed `PublicApi` namespace.
12. Agents use `Task.Run` fire-and-forget for work that must not be lost.
13. Agents use `.Result` or `.Wait()` on async code in request paths.
14. Agents write migrations that drop or rename columns in one release, breaking the previous version during a rolling deploy.
15. Agents put business logic in `Program.cs` or controllers instead of feature handlers and the domain.

## Prerequisites

- .NET 10+ SDK, C# 14++
- `Microsoft.EntityFrameworkCore` and `Npgsql.EntityFrameworkCore.PostgreSQL` (or your provider); `dotnet-ef` tool for bundles
- `Microsoft.Extensions.Caching.Hybrid` for `HybridCache`; optional Redis L2 package
- `Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore` for readiness
- `NetArchTest.Rules` (or a maintained fork) and/or `TngTech.ArchUnitNET.xUnit` for architecture tests
- `Microsoft.AspNetCore.Mvc.Testing`, xUnit, and Testcontainers for integration tests
- A container runtime and an orchestrator or app service that supports rolling deployments

## Knowledge Sources

This skill paraphrases the following sources:

- Martin Fowler, "MonolithFirst": start with a monolith and split when boundaries are understood.
- Microsoft Learn, "Common web application architectures": monolithic and layered application structure, deployment options.
- Microsoft Learn, "HybridCache library in ASP.NET Core": L1/L2 caching, stampede protection, tag invalidation.
- Microsoft Learn, hosted services, health checks, data protection key storage, EF Core migrations and migration bundles.
- meysamhadeli/booking-monolith and ecommerce-monolith: monolith layout in .NET (architecture-test specifics unverified).
- Community comparison of NetArchTest and ArchUnitNET (rules scope, maintenance state, layer and slice support).

Not independently verified here: the maintenance state and fork names of NetArchTest at the time of reading, ArchUnitNET `Check` helper namespace and slice rule API in your installed version, `HybridCache.GetOrCreateAsync` overload ordering when `tags` and `cancellationToken` are named, `PersistKeysToDbContext` package name, and `HasPendingModelChanges` availability in your EF Core version. Confirm against the versions you install.

## Related Skills

- [modular-monolith](modular-monolith.md) - module contracts and boundaries, the next step in evolution
- [microservice](microservice.md) - extraction target when a split is justified
- [clean-architecture](clean-architecture.md) - layering inside a module
- [vertical-slice-architecture](vertical-slice-architecture.md) - feature-folder organization
- [ddd](ddd.md) - aggregates and boundaries that guide module cuts
- [cqrs](cqrs.md) - separating commands and queries inside the app
- [event-driven-architecture](event-driven-architecture.md) - in-process events and outbox between modules
- [open-telemetry](../../dotnet-api/references/open-telemetry.md) - measuring before optimizing
- [docker](../../dotnet-devops/references/docker.md) - container image for the single deployable
- [kubernetes](../../dotnet-devops/references/kubernetes.md) - probes, replicas, rolling deploy
- [unit-testing](../../dotnet-testing/references/unit-testing.md) - domain and handler tests
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - real database tests
- [end-to-end-testing](../../dotnet-testing/references/end-to-end-testing.md) - whole-app journeys

## References

- [Martin Fowler: MonolithFirst](https://martinfowler.com/bliki/MonolithFirst.html)
- [Microsoft Learn: Common web application architectures](https://learn.microsoft.com/dotnet/architecture/modern-web-apps-azure/common-web-application-architectures)
- [Microsoft Learn: HybridCache in ASP.NET Core](https://learn.microsoft.com/aspnet/core/performance/caching/hybrid)
- [Microsoft Learn: Background tasks with hosted services](https://learn.microsoft.com/aspnet/core/fundamentals/host/hosted-services)
- [Microsoft Learn: EF Core migrations applying (bundles)](https://learn.microsoft.com/ef/core/managing-schemas/migrations/applying)
- [Microsoft Learn: Data Protection key storage providers](https://learn.microsoft.com/aspnet/core/security/data-protection/implementation/key-storage-providers)
- [NetArchTest on GitHub](https://github.com/BenMorris/NetArchTest)
- [ArchUnitNET on GitHub](https://github.com/TNG/ArchUnitNET)
