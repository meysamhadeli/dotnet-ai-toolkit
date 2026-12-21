| Field | Value |
| --- | --- |
| name | modular-monolith |
| description | Modular monolith for .NET 10+ and C# 14+: one deployable split into modules with public Contracts projects, internal implementation, per-module DbContext and schema, in-process integration events with transactional outbox and inbox, NetArchTest boundary tests, module-level testing, and a stepwise path to microservices. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.EntityFrameworkCore, Npgsql.EntityFrameworkCore.PostgreSQL, Microsoft.Extensions.Hosting, NetArchTest.Rules, Testcontainers.PostgreSql, Microsoft.AspNetCore.Mvc.Testing, xunit |
| source | meysamhadeli (booking-modular-monolith); Kamil Grzybek (modular-monolith-with-ddd, integration styles, architecture enforcement); Martin Fowler (MonolithFirst); Microsoft Learn microservices architecture guide; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Modular Monolith

## Overview

A modular monolith is one deployable application divided into modules with strict boundaries. Each module is a business capability (Orders, Catalog, Shipping) that owns its code, its data, and a small public contract. Modules do not reach into each other's types or tables. They call each other through the contract or react to each other's integration events. You keep one process, one pipeline, one database server, and simple operations, while preserving the option of extracting a module into a service later.

The word that matters is **module**, not **monolith**. A monolith with folders named after features is not modular. Boundaries are real only when something fails the build when they are crossed.

Kamil Grzybek lists four integration styles between modules: direct calls through a public interface, shared database access, in-process messaging, and messaging through a broker. Shared database access couples modules at the schema level and is the one to avoid. Mixing direct calls (for queries that need an immediate answer) and messaging (for reactions and state propagation) is the common and healthy combination.

### Benefits

✅ Strong boundaries without network calls, partial failures, or distributed tracing as a prerequisite
✅ One deployment, one CI pipeline, transactions inside a module, in-process speed between modules
✅ Teams own modules; merge conflicts and accidental coupling drop
✅ Boundaries are cheaper to move than service boundaries, so wrong guesses cost little
✅ A clear migration path: swap an in-process contract implementation for a remote client, move the schema to its own database

### What a modular monolith is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Small team, small domain, boundaries unclear | Module ceremony outweighs benefit | [monolith](monolith.md) |
| One capability needs a different scaling profile, runtime, or release cadence now | One deployable cannot do that | [microservice](microservice.md) for that capability |
| Organizing layers inside one context | Layers separate technology, not business areas | [clean-architecture](clean-architecture.md) |
| Teams that cannot or will not enforce boundaries | The result is a big ball of mud with extra projects | Fix discipline first, or use a plain monolith |
| Strong cross-module atomic transactions everywhere | Modules are eventually consistent by design | Rethink boundaries; the data probably belongs in one module |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Module B needs a value from module A right now | Call A's public API (`IOrdersApi`) | Simple, typed, replaceable by a remote client |
| Module B must react when something happens in A | Integration event | No compile-time dependency from A to B |
| Module B needs A's data often | Keep a local copy fed by events (event-carried state transfer) | Removes runtime coupling and read latency |
| Two modules always change together | Merge them | Boundary is wrong; chatty modules are a design smell |
| A module should not lose events on crash | Outbox in the module's schema | Event and state commit atomically |
| Consumer may receive the same event twice | Inbox or idempotency key | At-least-once delivery is the norm |
| Need to prove boundaries in CI | Architecture tests | Convention alone erodes |
| Module needs its own schema permissions | Separate database role per module | Enforced by the database, not by discipline |
| Thinking about extraction | Check coupling, data ownership, contract size | See [Evolving to microservices](#evolving-to-microservices) |
| Which internal style per module | Any: Clean, vertical slices, or simple CRUD | Modules choose independently |

## Quick Reference

| Concern | Rule |
| --- | --- |
| Public surface | `<Module>.Contracts` project: interfaces, DTO records, integration events |
| Internals | `<Module>.Core` project: everything `internal` except the registration class |
| Data | Own schema and own `DbContext` per module; no cross-schema joins |
| Cross-module query | Contract call returning a DTO, or local read model |
| Cross-module reaction | Integration event through the module outbox |
| Delivery | At-least-once; consumers idempotent |
| Transactions | Within a module only; across modules use eventual consistency |
| Shared code | Tiny `SharedKernel` (abstractions and primitives, no business rules) |
| Enforcement | Project references, `internal`, architecture tests, database roles |

| Integration style | Coupling | Data freshness | Complexity | Use for |
| --- | --- | --- | --- | --- |
| Direct call via contract | Compile-time to Contracts | Immediate | Low | Queries needing current data |
| Shared database | Schema-level | Immediate | Looks low, grows high | Avoid |
| In-process integration events (with outbox) | Contract of the event | Eventual | Medium | Reactions, state propagation |
| Broker messaging | Contract of the event | Eventual | High | After extraction or for external consumers |

## Structure

```
Shop/
├── Shop.sln
├── Directory.Build.props
├── src/
│   ├── Host/
│   │   └── Shop.Host/                       composition root, Program.cs, appsettings
│   ├── SharedKernel/
│   │   └── Shop.SharedKernel/               IIntegrationEvent, IEventBus, Result, outbox primitives
│   └── Modules/
│       ├── Orders/
│       │   ├── Orders.Contracts/            IOrdersApi, DTOs, OrderPlacedIntegrationEvent
│       │   └── Orders.Core/                 internal: Domain/, Features/, Persistence/, Outbox/, OrdersModule.cs
│       ├── Catalog/
│       │   ├── Catalog.Contracts/
│       │   └── Catalog.Core/
│       └── Shipping/
│           ├── Shipping.Contracts/
│           └── Shipping.Core/
└── tests/
    ├── Orders.Tests/                        unit + module integration tests
    ├── Shipping.Tests/
    ├── Shop.IntegrationTests/               whole-host tests
    └── Shop.ArchitectureTests/
```

Reference rules:

| From | May reference |
| --- | --- |
| `Shop.Host` | every `*.Core` (to register) |
| `X.Core` | `X.Contracts`, `SharedKernel`, `Y.Contracts` for modules it consumes |
| `X.Contracts` | `SharedKernel` only |
| `X.Core` | never `Y.Core` |

Assembly names `Orders.Core` and `Orders.Contracts` do not share a prefix beyond `Orders.`, so a rule that forbids `Orders.Core` still allows `Orders.Contracts`.

## Templates

### Project references and internal visibility

```xml
<!-- Orders.Contracts.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\..\SharedKernel\Shop.SharedKernel\Shop.SharedKernel.csproj" />
  </ItemGroup>
</Project>

<!-- Orders.Core.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <ProjectReference Include="..\Orders.Contracts\Orders.Contracts.csproj" />
    <ProjectReference Include="..\..\Catalog\Catalog.Contracts\Catalog.Contracts.csproj" />
    <PackageReference Include="Npgsql.EntityFrameworkCore.PostgreSQL" />
  </ItemGroup>
  <ItemGroup>
    <InternalsVisibleTo Include="Orders.Tests" />
  </ItemGroup>
</Project>
```

`Orders.Core` references `Catalog.Contracts` (never `Catalog.Core`). `InternalsVisibleTo` is for the module's own test project only, never for another module.

### Public contract

Contracts are the stable, deliberately small surface. Prefer records, primitives, and `Guid` ids. Do not expose entities, EF types, or `IQueryable`.

```csharp
namespace Shop.SharedKernel.Events;

public interface IIntegrationEvent
{
    Guid EventId { get; }
    DateTimeOffset OccurredOn { get; }
}

public interface IEventBus
{
    Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken ct = default)
        where TEvent : IIntegrationEvent;
}

public interface IIntegrationEventHandler<in TEvent> where TEvent : IIntegrationEvent
{
    Task HandleAsync(TEvent integrationEvent, CancellationToken ct);
}
```

```csharp
namespace Orders.Contracts;

public interface IOrdersApi
{
    Task<OrderSummary?> GetOrderAsync(Guid orderId, CancellationToken ct);
    Task<IReadOnlyList<OrderSummary>> GetOrdersForCustomerAsync(Guid customerId, CancellationToken ct);
}

public sealed record OrderSummary(Guid Id, Guid CustomerId, string Status, decimal Total, string Currency);

public sealed record OrderPlacedIntegrationEvent(
    Guid EventId,
    DateTimeOffset OccurredOn,
    Guid OrderId,
    Guid CustomerId,
    IReadOnlyList<OrderPlacedLine> Lines) : IIntegrationEvent;

public sealed record OrderPlacedLine(Guid ProductId, int Quantity);
```

Keep integration events small and stable: include identifiers and the facts consumers need, not whole aggregates ("fat events"). A smaller contract changes less often, so consumers change less often. Version event types when they must change (`OrderPlacedIntegrationEventV2`) and publish both during migration.

### Module registration

Each module exposes exactly one public class: the registration entry point. Everything else in `Core` is `internal`.

```csharp
namespace Orders.Core;

public static class OrdersModule
{
    public static IServiceCollection AddOrdersModule(this IServiceCollection services, IConfiguration config)
    {
        services.AddDbContext<OrdersDbContext>((sp, options) => options
            .UseNpgsql(
                config.GetConnectionString("Database"),
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations", OrdersDbContext.Schema))
            .AddInterceptors(sp.GetRequiredService<OutboxSaveChangesInterceptor<OrdersDbContext>>()));

        services.AddSingleton<OutboxSaveChangesInterceptor<OrdersDbContext>>();
        services.AddScoped<IOrdersApi, OrdersApi>();
        services.AddScoped<PlaceOrderHandler>();

        services.AddOptions<OrdersOptions>()
            .BindConfiguration("Modules:Orders")
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddHostedService<OutboxProcessor<OrdersDbContext>>();
        services.AddIntegrationEventHandlersFrom(typeof(OrdersModule).Assembly);
        return services;
    }

    public static IEndpointRouteBuilder MapOrdersEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/orders").WithTags("Orders").RequireAuthorization();
        group.MapPost("/", PlaceOrderEndpoint.Handle);
        group.MapGet("/{id:guid}", GetOrderEndpoint.Handle);
        return app;
    }
}
```

Module-specific settings live under their own configuration section (`Modules:Orders`); see [configuration](../../dotnet-api/references/configuration.md).

### Implementation of the public API

The implementation is `internal`, queries only its own `DbContext`, and returns contract DTOs.

```csharp
namespace Orders.Core;

internal sealed class OrdersApi(OrdersDbContext db) : IOrdersApi
{
    public Task<OrderSummary?> GetOrderAsync(Guid orderId, CancellationToken ct) =>
        db.Orders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new OrderSummary(o.Id, o.CustomerId, o.Status.ToString(), o.Total, o.Currency))
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<OrderSummary>> GetOrdersForCustomerAsync(Guid customerId, CancellationToken ct) =>
        await db.Orders.AsNoTracking()
            .Where(o => o.CustomerId == customerId)
            .OrderByDescending(o => o.CreatedAt)
            .Select(o => new OrderSummary(o.Id, o.CustomerId, o.Status.ToString(), o.Total, o.Currency))
            .ToListAsync(ct);
}
```

### Consuming another module through its contract

```csharp
namespace Orders.Core.Features.PlacingOrder;

internal sealed class PlaceOrderHandler(
    ICatalogApi catalog,
    OrdersDbContext db,
    TimeProvider timeProvider)
{
    public async Task<Result<Guid>> Handle(PlaceOrderCommand command, CancellationToken ct)
    {
        var prices = await catalog.GetPricesAsync([.. command.Lines.Select(l => l.ProductId)], ct);

        if (command.Lines.Any(l => !prices.ContainsKey(l.ProductId)))
            return Result.Failure<Guid>(OrderErrors.UnknownProduct);

        var order = Order.Place(
            command.CustomerId,
            command.Lines.Select(l => (l.ProductId, l.Quantity, prices[l.ProductId])),
            timeProvider.GetUtcNow());

        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);   // order row and outbox row commit together
        return order.Id;
    }
}
```

`ICatalogApi` comes from `Catalog.Contracts`. The catalog call happens before the transaction; do not hold a database transaction open across another module's call.

### Per-module DbContext and schema

Each module has its own `DbContext`, schema, migrations history table, and tables. No module has a `DbSet` of another module's entity, and no query joins across schemas. See [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) for provider details.

```csharp
namespace Orders.Core.Persistence;

internal sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options)
{
    public const string Schema = "orders";

    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrdersDbContext).Assembly);
    }
}
```

Optional but strong: one database role per module with rights only on its own schema, so the database enforces what code review cannot.

```sql
CREATE SCHEMA IF NOT EXISTS orders;
CREATE ROLE orders_app LOGIN PASSWORD '<from-secret-store>';
GRANT USAGE, CREATE ON SCHEMA orders TO orders_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA orders TO orders_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA orders GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO orders_app;
REVOKE ALL ON SCHEMA catalog, shipping FROM orders_app;
```

Give each module its own connection string (`ConnectionStrings:Orders`) when you use roles. Apply migrations per module at deploy time with a migration job, not at app startup in production.

### Transactional outbox in the module

An outbox row is written in the same transaction as the state change, so an event exists if and only if the change committed. A background processor then publishes pending rows.

```csharp
namespace Shop.SharedKernel.Outbox;

public sealed class OutboxMessage
{
    public Guid Id { get; init; }
    public string Type { get; init; } = string.Empty;
    public string Payload { get; init; } = string.Empty;
    public DateTimeOffset OccurredOn { get; init; }
    public DateTimeOffset? ProcessedOn { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }
}

public sealed class InboxMessage
{
    public Guid EventId { get; init; }
    public string Consumer { get; init; } = string.Empty;
    public DateTimeOffset ProcessedOn { get; init; }
}
```

Collect events raised by aggregates and convert them to outbox rows inside `SaveChanges`:

```csharp
namespace Orders.Core.Outbox;

internal sealed class OutboxSaveChangesInterceptor<TContext> : SaveChangesInterceptor
    where TContext : DbContext
{
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        if (eventData.Context is not { } context)
            return ValueTask.FromResult(result);

        var aggregates = context.ChangeTracker.Entries<AggregateRoot>().Select(e => e.Entity).ToList();

        foreach (var aggregate in aggregates)
        {
            foreach (var integrationEvent in aggregate.PullIntegrationEvents())
            {
                context.Set<OutboxMessage>().Add(new OutboxMessage
                {
                    Id = integrationEvent.EventId,
                    Type = integrationEvent.GetType().AssemblyQualifiedName!,
                    Payload = JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType()),
                    OccurredOn = integrationEvent.OccurredOn,
                });
            }
        }

        return ValueTask.FromResult(result);
    }
}
```

`AggregateRoot` is a small base class in the module with `Raise(IIntegrationEvent)` and `PullIntegrationEvents()` (returns and clears the list). `Type.AssemblyQualifiedName` plus `Type.GetType` is acceptable inside one deployable; for contracts that will cross a process boundary later, store a stable string name (`"orders.order-placed.v1"`) mapped explicitly. Never deserialize a type name taken from an untrusted source.

The processor polls, locks rows so several host instances do not publish the same row, and records failures:

```csharp
namespace Orders.Core.Outbox;

internal sealed class OutboxProcessor<TContext>(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<OutboxProcessor<TContext>> logger) : BackgroundService where TContext : DbContext
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, timeProvider);

        do
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Outbox batch failed for {Context}", typeof(TContext).Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ProcessBatchAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IIntegrationEventDispatcher>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var batch = await db.Set<OutboxMessage>()
            .FromSql($"""
                SELECT * FROM orders.outbox_messages
                WHERE processed_on IS NULL AND attempts < 10
                ORDER BY occurred_on
                LIMIT 20
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);

        foreach (var message in batch)
        {
            try
            {
                await dispatcher.DispatchAsync(message.Type, message.Payload, ct);
                message.ProcessedOn = timeProvider.GetUtcNow();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                message.Attempts++;
                message.Error = ex.Message;
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
```

The raw SQL names the module's own schema; write one processor per module (or interpolate the table name from model metadata) so each processor reads only its module's outbox. Delete or archive processed rows on a schedule so the table stays small. For production-grade reliability without hand-rolled infrastructure, use a messaging framework's outbox: see [wolverine-outbox-messaging](wolverine-outbox-messaging.md) and [masstransit-outbox-messaging](masstransit-outbox-messaging.md).

### In-process event bus and idempotent consumers

The dispatcher deserializes the payload and invokes every registered handler. It is the one place that logs integration-event handling (a scope with the event type and id, and one outcome line); handlers do not log "received" or "processed" themselves. Consumers record processed event ids in their own inbox so redelivery is harmless.

```csharp
using System.Collections.Concurrent;

namespace Shop.SharedKernel.Events;

internal sealed partial class IntegrationEventDispatcher(IServiceProvider services, ILogger<IntegrationEventDispatcher> logger)
    : IIntegrationEventDispatcher
{
    private static readonly ConcurrentDictionary<Type, Invoker> Invokers = new();

    public async Task DispatchAsync(string typeName, string payload, CancellationToken ct)
    {
        var eventType = Type.GetType(typeName, throwOnError: true)!;
        if (!typeof(IIntegrationEvent).IsAssignableFrom(eventType))
            throw new InvalidOperationException($"{typeName} is not an integration event.");

        var integrationEvent = (IIntegrationEvent)JsonSerializer.Deserialize(payload, eventType)!;

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["EventType"] = eventType.Name,
            ["EventId"] = integrationEvent.EventId
        });

        var invoker = Invokers.GetOrAdd(eventType, static t =>
            (Invoker)Activator.CreateInstance(typeof(Invoker<>).MakeGenericType(t))!);

        var handled = await invoker.InvokeAsync(services, integrationEvent, ct);
        Dispatched(logger, handled);
    }

    [LoggerMessage(EventId = 4000, Level = LogLevel.Information, Message = "Integration event dispatched to {HandlerCount} handlers")]
    private static partial void Dispatched(ILogger logger, int handlerCount);

    // Strongly typed dispatch: no dynamic, no per-call reflection (the generic type is built once and cached)
    private abstract class Invoker
    {
        public abstract Task<int> InvokeAsync(IServiceProvider services, IIntegrationEvent evt, CancellationToken ct);
    }

    private sealed class Invoker<TEvent> : Invoker where TEvent : IIntegrationEvent
    {
        public override async Task<int> InvokeAsync(IServiceProvider services, IIntegrationEvent evt, CancellationToken ct)
        {
            var count = 0;
            foreach (var handler in services.GetServices<IIntegrationEventHandler<TEvent>>())
            {
                await handler.HandleAsync((TEvent)evt, ct);
                count++;
            }
            return count;
        }
    }
}
```

Consumer in Shipping, idempotent through its inbox (primary key `(EventId, Consumer)`):

```csharp
namespace Shipping.Core.Features.Preparing;

internal sealed class CreateShipmentOnOrderPlaced(ShippingDbContext db, TimeProvider timeProvider)
    : IIntegrationEventHandler<OrderPlacedIntegrationEvent>
{
    private const string Consumer = nameof(CreateShipmentOnOrderPlaced);

    public async Task HandleAsync(OrderPlacedIntegrationEvent e, CancellationToken ct)
    {
        var already = await db.InboxMessages.AnyAsync(m => m.EventId == e.EventId && m.Consumer == Consumer, ct);
        if (already) return;

        db.Shipments.Add(Shipment.CreateFor(e.OrderId, e.CustomerId, timeProvider.GetUtcNow()));
        db.InboxMessages.Add(new InboxMessage
        {
            EventId = e.EventId,
            Consumer = Consumer,
            ProcessedOn = timeProvider.GetUtcNow(),
        });

        await db.SaveChangesAsync(ct);   // unique key makes a concurrent duplicate fail instead of double-process
    }
}
```

Handler registration helper (scans the module assembly for `IIntegrationEventHandler<>`):

```csharp
public static IServiceCollection AddIntegrationEventHandlersFrom(this IServiceCollection services, Assembly assembly)
{
    var handlers = assembly.GetTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false })
        .SelectMany(t => t.GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IIntegrationEventHandler<>))
            .Select(i => (Service: i, Implementation: t)));

    foreach (var (service, implementation) in handlers)
        services.AddScoped(service, implementation);

    return services;
}
```

Domain events (inside one module, raised by an aggregate, handled in the same transaction) are different from integration events (cross-module contract, handled later). Do not publish domain events to other modules; translate to a deliberately shaped integration event. See [event-driven-architecture](event-driven-architecture.md).

### Event-carried state transfer: local read model

When Shipping needs customer addresses often, do not call Customers on every request. Subscribe to a customer event and keep a local copy of just the fields Shipping needs.

```csharp
namespace Shipping.Core.Features.CustomerSync;

internal sealed class SyncAddressOnCustomerChanged(ShippingDbContext db)
    : IIntegrationEventHandler<CustomerAddressChangedIntegrationEvent>
{
    public async Task HandleAsync(CustomerAddressChangedIntegrationEvent e, CancellationToken ct)
    {
        var row = await db.CustomerAddresses.FindAsync([e.CustomerId], ct);
        if (row is null)
            db.CustomerAddresses.Add(new CustomerAddress(e.CustomerId, e.Line1, e.City, e.PostalCode, e.OccurredOn));
        else if (e.OccurredOn > row.UpdatedAt)       // ignore stale or reordered events
            row.Update(e.Line1, e.City, e.PostalCode, e.OccurredOn);

        await db.SaveChangesAsync(ct);
    }
}
```

The copy is a separate Shipping type, never a shared entity. Compare timestamps or versions so out-of-order redelivery cannot overwrite newer data.

### Host composition root

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddSharedKernel()
    .AddCatalogModule(builder.Configuration)
    .AddOrdersModule(builder.Configuration)
    .AddShippingModule(builder.Configuration);

builder.Services.AddAuthentication().AddJwtBearer();
builder.Services.AddAuthorization();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks()
    .AddNpgSql(builder.Configuration.GetConnectionString("Database")!, name: "database");

var app = builder.Build();

app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();

app.MapCatalogEndpoints();
app.MapOrdersEndpoints();
app.MapShippingEndpoints();
app.MapHealthChecks("/health");

app.Run();

public partial class Program { }
```

`AddNpgSql` comes from `AspNetCore.HealthChecks.NpgSql`. Map errors to `ProblemDetails` with a single handler (see [problem-details](../../dotnet-api/references/problem-details.md)). Tag logs, traces, and metrics with the module name (`module=orders` as a log scope or activity tag) so operators can filter by module in a single process. Set the module tag once, in the module's `LoggingBehavior` (MediatR pipeline behavior, see [cqrs](cqrs.md)) or module middleware, not in each handler; handlers do not log use-case start and end.

### Architecture tests that enforce boundaries

Four checks cover most erosion: module internals referenced by other modules, public surface of `Core`, cycles through contracts, and DbContext schema ownership. NetArchTest matches namespaces by prefix, so internals use `X.Core` and contracts use `X.Contracts`.

```csharp
using NetArchTest.Rules;

namespace Shop.ArchitectureTests;

public sealed class ModuleBoundaryTests
{
    private static readonly Module Orders = new("Orders",
        typeof(Orders.Core.OrdersModule).Assembly, typeof(Orders.Contracts.IOrdersApi).Assembly);
    private static readonly Module Catalog = new("Catalog",
        typeof(Catalog.Core.CatalogModule).Assembly, typeof(Catalog.Contracts.ICatalogApi).Assembly);
    private static readonly Module Shipping = new("Shipping",
        typeof(Shipping.Core.ShippingModule).Assembly, typeof(Shipping.Contracts.IShippingApi).Assembly);
    private static readonly Module[] All = [Orders, Catalog, Shipping];

    public static TheoryData<string> ModuleNames => [.. All.Select(m => m.Name)];

    [Theory, MemberData(nameof(ModuleNames))]
    public void Module_does_not_depend_on_other_modules_internals(string name)
    {
        var module = All.Single(m => m.Name == name);
        var forbidden = All.Where(m => m.Name != name).Select(m => $"{m.Name}.Core").ToArray();

        var result = Types.InAssembly(module.Assembly)
            .ShouldNot().HaveDependencyOnAny(forbidden)
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(name, result));
    }

    [Theory, MemberData(nameof(ModuleNames))]
    public void Module_exposes_only_its_registration_class(string name)
    {
        var module = All.Single(m => m.Name == name);

        var publicTypes = module.Assembly.GetExportedTypes()
            .Select(t => t.Name)
            .Where(n => !n.EndsWith("Module"))
            .ToList();

        Assert.Empty(publicTypes);
    }

    [Theory, MemberData(nameof(ModuleNames))]
    public void Contracts_do_not_depend_on_core_or_persistence(string name)
    {
        var module = All.Single(m => m.Name == name);

        var result = Types.InAssembly(module.Contracts)
            .ShouldNot().HaveDependencyOnAny($"{name}.Core", "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore")
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(name, result));
    }

    [Fact]
    public void Module_references_form_no_cycles()
    {
        var edges = All.ToDictionary(
            m => m.Name,
            m => All.Where(o => o.Name != m.Name &&
                    m.Assembly.GetReferencedAssemblies().Any(r => r.Name == $"{o.Name}.Contracts"))
                .Select(o => o.Name).ToArray());

        Assert.False(HasCycle(edges), "Module dependency graph must be acyclic.");
    }

    [Fact]
    public void Each_DbContext_keeps_every_entity_in_its_own_schema()
    {
        foreach (var (schema, context) in new (string, DbContext)[]
        {
            ("orders", ModelOnly.Create<OrdersDbContext>()),
            ("catalog", ModelOnly.Create<CatalogDbContext>()),
            ("shipping", ModelOnly.Create<ShippingDbContext>()),
        })
        {
            using (context)
            {
                Assert.All(context.Model.GetEntityTypes(), e => Assert.Equal(schema, e.GetSchema()));
            }
        }
    }

    private static string Describe(string module, TestResult result) =>
        $"{module} violates boundaries: {string.Join(", ", result.FailingTypeNames ?? [])}";

    private static bool HasCycle(Dictionary<string, string[]> edges)
    {
        var state = new Dictionary<string, int>();
        bool Visit(string node)
        {
            if (state.GetValueOrDefault(node) == 1) return true;
            if (state.GetValueOrDefault(node) == 2) return false;
            state[node] = 1;
            if (edges[node].Any(Visit)) return true;
            state[node] = 2;
            return false;
        }
        return edges.Keys.Any(Visit);
    }

    private sealed record Module(string Name, Assembly Assembly, Assembly Contracts);
}
```

`DbContext` types are `internal`, so the architecture test project needs `InternalsVisibleTo` from each Core project (a documented exception to "only the module's own tests"), or each Core exposes a public test hook. `ModelOnly.Create<T>()` builds a context with `UseNpgsql("Host=localhost")` and never opens a connection; reading `Model` does not connect.

Also protect against package-level leaks with `Directory.Build.targets` rules or a small test that scans each `*.csproj` for `ProjectReference` entries pointing at another module's `Core`. Reference checks catch what namespace scanning misses (for example, a reference that no code uses yet). Tools such as ArchUnitNET and NsDepCop offer comparable rules.

## Evolving to Microservices

Extract a module when a concrete need appears: different scaling or availability, a separate team and release cadence, a different technology, or compliance isolation. Do not extract because the architecture diagram looks cleaner.

| Step | Action | Why it works in a modular monolith |
| --- | --- | --- |
| 1 | Verify the boundary: no cross-schema joins, no shared entities, acyclic references | These are exactly what the architecture tests prove |
| 2 | Make every call into the module go through `X.Contracts` | The implementation becomes swappable |
| 3 | Replace the in-process `IXApi` with an HTTP or gRPC client implementing the same interface in the callers' composition root | Callers do not change |
| 4 | Replace the in-process event bus with a broker; keep the outbox and inbox | Delivery semantics were already at-least-once |
| 5 | Move the module's schema to its own database (backup/restore or logical replication), switch the connection string | Data was already isolated |
| 6 | Host the module in its own `Program.cs` with only its registration call | The module is already a composable unit |
| 7 | Run both side by side, route traffic gradually, then delete the in-process module from the monolith | Strangler approach, rollback possible |

```csharp
// Monolith host: in-process implementation
services.AddOrdersModule(configuration);

// After extraction: callers get a remote implementation of the same contract
services.AddHttpClient<IOrdersApi, OrdersApiHttpClient>(c => c.BaseAddress = new Uri(ordersServiceUrl))
    .AddStandardResilienceHandler();
```

```csharp
namespace Shop.Host.Remote;

internal sealed class OrdersApiHttpClient(HttpClient http) : IOrdersApi
{
    public async Task<OrderSummary?> GetOrderAsync(Guid orderId, CancellationToken ct)
    {
        using var response = await http.GetAsync($"api/v1/orders/{orderId}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<OrderSummary>(ct);
    }

    public async Task<IReadOnlyList<OrderSummary>> GetOrdersForCustomerAsync(Guid customerId, CancellationToken ct) =>
        await http.GetFromJsonAsync<List<OrderSummary>>($"api/v1/orders?customerId={customerId}", ct) ?? [];
}
```

What changes after extraction: calls can now fail or time out (add resilience, accept partial failure), contracts need explicit versioning, tracing across the boundary becomes mandatory, and deployments and migrations need coordination. Chatty contracts become latency problems, which is why contracts should be coarse and event-driven where possible. See [microservice](microservice.md) for the target architecture.

## Testing

Test at four levels. See [unit-testing](../../dotnet-testing/references/unit-testing.md) and [integration-testing](../../dotnet-testing/references/integration-testing.md).

| Level | Scope | Tools |
| --- | --- | --- |
| Unit | One aggregate or handler with fakes for contracts | xUnit, `FakeTimeProvider`, hand-written fakes of `ICatalogApi` |
| Module integration | One module with its real schema in PostgreSQL; other modules replaced by fakes of their contracts | Testcontainers, `WebApplicationFactory` with only that module registered |
| System integration | Full host, real modules, real outbox | `WebApplicationFactory<Program>`, polling for eventual effects |
| Architecture | Boundaries | NetArchTest |

### Unit: handler with a fake contract

```csharp
public sealed class PlaceOrderHandlerTests
{
    [Fact]
    public async Task Unknown_product_fails_without_saving()
    {
        var catalog = new FakeCatalogApi(); // returns no prices
        await using var db = TestDb.CreateInMemoryForUnitTests();
        var handler = new PlaceOrderHandler(catalog, db, new FakeTimeProvider());

        var result = await handler.Handle(
            new PlaceOrderCommand(Guid.NewGuid(), [new(Guid.NewGuid(), 1)]),
            TestContext.Current.CancellationToken);

        Assert.True(result.IsFailure);
        Assert.Empty(db.Orders);
    }
}

internal sealed class FakeCatalogApi : ICatalogApi
{
    public Dictionary<Guid, decimal> Prices { get; } = [];

    public Task<IReadOnlyDictionary<Guid, decimal>> GetPricesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(
            Prices.Where(p => ids.Contains(p.Key)).ToDictionary());
}
```

Where the module's persistence matters, prefer the real database over EF's in-memory provider; use the in-memory option only for logic that never touches relational behaviour.

### Module integration: one module, real database

Register only the module under test and replace other modules' contracts with fakes. This keeps the test fast and proves the module works without its neighbours.

```csharp
public sealed class OrdersModuleFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder().WithImage("postgres:17").Build();

    public FakeCatalogApi Catalog { get; } = new();

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Database.MigrateAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Database", _postgres.GetConnectionString());
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICatalogApi>();
            services.AddSingleton<ICatalogApi>(Catalog);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await base.DisposeAsync();
    }
}

public sealed class PlaceOrderTests(OrdersModuleFactory factory) : IClassFixture<OrdersModuleFactory>
{
    [Fact]
    public async Task Placing_an_order_writes_an_outbox_message_in_the_same_transaction()
    {
        var productId = Guid.NewGuid();
        factory.Catalog.Prices[productId] = 12.50m;
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/orders",
            new { customerId = Guid.NewGuid(), lines = new[] { new { productId, quantity = 2 } } },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        Assert.Single(db.OutboxMessages, m => m.Type.Contains(nameof(OrderPlacedIntegrationEvent)));
    }
}
```

`InitializeAsync` returning `ValueTask` is the xUnit v3 shape; with xUnit v2 implement `IAsyncLifetime` with `Task`.

### System integration: eventual effects across modules

Assert the cross-module reaction by polling with a deadline, not with fixed sleeps.

```csharp
[Fact]
public async Task Placing_an_order_eventually_creates_a_shipment()
{
    var orderId = await fixture.PlaceOrderAsync();

    var shipment = await Eventually.Async(
        async () => await fixture.Client.GetFromJsonAsync<ShipmentDto?>($"/api/v1/shipments?orderId={orderId}"),
        predicate: s => s is not null,
        timeout: TimeSpan.FromSeconds(10));

    Assert.Equal(orderId, shipment!.OrderId);
}

public static class Eventually
{
    public static async Task<T> Async<T>(Func<Task<T>> probe, Func<T, bool> predicate, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        T value = default!;
        while (!cts.IsCancellationRequested)
        {
            value = await probe();
            if (predicate(value)) return value;
            await Task.Delay(100, CancellationToken.None);
        }
        return value;
    }
}
```

Also test idempotency: dispatch the same `OrderPlacedIntegrationEvent` twice to the consumer and assert one shipment. Test the processor's failure path: a handler that throws increments `Attempts` and leaves `ProcessedOn` null.

## Critical Rules

1. Each module exposes a `Contracts` project and one public registration class; everything else is `internal`. Visibility is the cheapest boundary the compiler enforces.
2. A module references only other modules' `Contracts`, never their `Core`. This keeps implementations replaceable.
3. Each module owns its schema and `DbContext`; no query joins across schemas and no `DbSet` of another module's entity. Shared tables make extraction impossible.
4. Contracts contain records, primitives, and ids only. Never entities, EF types, or `IQueryable`, because they leak implementation and persistence.
5. Cross-module reactions use integration events written to the module outbox in the same transaction as the state change.
6. Consumers are idempotent (inbox table or natural idempotency key); delivery is at least once.
7. No distributed transaction and no transaction held open across another module's call. Use compensation and eventual consistency.
8. Keep the module reference graph acyclic. A cycle means two modules are really one.
9. Keep `SharedKernel` tiny and free of business rules; a large shared kernel recreates the big ball of mud.
10. Enforce boundaries in CI with architecture tests (references, internal visibility, schema ownership), not with documentation.
11. Keep integration events small and versioned; they are a public contract.
12. Do not extract a module until a measurable reason exists, and extract by swapping the contract implementation, not by rewriting callers.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: Orders reads Catalog's table directly, bypassing the contract
var price = await ordersDb.Database
    .SqlQuery<decimal>($"SELECT price FROM catalog.products WHERE id = {id}")
    .FirstAsync(ct);

// ✅ CORRECT: Orders calls Catalog's public API
var prices = await catalogApi.GetPricesAsync([id], ct);

// ❌ WRONG: Orders references Catalog's internal entity
using Catalog.Core.Domain;
var product = await catalogDb.Products.FindAsync(id);

// ✅ CORRECT: Orders keeps its own view of what it needs
public sealed record OrderLinePrice(Guid ProductId, decimal UnitPrice);

// ❌ WRONG: one DbContext maps every module's tables, so any module can join anything
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
}

// ✅ CORRECT: each module owns its DbContext and schema
internal sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    protected override void OnModelCreating(ModelBuilder b) => b.HasDefaultSchema("orders");
}

// ❌ WRONG: publishing after SaveChanges, so a crash between the two loses the event
await db.SaveChangesAsync(ct);
await eventBus.PublishAsync(new OrderPlacedIntegrationEvent(/* ... */), ct);

// ✅ CORRECT: event is an outbox row committed with the state change
order.Raise(new OrderPlacedIntegrationEvent(/* ... */)); // interceptor writes the outbox row
await db.SaveChangesAsync(ct);

// ❌ WRONG: consumer assumes exactly-once delivery
public async Task HandleAsync(OrderPlacedIntegrationEvent e, CancellationToken ct)
{
    db.Shipments.Add(Shipment.CreateFor(e.OrderId));
    await db.SaveChangesAsync(ct);
}

// ✅ CORRECT: inbox check makes redelivery harmless
if (await db.InboxMessages.AnyAsync(m => m.EventId == e.EventId && m.Consumer == Consumer, ct)) return;

// ❌ WRONG: contract exposes IQueryable or an entity, so callers depend on the module's persistence
public interface IOrdersApi { IQueryable<Order> Orders { get; } }

// ✅ CORRECT: contract returns DTO records
public interface IOrdersApi { Task<OrderSummary?> GetOrderAsync(Guid id, CancellationToken ct); }

// ❌ WRONG: domain event of Orders handled directly by Shipping, coupling internals
public sealed class ShipOnOrderPlaced : INotificationHandler<Orders.Core.Domain.OrderPlaced> { }

// ✅ CORRECT: Orders translates to an integration event; Shipping handles the contract type
internal sealed class CreateShipmentOnOrderPlaced : IIntegrationEventHandler<OrderPlacedIntegrationEvent> { }

// ❌ WRONG: fat event carries the whole aggregate, so every internal change breaks consumers
public sealed record OrderPlacedIntegrationEvent(Guid EventId, DateTimeOffset OccurredOn, Order Order) : IIntegrationEvent;

// ✅ CORRECT: small event with identifiers and the facts consumers need
public sealed record OrderPlacedIntegrationEvent(Guid EventId, DateTimeOffset OccurredOn, Guid OrderId, Guid CustomerId,
    IReadOnlyList<OrderPlacedLine> Lines) : IIntegrationEvent;

// ❌ WRONG: a transaction spans two modules' contexts to keep them "consistent"
using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
await ordersDb.SaveChangesAsync(ct);
await shippingDb.SaveChangesAsync(ct);
scope.Complete();

// ✅ CORRECT: commit in Orders, react in Shipping through the outbox, compensate on failure
await ordersDb.SaveChangesAsync(ct);   // outbox row inside the same commit

// ❌ WRONG: module internals are public "for convenience" and then used by others
public sealed class OrderRepository { }

// ✅ CORRECT: internal by default; only the registration class is public
internal sealed class OrderRepository { }

// ❌ WRONG: SharedKernel gradually collects business types (Money, Address, Customer) used by every module
namespace Shop.SharedKernel; public sealed class Customer { }

// ✅ CORRECT: each module defines its own model; SharedKernel holds only technical primitives
namespace Orders.Core.Domain; internal sealed class OrderCustomer { }
```

```xml
<!-- ❌ WRONG: Orders.Core references Catalog.Core directly -->
<ProjectReference Include="..\..\Catalog\Catalog.Core\Catalog.Core.csproj" />

<!-- ✅ CORRECT: only the contract project is referenced -->
<ProjectReference Include="..\..\Catalog\Catalog.Contracts\Catalog.Contracts.csproj" />
```

## Agent Gotchas

1. Agents create folders named after modules inside one project and call it modular. Without separate projects, `internal` visibility, and architecture tests, nothing enforces the boundary.
2. Agents add a shared `Domain` or `Entities` project used by all modules. That is a shared model, not modules.
3. Agents join across schemas "just once" in a reporting query. Build a read model from events, or expose the data through a contract.
4. Agents publish integration events directly from handlers after `SaveChanges`. Use the outbox.
5. Agents deserialize `Type.GetType(name)` from stored text without checking the type implements the event interface. Validate the type, or map stable names explicitly.
6. Agents use MediatR notifications for cross-module events and call the result "event-driven". In-process notifications are synchronous and share the request's failure and transaction scope; they are not an outbox.
7. Agents forget `FOR UPDATE SKIP LOCKED` (or equivalent) when running several host instances, and publish the same outbox row twice.
8. Agents run `Database.Migrate()` for every module at production startup. Use a migration job and per-module history tables.
9. Agents register all modules' `DbContext` against one connection string with a superuser role, defeating schema isolation. Prefer per-module roles.
10. Agents write architecture tests with a wrong namespace string so the test passes vacuously. Assert the type set is non-empty and verify the test fails against a deliberate violation once.
11. Agents let a module call back into the module that called it, creating a cycle. Break it with an event.
12. Agents make contracts chatty (many small calls in a loop). Return batched or coarse DTOs; chatty contracts become the first extraction blocker.
13. Agents use `Task.Delay` in integration tests to wait for events. Poll with a deadline.

## Prerequisites

- .NET 10+ SDK and C# 14++
- `Microsoft.EntityFrameworkCore` and `Npgsql.EntityFrameworkCore.PostgreSQL` 10.x per module that uses PostgreSQL
- `NetArchTest.Rules` 1.3.x in the architecture test project
- `Testcontainers.PostgreSql`, `Microsoft.AspNetCore.Mvc.Testing`, `Microsoft.Extensions.TimeProvider.Testing` for tests
- `Microsoft.Extensions.Http.Resilience` once a contract gets a remote implementation
- PostgreSQL 14 or later (for `FOR UPDATE SKIP LOCKED`; supported since 9.5) and the ability to create schemas and roles
- Optional: Wolverine or MassTransit for a managed outbox instead of the hand-written processor

## Knowledge Sources

- meysamhadeli/booking-modular-monolith (module boundaries, not verified line by line): strict module boundaries, module communication, outbox and inbox, event-driven styles (event notifications, event-carried state transfer, materialized views, sagas), architecture tests, testing, and extracting modules.
- Kamil Grzybek, modular-monolith-with-ddd and "Integration Styles": four integration styles, small integration events to avoid fat events, outbox/inbox/internal commands as the cost of messaging, mixing direct calls and messaging.
- Kamil Grzybek, "Architecture Enforcement": static analysis, architecture tests, and code review as complementary controls.
- Martin Fowler, MonolithFirst, and the Microsoft Learn microservices architecture guide for when to split.

Not independently verified: exact `NetArchTest` rule names beyond `Types.InAssembly`, `Should`/`ShouldNot`, `HaveDependencyOn`, `HaveDependencyOnAny`, `GetResult`, and `FailingTypeNames`; that EF Core resolves a model without opening a connection for `Model` access in the schema test; `FromSql` with `FOR UPDATE SKIP LOCKED` returning a tracked entity set for a keyed type; xUnit v3 `IAsyncLifetime` and `TestContext.Current` shapes; `PeriodicTimer` constructor overload accepting `TimeProvider`.

## Related Skills

- [Monolith](monolith.md): single-deployable starting point before modules
- [Microservice](microservice.md): target when a module is extracted
- [Clean architecture](clean-architecture.md): layering inside a module
- [Vertical slice architecture](vertical-slice-architecture.md): feature organisation inside a module
- [DDD](ddd.md): bounded contexts that define module boundaries
- [Data entity](data-entity.md): persistence models owned by a module
- [Repository](repository.md): aggregate repositories inside a module
- [CQRS](cqrs.md): command and query separation inside modules
- [Event-driven architecture](event-driven-architecture.md): integration events and consistency
- [Wolverine outbox messaging](wolverine-outbox-messaging.md) and [MassTransit outbox messaging](masstransit-outbox-messaging.md): managed outbox implementations
- [MediatR](../../dotnet-api/references/mediatr.md): in-module request handling
- [EF Core PostgreSQL](../../dotnet-api/references/ef-core-postgres.md): per-module context, schemas, migrations
- [Problem details](../../dotnet-api/references/problem-details.md): shared error mapping in the host
- [Configuration](../../dotnet-api/references/configuration.md): per-module options sections
- [Unit testing](../../dotnet-testing/references/unit-testing.md) and [integration testing](../../dotnet-testing/references/integration-testing.md)

## References

- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith)
- [meysamhadeli/ecommerce-monolith](https://github.com/meysamhadeli/ecommerce-monolith)
- [Kamil Grzybek: modular-monolith-with-ddd](https://github.com/kgrzybek/modular-monolith-with-ddd)
- [Kamil Grzybek: Modular Monolith, Integration Styles](https://www.kamilgrzybek.com/blog/posts/modular-monolith-integration-styles)
- [Kamil Grzybek: Modular Monolith, Architecture Enforcement](https://www.kamilgrzybek.com/blog/posts/modular-monolith-architecture-enforcement)
- [Martin Fowler: MonolithFirst](https://martinfowler.com/bliki/MonolithFirst.html)
- [Microsoft: .NET microservices architecture guide](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/)
- [NetArchTest.Rules on NuGet](https://www.nuget.org/packages/NetArchTest.Rules)
- [PostgreSQL: SELECT locking clause](https://www.postgresql.org/docs/current/sql-select.html#SQL-FOR-UPDATE-SHARE)
