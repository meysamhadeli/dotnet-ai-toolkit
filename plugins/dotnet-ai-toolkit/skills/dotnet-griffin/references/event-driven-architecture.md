| Field | Value |
| --- | --- |
| name | event-driven-architecture |
| description | End-to-end event-driven design on Griffin: domain events inside a service, internal commands, integration events between services through the Wolverine outbox and inbox, EventStoreDB subscriptions feeding projections, and the delivery, idempotency, and versioning rules that make the flow safe. Use when a change must reach another service or another part of the same service asynchronously. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.Core, Griffin.Wolverine, Griffin.EFCore, Griffin.EventStoreDB, Griffin.Mongo, Wolverine, MediatR |
| source | Griffin src/Core (IEvent.cs, IIntegrationEvent.cs, IInternalCommand.cs, InternalCommand.cs, IHaveIntegrationEvent.cs, IntegrationEventWrapper.cs, IEventMapper.cs), src/Wolverine (Extensions.cs, EventDispatcher.cs, DurableInternalCommand.cs, README.md), src/EventStoreDB (Subscriptions/EventStoreDBSubscriptionToAll.cs, Projections/IProjectionProcessor.cs, README.md), src/EFCore/EfTxBehavior.cs |
| verified_with | Griffin source (local checkout); Wolverine; MediatR; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Event-Driven Architecture on Griffin

## Overview

A Griffin service reacts to change through three kinds of messages. A domain event records a fact inside an aggregate. An internal command carries work that stays in the same service. An integration event carries a fact to another service. Griffin connects them: `IEventMapper` decides what each domain event becomes, `IEventDispatcher` sends the result, Wolverine stores outgoing and incoming messages in PostgreSQL (outbox and inbox), and an EventStoreDB subscription feeds projections for event-sourced streams. Delivery is at-least-once, so every consumer and projection must be idempotent. The theory is in [event-driven-architecture](../../dotnet-software-architecture/references/event-driven-architecture.md) and [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md). The per-piece details are in [domain-events-and-mapping](domain-events-and-mapping.md), [wolverine-integration-events](wolverine-integration-events.md), [eventstoredb-aggregates](eventstoredb-aggregates.md), and [mongo-read-model](mongo-read-model.md).

## Quick Reference

| Message kind | Base type | Crosses service boundary | Transport inside Griffin | Typical handler |
| --- | --- | --- | --- | --- |
| Domain event | `IDomainEvent` | No | Collected from the aggregate, then mapped | Mapper only |
| Internal command | `IInternalCommand` (base record `InternalCommand`) | No | `DurableInternalCommand` through Wolverine | `ICommandHandler<TCommand>` through MediatR |
| Integration event | `IIntegrationEvent` | Yes | Wolverine outbox to RabbitMQ, then inbox | Static Wolverine `Handle` method |
| Stream event | Event stored in an EventStoreDB stream | Optional | All-stream subscription | `IProjectionProcessor` |

| Griffin guarantee (verified in source) | Detail |
| --- | --- |
| Durable inbox | Enabled on all listeners (`UseDurableInboxOnAllListeners`). |
| Durable outbox | Enabled on all sending endpoints (`UseDurableOutboxOnAllSendingEndpoints`). |
| Durable local queues | Enabled (`UseDurableLocalQueues`). |
| EF Core transactions | Wolverine joins EF Core transactions (`UseEntityFrameworkCoreTransactions`). |
| Stale time | Inbox and outbox stale time is 5 minutes. |
| Retries | Every exception except `ValidationException` retries with cooldowns of 200, 400, and 800 ms, then Wolverine's default error handling runs. |
| Permanent failures | `ValidationException` moves straight to the error queue. |
| Test environment | External transports are stubbed when the environment is `test`. |
| Message headers | Each message carries `CorrelationId`, `UserId`, and `UserName` from the current `HttpContext`. |
| Persistence name | Resolved from the named connection, then `wolverine`, then `postgres`, then `PostgresOptions:ConnectionString`. Keepalive is appended. If neither is set, startup fails. |

## Decision Guide

| Situation | Message type |
| --- | --- |
| Reaction stays inside one aggregate's transaction | Domain event |
| Reaction stays in the service, after commit, and must survive a crash | Internal command on a durable local queue |
| Another service or module must react | Integration event through the broker |
| Consumer hits a permanent failure | Throw `ValidationException` or a domain exception to move it to the error queue |

## Structure

```
Service flow (one service)
  Aggregate (AddDomainEvent)
    -> EfTxBehavior (EF Core path) or handler (EventStoreDB path)
    -> IEventDispatcher.SendAsync
         -> IEventMapper.MapToIntegrationEvent  -> Wolverine outbox -> RabbitMQ
         -> IEventMapper.MapToInternalCommand   -> DurableInternalCommand -> MediatR handler

Consumer (another service)
  RabbitMQ -> Wolverine inbox -> static Handle method (idempotent)

Event-sourced stream (EventStoreDB)
  Repository Add/Update -> stream append
    -> all-stream subscription -> MediatR publish -> IProjectionProcessor (new DI scope) -> checkpoint
```

```mermaid
flowchart LR
    A[Aggregate raises domain event] --> B[EfTxBehavior dispatch]
    B --> C[IEventDispatcher]
    C -->|MapToIntegrationEvent| D[Wolverine outbox]
    D --> E[(RabbitMQ)]
    E --> F[Consumer inbox]
    F --> G[Idempotent Handle]
    C -->|MapToInternalCommand| H[DurableInternalCommand]
    H --> I[MediatR command handler]
    J[EventStoreDB stream] --> K[All-stream subscription]
    K --> L[IProjectionProcessor]
    L --> M[(MongoDB read model)]
```

## Templates

Illustrative template, not sample code.

Domain event raised by an inventory aggregate, with a stable message id and a timestamp set at creation:

```csharp
public sealed record ItemReservedDomainEvent(
    Guid MessageId,
    Guid ItemId,
    string Sku,
    int Quantity,
    DateTime ReservedAt) : IDomainEvent;
```

Integration event contract shared by both services. It holds only what a consumer needs, and the name is versioned:

```csharp
public sealed record ItemReservedV1(Guid MessageId, Guid ItemId, string Sku, int Quantity) : IIntegrationEvent;
```

Mapper in the producing service. It publishes the integration event and projects a local read model. Unmapped events return `null`:

```csharp
public sealed class InventoryEventMapper : IEventMapper
{
    public IIntegrationEvent? MapToIntegrationEvent(IDomainEvent @event) =>
        @event switch
        {
            ItemReservedDomainEvent e => new ItemReservedV1(e.MessageId, e.ItemId, e.Sku, e.Quantity),
            _ => null
        };

    public IInternalCommand? MapToInternalCommand(IDomainEvent @event) =>
        @event switch
        {
            ItemReservedDomainEvent e => new ProjectItemReserved(e.ItemId, e.Quantity),
            _ => null
        };
}
```

Internal command handler for the local read-model update:

```csharp
public sealed record ProjectItemReserved(Guid ItemId, int Quantity) : InternalCommand;

internal sealed class ProjectItemReservedHandler(IMongoRepository<ItemView> repository)
    : ICommandHandler<ProjectItemReserved>
{
    public async Task<Unit> Handle(ProjectItemReserved command, CancellationToken cancellationToken)
    {
        var view = await repository.FindByIdAsync(command.ItemId, cancellationToken);
        if (view is null)
        {
            await repository.AddAsync(new ItemView { Id = command.ItemId, Reserved = command.Quantity }, cancellationToken);
            return Unit.Value;
        }

        // Replace with the new total from the event, so a redelivered event does not add twice.
        await repository.UpdateAsync(view with { Reserved = command.Quantity }, cancellationToken);
        return Unit.Value;
    }
}
```

Consumer in the other service. A static Wolverine handler, idempotent by the stored message id:

```csharp
public static class ItemReservedV1Handler
{
    public static async Task Handle(
        ItemReservedV1 message,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new MarkOrderLineReserved(message.MessageId, message.ItemId, message.Quantity), cancellationToken);
    }
}
```

The command handler records the message id before it acts, so a duplicate delivery is a no-op:

```csharp
internal sealed class MarkOrderLineReservedHandler(IEventStoreDBRepository<Order> orders)
    : ICommandHandler<MarkOrderLineReserved>
{
    public async Task<Unit> Handle(MarkOrderLineReserved command, CancellationToken cancellationToken)
    {
        var order = await orders.Find(command.ItemId, cancellationToken);
        if (order is null || order.HasProcessed(command.MessageId))
        {
            return Unit.Value;
        }

        order.ConfirmLine(command.MessageId, command.ItemId, command.Quantity);
        await orders.Update(order, cancellationToken: cancellationToken);
        return Unit.Value;
    }
}
```

Wiring in each service. Both services pass their assemblies, so Wolverine discovers handlers and mappers:

```csharp
builder.AddCustomWolverine(
    builder.Environment,
    TransportType.RabbitMq,
    nameof(Inventory),
    typeof(InventoryRoot).Assembly);

builder.Services.AddScoped<IEventMapper, InventoryEventMapper>();
```

Projection from an event-sourced stream. Register the EventStoreDB services and the all-stream subscription. Each projector needs its own `SubscriptionId`. `AddEventStoreDBSubscriptionToAll` takes an optional `EventStoreDBSubscriptionToAllOptions` whose `SubscriptionId` defaults to `"default"`. The `AddEventStore` call is unverified in this reference:

```csharp
builder.Services
    .AddEventStore(builder.Configuration, typeof(OrdersRoot).Assembly)
    .AddEventStoreDBSubscriptionToAll();
```

## Delivery and Idempotency

Delivery is at-least-once. A message can arrive twice after a crash between the handler's work and the acknowledgement. The rules below keep repeated delivery harmless:

| Situation | Safe pattern |
| --- | --- |
| Insert a read-model document | Look up by aggregate id first, then insert or replace. |
| Apply a count or amount | Store the new total from the event, not a delta, or record the message id and skip repeats. |
| Consume an integration event | Record the message id in the aggregate or a processed-message table, and check it before acting. |
| Deduplicate | Use a message id set when the event is created. Never use `IEvent.EventId`, which is a new GUID on each access. |

Griffin's Wolverine policies make delivery durable. They do not remove duplicates. Whether Wolverine deduplicates inbox messages by id is unverified in this reference, so do not rely on it.

## Dispatch Timing

| Path | Dispatch point | Risk to design for |
| --- | --- | --- |
| EF Core aggregate | `EfTxBehavior` dispatches after the handler and before `SaveChangesAsync`, inside a `TransactionScope` that opens before the handler and completes only after the save | A failed save leaves dispatched messages and handler side effects in place. |
| EventStoreDB aggregate | The handler calls `IEventDispatcher` manually, and the repository clears events at append | Dispatch before `Add` or `Update` can publish a fact that the append never stored. Dispatch after a successful append, from a copy taken before the append. |
| Subscription projection | Runs after the stream append, in a new DI scope, before the checkpoint is written | A failure rethrows and the subscription resubscribes from the last checkpoint, so earlier steps run again. |

## Mixed Event Batches

`EventDispatcher` checks for `IHaveIntegrationEvent` first. When any event in the batch implements it, Griffin wraps those events in `IntegrationEventWrapper<T>` and returns, so the mapper is not called for that batch. Keep the two styles apart. Use either `IHaveIntegrationEvent` on the domain event, or the mapper, for each event type, and do not mix them in one batch.

## Edge Cases

- `AddEventStoreDBSubscriptionToAll` registers a hosted `BackgroundWorker`. It starts with the host and runs `SubscribeToAll` until cancellation.
- Without options, `SubscriptionId` is `"default"`. Two subscriptions started without options share one checkpoint id.
- The default filter is `SubscriptionFilterOptions(EventTypeFilter.ExcludeSystemEvents())`. System events are not delivered.
- A resume position is built as `FromAll.After(new Position(checkpoint.Value, checkpoint.Value))`, using the stored value for both commit and prepare.
- `IgnoreDeserializationErrors` defaults to `true`. An event that cannot be deserialized logs a warning and is skipped. Set it to `false` to throw instead.
- For each event the handler publishes to MediatR (`Publish(streamEvent)`), then runs every `IProjectionProcessor` in one scope, then stores the checkpoint at the commit position.
- `IProjectionProcessor` instances are transient and resolved from a scope created inside `ProjectionPublisher`. `IProjectionPublisher` is a singleton.
- A throw in a projection or MediatR handler skips the checkpoint, logs, and drops the subscription. The subscription resubscribes from the last stored checkpoint.
- Empty-data events and checkpoint events are skipped before deserialization.
- `ResolveLinkTos` defaults to `false`. Streams that store links need it set to `true` in the subscription options.
- `ConnectionStrings:eventstore` overrides `EventStoreOptions:ConnectionString` when present.
- `EventStoreOptions` is validated with `AddValidateOptions<EventStoreOptions>()`. The `EventStoreClient` singleton is built from the connection string on first resolution.
- `AddEventStore` with no assemblies scans `Assembly.GetEntryAssembly()`, not the calling assembly, for `IProjectionProcessor` types.
- The checkpoint repository is registered by both `AddEventStoreDB` (`UseInternalCheckpointing`, default true) and `AddEventStoreDBSubscriptionToAll` (`checkpointToEventStoreDB`, default true). The later registration wins for the same service type.
- `MediatR.Publish(streamEvent)` runs in-process handlers with no outbox. Durable publishing needs an explicit `IEventDispatcher.SendAsync` call from a handler or subscription.

## Testing

- Unit-test each mapper with one case per event type and one `null` case per unmapped event.
- Unit-test each consumer handler. Call it twice with the same message id and assert the state changes once.
- Use the TestBase fixture to publish a message and wait for the handler. `Publish<TMessage>` sends it and `WaitForPublishing<TMessage>` waits for completion. See [testbase-integration-tests](testbase-integration-tests.md).
- Run RabbitMQ, PostgreSQL, EventStoreDB, and MongoDB in containers for end-to-end tests. Assert the read model after the same event is delivered twice.
- Deliver the same integration event twice with `Fixture.Publish` and assert the read model changed once. Wolverine inbox deduplication by id is unverified, so the consumer must make the second delivery a no-op.
- Seed a read model with `Fixture.InsertMongoDbContextAsync` on a `TestReadFixture`, then assert the projection with `Fixture.ExecuteReadContextAsync`.

## Critical Rules

1. Keep three message kinds apart: domain events stay in the service, internal commands stay in the service, and integration events cross services.
2. Publish integration events only through `IEventDispatcher` or from a handler through `IMessageBus`, so the outbox stores them.
3. Map explicitly. An integration event carries the fields a consumer needs, never the aggregate or the domain event type.
4. Return `null` from every mapper method that does not apply to an event.
5. Version integration event type names, for example `ItemReservedV1`. Add a new version rather than renaming a shipped contract.
6. Make every consumer and projection idempotent. Store a message id set at creation time.
7. Throw `ValidationException` for permanent bad input, so the message moves to the error queue without retries.
8. Keep each projector on its own `SubscriptionId`.
9. Do not mix `IHaveIntegrationEvent` and mapper-based events in one dispatched batch.
10. Share integration contracts through a contracts package, not by referencing another service's project.
11. Use a stable `SubscriptionId` for each projector. The checkpoint is stored under that id.
12. Keep internal command type names stable. `DurableInternalCommand` stores `GetType().ToString()` and resolves it by that name.
13. Treat `IHaveIntegrationEvent` as a marker only. It declares no members, and publishing wraps the domain event itself in `IntegrationEventWrapper<T>`.
14. Do not read `UserId` or `UserName` headers from background work. Messages published without an `HttpContext` carry empty values.
15. Make each projection idempotent. A failed subscription resumes from its last checkpoint, so earlier events can run again.
16. Give each subscription its own `SubscriptionId`. Without options it is `"default"` for every starter.
17. Pass the assembly that holds projection processors to `AddEventStore`. With no assemblies, only the entry assembly is scanned.
18. Keep `IgnoreDeserializationErrors` at its default only when modules share one event store. Set it to `false` to catch a contract change.

## Anti-Patterns

❌ WRONG: publishing to RabbitMQ with a raw client from a handler. The message is not in the outbox, so a crash after the commit loses it.

```csharp
await channel.BasicPublishAsync(exchange, routingKey, body); // bypasses the outbox
```

✅ CORRECT: return or publish the integration event through `IEventDispatcher` or `IMessageBus`.

❌ WRONG: sharing the aggregate or domain event type across services.

```csharp
public sealed record ItemReserved(Item Item) : IIntegrationEvent; // couples services
```

✅ CORRECT: a flat contract such as `ItemReservedV1(MessageId, ItemId, Sku, Quantity)`.

❌ WRONG: a consumer that adds to a count on every delivery.

```csharp
view.Reserved += message.Quantity; // doubles on redelivery
```

✅ CORRECT: store the total from the event, or skip when the message id was already processed.

❌ WRONG: using `IEvent.EventId` as the deduplication key. Each access returns a new GUID.

✅ CORRECT: a `MessageId` property set once when the event is created.

❌ WRONG: renaming a published integration event type. Consumers on the old name stop receiving messages.

✅ CORRECT: keep the old contract, add `...V2`, and retire the old one after consumers move.

❌ WRONG: a mapper that throws for unrelated events, which fails the whole dispatch.

✅ CORRECT: `_ => null`.

❌ WRONG: assuming dispatch implies commit. The EF Core path dispatches before the save.

✅ CORRECT: design handlers to be safe before the save, or move the work to a subscription that runs after the append.

❌ WRONG: renaming an internal command while messages for it are queued. The stored type name no longer resolves.

```csharp
public sealed record ProjectReservation(Guid ItemId, int Quantity) : InternalCommand; // was ProjectItemReserved
```

✅ CORRECT: keep the old type until the queue drains, or add a new type and migrate.

❌ WRONG: consumers reading `UserId` from a header on a message published by a background worker.

```csharp
public sealed record ItemReservedV1(Guid MessageId, Guid ItemId, int Quantity) : IIntegrationEvent; // no actor
```

✅ CORRECT: add the actor as a field on the contract when a consumer needs it, and set it in the mapper.

❌ WRONG: putting the domain event on the wire through `IHaveIntegrationEvent`. Consumers receive an `IntegrationEventWrapper<T>` of the domain type.

```csharp
public sealed record ItemReservedDomainEvent(Guid MessageId, Guid ItemId) : IDomainEvent, IHaveIntegrationEvent;
```

✅ CORRECT: map to a flat `ItemReservedV1` contract with `IEventMapper`.

❌ WRONG: a new `SubscriptionId` on each deploy. The new id has no checkpoint to resume from.

```csharp
services.AddEventStoreDBSubscriptionToAll(new EventStoreDBSubscriptionToAllOptions { SubscriptionId = $"orders-{Guid.NewGuid()}" });
```

✅ CORRECT: a fixed id per projector, such as `SubscriptionId = "orders-read-model"`.

## Agent Gotchas

- The mapper is not called for a batch that contains `IHaveIntegrationEvent` events. See Mixed Event Batches.
- The Mongo repository interface is `IMongoRepository<TEntity, TId>` (Griffin.Mongo). Use it in projections and handlers.
- `IIntegrationEvent`, `IInternalCommand`, and `IDomainEvent` are different interfaces. A type that implements the wrong one is silently skipped or fails at send time. Check the base type first.
- `InternalCommand` already implements `IInternalCommand` and `ICommand`. Inherit from it. Do not add `IInternalCommand` again.
- `DurableInternalCommandHandler` resolves the command type by its stored name. Renaming an internal command while messages are in flight breaks them.
- The Griffin Wolverine README shows an `IMessageBus` in a static handler. The handler in this reference uses `IMediator` through parameter injection, which Wolverine supports for static handlers.
- The headers on each message come from `HttpContext`. A message published from a background worker has empty `UserId` and `UserName`.
- The test environment stubs external transports. A test that expects a real RabbitMQ delivery must not run under the `test` environment name.
- `DurableInternalCommandHandler` throws when the stored type name does not resolve in the current domain assembly. Load the assembly that contains the command type in every process that handles it.
- `EventDispatcher` wraps each `IHaveIntegrationEvent` event in `IntegrationEventWrapper<T>` through reflection. The wire type name includes the domain event type.
- Internal commands are sent only when the `type` argument implements `IInternalCommand`. `EfTxBehavior` passes the request type, so an ordinary `ICommand` request never sends one.
- `TestFixture.Publish<TMessage>` and `WaitForPublishing<TMessage>` accept only `IEvent` types. Publish the integration event type, not the domain event.

## Prerequisites

- RabbitMQ reachable from every service that publishes or consumes.
- PostgreSQL for Wolverine outbox and inbox storage. The connection resolves as described in Quick Reference.
- EventStoreDB or KurrentDB when a projection reads event-sourced streams.
- MongoDB when a read model is stored there.
- Shared integration event contracts in a package that every participating service references.

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin with RabbitMQ and Wolverine inbox/outbox.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin with an in-memory Wolverine broker.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin source (read locally): `src/Core/Event/IIntegrationEvent.cs`, `IHaveIntegrationEvent.cs`, `IInternalCommand.cs`, `InternalCommand.cs`; `src/Core/IEventDispatcher.cs`; `src/Wolverine/Extensions.cs`, `EventDispatcher.cs`, `DurableInternalCommand.cs`, `README.md`; `src/EventStoreDB/README.md`; `src/EFCore/EfTxBehavior.cs`.
- Wolverine documentation: https://wolverinefx.net/ (outbox, inbox, handlers).
- RabbitMQ documentation: https://www.rabbitmq.com/docs.

## Related Skills

- [domain-events-and-mapping](domain-events-and-mapping.md)
- [wolverine-integration-events](wolverine-integration-events.md)
- [eventstoredb-aggregates](eventstoredb-aggregates.md)
- [mongo-read-model](mongo-read-model.md)
- [cqrs-pipeline-behaviors](cqrs-pipeline-behaviors.md)
- [testbase-integration-tests](testbase-integration-tests.md)
- [../../dotnet-software-architecture/references/event-driven-architecture.md](../../dotnet-software-architecture/references/event-driven-architecture.md)
- [../../dotnet-software-architecture/references/wolverine-outbox-messaging.md](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md)

## Additional Links

- [Wolverine](https://wolverinefx.net/)
- [EventStoreDB developer documentation](https://developers.eventstore.com/)
