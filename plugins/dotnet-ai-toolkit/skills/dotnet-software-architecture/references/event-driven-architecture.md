| Field | Value |
| --- | --- |
| name | event-driven-architecture |
| description | Event-driven design for .NET 10+ services: domain events versus integration events, event notification versus event-carried state transfer, choreography versus orchestration, sagas and process managers, transactional outbox and inbox, idempotent consumers, ordering and partitioning, contract versioning, retries and dead-letter handling, eventual-consistency UX, correlation and trace propagation, broker choice (RabbitMQ, Kafka, Azure Service Bus), CloudEvents, AsyncAPI, and testing. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.EntityFrameworkCore, Npgsql.EntityFrameworkCore.PostgreSQL, RabbitMQ.Client 7+, Confluent.Kafka, Azure.Messaging.ServiceBus, CloudNative.CloudEvents, Testcontainers |
| source | Microsoft Learn event-driven architecture style, idempotent consumer, competing consumers; Chris Richardson (transactional outbox, saga); Martin Fowler (event notification, event-carried state transfer); meysamhadeli (booking-microservices); Oskar Dudycz; Gregor Hohpe; CloudEvents and AsyncAPI specifications; broker documentation; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Event-Driven Architecture

## Overview

In an event-driven system a service records that something happened and publishes that fact. Other services subscribe and react on their own schedule. The producer does not know who listens, and a slow or failed consumer does not block the producer. This lowers temporal coupling and lets each service scale, fail, and recover independently.

The price is real: delivery is at-least-once, messages can arrive late or out of order, state is eventually consistent, and a business flow is spread across services. You pay that price with a small set of patterns, all covered here: **outbox** (publish reliably), **inbox / idempotent consumer** (receive safely), **versioned contracts** (evolve safely), **dead-letter handling** (fail safely), and **correlation** (see what happened).

### Benefits

✅ Producers and consumers deploy, scale, and fail independently
✅ New consumers join without changing the producer
✅ Load spikes are absorbed by the broker instead of propagating as timeouts
✅ A durable log of facts supports auditing, replay, and new read models
✅ Long business flows survive restarts when modeled as sagas

### What event-driven design is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| A caller that needs an answer now (price quote, validation) | Events are fire-and-forget facts, not requests | Synchronous HTTP or gRPC, see [microservice](microservice.md) |
| Strong cross-service consistency in one step | There is no distributed transaction | Saga with compensation, or merge the services |
| Internal calls inside one process | Brokers add latency and failure modes | In-process domain events or direct calls, see [ddd](ddd.md) |
| Storing state as a sequence of events | Different goal: the log is the database | Event sourcing, see [eventstore](eventstore.md) |
| Making reads fast | Events feed read models, they are not queries | [cqrs](cqrs.md) projections |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| React to a change inside the same service and transaction | Domain event, dispatched in process | Cheap, consistent, never leaves the process |
| Tell other services something happened | Integration event via outbox | Reliable, versioned, stable contract |
| Consumers only need to know "something changed" | Event notification (thin event, ID only) | Small contract; consumer calls back for data |
| Consumers need data and must keep working when the source is down | Event-carried state transfer (fat event) | No callback, local replica |
| Few services, simple flow, teams fine with implicit flow | Choreography | No central coordinator to build or own |
| Many steps, compensation, timeouts, visibility needed | Orchestration (saga / process manager) | Flow is explicit, testable, observable |
| Same event may be delivered twice | Inbox table or natural idempotency | At-least-once is the norm |
| Per-entity order matters | Partition key or session ID = aggregate ID, plus version check | Order exists only inside a partition |
| Event shape must change | Additive change, or new version type with a parallel period | Consumers upgrade on their own timeline |
| A message fails repeatedly | Bounded retries, then dead-letter queue and alert | Stops a poison message blocking the queue |
| User needs feedback after an async command | `202 Accepted` + status resource, or push notification | Honest about eventual consistency |
| Heavy replay, multiple independent consumer groups, high throughput | Kafka | Retained log, consumer groups |
| Work queues, routing, per-message ack, low latency | RabbitMQ | Flexible routing, mature queues |
| Azure-hosted, sessions, scheduled delivery, managed ops | Azure Service Bus | Sessions, duplicate detection, DLQ built in |

## Quick Reference

| Concern | Pattern | Key detail |
| --- | --- | --- |
| Name | Past tense, business language: `OrderPlaced` | A fact, not a command (`PlaceOrder` is a command) |
| Identity | `EventId` (GUID, stable across retries) | Dedup key; never regenerate on redelivery |
| Publish | Transactional outbox | Business write and outbox row in one DB transaction |
| Consume | Inbox row + business change in one transaction | Unique `(MessageId, Consumer)` |
| Ordering | Partition key / session ID = aggregate ID | Global order does not exist |
| Contract | Additive changes, tolerant reader | Never rename or remove fields |
| Failure | Retry with backoff, then dead-letter | Alert on DLQ depth |
| Tracing | `traceparent` + correlation ID + causation ID in headers | Producer span and consumer span linked |
| Documentation | AsyncAPI for channels and messages | Contract-first, reviewed in PRs |
| Envelope | CloudEvents for cross-organization or multi-broker | `id`, `source`, `type`, `specversion` required |

## Structure

```
src/{Service}/
├── Domain/
│   └── Orders/
│       ├── Order.cs                       # aggregate, raises domain events
│       └── Events/OrderPlaced.cs          # domain event (internal)
├── Application/
│   └── Orders/
│       └── PlaceOrder/
│           ├── PlaceOrderHandler.cs
│           └── OrderPlacedDomainHandler.cs   # maps domain event -> integration event
├── Contracts/                              # separate assembly, published as package
│   └── Orders/
│       ├── OrderPlacedV1.cs
│       └── OrderShippedV1.cs
├── Messaging/
│   ├── Outbox/
│   │   ├── OutboxMessage.cs
│   │   ├── OutboxRelay.cs                  # BackgroundService
│   │   └── IMessagePublisher.cs
│   ├── Inbox/
│   │   └── InboxMessage.cs
│   ├── Consumers/
│   │   └── PaymentCapturedConsumer.cs
│   └── Telemetry/
│       └── MessagingTelemetry.cs           # ActivitySource, propagation
├── Sagas/
│   └── OrderFulfillmentSaga.cs
└── Persistence/
    └── ServiceDbContext.cs
docs/asyncapi.yaml                           # channel and message contracts
```

## Templates

### Domain events versus integration events

| | Domain event | Integration event |
| --- | --- | --- |
| Audience | Same bounded context | Other services and teams |
| Transport | In process, before or during commit | Broker, after commit via outbox |
| Shape | Rich, may reference domain types | Flat, primitives only, no domain types |
| Stability | Free to refactor | Public contract, versioned |
| Failure | Fails the transaction | Retried, dead-lettered |
| Name | `OrderPlaced` (internal) | `OrderPlacedV1` (public, versioned) |

Never publish a domain event type across a service boundary. Map it to a deliberate contract.

```csharp
namespace Orders.Domain;

public interface IDomainEvent { DateTimeOffset OccurredAt { get; } }

public abstract class AggregateRoot
{
    private readonly List<IDomainEvent> _events = [];

    public IReadOnlyList<IDomainEvent> DomainEvents => _events;

    protected void Raise(IDomainEvent e) => _events.Add(e);

    public IReadOnlyList<IDomainEvent> DequeueDomainEvents()
    {
        var snapshot = _events.ToArray();
        _events.Clear();
        return snapshot;
    }
}

public sealed record OrderPlaced(Guid OrderId, Guid CustomerId, decimal Total, string Currency, DateTimeOffset OccurredAt)
    : IDomainEvent;

public sealed class Order : AggregateRoot
{
    private Order() { }

    public Guid Id { get; private set; }
    public Guid CustomerId { get; private set; }
    public decimal Total { get; private set; }
    public string Currency { get; private set; } = "";
    public OrderStatus Status { get; private set; }

    public static Order Place(Guid customerId, decimal total, string currency, TimeProvider clock)
    {
        var order = new Order
        {
            Id = Guid.CreateVersion7(),
            CustomerId = customerId,
            Total = total,
            Currency = currency,
            Status = OrderStatus.Placed
        };
        order.Raise(new OrderPlaced(order.Id, customerId, total, currency, clock.GetUtcNow()));
        return order;
    }
}

public enum OrderStatus { Placed, Paid, Shipped, Cancelled }
```

The public contract lives in its own assembly and carries only primitives:

```csharp
namespace Orders.Contracts;

public interface IIntegrationEvent
{
    Guid EventId { get; }
    DateTimeOffset OccurredAt { get; }
}

public sealed record OrderPlacedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid OrderId,
    Guid CustomerId,
    decimal Total,
    string Currency) : IIntegrationEvent;
```

### Event notification versus event-carried state transfer

| | Event notification | Event-carried state transfer |
| --- | --- | --- |
| Payload | IDs and the fact only | The data consumers need |
| Consumer behavior | Calls back to the producer for details | Updates its own local copy |
| Coupling | Runtime coupling on the producer's API | Contract coupling on the schema |
| Availability | Consumer degrades when the producer is down | Consumer keeps working |
| Contract size | Small and stable | Larger, changes more often |
| Staleness | Callback returns current data | Replica can lag |
| Pick it when | Data is large, sensitive, or changes meaning | Consumer needs the data to serve its own reads |

```csharp
// Notification: thin event, the consumer calls back when it needs more.
public sealed record OrderShippedV1(Guid EventId, DateTimeOffset OccurredAt, Guid OrderId) : IIntegrationEvent;

// Event-carried state transfer: the consumer can build a local replica from this alone.
public sealed record CustomerChangedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid CustomerId,
    long Version,            // monotonically increasing per customer
    string DisplayName,
    string Email,
    bool IsDeleted) : IIntegrationEvent;
```

The consumer applies a state-transfer event only when its version is newer. This makes duplicates and out-of-order delivery harmless:

```csharp
public sealed class CustomerChangedConsumer(ShippingDbContext db)
{
    public async Task HandleAsync(CustomerChangedV1 e, CancellationToken ct)
    {
        var updated = await db.CustomerReplicas
            .Where(c => c.Id == e.CustomerId && c.Version < e.Version)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.DisplayName, e.DisplayName)
                .SetProperty(c => c.Email, e.Email)
                .SetProperty(c => c.IsDeleted, e.IsDeleted)
                .SetProperty(c => c.Version, e.Version), ct);

        if (updated == 0 && !await db.CustomerReplicas.AnyAsync(c => c.Id == e.CustomerId, ct))
        {
            db.CustomerReplicas.Add(new CustomerReplica
            {
                Id = e.CustomerId,
                DisplayName = e.DisplayName,
                Email = e.Email,
                IsDeleted = e.IsDeleted,
                Version = e.Version
            });
            await db.SaveChangesAsync(ct);   // a racing insert raises a unique violation: let the retry run again
        }
    }
}
```

Carry only what consumers need. A fat event that copies the whole aggregate leaks internal structure and personal data to every subscriber.

### Transactional outbox

The dual-write problem: saving to the database and publishing to a broker are two systems. A crash between them loses the event or publishes one for a rolled-back change. The outbox writes the event into the **same database transaction** as the business change; a relay publishes it afterward. Delivery is at-least-once, so consumers must be idempotent.

```csharp
namespace Orders.Messaging.Outbox;

public sealed class OutboxMessage
{
    public Guid Id { get; init; }                   // becomes the broker message ID and EventId
    public required string Type { get; init; }      // "orders.order-placed.v1"
    public required string Payload { get; init; }   // JSON
    public required string RoutingKey { get; init; }// partition key / session ID, usually the aggregate ID
    public string? CorrelationId { get; init; }
    public string? CausationId { get; init; }
    public string? TraceParent { get; init; }
    public DateTimeOffset OccurredOn { get; init; }
    public DateTimeOffset? ProcessedOn { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}
```

Translate domain events into outbox rows inside `SaveChangesAsync`, so both land in one commit:

```csharp
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Orders.Persistence;

public readonly record struct OutboundEvent(IIntegrationEvent Event, string RoutingKey);

public interface IIntegrationEventMapper
{
    IEnumerable<OutboundEvent> Map(IDomainEvent domainEvent);
}

public sealed class ServiceDbContext(
    DbContextOptions<ServiceDbContext> options,
    IIntegrationEventMapper mapper,
    ICorrelationContext correlation,
    TimeProvider clock) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox_messages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.HasIndex(x => x.OccurredOn).HasFilter("processed_on IS NULL");
        });
        b.Entity<InboxMessage>(e =>
        {
            e.ToTable("inbox_messages");
            e.HasKey(x => new { x.MessageId, x.Consumer });
        });
    }

    public override async Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        var domainEvents = ChangeTracker.Entries<AggregateRoot>()
            .SelectMany(e => e.Entity.DequeueDomainEvents())
            .ToList();

        foreach (var domainEvent in domainEvents)
        {
            // The mapper returns the contract plus its partition key (for example the aggregate ID).
            foreach (var (integrationEvent, routingKey) in mapper.Map(domainEvent))
            {
                OutboxMessages.Add(new OutboxMessage
                {
                    Id = integrationEvent.EventId,
                    Type = integrationEvent.GetType().GetCustomAttribute<MessageTypeAttribute>()!.Name,
                    Payload = JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType(), JsonDefaults.Options),
                    RoutingKey = routingKey,
                    CorrelationId = correlation.CorrelationId,
                    CausationId = correlation.CausationId,
                    TraceParent = Activity.Current?.Id,
                    OccurredOn = clock.GetUtcNow()
                });
            }
        }

        return await base.SaveChangesAsync(ct);
    }
}
```

The relay polls unprocessed rows. `FOR UPDATE SKIP LOCKED` lets several relay instances run without double-publishing or blocking each other (PostgreSQL syntax; see [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md)).

```csharp
using Microsoft.EntityFrameworkCore;

namespace Orders.Messaging.Outbox;

public interface IMessagePublisher
{
    Task PublishAsync(OutboxMessage message, CancellationToken ct);   // returns after the broker confirmed
}

public sealed partial class OutboxRelay(
    IServiceScopeFactory scopes,
    IMessagePublisher publisher,
    TimeProvider clock,
    ILogger<OutboxRelay> logger) : BackgroundService
{
    private const int BatchSize = 100;
    private const int MaxAttempts = 10;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        do
        {
            try
            {
                while (await DispatchBatchAsync(stoppingToken) == BatchSize) { }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RelayFailed(ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task<int> DispatchBatchAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var batch = await db.OutboxMessages
            .FromSql($"""
                SELECT * FROM outbox_messages
                WHERE processed_on IS NULL AND attempts < {MaxAttempts}
                ORDER BY occurred_on
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);

        foreach (var message in batch)
        {
            try
            {
                await publisher.PublishAsync(message, ct);
                message.ProcessedOn = clock.GetUtcNow();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                message.Attempts++;
                message.LastError = ex.Message;
                break;   // keep order for the remaining rows; retry next tick
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch.Count;
    }

    [LoggerMessage(EventId = 5000, Level = LogLevel.Error, Message = "Outbox relay iteration failed")]
    private partial void RelayFailed(Exception exception);
}
```

Notes:

- A crash after publishing but before commit republishes the row. That is why the inbox exists on the consumer side.
- With several relays, `SKIP LOCKED` trades strict global order for throughput. Per-aggregate order is still preserved if a broker partition key or session ID equals `RoutingKey`, because one aggregate's rows are inserted in commit order and published in `occurred_on` order within a batch. If strict ordering across rows is needed, run one relay or shard by routing key.
- Delete or archive processed rows on a schedule; an unbounded outbox table degrades the polling query.
- Messaging libraries ship this pattern: see [wolverine-outbox-messaging](wolverine-outbox-messaging.md) and [masstransit-outbox-messaging](masstransit-outbox-messaging.md). Prefer them over hand-rolling in production; the code above shows what they do.

### Inbox and idempotent consumers

Brokers deliver at least once: redeliveries follow consumer crashes before ack, visibility timeouts, rebalances, and relay retries. A consumer must produce the same end state when it sees a message twice.

Preferred order of techniques:

1. **Naturally idempotent operations**: set a status to `Paid`, upsert by key, version-guarded replace.
2. **Inbox table**: record `(MessageId, Consumer)` in the same transaction as the business change; a duplicate hits the primary key and the transaction rolls back.
3. **Conditional operations on the downstream system**: idempotency keys sent to payment providers.

```csharp
namespace Orders.Messaging.Inbox;

public sealed class InboxMessage
{
    public Guid MessageId { get; init; }
    public required string Consumer { get; init; }
    public DateTimeOffset ProcessedOn { get; init; }
}
```

```csharp
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Orders.Messaging.Consumers;

public enum ConsumeOutcome { Processed, DuplicateIgnored }

public sealed class PaymentCapturedConsumer(ServiceDbContext db, TimeProvider clock)
{
    private const string Name = nameof(PaymentCapturedConsumer);

    public async Task<ConsumeOutcome> HandleAsync(PaymentCapturedV1 message, CancellationToken ct)
    {
        var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == message.OrderId, ct);
        if (order is null)
        {
            // Event raced ahead of the data it refers to: throw so the broker retries later.
            throw new TransientMessageException($"Order {message.OrderId} not found yet");
        }

        order.MarkPaid(message.PaymentId, clock);

        db.InboxMessages.Add(new InboxMessage
        {
            MessageId = message.EventId,
            Consumer = Name,
            ProcessedOn = clock.GetUtcNow()
        });

        try
        {
            await db.SaveChangesAsync(ct);   // business change + inbox row, atomically
            return ConsumeOutcome.Processed;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return ConsumeOutcome.DuplicateIgnored;   // acknowledge: the work was already done; the dispatcher logs the outcome
        }
    }
}

public sealed class TransientMessageException(string message) : Exception(message);
```

Rules for the inbox:

- A consumer does not inject `ILogger` to report "received", "processed", or "duplicate". It returns an outcome (`ConsumeOutcome`) and the one central dispatcher logs it, see [Retries, dead-lettering, and poison messages](#retries-dead-lettering-and-poison-messages)
- Key on `(MessageId, Consumer)`, not `MessageId` alone, so two consumers in one database each process the same event.
- Put the inbox insert and the business change in **one** `SaveChanges`. Checking `AnyAsync` first, then acting, then saving races with a concurrent duplicate.
- Prune old inbox rows, but keep them longer than the broker's maximum redelivery and retention window.
- When the side effect is external (email, payment), pass an idempotency key derived from the event ID; the inbox cannot protect what happens outside the database.

### Choreography versus orchestration

| | Choreography | Orchestration |
| --- | --- | --- |
| Control | Each service reacts to events; no coordinator | A saga or process manager issues commands and tracks state |
| Coupling | Services know event shapes, not each other | Orchestrator knows every participant |
| Visibility | Flow is implicit; hard to see end to end | Flow and state are explicit in one place |
| Compensation | Spread across services | Centralized |
| Risk | Hidden cycles, "event spaghetti" | God orchestrator, single owner bottleneck |
| Good for | 2-3 steps, stable, simple flows | Many steps, timeouts, compensation, auditability |

Start with choreography for simple reactions. Move to orchestration when you need to answer "where is order 42 stuck and why" or when compensation logic starts to spread.

### Saga and process manager

A saga coordinates a business transaction across services using local transactions and compensating actions. A process manager is the same idea expressed as a persisted state machine that consumes events and emits commands. Persist its state, guard it with optimistic concurrency, and make every handler idempotent.

```csharp
namespace Orders.Sagas;

public enum FulfillmentStatus
{
    AwaitingPayment,
    AwaitingInventory,
    Completed,
    Compensating,
    Failed
}

public sealed class OrderFulfillmentSaga
{
    public Guid OrderId { get; private set; }
    public FulfillmentStatus Status { get; private set; }
    public Guid? PaymentId { get; private set; }
    public DateTimeOffset Deadline { get; private set; }
    public uint Version { get; private set; }   // mapped as concurrency token (xmin on PostgreSQL)

    public static (OrderFulfillmentSaga Saga, IReadOnlyList<object> Commands) Start(
        OrderPlacedV1 e, TimeProvider clock)
    {
        var saga = new OrderFulfillmentSaga
        {
            OrderId = e.OrderId,
            Status = FulfillmentStatus.AwaitingPayment,
            Deadline = clock.GetUtcNow().AddMinutes(15)
        };
        return (saga, [new CapturePayment(e.OrderId, e.Total, e.Currency)]);
    }

    public IReadOnlyList<object> On(PaymentCapturedV1 e)
    {
        if (Status != FulfillmentStatus.AwaitingPayment) return [];   // duplicate or late: ignore
        PaymentId = e.PaymentId;
        Status = FulfillmentStatus.AwaitingInventory;
        return [new ReserveInventory(OrderId)];
    }

    public IReadOnlyList<object> On(InventoryReservedV1 _)
    {
        if (Status != FulfillmentStatus.AwaitingInventory) return [];
        Status = FulfillmentStatus.Completed;
        return [new ConfirmOrder(OrderId)];
    }

    public IReadOnlyList<object> On(InventoryRejectedV1 _)
    {
        if (Status != FulfillmentStatus.AwaitingInventory) return [];
        Status = FulfillmentStatus.Compensating;
        return [new RefundPayment(OrderId, PaymentId!.Value)];    // compensating action
    }

    public IReadOnlyList<object> On(PaymentRefundedV1 _)
    {
        if (Status != FulfillmentStatus.Compensating) return [];
        Status = FulfillmentStatus.Failed;
        return [new CancelOrder(OrderId, "Inventory unavailable")];
    }

    public IReadOnlyList<object> OnTimeout(TimeProvider clock)
    {
        if (Status is FulfillmentStatus.Completed or FulfillmentStatus.Failed || clock.GetUtcNow() < Deadline)
            return [];
        Status = PaymentId is null ? FulfillmentStatus.Failed : FulfillmentStatus.Compensating;
        return PaymentId is null
            ? [new CancelOrder(OrderId, "Payment timed out")]
            : [new RefundPayment(OrderId, PaymentId.Value)];
    }
}
```

Operating rules:

- Commands emitted by the saga go to the outbox in the same transaction that saves the saga state.
- Every transition checks the current status, so redelivered or out-of-order events do nothing.
- A timeout is itself an event: a scheduled message, a periodic scan of `Deadline`, or the broker's delayed delivery.
- Compensation is not rollback. Refunding a payment is a new business fact, and some steps (an email sent) cannot be undone.
- Wolverine and MassTransit both provide saga/state-machine support with persistence; see [wolverine-outbox-messaging](wolverine-outbox-messaging.md) and [masstransit-outbox-messaging](masstransit-outbox-messaging.md).

### Ordering and partitioning

Brokers order messages only within one partition, queue, or session. Design around that rather than hoping for global order.

| Broker | Ordering unit | How to key |
| --- | --- | --- |
| Kafka | Partition | Message key = aggregate ID; same key goes to the same partition |
| Azure Service Bus | Session | `SessionId` = aggregate ID; one receiver owns a session at a time |
| RabbitMQ | Single queue with a single consumer | Consistent-hash exchange or single active consumer to keep per-key order with scale-out |

```csharp
using Confluent.Kafka;

var producerConfig = new ProducerConfig
{
    BootstrapServers = configuration["Kafka:BootstrapServers"],
    EnableIdempotence = true,       // removes duplicates from producer retries
    Acks = Acks.All,
    MessageTimeoutMs = 30_000
};

using var producer = new ProducerBuilder<string, byte[]>(producerConfig).Build();

await producer.ProduceAsync("orders.events", new Message<string, byte[]>
{
    Key = message.RoutingKey,                     // aggregate ID: ordering per aggregate
    Value = Encoding.UTF8.GetBytes(message.Payload),
    Headers =
    [
        new Header("message-id", message.Id.ToByteArray()),
        new Header("type", Encoding.UTF8.GetBytes(message.Type)),
        new Header("traceparent", Encoding.UTF8.GetBytes(message.TraceParent ?? ""))
    ]
}, ct);
```

Key points:

- Increasing the partition count later changes which partition a key maps to. Over-provision partitions up front or accept a controlled migration.
- Idempotent producer settings stop duplicates from producer retries within one session only. They do not make consumers idempotent.
- Even with ordering, guard against stale events: carry a per-aggregate `Version` and ignore anything not newer than what you stored (see the state-transfer consumer above).
- Parallelism equals partitions (Kafka), sessions (Service Bus), or competing consumers (RabbitMQ). More key variety means more parallelism; a single hot key is a hard ceiling.
- Do not process one partition's messages concurrently inside a consumer unless the work for one key stays sequential.

### Schema and contract versioning

Contracts are public APIs. Treat them with the same discipline as HTTP APIs.

| Change | Compatible? | How |
| --- | --- | --- |
| Add an optional field | ✅ | Consumers ignore unknown fields (tolerant reader) |
| Add a required field | ❌ for old producers | Make it optional with a default, or new version |
| Remove or rename a field | ❌ | New version, deprecation period |
| Change a field's type or meaning | ❌ | New version |
| Change enum members | ⚠️ | Consumers must handle unknown values |
| Change a message's partition key | ❌ | Breaks ordering; new topic and migration |

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,     // tolerant reader
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

[AttributeUsage(AttributeTargets.Class)]
public sealed class MessageTypeAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

[MessageType("orders.order-placed.v1")]
public sealed record OrderPlacedV1(/* ... */);

[MessageType("orders.order-placed.v2")]
public sealed record OrderPlacedV2(/* ... adds ShippingMethod ... */);
```

Strategy for a breaking change:

1. Publish both `v1` and `v2` during a migration window (the producer maps once, emits twice, or routes by type).
2. Consumers move to `v2` at their own pace.
3. Remove `v1` only when telemetry shows no consumer reads it.

Resolve a type name to a CLR type through an explicit registry, never by `Type.GetType` on a string from the wire. That prevents deserialization into attacker-chosen types.

```csharp
public sealed class MessageTypeRegistry
{
    private readonly Dictionary<string, Type> _byName;

    public MessageTypeRegistry(IEnumerable<Type> contractTypes) =>
        _byName = contractTypes.ToDictionary(
            t => t.GetCustomAttribute<MessageTypeAttribute>()!.Name,
            t => t);

    public bool TryResolve(string name, [NotNullWhen(true)] out Type? type) =>
        _byName.TryGetValue(name, out type);
}
```

For schema-governed pipelines (Kafka with a schema registry), add compatibility checks (backward, forward, full) to CI so an incompatible change fails the build, not production. For event-sourced streams, old stored events need upcasting; see [eventstore](eventstore.md).

### Retries, dead-lettering, and poison messages

Classify failures:

| Failure | Example | Action |
| --- | --- | --- |
| Transient | Timeout, deadlock, broker hiccup, referenced data not there yet | Retry with exponential backoff and jitter |
| Permanent | Invalid payload, unknown type, business rule that can never succeed | Dead-letter immediately |
| Poison | Crashes the consumer every time | Cap deliveries, then dead-letter |

A RabbitMQ 7.x consumer with manual acknowledgment and a quorum queue with a dead-letter exchange. This class is the **single place** that logs message handling: it opens one scope per delivery and writes one outcome line. Individual message consumers stay free of `ILogger` and return a `ConsumeOutcome`. (With MassTransit or Wolverine the framework or one filter/policy plays this role; see [masstransit-outbox-messaging](masstransit-outbox-messaging.md#logging-consumers) and [wolverine-outbox-messaging](wolverine-outbox-messaging.md#logging-handlers).)

```csharp
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

public sealed partial class OrderEventsConsumer(
    IConnection connection,
    MessageTypeRegistry registry,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<OrderEventsConsumer> logger) : BackgroundService
{
    private const string Queue = "shipping.orders";
    private const int MaxDeliveries = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        await channel.ExchangeDeclareAsync("orders.dlx", ExchangeType.Fanout, durable: true, cancellationToken: stoppingToken);
        await channel.QueueDeclareAsync("shipping.orders.dead", durable: true, exclusive: false, autoDelete: false,
            cancellationToken: stoppingToken);
        await channel.QueueBindAsync("shipping.orders.dead", "orders.dlx", "", cancellationToken: stoppingToken);

        await channel.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum",
                ["x-dead-letter-exchange"] = "orders.dlx"
            }, cancellationToken: stoppingToken);

        await channel.BasicQosAsync(0, prefetchCount: 16, global: false, cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, ea) =>
        {
            var messageId = ea.BasicProperties.MessageId;
            var deliveries = DeliveryCount(ea.BasicProperties);
            using var logScope = logger.BeginScope(new Dictionary<string, object?>
            {
                ["Queue"] = Queue,
                ["MessageId"] = messageId,
                ["Delivery"] = deliveries
            });

            var start = clock.GetTimestamp();
            try
            {
                var outcome = await ProcessAsync(ea, stoppingToken);
                await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
                Consumed(logger, outcome, clock.GetElapsedTime(start).TotalMilliseconds);
            }
            catch (PermanentMessageException ex)
            {
                DeadLettered(logger, ex, "permanent failure");
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (deliveries >= MaxDeliveries)
                {
                    DeadLettered(logger, ex, $"{deliveries} deliveries");
                    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
                }
                else
                {
                    Retrying(logger, ex, deliveries);
                    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, stoppingToken);
                }
            }
        };

        await channel.BasicConsumeAsync(Queue, autoAck: false, consumer, stoppingToken);
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }

    private async Task<ConsumeOutcome> ProcessAsync(BasicDeliverEventArgs ea, CancellationToken ct)
    {
        var typeName = Header(ea.BasicProperties, "type")
            ?? throw new PermanentMessageException("Missing type header");

        if (!registry.TryResolve(typeName, out var type))
            throw new PermanentMessageException($"Unknown message type {typeName}");

        var message = JsonSerializer.Deserialize(ea.Body.Span, type, JsonDefaults.Options)
            ?? throw new PermanentMessageException("Empty body");

        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, ct);
    }

    [LoggerMessage(EventId = 6000, Level = LogLevel.Information, Message = "Message consumed: {Outcome} in {ElapsedMs:N0} ms")]
    private static partial void Consumed(ILogger logger, ConsumeOutcome outcome, double elapsedMs);

    [LoggerMessage(EventId = 6001, Level = LogLevel.Warning, Message = "Message failed, will be redelivered (delivery {Delivery})")]
    private static partial void Retrying(ILogger logger, Exception exception, int delivery);

    [LoggerMessage(EventId = 6002, Level = LogLevel.Error, Message = "Message dead-lettered: {Reason}")]
    private static partial void DeadLettered(ILogger logger, Exception exception, string reason);

    private static int DeliveryCount(IReadOnlyBasicProperties props) =>
        props.Headers is not null && props.Headers.TryGetValue("x-delivery-count", out var v) && v is long n
            ? (int)n + 1
            : 1;

    private static string? Header(IReadOnlyBasicProperties props, string key) =>
        props.Headers is not null && props.Headers.TryGetValue(key, out var v) && v is byte[] b
            ? Encoding.UTF8.GetString(b)
            : null;
}

public sealed class PermanentMessageException(string message) : Exception(message);
```

Operating rules:

- Immediate requeue in a tight loop hammers a failing dependency. Prefer delayed retry (retry queue with TTL, scheduled redelivery, or the broker's backoff) for transient failures.
- Dead-lettering must trigger an alert and carry the failure reason; a DLQ nobody watches is a silent data loss.
- Provide a replay tool that moves dead-lettered messages back after the fix, and make consumers idempotent so replay is safe.
- On Azure Service Bus, an abandoned message is redelivered until `MaxDeliveryCount` is exceeded, then moves to the dead-letter queue. A message moved back later gets a new sequence position, so ordering relative to other session messages is lost.
- On Kafka there is no broker-side DLQ; publish failed records to a dead-letter topic yourself with the original headers and the exception, then commit the offset.

### Eventual consistency and the user experience

After a command returns, other services have not caught up. Say so in the API and UI instead of faking synchrony.

```csharp
app.MapPost("/api/v1/orders", async (
    PlaceOrderRequest request,
    IOrderService orders,
    CancellationToken ct) =>
{
    var orderId = await orders.PlaceAsync(request, ct);
    return TypedResults.Accepted($"/api/v1/orders/{orderId}/status", new { orderId });
});

app.MapGet("/api/v1/orders/{id:guid}/status", async Task<Results<Ok<OrderStatusDto>, NotFound>> (
    Guid id, ServiceDbContext db, CancellationToken ct) =>
{
    var status = await db.OrderStatuses.AsNoTracking()
        .Where(s => s.OrderId == id)
        .Select(s => new OrderStatusDto(s.OrderId, s.Stage, s.UpdatedAt))
        .SingleOrDefaultAsync(ct);

    return status is null ? TypedResults.NotFound() : TypedResults.Ok(status);
});
```

Patterns that work:

- **Return `202 Accepted` with a status URL** for flows that complete asynchronously; clients poll or subscribe (SignalR, Server-Sent Events, webhooks).
- **Show state honestly**: "Payment pending" rather than a spinner that implies success.
- **Optimistic UI** for low-risk actions, with a visible rollback if the saga later fails.
- **Read your own writes**: after a command, return the new state (or a version) so the client can wait until the read model reaches it, or route that session's reads to the write side briefly.
- **Notify on failure**: compensated flows need a user-visible outcome (email, in-app message), not silence.
- Projections lag; keep the lag as a metric (see Tracing below) and alert when it exceeds the product's tolerance.

### Correlation, causation, and tracing

| Identifier | Meaning | Rule |
| --- | --- | --- |
| `MessageId` / `EventId` | This message | Generated once; the same value across retries |
| `CorrelationId` | The whole business flow | Set at the entry point; copied to every downstream message |
| `CausationId` | The message that caused this one | Set to the `MessageId` of the message being handled |
| `traceparent` | W3C trace context | Propagated in headers; links spans across the broker |

```csharp
using System.Diagnostics;

namespace Orders.Messaging.Telemetry;

public static class MessagingTelemetry
{
    public const string SourceName = "Orders.Messaging";
    public static readonly ActivitySource Source = new(SourceName);

    public static Activity? StartPublish(OutboxMessage message, string destination)
    {
        var activity = Source.StartActivity($"{destination} publish", ActivityKind.Producer);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.destination.name", destination);
        activity?.SetTag("messaging.message.id", message.Id);
        return activity;
    }

    public static Activity? StartProcess(string source, string? messageId, string? traceParent, string? traceState)
    {
        ActivityContext.TryParse(traceParent, traceState, out var parent);
        var activity = Source.StartActivity($"{source} process", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.destination.name", source);
        activity?.SetTag("messaging.message.id", messageId);
        return activity;
    }
}
```

Register the source in the OpenTelemetry pipeline (`.AddSource(MessagingTelemetry.SourceName)`) as described in [open-telemetry](../../dotnet-api/references/open-telemetry.md).

In the central dispatcher (the single place that logs message handling, see above), put the three IDs into the logging scope so every log line written during the handler carries them. Consumers do not open their own scopes:

```csharp
using (logger.BeginScope(new Dictionary<string, object?>
{
    ["MessageId"] = messageId,
    ["CorrelationId"] = correlationId,
    ["CausationId"] = causationId
}))
{
    await handler.HandleAsync(message, ct);
}
```

Guidance:

- A long fan-out or batch consumer should use **span links** to the producer contexts instead of one parent, otherwise a trace becomes unbounded.
- Track **consumer lag** (broker-side metric) and **outbox age** (`now - oldest unprocessed occurred_on`) as first-class SLIs; they show an unhealthy flow before users notice.
- Never put personal data in headers. Headers are copied to logs, dead-letter queues, and tooling.

### Choosing a broker

| Criterion | RabbitMQ | Apache Kafka | Azure Service Bus |
| --- | --- | --- | --- |
| Model | Smart broker: exchanges, queues, routing | Distributed commit log, topics, partitions | Managed queues and topics/subscriptions |
| Consumption | Message removed after ack | Retained; consumers track offsets | Message removed after complete |
| Replay | Not by default | Native, by offset | Not by default |
| Ordering | Per queue, single consumer | Per partition | Per session |
| Throughput | High for queues | Very high, sequential I/O | Moderate to high, tiered |
| Dead-letter | DLX on queues; delivery limit on quorum queues | Application-managed DLQ topic | Built-in DLQ, max delivery count |
| Dedup | Application-level | Idempotent producer; consumer-side dedup | Duplicate detection window (up to 7 days) |
| Scheduling | Plugin or TTL patterns | Application-level | Native scheduled messages |
| Ops burden | Cluster to run | Heaviest to self-host | Lowest (managed) |
| .NET client | `RabbitMQ.Client` 7.x (async API) | `Confluent.Kafka` | `Azure.Messaging.ServiceBus` |
| Best for | Commands, work queues, flexible routing | Event streaming, analytics, many independent consumer groups | Azure-native enterprise messaging, sessions |

Use a messaging abstraction ([wolverine-outbox-messaging](wolverine-outbox-messaging.md), [masstransit-outbox-messaging](masstransit-outbox-messaging.md)) so handler code stays independent of the broker, and keep broker-specific knowledge (partition keys, sessions) in publisher configuration. Do not use a retained-log broker as a work queue, and do not use a queue broker as an event archive.

An Azure Service Bus publisher that sets the properties the broker relies on:

```csharp
using Azure.Messaging.ServiceBus;

public sealed class ServiceBusPublisher(ServiceBusClient client) : IMessagePublisher
{
    public async Task PublishAsync(OutboxMessage message, CancellationToken ct)
    {
        await using var sender = client.CreateSender("orders-events");

        var sbMessage = new ServiceBusMessage(message.Payload)
        {
            MessageId = message.Id.ToString(),        // duplicate detection key
            SessionId = message.RoutingKey,           // per-aggregate ordering
            Subject = message.Type,
            CorrelationId = message.CorrelationId,
            ContentType = "application/json"
        };
        sbMessage.ApplicationProperties["traceparent"] = message.TraceParent;
        sbMessage.ApplicationProperties["causation-id"] = message.CausationId;

        await sender.SendMessageAsync(sbMessage, ct);
    }
}
```

In production keep one long-lived `ServiceBusSender` (not one per message), and authenticate with managed identity rather than connection strings.

### CloudEvents and AsyncAPI

**CloudEvents** is a vendor-neutral envelope. Use it when events cross organizational boundaries, pass through several brokers or gateways, or feed third-party tools. Required attributes are `id`, `source`, `specversion`, and `type`; common optional ones are `time`, `subject`, `datacontenttype`, and `dataschema`. Keep the business payload in `data`. The distributed-tracing extension adds `traceparent` and `tracestate`.

```json
{
  "specversion": "1.0",
  "id": "0194f7a0-0000-7000-8000-000000000001",
  "source": "https://orders.example.com/api",
  "type": "com.example.orders.order-placed.v1",
  "subject": "orders/7c1b3b6e-0000-4000-8000-000000000042",
  "time": "2026-12-18T09:30:00Z",
  "datacontenttype": "application/json",
  "traceparent": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
  "data": { "orderId": "7c1b3b6e-0000-4000-8000-000000000042", "total": 120.50, "currency": "EUR" }
}
```

```csharp
using CloudNative.CloudEvents;
using CloudNative.CloudEvents.SystemTextJson;

var cloudEvent = new CloudEvent
{
    Id = message.Id.ToString(),
    Source = new Uri("https://orders.example.com/api"),
    Type = "com.example.orders.order-placed.v1",
    Subject = $"orders/{orderId}",
    Time = message.OccurredOn,
    DataContentType = "application/json",
    Data = message.Payload
};

var formatter = new JsonEventFormatter();
ReadOnlyMemory<byte> body = formatter.EncodeStructuredModeMessage(cloudEvent, out var contentType);
```

Decisions:

- Internal service-to-service traffic with one broker does not need CloudEvents; a consistent internal envelope is enough.
- Structured mode puts everything in the body; binary mode maps attributes to broker headers (`ce-` prefixed on HTTP and AMQP-style bindings). Choose per broker binding; the SDK has Kafka, AMQP, HTTP, and Service Bus packages.
- `source` plus `id` must be unique. Reusing `id` across different events breaks deduplication.

**AsyncAPI** describes channels, messages, and operations for event-driven APIs the way OpenAPI describes HTTP. In version 3.x, operations (`send`, `receive`) reference channels, and reusable parts live under `components`. Keep the file in the producer's repository, review it in pull requests, and generate docs or validate consumers against it in CI.

```yaml
asyncapi: 3.0.0
info:
  title: Orders Events
  version: 1.0.0
channels:
  orderPlaced:
    address: orders.events
    messages:
      orderPlacedV1:
        $ref: '#/components/messages/OrderPlacedV1'
operations:
  publishOrderPlaced:
    action: send
    channel:
      $ref: '#/channels/orderPlaced'
components:
  messages:
    OrderPlacedV1:
      name: orders.order-placed.v1
      contentType: application/json
      payload:
        type: object
        required: [eventId, occurredAt, orderId, customerId, total, currency]
        properties:
          eventId: { type: string, format: uuid }
          occurredAt: { type: string, format: date-time }
          orderId: { type: string, format: uuid }
          customerId: { type: string, format: uuid }
          total: { type: number }
          currency: { type: string, minLength: 3, maxLength: 3 }
```

## Testing

Test at three levels: pure logic, one service with a real broker and database, and contracts.

```csharp
public sealed class OrderFulfillmentSagaTests
{
    private static readonly FakeTimeProvider Clock = new(DateTimeOffset.Parse("2026-12-18T09:00:00Z"));

    [Fact]
    public void Inventory_rejection_refunds_payment_and_is_idempotent()
    {
        var (saga, _) = OrderFulfillmentSaga.Start(
            new OrderPlacedV1(Guid.NewGuid(), Clock.GetUtcNow(), Guid.NewGuid(), Guid.NewGuid(), 50m, "EUR"), Clock);

        saga.On(new PaymentCapturedV1(Guid.NewGuid(), Clock.GetUtcNow(), saga.OrderId, Guid.NewGuid()));
        var first = saga.On(new InventoryRejectedV1(Guid.NewGuid(), Clock.GetUtcNow(), saga.OrderId));
        var duplicate = saga.On(new InventoryRejectedV1(Guid.NewGuid(), Clock.GetUtcNow(), saga.OrderId));

        Assert.IsType<RefundPayment>(Assert.Single(first));
        Assert.Empty(duplicate);
        Assert.Equal(FulfillmentStatus.Compensating, saga.Status);
    }

    [Fact]
    public void Timeout_without_payment_cancels_the_order()
    {
        var (saga, _) = OrderFulfillmentSaga.Start(
            new OrderPlacedV1(Guid.NewGuid(), Clock.GetUtcNow(), Guid.NewGuid(), Guid.NewGuid(), 50m, "EUR"), Clock);

        Clock.Advance(TimeSpan.FromMinutes(16));

        Assert.IsType<CancelOrder>(Assert.Single(saga.OnTimeout(Clock)));
    }
}
```

Idempotent consumer test against a real PostgreSQL via Testcontainers (see [integration-testing](../../dotnet-testing/references/integration-testing.md)):

```csharp
public sealed class PaymentCapturedConsumerTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Same_event_delivered_twice_changes_state_once()
    {
        var orderId = await fixture.SeedOrderAsync();
        var message = new PaymentCapturedV1(Guid.NewGuid(), DateTimeOffset.UtcNow, orderId, Guid.NewGuid());

        await using (var db = fixture.CreateDbContext())
            Assert.Equal(ConsumeOutcome.Processed,
                await new PaymentCapturedConsumer(db, TimeProvider.System).HandleAsync(message, CancellationToken.None));

        await using (var db = fixture.CreateDbContext())
            Assert.Equal(ConsumeOutcome.DuplicateIgnored,
                await new PaymentCapturedConsumer(db, TimeProvider.System).HandleAsync(message, CancellationToken.None));

        await using var verify = fixture.CreateDbContext();
        Assert.Equal(1, await verify.InboxMessages.CountAsync(i => i.MessageId == message.EventId));
        Assert.Equal(OrderStatus.Paid, (await verify.Orders.SingleAsync(o => o.Id == orderId)).Status);
    }
}
```

Outbox atomicity test: save a business change that fails after the outbox row is added and assert that neither exists.

```csharp
[Fact]
public async Task Rolled_back_command_leaves_no_outbox_row()
{
    await using var db = fixture.CreateDbContext();
    var existingKey = await fixture.SeedInboxMessageAsync();   // row already in the database

    db.Orders.Add(Order.Place(Guid.NewGuid(), 10m, "EUR", TimeProvider.System));
    db.InboxMessages.Add(new InboxMessage { MessageId = existingKey.MessageId, Consumer = existingKey.Consumer });   // primary-key conflict

    await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

    await using var verify = fixture.CreateDbContext();
    Assert.False(await verify.OutboxMessages.AnyAsync());
}
```

Contract test: deserialize a stored JSON sample of every published version and assert it still maps, so a rename fails the build.

```csharp
[Theory]
[InlineData("""{"eventId":"0194f7a0-0000-7000-8000-000000000001","occurredAt":"2026-12-18T09:30:00Z","orderId":"7c1b3b6e-0000-4000-8000-000000000042","customerId":"7c1b3b6e-0000-4000-8000-000000000001","total":120.5,"currency":"EUR","newFieldFromFuture":1}""")]
public void OrderPlacedV1_reads_old_and_extended_payloads(string json)
{
    var e = JsonSerializer.Deserialize<OrderPlacedV1>(json, JsonDefaults.Options);

    Assert.NotNull(e);
    Assert.Equal("EUR", e.Currency);
}
```

Further checks worth automating:

- Per-aggregate ordering: publish two events for one key and assert handling order.
- Poison message: a malformed payload ends in the DLQ after the delivery limit, not in an infinite loop.
- Eventual consistency: assert with a polling helper that has a timeout, never with a fixed `Task.Delay`.
- AsyncAPI validation and schema-compatibility checks in CI.

## Critical Rules

1. Publish integration events through a transactional outbox; never call the broker inside the business transaction or right after it as a second step. A crash between them loses or invents events.
2. Assume at-least-once delivery. Every consumer must be idempotent, because redelivery is normal, not an error.
3. Generate `EventId` once and keep it across retries; it is the deduplication key.
4. Record the inbox row and the business change in a single transaction. Otherwise a crash between them re-runs or skips the work.
5. Name events in the past tense as immutable facts; commands are imperative and have exactly one handler.
6. Never expose domain events or domain types across a service boundary; publish a deliberate, versioned contract.
7. Make contract changes additive. Removing or renaming a field breaks consumers you cannot see.
8. Do not depend on global ordering. Use a partition key or session ID equal to the aggregate ID, and guard with per-aggregate versions.
9. Bound retries, classify permanent versus transient failures, and dead-letter poison messages with an alert and a replay path.
10. Resolve message types through an explicit allow-list registry; never deserialize into a type named by the payload.
11. Propagate `CorrelationId`, `CausationId`, and `traceparent` in headers on every message.
12. Keep secrets and personal data out of headers, routing keys, and event names; carry only what consumers need in payloads.
13. Prefer choreography for simple flows and orchestration when compensation, timeouts, or visibility are needed; make saga transitions idempotent and concurrency-safe.
14. Be honest about eventual consistency in the API and UI (`202 Accepted`, status resources, notifications).
15. Log message handling in one place (the dispatcher, a consume filter, or a framework policy): one scope per delivery, one outcome line, error type not payload. Consumers return an outcome and do not inject `ILogger` for received/processed/duplicate messages.

---

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: dual write, a crash after commit loses the event and a failed publish leaves a committed change unannounced
await db.SaveChangesAsync(ct);
await bus.PublishAsync(new OrderPlacedV1(Guid.NewGuid(), clock.GetUtcNow(), order.Id, order.CustomerId, order.Total, order.Currency), ct);

// ✅ CORRECT: the event is written to the outbox in the same transaction; the relay publishes it
db.Orders.Add(order);        // order.Raise(OrderPlaced) is translated to an outbox row inside SaveChangesAsync
await db.SaveChangesAsync(ct);

// ❌ WRONG: consumer is not idempotent, so a redelivery double-charges the ledger
public async Task Handle(PaymentCapturedV1 message, CancellationToken ct)
{
    db.Ledger.Add(new LedgerEntry(message.OrderId, message.Amount));
    await db.SaveChangesAsync(ct);
}

// ✅ CORRECT: inbox row in the same SaveChanges; a duplicate violates the primary key and is ignored
db.Ledger.Add(new LedgerEntry(message.OrderId, message.Amount));
db.InboxMessages.Add(new InboxMessage { MessageId = message.EventId, Consumer = Name, ProcessedOn = clock.GetUtcNow() });
await db.SaveChangesAsync(ct);

// ❌ WRONG: check-then-act dedup, two concurrent copies both pass the check
if (!await db.InboxMessages.AnyAsync(i => i.MessageId == message.EventId, ct))
{
    await ApplyAsync(message, ct);
    db.InboxMessages.Add(new InboxMessage { MessageId = message.EventId, Consumer = Name });
    await db.SaveChangesAsync(ct);
}

// ✅ CORRECT: let the unique key decide, catch the violation and acknowledge
try { await db.SaveChangesAsync(ct); }
catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) { }

// ❌ WRONG: a new EventId on every retry defeats deduplication
var evt = new OrderPlacedV1(Guid.NewGuid(), clock.GetUtcNow(), order.Id, order.CustomerId, order.Total, order.Currency);
await publisher.PublishAsync(evt, ct);   // retried: a new Guid each attempt

// ✅ CORRECT: the ID is fixed when the event is created and persisted in the outbox row
OutboxMessages.Add(new OutboxMessage { Id = integrationEvent.EventId, /* ... */ });

// ❌ WRONG: the internal domain event is published as the public contract, so every refactor breaks consumers
await publisher.PublishAsync(domainEvent, ct);   // Orders.Domain.OrderPlaced with domain types

// ✅ CORRECT: map to a flat, versioned contract
await publisher.PublishAsync(new OrderPlacedV1(Guid.NewGuid(), domainEvent.OccurredAt, domainEvent.OrderId,
    domainEvent.CustomerId, domainEvent.Total, domainEvent.Currency), ct);

// ❌ WRONG: renaming a field on a published event breaks every consumer silently
public sealed record OrderPlacedV1(Guid EventId, DateTimeOffset OccurredAt, Guid Id /* was OrderId */);

// ✅ CORRECT: add a new version, run both in parallel, retire the old one later
public sealed record OrderPlacedV2(Guid EventId, DateTimeOffset OccurredAt, Guid OrderId, string ShippingMethod);

// ❌ WRONG: infinite requeue, a poison message blocks the queue and hammers the database
catch (Exception) { await channel.BasicNackAsync(ea.DeliveryTag, false, requeue: true); }

// ✅ CORRECT: bounded deliveries, then dead-letter with an alert
if (DeliveryCount(ea.BasicProperties) >= MaxDeliveries)
    await channel.BasicNackAsync(ea.DeliveryTag, false, requeue: false);   // goes to the DLX
else
    await channel.BasicNackAsync(ea.DeliveryTag, false, requeue: true);

// ❌ WRONG: type resolved from the wire, an attacker or a bug chooses which class is deserialized
var type = Type.GetType(headers["type"]);
var message = JsonSerializer.Deserialize(body, type!);

// ✅ CORRECT: explicit registry of known contract types
if (!registry.TryResolve(headers["type"], out var type)) throw new PermanentMessageException("Unknown type");
var message = JsonSerializer.Deserialize(body, type, JsonDefaults.Options);

// ❌ WRONG: no ordering key, events for one order are spread across partitions and processed out of order
await producer.ProduceAsync("orders.events", new Message<string, byte[]> { Key = Guid.NewGuid().ToString(), Value = body });

// ✅ CORRECT: aggregate ID as the key
await producer.ProduceAsync("orders.events", new Message<string, byte[]> { Key = order.Id.ToString(), Value = body });

// ❌ WRONG: the consumer overwrites newer state with a late, stale event
customer.Email = e.Email;

// ✅ CORRECT: apply only if the incoming version is newer
await db.CustomerReplicas.Where(c => c.Id == e.CustomerId && c.Version < e.Version)
    .ExecuteUpdateAsync(s => s.SetProperty(c => c.Email, e.Email).SetProperty(c => c.Version, e.Version), ct);

// ❌ WRONG: API pretends the work is finished
return TypedResults.Ok(new { status = "Shipped" });   // shipping is still an async flow

// ✅ CORRECT: acknowledge acceptance and expose a status resource
return TypedResults.Accepted($"/api/v1/orders/{orderId}/status", new { orderId });
```

---

## Agent Gotchas

1. Agents publish to the broker right after `SaveChangesAsync` and call it "reliable". That is the dual-write bug; use an outbox.
2. Agents add retries but not idempotency, producing duplicate side effects exactly when the system is under stress.
3. Agents use `Guid.NewGuid()` for the event ID at publish time, so each retry gets a new ID and dedup never matches.
4. Agents make the inbox check a separate `AnyAsync` query before the work; use the unique constraint as the arbiter.
5. Agents use the same class for the aggregate's domain event and the integration event, coupling the public contract to internals.
6. Agents promise global ordering from Kafka or RabbitMQ; ordering holds only within a partition, session, or single-consumer queue.
7. Agents put entire aggregates and personal data into "fat" events and into message headers.
8. Agents treat a DLQ as the end of the story: no alert, no replay tool, no owner.
9. Agents rely on Kafka idempotent-producer settings and conclude consumers are safe; consumer-side duplicates still occur after crashes and rebalances.
10. Agents scatter `ILogger` calls through every consumer ("Received X", "Processed X", "Duplicate X") and still omit message and trace IDs. Log in the dispatcher, filter, or policy with a scope carrying `MessageId`, `CorrelationId`, and `CausationId`; consumers return an outcome.
11. Agents use `Task.Delay(…)` in tests to wait for asynchronous effects; use bounded polling.
12. Agents use RabbitMQ 6.x synchronous APIs (`IModel`, `CreateModel`, `BasicPublish`) with 7.x; the 7.x API is async (`IChannel`, `CreateChannelAsync`, `BasicPublishAsync`).
13. Agents deserialize with `Type.GetType` from a header; use an allow-list registry.
14. Agents model every flow as a saga; a single local transaction or a plain event reaction is often enough.

## Prerequisites

- .NET 10+ SDK, C# 14++
- `Microsoft.EntityFrameworkCore` and `Npgsql.EntityFrameworkCore.PostgreSQL` for the outbox and inbox examples
- `EFCore.NamingConventions` with `UseSnakeCaseNamingConvention()` so the raw SQL column names (`processed_on`, `occurred_on`) match the mapped columns
- One broker client: `RabbitMQ.Client` (7.x), `Confluent.Kafka`, or `Azure.Messaging.ServiceBus`
- Optional: `CloudNative.CloudEvents` and `CloudNative.CloudEvents.SystemTextJson`
- `OpenTelemetry.Extensions.Hosting` for trace propagation; see [open-telemetry](../../dotnet-api/references/open-telemetry.md)
- Test packages: `Testcontainers.PostgreSql`, `Testcontainers.RabbitMq` (or `Testcontainers.Kafka`), `Microsoft.Extensions.TimeProvider.Testing`

## Knowledge Sources

This skill paraphrases:

- Microsoft Learn, "Event-driven architecture style", "Idempotent Consumer pattern", "Competing Consumers pattern": producer/consumer roles, at-least-once delivery, and idempotency guidance.
- Chris Richardson (microservices.io): transactional outbox, saga, and the dual-write problem.
- Martin Fowler, "What do you mean by Event-Driven?": event notification versus event-carried state transfer.
- Gregor Hohpe and Bobby Woolf, enterprise integration patterns: idempotent receiver, dead letter channel, process manager.
- meysamhadeli/booking-microservices and Oskar Dudycz (Architecture Weekly): event-driven messaging between services; outbox and inbox specifics unverified.
- CloudEvents specification (attributes and distributed-tracing extension) and the CloudEvents C# SDK documentation.
- AsyncAPI specification, 3.x (channels, operations, components).
- RabbitMQ documentation (quorum queues, dead-letter exchanges, .NET client 7.x migration notes), Confluent documentation (partitions, idempotent producer, consumer groups), Azure Service Bus documentation (sessions, duplicate detection, dead-letter queues).
- Milan Jovanovic and Microsoft Learn (logging in .NET, `LoggerMessage` source generation): cross-cutting logging belongs in one pipeline component, not in every handler.

Not independently verified here: exact `EncodeStructuredModeMessage` signature in the latest `CloudNative.CloudEvents.SystemTextJson`, the `x-delivery-count` header behavior on every RabbitMQ version, `FromSql` raw-SQL composition with `FOR UPDATE SKIP LOCKED` on every Npgsql provider version, and the latest AsyncAPI minor version (3.1.0 was reported as the newest, the examples use the compatible 3.0.0 document format).

## Related Skills

- [cqrs](cqrs.md) - Read models fed by events
- [ddd](ddd.md) - Aggregates and domain events
- [eventstore](eventstore.md) - Event sourcing and subscriptions
- [wolverine-outbox-messaging](wolverine-outbox-messaging.md) - Outbox, inbox, and sagas with Wolverine
- [masstransit-outbox-messaging](masstransit-outbox-messaging.md) - Outbox, inbox, and sagas with MassTransit
- [microservice](microservice.md) - Service boundaries and communication styles
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - Outbox and inbox tables on PostgreSQL
- [open-telemetry](../../dotnet-api/references/open-telemetry.md) - Trace propagation and metrics
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Testcontainers and host setup

## References

- [Microsoft Learn: Event-driven architecture style](https://learn.microsoft.com/azure/architecture/guide/architecture-styles/event-driven)
- [Microsoft Learn: Idempotent Consumer pattern](https://learn.microsoft.com/azure/architecture/patterns/idempotent-consumer)
- [Microsoft Learn: Competing Consumers pattern](https://learn.microsoft.com/azure/architecture/patterns/competing-consumers)
- [Microsoft Learn: Azure Service Bus message sessions](https://learn.microsoft.com/azure/service-bus-messaging/message-sessions)
- [Microsoft Learn: Azure Service Bus duplicate detection](https://learn.microsoft.com/azure/service-bus-messaging/enable-duplicate-detection)
- [microservices.io: Transactional outbox](https://microservices.io/patterns/data/transactional-outbox.html)
- [Martin Fowler: What do you mean by "Event-Driven"?](https://martinfowler.com/articles/201701-event-driven.html)
- [CloudEvents specification](https://github.com/cloudevents/spec)
- [CloudEvents C# SDK](https://github.com/cloudevents/sdk-csharp)
- [AsyncAPI specification](https://www.asyncapi.com/docs/reference/specification/latest)
- [RabbitMQ quorum queues](https://www.rabbitmq.com/docs/quorum-queues)
- [RabbitMQ dead letter exchanges](https://www.rabbitmq.com/docs/dlx)
- [Confluent: Kafka partitions](https://developer.confluent.io/courses/apache-kafka/partitions/)
