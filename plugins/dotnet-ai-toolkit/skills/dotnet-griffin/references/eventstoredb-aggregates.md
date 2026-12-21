| Field | Value |
| --- | --- |
| name | eventstoredb-aggregates |
| description | Event-sourced aggregates on Griffin.EventStoreDB: AddEventStore, AggregateEventSourcing with AddDomainEvent and When, the IEventStoreDBRepository Find, Add, Update, and Delete methods, optimistic concurrency by stream revision, IProjectionProcessor projections, and the all-stream subscription with its checkpoint. Use when an aggregate is stored as an event stream. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.EventStoreDB, Griffin.Core, Griffin.Web |
| source | Griffin src/EventStoreDB/README.md, Extensions.cs, Config.cs, Events/AggregateEventSourcing.cs, Events/AggregateStreamExtensions.cs, Events/StreamNameMapper.cs, Repository/EventStoreDBRepository.cs, Repository/RepositoryExtensions.cs, Projections/ProjectionPublisher.cs, Serialization/EventStoreDBSerializer.cs, Subscriptions/EventStoreDBSubscriptionToAll.cs, Subscriptions/EventStoreDBSubscriptionCheckpointRepository.cs, Web/ConfigurationExtensions.cs |
| verified_with | Griffin source (local checkout); .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# EventStoreDB Aggregates

## Overview

An event-sourced aggregate stores its history as a stream of events. Its state is rebuilt by applying those events, so the stream is the record of what happened. Griffin.EventStoreDB provides the registration, the `AggregateEventSourcing<TId>` base class, a repository, projections, and an all-stream subscription that feeds events to projections. Use this model when history is part of the requirement. For tables, see [ef-core-write-model](ef-core-write-model.md). Aggregate design is in [ddd-aggregates-and-value-objects](ddd-aggregates-and-value-objects.md). The message flow is in [event-driven-architecture](event-driven-architecture.md).

## Quick Reference

| Item | Use |
| --- | --- |
| Registration | `builder.Services.AddEventStore(builder.Configuration, typeof(OrdersRoot).Assembly)` |
| Configuration | `EventStoreOptions:ConnectionString`, for example `esdb://localhost:2113?tls=false`. Aspire connection name `eventstore` overrides it. |
| Aggregate base | `AggregateEventSourcing<TId>` with `AddDomainEvent(...)`, and an override of `When(object)` that applies state |
| Repository | `IEventStoreDBRepository<T>`: `Find(Guid id, ct)`, `Add`, `Update(T, long? expectedRevision = null, ct)`, `Delete` (same signature as `Update`) |
| Concurrency | `Update` sends `aggregate.Version` as expected revision unless you pass one. `Find` never sets `Version`. |
| Projection | `IProjectionProcessor` with `ProcessEventAsync<T>(StreamEvent<T>, ct)` |
| Subscription | `AddEventStoreDBSubscriptionToAll` runs a background worker over `$all` |
| Checkpoint | Stored in the stream `checkpoint_{SubscriptionId}` in EventStoreDB. `AddEventStore` always registers that repository. To replace it, register your own `ISubscriptionCheckpointRepository` after `AddEventStore`. |

## Decision Guide

| Situation | Store with |
| --- | --- |
| History of state changes is a business requirement | EventStoreDB stream per aggregate |
| Only the current state matters | EF Core write model |
| Read side needs a different shape | Projection into Mongo, not a second write model |
| Side effect must happen before a write | Not inside the aggregate. Call it in the handler, and state the ordering risk. |
| Long stream read on every load | Griffin reads from the start on `Find`. `AggregateStream` accepts `fromVersion`, but the repository never passes it (source-derived). Keep streams short, or measure first. |

## Structure

```
Orders/Orders/Models/Order.cs                          // AggregateEventSourcing<Guid>
Orders/Orders/Events/OrderPlaced.cs                    // event records applied by When
Orders/Orders/Projections/OrderSummaryProjection.cs    // IProjectionProcessor
Orders/Orders/Features/PlacingOrder/V1/PlaceOrder.cs   // handler that appends
```

## Templates

Illustrative template, not sample code.

Event-sourced aggregate. Changes are recorded with `AddDomainEvent`, and `When` applies them to state:

```csharp
using Griffin.Core.Event;
using Griffin.Core.Exception;
using Griffin.EventStoreDB.Events;

public sealed record OrderPlaced(Guid OrderId) : IDomainEvent;
public sealed record OrderCancelled(Guid OrderId) : IDomainEvent;

public sealed record Order : AggregateEventSourcing<Guid>
{
    public string Status { get; private set; } = "Pending";
    public long AppliedEvents { get; private set; }

    public static Order Place(Guid id)
    {
        var order = new Order { Id = id };
        var @event = new OrderPlaced(id);
        order.AddDomainEvent(@event);
        order.When(@event);
        return order;
    }

    public void Cancel()
    {
        if (Status == "Cancelled")
        {
            throw new DomainException("Order is already cancelled.");
        }

        var @event = new OrderCancelled(Id);
        AddDomainEvent(@event);
        When(@event);
    }

    public override void When(object @event)
    {
        AppliedEvents++; // counts every stored event, including null for unknown types
        switch (@event)
        {
            case OrderPlaced:
                Status = "Placed";
                break;
            case OrderCancelled:
                Status = "Cancelled";
                break;
        }
    }
}
```

Registration:

```csharp
builder.Services.AddEventStore(builder.Configuration, typeof(OrdersRoot).Assembly);
```

Handler that appends a new stream. `Add` expects that no stream exists:

```csharp
public sealed class PlaceOrderHandler(IEventStoreDBRepository<Order> orders)
{
    public async Task Handle(Guid orderId, CancellationToken cancellationToken)
    {
        var order = Order.Place(orderId);
        await orders.Add(order, cancellationToken);
    }
}
```

Handler that updates an existing stream. `Find` does not set `Version`, so pass the revision computed from the events read, before the command runs:

```csharp
public sealed class CancelOrderHandler(IEventStoreDBRepository<Order> orders)
{
    public async Task Handle(Guid orderId, CancellationToken cancellationToken)
    {
        var order = await orders.Get(orderId, cancellationToken);
        var expectedRevision = order.AppliedEvents - 1;

        order.Cancel();
        await orders.Update(order, expectedRevision, cancellationToken);
    }
}
```

Projection. It keys the read model by the aggregate id from the event data:

```csharp
public sealed class OrderSummaryProjection(IMongoRepository<OrderSummaryView, Guid> views) : IProjectionProcessor
{
    public async Task ProcessEventAsync<T>(StreamEvent<T> streamEvent, CancellationToken cancellationToken = default)
        where T : INotification
    {
        if (streamEvent.Data is OrderPlaced placed)
        {
            var existing = await views.FindByIdAsync(placed.OrderId, cancellationToken);
            if (existing is null)
            {
                await views.AddAsync(new OrderSummaryView { Id = placed.OrderId, Status = "Placed" }, cancellationToken);
            }
        }
    }
}
```

`IMongoRepository<TEntity, in TId>` with `FindByIdAsync` and `AddAsync` is verified in Griffin.Mongo. The view type is illustrative.

## Edge Cases

- The repository interface is constrained to `where T : class, IAggregateEventSourcing<Guid>`. An aggregate with a `long` or `string` id cannot use it, even though `AggregateEventSourcing<TId>` is generic.
- `Find` calls `AggregateStream<T>` with no `fromVersion`, so it always reads from `StreamPosition.Start`.
- `AggregateStream` builds the aggregate with `Activator.CreateInstance(typeof(T), true)`. A private parameterless constructor works; a constructor that requires arguments does not.
- `AggregateStream` returns `null` when the stream is not found. It does not throw.
- `AggregateStream` calls `aggregate.When(eventData!)` for every event without a null check. An event type that `EventTypeMapper.ToType` cannot resolve deserializes to `null` and reaches `When(null)`.
- `Add` appends with `StreamState.NoStream`. A second `Add` on the same id throws `WrongExpectedVersionException`.
- `Update` casts the expected revision to `ulong`. A negative value such as `-1` converts to a very large number instead of meaning "any revision".
- `Add`, `Update`, and `Delete` return `NextExpectedStreamRevision`, the revision of the last appended event, not an aggregate version.
- The events are cleared while the append arguments are built. A failed append therefore loses the pending events of that instance too.
- Serialization uses Newtonsoft.Json with default settings. Deserialization uses `WithNonDefaultConstructorContractResolver`. Both sides must share a constructor shape that the deserialization resolver can fill.
- Event metadata is written as an empty object `new { }`. Data is UTF-8 JSON.
- Event type names are the type `FullName` with `.` replaced by `_`. `ToType` reverses this and searches the loaded assemblies for a first match.
- `StreamNameMapper.ToStreamId` builds `{type.Name}-{aggregateId}` or `{tenantId}_{type.Name}-{aggregateId}`. Its `AddCustomMap` only fills an internal dictionary that `ToStreamId` never reads, so a custom stream map has no effect.
- The checkpoint stream is `checkpoint_{SubscriptionId}` and keeps a single event through `$maxCount = 1`. `Load` reads the last event backwards from the end and returns its stored position.
- The first `Store` on a missing checkpoint stream appends with `StreamState.StreamExists`, catches `WrongExpectedVersionException`, sets `$maxCount = 1`, then appends again.
- The `EventStoreDBSubscriptionCheckpointRepository` is transient. Each `Load` and `Store` opens its own read or append.

## Testing

- Unit-test `Place`, `Cancel`, and `When` without a container. Assert the events in `DomainEvents` and the resulting `Status`.
- Replay `OrderPlaced`, `OrderCancelled`, and `null` through `When`. Assert `AppliedEvents` is `3` and that the `null` does not change `Status`.
- Assert that `ClearDomainEvents` returns the pending events once, then an empty array.

### Concrete approach

- Derive from `TestFixture<TEntryPoint>` in [testbase-integration-tests](testbase-integration-tests.md). It starts an EventStoreDB container and sets `EventStoreOptions:ConnectionString`. Resolve `IEventStoreDBRepository<Order>` from `fixture.ServiceProvider.CreateScope()`.
- Round trip: `Add` an order, `Find` it by id, and assert the `Status` set by `When`. Assert that `Find` returns `null` for an unknown id.
- Concurrency: `Find` the same order twice. Compute `AppliedEvents - 1` on each instance, call `Cancel` and `Update` on the first with that value, then `Update` the second with the same value. Assert the second call throws `WrongExpectedVersionException` (EventStore.Client). Griffin does not wrap it (source-derived).
- Delete: call `Delete` on a loaded aggregate, then `Find` it again. Assert it is still returned and its history is intact, since `Delete` only appends.
- Failed append: after the `WrongExpectedVersionException`, assert that the instance's `DomainEvents` is empty. This confirms the events were cleared before the append.
- Missing checkpoint: `Load` for an unused subscription id returns `null`, so a new subscription starts from `FromAll.Start`.
- Projection: call each `IProjectionProcessor.ProcessEventAsync` twice with `new StreamEvent<OrderPlaced>(new OrderPlaced(id), new EventMetadata(0, 0))`. Assert one read-model document. Resolve processors with `GetServices<IProjectionProcessor>()`.
- Checkpoint: `Store` a position with `EventStoreDBSubscriptionCheckpointRepository`, then `Load` it and assert the same value.

## Critical Rules

1. Derive event-sourced aggregates from `AggregateEventSourcing<TId>`. Record changes with `AddDomainEvent` and apply them in `When`.
2. Put state changes only in `When`. Never assign state in a command method without an event.
3. Use `Add` for a new stream and `Update` for an existing one. Pass `expectedRevision` explicitly, because `Find` does not set `Version`.
4. Model deletion as a domain event. `Delete` appends and does not remove the stream, so history stays.
5. Make every projection idempotent. Key the read model by the aggregate id from `placed.OrderId`, and treat a repeated event as a no-op.
6. Keep event types stable. Add a new event type or version rather than changing the meaning of a stored one.
7. Keep projections free of business rules. They copy data from events.
8. Keep projections fast. They run inside the subscription worker, so a slow projection delays the subscription.
9. Set a unique `SubscriptionId` per service in `EventStoreDBSubscriptionToAllOptions`. The default is `"default"`, and the checkpoint stream is `checkpoint_{SubscriptionId}`.
10. Call `AddEventStoreDBSubscriptionToAll` to run the worker. `AddEventStore` only registers repositories and projection processors.
11. Register a renamed event with `EventTypeMapper.AddCustomMap<T>(name)` before the first append or read, since the stored type name comes from `ToName`.
12. Keep one class name per aggregate across namespaces. Stream names are `{ClassName}-{id}`, so two classes with the same name share a stream prefix.
13. Let projection exceptions propagate. A swallowed error stores the checkpoint past the event.
14. Make mediator handlers idempotent too. `Publish` runs before the projections, so a redelivered event reaches them again.
15. Read the revision before a command changes the aggregate. `When` runs during the command, so a value read afterward is already advanced.
16. Count every event that `When` receives, including `null` for unknown types, so the count equals the stream length.
17. Set `Id` on every new aggregate before `Add`. The stream name is built from `Id`.
18. Discard an aggregate instance after a failed append. Reload it with `Get` and run the command again.
19. Pass the assembly that holds the projections to `AddEventStore`. Scanning covers only the assemblies you pass.
20. Call `AddEventStoreDBSubscriptionToAll` before registering a custom `ISubscriptionCheckpointRepository`, or pass `checkpointToEventStoreDB: false`. A later call re-registers the EventStoreDB repository and replaces yours.
21. Use a `Guid` aggregate id for event-sourced aggregates. `IEventStoreDBRepository<T>` accepts no other id type.
22. Keep a private parameterless constructor available on the aggregate. `AggregateStream` instance creation requires it.
23. Expect `Find` to read the full stream. Do not add a `fromVersion` overload to the repository without measuring long streams first.

## Anti-Patterns

❌ WRONG: a command method that changes state without an event.

```csharp
public void Cancel() => Status = "Cancelled";  // not stored, not replayed
```

✅ CORRECT: `AddDomainEvent` and `When`, as in the template.

❌ WRONG: a projection that looks up the document by the event's own id.

```csharp
var view = await views.FindByIdAsync(@event.EventId, ct); // not the aggregate id
```

✅ CORRECT: key by the aggregate id in the event data, such as `placed.OrderId`.

❌ WRONG: a remote call before the append that cannot be undone.

```csharp
await inventoryClient.ReserveAsync(orderId, ct);  // side effect before the append
await orders.Add(order, ct);                 // may fail after the call succeeded
```

✅ CORRECT: append first, then send the remote request from a subscriber or an outbox message that can be retried.

❌ WRONG: a projection that increments a counter on every delivery.

✅ CORRECT: set the field from the event, or skip when the document already reflects it.

❌ WRONG: using `Delete` to remove history.

✅ CORRECT: raise a deletion event, and keep the stream as the audit record.

❌ WRONG: expecting `StreamNameMapper.AddCustomMap` to rename streams.

```csharp
StreamNameMapper.AddCustomMap<Order>("orders");  // ToStreamId never reads this map
```

✅ CORRECT: stream names are `{ClassName}-{id}`. Rename the class deliberately, since the stream name follows it.

❌ WRONG: an event record that does not implement `IDomainEvent`.

```csharp
public sealed record OrderPlaced(Guid OrderId);  // AddDomainEvent will not compile
```

✅ CORRECT: `public sealed record OrderPlaced(Guid OrderId) : IDomainEvent;`

❌ WRONG: a projection that catches and ignores its own error.

```csharp
try { await views.AddAsync(view, ct); } catch { }  // checkpoint advances past the event
```

✅ CORRECT: let the exception propagate, so the subscription stops and redelivers the event.

❌ WRONG: a `When` that throws on unknown events.

```csharp
default: throw new InvalidOperationException("Unexpected event");  // unknown types arrive as null
```

✅ CORRECT: `default: break;`, and ignore events that the aggregate does not apply.

❌ WRONG: `Update` after `Find` with no revision.

```csharp
var order = await orders.Get(id, ct);
order.Cancel();
await orders.Update(order, cancellationToken: ct);  // sends Version, which Find leaves at 0
```

✅ CORRECT: read the revision before the change, then pass it: `var expectedRevision = order.AppliedEvents - 1;` and `Update(order, expectedRevision, ct)`.

❌ WRONG: a new aggregate without an `Id`.

```csharp
var order = new Order();  // Id is default(Guid), so the stream name is wrong
```

✅ CORRECT: `var order = new Order { Id = id };`

❌ WRONG: retrying `Update` on the same instance after a failed append.

```csharp
try { await orders.Update(order, expected, ct); }
catch (WrongExpectedVersionException) { await orders.Update(order, expected, ct); }  // events already cleared
```

✅ CORRECT: reload with `Get`, run the command on the fresh instance, then call `Update`.

❌ WRONG: a projection in an assembly that is not passed to `AddEventStore`.

```csharp
builder.Services.AddEventStore(builder.Configuration);  // scans the entry assembly only
```

✅ CORRECT: `builder.Services.AddEventStore(builder.Configuration, typeof(OrderSummaryProjection).Assembly);`

❌ WRONG: expecting `checkpointToEventStoreDB: false` to remove the built-in checkpoint.

```csharp
builder.Services.AddEventStore(builder.Configuration, typeof(Order).Assembly);
builder.Services.AddEventStoreDBSubscriptionToAll(checkpointToEventStoreDB: false);  // AddEventStore already registered the EventStoreDB repository
```

✅ CORRECT: register your own repository after `AddEventStore` and after `AddEventStoreDBSubscriptionToAll`, so it is the last registration.

❌ WRONG: an in-memory checkpoint in production.

```csharp
builder.Services.AddSingleton<ISubscriptionCheckpointRepository, InMemorySubscriptionCheckpointRepository>();  // position lost on restart
```

✅ CORRECT: keep the EventStoreDB checkpoint or use a durable store. Without a checkpoint, the subscription starts from `FromAll.Start` and replays the whole `$all` stream.

## Agent Gotchas

- `Find` (through `AggregateStream<T>`) replays `When` and never sets `Version`. `Update` without `expectedRevision` sends `Version`, which stays `0` for a loaded aggregate. For a stream with more than one event, that is an expected-revision mismatch (EventStoreDB semantics; runtime unverified).
- `Delete` appends like `Update` and does not delete the stream. Do not describe it as a hard delete.
- For each event, MediatR `Publish` runs first, then each projection, then the checkpoint is stored. A throwing projection blocks the checkpoint, so the failed event is redelivered after resubscribe (runtime unverified).
- The subscription checkpoint is stored in EventStoreDB by default. A crash between projection work and the checkpoint write causes redelivery, which is why projections must be idempotent.
- The subscription does not replace projection idempotency. Design for at-least-once delivery.
- `StreamNameMapper.AddCustomMap` stores a name that `ToStreamId` never reads. Stream names are always `{ClassName}-{id}`. `EventTypeMapper.AddCustomMap` does rename the stored event type.
- `Update` and `Delete` both take `(T aggregate, long? expectedRevision = null, CancellationToken)`. `Delete` calls `Update`, so it appends only.
- `AddEventStoreDBSubscriptionToAll(EventStoreDBSubscriptionToAllOptions? subscriptionOptions = null, bool checkpointToEventStoreDB = true)` in `Config.cs` registers the hosted worker. `AddEventStore` alone does not start it.
- `Find` returns `null` when the stream does not exist. `AggregateStream` creates the instance with `Activator.CreateInstance(typeof(T), true)`, so a non-public parameterless constructor works.
- `Find` reads the whole stream from the start, with no snapshot. Long streams load slowly.
- `RepositoryExtensions.Get` throws `AggregateNotFoundException` instead of returning `null`.
- Two services that keep the default `SubscriptionId` (`"default"`) share one checkpoint stream.
- Events that fail to deserialize are skipped with a warning (`IgnoreDeserializationErrors` defaults to `true`), and no checkpoint is written for them.
- `AggregateStream` calls `When(null)` for an event whose type cannot be resolved, because `EventTypeMapper.ToType` returns `null`. Handle `null` in `When` (source-derived).
- `AggregateStream` does not catch deserialization errors, so `Find` throws on a corrupt payload. `IgnoreDeserializationErrors` applies only to the subscription (source-derived).
- The base `When` is a no-op. A missing override ignores every event without an error.
- `AddEventStore` validates `EventStoreOptions` with `ValidateDataAnnotations`, but the class has no attributes, so an empty `ConnectionString` passes that validation (source-derived; runtime unverified).
- `ProjectionPublisher` opens a new DI scope for each event and resolves all processors inside it, so scoped dependencies are fresh per event (source-derived).
- On a dropped subscription, `Resubscribe` calls `SubscribeToAll` again. That loads the latest stored checkpoint, so delivery resumes after the last stored position (source-derived).
- The default filter is `EventTypeFilter.ExcludeSystemEvents()`, so `$`-prefixed system events are not delivered (source-derived).
- Subscription skips events with empty data and `CheckpointStored` events without projecting them (source-derived).
- `Add` and `Update` return `NextExpectedStreamRevision`, the stream revision of the last appended event (EventStoreDB semantics; runtime unverified).

## Prerequisites

- EventStoreDB or KurrentDB reachable through the configured connection
- Griffin.EventStoreDB referenced
- Event records shared by the writer and the projection, in the same service or in a contracts package
- A unique `SubscriptionId` for each consuming service, since the default `"default"` shares one checkpoint stream

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin with EventStoreDB for the booking write side.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/EventStoreDB/README.md` (registration, aggregate base, repository, projections, subscription)
- Griffin `src/EventStoreDB/Extensions.cs` (registration)
- Griffin `src/EventStoreDB/Config.cs` (subscription and checkpoint options)
- Griffin `src/EventStoreDB/Events/AggregateEventSourcing.cs` (base class)
- Griffin `src/EventStoreDB/Repository/EventStoreDBRepository.cs` (repository)
- Griffin `src/EventStoreDB/Repository/RepositoryExtensions.cs` (`Get` throws `AggregateNotFoundException`)
- Griffin `src/EventStoreDB/Events/AggregateStreamExtensions.cs` (replay, `null` for unknown streams)
- Griffin `src/EventStoreDB/Subscriptions/EventStoreDBSubscriptionToAll.cs` (handler order, drop and resubscribe)
- Griffin `src/EventStoreDB/Subscriptions/EventStoreDBSubscriptionCheckpointRepository.cs` (`checkpoint_{SubscriptionId}` stream)
- Griffin `src/EventStoreDB/Projections/ProjectionPublisher.cs` (per-event scope)
- Griffin `src/Web/ConfigurationExtensions.cs` (options binding and validation)
- EventStoreDB developer documentation: https://developers.eventstore.com/

## Related Skills

- [ddd-aggregates-and-value-objects](ddd-aggregates-and-value-objects.md)
- [domain-events-and-mapping](domain-events-and-mapping.md)
- [mongo-read-model](mongo-read-model.md)
- [event-driven-architecture](event-driven-architecture.md)
- [../../dotnet-software-architecture/references/eventstore.md](../../dotnet-software-architecture/references/eventstore.md)

## Additional Links

- [EventStoreDB documentation](https://developers.eventstore.com/)
