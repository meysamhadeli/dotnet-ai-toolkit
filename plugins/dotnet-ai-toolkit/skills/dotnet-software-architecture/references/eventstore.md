| Field | Value |
| --- | --- |
| name | eventstore |
| description | Event sourcing and event stores for .NET 10+: when to use it, decider-style aggregates (Decide/Evolve), stream naming, optimistic concurrency, rehydration, snapshots, projections and catch-up subscriptions with checkpoints, idempotent read models, upcasting, crypto-shredding for GDPR, event metadata, outbox publishing, and testing. Covers KurrentDB (EventStoreDB) client, Marten on PostgreSQL, and a hand-rolled PostgreSQL event table. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | KurrentDB.Client, Marten, Npgsql, System.Text.Json, Microsoft.Extensions.Hosting, Testcontainers.PostgreSql, xunit |
| source | Kurrent documentation (appending, subscriptions, checkpoints); Marten documentation (events, FetchForWriting, projections, versioning, multi-tenancy, optimizing); Microsoft Learn Event Sourcing pattern; Oskar Dudycz (event-driven.io, event versioning); JasperFx blog posts on consistency; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Event Store and Event Sourcing

## Overview

Event sourcing stores **what happened** instead of **what is true now**. An aggregate's state is the left fold of its events: `state = events.Aggregate(initial, Evolve)`. The event log is append-only, so it doubles as an audit trail, supports temporal queries, and lets you build new read models from history.

The write path is always the same three steps: read the stream and fold it into state, run business logic (`Decide`) to produce new events, append them with the version you read (optimistic concurrency). Everything else (projections, subscriptions, snapshots, upcasting) exists to make that loop fast, queryable, and evolvable.

This reference covers three storage options with the same domain model: **KurrentDB** (formerly EventStoreDB, purpose-built), **Marten** (event store plus projections on PostgreSQL), and a **hand-rolled PostgreSQL table** (small, no extra infrastructure, you own everything).

### Benefits

✅ Complete, immutable history: every state change has an event with who, when, and why
✅ New read models and reports can be built later by replaying events
✅ Business intent is explicit (`OrderShipped`, not `UPDATE orders SET status = 3`)
✅ Natural fit for outbox-style integration: events already exist as facts
✅ Concurrency is cheap and explicit: one expected version per append

### What event sourcing is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Simple CRUD with no history requirement | Pure overhead: projections, versioning, rebuilds | EF Core, see [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) and [data-entity](data-entity.md) |
| Reporting over large, flat data | Event stores are not query engines | Projections into SQL tables or a warehouse |
| Message transport between services | The store is a log, not a broker | [event-driven-architecture](event-driven-architecture.md) |
| Event notification only ("something changed") | Needs no history | Outbox, see [wolverine-outbox-messaging](wolverine-outbox-messaging.md) |
| Data that must be hard-deleted on request | Immutability fights erasure | Keep PII outside events or crypto-shred (below) |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Domain needs audit, undo, temporal questions, complex lifecycle | Event sourcing | History is the data |
| Mostly CRUD, few rules | State storage | Event sourcing cost is not repaid |
| Already on PostgreSQL, want fewer moving parts, rich projections | Marten | Transactions, inline projections, async daemon, `FetchForWriting` |
| Very high event throughput, stream-native subscriptions, `$all` ordering | KurrentDB | Purpose-built log with catch-up and persistent subscriptions |
| Small system, few aggregates, no new infrastructure | Hand-rolled PostgreSQL table | Under 200 lines; you control schema |
| Need strong read-your-writes on one aggregate | Inline projection or live aggregation | Same transaction (Marten) or fold on read |
| Dashboards, search, lists | Async projection | Eventual consistency is acceptable and cheaper |
| Stream grows past a few thousand events | Snapshot or redesign the stream boundary | Rehydration cost grows linearly |
| Personal data in events | Encrypt per subject, store key outside the stream | Deleting the key erases the data |
| Events leave the service | Map to integration events via outbox | Internal events are a private schema |

## Quick Reference

| Concern | KurrentDB | Marten | Hand-rolled PostgreSQL |
| --- | --- | --- | --- |
| Stream id | string, `order-{guid}` | `Guid` or string | `text`, `order-{guid}` |
| Append | `AppendToStreamAsync(stream, expected, events)` | `session.Events.StartStream` / `FetchForWriting` + `AppendOne` | `INSERT` guarded by stream version |
| Concurrency | `StreamState` / `StreamRevision`, `WrongExpectedVersionException` | `ConcurrencyException` on `SaveChangesAsync` | `UPDATE ... WHERE version = @expected`, 0 rows = conflict |
| Rehydrate | `ReadStreamAsync` + fold | `FetchForWriting<T>` / `AggregateStreamAsync<T>` | `SELECT ... ORDER BY version` + fold |
| Global order | `$all` commit position | `seq_id` (`mt_events`) | `bigint` identity + `xid8` visibility guard |
| Subscription | `SubscribeToAll` / `SubscribeToStream` + checkpoint | Async daemon (`mt_event_progression`) | Polling `BackgroundService` + checkpoint table |
| Snapshot | Your own snapshot stream/table | `Snapshot<T>(SnapshotLifecycle.Inline/Async)` | `snapshots` table |
| Metadata | `EventData` metadata bytes | Correlation, causation, headers | `jsonb metadata` column |

## Structure

```
src/Ordering/
├── Domain/
│   ├── OrderEvents.cs                 # sealed record events (past tense)
│   ├── OrderDecider.cs                # Initial, Evolve, Decide (pure, no I/O)
│   └── OrderState.cs
├── Application/
│   ├── PlaceOrderHandler.cs           # load -> decide -> append
│   └── IntegrationEvents/             # public contracts, separate from domain events
├── Infrastructure/
│   ├── EventStore/
│   │   ├── EventTypeMap.cs            # stable names, no assembly-qualified types
│   │   ├── EventMetadata.cs
│   │   ├── KurrentOrderStore.cs
│   │   ├── PostgresEventStore.cs
│   │   └── Upcasters.cs
│   ├── Projections/
│   │   ├── OrderSummaryProjection.cs
│   │   └── CheckpointedSubscriber.cs
│   └── Security/CryptoShredder.cs
├── Api/OrderEndpoints.cs
└── Migrations/001_event_store.sql
tests/Ordering.Tests/
├── OrderDeciderTests.cs               # Given-When-Then, no infrastructure
└── PostgresEventStoreTests.cs         # Testcontainers
```

## Templates

### Events and the decider

The decider pattern splits an aggregate into pure functions: `Initial`, `Evolve(state, event)`, `Decide(command, state)`. No I/O, no mutation, trivially testable. Events are sealed records named in the past tense and carry everything a projection needs, so projections never call back into the domain.

```csharp
using System.Collections.Immutable;

namespace Ordering.Domain;

public interface IOrderEvent;

public sealed record OrderPlaced(Guid OrderId, Guid CustomerId, ImmutableArray<OrderLine> Lines, DateTimeOffset PlacedAt) : IOrderEvent;
public sealed record OrderPaid(Guid OrderId, string PaymentReference, DateTimeOffset PaidAt) : IOrderEvent;
public sealed record OrderShipped(Guid OrderId, string TrackingNumber, DateTimeOffset ShippedAt) : IOrderEvent;
public sealed record OrderCancelled(Guid OrderId, string Reason, DateTimeOffset CancelledAt) : IOrderEvent;

public sealed record OrderLine(string Sku, int Quantity, decimal UnitPrice);

public enum OrderStatus { None, Placed, Paid, Shipped, Cancelled }

public sealed record OrderState(Guid Id, OrderStatus Status, decimal Total)
{
    public static OrderState Initial { get; } = new(Guid.Empty, OrderStatus.None, 0m);
}

public abstract record OrderCommand;
public sealed record PlaceOrder(Guid OrderId, Guid CustomerId, ImmutableArray<OrderLine> Lines) : OrderCommand;
public sealed record PayOrder(string PaymentReference) : OrderCommand;
public sealed record ShipOrder(string TrackingNumber) : OrderCommand;
public sealed record CancelOrder(string Reason) : OrderCommand;

public sealed class DomainRuleException(string message) : Exception(message);

public static class OrderDecider
{
    public static OrderState Evolve(OrderState state, IOrderEvent @event) => @event switch
    {
        OrderPlaced e => new(e.OrderId, OrderStatus.Placed, e.Lines.Sum(l => l.Quantity * l.UnitPrice)),
        OrderPaid => state with { Status = OrderStatus.Paid },
        OrderShipped => state with { Status = OrderStatus.Shipped },
        OrderCancelled => state with { Status = OrderStatus.Cancelled },
        _ => state, // unknown events must never throw: old code reading newer streams
    };

    public static OrderState Fold(IEnumerable<IOrderEvent> events) =>
        events.Aggregate(OrderState.Initial, Evolve);

    public static IReadOnlyList<IOrderEvent> Decide(OrderCommand command, OrderState state, TimeProvider clock)
    {
        var now = clock.GetUtcNow();
        return (command, state.Status) switch
        {
            (PlaceOrder c, OrderStatus.None) when c.Lines.Length > 0
                => [new OrderPlaced(c.OrderId, c.CustomerId, c.Lines, now)],
            (PlaceOrder, OrderStatus.None) => throw new DomainRuleException("An order needs at least one line."),
            (PlaceOrder, _) => throw new DomainRuleException("Order already exists."),
            (PayOrder c, OrderStatus.Placed) => [new OrderPaid(state.Id, c.PaymentReference, now)],
            (ShipOrder c, OrderStatus.Paid) => [new OrderShipped(state.Id, c.TrackingNumber, now)],
            (CancelOrder c, OrderStatus.Placed or OrderStatus.Paid) => [new OrderCancelled(state.Id, c.Reason, now)],
            (PayOrder or ShipOrder or CancelOrder, _) => throw new DomainRuleException(
                $"{command.GetType().Name} is not allowed in status {state.Status}."),
            _ => [],
        };
    }
}
```

Rules: `Decide` returns an empty list for idempotent no-ops, `Evolve` never validates (events are facts, they already happened), and time comes from `TimeProvider`, never `DateTime.UtcNow`. See [ddd](ddd.md) for aggregate boundaries.

### Stream naming and identity

One stream per aggregate instance, named `{category}-{id}`. The category prefix lets KurrentDB category projections (`$ce-order`) and your own filters select all orders.

```csharp
namespace Ordering.Infrastructure.EventStore;

public static class StreamNames
{
    public static string Order(Guid id) => $"order-{id:N}";
    public static string Customer(Guid id) => $"customer-{id:N}";
}
```

Keep streams short-lived and focused: a stream per order is good, a stream per tenant or per day-of-all-orders is a contention hotspot. If conflicts are frequent, the stream is too wide.

### Event type map and metadata

Never persist `Type.AssemblyQualifiedName`. Renaming a namespace would break every stream. Map stable string names to CLR types explicitly.

```csharp
using System.Text.Json;
using Ordering.Domain;

namespace Ordering.Infrastructure.EventStore;

public sealed class EventTypeMap
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, Type> _byName = new()
    {
        ["order-placed.v1"] = typeof(OrderPlaced),
        ["order-paid.v1"] = typeof(OrderPaid),
        ["order-shipped.v1"] = typeof(OrderShipped),
        ["order-cancelled.v1"] = typeof(OrderCancelled),
    };

    private readonly Dictionary<Type, string> _byType;

    public EventTypeMap() => _byType = _byName.ToDictionary(kv => kv.Value, kv => kv.Key);

    public string NameOf(IOrderEvent e) => _byType[e.GetType()];

    public byte[] Serialize(IOrderEvent e) => JsonSerializer.SerializeToUtf8Bytes(e, e.GetType(), Json);

    public IOrderEvent? Deserialize(string name, ReadOnlySpan<byte> data) =>
        _byName.TryGetValue(name, out var type)
            ? (IOrderEvent?)JsonSerializer.Deserialize(data, type, Json)
            : null; // unknown type: skip, do not crash the fold
}

public sealed record EventMetadata(
    Guid CorrelationId,
    Guid CausationId,
    string? TenantId,
    string? UserId,
    int SchemaVersion = 1);
```

Metadata carries correlation (whole business flow), causation (the message that triggered this event), tenant, and user. Keep PII out of metadata too.

### KurrentDB: client and store

```csharp
// Program.cs
builder.Services.AddSingleton(_ =>
    new KurrentDBClient(KurrentDBClientSettings.Create(
        builder.Configuration.GetConnectionString("KurrentDb")!))); // kurrentdb://user:pass@host:2113?tls=true
builder.Services.AddSingleton<EventTypeMap>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<KurrentOrderStore>();
```

Credentials and TLS settings belong in the connection string from secrets. Use `tls=false` only for local containers.

```csharp
using System.Text.Json;
using KurrentDB.Client;
using Ordering.Domain;

namespace Ordering.Infrastructure.EventStore;

public sealed class KurrentOrderStore(KurrentDBClient client, EventTypeMap types)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<(OrderState State, ulong? Revision)> LoadAsync(Guid orderId, CancellationToken ct)
    {
        var result = client.ReadStreamAsync(
            Direction.Forwards, StreamNames.Order(orderId), StreamPosition.Start, cancellationToken: ct);

        if (await result.ReadState == ReadState.StreamNotFound)
            return (OrderState.Initial, null);

        var state = OrderState.Initial;
        ulong? revision = null;
        await foreach (var resolved in result)
        {
            if (types.Deserialize(resolved.OriginalEvent.EventType, resolved.OriginalEvent.Data.Span) is { } e)
                state = OrderDecider.Evolve(state, e);
            revision = resolved.OriginalEventNumber.ToUInt64();
        }
        return (state, revision);
    }

    public async Task AppendAsync(
        Guid orderId, ulong? expectedRevision, IReadOnlyList<IOrderEvent> events,
        EventMetadata metadata, Guid commandId, CancellationToken ct)
    {
        var metadataBytes = JsonSerializer.SerializeToUtf8Bytes(metadata, Json);
        var data = events.Select((e, i) => new EventData(
            Uuid.FromGuid(DeterministicGuid.From(commandId, i)), // retried command = same ids = deduplicated
            types.NameOf(e), types.Serialize(e), metadataBytes)).ToArray();

        var stream = StreamNames.Order(orderId);
        if (expectedRevision is null)
            await client.AppendToStreamAsync(stream, StreamState.NoStream, data, cancellationToken: ct);
        else
            await client.AppendToStreamAsync(stream, StreamState.StreamRevision(expectedRevision.Value), data, cancellationToken: ct);
    }
}

public static class DeterministicGuid
{
    public static Guid From(Guid seed, int index)
    {
        Span<byte> bytes = stackalloc byte[16];
        seed.TryWriteBytes(bytes);
        bytes[15] ^= (byte)index;
        return new Guid(bytes);
    }
}
```

Event ids make writes idempotent, but only when an expected revision is supplied; with `StreamState.Any` duplicates within the deduplication window are dropped by id but you lose conflict detection. Always pass `NoStream` or a revision for aggregates. A stale write throws `WrongExpectedVersionException`: reload, re-decide, retry a bounded number of times.

### Command handler (load, decide, append, retry)

```csharp
using KurrentDB.Client;
using Ordering.Domain;

namespace Ordering.Application;

public sealed class OrderCommandHandler(KurrentOrderStore store, TimeProvider clock)
{
    public async Task HandleAsync(Guid orderId, OrderCommand command, EventMetadata metadata, Guid commandId, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var (state, revision) = await store.LoadAsync(orderId, ct);
            var events = OrderDecider.Decide(command, state, clock);
            if (events.Count == 0) return;

            try
            {
                await store.AppendAsync(orderId, revision, events, metadata, commandId, ct);
                return;
            }
            catch (WrongExpectedVersionException) when (attempt < 3)
            {
                // someone else appended: loop re-reads and re-decides against fresh state
            }
        }
    }
}
```

Retrying is only safe because `Decide` is re-run on fresh state, never the old result re-appended.

### KurrentDB: catch-up subscription with checkpoint

A subscription replays history from a stored position, then switches to live. Persist the position **in the same transaction** as the read-model change so a crash never skips or double-applies.

```csharp
using KurrentDB.Client;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Ordering.Infrastructure.Projections;

public sealed class OrderSummarySubscriber(
    KurrentDBClient client, NpgsqlDataSource db, EventTypeMap types, ILogger<OrderSummarySubscriber> logger)
    : BackgroundService
{
    private const string Name = "order-summary";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await RunAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogError(ex, "Subscription {Name} dropped, resubscribing", Name);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var start = await LoadCheckpointAsync(ct);
        await using var sub = client.SubscribeToAll(
            start,
            filterOptions: new SubscriptionFilterOptions(StreamFilter.Prefix("order-")),
            cancellationToken: ct);

        await foreach (var message in sub.Messages.WithCancellation(ct))
        {
            switch (message)
            {
                case StreamMessage.Event(var resolved) when resolved.OriginalPosition is { } position:
                {
                    if (types.Deserialize(resolved.OriginalEvent.EventType, resolved.OriginalEvent.Data.Span) is not { } e)
                        break; // not ours; the checkpoint message below advances the position

                    await using var conn = await db.OpenConnectionAsync(ct);
                    await using var tx = await conn.BeginTransactionAsync(ct);
                    await OrderSummaryWriter.ApplyAsync(conn, tx, e, position.CommitPosition, ct); // idempotent upsert
                    await SaveCheckpointAsync(conn, tx, position, ct);
                    await tx.CommitAsync(ct);
                    break;
                }
                case StreamMessage.AllStreamCheckpointReached(var checkpoint):
                {
                    await using var conn = await db.OpenConnectionAsync(ct);
                    await using var tx = await conn.BeginTransactionAsync(ct);
                    await SaveCheckpointAsync(conn, tx, checkpoint, ct);
                    await tx.CommitAsync(ct);
                    break;
                }
            }
        }
    }

    private async Task<FromAll> LoadCheckpointAsync(CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT commit_position, prepare_position FROM checkpoints WHERE name = $1");
        cmd.Parameters.AddWithValue(Name);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? FromAll.After(new Position((ulong)reader.GetInt64(0), (ulong)reader.GetInt64(1)))
            : FromAll.Start;
    }

    private static async Task SaveCheckpointAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Position p, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO checkpoints (name, commit_position, prepare_position) VALUES ($1, $2, $3)
            ON CONFLICT (name) DO UPDATE SET commit_position = EXCLUDED.commit_position, prepare_position = EXCLUDED.prepare_position
            """, conn, tx);
        cmd.Parameters.AddWithValue(Name);
        cmd.Parameters.AddWithValue((long)p.CommitPosition);
        cmd.Parameters.AddWithValue((long)p.PreparePosition);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
```

The read-model write and the checkpoint share one `NpgsqlTransaction`, so a crash cannot skip or double-apply an event. `StreamMessage.AllStreamCheckpointReached` is sent periodically under a filter (documented as every 32 non-system events) and carries a `Position` with no event; saving it lets the cursor move past events the filter skipped.

### Marten: configuration

```csharp
using Marten;
using Marten.Events.Projections;
using JasperFx.Events;
using JasperFx.Events.Projections;
using Ordering.Domain;

builder.Services.AddMarten(opts =>
    {
        opts.Connection(builder.Configuration.GetConnectionString("Postgres")!);
        opts.DatabaseSchemaName = "ordering";

        opts.Events.StreamIdentity = StreamIdentity.AsGuid;

        // Write-model snapshot used by FetchForWriting. Inline = same transaction, always current.
        opts.Projections.Snapshot<OrderAggregate>(SnapshotLifecycle.Inline);

        // Read models: Async = background daemon, eventually consistent, cheap on the write path.
        opts.Projections.Add<OrderSummaryProjection>(ProjectionLifecycle.Async);
        opts.Projections.Add<CustomerOrdersProjection>(ProjectionLifecycle.Async);

        opts.Events.MetadataConfig.CorrelationIdEnabled = true;
        opts.Events.MetadataConfig.CausationIdEnabled = true;
        opts.Events.MetadataConfig.HeadersEnabled = true;
    })
    .UseLightweightSessions()                 // no identity map: smaller memory, fewer surprises
    .AddAsyncDaemon(DaemonMode.HotCold);      // one active daemon node across a cluster
```

Namespaces for projection types have moved between Marten major versions; if a using does not resolve, let the IDE find the type and check the release notes of the version you pin.

### Marten: aggregate, handler, `FetchForWriting`

Marten builds the aggregate by calling `Create`/`Apply` methods for each event. Use `FetchForWriting<T>`: it returns the current aggregate plus a stream handle that enforces optimistic concurrency on `SaveChangesAsync`, and it works regardless of whether the aggregate projection is live, inline, or async.

```csharp
using Marten;
using Ordering.Domain;

namespace Ordering.Infrastructure.Marten;

public sealed class OrderAggregate
{
    public Guid Id { get; set; }
    public OrderStatus Status { get; set; }
    public decimal Total { get; set; }

    public void Apply(OrderPlaced e) { Id = e.OrderId; Status = OrderStatus.Placed; Total = e.Lines.Sum(l => l.Quantity * l.UnitPrice); }
    public void Apply(OrderPaid _) => Status = OrderStatus.Paid;
    public void Apply(OrderShipped _) => Status = OrderStatus.Shipped;
    public void Apply(OrderCancelled _) => Status = OrderStatus.Cancelled;

    public OrderState ToState() => new(Id, Status, Total);
}

public sealed class MartenOrderHandler(IDocumentSession session, TimeProvider clock)
{
    public async Task PlaceAsync(PlaceOrder command, Guid correlationId, CancellationToken ct)
    {
        session.CorrelationId = correlationId.ToString();
        var events = OrderDecider.Decide(command, OrderState.Initial, clock);
        session.Events.StartStream<OrderAggregate>(command.OrderId, events.Cast<object>().ToArray());
        await session.SaveChangesAsync(ct);
    }

    public async Task HandleAsync(Guid orderId, OrderCommand command, Guid correlationId, CancellationToken ct)
    {
        session.CorrelationId = correlationId.ToString();

        var stream = await session.Events.FetchForWriting<OrderAggregate>(orderId, ct);
        if (stream.Aggregate is null) throw new KeyNotFoundException($"Order {orderId} not found.");

        // Read-only use of the aggregate: derive events, never mutate stream.Aggregate.
        var events = OrderDecider.Decide(command, stream.Aggregate.ToState(), clock);
        if (events.Count == 0) return;

        stream.AppendMany(events.Cast<object>().ToArray());
        await session.SaveChangesAsync(ct); // ConcurrencyException if another writer won
    }
}
```

Mutating `stream.Aggregate` in the handler with an inline snapshot can double-apply the change (once by your mutation, once by `Apply`), and Marten documents this as unsupported. The event is the change.

Marten also has a lower-level `Append(streamId, expectedVersion, events)` for explicit versions; the docs recommend `FetchForWriting` instead, and explicit expected-version append requires the rich append mode while the default is the quick mode.

### Marten: projections (inline, async, multi-stream)

```csharp
using JasperFx.Events;
using Marten.Events.Aggregation;
using Marten.Events.Projections;
using Ordering.Domain;

namespace Ordering.Infrastructure.Marten;

public sealed record OrderSummary(Guid Id, Guid CustomerId, OrderStatus Status, decimal Total, DateTimeOffset PlacedAt);

// One stream -> one document. Async so the write path stays cheap.
public sealed class OrderSummaryProjection : SingleStreamProjection<OrderSummary, Guid>
{
    public static OrderSummary Create(OrderPlaced e) =>
        new(e.OrderId, e.CustomerId, OrderStatus.Placed, e.Lines.Sum(l => l.Quantity * l.UnitPrice), e.PlacedAt);

    public static OrderSummary Apply(OrderPaid _, OrderSummary current) => current with { Status = OrderStatus.Paid };
    public static OrderSummary Apply(OrderShipped _, OrderSummary current) => current with { Status = OrderStatus.Shipped };
    public static OrderSummary Apply(OrderCancelled _, OrderSummary current) => current with { Status = OrderStatus.Cancelled };
}

public sealed class CustomerOrders
{
    public Guid Id { get; set; }                 // customer id
    public int OrdersPlaced { get; set; }
    public decimal LifetimeValue { get; set; }
}

// Many streams -> one document, grouped by a key on the event.
public sealed class CustomerOrdersProjection : MultiStreamProjection<CustomerOrders, Guid>
{
    public CustomerOrdersProjection() => Identity<OrderPlaced>(e => e.CustomerId);

    public void Apply(OrderPlaced e, CustomerOrders view)
    {
        view.OrdersPlaced++;
        view.LifetimeValue += e.Lines.Sum(l => l.Quantity * l.UnitPrice);
    }
}
```

Which lifecycle:

| Lifecycle | Written | Consistency | Use for |
| --- | --- | --- | --- |
| `Live` | On demand, in memory | Always current | Rare reads, short streams |
| `Inline` | Same transaction as append | Strong | Write-model snapshot, tiny read models |
| `Async` | Daemon, after commit | Eventual | Lists, dashboards, cross-stream views |

Immutable `Apply` methods that return the new document are supported by recent Marten; if your pinned version does not accept them, use mutating `Apply(event, document)` methods.

### Marten: rebuilds, replays, async daemon operations

Projections are disposable. When logic changes or a bug corrupted a read model, drop and rebuild from the log.

```csharp
public sealed class ProjectionAdmin(IDocumentStore store)
{
    public async Task RebuildOrderSummaryAsync(CancellationToken ct)
    {
        using var daemon = await store.BuildProjectionDaemonAsync();
        await daemon.RebuildProjectionAsync(nameof(OrderSummaryProjection), TimeSpan.FromMinutes(30), ct);
    }
}
```

For a zero-downtime change, register the new projection version side by side under a new name or version, let it catch up, switch readers, then retire the old one. Practice a full rebuild against production-sized data before you need it in an incident.

### Hand-rolled PostgreSQL event store: schema

```sql
-- Migrations/001_event_store.sql
CREATE TABLE streams (
    stream_id   text   PRIMARY KEY,
    version     bigint NOT NULL
);

CREATE TABLE events (
    position       bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, -- global order hint, may have gaps
    stream_id      text        NOT NULL REFERENCES streams (stream_id),
    version        bigint      NOT NULL,
    event_id       uuid        NOT NULL,
    event_type     text        NOT NULL,
    data           jsonb       NOT NULL,
    metadata       jsonb       NOT NULL DEFAULT '{}',
    created_at     timestamptz NOT NULL DEFAULT now(),
    transaction_id xid8        NOT NULL DEFAULT pg_current_xact_id(),
    UNIQUE (stream_id, version),
    UNIQUE (event_id)
);

CREATE INDEX ix_events_tx_position ON events (transaction_id, position);

CREATE TABLE snapshots (
    stream_id text   PRIMARY KEY,
    version   bigint NOT NULL,
    state     jsonb  NOT NULL
);

CREATE TABLE checkpoints (
    name            text   PRIMARY KEY,
    commit_position bigint NOT NULL DEFAULT 0,
    prepare_position bigint NOT NULL DEFAULT 0,
    last_tx         xid8,
    last_position   bigint NOT NULL DEFAULT 0
);

CREATE TABLE outbox (
    id          uuid        PRIMARY KEY,
    type        text        NOT NULL,
    payload     jsonb       NOT NULL,
    created_at  timestamptz NOT NULL DEFAULT now(),
    sent_at     timestamptz
);
```

The `streams` row is the concurrency guard; `UNIQUE (stream_id, version)` is the backstop. Grant the app role only `INSERT`/`SELECT` on `events` and no `UPDATE`/`DELETE`, so the log is append-only by permission, not by convention.

### Hand-rolled PostgreSQL event store: append and read

```csharp
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Ordering.Domain;

namespace Ordering.Infrastructure.EventStore;

public sealed class WrongExpectedVersionException(string stream, long expected)
    : Exception($"Stream {stream} is not at version {expected}.");

public sealed class PostgresEventStore(NpgsqlDataSource db, EventTypeMap types)
{
    public async Task<(OrderState State, long Version)> LoadAsync(string stream, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand(
            "SELECT version, event_type, data FROM events WHERE stream_id = $1 ORDER BY version");
        cmd.Parameters.AddWithValue(stream);

        var state = OrderState.Initial;
        long version = 0;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            version = reader.GetInt64(0);
            var bytes = System.Text.Encoding.UTF8.GetBytes(reader.GetString(2));
            if (types.Deserialize(reader.GetString(1), bytes) is { } e)
                state = OrderDecider.Evolve(state, e);
        }
        return (state, version);
    }

    public async Task AppendAsync(
        string stream, long expectedVersion, IReadOnlyList<IOrderEvent> events,
        EventMetadata metadata, Guid commandId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // 1) Version guard: creates the stream or bumps it only if the version matches.
        var newVersion = expectedVersion + events.Count;
        await using (var guard = new NpgsqlCommand(
            expectedVersion == 0
                ? "INSERT INTO streams (stream_id, version) VALUES ($1, $2) ON CONFLICT DO NOTHING"
                : "UPDATE streams SET version = $2 WHERE stream_id = $1 AND version = $3",
            conn, tx))
        {
            guard.Parameters.AddWithValue(stream);
            guard.Parameters.AddWithValue(newVersion);
            if (expectedVersion != 0) guard.Parameters.AddWithValue(expectedVersion);
            if (await guard.ExecuteNonQueryAsync(ct) == 0)
                throw new WrongExpectedVersionException(stream, expectedVersion);
        }

        // 2) Events rows. event_id is derived from the command id, so a retried command conflicts instead of duplicating.
        var metaJson = JsonSerializer.Serialize(metadata);
        for (var i = 0; i < events.Count; i++)
        {
            await using var insert = new NpgsqlCommand(
                """
                INSERT INTO events (stream_id, version, event_id, event_type, data, metadata)
                VALUES ($1, $2, $3, $4, $5, $6)
                """, conn, tx);
            insert.Parameters.AddWithValue(stream);
            insert.Parameters.AddWithValue(expectedVersion + i + 1);
            insert.Parameters.AddWithValue(DeterministicGuid.From(commandId, i));
            insert.Parameters.AddWithValue(types.NameOf(events[i]));
            insert.Parameters.Add(new NpgsqlParameter { Value = System.Text.Encoding.UTF8.GetString(types.Serialize(events[i])), NpgsqlDbType = NpgsqlDbType.Jsonb });
            insert.Parameters.Add(new NpgsqlParameter { Value = metaJson, NpgsqlDbType = NpgsqlDbType.Jsonb });
            try { await insert.ExecuteNonQueryAsync(ct); }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                throw new WrongExpectedVersionException(stream, expectedVersion);
            }
        }

        // 3) Outbox rows go in the SAME transaction (see Outbox section).
        await tx.CommitAsync(ct);
    }
}
```

Always parameterize, as above; stream names and event types may come from messages you do not control.

### Hand-rolled: safe global reads for subscribers

An identity `position` is assigned at insert, but transactions commit in a different order. A poller reading `WHERE position > @last` can see position 11 commit before position 10 and skip 10 forever. Fix: store the writing transaction id (`xid8`, set above) and only read events from transactions older than every still-running one.

```sql
SELECT position, stream_id, version, event_type, data, metadata, transaction_id
FROM events
WHERE (transaction_id, position) > ($1::xid8, $2)
  AND transaction_id < pg_snapshot_xmin(pg_current_snapshot())
ORDER BY transaction_id, position
LIMIT 500;
```

Persist `(last_tx, last_position)` per subscriber in the `checkpoints` row inside the transaction that updates the read model. Poll with a short delay (for example 250 ms to 1 s), or wake on `LISTEN/NOTIFY` and fall back to polling, because notifications can be lost.

### Snapshots

Snapshots bound rehydration cost; they are a cache, never the source of truth. Add them only after measuring (a few hundred events folds in microseconds).

```csharp
public async Task<(OrderState State, long Version)> LoadWithSnapshotAsync(string stream, CancellationToken ct)
{
    var (state, version) = await TryLoadSnapshotAsync(stream, ct) ?? (OrderState.Initial, 0L);

    await using var cmd = db.CreateCommand(
        "SELECT version, event_type, data FROM events WHERE stream_id = $1 AND version > $2 ORDER BY version");
    cmd.Parameters.AddWithValue(stream);
    cmd.Parameters.AddWithValue(version);

    await using var reader = await cmd.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
    {
        version = reader.GetInt64(0);
        if (types.Deserialize(reader.GetString(1), System.Text.Encoding.UTF8.GetBytes(reader.GetString(2))) is { } e)
            state = OrderDecider.Evolve(state, e);
    }
    return (state, version);
}
```

Write a snapshot every N events (for example 200) or by background job. Tag it with a **snapshot schema version** and discard it when `OrderState` changes shape; the events can always rebuild it. In Marten, `Snapshot<T>(SnapshotLifecycle.Inline | Async)` does this for you, and an opt-in node-local aggregate cache for `FetchForWriting` exists for hot aggregates; measure before enabling.

### Idempotent projections

Delivery is at-least-once: after a crash or resubscribe you will see events again. Make handlers safe to repeat.

```csharp
public static class OrderSummaryWriter
{
    // Idempotent: unconditional upsert guarded by the event's global position.
    public static async Task ApplyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, IOrderEvent e, ulong position, CancellationToken ct)
    {
        const string sql = """
            INSERT INTO order_summary (id, status, total, last_position)
            VALUES ($1, $2, $3, $4)
            ON CONFLICT (id) DO UPDATE
               SET status = EXCLUDED.status, total = EXCLUDED.total, last_position = EXCLUDED.last_position
             WHERE order_summary.last_position < EXCLUDED.last_position
            """;
        // bind per event type (Placed inserts; Paid/Shipped/Cancelled update status) ...
        await Task.CompletedTask;
    }
}
```

Techniques: (1) upserts keyed by id; (2) a `last_position` guard so older events never overwrite newer state; (3) checkpoint and read-model write in one transaction; (4) for side effects that cannot be transactional (email), record a processed-event-id table and check it first. Prefer rebuilding read models to patching them.

### Event versioning and upcasting

Events are immutable, so the schema must evolve around them. Prefer in this order: (1) **non-breaking changes** (add a nullable property, tolerate missing fields), (2) **new event type with a new name** (`order-placed.v2`) plus an **upcaster**, (3) stream migration only as last resort.

```csharp
using System.Text.Json.Nodes;

namespace Ordering.Infrastructure.EventStore;

// v1 stored a single "address" string; v2 stores a structured ShippingAddress.
public static class Upcasters
{
    public static (string Type, JsonNode Data) Upcast(string type, JsonNode data) => type switch
    {
        "order-placed.v1" => ("order-placed.v2", OrderPlacedV1ToV2(data)),
        _ => (type, data),
    };

    private static JsonNode OrderPlacedV1ToV2(JsonNode v1)
    {
        var o = v1.DeepClone().AsObject();
        var legacy = o["address"]?.GetValue<string>();
        o.Remove("address");
        o["shippingAddress"] = new JsonObject { ["line1"] = legacy ?? "", ["country"] = "unknown" };
        return o;
    }
}
```

Apply upcasters between raw bytes and deserialization so `Evolve` and projections only ever see the latest shape, and chain them (`v1 -> v2 -> v3`). Keep the raw stored event untouched. Write a test with a stored v1 sample for every upcaster, forever. Marten and other libraries ship upcasting hooks and event type aliases; the hand-rolled function above is the library-agnostic shape of the same idea. Avoid renaming CLR types without an alias, and avoid publishing the internal event as the public contract.

### GDPR and crypto-shredding

Rule one: keep personal data out of events where possible (store a reference to a mutable `Customer` record). Rule two: when PII must be in an event, encrypt it with a **per-subject key** held outside the event store; erasure = delete the key.

```csharp
using System.Security.Cryptography;

namespace Ordering.Infrastructure.Security;

public interface ISubjectKeyStore
{
    Task<byte[]?> GetKeyAsync(Guid subjectId, CancellationToken ct);       // null if shredded
    Task<byte[]> GetOrCreateKeyAsync(Guid subjectId, CancellationToken ct);
    Task DeleteKeyAsync(Guid subjectId, CancellationToken ct);             // the "right to erasure"
}

public sealed class CryptoShredder(ISubjectKeyStore keys)
{
    public async Task<string> EncryptAsync(Guid subjectId, string plaintext, CancellationToken ct)
    {
        var key = await keys.GetOrCreateKeyAsync(subjectId, ct);
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var data = System.Text.Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[data.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];

        using var aes = new AesGcm(key, tag.Length);
        aes.Encrypt(nonce, data, cipher, tag, associatedData: subjectId.ToByteArray());
        return Convert.ToBase64String([.. nonce, .. tag, .. cipher]);
    }

    public async Task<string?> DecryptAsync(Guid subjectId, string payload, CancellationToken ct)
    {
        var key = await keys.GetKeyAsync(subjectId, ct);
        if (key is null) return null; // shredded: project as "[erased]"

        var all = Convert.FromBase64String(payload);
        var nonce = all.AsSpan(0, AesGcm.NonceByteSizes.MaxSize);
        var tag = all.AsSpan(nonce.Length, AesGcm.TagByteSizes.MaxSize);
        var cipher = all.AsSpan(nonce.Length + tag.Length);
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(key, tag.Length);
        aes.Decrypt(nonce, cipher, tag, plain, associatedData: subjectId.ToByteArray());
        return System.Text.Encoding.UTF8.GetString(plain);
    }
}
```

Operational notes: wrap subject keys with a KEK in a KMS or HSM, back up key storage with a retention policy that honors deletion, and make projections and read models tolerate `null` (erased). Crypto-shredding protects only data that was encrypted from the start. Data once written in clear text needs stream rewrite or deletion, so decide this before the first production event. Whether erasure through key deletion satisfies your regulator is a legal question; confirm it with counsel.

### Outbox and integration events

Domain events are a private schema; other services get **integration events** with a stable, versioned contract. Do not expose the event store to other services.

```csharp
// Same transaction as the append, so "event stored" and "message to publish" cannot diverge.
await using var outbox = new NpgsqlCommand(
    "INSERT INTO outbox (id, type, payload) VALUES ($1, $2, $3)", conn, tx);
outbox.Parameters.AddWithValue(Guid.CreateVersion7());
outbox.Parameters.AddWithValue("ordering.order-shipped.v1");
outbox.Parameters.Add(new NpgsqlParameter
{
    Value = JsonSerializer.Serialize(new OrderShippedIntegrationEvent(orderId, trackingNumber)),
    NpgsqlDbType = NpgsqlDbType.Jsonb,
});
await outbox.ExecuteNonQueryAsync(ct);

public sealed record OrderShippedIntegrationEvent(Guid OrderId, string TrackingNumber);
```

A separate dispatcher reads unsent rows and publishes with at-least-once delivery; consumers deduplicate by message id. With KurrentDB, a subscription that maps events and publishes them is the outbox; its checkpoint is the delivery cursor. Marten integrates with Wolverine to commit events and outgoing messages together. Details: [wolverine-outbox-messaging](wolverine-outbox-messaging.md), [masstransit-outbox-messaging](masstransit-outbox-messaging.md), [event-driven-architecture](event-driven-architecture.md).

### API endpoint and consistency model

The write side is strongly consistent per stream; read models fed by subscriptions are eventually consistent. Make that explicit in the API instead of hiding it.

```csharp
using Microsoft.AspNetCore.Http.HttpResults;

namespace Ordering.Api;

public static class OrderEndpoints
{
    public static IEndpointRouteBuilder MapOrders(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/orders").WithTags("Orders");

        group.MapPost("/", async Task<Results<Accepted<OrderAccepted>, ProblemHttpResult>> (
            PlaceOrderRequest body, OrderCommandHandler handler, HttpContext http, CancellationToken ct) =>
        {
            var orderId = Guid.CreateVersion7();
            var commandId = Guid.TryParse(http.Request.Headers["Idempotency-Key"], out var k) ? k : Guid.CreateVersion7();
            await handler.HandleAsync(orderId, new PlaceOrder(orderId, body.CustomerId, [.. body.Lines]),
                new EventMetadata(commandId, commandId, null, http.User.Identity?.Name), commandId, ct);

            return TypedResults.Accepted($"/api/v1/orders/{orderId}", new OrderAccepted(orderId)); // 202: read model may lag
        });

        return app;
    }
}

public sealed record PlaceOrderRequest(Guid CustomerId, List<OrderLine> Lines);
public sealed record OrderAccepted(Guid OrderId);
```

Use `202 Accepted` plus a link for projected resources. When a client must read its own write, either return the aggregate state from the command response (strong), query an inline projection, or poll until the read model's `version` or `last_position` reaches the position returned from the append. Map `WrongExpectedVersionException` or Marten's `ConcurrencyException` to `409 Conflict` via problem details. A client-supplied `If-Match: <version>` can carry the expected version end to end.

### Performance and operations

- Keep streams short (usually under a few thousand events); split by lifecycle, for example one stream per order, not per customer.
- Batch appends: one append call per command, with all resulting events.
- Rehydrate with `ReadStreamAsync`/`SELECT ... ORDER BY version` streamed, never `ToListAsync` for long streams; avoid loading `$all`.
- Index `(stream_id, version)` (unique) and, for pollers, `(transaction_id, position)`.
- Serialize with `System.Text.Json` and a source-generated context where hot; JSON is slower than binary but debuggable.
- Projection lag is a metric: expose `head_position - checkpoint_position` through OpenTelemetry and alert on it.
- Rebuild projections into a new table/version and swap, rather than truncating the live one.
- Tag spans with `stream_id`, `expected_version`, and correlation id; instrument retries on conflict.

## Testing

### Given-When-Then on the decider (no infrastructure)

```csharp
using Ordering.Domain;
using Xunit;

namespace Ordering.Tests;

public sealed class OrderDeciderTests
{
    private static readonly Guid OrderId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CustomerId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
    private readonly TimeProvider _clock = new FixedClock(Now);

    private static readonly OrderPlaced Placed = new(OrderId, CustomerId, [new("SKU-1", 2, 10m)], Now);

    private IReadOnlyList<IOrderEvent> When(OrderCommand command, params IOrderEvent[] given) =>
        OrderDecider.Decide(command, OrderDecider.Fold(given), _clock);

    [Fact]
    public void Placing_a_valid_order_emits_OrderPlaced() =>
        Assert.Equal(
            [Placed],
            When(new PlaceOrder(OrderId, CustomerId, [new("SKU-1", 2, 10m)])));

    [Fact]
    public void Shipping_an_unpaid_order_is_rejected() =>
        Assert.Throws<DomainRuleException>(() => When(new ShipOrder("TRK-1"), Placed));

    [Fact]
    public void Paying_twice_is_rejected_after_payment() =>
        Assert.Throws<DomainRuleException>(() =>
            When(new PayOrder("PAY-2"), Placed, new OrderPaid(OrderId, "PAY-1", Now)));

    [Fact]
    public void Evolve_ignores_unknown_future_events()
    {
        var state = OrderDecider.Fold([Placed]);
        Assert.Equal(state, OrderDecider.Evolve(state, new UnknownFutureEvent()));
    }

    private sealed record UnknownFutureEvent : IOrderEvent;
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
}
```

Test the stream against `Fold(events)` and compare **events**, not state. That is what makes tests survive state refactoring.

### Concurrency and persistence tests with Testcontainers

```csharp
using Npgsql;
using Ordering.Domain;
using Ordering.Infrastructure.EventStore;
using Testcontainers.PostgreSql;
using Xunit;

namespace Ordering.Tests;

public sealed class PostgresEventStoreTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private NpgsqlDataSource _db = null!;
    private PostgresEventStore _store = null!;

    public async ValueTask InitializeAsync()
    {
        await _pg.StartAsync();
        _db = NpgsqlDataSource.Create(_pg.GetConnectionString());
        await using var cmd = _db.CreateCommand(await File.ReadAllTextAsync("Migrations/001_event_store.sql"));
        await cmd.ExecuteNonQueryAsync();
        _store = new PostgresEventStore(_db, new EventTypeMap());
    }

    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); await _pg.DisposeAsync(); }

    private static readonly EventMetadata Meta = new(Guid.NewGuid(), Guid.NewGuid(), null, "tests");

    [Fact]
    public async Task Concurrent_append_to_same_version_conflicts()
    {
        var id = Guid.NewGuid();
        var stream = StreamNames.Order(id);
        var placed = new OrderPlaced(id, Guid.NewGuid(), [new("SKU", 1, 5m)], DateTimeOffset.UtcNow);

        await _store.AppendAsync(stream, 0, [placed], Meta, Guid.NewGuid(), default);
        await _store.AppendAsync(stream, 1, [new OrderPaid(id, "PAY-1", DateTimeOffset.UtcNow)], Meta, Guid.NewGuid(), default);

        await Assert.ThrowsAsync<WrongExpectedVersionException>(() =>
            _store.AppendAsync(stream, 1, [new OrderCancelled(id, "late", DateTimeOffset.UtcNow)], Meta, Guid.NewGuid(), default));
    }

    [Fact]
    public async Task Retried_command_does_not_duplicate_events()
    {
        var id = Guid.NewGuid();
        var stream = StreamNames.Order(id);
        var commandId = Guid.NewGuid();
        var placed = new OrderPlaced(id, Guid.NewGuid(), [new("SKU", 1, 5m)], DateTimeOffset.UtcNow);

        await _store.AppendAsync(stream, 0, [placed], Meta, commandId, default);
        await Assert.ThrowsAsync<WrongExpectedVersionException>(() =>
            _store.AppendAsync(stream, 0, [placed], Meta, commandId, default));

        var (_, version) = await _store.LoadAsync(stream, default);
        Assert.Equal(1, version);
    }
}
```

For Marten, run the same style of test against a `PostgreSqlContainer` with `AddMarten` and, for async projections, wait for the daemon (`WaitForNonStaleProjectionDataAsync` on the store) before asserting on read models instead of sleeping. For KurrentDB, run the KurrentDB container image in insecure mode with a generic Testcontainers `ContainerBuilder`, and use a fresh stream name per test. See [integration-testing](../../dotnet-testing/references/integration-testing.md) for fixture and collection patterns.

## Critical Rules

1. **Events are immutable facts in the past tense.** Never update or delete them in normal operation; corrections are new events.
2. **Always append with an expected version.** Without it, concurrent writers silently overwrite each other's decisions.
3. **Keep `Decide` and `Evolve` pure.** No I/O, clocks, or randomness inside; inject `TimeProvider` and ids. Pure code makes Given-When-Then tests trivial.
4. **`Evolve` never throws or validates.** Past events must always fold, including types you do not know yet.
5. **Retry conflicts by reloading and re-deciding**, bounded to a few attempts; never replay the stale decision.
6. **Use stable event type names** (`order-placed.v1`) and an explicit type map. Assembly-qualified names make refactoring destructive.
7. **Design for versioning from day one:** tolerant readers, upcasters between raw and typed, tests with stored old samples.
8. **Projections are rebuildable and idempotent.** Checkpoint and read-model write share a transaction, and applying an event twice yields the same result.
9. **One stream per aggregate instance, kept short.** Wide streams create conflicts; long streams slow rehydration.
10. **Do not leak domain events across service boundaries.** Publish versioned integration events via outbox.
11. **Never place PII in clear text in events** unless it can be erased: reference it, or encrypt per subject and store keys elsewhere.
12. **Carry correlation, causation, tenant, and user in metadata**, set by the application layer, not by handlers guessing.
13. **Snapshots are caches**, versioned, safe to delete, and added only after measurement.
14. **Treat async read models as eventually consistent** and say so in the API (202, links, version tokens).
15. **The log is append-only by permission:** grant no `UPDATE`/`DELETE` on the events table to the application role.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: appending without an expected version lets concurrent commands overwrite each other
await client.AppendToStreamAsync(stream, StreamState.Any, events);

// ✅ CORRECT: use the revision read with the state (or NoStream for creation)
await client.AppendToStreamAsync(stream, new StreamRevision(revision), events);

// ❌ WRONG: CRUD-style events carry no business intent and are useless for projections and audits
public sealed record OrderUpdated(Guid Id, OrderStatus NewStatus, decimal NewTotal);

// ✅ CORRECT: one event per business fact, named in the past tense
public sealed record OrderShipped(Guid OrderId, string TrackingNumber, DateTimeOffset ShippedAt);

// ❌ WRONG: Evolve validates business rules, so an old event that violates today's rules breaks rehydration
OrderPaid e => state.Status == OrderStatus.Placed ? state with { Status = OrderStatus.Paid } : throw new DomainRuleException("...");

// ✅ CORRECT: Evolve only applies facts; rules live in Decide
OrderPaid => state with { Status = OrderStatus.Paid };

// ❌ WRONG: event type name is the assembly-qualified CLR name, so a namespace move corrupts every stream
var eventType = @event.GetType().AssemblyQualifiedName!;

// ✅ CORRECT: explicit, stable names from a type map
var eventType = types.NameOf(@event); // "order-placed.v1"

// ❌ WRONG: mutating the aggregate returned by FetchForWriting with an inline snapshot can double-apply the change
var stream = await session.Events.FetchForWriting<OrderAggregate>(id, ct);
stream.Aggregate.Status = OrderStatus.Shipped;
stream.AppendOne(new OrderShipped(id, "TRK-1", now));

// ✅ CORRECT: read the aggregate, return events, let Apply change the state
var stream = await session.Events.FetchForWriting<OrderAggregate>(id, ct);
stream.AppendMany(OrderDecider.Decide(new ShipOrder("TRK-1"), stream.Aggregate!.ToState(), clock).Cast<object>().ToArray());

// ❌ WRONG: projection updates the read model, then stores the checkpoint in a separate step; a crash in between replays or skips
await readModel.UpsertAsync(e, ct);
await checkpoints.SaveAsync(position, ct);

// ✅ CORRECT: one transaction for read-model change and checkpoint, plus an idempotent upsert
await using var tx = await db.BeginTransactionAsync(ct);
await OrderSummaryWriter.ApplyAsync(tx, e, position, ct);
await SaveCheckpointAsync(tx, position, ct);
await tx.CommitAsync(ct);

// ❌ WRONG: subscriber polls by identity position only, so late-committing lower positions are skipped forever
// SELECT * FROM events WHERE position > @last ORDER BY position LIMIT 500;

// ✅ CORRECT: order by (transaction_id, position) and ignore transactions still in flight (SQL shown in Templates)
// WHERE (transaction_id, position) > (@tx, @pos) AND transaction_id < pg_snapshot_xmin(pg_current_snapshot())

// ❌ WRONG: personal data in clear text inside an immutable event makes erasure impossible
public sealed record CustomerRegistered(Guid CustomerId, string FullName, string Email);

// ✅ CORRECT: encrypt per subject, delete the key to erase, or keep PII in a mutable table
public sealed record CustomerRegistered(Guid CustomerId, string EncryptedProfile);

// ❌ WRONG: publishing the internal domain event as the public contract couples every consumer to your schema
await bus.PublishAsync(orderPlacedDomainEvent, ct);

// ✅ CORRECT: map to a versioned integration event and write it to the outbox in the same transaction
await outbox.EnqueueAsync(new OrderPlacedIntegrationEvent(e.OrderId, e.CustomerId), ct);

// ❌ WRONG: one giant stream for all orders of a tenant causes constant concurrency conflicts and slow loads
var stream = $"tenant-{tenantId}-orders";

// ✅ CORRECT: one stream per aggregate instance
var stream = StreamNames.Order(orderId);

// ❌ WRONG: event contains DateTime.UtcNow computed inside Evolve/Apply, so replays produce different state
OrderShipped => state with { ShippedAt = DateTimeOffset.UtcNow };

// ✅ CORRECT: timestamps are decided once in Decide (via TimeProvider) and stored in the event
OrderShipped e => state with { ShippedAt = e.ShippedAt };
```

```sql
-- ❌ WRONG: inserting the next version without checking the stream version leaves gaps or lets a stale writer through
INSERT INTO events (stream_id, version, ...) VALUES ('order-1', 6, ...);

-- ✅ CORRECT: guard with the streams row and keep UNIQUE (stream_id, version) as a backstop
UPDATE streams SET version = 6 WHERE stream_id = 'order-1' AND version = 5;  -- 0 rows = conflict

-- ❌ WRONG: the application role can rewrite history
GRANT SELECT, INSERT, UPDATE, DELETE ON events TO ordering_app;

-- ✅ CORRECT: append-only by permission
GRANT SELECT, INSERT ON events TO ordering_app;
```

## Agent Gotchas

1. Generating `UPDATE`-style events (`OrderUpdated`, `StatusChanged`) instead of intention-revealing events.
2. Using `StreamState.Any` or skipping expected version "for simplicity".
3. Putting validation and exceptions in `Evolve`/`Apply`, or calling services from them.
4. Using `DateTime.UtcNow`, `Guid.NewGuid()`, or `Random` inside `Decide` or `Apply` instead of injected values stored in events.
5. Persisting assembly-qualified type names or relying on `TypeNameHandling`-style polymorphic JSON.
6. Treating the event store as a message broker and letting other services read internal streams.
7. Mutating `stream.Aggregate` after `FetchForWriting`, or mixing it with the lower-level `Append(id, version, ...)` API without enabling the right append mode.
8. Rebuilding by `UPDATE`-ing events when the schema changes, instead of upcasting on read.
9. Forgetting checkpoints, or saving them outside the read-model transaction; assuming exactly-once delivery.
10. Reading by identity `position` alone in a hand-rolled poller; ignoring commit-order gaps.
11. Snapshotting every aggregate on day one, or treating a snapshot as source of truth.
12. Returning read-model state immediately after a command and being surprised by lag (no `202`, no version token).
13. Inventing KurrentDB, Marten, or Testcontainers APIs from memory; their names and namespaces changed (EventStoreDB to KurrentDB, Marten namespaces moving to JasperFx). Verify against the pinned package version.
14. Storing PII in events and promising "we can delete it later".
15. Using `ToListAsync` on an entire `$all` or long stream for rehydration.

## Prerequisites

- .NET 10+ SDK, C# 14++
- `KurrentDB.Client` (current stable) when using KurrentDB; server version recent enough for catch-up subscriptions with `CaughtUp` and checkpoint messages
- `Marten` 8.x or later (includes `FetchForWriting`, async daemon, JasperFx event types) and PostgreSQL 14+; `Npgsql` 9+ for hand-rolled code (`xid8` and `pg_snapshot_xmin` need PostgreSQL 13+)
- `Testcontainers.PostgreSql`, `xunit` (v3 style `IAsyncLifetime` with `ValueTask` shown), Docker for tests
- A secrets store for connection strings and subject-key KEKs; never commit credentials

## Knowledge Sources

- Microsoft Learn, Event Sourcing pattern: append-only store, materialized views, snapshots, versioning ideas (tolerant readers, upcasting), idempotent consumers.
- Kurrent documentation: appending with `StreamState`, concurrency control via expected revision and `WrongExpectedVersionException`, catch-up subscriptions, resubscribe from stored position, periodic checkpoint-reached messages.
- Marten documentation: `FetchForWriting`, inline/async/live projection lifecycles, async daemon with rebuilds, event versioning, multi-tenancy, optimization and aggregate caching, quick versus rich append modes; JasperFx articles on strong consistency options.
- Oskar Dudycz (event-driven.io): events versioning options, simple schema evolution patterns, business-logic loop of read, decide, append, production concerns for event sourcing.
- Crypto-shredding and event masking discussions from event sourcing practitioners (key-per-subject approach).

Compile-checked against `KurrentDB.Client` 1.6.1 and EF Core/Npgsql 10.0.x (net10.0): `StreamState.StreamRevision(ulong)`, `Uuid.FromGuid`, `ResolvedEvent.OriginalEvent`, `OriginalEventNumber`, `FromAll.After`, `SubscribeToAll`, `StreamMessage.AllStreamCheckpointReached`, `Position.CommitPosition`/`PreparePosition`, `NpgsqlConnection`/`NpgsqlTransaction` checkpoint write. Not verified: the `OrderSummaryWriter.ApplyAsync` body (stub); Marten namespace layout (`JasperFx.Events` vs `Marten.Events`), immutable `Apply` return types, metadata and multi-tenancy option names in the version you use; the `xid8` visibility pattern is a well-known technique but should be load-tested; Testcontainers settings for KurrentDB were not confirmed.

## Related Skills

- [ddd](ddd.md) – aggregates, invariants, and boundaries that define streams
- [cqrs](cqrs.md) – command side and projections as read side
- [event-driven-architecture](event-driven-architecture.md) – domain versus integration events
- [repository](repository.md) – why event-sourced aggregates are loaded via a store, not a generic repository
- [data-entity](data-entity.md) – state-based persistence alternative
- [wolverine-outbox-messaging](wolverine-outbox-messaging.md) – transactional outbox with Marten
- [masstransit-outbox-messaging](masstransit-outbox-messaging.md) – transactional outbox with MassTransit
- [integration-testing](../../dotnet-testing/references/integration-testing.md) – Testcontainers fixtures
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) – PostgreSQL basics for read models

## References

- https://learn.microsoft.com/azure/architecture/patterns/event-sourcing
- https://docs.kurrent.io/clients/dotnet/v1.4/appending-events
- https://docs.kurrent.io/clients/dotnet/v1.4/subscriptions
- https://martendb.io/events/
- https://martendb.io/events/versioning
- https://martendb.io/events/optimizing.html
- https://martendb.io/scenarios/command_handler_workflow
- https://www.eventstore.com/blog
- https://event-driven.io/en/how_to_do_event_versioning
- https://github.com/oskardudycz/EventSourcing.NetCore
