| Field | Value |
| --- | --- |
| name | masstransit-outbox-messaging |
| description | Transactional outbox and inbox with MassTransit and EF Core on .NET 10+: bus outbox (UseBusOutbox) versus consumer outbox/inbox, PostgreSQL lock provider, delivery service and query delay, inbox cleanup and duplicate detection window, RabbitMQ, consumer idempotency, retry and redelivery ordering, fault consumers, v8 Apache-2.0 versus v9 commercial licensing, AddMassTransitTestHarness testing, and comparison with Wolverine. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | MassTransit, MassTransit.RabbitMQ, MassTransit.EntityFrameworkCore, Npgsql.EntityFrameworkCore.PostgreSQL, Microsoft.Extensions.Time.Testing |
| source | MassTransit documentation (transactional outbox, outbox configuration, exceptions, test harness); Massient license and pricing pages; community write-ups on the v9 license change; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# MassTransit Outbox Messaging

## Overview

MassTransit is a message-bus framework for .NET with consumers, sagas, retries, scheduling, and broker transports. Its Entity Framework Core outbox writes outgoing messages into tables of the application's own database in the same transaction as the business change; a background delivery service then forwards them to the broker. A companion inbox records received messages so duplicates are skipped. This removes the dual-write problem: committing a row and publishing an event as two separate operations.

There are two independent components, usable alone or together:

| Component | Where it runs | What it guarantees |
| --- | --- | --- |
| **Bus outbox** | Any scope with a `DbContext` (HTTP request, background job) | `Publish` and `Send` are held in the database until `SaveChangesAsync` commits, then delivered |
| **Consumer outbox / inbox** | Receive endpoints | Duplicate deliveries are ignored (inbox), and messages produced by a consumer are released only if the consumer succeeds (outbox) |

```mermaid
sequenceDiagram
    participant Api as API request scope
    participant Db as PostgreSQL
    participant Svc as Bus outbox delivery service
    participant Mq as RabbitMQ
    participant C as Consumer (inbox + outbox)
    Api->>Db: business rows + OutboxMessage (one transaction)
    Svc->>Db: lock and read pending OutboxMessage
    Svc->>Mq: publish in order
    Mq->>C: deliver
    C->>Db: InboxState check + effect + new OutboxMessage (one transaction)
```

Licensing matters in 2026: v8 is Apache-2.0, v9 is commercial. See the Versions and Licensing section before adding a package reference.

### Benefits

✅ No lost or phantom events: messages exist if and only if the transaction committed
✅ Consumer-side duplicate detection by `MessageId` with automatic inbox cleanup
✅ Ordered delivery through the delivery service, safe with several service instances
✅ Works with the usual middleware: retry, redelivery, circuit breaker
✅ In-memory test harness for fast consumer tests

### What the outbox is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Exactly-once end-to-end | Delivery to the broker is at least once; the inbox helps only inside its window | Business-level idempotency |
| Very low latency publish | A database round trip and a poll sit on the path | Direct publish when loss is acceptable |
| Cross-service ACID | No global transaction | Sagas and compensation, see [event-driven-architecture](event-driven-architecture.md) |
| Event history as the source of truth | Outbox rows are deleted after delivery | [eventstore](eventstore.md) |
| Replacing a database queue for work items | It is a relay, not a queue | The broker itself |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| HTTP endpoint saves data and publishes an event | Bus outbox with scoped `IPublishEndpoint` | Publish and save commit together |
| Consumer writes to the database and publishes follow-up events | Consumer outbox/inbox on the endpoint | Output released only on success; duplicates skipped |
| Consumer only reads and calls external systems | No outbox | Nothing transactional to protect |
| Messages from a hosted service or Quartz job | Bus outbox via a scoped `IPublishEndpoint` | Same transactional semantics outside HTTP |
| Need ordered publishing per service | Bus outbox | The delivery service preserves publish order |
| Transient infrastructure failure | `UseMessageRetry` before the outbox filter | Each retry rolls back and replays cleanly |
| Failure lasts minutes | `UseDelayedRedelivery` | Does not block the endpoint |
| Observe failures centrally | `IConsumer<Fault<T>>` | Receives faults after retries are exhausted |
| New project, budget unknown | Decide license first; consider [wolverine-outbox-messaging](wolverine-outbox-messaging.md) | v9 needs a paid license |
| Existing v8 estate | Pin to v8, plan before 2026-12-31 | Vendor support for v8 ends then |

## Quick Reference

| Concern | API | Notes |
| --- | --- | --- |
| Registration | `x.AddEntityFrameworkOutbox<TDbContext>(o => ...)` | In `AddMassTransit` |
| Lock provider | `o.UsePostgres()` | Also `UseSqlServer` (default) and `UseMySql` |
| Bus outbox | `o.UseBusOutbox()` | Without it, publishes bypass the transaction |
| Consumer outbox | `cfg.UseEntityFrameworkOutbox<TDbContext>(context)` | On the endpoint, after retry |
| All endpoints | `x.AddConfigureEndpointsCallback((ctx, name, cfg) => ...)` | Apply retry and outbox uniformly |
| Tables | `modelBuilder.AddInboxStateEntity()`, `AddOutboxMessageEntity()`, `AddOutboxStateEntity()` | Add to `OnModelCreating`, then run a migration |
| Query delay | `o.QueryDelay` | Idle polling interval for the delivery service |
| Batch size | `o.QueryMessageLimit` | Messages read per query |
| Duplicate window | `o.DuplicateDetectionWindow` | How long inbox rows are kept |
| Isolation level | `o.IsolationLevel` | Documented default is `Serializable` |
| Disable cleanup | `o.DisableInboxCleanupService()` | Run cleanup on one service only |
| Retry | `cfg.UseMessageRetry(r => ...)` | In-process, immediate or interval |
| Redelivery | `cfg.UseDelayedRedelivery(r => ...)` | Needs delayed-message support in the broker |
| Faults | `IConsumer<Fault<T>>` | Published after the retry policy is exhausted |
| Testing | `services.AddMassTransitTestHarness(...)` | `harness.Published`, `harness.Consumed` |
| Telemetry | `AddSource("MassTransit")`, `AddMeter("MassTransit")` | OpenTelemetry |

## Structure

```
src/Orders/
├── Program.cs                          # bus, outbox, endpoint registration
├── Common/
│   ├── Persistence/
│   │   └── OrdersDbContext.cs          # business tables + inbox/outbox entities
│   └── Messaging/
│       ├── MassTransitSetup.cs         # AddOrderMessaging()
│       └── Contracts/                  # integration event records
├── PlacingOrder/
│   └── v1/
│       └── PlaceOrderEndpoint.cs       # uses scoped IPublishEndpoint
├── Inventory/
│   ├── ReserveInventoryConsumer.cs
│   └── ReserveInventoryConsumerDefinition.cs
└── tests/
    ├── Orders.UnitTests/
    └── Orders.IntegrationTests/        # test harness + Testcontainers PostgreSQL
```

## Versions and Licensing

| | v8 | v9 and later |
| --- | --- | --- |
| License | Apache-2.0, permanent | Commercial, source-available; a license key is required at runtime |
| Support | Vendor support ends 2026-12-31 | Under the commercial agreement |
| Cost | Free | Subscription; organizations under USD 1M gross annual revenue may apply for a 100% discount (commercial support excluded) |
| Expired subscription | n/a | Perpetual rights to versions released during the term; running apps continue, with a warning logged |
| Packages | `MassTransit`, `MassTransit.RabbitMQ`, `MassTransit.EntityFrameworkCore` | Same package names |
| Multiple buses sharing one outbox | Not supported | From 9.1.0 on a shared database |

Practical guidance:

- **Pin v8 deliberately.** A dependency bot will propose v9 as a normal major update; a green build does not mean you are licensed. Constrain the range and tell the bot to ignore the next major:

```xml
<PackageReference Include="MassTransit.RabbitMQ" Version="[8.5.0,9.0.0)" />
<PackageReference Include="MassTransit.EntityFrameworkCore" Version="[8.5.0,9.0.0)" />
```

- **Decide per product line.** The license is sold per product line or organization-wide, is non-sublicensable, and needs the key on every machine that runs MassTransit code, developer laptops included.
- **Do not bake the key into source control.** Load it from the secret store or environment per the vendor's license configuration page.
- **v8 is a time-boxed choice.** It stays legal to use, but security patches and support end with the vendor's date. Treat it as a bridge: either license v9 or migrate (for example to [wolverine-outbox-messaging](wolverine-outbox-messaging.md)).
- Moving between v8 and v9 changes package versions and license wiring, but the outbox concepts in this file apply to both.

Read the current vendor terms before committing: pricing and discount rules change.

## Templates

### DbContext with inbox and outbox entities

```csharp
using MassTransit;
using Microsoft.EntityFrameworkCore;

public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Shipment> Shipments => Set<Shipment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("orders");

        modelBuilder.Entity<Order>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
        });

        modelBuilder.Entity<Shipment>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.OrderId).IsUnique(); // consumer idempotency guard
        });

        // MassTransit tables: InboxState, OutboxMessage, OutboxState
        modelBuilder.AddInboxStateEntity();
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();
    }
}

public sealed class Order
{
    public Guid Id { get; private set; }
    public Guid CustomerId { get; private set; }
    public OrderStatus Status { get; private set; }
    public DateTimeOffset PlacedAt { get; private set; }

    private Order() { }

    public static Order Place(Guid customerId, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        CustomerId = customerId,
        Status = OrderStatus.Placed,
        PlacedAt = now
    };
}

public enum OrderStatus { Placed, Paid, Cancelled }

public sealed class Shipment
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OrderId { get; set; }
}
```

Create the tables with a normal EF migration (`dotnet ef migrations add AddMassTransitOutbox`), applied in a deployment step before the service starts. See [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) for migrations and naming conventions. If you use a snake-case naming convention, apply it before the MassTransit entity calls so the tables follow it.

### Bus registration with RabbitMQ and PostgreSQL

```csharp
using MassTransit;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var postgres = builder.Configuration.GetConnectionString("orders")
    ?? throw new InvalidOperationException("Connection string 'orders' is missing.");

builder.Services.AddDbContext<OrdersDbContext>(o => o.UseNpgsql(postgres));

builder.Services.AddMassTransit(x =>
{
    x.SetKebabCaseEndpointNameFormatter();
    x.AddConsumers(typeof(Program).Assembly);

    x.AddEntityFrameworkOutbox<OrdersDbContext>(o =>
    {
        o.UsePostgres();
        o.UseBusOutbox();

        o.QueryDelay = TimeSpan.FromSeconds(1);
        o.DuplicateDetectionWindow = TimeSpan.FromHours(1);
    });

    // Retry first, then outbox: each retry rolls back the transaction and re-runs cleanly
    x.AddConfigureEndpointsCallback((context, _, cfg) =>
    {
        cfg.UseMessageRetry(r => r.Exponential(
            retryLimit: 5,
            minInterval: TimeSpan.FromMilliseconds(200),
            maxInterval: TimeSpan.FromSeconds(30),
            intervalDelta: TimeSpan.FromMilliseconds(200)));
        cfg.UseEntityFrameworkOutbox<OrdersDbContext>(context);
    });

    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(builder.Configuration.GetConnectionString("rabbitmq"));
        cfg.ConfigureEndpoints(context);
    });
});

var app = builder.Build();
app.MapPost("/orders", PlaceOrderEndpoint.Handle);
app.Run();
```

Notes:

- `UseBusOutbox()` is a separate switch. `AddEntityFrameworkOutbox` alone registers the consumer-side machinery and the cleanup service; without `UseBusOutbox()` an API publish goes straight to the broker.
- `UsePostgres()` selects pessimistic row locking compatible with PostgreSQL. Omitting it leaves the SQL Server statement provider, which fails on PostgreSQL.
- Only one consumer-side filter order is correct: `UseMessageRetry` before `UseEntityFrameworkOutbox`. Reversed, a retry reuses state from a transaction that should have been rolled back.
- Keep `QueryDelay` short enough for your latency target; every idle poll is a query. Measure before changing the default, and check the current defaults for `QueryDelay` and `QueryMessageLimit` in the outbox configuration page.
- `DuplicateDetectionWindow` must exceed the longest realistic redelivery interval, or a late duplicate will be treated as new.
- Credentials belong in secrets or environment-bound configuration, never in code.

### Publishing from an API endpoint (bus outbox)

Inject the scoped `IPublishEndpoint` (or `ISendEndpointProvider`). With the bus outbox these are replaced by implementations that write to the `DbContext`. Never use the singleton `IBus` for transactional publishes; it goes straight to the broker.

```csharp
using Microsoft.AspNetCore.Http.HttpResults;
using MassTransit;

public static class PlaceOrderEndpoint
{
    public static async Task<Created<OrderResponse>> Handle(
        PlaceOrderRequest request,
        OrdersDbContext db,
        IPublishEndpoint publish,
        TimeProvider clock,
        CancellationToken ct)
    {
        var order = Order.Place(request.CustomerId, clock.GetUtcNow());
        db.Orders.Add(order);

        await publish.Publish(
            new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt), ct);

        // Writes Orders row + OutboxMessage in one transaction; delivery happens afterwards
        await db.SaveChangesAsync(ct);

        return TypedResults.Created($"/orders/{order.Id}", new OrderResponse(order.Id));
    }
}

public sealed record PlaceOrderRequest(Guid CustomerId);
public sealed record OrderResponse(Guid Id);
public sealed record OrderPlaced(Guid OrderId, Guid CustomerId, DateTimeOffset PlacedAt);
```

Ordering of the two calls does not matter for atomicity as long as both happen on the same scoped `DbContext` before the single `SaveChangesAsync`. The same pattern works from a hosted service if it creates its own scope per unit of work.

### Consumer with inbox and outbox

The consumer-side outbox pairs an inbox row (`InboxState`) with outgoing `OutboxMessage` rows and the consumer's own database changes. They commit together; only then are the output messages released and the received message acknowledged.

```csharp
using MassTransit;
using Microsoft.EntityFrameworkCore;

public sealed class OrderPlacedConsumer(OrdersDbContext db)
    : IConsumer<OrderPlaced>
{
    public async Task Consume(ConsumeContext<OrderPlaced> context)
    {
        var message = context.Message;

        // Duplicates inside the detection window never reach here; this guard covers the rest
        if (await db.Shipments.AnyAsync(s => s.OrderId == message.OrderId, context.CancellationToken))
            return;   // a consume filter logs every delivery; the consumer does not

        db.Shipments.Add(new Shipment { OrderId = message.OrderId });

        // Released only if this consumer completes and the transaction commits
        await context.Publish(new ShipmentScheduled(message.OrderId), context.CancellationToken);

        await db.SaveChangesAsync(context.CancellationToken);
    }
}

public sealed record ShipmentScheduled(Guid OrderId);
```

The injected `OrdersDbContext` must be the one passed to `AddEntityFrameworkOutbox`; the outbox begins its transaction on that context and enlists the consumer's changes. Using a second `DbContext` or a raw `NpgsqlConnection` in the consumer escapes the transaction.

### ConsumerDefinition for per-consumer behavior

Definitions keep endpoint policy next to the consumer.

```csharp
using MassTransit;

public sealed class OrderPlacedConsumerDefinition : ConsumerDefinition<OrderPlacedConsumer>
{
    public OrderPlacedConsumerDefinition()
    {
        EndpointName = "shipping-order-placed";
        ConcurrentMessageLimit = 8;
    }

    protected override void ConfigureConsumer(
        IReceiveEndpointConfigurator endpointConfigurator,
        IConsumerConfigurator<OrderPlacedConsumer> consumerConfigurator,
        IRegistrationContext context)
    {
        endpointConfigurator.UseMessageRetry(r =>
        {
            r.Ignore<InvalidOrderException>();                  // never succeeds
            r.Intervals(
                TimeSpan.FromMilliseconds(100),
                TimeSpan.FromMilliseconds(500),
                TimeSpan.FromSeconds(2));
        });

        endpointConfigurator.UseDelayedRedelivery(r => r.Intervals(
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(5),
            TimeSpan.FromMinutes(30)));

        endpointConfigurator.UseConsumeFilter(typeof(ConsumeLoggingFilter<>), context);   // see Logging consumers

        endpointConfigurator.UseEntityFrameworkOutbox<OrdersDbContext>(context);
    }
}
```

Filter order, outermost to innermost: delayed redelivery, message retry, logging, outbox. Redelivery re-sends the message later; the retry runs inside one delivery; the outbox sits closest to the consumer so every attempt gets a fresh transaction. Delayed redelivery needs the broker to support delayed messages (for RabbitMQ, the delayed message exchange plugin, or another scheduler); confirm for your broker and version.

### Idempotency and duplicate detection

Delivery is at least once on both hops (outbox to broker, broker to consumer). Layer defenses:

1. **Natural idempotency.** Set state instead of incrementing; upsert by key.
2. **Inbox.** With the consumer outbox, each `MessageId` is recorded per endpoint in `InboxState`. A redelivery inside `DuplicateDetectionWindow` is recognized as already consumed and acknowledged without running the consumer. A cleanup service removes expired rows.
3. **Business key and unique constraint.** The window is finite, and a producer can legitimately republish the same logical event with a new `MessageId` after a retry or replay. Put a unique index on the business key (the `Shipments.OrderId` index above) and handle the conflict.
4. **Stable message identity.** Set `MessageId` from the domain event ID when the same event may be republished, so the inbox treats copies as one:

```csharp
await publish.Publish(
    new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt),
    ctx => ctx.MessageId = orderPlacedEventId,
    ct);
```

For database conflicts, catch the unique violation specifically and treat it as success:

```csharp
try
{
    await db.SaveChangesAsync(ct);
}
catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
{
    // Duplicate shipment for this order: treat as processed. The consume filter logs the delivery.
}
```

Place this catch where the outbox lets the consumer exit successfully; re-throwing keeps retry behavior.

### Retry, redelivery, and fault consumers

When a consumer throws, MassTransit applies the configured middleware. If all retries and redeliveries are exhausted, the message moves to the `_error` queue (named after the endpoint queue) with the exception stored in headers, and a `Fault<T>` event is produced. A fault is published unless the message carried a fault or response address, in which case it goes there.

```csharp
public sealed class OrderPlacedFaultConsumer(IOperationsAlerts alerts)
    : IConsumer<Fault<OrderPlaced>>
{
    public Task Consume(ConsumeContext<Fault<OrderPlaced>> context)
    {
        var fault = context.Message;

        // Act on the failure (page, ticket, compensate). Logging of the failed delivery is done by the
        // consume filter and MassTransit itself, so this consumer does not log it a third time.
        return alerts.RaiseAsync("shipping.order_placed_failed", fault.Message.OrderId, context.CancellationToken);
    }
}
```

Operational rules:

- Retry only transient exceptions; `Ignore<T>` or `Handle<T>` filters keep poison messages from burning attempts.
- Retry and redelivery multiply: five retries across three redeliveries is up to twenty attempts. Keep total attempts bounded and every consumer idempotent.
- Move `_error` messages back with the broker tooling or a controlled replay after the cause is fixed. Alert on `_error` queue depth.
- Messages published to a type with no consumer land in a `_skipped` queue, not `_error`.

### Delivery service, query delay, and cleanup

Two hosted services run when the EF outbox is configured:

| Service | Purpose | Notes |
| --- | --- | --- |
| Bus outbox delivery service | Reads pending `OutboxMessage` rows, delivers them to the broker in publish order, uses `OutboxState` for ordering and locking | Several instances can run; locks prevent conflicts |
| Inbox cleanup service | Deletes `InboxState` rows older than the duplicate window | One instance is enough; disable elsewhere |

```csharp
x.AddEntityFrameworkOutbox<OrdersDbContext>(o =>
{
    o.UsePostgres();
    o.UseBusOutbox();
    o.QueryDelay = TimeSpan.FromSeconds(1);   // idle poll interval; no delay while messages flow
    o.QueryMessageLimit = 200;                // batch size per query
    o.DuplicateDetectionWindow = TimeSpan.FromHours(1);

    // On every service except one dedicated cleaner:
    o.DisableInboxCleanupService();
});
```

Guidance:

- Many service instances polling every few hundred milliseconds all hit the same tables. Use a larger `QueryDelay` for fleets, and index plus vacuum the outbox tables.
- A growing `OutboxMessage` count means delivery is stuck (broker down, bad message, lock contention). Alert on it.
- Track both row age and count. A single poisoned row can block ordered delivery for the service.
- Wrap migrations so inbox and outbox tables exist before any node starts.

### RabbitMQ topology

```csharp
x.UsingRabbitMq((context, cfg) =>
{
    cfg.Host(new Uri(builder.Configuration.GetConnectionString("rabbitmq")!));

    cfg.Message<OrderPlaced>(m => m.SetEntityName("orders.order-placed"));

    cfg.ReceiveEndpoint("shipping-order-placed", e =>
    {
        e.PrefetchCount = 32;
        e.ConcurrentMessageLimit = 8;
        e.ConfigureConsumer<OrderPlacedConsumer>(context);
    });
});
```

- `ConfigureEndpoints(context)` creates endpoints per consumer from the formatter; explicit `ReceiveEndpoint` is for special cases.
- Prefetch above concurrency is fine; prefetch far above it starves other consumers and amplifies redelivery after a crash.
- Use durable queues and persistent messages (the defaults); do not disable them for outbox-backed flows.
- Quorum queues are supported by recent versions through configuration; check the transport docs for the setting on your version.

### Logging consumers

Consumers do not log "received", "processed", or "duplicate". That logging is the same for every message, so it lives in one `IFilter<ConsumeContext<T>>` registered on the endpoint, the messaging equivalent of a MediatR `LoggingBehavior`. MassTransit already logs bus and transport events under the `MassTransit` category; tune it with `Logging:LogLevel:MassTransit` instead of re-logging it. The filter adds what the framework does not: one scope per delivery (message type, message ID, correlation, conversation, retry attempt) and one outcome line with the duration. It logs the exception type and attempt, never the message body.

```csharp
using MassTransit;

public sealed partial class ConsumeLoggingFilter<TMessage>(
    ILogger<ConsumeLoggingFilter<TMessage>> logger,
    TimeProvider clock) : IFilter<ConsumeContext<TMessage>>
    where TMessage : class
{
    public void Probe(ProbeContext context) => context.CreateFilterScope("consumeLogging");

    public async Task Send(ConsumeContext<TMessage> context, IPipe<ConsumeContext<TMessage>> next)
    {
        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["MessageType"] = typeof(TMessage).Name,
            ["MessageId"] = context.MessageId,
            ["CorrelationId"] = context.CorrelationId,
            ["ConversationId"] = context.ConversationId,
            ["RetryAttempt"] = context.GetRetryAttempt()
        });

        var start = clock.GetTimestamp();
        try
        {
            await next.Send(context);
            Consumed(logger, clock.GetElapsedTime(start).TotalMilliseconds);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            Cancelled(logger);
            throw;
        }
        catch (Exception ex)
        {
            AttemptFailed(logger, ex.GetType().Name, clock.GetElapsedTime(start).TotalMilliseconds);
            throw;   // retry, redelivery, and the _error queue decide what happens next
        }
    }

    [LoggerMessage(EventId = 7000, Level = LogLevel.Information, Message = "Consumed in {ElapsedMs:N0} ms")]
    private static partial void Consumed(ILogger logger, double elapsedMs);

    [LoggerMessage(EventId = 7001, Level = LogLevel.Warning, Message = "Consume attempt failed with {ExceptionType} after {ElapsedMs:N0} ms")]
    private static partial void AttemptFailed(ILogger logger, string exceptionType, double elapsedMs);

    [LoggerMessage(EventId = 7002, Level = LogLevel.Debug, Message = "Consume cancelled")]
    private static partial void Cancelled(ILogger logger);
}
```

Register it once per endpoint in the consumer definition, after retry and before the outbox, so each attempt is logged with its `RetryAttempt` and a rolled-back attempt never logs success:

```csharp
endpointConfigurator.UseMessageRetry(r => r.Intervals(/* ... */));
endpointConfigurator.UseConsumeFilter(typeof(ConsumeLoggingFilter<>), context);   // open generic, resolved per message type
endpointConfigurator.UseEntityFrameworkOutbox<OrdersDbContext>(context);
```

The attempt failure is a `Warning`, not an `Error`: the delivery may still succeed on retry. When retries and redeliveries are exhausted MassTransit moves the message to `_error` and publishes `Fault<T>`; alert from there (see [Retry, redelivery, and fault consumers](#retry-redelivery-and-fault-consumers)) rather than logging the same failure a second time.

### Observability

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t
        .AddSource("MassTransit")
        .AddAspNetCoreInstrumentation()
        .AddNpgsql()
        .AddOtlpExporter())
    .WithMetrics(m => m
        .AddMeter("MassTransit")
        .AddOtlpExporter());
```

Trace context flows through message headers so a span chain covers request, outbox, broker, and consumer. Alert on `_error` depth, outbox backlog age, and consumer failure rate. See [open-telemetry](../../dotnet-api/references/open-telemetry.md).

### MassTransit compared with Wolverine

| Aspect | MassTransit | Wolverine |
| --- | --- | --- |
| License | v8 Apache-2.0; v9 commercial | MIT |
| Handler model | `IConsumer<T>` classes | Static methods or classes by convention |
| In-process mediator | Mediator component, separate concept | Same programming model as messaging |
| Outbox | Bus outbox plus consumer outbox/inbox via EF Core | Transactional middleware plus `IDbContextOutbox` |
| Publishing in a transaction | Scoped `IPublishEndpoint` plus `SaveChangesAsync` | Return messages or `IDbContextOutbox` |
| Sagas | State machines and saga repositories | Handler-based sagas |
| Retries | `UseMessageRetry`, `UseDelayedRedelivery`, circuit breakers | `OnException` policies |
| Test tooling | `AddMassTransitTestHarness` | Tracked sessions |
| Ecosystem | Mature, broad transport and tooling coverage | Growing, tight EF Core and Marten integration |

Switching cost is real: contracts, filters, and sagas differ. Migrate by endpoint or by bounded context, and never put one event through two outboxes. See [wolverine-outbox-messaging](wolverine-outbox-messaging.md).

## Testing

### Test harness for consumers

The harness replaces the broker with an in-memory transport and tracks messages.

```csharp
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;

public sealed class OrderPlacedConsumerTests
{
    [Fact]
    public async Task Consumes_order_placed_and_publishes_shipment_scheduled()
    {
        await using var provider = new ServiceCollection()
            .AddDbContext<OrdersDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()))
            .AddMassTransitTestHarness(x => x.AddConsumer<OrderPlacedConsumer>())
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var orderId = Guid.NewGuid();
        await harness.Bus.Publish(new OrderPlaced(orderId, Guid.NewGuid(), DateTimeOffset.UtcNow));

        Assert.True(await harness.Consumed.Any<OrderPlaced>());

        var consumerHarness = harness.GetConsumerHarness<OrderPlacedConsumer>();
        Assert.True(await consumerHarness.Consumed.Any<OrderPlaced>());
        Assert.True(await harness.Published.Any<ShipmentScheduled>(m => m.Context.Message.OrderId == orderId));
    }
}
```

Notes: the harness waits for the awaited condition up to a timeout, so there are no sleeps. In-memory EF does not support transactions the way PostgreSQL does; use it only for logic tests, not outbox tests.

### Outbox integration test with PostgreSQL

Run the real outbox against a PostgreSQL container, with the in-memory test transport standing in for RabbitMQ:

```csharp
public sealed class BusOutboxTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Event_is_published_only_after_commit()
    {
        await using var provider = new ServiceCollection()
            .AddDbContext<OrdersDbContext>(o => o.UseNpgsql(postgres.ConnectionString))
            .AddMassTransitTestHarness(x =>
            {
                x.AddEntityFrameworkOutbox<OrdersDbContext>(o =>
                {
                    o.UsePostgres();
                    o.UseBusOutbox();
                    o.QueryDelay = TimeSpan.FromMilliseconds(100);
                });
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
            var publish = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();

            db.Orders.Add(Order.Place(Guid.NewGuid(), DateTimeOffset.UtcNow));
            await publish.Publish(new OrderPlaced(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow));

            // Before commit the message exists only as a tracked OutboxMessage entity
            Assert.Single(db.ChangeTracker.Entries<OutboxMessage>());

            await db.SaveChangesAsync();
        }

        Assert.True(await harness.Published.Any<OrderPlaced>());
    }
}
```

The first assertion checks that the message is only a pending outbox entity before commit; the second proves the delivery service forwarded it after commit. Also test the failure path: throw before `SaveChangesAsync` and assert `Published` stays empty and no `OutboxMessage` row exists. See [integration-testing](../../dotnet-testing/references/integration-testing.md) for the Testcontainers fixture.

What to cover: commit publishes, rollback does not, duplicate delivery produces one effect, retry succeeds after a transient failure, the fault consumer fires after exhaustion, and `_error` handling matches expectations.

## Critical Rules

1. Enable both `AddEntityFrameworkOutbox` and `UseBusOutbox()` for API and job publishers. Without `UseBusOutbox()`, publishes are not transactional.
2. Publish through the scoped `IPublishEndpoint` or `ISendEndpointProvider` on the same `DbContext` scope that you save. `IBus.Publish` bypasses the outbox.
3. Call `SaveChangesAsync` after publishing, on the same context, once per unit of work.
4. Configure `UsePostgres()` for PostgreSQL; the default lock statements target SQL Server.
5. Put `UseMessageRetry` before `UseEntityFrameworkOutbox` so each attempt gets a fresh transaction.
6. Keep consumers idempotent and add a unique constraint on the business key. The inbox window is finite and does not cover replays.
7. Use the outbox's `DbContext` for the consumer's database writes. Other connections are outside the transaction.
8. Size `DuplicateDetectionWindow` larger than the longest redelivery path; run inbox cleanup on exactly one service.
9. Apply the inbox and outbox migration before nodes start. Missing tables stop delivery.
10. Monitor outbox backlog age and `_error` depth. Silent backlogs are outages.
11. Pin v8 explicitly or budget for v9. Do not accept a major upgrade from an automated PR without a license decision.
12. Never use the in-memory outbox for flows that must survive a crash; it is not durable.
13. Log deliveries in one consume filter registered on the endpoint. Consumers, including fault consumers, do not inject `ILogger` for received/processed/duplicate/failed lines, and never log message bodies.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: publishing after commit can lose the message if the process dies in between
await db.SaveChangesAsync(ct);
await publish.Publish(new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt), ct);

// ✅ CORRECT: publish is held by the bus outbox and committed with the change
await publish.Publish(new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt), ct);
await db.SaveChangesAsync(ct);

// ❌ WRONG: outbox registered without UseBusOutbox, so API publishes bypass the transaction
x.AddEntityFrameworkOutbox<OrdersDbContext>(o => o.UsePostgres());

// ✅ CORRECT: UseBusOutbox holds publishes until SaveChangesAsync commits
x.AddEntityFrameworkOutbox<OrdersDbContext>(o =>
{
    o.UsePostgres();
    o.UseBusOutbox();
});

// ❌ WRONG: singleton IBus publishes straight to the broker, outside the DbContext transaction
public sealed class PlaceOrderHandler(OrdersDbContext db, IBus bus) { /* bus.Publish(...) */ }

// ✅ CORRECT: scoped IPublishEndpoint is swapped for the outbox implementation
public sealed class PlaceOrderHandler(OrdersDbContext db, IPublishEndpoint publish) { /* publish.Publish(...) */ }

// ❌ WRONG: default lock provider is SQL Server; the delivery service fails on PostgreSQL
x.AddEntityFrameworkOutbox<OrdersDbContext>(o => o.UseBusOutbox());

// ✅ CORRECT: choose the PostgreSQL provider
x.AddEntityFrameworkOutbox<OrdersDbContext>(o =>
{
    o.UsePostgres();
    o.UseBusOutbox();
});

// ❌ WRONG: outbox before retry; a retry reuses state from a transaction that should have rolled back
cfg.UseEntityFrameworkOutbox<OrdersDbContext>(context);
cfg.UseMessageRetry(r => r.Immediate(5));

// ✅ CORRECT: retry first, outbox innermost
cfg.UseMessageRetry(r => r.Immediate(5));
cfg.UseEntityFrameworkOutbox<OrdersDbContext>(context);

// ❌ WRONG: consumer inserts without checking for a duplicate delivery
public async Task Consume(ConsumeContext<OrderPlaced> context)
{
    db.Shipments.Add(new Shipment { OrderId = context.Message.OrderId });
    await db.SaveChangesAsync();
}

// ✅ CORRECT: guard plus unique index; repeated delivery is a no-op
public async Task Consume(ConsumeContext<OrderPlaced> context)
{
    if (await db.Shipments.AnyAsync(s => s.OrderId == context.Message.OrderId, context.CancellationToken))
        return;

    db.Shipments.Add(new Shipment { OrderId = context.Message.OrderId });
    await db.SaveChangesAsync(context.CancellationToken);
}

// ❌ WRONG: in-memory outbox looks like an outbox but is lost when the process crashes
cfg.UseInMemoryOutbox(context);

// ✅ CORRECT: durable EF outbox on the endpoint
cfg.UseEntityFrameworkOutbox<OrdersDbContext>(context);

// ❌ WRONG: retrying every exception; poison messages burn all attempts and delay real work
cfg.UseMessageRetry(r => r.Immediate(50));

// ✅ CORRECT: retry only transient errors, ignore invalid-input errors
cfg.UseMessageRetry(r =>
{
    r.Handle<NpgsqlException>();
    r.Ignore<InvalidOrderException>();
    r.Exponential(5, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(200));
});

// ❌ WRONG: unbounded major upgrade; a dependency bot moves the package into the commercial line
<PackageReference Include="MassTransit.RabbitMQ" Version="*" />

// ✅ CORRECT: explicit range until a license decision is made
<PackageReference Include="MassTransit.RabbitMQ" Version="[8.5.0,9.0.0)" />
```

## Agent Gotchas

1. Do not assume `AddEntityFrameworkOutbox` alone makes API publishes transactional. `UseBusOutbox()` is required.
2. Do not inject `IBus` for transactional publishing. Use scoped `IPublishEndpoint` or `ISendEndpointProvider`.
3. Do not forget `AddInboxStateEntity`, `AddOutboxMessageEntity`, and `AddOutboxStateEntity`, or the migration that creates them.
4. Do not mix Wolverine types (`IMessageBus`, `OutgoingMessages`, `IDbContextOutbox`) into MassTransit code, or the reverse.
5. Do not bump `MassTransit.*` to v9 as a routine update. It is a licensing event.
6. Do not call `SaveChangesAsync` in a consumer and then publish after it. The publish must be part of the saved unit of work.
7. Do not use two `DbContext` types for the consumer's writes and the outbox. They must be the same context.
8. Do not rely on a SQL Server-only default. State `UsePostgres()` explicitly.
9. Do not use `Thread.Sleep` or fixed delays in tests. Use `harness.Published.Any<T>()` and `Consumed.Any<T>()`.
10. Do not publish interfaces or entities as contracts. Use small immutable records, versioned deliberately.
11. Do not enable EF connection resiliency blindly. A retrying execution strategy can conflict with user-initiated transactions; test the outbox with your exact EF configuration.
12. Do not describe the inbox as exactly-once. It deduplicates within a window per endpoint only.
13. Do not add `ILogger<TConsumer>` to every consumer to log start, end, and duplicates. Register one `ConsumeLoggingFilter<>`; the consumer stays business logic.

## Prerequisites

- .NET 10+ SDK, C# 14++
- `MassTransit`, `MassTransit.RabbitMQ`, `MassTransit.EntityFrameworkCore`, all on the same version line (8.5.x if staying on Apache-2.0)
- `Npgsql.EntityFrameworkCore.PostgreSQL` matching EF Core 10
- `Microsoft.Extensions.Time.Testing`, `Testcontainers.PostgreSql`, xUnit for tests
- PostgreSQL 14 or later; RabbitMQ 3.13 or later with delayed-message support if using delayed redelivery (see [docker](../../dotnet-devops/references/docker.md))
- OpenTelemetry packages for tracing and metrics
- A license decision documented before adopting v9

## Knowledge Sources

- MassTransit documentation: outbox pattern, outbox configuration (tables, settings, inbox cleanup, multi-bus), exceptions (retry, redelivery, faults), and test harness.
- Massient license agreement, pricing, and license configuration pages for v9; community analyses of the license change and v8 support timeline, paraphrased.
- Microservices patterns for transactional outbox and idempotent consumer (Chris Richardson), paraphrased.

Not independently verified: the exact `UseConsumeFilter(typeof(...<>), context)` signature and the filter execution order relative to `UseMessageRetry` and the outbox filter; `ConsumeContext.GetRetryAttempt()` availability on your version; default values of `QueryDelay`, `QueryMessageLimit`, and `DuplicateDetectionWindow`; the exact filter ordering semantics with delayed redelivery on your broker; the `UseBusOutbox` sub-options; whether the harness delivers bus-outbox messages exactly as sketched in the integration test; the interaction of EF retrying execution strategies with the outbox; v9 license wiring details (key file or environment variable) and current pricing; quorum-queue configuration names; the multi-bus support starting in 9.1.0 (taken from documentation text).

## Related Skills

- [wolverine-outbox-messaging](wolverine-outbox-messaging.md) - Equivalent pattern with Wolverine
- [event-driven-architecture](event-driven-architecture.md) - Event design, idempotency, choreography versus orchestration
- [cqrs](cqrs.md) - Command and query separation
- [eventstore](eventstore.md) - Durable event history versus relay outbox
- [microservice](microservice.md) - Service boundaries and communication
- [ddd](ddd.md) - Domain events that feed the outbox
- [vertical-slice-architecture](vertical-slice-architecture.md) - Slice layout for consumers and endpoints
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - Database context setup and migrations
- [mediatr](../../dotnet-api/references/mediatr.md) - In-process request handling next to messaging
- [open-telemetry](../../dotnet-api/references/open-telemetry.md) - Traces and metrics
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Testcontainers fixtures
- [docker](../../dotnet-devops/references/docker.md) - Local PostgreSQL and RabbitMQ

## References

- [MassTransit transactional outbox](https://masstransit.io/documentation/patterns/transactional-outbox)
- [MassTransit outbox configuration](https://masstransit.io/documentation/configuration/middleware/outbox)
- [MassTransit exceptions, retry, redelivery, and faults](https://masstransit.io/documentation/concepts/exceptions)
- [MassTransit test harness](https://masstransit.io/documentation/configuration/test-harness)
- [Massient license agreement](https://massient.com/license)
- [MassTransit license configuration](https://masstransit.massient.com/configuration/license)
- [Transactional outbox pattern (microservices.io)](https://microservices.io/patterns/data/transactional-outbox.html)
