| Field | Value |
| --- | --- |
| name | wolverine-integration-events |
| description | Griffin.Wolverine messaging: AddCustomWolverine, RabbitMQ and InMemory transports, PostgreSQL inbox and outbox, retry and error policy, IMessageBus publishing from handlers, and EventDispatcher routing of domain events to internal commands or integration events. Use when a service publishes or consumes integration events reliably. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.Wolverine, Griffin.Core, Griffin.Web, WolverineFx |
| source | Griffin src/Wolverine/README.md, Extensions.cs, EventDispatcher.cs |
| verified_with | Griffin source (local checkout); WolverineFx; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Wolverine Integration Events

## Overview

Integration events leave the service boundary. Griffin.Wolverine connects WolverineFx to RabbitMQ and PostgreSQL. It stores messages in a durable inbox and outbox, so a handler's message is sent only as part of a reliable flow. It also provides `EventDispatcher`, which converts domain events into internal commands or integration events. Event flow across services is covered in [event-driven-architecture](event-driven-architecture.md). Domain event dispatch is in [domain-events-and-mapping](domain-events-and-mapping.md).

## Quick Reference

| Item | Use |
| --- | --- |
| Registration | `builder.AddCustomWolverine(builder.Environment, TransportType.RabbitMq, persistenceConnectionName: "wolverine", typeof(Program).Assembly)` |
| Transports | `TransportType.RabbitMq` or `TransportType.InMemory` (development and tests only) |
| RabbitMQ config | `RabbitMqOptions`: `HostName`, `UserName`, `Password`, `Port`, `ExchangeName`. The Aspire `rabbitmq` connection overrides it. |
| Persistence | PostgreSQL inbox and outbox. The connection is resolved from `persistenceConnectionName`, then `PostgresOptions`. Startup fails if neither is set. |
| Publish from a handler | `IMessageBus.PublishAsync(message)` |
| Retry policy | `ValidationException` goes to the error queue at once. Other exceptions retry with cooldowns of 200, 400, and 800 ms. |
| Domain event routing | `EventDispatcher` sends a `DurableInternalCommand` for `IInternalCommand`, and publishes mapped `IIntegrationEvent` values |

## Decision Guide

| Situation | Choice |
| --- | --- |
| Publisher must not lose the message if the commit succeeds | Outbox, through the Wolverine persistence |
| Consumer may see a duplicate | Idempotent handler, keyed by message id |
| Integration event changes shape | Add a new version, keep the old one until consumers move |
| Local test without a broker | In-memory transport, as in the monolith sample |

## Structure

```
Orders/
  Events/OrderPlaced.cs                          // integration event record
  Features/PlacingOrder/V1/...                   // handler that publishes
  Infrastructure/Messaging/OrderEventMapper.cs   // IEventMapper implementations
  Program.cs                                     // AddCustomWolverine
```

## Templates

Illustrative template, not sample code.

Registration:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.AddCustomWolverine(
    builder.Environment,
    TransportType.RabbitMq,
    persistenceConnectionName: "wolverine",
    typeof(Program).Assembly);

var app = builder.Build();
app.Run();
```

Integration event contract. Keep it in a contracts project when other services consume it:

```csharp
public sealed record OrderPlaced(Guid OrderId, string Sku, int Quantity) : IIntegrationEvent;
```

Handler that publishes after its work. The outbox sends the message when the handler completes:

```csharp
public static class PlaceOrderHandler
{
    public static async Task Handle(PlaceOrder command, IMessageBus bus, CancellationToken cancellationToken)
    {
        // Persist the order first, through the write model.
        await bus.PublishAsync(new OrderPlaced(command.OrderId, command.Sku, command.Quantity));
    }
}
```

Consumer. It is a Wolverine handler method. Make it idempotent:

```csharp
public static class OrderPlacedHandler
{
    public static async Task Handle(OrderPlaced message, InventoryDbContext db, CancellationToken cancellationToken)
    {
        var item = await db.Items.FindAsync([message.Sku], cancellationToken);
        if (item is null)
        {
            return;
        }

        item.Reserve(message.Quantity);
        await db.SaveChangesAsync(cancellationToken);
    }
}
```

Appsettings:

```json
{
  "RabbitMqOptions": {
    "HostName": "localhost",
    "UserName": "guest",
    "Password": "guest",
    "Port": 5672
  }
}
```

Transport by environment. The `test` environment stubs external transports whatever type you pass:

```csharp
var transport = builder.Environment.IsDevelopment()
    ? TransportType.InMemory
    : TransportType.RabbitMq;

builder.AddCustomWolverine(
    builder.Environment,
    transport,
    persistenceConnectionName: "wolverine",
    typeof(Program).Assembly);
```

Persistence connection resolution order (verified in `Wolverine/Extensions.cs`):

| Order | Key |
| --- | --- |
| 1 | `ConnectionStrings:<persistenceConnectionName>`, exact then kebab-case |
| 2 | `PostgresOptions:ConnectionString:<persistenceConnectionName>`, exact then kebab-case |
| 3 | `ConnectionStrings:wolverine` |
| 4 | `ConnectionStrings:postgres` |
| 5 | `PostgresOptions:ConnectionString` |

When no key resolves, `AddCustomWolverine` throws `ArgumentException`. When the connection string lacks a keep-alive setting, Griffin appends `;Keepalive=30;Tcp Keepalive=true`.

Durable outbox assertion helper. `WaitForPublishing` polls the outgoing envelopes and returns `false` on timeout:

```csharp
Assert.True(await Fixture.WaitForPublishing<OrderPlaced>());
```

## Edge Cases

- `RabbitMqOptions` is validated with `AddValidateOptions<RabbitMqOptions>()`, so binding runs at startup.
- With `ConnectionStrings:rabbitmq` set, Griffin calls `UseRabbitMqUsingNamedConnection("rabbitmq")` and ignores `RabbitMqOptions`. Without it, the URI is built as `amqp://<escaped user>:<escaped password>@<HostName>:<Port ?? 5672>/`.
- The RabbitMQ transport adds `AutoProvision()` and `UseConventionalRouting()`, so queues and exchanges are created at startup and routing is conventional.
- `TransportType.InMemory` adds no external transport. Local queues and handlers still work, but no message leaves the process.
- In the `test` environment, `StubAllExternalTransports()` runs regardless of the transport type you pass.
- Every assembly you pass is added to discovery and to interop message registration. The `DurableInternalCommand` assembly is always included.
- `AddCustomWolverine` sets `ServiceLocationPolicy.AllowedButWarn`, so resolving services through `IServiceProvider` is allowed and logged as a warning.
- The inbox and outbox stale times are 5 minutes each. A message stuck longer is considered stale by Wolverine.
- The retry policy applies `RetryWithCooldown(200ms, 400ms, 800ms)` to every `System.Exception` except `ValidationException`, which goes straight to the error queue.
- The outbox and inbox are PostgreSQL tables. `WaitForPublishing` returns `false` when the outbox table does not exist yet, because it catches the missing schema and table errors.
- `UseEntityFrameworkCoreTransactions()` is enabled, so an EF Core handler's transaction and the outbox commit together where Wolverine coordinates them.
- Local routing is additive (`ConventionalLocalRoutingIsAdditive()`), so both conventional and explicit routes apply.
- The outbox publishes on behalf of an EF Core transaction only when the handler is a Wolverine handler with the EF Core middleware. A MediatR handler that publishes through `IMessageBus` publishes outside that coordination.
- `DurableInternalCommandHandler` deserializes the internal command and sends it through `IMediator`. A missing type or a type that is not an `IInternalCommand` throws `InvalidOperationException`.
- The PostgreSQL connection resolution appends `;Keepalive=30;Tcp Keepalive=true` to the chosen connection string, so a string that already sets these keys ends with duplicates.
- The named connection lookup tries the exact name first, then the kebab-case form, for both `ConnectionStrings:<name>` and `PostgresOptions:ConnectionString:<name>`.
- The RabbitMQ URI is built from `RabbitMqOptions` when `ConnectionStrings:rabbitmq` is absent. Port falls back to `5672` when `Port` is null.
- `AddCustomWolverine` registers `AddValidateOptions<RabbitMqOptions>()`, so a RabbitMQ section with a missing or out-of-range value fails at startup even when the transport is configured elsewhere.
- Wolverine's `Error` policy runs after the cooldown retries. A `ValidationException` skips the cooldowns and lands in the error queue on the first failure.
- The test environment stubs external transports through the environment check, so a `test` host never reaches a real broker even if `ConnectionStrings:rabbitmq` points at one.

## Testing

- Register `TransportType.InMemory` in a test host, or use the `test` environment, where external transports are stubbed.
- Assert that a handler published a message by reading the outbox table, not by sleeping.
- Test the consumer directly with a message instance, and assert the effect in the database.
- Send the same message twice and assert a single effect.
- Keep a test for a failing consumer that throws `ValidationException` and confirm it does not retry.

### Publish assertion

Trigger the publishing endpoint with `Fixture.HttpClient`, then wait on the outbox. The route and body are placeholders.

```csharp
var response = await Fixture.HttpClient.PostAsJsonAsync("/orders", new { OrderId = orderId, Sku = "SKU-1", Quantity = 2 });
Assert.True(response.IsSuccessStatusCode);

Assert.True(await Fixture.WaitForPublishing<OrderPlaced>());
```

`WaitForPublishing` polls the `wolverine.wolverine_outgoing_envelopes` table and returns `false` on timeout, so assert the result.

### Consumer idempotency

Deliver the same message twice and count the effect. Unverified: whether `Fixture.Publish` returns only after the consumer finishes. If it does not, poll with `Fixture.WaitUntilAsync` before counting. `db.Reservations` is illustrative.

```csharp
var message = new OrderPlaced(orderId, "SKU-1", 2);
await Fixture.Publish(message);
await Fixture.Publish(message);

var count = await Fixture.ExecuteDbContextAsync(db => db.Reservations.CountAsync(r => r.OrderId == orderId));
Assert.Equal(1, count);
```

### Test host and isolation

The `test` environment stubs external transports, but TestBase still starts a RabbitMQ container. `DisposeAsync` resets PostgreSQL with Respawn and purges RabbitMQ queues, so each test starts clean.

### Retry policy

A handler that throws a non-validation exception is retried three times over about 1.4 seconds. A test that asserts the retry should wait for the error queue row or use the fixture's outgoing envelope tracking, not sleep for a fixed time:

```csharp
// After the failing message, wait for the retry budget to drain
Assert.True(await Fixture.WaitUntilAsync(() => outboxHasErrorAsync()));
```

### Transport selection in tests

Do not assert on the RabbitMQ container. Assert on the effect: read model or database rows after a publish. Assert a publish with `WaitForPublishing`, and assert a consumer effect with a database query.

### Registration failure

A missing persistence connection string throws `ArgumentException` during `AddCustomWolverine`. Add a configuration test that calls the registration with the test connection strings, so a renamed key fails an integration test instead of a deployment.

## Critical Rules

1. Call `AddCustomWolverine` on the `WebApplicationBuilder` before `Build()`. Pass every assembly that contains Wolverine handlers.
2. Use PostgreSQL for the inbox and outbox. It is the only persistence in this module.
3. Use `InMemory` only in development and tests. Production must use `RabbitMq`.
4. Make every consumer idempotent. Delivery is at least once.
5. Publish integration events from handlers through `IMessageBus`, and do not call the transport directly.
6. Throw `ValidationException` only for input that cannot succeed later. Every other exception is retried.
7. Version integration event contracts. Add fields compatibly, and add new types rather than changing meaning.
8. Keep the `wolverine` persistence name stable across environments, or set `persistenceConnectionName` explicitly.
9. Pass the internal command type as `type` to `EventDispatcher.SendAsync`. Without it, the batch takes the domain-event path and no command is sent.
10. Mark a domain event `IHaveIntegrationEvent` only when the event is safe to publish unchanged. Griffin publishes only the wrapped events for that batch and skips the mapper for the rest of it.
11. Return `null` from `IEventMapper` for events that stay inside the service. A null result skips the event.
12. Keep internal command types in an assembly the consumer process loads. `DurableInternalCommandHandler` resolves them by name and throws when they are missing.
13. Do not set `RabbitMqOptions.ExchangeName` expecting a routing change. `AddCustomWolverine` uses conventional routing and does not read it.
14. Pass every handler assembly to `AddCustomWolverine`. A handler in an assembly you did not pass is never discovered.
15. Use `ConnectionStrings:wolverine` or an explicit `persistenceConnectionName` in every environment. Startup throws `ArgumentException` without one.
16. Do not rely on `RabbitMqOptions` when `ConnectionStrings:rabbitmq` is set: the named connection wins and the options are ignored.
17. Expect the three retries with cooldowns of 200, 400, and 800 ms before the error queue. A consumer test must allow about 1.4 seconds or wait on a condition.
18. Keep message consumers idempotent even with the durable inbox. The inbox deduplicates envelopes it saw, but redelivery after a crash is at least once.
19. Do not inject `IServiceProvider` in handlers. The policy allows it with a warning, and explicit dependency injection is the convention.
20. Keep internal command type names stable. `DurableInternalCommand` records the full type name, so a rename breaks queued messages.

## Anti-Patterns

❌ WRONG: a consumer that performs the same side effect on every delivery.

```csharp
db.Reservations.Add(new Reservation(message.OrderId));  // duplicates on redelivery
```

✅ CORRECT: check for the existing effect first, or use a unique key that rejects duplicates.

❌ WRONG: publishing through an injected RabbitMQ client.

✅ CORRECT: `IMessageBus.PublishAsync`, so the outbox applies.

❌ WRONG: a `ValidationException` for a transient infrastructure failure.

✅ CORRECT: let transient failures throw a different exception, so the retry policy applies.

❌ WRONG: using `InMemory` in production.

✅ CORRECT: `RabbitMq` with a durable outbox and inbox.

❌ WRONG: marking an internal domain event `IHaveIntegrationEvent` to avoid writing a mapper.

```csharp
public sealed record StockReserved(Guid OrderId, string Sku, int Quantity, string InternalNote) : IDomainEvent, IHaveIntegrationEvent;
```

✅ CORRECT: map to a public contract in `IEventMapper`, so internal fields stay inside the service. Only one of the two interface methods is shown.

```csharp
public IIntegrationEvent? MapToIntegrationEvent(IDomainEvent @event) =>
    @event is StockReserved e ? new StockReservedContract(e.OrderId, e.Sku, e.Quantity) : null;
```

❌ WRONG: sending internal commands without the type argument.

```csharp
await dispatcher.SendAsync(domainEvents);  // no internal command is sent
```

✅ CORRECT: pass the internal command type, which implements `IInternalCommand`.

```csharp
await dispatcher.SendAsync(domainEvents, typeof(ReserveStock));
```

❌ WRONG: swallowing an exception in a consumer.

```csharp
try { await db.SaveChangesAsync(cancellationToken); } catch { }
```

✅ CORRECT: let it throw, so the retry policy and the error queue apply.

❌ WRONG: building a `DurableInternalCommand` by hand.

```csharp
await bus.SendAsync(new DurableInternalCommand("Inventory.ReserveStock", json));
```

✅ CORRECT: let `EventDispatcher` build it from the mapped command, which records the full type name.

❌ WRONG: a handler assembly not passed to `AddCustomWolverine`.

```csharp
builder.AddCustomWolverine(builder.Environment, TransportType.RabbitMq, "wolverine", typeof(Program).Assembly);
// InventoryAssembly handlers are not discovered
```

✅ CORRECT: pass all handler assemblies.

```csharp
builder.AddCustomWolverine(builder.Environment, TransportType.RabbitMq, "wolverine",
    typeof(Program).Assembly, typeof(InventoryRoot).Assembly);
```

❌ WRONG: relying on `RabbitMqOptions` while an Aspire connection named `rabbitmq` exists.

✅ CORRECT: use the `rabbitmq` connection string in Aspire, or remove it to use the options.

❌ WRONG: treating a `ValidationException` as a retryable failure.

✅ CORRECT: throw a different exception for a transient failure, and let the cooldown retries run.

❌ WRONG: asserting a retry by sleeping exactly the cooldown total.

✅ CORRECT: wait on the error queue row or the envelope count with `WaitUntilAsync`.

❌ WRONG: a consumer that resolves services through `IServiceProvider`.

```csharp
public static async Task Handle(OrderPlaced message, IServiceProvider sp) { }
```

✅ CORRECT: inject the handlers' dependencies as parameters.

## Agent Gotchas

- Retries apply to every exception except `ValidationException`, including errors that will never recover. A bug in a consumer is retried at the cooldowns above, then sent to the error queue.
- `ValidationException` skips retry and goes straight to the error queue. Use it only for messages that are invalid for good.
- `RabbitMqOptions` must be bound, or the `rabbitmq` Aspire connection must exist. Otherwise the RabbitMQ transport is not configured.
- Startup fails when no persistence connection name, and no `PostgresOptions` connection string, resolves.
- `EventDispatcher` skips the mapper for a batch that contains an `IHaveIntegrationEvent` event. Check the `IHaveIntegrationEvent` contract before you mix event types in one batch. See [domain-events-and-mapping](domain-events-and-mapping.md).
- The durable inbox and outbox require PostgreSQL. Other stores are not supported in this module.
- `DurableInternalCommand` stores the full type name and JSON. Renaming or moving the internal command type breaks queued messages, which then throw `InvalidOperationException`.
- The `wolverine` connection name wins over `postgres` and `PostgresOptions:ConnectionString`. When startup fails on the connection, check that name first.
- `WaitForPublishing` returns `false` rather than throwing when the outbox table does not exist yet, because it catches the missing schema and table errors.
- `AddCustomWolverine` appends `;Keepalive=30;Tcp Keepalive=true` to the persistence connection string when no `Keepalive` setting is present.
- The connection name you pass is tried exact and kebab-case, then as a named `PostgresOptions:ConnectionString` key. `OrderDb` also matches `ConnectionStrings:order-db`.
- `RabbitMqOptions.Port` is `ushort?`. A null port defaults to 5672 in the URI.
- Username and password are URI-escaped when the URI is built from `RabbitMqOptions`, so a symbol in a password does not break the URI here. The health check does not escape them.
- `TransportType.InMemory` skips the `switch` branch body, so no external transport is registered at all.
- In the `test` environment the stubbing happens after transport setup, so a test that relies on a real RabbitMQ exchange sees the stub instead.

## Prerequisites

- RabbitMQ reachable through `RabbitMqOptions` or the `rabbitmq` Aspire connection
- PostgreSQL reachable for the inbox and outbox, through `ConnectionStrings:wolverine` or `PostgresOptions:ConnectionString`
- The `griffin.wolverine_outgoing_envelopes` table for `WaitForPublishing` in tests
- Griffin.Wolverine referenced, with every handler assembly available at registration

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin with RabbitMQ transport and PostgreSQL inbox/outbox.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin with RabbitMQ and Wolverine.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin with an in-memory Wolverine transport.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set, including Griffin.Wolverine.

- Griffin `src/Wolverine/README.md` (registration, transports, retry, dispatcher)
- Griffin `src/Wolverine/Extensions.cs` (registration and policies)
- Griffin `src/Wolverine/EventDispatcher.cs` (dispatch)
- WolverineFx documentation: https://wolverinefx.net/
- RabbitMQ documentation: https://www.rabbitmq.com/docs

## Related Skills

- [event-driven-architecture](event-driven-architecture.md)
- [domain-events-and-mapping](domain-events-and-mapping.md)
- [health-checks](health-checks.md)
- [../../dotnet-software-architecture/references/event-driven-architecture.md](../../dotnet-software-architecture/references/event-driven-architecture.md)
- [../../dotnet-devops/references/observability.md](../../dotnet-devops/references/observability.md)

## Additional Links

- [WolverineFx](https://wolverinefx.net/)
- [RabbitMQ](https://www.rabbitmq.com/)
