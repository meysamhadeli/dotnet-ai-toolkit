---
type: 'llm'
weight: 2
---

PASS if the aggregate derives from `AggregateEventSourcing<TId>`, raises state changes with `AddDomainEvent(...)`, applies them in the `When` override, registers with `AddEventStore(builder.Configuration, typeof(OrdersRoot).Assembly)`, persists through `IEventStoreDBRepository<T>` (Find/Add/Update/Delete), and adds a read projection implementing `IProjectionProcessor` that is fed by `AddEventStoreDBSubscriptionToAll` using the checkpoint stream. FAIL if it stores events in EF Core tables, mutates aggregate state outside `When`, or omits the projection or subscription.
