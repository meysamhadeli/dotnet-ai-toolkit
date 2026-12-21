| Field | Value |
| --- | --- |
| name | domain-events-and-mapping |
| description | Raising domain events from Griffin aggregates, the IEvent defaults and their pitfalls, mapping with IEventMapper into integration events or internal commands, and dispatch through IEventDispatcher with the dispatch timing of the EF Core and EventStoreDB paths. Use when an aggregate change must notify other slices or services. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.Core, Griffin.EFCore, Griffin.EventStoreDB, Griffin.Wolverine, MediatR |
| source | Griffin src/Core/Event (IEvent, IDomainEvent, IIntegrationEvent, IInternalCommand), src/Core/IEventDispatcher.cs, src/EFCore/AppDbContextBase.cs (GetDomainEvents), src/EFCore/EfTxBehavior.cs, src/EventStoreDB/Events/IEventHandler.cs, src/EventStoreDB/Repository/EventStoreDBRepository.cs, src/Wolverine/EventDispatcher.cs |
| verified_with | Griffin source (local checkout); Wolverine; MediatR; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Domain Events and Mapping

## Overview

An aggregate records what happened as a domain event. The event stays inside the service unless it is mapped. An `IEventMapper` decides, for each event, whether to return an integration event for other services, an internal command for this service, or `null`. `IEventDispatcher` sends the mapped results. The EF Core path and the event-sourced path dispatch at different points, and that difference changes what side effects can be undone. Read [Dispatch Timing](#dispatch-timing) before you design a handler. Stream and projection details are in [eventstoredb-aggregates](eventstoredb-aggregates.md). The broader message flow is in [event-driven-architecture](event-driven-architecture.md).

## Quick Reference

| Type | Griffin member | Role |
| --- | --- | --- |
| `IEvent` | Base interface with default members `EventId`, `OccurredOn`, `EventType` | Base marker for all events. |
| `IDomainEvent` | `interface IDomainEvent : IEvent` | Raised in the model. Not sent over the wire. |
| `IIntegrationEvent` | `interface IIntegrationEvent : IEvent` | Marker for events sent to other services. |
| `IInternalCommand` | `interface IInternalCommand : IEvent` | Marker for commands raised by events, handled in this service. |
| `Aggregate<TId>.AddDomainEvent`, `DomainEvents`, `ClearDomainEvents()` | EF Core aggregates | Collect pending events. |
| `IEventMapper` | `MapToIntegrationEvent(IDomainEvent)`, `MapToInternalCommand(IDomainEvent)` | Each returns a value or `null`. |
| `IEventDispatcher` | `SendAsync<T>(IReadOnlyList<T> events, Type? type = null, ct)` | Sends events through the dispatcher. |
| `IEventHandler<TEvent>` | In-process handler for stored events (EventStoreDB namespace) | Runs when a stored event is published. |
| `IExternalEvent` | Marker (EventStoreDB namespace) | Marks events that cross the service boundary. |

## Decision Guide

| Situation | Use |
| --- | --- |
| Aggregate state changed and the same transaction must react | `IDomainEvent` raised inside the aggregate |
| Reaction must run later or in another module | Integration event through Wolverine |
| Work must run in the same service but after the commit | `IInternalCommand` |
| Translating between domain and DTO shapes | Mapster mapping in the feature, not in the aggregate |

## Structure

```
Orders/
  OrderEventMapper.cs                          // IEventMapper for Order events
  Models/Order.cs                              // event-sourced aggregate, raises events
  Features/PlacingOrder/V1/PlaceOrder.cs       // handler that appends and dispatches
Inventory/
  Models/Item.cs                               // EF Core aggregate, raises events
  InventoryEventMapper.cs                       // IEventMapper for Inventory events
```

## Templates

Illustrative template, not sample code.

Domain event with a stable message id and a timestamp captured at creation:

```csharp
public sealed record OrderPlacedDomainEvent(Guid MessageId, Guid OrderId, Guid CustomerId, DateTime PlacedAt)
    : IDomainEvent;
```

Aggregate method that raises the event after the state change:

```csharp
public sealed class Order : Aggregate<Guid>
{
    public Guid CustomerId { get; private set; }

    public void Place(Guid customerId)
    {
        CustomerId = customerId;
        AddDomainEvent(new OrderPlacedDomainEvent(Guid.NewGuid(), Id, customerId, DateTime.UtcNow));
    }
}
```

Mapper that publishes an integration event and maps nothing else:

```csharp
public sealed record OrderPlacedV1(Guid MessageId, Guid OrderId, Guid CustomerId) : IIntegrationEvent;

public sealed class OrderEventMapper : IEventMapper
{
    public IIntegrationEvent? MapToIntegrationEvent(IDomainEvent @event) =>
        @event switch
        {
            OrderPlacedDomainEvent e => new OrderPlacedV1(e.MessageId, e.OrderId, e.CustomerId),
            _ => null
        };

    public IInternalCommand? MapToInternalCommand(IDomainEvent @event) => null;
}

builder.Services.AddScoped<IEventMapper, OrderEventMapper>();
```

Mapper that maps to an internal command for a change that stays in the service:

```csharp
public sealed record ProjectOrderPlaced(Guid OrderId, Guid CustomerId) : InternalCommand;

public sealed class OrderViewMapper : IEventMapper
{
    public IIntegrationEvent? MapToIntegrationEvent(IDomainEvent @event) => null;

    public IInternalCommand? MapToInternalCommand(IDomainEvent @event) =>
        @event switch
        {
            OrderPlacedDomainEvent e => new ProjectOrderPlaced(e.OrderId, e.CustomerId),
            _ => null
        };
}
```

Manual dispatch for an event-sourced aggregate. The handler sends the events after a successful append, because the EF Core dispatch path (`EfTxBehavior`) covers EF Core aggregates, not the event stream. Copy the events first, because `Add` and `Update` clear them:

```csharp
var pending = order.DomainEvents.ToArray();
await orders.Add(order, cancellationToken);
await dispatcher.SendAsync(pending, null, cancellationToken);
```

Batch and single dispatch. The single overload wraps the event in an array and calls the list overload (verified in `Wolverine/EventDispatcher.cs`):

```csharp
await dispatcher.SendAsync(domainEvents);                            // integration events only
await dispatcher.SendAsync(domainEvents, typeof(ProjectOrderPlaced)); // adds internal commands
await dispatcher.SendAsync(orderPlacedDomainEvent);                  // one event
```

Marked domain event. When the event implements `IHaveIntegrationEvent`, `EventDispatcher` wraps it in `IntegrationEventWrapper<T>` and publishes the wrapper, and it skips `IEventMapper` for the whole batch:

```csharp
public sealed record ItemReservedDomainEvent(Guid MessageId, Guid ItemId, int Quantity)
    : IDomainEvent, IHaveIntegrationEvent;

// Published message type:
// record IntegrationEventWrapper<TDomainEventType>(TDomainEventType DomainEvent) : IIntegrationEvent
```

Composite mapper registration. Register the concrete mappers, then one `IEventMapper` built from them:

```csharp
builder.Services.AddScoped<OrderEventMapper>();
builder.Services.AddScoped<AuditEventMapper>();

builder.Services.AddScoped<IEventMapper>(sp =>
    new CompositeEventMapper([
        sp.GetRequiredService<OrderEventMapper>(),
        sp.GetRequiredService<AuditEventMapper>(),
    ]));
```

Headers that `EventDispatcher` adds to every published integration event and internal command (verified in `Wolverine/EventDispatcher.cs`):

| Header | Source |
| --- | --- |
| `CorrelationId` | `HttpContext.GetCorrelationId()`, the Griffin.Web correlation extension |
| `UserId` | `ClaimTypes.NameIdentifier` claim |
| `UserName` | `ClaimTypes.Name` claim |

## Edge Cases

- `EventDispatcher.SendAsync` returns without doing anything for an empty list. An empty batch is not an error.
- The `type` argument is a flag. It is used only when it is non-null and assignable to `IInternalCommand`; any other type sends no internal command.
- Internal command mapping runs only when the batch is an `IReadOnlyList<IDomainEvent>`. Passing integration events with a `type` skips the mapping.
- When any event in the batch implements `IHaveIntegrationEvent`, the dispatcher publishes `IntegrationEventWrapper<T>` for each marked event and skips `IEventMapper.MapToIntegrationEvent` for every event in the batch.
- `IntegrationEventWrapper<TDomainEventType>` is itself an `IIntegrationEvent`. Consumers receive the wrapper with the domain event as a property.
- The integration-event branch and the internal-command branch are independent. A batch can publish integration events and send internal commands at once.
- `IEventDispatcher` has two overloads: a list and a single event. The single overload creates a one-element array.
- `EventDispatcher` creates a service scope for each mapping pass. `IEventMapper` is constructor-injected into `EventDispatcher`.
- `EventId` uses MassTransit `NewId.NextGuid()`, so `IEvent` carries a MassTransit reference.
- `OccurredOn` returns `DateTime.Now` (local), not UTC. Store your own UTC timestamp on the event if you need one.
- `EventType` is `GetType().AssemblyQualifiedName`, which includes the assembly version.
- `DurableInternalCommand` stores `GetType().ToString()` as `DataType`. The handler resolves that name on the current domain assemblies and throws `InvalidOperationException` when no type matches, or when the type is not an `IInternalCommand`.
- The `IEventMapper` returns `null` for events it does not map. A `CompositeEventMapper` stops at the first non-null result, so two mappers that both match one event means only the first maps it.
- `IEvent` extends MediatR `INotification`. Calling `mediator.Publish` on a domain event runs any MediatR handler for that event, and no mapping or outbox applies.

## Dispatch Timing

Griffin has two write paths, and they dispatch at different points:

| Path | Where events are collected | When they are dispatched | Who clears them |
| --- | --- | --- | --- |
| EF Core aggregate (`IAggregate`) | `AppDbContextBase.GetDomainEvents()` | `EfTxBehavior`, after the handler returns and before `SaveChangesAsync`, inside a `TransactionScope` that opens before the handler and completes after the save | `GetDomainEvents()` clears them before dispatch |
| EventStoreDB aggregate | `aggregate.DomainEvents` | The handler calls `IEventDispatcher` manually, after a successful `Add` or `Update` | The repository clears them during the append |

Consequences to design for:

1. In the EF Core path, dispatch happens before the save. If `SaveChangesAsync` fails, the database rolls back, but the handlers already ran. Their side effects are not undone.
2. The `TransactionScope` rolls back only database work. A gRPC call or a Mongo write made by a dispatched handler is not rolled back.
3. Griffin clears events before dispatch. If dispatch throws, the events are gone from the aggregate, so a retry does not resend them.
4. For event-sourced aggregates, dispatch after the append. Dispatching first publishes facts the stream never stored.

## Testing

- Unit-test each aggregate method and assert the single event it raises, with `Assert.Single(aggregate.DomainEvents)`.
- Unit-test each mapper with one case per event type, and one `null` case per unmapped event.
- Integration-test the dispatch and persistence path through the TestBase helpers. See [testbase-integration-tests](testbase-integration-tests.md).
- Test that a failed append does not publish the event, for event-sourced aggregates.

### Dispatch Tests

- Use `TestWriteBase<TEntryPoint, TWContext>` with `Fixture.SendAsync` to run the command, then `Fixture.ExecuteDbContextAsync` to assert the saved state.
- Assert the integration event with `Fixture.WaitForPublishing<TMessage>()`, which returns `true` once the outgoing message count for that type rises above its baseline, or the last tracked session sent one (verified in `TestBase.cs`). Unverified: behavior when the test environment stubs the transport.
- `Fixture.Publish<TMessage>` and `WaitForPublishing<TMessage>` accept only `IEvent` types. Use the integration event type, not the domain event.
- Unit-test each mapper without a fixture. It is a plain class that depends only on the event types.

### Aggregate event test

```csharp
var order = Order.Create(Guid.NewGuid());
order.Place(Guid.NewGuid());

var raised = Assert.Single(order.DomainEvents);
Assert.IsType<OrderPlacedDomainEvent>(raised);
```

### Mapper unit test

One case per mapped type and one for an unmapped event:

```csharp
var mapper = new OrderEventMapper();
var integration = mapper.MapToIntegrationEvent(
    new OrderPlacedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow));

Assert.IsType<OrderPlacedV1>(integration);
Assert.Null(mapper.MapToIntegrationEvent(new UnrelatedDomainEvent(Guid.NewGuid())));
Assert.Null(mapper.MapToInternalCommand(new OrderPlacedDomainEvent(Guid.NewGuid(), Guid.Empty, Guid.Empty, DateTime.UtcNow)));
```

### Batch with a marked event

When an event implements `IHaveIntegrationEvent`, assert that the published message is the wrapper type, and that a sibling mapped event in the same batch produced nothing.

```csharp
Assert.ThrowsAsync<AssertFailedException>(async () =>
    await Fixture.WaitForPublishing<OrderPlacedV1>());
```

### Internal command dispatch

Use the `type` argument and assert the effect in the service (a projected read model or a row), not the message itself. `DurableInternalCommand` is sent through the bus and handled by `DurableInternalCommandHandler`.

## Critical Rules

1. Raise domain events from the aggregate method that changes state, never from an endpoint or a handler.
2. Keep domain events inside the service. Map the ones other services need to integration events.
3. Return `null` from a mapper method that does not apply, rather than throwing.
4. Put every field a consumer needs on the event. Do not rely on a later read.
5. Set a stable message id when the event is created, for deduplication.
6. Dispatch through `IEventDispatcher`, not directly to Wolverine or MediatR.
7. Use an internal command for work that stays in this service, such as a read-model update.
8. Assume at-least-once handling. Handlers that send integration events must be idempotent.
9. Know the dispatch timing for the aggregate's persistence path before you design side effects.
10. Copy `DomainEvents` into a local array before an event-sourced `Add` or `Update`. The repository clears them during the append.
11. Pass a type that implements `IInternalCommand` as the `type` argument only when internal commands must be sent. `EventDispatcher` uses it as a flag, and `null` sends none.
12. Use `CompositeEventMapper` only when each mapper returns `null` for events it does not handle, because the first non-null result wins.
13. Keep marked and mapped events out of one dispatched batch. When any event implements `IHaveIntegrationEvent`, the integration mapper is skipped for every event in that batch.
14. Store the stable fields on the event record. `EventId`, `OccurredOn`, and `EventType` are computed on each access.
15. Unit-test aggregates and mappers without a database. Only `TestBase` fixtures need containers.
16. Register the concrete mapper types first, and then one `IEventMapper` built by `CompositeEventMapper`. Registering both interfaces in one container can produce a cycle.
17. Do not mix marked and mapped events in one batch. A single `IHaveIntegrationEvent` event turns on wrapper publishing for the batch and skips the mapper.
18. Pass domain events, not integration events, when you need internal commands. The internal mapping branch reads `IReadOnlyList<IDomainEvent>`.
19. Use `DateTime.UtcNow` on event records. `OccurredOn` is `DateTime.Now`.
20. Name integration event contracts with a version suffix, such as `OrderPlacedV1`, since the type name crosses the service boundary.
21. Keep one `IEventMapper` registration per process. Two registrations make the injected mapper depend on container order.

## Anti-Patterns

❌ WRONG: relying on `IEvent.EventId` for deduplication. It is a default interface member that returns a new GUID on each access, so comparisons never match.

```csharp
if (processed.Contains(e.EventId)) return; // never matches
```

✅ CORRECT: a `MessageId` property set once when the event is created.

❌ WRONG: relying on `IEvent.OccurredOn` as a fixed timestamp. It is computed on each access.

✅ CORRECT: store the time in the event record when it is created, as in `PlacedAt`.

❌ WRONG: publishing an integration event directly from a handler, skipping the aggregate.

```csharp
await bus.PublishAsync(new OrderPlacedV1(messageId, orderId, customerId)); // no domain event, no mapping
```

✅ CORRECT: raise a domain event on the aggregate, and map it.

❌ WRONG: assuming the EF Core dispatch runs after a successful write. `EfTxBehavior` dispatches before `SaveChangesAsync`.

✅ CORRECT: design handlers to be safe before the save, or move the side effect to a subscription that runs after the commit.

❌ WRONG: a mapper that throws for unmapped events. Every unrelated domain event then fails the pipeline.

✅ CORRECT: `_ => null`.

❌ WRONG: one mapper with type checks for every aggregate in the system.

✅ CORRECT: one mapper per aggregate or bounded context, with a `switch` over that group's events.

❌ WRONG: reading `order.DomainEvents` after `Add`. The repository has already cleared them, so the batch is empty.

```csharp
await orders.Add(order, cancellationToken);
await dispatcher.SendAsync(order.DomainEvents, null, cancellationToken); // empty
```

✅ CORRECT: copy the events before the append, as in the template.

❌ WRONG: a manual send that expects internal commands. A `null` type sends none.

```csharp
await dispatcher.SendAsync(events, null, cancellationToken); // internal commands skipped
```

✅ CORRECT: pass a type that implements `IInternalCommand`, such as `typeof(ProjectOrderPlaced)`. The argument acts as a flag.

❌ WRONG: a marked event in the same batch as a mapped event, expecting the mapper to run for the mapped one.

```csharp
public sealed record ItemReservedDomainEvent(Guid MessageId) : IDomainEvent, IHaveIntegrationEvent;
// Dispatched in the same batch as OrderPlacedDomainEvent: the mapper is skipped for both
```

✅ CORRECT: dispatch marked and mapped events in separate calls, or map every event through `IEventMapper`.

❌ WRONG: two mappers in a composite, expecting both integration events to publish.

```csharp
var mapper = new CompositeEventMapper([new OrderEventMapper(), new AuditEventMapper()]);
// AuditEventMapper is reached only when OrderEventMapper returns null
```

✅ CORRECT: one mapper returns the integration event, and the other returns `null` for that event type.

❌ WRONG: mapping an internal command from a batch of integration events.

```csharp
await dispatcher.SendAsync(integrationEvents, typeof(ProjectOrderPlaced));  // internal mapping branch is skipped
```

✅ CORRECT: pass the domain events that the mapper maps to the internal command.

❌ WRONG: expecting the published message to be the domain event type.

```csharp
// The consumer receives IntegrationEventWrapper<ItemReservedDomainEvent>, not ItemReservedDomainEvent
```

✅ CORRECT: map to an integration event record, or handle the wrapper in the consumer.

❌ WRONG: assuming `OccurredOn` is UTC.

```csharp
var age = DateTime.UtcNow - @event.OccurredOn;  // OccurredOn is local time
```

✅ CORRECT: store `DateTime.UtcNow` in a property on the record.

❌ WRONG: dispatching a domain event through `IMediator.Publish` and expecting the outbox.

```csharp
await mediator.Publish(domainEvent);  // no mapping, no outbox
```

✅ CORRECT: `await dispatcher.SendAsync(domainEvent);`.

## Agent Gotchas

- `IEvent` defaults (`EventId`, `OccurredOn`, `EventType`) are computed on each access. Never persist or compare them directly. `EventType` returns `GetType().AssemblyQualifiedName`, so a rename or assembly move changes it. Use a versioned contract name for integration events.
- The integration mapper is skipped for every event in a dispatched batch that contains an `IHaveIntegrationEvent` event. Unmarked events in that batch get no integration event. See [event-driven-architecture](event-driven-architecture.md).
- `EfTxBehavior` runs `SaveChangesAsync` and `scope.Complete()` only when the context holds domain events. A command that changes data and raises none is not saved by the behavior, and its `TransactionScope` rolls back on dispose. Unverified: whether an explicit `CommitTransactionAsync` in the handler changes this.
- `CompositeEventMapper` returns the first non-null result from the mappers it enumerates. Griffin does not register it, so the host must. The Wolverine `EventDispatcher` takes an `IEventMapper`. Check the composition root before combining mappers.
- `EventDispatcher.SendAsync` does nothing for an empty list. An empty dispatch is not an error.
- `IEvent` extends MediatR `INotification`. `IEventDispatcher` does not send domain events through MediatR, so an `INotificationHandler` runs only when code calls `Publish` directly.
- `TestBase` sets the host environment to `test`, and `SeedManager` skips `IDataSeeder` in that environment. Arrange reference data with `ITestDataSeeder`.
- `EventDispatcher` returns early for an empty list. A command that raises no event sends nothing and logs nothing.
- The `type` argument on `SendAsync` only enables the internal command branch when the type is an `IInternalCommand`. Passing a domain event type there changes nothing.
- Integration event publishes and internal command sends carry `CorrelationId`, `UserId`, and `UserName` headers from the HTTP context. Without an HTTP context the header values are empty strings.
- The internal command durable message stores the full type name without the assembly name. A type moved to another assembly with the same name still resolves, but a renamed type throws `InvalidOperationException`.
- One `IEventMapper` registration is resolved into `EventDispatcher`'s constructor. Registering two makes the choice depend on container order.
- `IHaveIntegrationEvent` has no members. It only marks the event for wrapping, and the wrapper's type is what consumers subscribe to.

## Prerequisites

- Griffin.Core referenced, with `IEventMapper` and `IEventDispatcher` registered in the service.
- `EventDispatcher` from Griffin.Wolverine resolved for `IEventDispatcher` when Wolverine is used
- A transport for integration events. See [wolverine-integration-events](wolverine-integration-events.md).
- For event-sourced aggregates, Griffin.EventStoreDB. See [eventstoredb-aggregates](eventstoredb-aggregates.md).

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin source (read locally): `src/Core/Event/IEvent.cs`, `IDomainEvent.cs`, `IIntegrationEvent.cs`, `IInternalCommand.cs`; `src/Core/IEventDispatcher.cs`; `src/EFCore/AppDbContextBase.cs`; `src/EFCore/EfTxBehavior.cs`; `src/EventStoreDB/Events/IEventHandler.cs`; `src/EventStoreDB/Repository/EventStoreDBRepository.cs`; `src/Wolverine/EventDispatcher.cs`.
- MediatR notifications: https://github.com/jbogard/MediatR/wiki

## Related Skills

- [ddd-aggregates-and-value-objects](ddd-aggregates-and-value-objects.md)
- [eventstoredb-aggregates](eventstoredb-aggregates.md)
- [wolverine-integration-events](wolverine-integration-events.md)
- [mongo-read-model](mongo-read-model.md)
- [event-driven-architecture](event-driven-architecture.md)
- [../../dotnet-software-architecture/references/event-driven-architecture.md](../../dotnet-software-architecture/references/event-driven-architecture.md)

## Additional Links

- [Domain events in DDD](https://learn.microsoft.com/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/domain-events-design-implementation)
