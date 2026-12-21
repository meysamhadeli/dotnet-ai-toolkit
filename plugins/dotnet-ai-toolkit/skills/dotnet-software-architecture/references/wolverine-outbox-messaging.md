| Field | Value |
| --- | --- |
| name | wolverine-outbox-messaging |
| description | Transactional outbox and inbox with WolverineFx on .NET 10+: EF Core and PostgreSQL message storage, AutoApplyTransactions, IDbContextOutbox, static message handlers, cascading messages and OutgoingMessages, durable local queues, RabbitMQ transport, idempotent consumers, retry and dead-letter policies, scheduled messages, saga-lite workflows, multi-node durability agents, tracked-session testing, and comparison with MediatR. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | WolverineFx, WolverineFx.EntityFrameworkCore, WolverineFx.Postgresql, WolverineFx.RabbitMQ, Npgsql.EntityFrameworkCore.PostgreSQL, WolverineFx.RuntimeCompilation (6.0 and later) |
| source | Wolverine documentation (durability, EF Core integration, error handling, idempotency, testing, sagas, RabbitMQ transport, migration guide); Jeremy Miller's Critter Stack writing; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Wolverine Outbox Messaging

## Overview

Wolverine is a message-handling and messaging framework (MIT license) that doubles as an in-process mediator. Its durability layer stores outgoing messages in the application's own database in the same transaction as the business change, then delivers them after commit. The same layer stores incoming messages (the inbox) so a crash between "received from the broker" and "finished processing" loses nothing. Together they solve the dual-write problem: a service that writes a row and then publishes an event can crash between the two and leave the system inconsistent.

The workflow looks like this:

```mermaid
sequenceDiagram
    participant Broker as RabbitMQ
    participant Listener as Wolverine listener
    participant Handler as Static handler
    participant Db as PostgreSQL
    Broker->>Listener: OrderPlaced (delivery)
    Listener->>Db: persist envelope in inbox
    Listener->>Handler: invoke
    Handler->>Db: business rows + outgoing envelopes (one transaction)
    Db-->>Handler: commit
    Handler->>Broker: flush outgoing envelopes
    Listener->>Db: delete inbox envelope
```

Versions: this skill targets WolverineFx 4.x and later. Current documentation describes 6.x and 7.x; the core API shown here is stable across them, and version-specific behavior is marked inline. When upgrading across a major version, read the official migration guide first.

### Benefits

✅ Business state and outgoing messages commit atomically; no dual write
✅ Handlers are plain static methods that return messages, so unit tests need no mocks
✅ One programming model for in-process commands, durable local queues, and broker messaging
✅ Inbox, outbox, scheduled messages, dead letters, and saga state live in one durable store
✅ Multi-node safe: exactly one node recovers orphaned messages or runs a given agent
✅ Tracked sessions make asynchronous flows testable without sleeps

### What Wolverine outbox messaging is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Exactly-once delivery | The outbox gives at-least-once delivery | Idempotent consumers (see Idempotency below) |
| Event history and replay as the source of truth | Outbox rows are deleted after delivery | [eventstore](eventstore.md) |
| Synchronous request/response between services | Messaging adds latency and coupling to broker health | HTTP or gRPC |
| Cross-service ACID transactions | There is no global transaction | Sagas and compensation, see [event-driven-architecture](event-driven-architecture.md) |
| Bulk data pipelines | Per-message database writes are costly | Streaming platform or batch jobs |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Handler changes EF Core state and publishes events | `AutoApplyTransactions` and return the message | Middleware wraps `SaveChanges` and outbox flush together |
| Minimal API or controller needs reliable publish | `IDbContextOutbox<TDbContext>` | Same outbox outside a handler |
| Handler needs to send several message types | Tuple return or `OutgoingMessages` | Each element becomes a cascading message |
| Work must survive a restart but stays in-process | `UseDurableLocalQueues()` | Local queue messages stored in the inbox |
| Cross-service events over a broker | RabbitMQ with durable inbox and outbox endpoints | Survives broker and node failures |
| Run something later | `ScheduleAsync` or `DelayedFor` | Stored in the message store and polled |
| Long-running workflow with state | `Saga` | Saga state stored with business data |
| Tests need async completion | `TrackActivity().InvokeMessageAndWaitAsync` | Waits for all cascading work |
| Mixed team already invested in MassTransit | Keep MassTransit, see [masstransit-outbox-messaging](masstransit-outbox-messaging.md) | Do not run two outboxes for one message |

## Quick Reference

| Concern | API | Notes |
| --- | --- | --- |
| Host setup | `builder.UseWolverine(opts => ...)` | On `IHostApplicationBuilder` |
| Message storage | `opts.PersistMessagesWithPostgresql(conn, "wolverine")` | Schema name is the second argument |
| EF Core integration | `opts.Services.AddDbContextWithWolverineIntegration<T>(...)` | Registers the context and its transaction support |
| Transactional middleware | `opts.UseEntityFrameworkCoreTransactions()` | Call once; enables EF transactions and sagas |
| Auto transactions | `opts.Policies.AutoApplyTransactions()` | Replaces `[Transactional]` on each handler |
| Outbox outside handlers | `IDbContextOutbox<T>` | `SaveChangesAndFlushMessagesAsync` |
| Local queue durability | `opts.Policies.UseDurableLocalQueues()` | Applies to all local queues |
| Listener durability | `ListenToRabbitQueue("q").UseDurableInbox()` | Per endpoint, or `Policies.UseDurableInboxOnAllListeners()` |
| Sender durability | `PublishMessage<T>().ToRabbitExchange("x").UseDurableOutbox()` | Or `Policies.UseDurableOutboxOnAllSendingEndpoints()` |
| Retry policy | `opts.OnException<T>().RetryWithCooldown(...)` | Also `ScheduleRetry`, `Requeue`, `Discard`, `MoveToErrorQueue` |
| Durability mode | `opts.Durability.Mode` | `Balanced` (default), `Solo`, `MediatorOnly`, serverless modes |
| Schema management | `opts.UseEntityFrameworkCoreWolverineManagedMigrations()` | Or the `db-apply` command in deployment |
| Testing | `host.TrackActivity()` | `Wolverine.Tracking` namespace |
| CLI | `return await app.RunJasperFxCommands(args);` | `describe`, `db-apply`, `codegen write`, `resources`. Older versions: `RunOaktonCommands` |

## Structure

```
src/Orders/
├── Program.cs                         # Wolverine, EF Core, RabbitMQ registration
├── Common/
│   ├── Persistence/
│   │   └── OrdersDbContext.cs
│   └── Messaging/
│       ├── WolverineSetup.cs          # AddOrderMessaging() extension
│       └── Contracts/                 # shared integration events (records)
├── PlacingOrder/
│   └── v1/
│       ├── PlaceOrder.cs              # command record
│       ├── PlaceOrderHandler.cs       # static handler
│       └── PlaceOrderEndpoint.cs      # minimal API endpoint
├── Fulfillment/
│   └── OrderFulfillmentSaga.cs
└── tests/
    ├── Orders.UnitTests/              # handler tests, no host
    └── Orders.IntegrationTests/       # tracked sessions + Testcontainers
```

## Templates

### Registration

Core registration for PostgreSQL storage, EF Core transactions, durable local queues, and RabbitMQ. The connection strings come from configuration or secrets; never inline credentials.

```csharp
using JasperFx;
using JasperFx.Core;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.Postgresql;
using Wolverine.RabbitMQ;

var builder = WebApplication.CreateBuilder(args);

var postgres = builder.Configuration.GetConnectionString("orders")
    ?? throw new InvalidOperationException("Connection string 'orders' is missing.");

builder.UseWolverine(opts =>
{
    // Envelope tables live in their own schema, separate from business tables
    opts.PersistMessagesWithPostgresql(postgres, "wolverine");

    // The context is registered here so Wolverine can enroll it in the outbox transaction
    opts.Services.AddDbContextWithWolverineIntegration<OrdersDbContext>(
        x => x.UseNpgsql(postgres));

    opts.UseEntityFrameworkCoreTransactions();
    opts.Policies.AutoApplyTransactions();

    // Local queue messages are persisted until handled
    opts.Policies.UseDurableLocalQueues();

    // Every broker listener and sender goes through the inbox and outbox
    opts.Policies.UseDurableInboxOnAllListeners();
    opts.Policies.UseDurableOutboxOnAllSendingEndpoints();

    opts.UseRabbitMqUsingNamedConnection("rabbitmq")
        .AutoProvision();

    opts.PublishMessage<OrderPlaced>().ToRabbitExchange("orders.events");
    opts.ListenToRabbitQueue("orders.inventory-reservations");

    // Create or update envelope and business tables at startup (development convenience)
    opts.UseEntityFrameworkCoreWolverineManagedMigrations();
});

var app = builder.Build();
app.MapPost("/orders", PlaceOrderEndpoint.Handle);

return await app.RunJasperFxCommands(args);
```

Notes:

- Registering the `DbContext` through `AddDbContextWithWolverineIntegration` is what lets the middleware find it. Do not register it twice with plain `AddDbContext`.
- Handlers need no registration; Wolverine discovers them by convention (see below).
- From Wolverine 6.0, runtime code generation lives in the opt-in `WolverineFx.RuntimeCompilation` package. Apps using the default dynamic code generation must reference it, or pre-generate code with `dotnet run -- codegen write` and set `opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Static`. Static mode also suits Native AOT and faster cold starts.
- In production, do not rely on startup auto-migration. Run `dotnet run -- db-apply` (or `db-assert` to fail fast) as a deployment step, then start the nodes.

### The DbContext

Business entities stay in the context. Wolverine manages envelope tables itself and does not require entity mapping for them in the common case.

```csharp
using Microsoft.EntityFrameworkCore;

public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("orders");

        modelBuilder.Entity<Order>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.RowVersion).IsRowVersion();
        });

        modelBuilder.Entity<ProcessedMessage>(b =>
        {
            b.HasKey(x => new { x.MessageId, x.Consumer });
        });
    }
}

public sealed class Order
{
    public Guid Id { get; private set; }
    public Guid CustomerId { get; private set; }
    public OrderStatus Status { get; private set; }
    public DateTimeOffset PlacedAt { get; private set; }
    public uint RowVersion { get; private set; }

    private Order() { }

    public static Order Place(Guid customerId, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        CustomerId = customerId,
        Status = OrderStatus.Placed,
        PlacedAt = now
    };

    public void MarkPaid() => Status = OrderStatus.Paid;
}

public enum OrderStatus { Placed, Paid, Cancelled }

public sealed class ProcessedMessage
{
    public Guid MessageId { get; set; }
    public string Consumer { get; set; } = "";
    public DateTimeOffset ProcessedAt { get; set; }
}
```

See [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) for provider configuration, migrations, and concurrency tokens.

### Static handlers returning messages

Wolverine discovers handlers by convention: classes whose names end in `Handler` or `Consumer` (or that are marked `[WolverineHandler]`), with public methods named `Handle`, `Handles`, `Consume`, or `Consumes`. The first parameter is the message; everything else is injected per invocation, including the `DbContext`, `TimeProvider`, loggers, and `CancellationToken`.

```csharp
public sealed record PlaceOrder(Guid CustomerId, IReadOnlyList<OrderLine> Lines);
public sealed record OrderLine(Guid ProductId, int Quantity);
public sealed record OrderPlaced(Guid OrderId, Guid CustomerId, DateTimeOffset PlacedAt);

public static class PlaceOrderHandler
{
    // With AutoApplyTransactions, Wolverine opens the transaction, calls SaveChangesAsync
    // after this method returns, and flushes the returned OrderPlaced to the outbox in the same commit.
    public static OrderPlaced Handle(PlaceOrder command, OrdersDbContext db, TimeProvider clock)
    {
        var order = Order.Place(command.CustomerId, clock.GetUtcNow());
        db.Orders.Add(order);

        return new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt);
    }
}
```

Why static and returning: the method is a pure function of its inputs, so a unit test calls it and inspects the return value. The returned object is a cascading message; Wolverine routes it according to configured subscriptions, and it is not sent until the original handler succeeds and the transaction commits.

Do not call `db.SaveChangesAsync()` yourself in an auto-transactional handler. The middleware owns the commit.

### Cascading messages: tuples and OutgoingMessages

Return a tuple when the message types are fixed:

```csharp
public static (OrderPlaced, ReserveInventory) Handle(PlaceOrder command, OrdersDbContext db, TimeProvider clock)
{
    var order = Order.Place(command.CustomerId, clock.GetUtcNow());
    db.Orders.Add(order);

    return (
        new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt),
        new ReserveInventory(order.Id, command.Lines));
}
```

Use `OutgoingMessages` when the count or type varies. It is a collection of `object`; each item becomes a cascading message.

```csharp
public sealed record ReserveInventory(Guid OrderId, IReadOnlyList<OrderLine> Lines);
public sealed record SendReceipt(Guid OrderId);

public static OutgoingMessages Handle(PlaceOrder command, OrdersDbContext db, TimeProvider clock)
{
    var order = Order.Place(command.CustomerId, clock.GetUtcNow());
    db.Orders.Add(order);

    var outgoing = new OutgoingMessages
    {
        new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt),
        new ReserveInventory(order.Id, command.Lines)
    };

    // Delay a message: stored durably, then sent after the delay
    outgoing.Delay(new SendReceipt(order.Id), TimeSpan.FromMinutes(1));

    return outgoing;
}
```

Mixing a domain result with messages works too: a handler used by an HTTP endpoint can return `(Order, OrderPlaced)` where the first element is the response and the second is published.

### Outbox from a minimal API endpoint

Outside a handler, there is no middleware. Use `IDbContextOutbox<TDbContext>`: it exposes `DbContext`, the normal `IMessageBus` API, and `SaveChangesAndFlushMessagesAsync`.

```csharp
using Microsoft.AspNetCore.Http.HttpResults;
using Wolverine.EntityFrameworkCore;

public static class PlaceOrderEndpoint
{
    public static async Task<Created<OrderResponse>> Handle(
        PlaceOrderRequest request,
        IDbContextOutbox<OrdersDbContext> outbox,
        TimeProvider clock,
        CancellationToken ct)
    {
        var order = Order.Place(request.CustomerId, clock.GetUtcNow());
        outbox.DbContext.Orders.Add(order);

        await outbox.PublishAsync(new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt));

        // One database transaction for the rows and the outgoing envelopes, then flush to the broker
        await outbox.SaveChangesAndFlushMessagesAsync(ct);

        return TypedResults.Created($"/orders/{order.Id}", new OrderResponse(order.Id));
    }
}

public sealed record PlaceOrderRequest(Guid CustomerId);
public sealed record OrderResponse(Guid Id);
```

Calling `SaveChangesAndFlushMessagesAsync` more than once on the same scoped outbox (for example in a batching loop) requires opting in with `MultiFlushMode.AllowMultiples`; the default prevents accidental duplicate sends.

Another option is `IMessageBus.InvokeAsync(command)` from the endpoint so the handler's auto-transaction does the work; this keeps the endpoint a thin adapter and the handler testable.

### Transaction modes and multiple contexts

- Default mode (`Eager`) begins the EF transaction before the handler runs. It supports bulk operations and gives the strongest idempotency behavior.
- `TransactionMiddlewareMode.Lightweight` only uses `SaveChanges` as the transaction boundary; choose it when the handler treats the context purely as a unit of work.
- If a handler depends on more than one `DbContext`, Wolverine cannot infer which one owns the transaction and fails at startup. Designate the transactional context explicitly (see the "Selecting the Transactional DbContext" documentation section) or split the handler.
- Use `[Transactional]` per handler instead of `AutoApplyTransactions()` if only some handlers should be transactional.

### Durable local queues

A local queue runs handlers in-process on a bounded channel. Without durability, a crash loses queued work. With `UseDurableLocalQueues()`, every message published to a local queue is stored in the inbox until handled, so another node (or the same node after restart) picks it up.

```csharp
builder.UseWolverine(opts =>
{
    opts.Policies.UseDurableLocalQueues();

    // Tune one queue
    opts.LocalQueue("order-projections")
        .MaximumParallelMessages(4)
        .UseDurableInbox();
});
```

Use local queues for in-service fan-out (read-model updates, emails) where a broker adds no value. Pair this with the transactional outbox and the work is still tied to the originating commit.

### RabbitMQ transport

```csharp
builder.UseWolverine(opts =>
{
    opts.UseRabbitMqUsingNamedConnection("rabbitmq")
        .DeclareExchange("orders.events", ex =>
        {
            ex.ExchangeType = ExchangeType.Topic;
            ex.BindQueue("inventory.order-events", "order.*");
        })
        .AutoProvision();

    // Publisher: stored in the outbox, then sent to the exchange
    opts.PublishMessage<OrderPlaced>()
        .ToRabbitExchange("orders.events")
        .UseDurableOutbox();

    // Consumer: stored in the inbox, then handled
    opts.ListenToRabbitQueue("inventory.order-events")
        .PreFetchCount(50)
        .ListenerCount(2)
        .UseDurableInbox();
});
```

Guidelines:

- `ExchangeType` comes from `RabbitMQ.Client`. The Wolverine default exchange type is fanout.
- `AutoProvision()` declares exchanges, queues, and bindings at startup. Under .NET Aspire, add `.WaitFor(rabbitmq)` on the project resource so the broker is healthy first. In locked-down production, declare topology by infrastructure code and drop `AutoProvision()`.
- `UseDurableInbox()` on a listener persists each received message before handling it and acknowledges the broker afterwards; this is how a crash mid-handler loses nothing.
- Listener options such as `CircuitBreaker` pause a listener when the failure percentage exceeds a threshold, protecting a degraded downstream dependency.
- Use named connections (`UseRabbitMqUsingNamedConnection`) so Aspire or configuration supplies credentials; never embed them in code.

See [docker](../../dotnet-devops/references/docker.md) for running RabbitMQ and PostgreSQL locally.

### Idempotency and inbox deduplication

The outbox gives at-least-once delivery, so a consumer will eventually see a message twice. Layer defenses from cheapest to strongest:

1. **Natural idempotency.** Prefer operations that are safe to repeat: set status to `Paid` rather than increment a counter; upsert by business key.
2. **Durable inbox.** With `UseDurableInbox`, Wolverine tracks the envelope identity of persisted incoming messages and refuses to process the same envelope twice on the same listener. This catches broker redeliveries after a node crash.
3. **Business-level dedupe.** When the producer can republish the same logical event with a new envelope (retries after a timeout, upstream replay), key on a stable business or event ID inside the handler transaction.
4. **Declared deduplication.** Newer Wolverine releases (documented from 6.31) add `[Deduplicated]` handlers and a deduplication ID stamped on the envelope. Check the idempotency page for your version before relying on it.

A processed-message table written in the same transaction as the business effect is portable and explicit:

```csharp
public sealed record ReserveInventory(Guid MessageId, Guid OrderId, IReadOnlyList<OrderLine> Lines);

public static class ReserveInventoryHandler
{
    public static async Task<InventoryReserved?> Handle(
        ReserveInventory command,
        InventoryDbContext db,
        TimeProvider clock,
        CancellationToken ct)
    {
        const string consumer = nameof(ReserveInventoryHandler);

        // Insert-first: the primary key (MessageId, Consumer) rejects a duplicate in the same transaction
        var alreadyProcessed = await db.ProcessedMessages.AnyAsync(
            p => p.MessageId == command.MessageId && p.Consumer == consumer, ct);
        if (alreadyProcessed)
        {
            return null; // Wolverine ignores null cascading messages
        }

        db.ProcessedMessages.Add(new ProcessedMessage
        {
            MessageId = command.MessageId,
            Consumer = consumer,
            ProcessedAt = clock.GetUtcNow()
        });

        foreach (var line in command.Lines)
        {
            var stock = await db.Stock.SingleAsync(s => s.ProductId == line.ProductId, ct);
            stock.Reserve(line.Quantity);
        }

        return new InventoryReserved(command.OrderId);
    }
}
```

The `AnyAsync` check is an optimization; the primary key is the real guard. Two concurrent deliveries can both pass the check, but only one commits; the loser fails with a unique-violation exception, is retried, and then takes the early-return path. Carry a stable `MessageId` in the contract (the event ID), not the transport envelope ID, so deduplication survives republishing.

### Retries, error queues, and dead letters

Error policies are declarative. Wolverine evaluates rules in order; unmatched exceptions fall to the default (retry, then dead letter).

```csharp
builder.UseWolverine(opts =>
{
    // Transient infrastructure errors: short inline retries, then longer scheduled retries
    opts.OnException<NpgsqlException>()
        .RetryWithCooldown(
            TimeSpan.FromMilliseconds(50),
            TimeSpan.FromMilliseconds(250),
            TimeSpan.FromSeconds(1))
        .Then.ScheduleRetry(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1));

    // Optimistic concurrency conflicts: retry immediately, a few times
    opts.OnException<DbUpdateConcurrencyException>().RetryTimes(3);

    // Poison messages that can never succeed
    opts.OnException<InvalidOrderException>().Discard();

    // Downstream dependency is down: stop consuming for a while
    opts.OnException<HttpRequestException>().PauseThenRequeue(TimeSpan.FromMinutes(1));
});
```

Per-handler overrides use a static `Configure` method on the handler class:

```csharp
public static class ChargePaymentHandler
{
    public static void Configure(HandlerChain chain)
    {
        chain.OnException<PaymentGatewayTimeoutException>()
            .ScheduleRetry(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));
    }

    public static PaymentCaptured Handle(ChargePayment command, IPaymentGateway gateway) =>
        new(command.OrderId, gateway.Capture(command.OrderId));
}
```

Behavior to understand:

- A message that exhausts its policy is moved to a dead letter queue. For brokers with native dead letter queues (RabbitMQ), Wolverine uses them; the durable store keeps a copy where relevant. Dead letters can be queried, replayed, or discarded through Wolverine's dead-letter APIs and tooling.
- A message is only discarded when an explicit `Discard()` rule says so; otherwise it ends up dead-lettered.
- Since Wolverine 7.0, persisted dead letters expire by default (documented as 10 days out). Set `opts.Durability.DeadLetterQueueExpirationEnabled = false` or `opts.RestoreV6Defaults()` to keep older behavior, and monitor the dead-letter table size.
- Keep retry rules narrow (by exception type). A blanket retry on `Exception` retries bugs, wastes capacity, and hides defects.
- Retried handler runs re-execute the transaction, so handlers must be safe to run again (see Idempotency).

### Scheduled messages

Scheduled messages are persisted in the message store and released by a poller. With a durable store, they survive restarts and are picked up by whichever node holds the work.

```csharp
public sealed record ExpireReservation(Guid OrderId);

public static class PlaceOrderHandler
{
    public static (OrderPlaced, DeliveryMessage<ExpireReservation>) Handle(
        PlaceOrder command, OrdersDbContext db, TimeProvider clock)
    {
        var order = Order.Place(command.CustomerId, clock.GetUtcNow());
        db.Orders.Add(order);

        return (
            new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt),
            new ExpireReservation(order.Id).DelayedFor(TimeSpan.FromMinutes(15)));
    }
}
```

From application code: `await bus.ScheduleAsync(new ExpireReservation(id), TimeSpan.FromMinutes(15));`.

Tuning: `opts.Durability.ScheduledJobPollingTime` (default about five seconds) trades latency for polling cost on large fleets. Scheduled messages execute once even when several nodes poll, because the poll takes a per-database lock first. Never poll for "due" rows in application code; use the scheduler.

### Saga-lite workflows

A Wolverine `Saga` is a state document with handlers. Wolverine loads it by identity, runs the handler, and saves or deletes it in the same transaction as the cascading messages. This gives orchestration without a separate state-machine library.

```csharp
public sealed record StartFulfillment(Guid Id);
public sealed record PaymentCaptured(Guid Id);
public sealed record InventoryReserved(Guid Id);
public sealed record ShipOrder(Guid OrderId);
public sealed record FulfillmentTimeout(Guid Id) : TimeoutMessage(TimeSpan.FromMinutes(30));
public sealed record CancelOrder(Guid OrderId, string Reason);

public sealed class OrderFulfillmentSaga : Saga
{
    public Guid Id { get; set; }
    public bool IsPaid { get; set; }
    public bool IsStockReserved { get; set; }

    // A static Start method creates the saga; the timeout is a scheduled cascading message
    public static (OrderFulfillmentSaga, FulfillmentTimeout) Start(StartFulfillment start) =>
        (new OrderFulfillmentSaga { Id = start.Id }, new FulfillmentTimeout(start.Id));

    public ShipOrder? Handle(PaymentCaptured _)
    {
        IsPaid = true;
        return CompleteIfReady();
    }

    public ShipOrder? Handle(InventoryReserved _)
    {
        IsStockReserved = true;
        return CompleteIfReady();
    }

    public CancelOrder Handle(FulfillmentTimeout timeout)
    {
        MarkCompleted();
        return new CancelOrder(timeout.Id, "Fulfillment timed out");
    }

    // A late message for a finished saga lands here instead of failing. No-op by design;
    // Wolverine's built-in message logging already records that the message was handled.
    public static void NotFound(PaymentCaptured message) { }

    private ShipOrder? CompleteIfReady()
    {
        if (!IsPaid || !IsStockReserved) return null;

        MarkCompleted();
        return new ShipOrder(Id);
    }
}
```

Rules for sagas:

- The saga identity is the `Id` property on the saga and the message (or a `[SagaIdentity]` property). The same identity must be on every message that correlates.
- Sagas are persisted through the same EF Core context, so add the saga type to the context as an entity.
- Design every saga handler for duplicate and out-of-order messages: handlers must be idempotent and `NotFound` must be defined for messages that can arrive after completion.
- Always add a timeout message; a saga without one is a leak waiting to happen.
- Prefer a saga only for processes with real state and timeouts. A reaction chain (A then B then C) is plain choreography with handlers.

### Multi-node durability and agents

In the default `Balanced` mode, every node registers itself in the message store. A leader is elected, and the leader assigns agents (for example, durability agents per database or exclusive listeners) to live nodes. If a node dies, its orphaned inbox and outbox rows are reassigned and recovered by a surviving node. There is no external coordinator and no sticky routing to configure.

```csharp
builder.UseWolverine(opts =>
{
    // Default; shown for clarity
    opts.Durability.Mode = DurabilityMode.Balanced;

    // Tests and local single-process runs: skip leader election and recovery coordination
    // opts.Durability.Mode = DurabilityMode.Solo;

    // How often scheduled messages are polled; raise it on large fleets with loose latency needs
    opts.Durability.ScheduledJobPollingTime = TimeSpan.FromSeconds(10);
});
```

Other modes: `MediatorOnly` (no persistence; in-process mediator use), and serverless modes for short-lived hosts where background recovery loops are inappropriate. Use `Solo` in integration tests to remove startup delays.

Operational notes:

- All nodes of one service share one message store and one schema name. Different services must use different schemas, or different databases, so they do not recover each other's envelopes.
- Ordering is not guaranteed across nodes. Use a sequential listener (`opts.ListenToRabbitQueue("q").Sequential()`) or a single-active consumer when ordering matters.
- A message database that cannot be reached pauses listeners; check the main store first when listeners are stopped.
- Use `dotnet run -- describe` to print the resolved topology, endpoints, handlers, and durability settings.

### Logging handlers

Handlers and sagas do not inject `ILogger` to log "received", "handled", or "ignored". Wolverine already writes structured logs for every message it processes (envelope ID, message type, correlation, destination) and exposes the level per outcome as policy, which is the equivalent of a MediatR `LoggingBehavior`. Set it once at startup:

```csharp
builder.Host.UseWolverine(opts =>
{
    opts.Policies.LogMessageStarting(LogLevel.Debug);        // "starting" line: noisy, keep at Debug
    opts.Policies.MessageSuccessLogLevel(LogLevel.Information);
    opts.Policies.MessageExecutionLogLevel(LogLevel.Debug);  // execution detail per handler
});
```

Override per message type where one is high-volume (heartbeats, projections) by setting `SuccessLogLevel` and `ProcessingLogLevel` on the handler chain from a static `Configure(HandlerChain chain)` method on the handler. Failures are not logged by handlers either: the error policies in [Retries, error queues, and dead letters](#retries-error-queues-and-dead-letters) retry, move to the dead-letter store, and log the exception once; alert on dead-letter growth.

If a team needs an extra, application-specific line (for example, a business milestone), write it as a domain-meaningful message or metric, not as start/end noise. Scope and trace context come from the envelope and the `Wolverine` activity source, so there is no hand-written correlation scope.

### Observability

Wolverine emits traces and metrics through OpenTelemetry sources named `Wolverine`. Envelopes carry the trace context, so a trace follows a message from the HTTP request through the outbox, the broker, and the consumer.

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource("Wolverine")
        .AddAspNetCoreInstrumentation()
        .AddNpgsql()
        .AddOtlpExporter())
    .WithMetrics(metrics => metrics
        .AddMeter("Wolverine")
        .AddAspNetCoreInstrumentation()
        .AddOtlpExporter());
```

Alert on: age of the oldest unsent outbox row, dead-letter count, listener pauses and circuit-breaker trips, and handler failure rate. See [open-telemetry](../../dotnet-api/references/open-telemetry.md) for exporter, sampling, and collector setup.

### Wolverine compared with MediatR

| Aspect | Wolverine | MediatR |
| --- | --- | --- |
| In-process mediator | `bus.InvokeAsync` | `mediator.Send` |
| Handler shape | Static methods, flexible signatures, method injection | `IRequestHandler<,>` class |
| Messaging and brokers | Built in (RabbitMQ, Kafka, Azure Service Bus, SQS, and more) | None; add another library |
| Outbox and inbox | Built in with EF Core and PostgreSQL, SQL Server, and others | None |
| Cross-cutting behavior | Middleware compiled into generated handler code; message logging as built-in policy | `IPipelineBehavior<,>` at runtime; logging is a behavior you write |
| Retries, scheduling, sagas | Built in | None |
| Cost model | Code generation; fewer allocations and no reflection at invocation | Runtime resolution through the container |
| Licensing | MIT | Newer major versions use a commercial license for larger organizations (verify current terms) |

Choose Wolverine when you want mediator and messaging in one model. Keep MediatR when you only need an in-process pipeline and already own the infrastructure around it. See [mediatr](../../dotnet-api/references/mediatr.md) and [cqrs](cqrs.md).

Mixing: it is acceptable to migrate gradually, but never publish one event through two outboxes. A command handled by MediatR can still hand an event to `IDbContextOutbox`.

## Testing

### Unit-testing handlers

Static handlers with return values need no framework:

```csharp
public sealed class PlaceOrderHandlerTests
{
    [Fact]
    public void Handle_adds_order_and_returns_event()
    {
        var options = new DbContextOptionsBuilder<OrdersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var db = new OrdersDbContext(options);
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));
        var customerId = Guid.NewGuid();

        var result = PlaceOrderHandler.Handle(new PlaceOrder(customerId, []), db, clock);

        Assert.Equal(customerId, result.CustomerId);
        Assert.Equal(clock.GetUtcNow(), result.PlacedAt);
        Assert.Single(db.ChangeTracker.Entries<Order>());
    }
}
```

`FakeTimeProvider` comes from `Microsoft.Extensions.Time.Testing`. In-memory EF is acceptable for pure unit tests; use a real PostgreSQL for anything involving transactions, constraints, or the outbox.

### Tracked sessions with a real host

A tracked session runs an action and waits until all resulting message activity, including cascaded and locally routed messages, completes. It rethrows handler exceptions as an `AggregateException`, so failures are not silent.

```csharp
using Wolverine.Tracking;

public sealed class PlaceOrderFlowTests(OrdersAppFixture fixture) : IClassFixture<OrdersAppFixture>
{
    [Fact]
    public async Task Placing_an_order_persists_it_and_publishes_event()
    {
        var customerId = Guid.NewGuid();

        var session = await fixture.Host.InvokeMessageAndWaitAsync(
            new PlaceOrder(customerId, [new OrderLine(Guid.NewGuid(), 2)]));

        var placed = session.Sent.SingleMessage<OrderPlaced>();
        Assert.Equal(customerId, placed.CustomerId);

        await using var scope = fixture.Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        Assert.True(await db.Orders.AnyAsync(o => o.Id == placed.OrderId));
    }

    [Fact]
    public async Task Scheduled_expiry_can_be_fast_forwarded()
    {
        var session = await fixture.Host
            .TrackActivity()
            .Timeout(TimeSpan.FromSeconds(30))
            .ExecuteAndWaitAsync(bus => bus.InvokeAsync(
                new PlaceOrder(Guid.NewGuid(), [new OrderLine(Guid.NewGuid(), 1)])));

        Assert.Single(session.Scheduled.MessagesOf<ExpireReservation>());
    }
}
```

### Fixture with PostgreSQL and no broker

```csharp
using Testcontainers.PostgreSql;

public sealed class OrdersAppFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    public IHost Host { get; private set; } = default!;

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();

        Host = await Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
            .UseWolverine(opts =>
            {
                var cs = _postgres.GetConnectionString();
                opts.Durability.Mode = DurabilityMode.Solo;
                opts.PersistMessagesWithPostgresql(cs, "wolverine");
                opts.Services.AddDbContextWithWolverineIntegration<OrdersDbContext>(x => x.UseNpgsql(cs));
                opts.UseEntityFrameworkCoreTransactions();
                opts.Policies.AutoApplyTransactions();
                opts.UseEntityFrameworkCoreWolverineManagedMigrations();
                // No RabbitMQ: outgoing messages are still captured by the tracked session
            })
            .StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Host.StopAsync();
        Host.Dispose();
        await _postgres.DisposeAsync();
    }
}
```

When testing a full web application with `WebApplicationFactory`, call `services.DisableAllExternalWolverineTransports()` in the test services so the app does not try to reach the broker, and use `.IncludeExternalTransports()` on the tracker only for tests that deliberately cover the broker. See [integration-testing](../../dotnet-testing/references/integration-testing.md).

What to cover:

- The outgoing message appears in the tracked session when the transaction commits.
- Nothing is sent and no row is written when the handler throws (assert both).
- Duplicate delivery of the same business message yields one effect.
- Retry policies with a failing then succeeding dependency.
- A saga reaches completion and ignores late messages.

## Critical Rules

1. Return messages from handlers or use `IDbContextOutbox`; never call a broker client directly. Direct publishes bypass the transaction and can be lost or sent for rolled-back data.
2. Register the `DbContext` with `AddDbContextWithWolverineIntegration` and enable `UseEntityFrameworkCoreTransactions`. Without it, no transactional middleware attaches.
3. Do not call `SaveChangesAsync` in auto-transactional handlers; the middleware owns the commit, and a second save splits the unit of work.
4. Make every consumer idempotent. The outbox and the broker both deliver at least once.
5. Use durable inbox on listeners and durable outbox on senders (or the policy helpers). A non-durable endpoint loses messages when the process dies.
6. Give each service its own envelope schema or database. Shared schemas let one service recover another's messages.
7. Keep message contracts additive and versioned. Consumers on old code must tolerate new optional fields.
8. Keep handlers short and free of remote calls inside the transaction. A long-held transaction blocks the connection pool and delays delivery.
9. Scope retry policies to specific exception types and put limits on retries. Dead-letter the rest and alert on dead-letter growth.
10. Run schema migration (`db-apply`) before nodes start in production. Do not rely on auto-creation under concurrent rollout.
11. Use `Solo` durability mode and an isolated schema in tests. Shared state across tests causes flakiness.
12. Inject `TimeProvider`; do not call `DateTimeOffset.UtcNow` in handlers or sagas. Scheduled and timeout logic cannot be tested otherwise.
13. Configure message logging once with the Wolverine logging policies. Handlers and sagas do not inject `ILogger` for received, handled, ignored, or failed lines.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: publish outside the transaction; a crash between the two lines loses or fabricates the event
await db.SaveChangesAsync(ct);
await bus.PublishAsync(new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt));

// ✅ CORRECT: return the message; the outbox commits it with the change
return new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt);

// ❌ WRONG: same event published directly and also returned, so it is sent twice
public static async Task<OrderPlaced> Handle(PlaceOrder command, IMessageBus bus)
{
    var evt = new OrderPlaced(Guid.CreateVersion7(), command.CustomerId, DateTimeOffset.UtcNow);
    await bus.PublishAsync(evt);
    return evt;
}

// ✅ CORRECT: one delivery path, the outbox
public static OrderPlaced Handle(PlaceOrder command, TimeProvider clock) =>
    new(Guid.CreateVersion7(), command.CustomerId, clock.GetUtcNow());

// ❌ WRONG: broker transport without a persisted store; queued messages vanish on restart
opts.UseRabbitMq(connectionString);

// ✅ CORRECT: PostgreSQL store, durable local queues, durable endpoints
opts.PersistMessagesWithPostgresql(connectionString, "wolverine");
opts.Policies.UseDurableLocalQueues();
opts.Policies.UseDurableOutboxOnAllSendingEndpoints();
opts.Policies.UseDurableInboxOnAllListeners();

// ❌ WRONG: manual SaveChangesAsync in an auto-transactional handler splits the unit of work
public static async Task<OrderPlaced> Handle(PlaceOrder cmd, OrdersDbContext db, CancellationToken ct)
{
    db.Orders.Add(order);
    await db.SaveChangesAsync(ct);
    return new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt);
}

// ✅ CORRECT: let the middleware save and flush together
public static OrderPlaced Handle(PlaceOrder cmd, OrdersDbContext db, TimeProvider clock)
{
    db.Orders.Add(order);
    return new OrderPlaced(order.Id, order.CustomerId, order.PlacedAt);
}

// ❌ WRONG: consumer inserts blindly, so a redelivery creates a duplicate shipment
public static void Handle(OrderPlaced evt, ShippingDbContext db) =>
    db.Shipments.Add(new Shipment(evt.OrderId));

// ✅ CORRECT: unique key on OrderId plus a check; repeated delivery is a no-op
public static async Task Handle(OrderPlaced evt, ShippingDbContext db, CancellationToken ct)
{
    if (await db.Shipments.AnyAsync(s => s.OrderId == evt.OrderId, ct)) return;
    db.Shipments.Add(new Shipment(evt.OrderId));
}

// ❌ WRONG: blanket retry on every exception retries bugs forever and hides poison messages
opts.OnException<Exception>().RetryTimes(100);

// ✅ CORRECT: retry only transient errors, discard known-bad input, dead-letter the rest
opts.OnException<NpgsqlException>().RetryWithCooldown(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1));
opts.OnException<InvalidOrderException>().Discard();

// ❌ WRONG: polling the table for due work in a hosted service duplicates the scheduler and races across nodes
while (!stoppingToken.IsCancellationRequested)
{
    var due = await db.Reminders.Where(r => r.DueAt <= clock.GetUtcNow()).ToListAsync(stoppingToken);
    await Task.Delay(1000, stoppingToken);
}

// ✅ CORRECT: schedule a message; Wolverine stores and releases it exactly once
return new SendReminder(order.Id).DelayedFor(TimeSpan.FromHours(24));

// ❌ WRONG: two services share one envelope schema, so each recovers the other's messages
opts.PersistMessagesWithPostgresql(shared, "wolverine"); // in Orders
opts.PersistMessagesWithPostgresql(shared, "wolverine"); // in Inventory

// ✅ CORRECT: one schema per service
opts.PersistMessagesWithPostgresql(shared, "orders_wolverine");     // in Orders
opts.PersistMessagesWithPostgresql(shared, "inventory_wolverine");  // in Inventory

// ❌ WRONG: Thread.Sleep or Task.Delay in async tests to wait for cascading messages
await bus.PublishAsync(new PlaceOrder(customerId, lines));
await Task.Delay(2000);

// ✅ CORRECT: tracked session waits for all resulting activity and surfaces handler exceptions
var session = await host.InvokeMessageAndWaitAsync(new PlaceOrder(customerId, lines));
session.Sent.SingleMessage<OrderPlaced>();

// ❌ WRONG: remote HTTP call inside the transactional handler holds the connection and transaction open
public static async Task<OrderPlaced> Handle(PlaceOrder cmd, OrdersDbContext db, HttpClient http)
{
    var price = await http.GetFromJsonAsync<decimal>("https://pricing.internal/quote");
    db.Orders.Add(Order.Place(cmd.CustomerId, DateTimeOffset.UtcNow));
    return new OrderPlaced(Guid.NewGuid(), cmd.CustomerId, DateTimeOffset.UtcNow);
}

// ✅ CORRECT: fetch data before the command is sent, or model the call as its own message with a result
public sealed record PlaceOrder(Guid CustomerId, decimal QuotedPrice);
```

## Agent Gotchas

1. Do not add `SaveChangesAsync` to handlers once `AutoApplyTransactions()` is enabled. Agents copy MediatR habits.
2. Do not register the `DbContext` with plain `AddDbContext` and also Wolverine integration. Use one registration.
3. Do not inject `IPublishEndpoint` or `IBus` (MassTransit types) in Wolverine code. Wolverine uses `IMessageBus` and `IDbContextOutbox<T>`.
4. Do not make handlers instance classes with constructor-injected services by default. Static methods with parameter injection are the idiomatic, testable form.
5. Do not use `IRequestHandler<,>`. Wolverine handlers need no interface or registration.
6. Do not forget the `WolverineFx.RuntimeCompilation` package (6.0 and later) when relying on dynamic code generation.
7. Do not assume `UseRabbitMq` makes anything durable. Durability needs a configured message store and durable endpoints.
8. Do not create the sender and listener for the same queue with different durability. Align inbox and outbox settings on both sides.
9. Do not assert via `Task.Delay`. Use tracked sessions.
10. Do not invent API names for deduplication or fault events. Confirm them against the documentation for the installed version.
11. Do not hand-edit generated handler code. If it must be inspected, use `dotnet run -- codegen preview`.
12. Do not return `Task<object>` or leak entities from handlers. Return small immutable message records.
13. Do not add `ILogger<T>` to handlers or saga `NotFound` methods to log start, end, or "ignored". Use the logging policies; see Logging handlers.

## Prerequisites

- .NET 10+ SDK, C# 14++
- `WolverineFx`, `WolverineFx.EntityFrameworkCore`, `WolverineFx.Postgresql`, `WolverineFx.RabbitMQ` (all at the same Wolverine version; verify the current stable version on NuGet)
- `WolverineFx.RuntimeCompilation` when on 6.0 or later and using dynamic code generation
- `Npgsql.EntityFrameworkCore.PostgreSQL` matching the EF Core 10 line
- `Microsoft.Extensions.Time.Testing`, `Testcontainers.PostgreSql`, xUnit v3 for tests (its `IAsyncLifetime` returns `ValueTask`)
- PostgreSQL 14 or later and RabbitMQ 3.13 or later for local development (see [docker](../../dotnet-devops/references/docker.md))
- OpenTelemetry packages for tracing and metrics

## Knowledge Sources

- Wolverine documentation: durable messaging, EF Core outbox and inbox, transactional middleware, cascading messages, error handling, dead-letter storage, idempotency, sagas, RabbitMQ listening and publishing, test automation, troubleshooting and leadership election, and the migration guide.
- Jeremy Miller's Critter Stack material on the transactional outbox and why it matters, paraphrased.
- Wolverine documentation, logging: built-in message logging, per-policy and per-chain log levels (`LogMessageStarting`, `MessageSuccessLogLevel`, `MessageExecutionLogLevel`, `HandlerChain.SuccessLogLevel`).
- Microservices patterns on the transactional outbox and idempotent receiver (Chris Richardson), paraphrased.

Not independently verified: exact names and defaults of the logging policy methods on the installed Wolverine version (`LogMessageStarting`, `MessageSuccessLogLevel`, `MessageExecutionLogLevel`, `HandlerChain.SuccessLogLevel`/`ProcessingLogLevel`) and whether the dead-letter path logs the exception once; exact signatures of `OutgoingMessages.Delay`, `PauseThenRequeue`, `Sequential()`, `ScheduleAsync(message, TimeSpan)`, `DisableAllExternalWolverineTransports`, and `HandlerChain.OnException`; names of serverless durability modes; table names inside the envelope schema; the 10-day dead-letter default and the 6.31 deduplication feature (taken from documentation that may have moved on); MediatR's current license terms.

## Related Skills

- [masstransit-outbox-messaging](masstransit-outbox-messaging.md) - Same pattern with MassTransit
- [event-driven-architecture](event-driven-architecture.md) - Event design, idempotency, choreography versus orchestration
- [cqrs](cqrs.md) - Command and query separation that handlers implement
- [eventstore](eventstore.md) - Durable event history versus transient outbox messages
- [microservice](microservice.md) - Service boundaries and inter-service communication
- [ddd](ddd.md) - Aggregates and domain events that feed the outbox
- [vertical-slice-architecture](vertical-slice-architecture.md) - Slice layout that Wolverine handlers fit into
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - Database context setup
- [mediatr](../../dotnet-api/references/mediatr.md) - In-process mediator comparison
- [open-telemetry](../../dotnet-api/references/open-telemetry.md) - Traces and metrics for message flows
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Testcontainers and host fixtures
- [docker](../../dotnet-devops/references/docker.md) - Local PostgreSQL and RabbitMQ

## References

- [Wolverine documentation](https://wolverinefx.net/)
- [Durable messaging](https://wolverinefx.net/guide/durability/)
- [Transactional inbox and outbox with EF Core](https://wolverinefx.net/guide/durability/efcore/outbox-and-inbox.html)
- [EF Core transactional middleware](https://wolverinefx.net/guide/durability/efcore/transactional-middleware.html)
- [Cascading messages](https://wolverinefx.net/guide/handlers/cascading.html)
- [Error handling](https://wolverinefx.net/guide/handlers/error-handling.html)
- [Idempotent message delivery](https://wolverinefx.net/guide/durability/idempotency.html)
- [Sagas](https://wolverinefx.net/guide/durability/sagas.html)
- [RabbitMQ transport](https://wolverinefx.net/guide/messaging/transports/rabbitmq/)
- [Test automation support](https://wolverinefx.net/guide/testing.html)
- [Migration guide](https://wolverinefx.net/guide/migration)
- [Transactional outbox pattern (microservices.io)](https://microservices.io/patterns/data/transactional-outbox.html)
