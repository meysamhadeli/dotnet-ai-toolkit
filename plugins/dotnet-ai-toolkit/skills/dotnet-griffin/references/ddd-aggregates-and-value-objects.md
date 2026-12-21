| Field | Value |
| --- | --- |
| name | ddd-aggregates-and-value-objects |
| description | Aggregates, entities, value objects, factory invariants, and domain exceptions on Griffin.Core (Entity, Aggregate, IVersion, DomainException), including the state-based versus event-sourced choice. Use when modeling a bounded context with Griffin. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.Core, Griffin.EFCore, Griffin.EventStoreDB |
| source | Griffin src/Core (Entity, Aggregate, IVersion, DomainException, CustomException) and src/Core/README.md; src/EFCore/AppDbContextBase.cs; src/EventStoreDB/README.md |
| verified_with | Griffin source (local checkout); .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# DDD Aggregates and Value Objects

## Overview

Griffin.Core provides the base types for DDD: `Entity<T>` for identity, `Aggregate<TId>` for an aggregate root that collects domain events, and `IVersion` for optimistic concurrency. An aggregate protects its invariants in its own methods and in a factory, and it never accepts a state change from outside. Value objects carry a rule in their type and are compared by value. Griffin does not force one persistence model. An aggregate is either state-based (persisted with EF Core) or event-sourced (persisted as a stream in EventStoreDB). Choose the model per aggregate, and document the choice. Theory is in [ddd](../../dotnet-software-architecture/references/ddd.md).

## Quick Reference

| Type | Role | Griffin base or contract |
| --- | --- | --- |
| Value object | Immutable, equal by value, validated on creation | Plain `record` or `readonly record struct` with a private constructor |
| Entity | Has identity, mutable inside the aggregate | `Entity<T>` |
| Aggregate root | Entry point for changes, raises domain events | `Aggregate<TId>` (state-based, abstract record). Event-sourced: `AggregateEventSourcing<TId>` in `Griffin.EventStoreDB.Events` |
| Concurrency | Optimistic version check | `IVersion` |
| Business rule failure | Throws. ProblemDetails has no `DomainException` case and returns 500 | `DomainException`. Use `BadRequestException` when the client must get 400. |
| Missing aggregate | Lookup miss | `NotFoundException` in handlers; `AggregateNotFoundException` derives from `System.Exception` (map it yourself) |
| Version increment | Adds 1 on update and on soft delete, not on insert | `AppDbContextBase.SaveChangesAsync` |
| Concurrency enforcement | Griffin does not configure `Version` as a concurrency token | Consumer DbContext must configure it |
| Soft delete | `Remove` becomes an update that sets `IsDeleted = true` | Row stays in the table |
| Audit fields | `CreatedAt`, `LastModified` use `DateTime.Now`. `CreatedBy`, `LastModifiedBy` use `ICurrentUserProvider`, default `0` | Local time |

| Choice | State-based (`Aggregate<TId>`) | Event-sourced (EventStoreDB aggregate base) |
| --- | --- | --- |
| Storage | EF Core tables | EventStoreDB stream |
| Read side | Same tables, or a Mongo projection | Subscription projections |
| History | Current state only | Every change as an event |
| Fit | Reference data, simple lifecycles | Audit-critical or history-driven flows |

## Decision Guide

| Situation | Model as |
| --- | --- |
| Has identity that persists across changes | Aggregate root or entity |
| Defined only by its values, such as money or a location | Value object |
| Invariant spans two aggregates | Keep the other aggregate's id, and coordinate through an event |
| Creation has rules | Static factory method, such as `Of` |
| Change must keep an invariant | Method on the aggregate, not a setter |
| Two aggregates must change together | Do not share a transaction. Raise a domain event and let the other aggregate react. |
| Concurrent writers update one row | Configure `Version` as a concurrency token in the consumer DbContext |
| Value must be unique across rows | Enforce with a unique index. An in-memory check races with other writers. |
| Audit history is required | Choose event sourcing for that aggregate |

## Structure

```
Orders/Orders/
├── Models/Order.cs                  // event-sourced aggregate
├── Models/Item.cs                   // state-based aggregate (Inventory side)
├── ValueObjects/Sku.cs
├── ValueObjects/Quantity.cs
└── Exceptions/                      // domain exceptions for this aggregate group
```

## Templates

Illustrative template, not sample code.

Value objects. The private constructor forces every value through the factory:

```csharp
public sealed record Sku
{
    private Sku(string value) => Value = value;

    public string Value { get; }

    public static Sku Create(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainException("SKU must not be empty.");
        }

        return new Sku(value.Trim().ToUpperInvariant());
    }
}

public readonly record struct Quantity
{
    private Quantity(int value) => Value = value;

    public int Value { get; }

    public static Quantity Create(int value) =>
        value < 0 ? throw new DomainException("Quantity must not be negative.") : new Quantity(value);

    public Quantity Add(Quantity other) => new(Value + other.Value);
}
```

State-based aggregate. The factory enforces the invariant, and a method raises a domain event:

```csharp
public sealed record Item : Aggregate<Guid>
{
    private Item() { }                       // EF Core materialization

    public Sku Sku { get; private set; } = null!;
    public Quantity OnHand { get; private set; }

    public static Item Create(Guid id, Sku sku, Quantity onHand)
    {
        var item = new Item { Id = id, Sku = sku, OnHand = onHand };
        return item;
    }

    public void Reserve(Quantity amount)
    {
        if (amount.Value > OnHand.Value)
        {
            throw new DomainException($"Only {OnHand.Value} units of {Sku.Value} are available.");
        }

        OnHand = Quantity.Create(OnHand.Value - amount.Value);
        AddDomainEvent(new ItemReservedDomainEvent(Guid.NewGuid(), Id, Sku.Value, amount.Value, DateTime.UtcNow));
    }
}
```

Event-sourced aggregate. State changes only through events: record them with `AddDomainEvent` and apply them in `When`. See [eventstoredb-aggregates](eventstoredb-aggregates.md) for the full model:

```csharp
public sealed record Order : AggregateEventSourcing<Guid>
{
    public Guid CustomerId { get; private set; }
    public OrderStatus Status { get; private set; }

    public static Order Place(Guid id, Guid customerId)
    {
        if (customerId == Guid.Empty)
        {
            throw new DomainException("Customer id must not be empty.");
        }

        var order = new Order();
        var placed = new OrderPlacedDomainEvent(Guid.NewGuid(), id, customerId, DateTime.UtcNow);
        order.AddDomainEvent(placed);
        order.When(placed);
        return order;
    }

    public void Cancel()
    {
        if (Status == OrderStatus.Cancelled)
        {
            throw new DomainException("Order is already cancelled.");
        }

        var cancelled = new OrderCancelledDomainEvent(Guid.NewGuid(), Id, DateTime.UtcNow);
        AddDomainEvent(cancelled);
        When(cancelled);
    }

    public override void When(object @event)
    {
        switch (@event)
        {
            case OrderPlacedDomainEvent placed:
                CustomerId = placed.CustomerId;
                Status = OrderStatus.Placed;
                break;
            case OrderCancelledDomainEvent:
                Status = OrderStatus.Cancelled;
                break;
        }
    }
}
```

Correct exception construction. The message must describe the failing argument:

```csharp
public static Shipment Of(Location origin, Location destination)
{
    if (origin.Id == destination.Id)
    {
        throw new DomainException($"Destination {destination.Id} must differ from origin {origin.Id}.");
    }

    return new Shipment(origin, destination);
}
```

EF Core mapping for value objects. This is illustrative EF Core API, not checked in Griffin source:

```csharp
modelBuilder.Entity<Item>(builder =>
{
    builder.Property(x => x.Sku)
        .HasConversion(sku => sku.Value, value => Sku.Create(value))
        .HasMaxLength(64);

    builder.Property(x => x.OnHand)
        .HasConversion(quantity => quantity.Value, value => Quantity.Create(value));

    builder.Property(x => x.Version).IsConcurrencyToken();
});
```

The conversion calls `Create`, so a stored value is validated again on read. The `IsConcurrencyToken` call is the step Griffin does not perform.

## Testing

- Test each factory with a valid and an invalid case. Assert the exception type and the message.
- Test each method that raises a domain event with `Assert.Single(aggregate.DomainEvents)`, and check the event fields.
- Test value objects for equality by value and for every rejected input.
- Test invariant violations on the public method, never through a setter.

### Test approach

- Domain-only tests (factories, methods, value objects) need no host or fixture. Use xUnit with `Assert.Throws<DomainException>` and check the message.
- Derive state-based persistence tests from `TestWriteBase<TEntryPoint, TWContext>` (Griffin TestBase). Save with `Fixture.ExecuteDbContextAsync`, reload in a new scope, and assert the stored values.
- Version: the base `SaveChanges` path increments `Version` on update, not on insert (verified in `AppDbContextBase`). Assert it is unchanged after insert and +1 after the first update.
- Event-sourced aggregates need the EventStoreDB container from `TestContainers`. See [eventstoredb-aggregates](eventstoredb-aggregates.md).
- Assert that a rejected call leaves state and `DomainEvents` unchanged. Check `Assert.Empty(item.DomainEvents)` after the throw.
- Through `TestWriteBase`: assert `Version` is 0 after insert and 1 after the first update. Assert the soft delete keeps the row, with `IsDeleted` true.
- Assert the `StatusCode` of a `DomainException` is `BadRequest` by default, because `CustomException` exposes it as a property (verified).

Domain-only test sample:

```csharp
using System.Net;

public sealed class ItemReserveTests
{
    [Fact]
    public void Reserve_MoreThanOnHand_ThrowsAndKeepsState()
    {
        var item = Item.Create(Guid.NewGuid(), Sku.Create("abc-1"), Quantity.Create(2));

        var ex = Assert.Throws<DomainException>(() => item.Reserve(Quantity.Create(3)));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal(2, item.OnHand.Value);
        Assert.Empty(item.DomainEvents);
    }
}
```

## Critical Rules

1. Create aggregates only through a factory, with a private constructor for the EF Core or event-sourcing rehydration path.
2. Expose state with `private set`. Change it through methods that check the invariant first.
3. Keep value objects immutable and validate them in `Create`.
4. Raise a domain event in the method that changes state, after the change.
5. Do not expect `DomainException` to return 400. ProblemDetails has no case for it and returns 500. Throw `BadRequestException` when the client must get 400.
6. Throw `NotFoundException` in handlers when a lookup misses. Do not return null from an aggregate method.
7. Use `IVersion` on state-based aggregates that can be updated concurrently.
8. Choose state-based or event-sourced per aggregate, and do not mix the two for the same aggregate.
9. Keep one aggregate per transaction. Other aggregates change through events.
10. Override `When(object)` in each `AggregateEventSourcing` subclass. The base method is empty.
11. Do not redeclare `Version` on an aggregate. `Entity<T>` already provides `long Version`.
12. Declare aggregates as `sealed record`. `Aggregate<TId>` and `AggregateEventSourcing<TId>` are records.
13. Call `AddDomainEvent` only inside aggregate methods, never from handlers.
14. Do not call `ClearDomainEvents` on the EF Core path. `AppDbContextBase.GetDomainEvents()` clears events as it reads them.
15. Configure `Version` as a concurrency token in the consumer DbContext. Griffin does not, so `Version` alone blocks no write (verified: no `IsConcurrencyToken` in Griffin source).
16. Do not rely on the built-in concurrency retry for correctness. On `DbUpdateConcurrencyException` it copies database values into the original values and saves again, so the last writer wins when a token exists (verified in `AppDbContextBase.SaveChangesAsync`).
17. Do not call `Remove` expecting a row delete. Griffin turns it into a soft delete with `IsDeleted = true` and a version increment (verified). Filter deleted rows in queries.
18. Treat `CreatedAt` and `LastModified` as server local time (`DateTime.Now`, verified). Convert to UTC before comparing values from different servers.
19. Never store `default(Quantity)` as a valid value. It has `Value == 0` and bypasses `Create` (C# language rule).

## Anti-Patterns

❌ WRONG: a public setter on an invariant-bearing property.

```csharp
public Quantity OnHand { get; set; }
```

✅ CORRECT: `public Quantity OnHand { get; private set; }`, with a method that checks the rule.

❌ WRONG: a value object with a public constructor and no validation.

```csharp
public sealed record Sku(string Value);
```

✅ CORRECT: a private constructor and a `Create` factory that rejects invalid input.

❌ WRONG: an exception message that names the wrong value. This happens when a line is copied and an argument is left unchanged, and the error hides the real cause.

```csharp
throw new DomainException($"Arrival {departure.Id} must differ.");   // reports the wrong airport
```

✅ CORRECT: name the value that failed the check, as in the template.

❌ WRONG: mutating an event-sourced aggregate's state directly in a handler.

```csharp
order.Status = OrderStatus.Cancelled; // no event, no history
```

✅ CORRECT: call a method that raises the event, and let the event change the state.

❌ WRONG: an aggregate method that returns `null` on a rule violation.

✅ CORRECT: throw `DomainException` with the reason.

❌ WRONG: redeclaring `Version` on an aggregate.

```csharp
public int Version { get; set; }   // hides Entity<T>.Version (long)
```

✅ CORRECT: inherit `Version` from `Entity<T>` and do not declare it.

❌ WRONG: deriving a class from an abstract record. This does not compile.

```csharp
public sealed class Item : Aggregate<Guid> { }
```

✅ CORRECT: `public sealed record Item : Aggregate<Guid>`.

❌ WRONG: an event-sourced aggregate that raises events but never applies them.

```csharp
public void Cancel() => AddDomainEvent(new OrderCancelledDomainEvent(Id));  // Status never changes
```

✅ CORRECT: override `When(object)` and set state from each event.

❌ WRONG: expecting `DomainException` to produce 400.

```csharp
throw new DomainException("Quantity must not be negative.");  // ProblemDetails returns 500
```

✅ CORRECT: `throw new BadRequestException("Quantity must not be negative.");`

❌ WRONG: an aggregate with no concurrency token. Two handlers load the same row and the second save overwrites the first.

```csharp
var item = await db.Items.FindAsync(id);  // no token configured
item.Reserve(Quantity.Create(1));
```

✅ CORRECT: configure `IsConcurrencyToken()` on `Version` (see Templates), and report the conflict to the caller.

❌ WRONG: a query that returns soft-deleted rows.

```csharp
var items = await db.Items.ToListAsync(cancellationToken);  // includes IsDeleted = true
```

✅ CORRECT: filter with `Where(x => !x.IsDeleted)`, or with a query filter in the consumer model.

❌ WRONG: a value conversion that skips the factory.

```csharp
builder.Property(x => x.Sku).HasConversion(sku => sku.Value, value => new Sku(value));  // public constructor, no validation
```

✅ CORRECT: `value => Sku.Create(value)`, with a private constructor on `Sku`.

❌ WRONG: comparing two aggregates with `==` to test identity.

```csharp
Assert.True(orderA == orderB);  // record equality compares every field, including the event list
```

✅ CORRECT: compare `Id`, for example `Assert.Equal(orderA.Id, orderB.Id)`. Record equality is a C# rule, not run here.

## Agent Gotchas

- `DomainException(string message, HttpStatusCode statusCode = BadRequest)` and an inner-exception overload are verified. The status argument does not reach ProblemDetails (see Critical Rules).
- `Entity<T>.Id` has a public setter, so the object initializer in the template compiles (verified).
- `IVersion.Version` is `long` (verified). The earlier `int Version` in the template was wrong and is removed.
- `AggregateNotFoundException` derives from `System.Exception`, not from a Griffin custom exception, so ProblemDetails does not map it to a status code.
- `AppDbContextBase.GetDomainEvents()` collects and clears events for the EF Core path. Do not clear them manually.
- `AggregateEventSourcing<TId>.ClearDomainEvents()` returns `IDomainEvent[]`, while `Aggregate<TId>.ClearDomainEvents()` returns `IEvent[]` (verified). Code that handles both needs two paths.
- The event-sourced template overrides `When`. Without the override the base method is empty and state never changes (verified).
- Domain event shapes in the templates (`ItemReservedDomainEvent`, `OrderPlacedDomainEvent`, `OrderCancelledDomainEvent`) are illustrative. Their constructors are unverified.
- `AppDbContextBase.SaveChangesAsync` sets `CreatedBy` and `LastModifiedBy` to `0` when no `ICurrentUserProvider` is registered (verified: null-coalescing to `0`).
- Audit and version updates apply only to entries of `IAggregate` (verified: entries are read with `ChangeTracker.Entries<IAggregate>()`). Plain entities get neither.
- `Version` has a public setter on `Entity<T>` (verified). Code can assign it directly and skip the counter. Do not assign it outside the EF Core pipeline.
- The `switch` in the event-sourced template ignores unknown event types. A renamed or new event type is not applied, and no error is raised.

## Prerequisites

- Griffin.Core referenced by the domain project
- Griffin.EFCore for state-based aggregates, Griffin.EventStoreDB for event-sourced aggregates

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/Core/README.md` (exceptions, aggregate base types)
- Griffin `src/EFCore/AppDbContextBase.cs` (domain event collection)
- Griffin `src/EventStoreDB/README.md` (event-sourced aggregates)
- Griffin `src/EFCore/AppDbContextBase.cs` (version, soft delete, audit fields, concurrency retry)
- Griffin `src/Core/Model/Aggregate.cs`, `Entity.cs`, `IVersion.cs` (base types)
- Griffin `src/EventStoreDB/Events/AggregateEventSourcing.cs` (virtual `When`, `IDomainEvent[]` clear)
- Griffin `src/Core/Exception/DomainException.cs` and `src/ProblemDetails/Extensions.cs` (status mapping, default 500)

## Related Skills

- [domain-events-and-mapping](domain-events-and-mapping.md)
- [eventstoredb-aggregates](eventstoredb-aggregates.md)
- [ef-core-write-model](ef-core-write-model.md)
- [problem-details-errors](problem-details-errors.md)
- [../../dotnet-software-architecture/references/ddd.md](../../dotnet-software-architecture/references/ddd.md)
- [../../dotnet-csharp/references/records.md](../../dotnet-csharp/references/records.md)

## Additional Links

- [Domain-driven design reference](https://learn.microsoft.com/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/)
