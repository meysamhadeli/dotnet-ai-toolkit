| Field | Value |
| --- | --- |
| name | cqrs-pipeline-behaviors |
| description | Griffin.Core CQRS contracts (ICommand, IQuery, IInternalCommand, handler interfaces) on MediatR and the ordered pipeline behaviors a Griffin service registers: validation, logging, EF Core transaction, caching, cache invalidation. Use when writing handlers or changing pipeline registration. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.Core, Griffin.Validation, Griffin.Log, Griffin.EFCore, Griffin.Caching, MediatR |
| source | Griffin src/Core/README.md, src/Core/Event/InternalCommand.cs, src/Caching/README.md |
| verified_with | Griffin source (local checkout); MediatR; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# CQRS and Pipeline Behaviors

## Overview

Griffin.Core adds thin interfaces over MediatR, so commands, queries, and handlers share one vocabulary. Cross-cutting work (validation, logging, transactions, caching) runs as MediatR pipeline behaviors, so handlers hold only business logic. Griffin's `ICommandHandler<TCommand, TResponse>` derives from MediatR's `IRequestHandler`, so the behaviors see every command. The concept is in [cqrs](../../dotnet-software-architecture/references/cqrs.md). MediatR basics are in [mediatr](../../dotnet-api/references/mediatr.md).

## Quick Reference

| Contract | Use | Handler interface |
| --- | --- | --- |
| `ICommand<TResponse>` | Changes state and returns a value | `ICommandHandler<TCommand, TResponse>` |
| `ICommand` | Changes state and returns nothing (`Unit`) | `ICommandHandler<TCommand>` |
| `IQuery<TResponse>` | Reads state | `IQueryHandler<TQuery, TResponse>` |
| `IInternalCommand` | Command raised from a domain event or stream event | Same handler interfaces |
| `InternalCommand` (base record) | Implements `IInternalCommand` and `ICommand`. Inherit from it. | Same handler interfaces |
| `IDomainEvent` | Raised inside the model | `INotification` handlers |
| Constraint | `T : notnull` on command, query, and handler response | Null responses fail at compile time |
| `IEvent` defaults | `EventId`, `OccurredOn`, `EventType` are computed on every read | Override to store values |

## Decision Guide

| Situation | Contract |
| --- | --- |
| Changes state, caller needs a result | `ICommand<TResponse>` |
| Changes state, caller needs no result | `ICommand` |
| Reads state only | `IQuery<TResponse>` |
| Reacts to something inside the aggregate | `IDomainEvent` |
| Work follows an event inside the same service | `IInternalCommand` via `InternalCommand` |
| Needs input checks | Add an `IValidator<TRequest>` for the command record. The command contract does not validate. |
| Needs a cached read | `IQuery<TResponse>` plus `ICacheRequest`. See [caching-behaviors](caching-behaviors.md). |
| Needs cache eviction after a write | `ICommand` plus `IInvalidateCacheRequest` with the query's key. |

## Pipeline Order (recommended)

Registration order is execution order, outermost first. The order below is the recommended wiring for a Griffin service. The Griffin modules do not enforce it, so keep it in one place.

| Order | Behavior | Module | Effect |
| --- | --- | --- | --- |
| 1 | `ValidationBehavior<,>` | Griffin.Validation | Throws before the handler on invalid input |
| 2 | `LoggingBehavior<,>` | Griffin.Log | Logs type names before and after the handler; warns when the elapsed `Seconds` component exceeds 3 |
| 3 | `CachingBehavior<,>` | Griffin.Caching | Read-through for `ICacheRequest`. A hit skips the transaction. |
| 4 | `InvalidateCachingBehavior<,>` | Griffin.Caching | Eviction for `IInvalidateCacheRequest`, after the inner commit |
| 5 | `EfTxBehavior<,>` | Griffin.EFCore | Transaction scope, domain event dispatch, save |

### Why this order

- Validation is first, so invalid input never opens a transaction scope or reads the cache.
- Logging wraps the rest, so its timing includes cache hits and transactions.
- Caching sits above the transaction. A hit returns before `next()` and skips `EfTxBehavior` (verified in `CachingBehavior`).
- Invalidation sits above the transaction, so the key is removed after `EfTxBehavior` returns. Derived from order; unverified at runtime.
- `EfTxBehavior` is innermost, so the transaction covers the handler and the save.

The order is a convention. Griffin source has no registration helper that enforces it.

## Structure

```
Orders/Features/<Action>/V1/<Verb><Entity>.cs           // command, handler, and their contracts
Orders/Extensions/Infrastructure/MediatRExtensions.cs   // AddCustomMediatR and the pipeline order
```

## Templates

Illustrative template, not sample code.

Pipeline registration, in execution order:

```csharp
public static class MediatRExtensions
{
    public static IServiceCollection AddCustomMediatR(this IServiceCollection services)
    {
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(typeof(OrdersRoot).Assembly));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(CachingBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(InvalidateCachingBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(EfTxBehavior<,>));
        return services;
    }
}
```

Command and handler. The handler changes tracked aggregates and returns. `EfTxBehavior` saves and dispatches:

```csharp
public sealed record PlaceOrder(Guid CustomerId, string Sku, int Quantity) : ICommand<Guid>;

internal sealed class PlaceOrderCommandHandler(OrdersDbContext db) : ICommandHandler<PlaceOrder, Guid>
{
    public async Task<Guid> Handle(PlaceOrder command, CancellationToken cancellationToken)
    {
        var order = Order.Place(Guid.NewGuid(), command.CustomerId, command.Sku, command.Quantity);
        await db.Orders.AddAsync(order, cancellationToken);
        return order.Id;
    }
}
```

Query and a cacheable query. The caching interface is opt-in:

```csharp
public sealed record GetOrderSummary(Guid OrderId) : IQuery<OrderSummary>, ICacheRequest;

public sealed record OrderSummary(Guid OrderId, string Status);
```

Internal command raised by a domain event, handled in the same service:

```csharp
public sealed record ProjectOrderPlaced(Guid OrderId, Guid CustomerId) : InternalCommand;
```

Validator for a command. `ValidationBehavior` runs it before the handler:

```csharp
public sealed class PlaceOrderValidator : AbstractValidator<PlaceOrder>
{
    public PlaceOrderValidator()
    {
        RuleFor(x => x.CustomerId).NotEmpty();
        RuleFor(x => x.Sku).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Quantity).InclusiveBetween(1, 100);
    }
}
```

Command with no result. It uses the non-generic contract and returns `Unit`:

```csharp
public sealed record CancelOrder(Guid OrderId) : ICommand;

internal sealed class CancelOrderCommandHandler(OrdersDbContext db) : ICommandHandler<CancelOrder>
{
    public async Task<Unit> Handle(CancelOrder command, CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync(new object[] { command.OrderId }, cancellationToken)
            ?? throw new NotFoundException($"Order {command.OrderId} was not found.");

        order.Cancel();
        return Unit.Value;
    }
}
```

Event-to-command mapping. `IEventMapper` is defined in Griffin.Core. Its call site is not in `EfTxBehavior`:

```csharp
public sealed class OrdersEventMapper : IEventMapper
{
    public IIntegrationEvent? MapToIntegrationEvent(IDomainEvent @event) => null;

    public IInternalCommand? MapToInternalCommand(IDomainEvent @event) => @event switch
    {
        OrderPlacedDomainEvent placed => new ProjectOrderPlaced(placed.OrderId, placed.CustomerId),
        _ => null,
    };
}
```

Command with a cache eviction marker:

```csharp
public sealed record RenameOrder(Guid OrderId, string Name) : ICommand, IInvalidateCacheRequest
{
    public string CacheKey => $"order:{OrderId}";
}
```

## Edge Cases

- Every behavior in the pipeline is an open generic `IPipelineBehavior<TRequest, TResponse>`, so it runs for every MediatR request, queries included. A query enters `EfTxBehavior`, opens a `TransactionScope`, returns through the no-events branch, and disposes the scope without completing it.
- `EfTxBehavior` passes `typeof(TRequest)` as the `type` argument to `IEventDispatcher.SendAsync`. When the request itself is an `IInternalCommand` (for example a record derived from `InternalCommand`), internal command dispatch is enabled for that request's events.
- `EfTxBehavior` uses `TransactionScopeOption.Required` with `IsolationLevel.ReadCommitted` and `TransactionScopeAsyncFlowOption.Enabled`. A nested request joins the outer scope.
- `EfTxBehavior` serializes the request with `JsonSerializer.Serialize` into a `LogDebug` argument before the handler runs. The argument is evaluated whether or not Debug logging is enabled.
- If the handler throws, `next()` propagates the exception, so no events are dispatched, no save runs, and the scope is not completed.
- If a dispatched handler throws, the exception leaves `EfTxBehavior` before `SaveChangesAsync`. The events were already cleared by `GetDomainEvents()`.
- `LoggingBehavior` logs `typeof(TRequest).Name` and `typeof(TResponse).Name` on entry with the payload as `X-RequestData` and `X-ResponseData` names, then logs a second Information line after `next()`. On an exception the second line is skipped.
- `LoggingBehavior` warns when `timer.Elapsed.Seconds > 3`. `Seconds` is the seconds component (0 to 59), so 63 seconds gives `Seconds == 3` and does not warn.
- `ValidationBehavior` declares `where TRequest : class, IRequest<TResponse>`. `CachingBehavior`, `InvalidateCachingBehavior`, `LoggingBehavior`, and `EfTxBehavior` declare `where TResponse : notnull`.
- Register behaviors as open generics with `AddOpenBehavior` or `AddTransient(typeof(IPipelineBehavior<,>), typeof(X<,>))`; both give the same result.
- `ValidationBehavior` holds the resolved validator in an instance field that it overwrites on every call. Register it as transient so two requests never share that field.
- `CachingBehavior` and `InvalidateCachingBehavior` call `cachingFactory.GetCachingProvider("mem")` in the constructor. A host without a provider named `mem` throws during behavior construction.
- The cache key is exactly `ICacheRequest.CacheKey`. Griffin adds no type prefix, so two request types that share a key read each other's cached object and the cast fails.
- A handler that returns `null` is not cached: the read path returns only when `cachedResponse.Value != null`.
- `CachingBehavior` passes `expirationTime.TimeOfDay` to `SetAsync`. The stored value is the time-of-day part used as a span, so the effective lifetime does not follow the absolute date you pass.
- `InvalidateCachingBehavior` runs `next()` first and removes the key after it returns. A handler that throws leaves the cached entry in place.
- `LoggingBehavior` logs `typeof(TRequest).Name` and `typeof(TResponse).Name`, never the payload. A command that carries a password is not logged by it.
- `ObservabilityPipelineBehavior` tests `message is IQuery<TResponse>` to decide the command branch. The two flags are inverted in the source, so metric names do not match the request kind.
- MediatR runs every behavior for a request even when the handler is a raw `IRequestHandler`, because the behaviors are open generics constrained on `IRequest<TResponse>`.
- A request implementing more than one marker (`IInternalCommand` and `ICommand`, or `IQuery` and `ICacheRequest`) is still one request, and every behavior sees the same instance.
- Registration order is read from the container at request time. Adding a behavior after `AddMediatR` still appends it to the pipeline.
- MediatR runs the first registered behavior as the outermost one. To move validation outside the transaction, its registration must come first.

## Testing

- Construct a handler directly in unit tests. Pipeline behaviors do not run, so validation and transactions are not applied.
- Test validation, transactions, and caching through the full host. See [testbase-integration-tests](testbase-integration-tests.md).
- Assert that a command with no domain event is not persisted. See Agent Gotchas.

### Test approach

- Derive from `TestWriteBase<TEntryPoint, TWContext>` (Griffin TestBase). Pipeline behaviors run only through the host, so send with `Fixture.ExecuteDbContextAsync((db, mediator) => mediator.Send(command))`.
- Validation: send invalid input and assert `Griffin.Core.Exception.ValidationException` is thrown. Assert that no row was written.
- Transactions: send a command that raises a domain event, read in a new scope, and assert the row exists. Send one that raises no event and assert the row is absent. This documents Critical Rule 8.
- Endpoints: use `Fixture.HttpClient`, which carries a fake bearer token.
- Database state resets after each test (`TestFixtureCore.DisposeAsync`, verified).
- Test an `IEventMapper` directly, with no host. Call `MapToInternalCommand` with a constructed event and assert the type and fields.
- Test `EventId` stability on the event record that overrides it. The `IEvent` default creates a new id on each read, so assert on a stored value.
- Invalid command: send it through the host, assert the validation exception, then count rows. The count must not change.
- Command with no result: assert the handler returns `Unit` and that the row changed.

## Critical Rules

1. Commands change state and return a value only when the caller needs it. Queries never change state.
2. Keep validation in `ValidationBehavior`, and out of handlers.
3. Register `ValidationBehavior` before behaviors that assume valid input.
4. Register `EfTxBehavior` for every command that writes through EF Core.
5. Opt into caching with `ICacheRequest` on queries, and into eviction with `IInvalidateCacheRequest` on commands. Never cache a command.
6. Use `IInternalCommand` only for work that stays in the service.
7. Inherit internal commands from `InternalCommand`, which already implements `IInternalCommand`.
8. Raise at least one domain event in every aggregate change that must persist. `EfTxBehavior` calls `SaveChangesAsync` only when `GetDomainEvents()` returns events.
9. Add an `IValidator<TRequest>` for every command that takes input. `ValidationBehavior` passes requests through when no validator is registered.
10. Expect one validation message. `ValidationBehavior` throws only the first error.
11. Let `EfTxBehavior` own the transaction. Do not open a `TransactionScope` in handlers.
12. Use `ICommandHandler<TCommand>` for commands with no result. It is `ICommandHandler<TCommand, Unit>`.
13. Keep command and event records serializable with `System.Text.Json`. `EfTxBehavior` serializes every request into a Debug argument (verified), so a non-serializable member can throw even when Debug is off.
14. Keep secrets, tokens, and personal data out of command properties. The serialized request is passed to `LogDebug` (verified in `EfTxBehavior`).
15. Register `ValidationBehavior` before `EfTxBehavior`. Invalid input then never opens a `TransactionScope`.
16. Override `EventId` and `OccurredOn` in event records that need a stable identity or timestamp. The `IEvent` defaults compute new values on each read (verified in `IEvent.cs`).
17. Register one `IValidator<TRequest>` per command. `ValidationBehavior` takes a single value from `GetService`. Behavior with several registrations is unverified.
18. Keep command records as reference types. `ValidationBehavior` is constrained to `class` (verified), so a `readonly record struct` command cannot use it.
19. Expect a query to enter `EfTxBehavior` too. It opens and disposes a transaction scope without committing, which costs a bit per read.
20. Do not rely on the `LoggingBehavior` warning as an alert. It only fires for the seconds component between 4 and 59 of a full minute.
21. Keep handlers free of `TransactionScope` and `SaveChangesAsync`; the behavior owns both for every request.

## Anti-Patterns

❌ WRONG: a command handler that calls `SaveChangesAsync` on top of `EfTxBehavior`.

```csharp
await db.SaveChangesAsync(cancellationToken); // second save, outside the behavior's rules
```

✅ CORRECT: change the tracked aggregate, and let `EfTxBehavior` save and dispatch.

❌ WRONG: a handler that validates its own input with `if` checks and throws.

✅ CORRECT: a validator for the command, run by `ValidationBehavior`.

❌ WRONG: caching a command result.

✅ CORRECT: cache queries, and use `IInvalidateCacheRequest` on the commands that change them.

❌ WRONG: implementing the raw MediatR `IRequestHandler` for a Griffin command, which drops the shared command contract.

✅ CORRECT: `ICommandHandler<TCommand, TResponse>`. The behaviors constrain `IRequest<TResponse>`, so a raw handler still runs them; the typed contract is the convention.

❌ WRONG: a command that changes an aggregate but raises no event.

```csharp
order.Rename(command.Name);   // Rename adds no DomainEvent
return Unit.Value;            // EfTxBehavior skips SaveChangesAsync
```

✅ CORRECT: call `AddDomainEvent` inside `Rename`, so `EfTxBehavior` saves.

❌ WRONG: a manual `TransactionScope` in a handler.

```csharp
using var scope = new TransactionScope();  // EfTxBehavior already opens one
```

✅ CORRECT: let the behavior own the transaction.

❌ WRONG: a command with input and no validator.

```csharp
public sealed record PlaceOrder(Guid CustomerId, int Quantity) : ICommand<Guid>;  // no IValidator<PlaceOrder>
```

✅ CORRECT: `public sealed class PlaceOrderValidator : AbstractValidator<PlaceOrder>` with a rule for each field.

❌ WRONG: a query handler that saves.

```csharp
await db.SaveChangesAsync(cancellationToken);  // inside IQueryHandler
```

✅ CORRECT: query handlers read only.

❌ WRONG: a command record that holds a `DbContext` or a service.

```csharp
public sealed record PlaceOrder(OrdersDbContext Db, Guid CustomerId) : ICommand<Guid>;  // serialized by EfTxBehavior
```

✅ CORRECT: plain data only. The handler receives `OrdersDbContext` through its constructor.

❌ WRONG: an event handler that calls an external API before the save.

```csharp
public Task Handle(OrderPlacedDomainEvent e, CancellationToken ct) => payments.ChargeAsync(e.OrderId, ct);
```

✅ CORRECT: move the call to an integration event, or to an outbox row written in the same save. `EfTxBehavior` dispatches events before `SaveChangesAsync` (verified), so a failed save cannot undo the call.

❌ WRONG: a query that returns a tracked entity.

```csharp
public sealed record GetOrder(Guid Id) : IQuery<Order>;  // callers can mutate tracked state
```

✅ CORRECT: return a response record projected with `Select`, or read with `AsNoTracking()`.

❌ WRONG: logging the full command in a handler.

```csharp
_logger.LogInformation("Placing {@Command}", command);  // adds PII to the logs
```

✅ CORRECT: log identifiers only.

## Agent Gotchas

- Registration order matters. Reordering `EfTxBehavior` and `ValidationBehavior` changes when invalid requests are rejected.
- Griffin's `CachingBehavior` sets expiration from `expirationTime.TimeOfDay`. This is a time-of-day value, not a one-hour duration. See [caching-behaviors](caching-behaviors.md).
- `ICommand` without a type argument is `ICommand<Unit>`. A command with no result uses `ICommandHandler<TCommand, Unit>` and returns `Unit.Value`.
- Pipeline behaviors run for MediatR requests only. A handler called directly skips them.
- `EfTxBehavior` dispatches domain events before `SaveChangesAsync`. Event handlers run before the data is saved.
- With no domain events, `EfTxBehavior` returns before `SaveChangesAsync` and does not complete its `TransactionScope`. The changes are not saved.
- `ValidationBehavior` resolves `IValidator<TRequest>` and passes through when none exists. A missing validator fails silently.
- The recommended order puts `InvalidateCachingBehavior` outside `EfTxBehavior`, so eviction runs after the commit. See [caching-behaviors](caching-behaviors.md). Derived from source order; unverified at runtime.
- `LoggingBehavior` warns on `timeTaken.Seconds > 3`. `Seconds` is the 0-59 component of the elapsed time, not the total. A 65-second request has `Seconds == 5` and does not warn (verified).
- `LoggingBehavior` writes two Information entries per request. Its Warning is the only slow-request signal in the module (verified).
- `EfTxBehavior` writes three Information entries and one Debug entry per command (verified). Information lines appear for every command under default log levels.
- `EfTxBehavior` opens its `TransactionScope` before `next()` (verified), so the handler runs inside the transaction. Slow handler work holds the transaction open.
- With no domain events, `EfTxBehavior` returns without `scope.Complete()` (verified). Changes made without a domain event are not committed.
- `InternalCommand` is also an `ICommand` (verified), so internal commands pass through the same command behaviors, including `EfTxBehavior`.
- `IEvent.OccurredOn` defaults to `DateTime.Now` (local time) and is recomputed on each read (verified).
- `IEvent.EventId` defaults to `NewId.NextGuid()` and is recomputed on each read (verified). An event that does not store its id has no stable id.
- `ValidationBehavior` throws `ValidationException` with only the first failing message (verified). Clients do not see the other messages.
- `IEventMapper` is not called from `EfTxBehavior` (verified). The caller is outside the EF Core behaviors.
- `EfTxBehavior` opens and disposes a `TransactionScope` for every request, including queries that never save.
- `EfTxBehavior` passes the request type to `IEventDispatcher.SendAsync`, so an `IInternalCommand` request enables internal-command mapping for its events.
- A handler exception skips domain event dispatch and the save. Events already read by `GetDomainEvents()` are cleared, so a retry re-raises them only if the state is reloaded and mutated again.
- `LoggingBehavior` does not log exceptions or the elapsed time on the success path. The warning is the only timing output.
- `ValidationBehavior` resolves the validator through `IServiceProvider.GetService`, so a validator registered as transient or scoped both work per request.

## Prerequisites

- MediatR version that the Griffin packages pin
- MassTransit, for `NewId` in the `IEvent` defaults (verified in `IEvent.cs`)
- FluentValidation, for `IValidator<TRequest>` (verified in `ValidationBehavior`)
- Griffin.Core referenced by the service

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/Core/README.md` (CQRS contracts, events, exceptions)
- Griffin `src/Core` (handler interfaces `ICommandHandler`, `IQueryHandler`)
- Griffin `src/Core/Event/IEvent.cs` (computed defaults)
- Griffin `src/EFCore/EfTxBehavior.cs` (transaction, serialization, dispatch order)
- Griffin `src/Validation/ValidationBehavior.cs` and `src/Validation/Extensions.cs` (first-error throw)
- Griffin `src/Log/LoggingBehavior.cs` (timing and warning rule)
- Griffin `src/Core/Event/InternalCommand.cs` (internal command base)
- Griffin `src/Caching/README.md` (opt-in interfaces, eviction)

## Related Skills

- [validation-behavior](validation-behavior.md)
- [ef-core-write-model](ef-core-write-model.md)
- [caching-behaviors](caching-behaviors.md)
- [domain-events-and-mapping](domain-events-and-mapping.md)
- [../../dotnet-api/references/mediatr.md](../../dotnet-api/references/mediatr.md)

## Additional Links

- [MediatR](https://github.com/jbogard/MediatR)
