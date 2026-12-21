| Field | Value |
| --- | --- |
| name | mediatr |
| description | In-process request dispatch with MediatR on .NET 10+: commands, queries, notifications, streaming, pipeline behaviors for logging, validation and transactions, the Result pattern, handler testing, the MediatR 13+ dual license and its alternatives, and mediator anti-patterns. Use when separating endpoints from handlers inside one service. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | MediatR (12.5.x Apache 2.0, or 13+ dual-licensed), FluentValidation (optional), Microsoft.EntityFrameworkCore (transaction behavior) |
| source | Lucky Penny Software and MediatR docs; Jimmy Bogard; Milan Jovanovic; CodeWithMukesh; Jeremy Miller; NuGet package pages (checked 2026-12-21); paraphrased guidance |
| verified_with | MediatR 13.0.0 (and 12.5.0); Microsoft.Extensions.DependencyInjection 10.0.0; .NET SDK 10.0.103 |
| last_verified | 2026-12-21 |
| verification_status | verified |

# MediatR

## Overview

MediatR is an in-process mediator. A request goes to exactly one handler and returns a response. A notification goes to zero or many handlers. Pipeline behaviors wrap request handling like middleware, so cross-cutting concerns (logging, validation, transactions) are written once.

What it gives you: thin endpoints, one class per use case, and a single place to attach cross-cutting behavior. What it costs: indirection (a call to `Send` hides the handler), runtime resolution, and since version 13 a license decision. It does not give you messaging between services, durability or retries. For cross-service events use a broker with an outbox. See [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md) and [masstransit-outbox-messaging](../../dotnet-software-architecture/references/masstransit-outbox-messaging.md).

This repository already uses Wolverine for messaging. Pick one in-process dispatch mechanism per service and do not mix two mediators in the same slice.

### Version Compatibility

See [version-aware workflow](../../../version-awareness.md) before changing MediatR. The behavior templates here were verified against MediatR 13.0.0 (`next(ct)`) and MediatR 12.5.0 (`next()`), so the delegate signature depends on the installed major. NuGet listed MediatR 15.0.0 as latest stable on 2026-12-21; check that major's license and behavior signatures before generating code.

## Quick Reference

| Need | Use | Notes |
| --- | --- | --- |
| Change state | `IRequest<TResponse>` command + `IRequestHandler` | Exactly one handler |
| Read state | `IRequest<TResponse>` query + handler | No side effects, can bypass aggregates |
| Fan-out inside process | `INotification` + `INotificationHandler` | Sequential by default, stops on first exception |
| Large or lazy results | `IStreamRequest<T>` + `CreateStream` | Returns `IAsyncEnumerable<T>` |
| Cross-cutting | `IPipelineBehavior<,>` | Registered with `AddOpenBehavior`, order matters |
| Expected failures | `Result<T>` return type | Exceptions stay for bugs and infrastructure faults |
| Inject in endpoints | `ISender` | `IMediator` only when publishing too |
| Publish only | `IPublisher` | Narrowest dependency |
| Cross-service events | Broker + outbox | Not MediatR notifications |

## Structure

```
src/Orders/
├── Features/Orders/V1/
│   ├── CreateOrder.cs            // command, validator, handler, endpoint
│   ├── GetOrder.cs               // query, handler, endpoint
│   ├── StreamOrders.cs           // stream request
│   └── OrderPlaced.cs            // domain notification + handlers
├── Common/
│   ├── Behaviors/
│   │   ├── LoggingBehavior.cs
│   │   ├── ValidationBehavior.cs
│   │   └── TransactionBehavior.cs
│   └── Results/
│       ├── Error.cs
│       └── Result.cs
└── Program.cs
```

## Template: Command, Handler, Endpoint

One file per use case keeps the slice together. The handler orchestrates and the aggregate decides.

```csharp
public sealed record CreateOrder(string CustomerId, IReadOnlyList<OrderLineDto> Lines)
    : IRequest<Result<OrderResponse>>, ICommandMarker;

public sealed record OrderLineDto(string Sku, int Quantity, decimal UnitPrice);
public sealed record OrderResponse(Guid Id, string CustomerId, string Status);

internal sealed class CreateOrderHandler(IOrderRepository orders, TimeProvider clock)
    : IRequestHandler<CreateOrder, Result<OrderResponse>>
{
    public async Task<Result<OrderResponse>> Handle(CreateOrder request, CancellationToken ct)
    {
        if (await orders.HasOpenOrderAsync(request.CustomerId, ct))
            return Error.Conflict("orders.open_exists", "Customer already has an open order.");

        var order = Order.Place(Guid.CreateVersion7(), request.CustomerId, clock.GetUtcNow());
        foreach (var line in request.Lines) order.AddLine(line.Sku, line.Quantity, line.UnitPrice);

        await orders.AddAsync(order, ct);

        return new OrderResponse(order.Id, order.CustomerId, order.Status.ToString());
    }
}

public sealed class CreateOrderEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapPost("/orders", async Task<Results<Created<OrderResponse>, ValidationProblem, Conflict<ProblemDetails>>> (
            CreateOrder command, ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(command, ct);

            return result.IsSuccess
                ? TypedResults.Created($"/orders/{result.Value.Id}", result.Value)
                : result.Error.ToHttpResult();
        });
}

public sealed record GetOrder(Guid Id) : IRequest<Result<OrderResponse>>;

internal sealed class GetOrderHandler(OrdersReadDbContext db) : IRequestHandler<GetOrder, Result<OrderResponse>>
{
    public async Task<Result<OrderResponse>> Handle(GetOrder request, CancellationToken ct) =>
        await db.Orders.AsNoTracking()
            .Where(o => o.Id == request.Id)
            .Select(o => new OrderResponse(o.Id, o.CustomerId, o.Status.ToString()))
            .FirstOrDefaultAsync(ct) is { } dto
            ? dto
            : Error.NotFound("orders.not_found", $"Order {request.Id} was not found.");
}
```

Queries read straight from a read-optimized `DbContext` with `AsNoTracking` and projection. They do not need to load aggregates. See [repository](../../dotnet-software-architecture/references/repository.md).

## Template: Registration

```csharp
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<CreateOrder>();

    // First registered is outermost.
    cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
    cfg.AddOpenBehavior(typeof(TransactionBehavior<,>));

    // cfg.LicenseKey = builder.Configuration["MediatR:LicenseKey"]; // 13+ only, see Licensing
});
```

Behaviors run outside-in on the way to the handler and inside-out on the way back. Logging first captures validation failures. Validation before the transaction avoids opening a transaction for invalid input.

## Template: Pipeline Behaviors

### Logging behavior

Logging is a pipeline concern. Handlers, validators, and endpoints do not inject `ILogger` to say "handled" or "failed", and there is no per-feature log class. One outermost `LoggingBehavior<TRequest, TResponse>` records every use case, so a new handler is logged the moment it is registered.

Because the behavior is outermost, it times the whole pipeline and sees the `Result` that the inner behaviors and the handler produce. That is why it constrains `TResponse : IResultOutcome` (see the Result pattern below): expected failures are logged by error code and type at `Information` or `Warning`, and only faults and exceptions are logged at `Error`. It logs the request name, never the payload.

The canonical implementation (scope, `[LoggerMessage]` methods, slow threshold, cancellation handling, test) is in [cqrs: Pipeline behaviors](../../dotnet-software-architecture/references/cqrs.md#pipeline-behaviors). Use that one rather than writing a second variant. General logging rules are in [logging](logging.md).

On MediatR 12.x the delegate takes no arguments: call `next()`. Newer versions pass a token: call `next(ct)`. Match the installed version.

### Validation behavior returning a Result

Constrain the response type to a factory interface so the behavior can build a failed `Result<T>` without reflection.

```csharp
public interface IResultFactory<TSelf> where TSelf : IResultFactory<TSelf>
{
    static abstract TSelf Fail(Error error);
}

public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
    where TResponse : IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        if (!validators.Any()) return await next(ct);

        var context = new ValidationContext<TRequest>(request);
        var results = await Task.WhenAll(validators.Select(v => v.ValidateAsync(context, ct)));
        var failures = results.SelectMany(r => r.Errors).Where(f => f is not null).ToList();

        return failures.Count == 0
            ? await next(ct)
            : TResponse.Fail(Error.Validation(failures.ToDictionary(f => f.PropertyName, f => f.ErrorMessage, StringComparer.Ordinal)));
    }
}
```

If a request type does not return a `Result`, the constraint prevents the behavior from closing over it. Either make all requests return `Result`, or use the exception-throwing variant described in [fluent-validation](fluent-validation.md).

### Transaction behavior (commands only)

Apply it only to commands through a marker interface. Queries must not open transactions.

```csharp
public interface ICommandMarker;

public sealed class TransactionBehavior<TRequest, TResponse>(AppDbContext db)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : ICommandMarker
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var response = await next(ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return response;
        });
    }
}
```

The execution strategy wraps the whole unit so a retry replays the handler. Handlers must therefore be idempotent. Do not call `SaveChanges` inside repositories when this behavior commits. When using an outbox, the outbox write must share this transaction.

## Template: Notifications

Use notifications for in-process reactions that belong to the same service and the same transaction scope, such as updating a read model or sending an in-app message.

```csharp
public sealed record OrderPlaced(Guid OrderId, string CustomerId) : INotification;

internal sealed class ReserveInventoryOnOrderPlaced(IInventory inventory) : INotificationHandler<OrderPlaced>
{
    public Task Handle(OrderPlaced notification, CancellationToken ct) =>
        inventory.ReserveForOrderAsync(notification.OrderId, ct);
}

// Publishing
await publisher.Publish(new OrderPlaced(order.Id, order.CustomerId), ct);
```

By default handlers run sequentially and the first exception stops the rest. To run them concurrently set `cfg.NotificationPublisherType = typeof(TaskWhenAllPublisher)`, and accept that one failure no longer prevents the others from running. A notification handler is not a reliable queue: if the process dies mid-publish, nothing retries. Use an outbox for anything that must happen.

## Template: Streaming

```csharp
public sealed record StreamOrders(string CustomerId) : IStreamRequest<OrderResponse>;

internal sealed class StreamOrdersHandler(OrdersReadDbContext db) : IStreamRequestHandler<StreamOrders, OrderResponse>
{
    public async IAsyncEnumerable<OrderResponse> Handle(
        StreamOrders request, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var o in db.Orders.AsNoTracking()
                           .Where(o => o.CustomerId == request.CustomerId)
                           .Select(o => new OrderResponse(o.Id, o.CustomerId, o.Status.ToString()))
                           .AsAsyncEnumerable().WithCancellation(ct))
        {
            yield return o;
        }
    }
}

app.MapGet("/customers/{id}/orders/stream", (string id, ISender sender, CancellationToken ct) =>
    sender.CreateStream(new StreamOrders(id), ct));
```

Minimal APIs serialize `IAsyncEnumerable<T>` incrementally. Stream behaviors use `IStreamPipelineBehavior` and `AddOpenStreamBehavior`.

## Template: Result Pattern

Expected business outcomes (not found, conflict, validation) are values, not exceptions. Exceptions are costly and make the control flow of a handler invisible to its callers.

```csharp
public enum ErrorType { Validation, NotFound, Conflict, Failure }

public sealed record Error(string Code, string Description, ErrorType Type, IReadOnlyDictionary<string, string>? Fields = null)
{
    public static Error NotFound(string code, string description) => new(code, description, ErrorType.NotFound);
    public static Error Conflict(string code, string description) => new(code, description, ErrorType.Conflict);
    public static Error Validation(IReadOnlyDictionary<string, string> fields) =>
        new("validation", "One or more validation errors occurred.", ErrorType.Validation, fields);
}

public interface IResultOutcome
{
    bool IsSuccess { get; }
    Error? ErrorOrNull { get; }
}

public sealed class Result<T> : IResultFactory<Result<T>>, IResultOutcome
{
    private readonly T? _value;
    private readonly Error? _error;

    private Result(T value) => _value = value;
    private Result(Error error) => _error = error;

    public bool IsSuccess => _error is null;
    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("Result has no value.");
    public Error Error => _error ?? throw new InvalidOperationException("Result has no error.");
    public Error? ErrorOrNull => _error;

    public static Result<T> Fail(Error error) => new(error);
    public static implicit operator Result<T>(T value) => new(value);
    public static implicit operator Result<T>(Error error) => new(error);
}

public static class ErrorHttpMapping
{
    public static Results<Created<OrderResponse>, ValidationProblem, Conflict<ProblemDetails>> ToHttpResult(this Error error) =>
        error.Type switch
        {
            ErrorType.Validation => TypedResults.ValidationProblem(
                error.Fields!.ToDictionary(f => f.Key, f => new[] { f.Value })),
            ErrorType.Conflict => TypedResults.Conflict(new ProblemDetails { Title = error.Code, Detail = error.Description }),
            _ => throw new InvalidOperationException($"Unmapped error type {error.Type}.")
        };
}
```

Keep one mapping function per endpoint shape, or return `ProblemHttpResult` for the failure branch so the union stays small. See [problem-details](problem-details.md).

## Licensing and Alternatives

Licensing facts, as stated by the publisher (Lucky Penny Software, Jimmy Bogard):

- MediatR 12.5.0 is the last Apache 2.0 release. Versions 13.0.0 and later are dual-licensed under the Reciprocal Public License 1.5 or a commercial license. Older versions stay under their original license.
- A free Community edition covers companies and individuals under USD 5 million gross annual revenue, non-profits under the same budget, educational use, and non-production environments. You must still register for a key (used for auditing).
- Paid tiers are by team size: Standard (1 to 10 developers), Professional (11 to 50), Enterprise (unlimited).
- Enforcement is log-only: a missing, invalid or expired key writes warnings under the `LuckyPennySoftware.MediatR.License` category but does not change runtime behavior. No license is required for development, CI, staging or other non-production environments.
- Set the key with `cfg.LicenseKey` in `AddMediatR`, or the `MEDIATR_LICENSE_KEY` environment variable. Do not embed the key in client-side apps (Blazor WASM, MAUI, WPF).

Treat the thresholds and tiers as a snapshot, and read the current terms at luckypennysoftware.com before deciding. This skill is not legal advice.

| Option | License | Notes |
| --- | --- | --- |
| Stay on MediatR 12.5.x | Apache 2.0 | No new features or security updates from the maintainer |
| MediatR 13+ Community | Free under the revenue cap | Key required, log warning if absent |
| Wolverine | MIT | Handlers by convention, source-generated, durable outbox, sagas. Larger mental model |
| `martinothamar/Mediator` | MIT | Source-generated, MediatR-like API, low allocations, AOT friendly |
| Immediate.Handlers | MIT | Minimal, source-generated handlers |
| Plain handler classes + endpoint filters | None | Fewest moving parts for simple services |

Migration tip: keep request and handler types unchanged, hide the mediator behind your own `ISender`-style interface only if you expect to switch, and replace behaviors with endpoint filters or the replacement library's middleware.

## Testing

Test handlers as plain classes, and test behaviors and wiring with a real container.

```csharp
public sealed class CreateOrderHandlerTests
{
    private readonly FakeOrderRepository _orders = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task NewCustomer_CreatesOrder()
    {
        var handler = new CreateOrderHandler(_orders, _clock);

        var result = await handler.Handle(new CreateOrder("cust-1", [new("SKU-1", 2, 9.99m)]), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Single(_orders.Added);
        Assert.Equal("cust-1", result.Value.CustomerId);
    }

    [Fact]
    public async Task OpenOrderExists_ReturnsConflict()
    {
        _orders.OpenOrderCustomers.Add("cust-1");
        var handler = new CreateOrderHandler(_orders, _clock);

        var result = await handler.Handle(new CreateOrder("cust-1", [new("SKU-1", 1, 5m)]), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Empty(_orders.Added);
    }
}

public sealed class PipelineTests
{
    [Fact]
    public async Task InvalidCommand_IsRejectedByValidationBehavior_BeforeHandler()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IOrderRepository, FakeOrderRepository>();
        services.AddValidatorsFromAssemblyContaining<CreateOrderValidator>();
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblyContaining<CreateOrder>();
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        await using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<ISender>()
            .Send(new CreateOrder("", []), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Empty(((FakeOrderRepository)provider.GetRequiredService<IOrderRepository>()).Added);
    }

    [Fact]
    public void EveryRequest_HasExactlyOneHandler()
    {
        var assembly = typeof(CreateOrder).Assembly;
        var requestTypes = assembly.GetTypes().Where(t => !t.IsAbstract &&
            t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>)));

        foreach (var request in requestTypes)
        {
            var handlerCount = assembly.GetTypes().Count(h => h.GetInterfaces().Any(i =>
                i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>) &&
                i.GetGenericArguments()[0] == request));

            Assert.True(handlerCount == 1, $"{request.Name} has {handlerCount} handlers.");
        }
    }
}
```

Endpoint level tests belong in `WebApplicationFactory`. See [integration-testing](../../dotnet-testing/references/integration-testing.md) and [unit-testing](../../dotnet-testing/references/unit-testing.md). `FakeOrderRepository` is a small in-memory `IOrderRepository` that records `Added`.

## Critical Rules

1. A request has exactly one handler, because `Send` fails when there are zero or several.
2. Handlers orchestrate, aggregates decide, so business rules stay testable without MediatR.
3. Pass `CancellationToken` through `Handle`, `next` and every awaited call, so aborted requests stop work.
4. Register behaviors in a deliberate order (logging, validation, transaction), because the order is the execution order.
5. Apply transaction behavior only to commands through a marker interface, so queries stay cheap and read-only.
6. Return `Result<T>` for expected outcomes and throw only for bugs and faults, so callers see failure paths in the type.
7. Use `INotification` only inside one service. Use a broker with an outbox for cross-service events, because notifications are not durable.
8. Inject `ISender` or `IPublisher` rather than `IMediator`, so the dependency reflects the intent.
9. Decide on licensing before upgrading to 13+, because the package change is a legal choice, not only a version bump.
10. Do not log or echo whole requests, because they may contain secrets and personal data.
11. Log use cases in one `LoggingBehavior` that reads the `Result`. Handlers do not inject `ILogger` for start, end, or failure lines, and there is no per-feature log class.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: Handler sends another command (hidden coupling, nested transactions)
await mediator.Send(new ReserveSeats(command.FlightId, command.Seats), ct);

// ✅ CORRECT: Share a domain service, or raise a notification for a true side effect
await seatAllocator.ReserveAsync(order, ct);

// ❌ WRONG: Blocking on Send
var order = mediator.Send(new GetOrder(id)).Result;

// ✅ CORRECT: Await with the request token
var order = await sender.Send(new GetOrder(id), ct);

// ❌ WRONG: In-process notification used to tell another service
await mediator.Publish(new SeatReservedIntegrationEvent(id), ct);

// ✅ CORRECT: Publish through the broker with the outbox in the same transaction
await bus.PublishAsync(new SeatReserved(id));

// ❌ WRONG: MediatR for trivial CRUD that adds no behavior
public sealed record GetCountryName(string Code) : IRequest<string>;

// ✅ CORRECT: Call a service, or an endpoint filter, when no pipeline value is needed
app.MapGet("/countries/{code}", (string code, ICountryLookup lookup) => lookup.NameOf(code));

// ❌ WRONG: Business logic in a behavior
if (request is CreateOrder c && c.Lines.Sum(l => l.Quantity) > 100) throw new InvalidOperationException();

// ✅ CORRECT: Behaviors do cross-cutting work only, rules live in the aggregate
order.AddLine(line.Sku, line.Quantity, line.UnitPrice); // aggregate enforces limits

// ❌ WRONG: Exceptions for expected outcomes
if (order is null) throw new NotFoundException(id);

// ✅ CORRECT: Return a Result the endpoint maps to 404
if (order is null) return Error.NotFound("orders.not_found", $"Order {id} was not found.");

// ❌ WRONG: Query handler with side effects
public Task<Order> Handle(GetOrder q, CancellationToken ct) { audit.Record(q.Id); /* writes */ ... }

// ✅ CORRECT: Queries only read, record audit through a behavior or an event
public Task<Result<OrderResponse>> Handle(GetOrder q, CancellationToken ct) => ReadAsync(q.Id, ct);

// ❌ WRONG: Request type shared as both HTTP DTO and domain object, handler mutates it
public sealed class CreateOrder : IRequest<Order> { public string? CustomerId { get; set; } }

// ✅ CORRECT: Immutable record request, separate response DTO
public sealed record CreateOrder(string CustomerId, IReadOnlyList<OrderLineDto> Lines) : IRequest<Result<OrderResponse>>;
```

---

## Agent Gotchas

1. Agents add MediatR to every service by reflex. Skip it when there is no pipeline behavior to share.
2. Agents upgrade to the latest MediatR without mentioning the 13+ license, and generate `AddMediatR` code with no `LicenseKey` guidance.
3. Agents write `next()` on newer versions or `next(ct)` on 12.x. Check the installed version.
4. Agents use `IMediator` everywhere. Use `ISender` or `IPublisher`.
5. Agents put EF `SaveChangesAsync` calls in every handler and a transaction behavior too, causing double commits.
6. Agents publish integration events with `mediator.Publish`. Those never leave the process.
7. Agents register two handlers for one request, or forget to register the assembly that contains the handlers.
8. Agents make a generic validation behavior throw for `Result`-returning pipelines, so callers get both exceptions and results. Choose one style.
9. Agents add `ILogger<Handler>` or a `{Feature}Log` class to every handler. Log in the `LoggingBehavior` only.

## Prerequisites

- .NET 10+ SDK
- `MediatR` (pin to 12.5.x for Apache 2.0, or 13+ after a license decision)
- `FluentValidation` for the validation behavior
- xUnit and `Microsoft.Extensions.TimeProvider.Testing` for tests

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Lucky Penny Software, Licensing FAQ (luckypennysoftware.com/faq) and MediatR "License key configuration" docs (docs.mediatr.io)
- Jimmy Bogard, "AutoMapper and MediatR Commercial Editions Launch Today" (jimmybogard.com)
- Milan Jovanovic, "MediatR and MassTransit Going Commercial: What This Means for You" and MediatR pipeline behavior articles (milanjovanovic.tech)
- Mukesh Murugan, "CQRS Without MediatR" and validation-with-pipeline-behavior (codewithmukesh.com)
- Jeremy D. Miller, "Wolverine for MediatR Users" (jeremydmiller.com)
- Coding Droplets, "MediatR vs Wolverine vs Brighter in .NET" (2026 comparison)

Verified on 2026-12-21: `AddMediatR`, `RegisterServicesFromAssemblyContaining`, `AddOpenBehavior`, `IPipelineBehavior<,>`, and `IRequestHandler<,>` with MediatR 13.0.0 (`next(ct)`), and `IPipelineBehavior<,>` with MediatR 12.5.0 (`next()`). The MediatR 15.0.0 latest stable was checked on NuGet on 2026-12-21.

## Related Skills

- [minimal-api-endpoint](minimal-api-endpoint.md) - Endpoints that send requests
- [api-controller](api-controller.md) - Controllers that send requests
- [fluent-validation](fluent-validation.md) - Validation behavior
- [problem-details](problem-details.md) - Mapping failures to HTTP responses
- [caching](caching.md) - Caching query handlers
- [cqrs](../../dotnet-software-architecture/references/cqrs.md) - Command and query separation
- [vertical-slice-architecture](../../dotnet-software-architecture/references/vertical-slice-architecture.md) - Handler per slice
- [ddd](../../dotnet-software-architecture/references/ddd.md) - Aggregates called from handlers
- [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md) - Cross-service messaging and the outbox

## References

- [MediatR on GitHub (Lucky Penny Software)](https://github.com/LuckyPennySoftware/MediatR)
- [MediatR documentation: license key configuration](https://docs.mediatr.io/en/latest/License-Key-Configuration.html)
- [Lucky Penny Software licensing FAQ](https://luckypennysoftware.com/faq)
- [Jimmy Bogard: commercial editions launch](https://www.jimmybogard.com/automapper-and-mediatr-commercial-editions-launch-today)
- [Wolverine documentation](https://wolverinefx.net/)
- [martinothamar/Mediator](https://github.com/martinothamar/Mediator)
- [Microsoft Learn: Implement the microservice application layer using the Web API](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/microservice-application-layer-implementation-web-api)
