| Field | Value |
| --- | --- |
| name | cqrs |
| description | Command Query Responsibility Segregation for .NET 10+: command and query handlers, MediatR or plain-handler dispatch, pipeline behaviors (validation, logging, transaction, idempotency), the Result pattern with ProblemDetails mapping, EF Core and Dapper read sides, separate read models and projections, eventual consistency, pagination, query caching with HybridCache, when NOT to use CQRS, and testing. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | MediatR (12.5.x Apache 2.0 or 13+ dual license) or plain handlers, FluentValidation, Microsoft.EntityFrameworkCore, Npgsql, Dapper, Microsoft.Extensions.Caching.Hybrid, Microsoft.Extensions.Diagnostics.Testing, Testcontainers.PostgreSql |
| source | Microsoft Learn CQRS pattern, ASP.NET Core 10 exception handler diagnostics; Martin Fowler; Greg Young; meysamhadeli (booking-microservices, CQRS); Jimmy Bogard; Milan Jovanovic (MediatR pipeline behaviors, request logging with Result); Derek Comartin; Oskar Dudycz (Architecture Weekly); paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# CQRS

## Overview

CQRS (Command Query Responsibility Segregation) separates operations that **change state** (commands) from operations that **read state** (queries). Commands go through the domain model and its invariants. Queries bypass the domain model and return exactly the shape a screen or API needs. The idea comes from Bertrand Meyer's command-query separation applied at the model level, and was named by Greg Young.

CQRS is a spectrum, not a switch:

| Level | What is split | Store | Consistency |
| --- | --- | --- | --- |
| 1. Logical split | Command handlers and query handlers, different code paths | One database | Immediate |
| 2. Model split | Write model (aggregates) and read model (flat DTOs or views) | One database, read side via projection or SQL | Immediate |
| 3. Store split | Read model in its own tables, collection, or search index fed by events | Two or more stores | Eventual |
| 4. Event sourced | Write side is an event stream, read models are projections | Event store plus read stores | Eventual |

Most services need level 1 or 2 only. Moving to 3 or 4 adds infrastructure, lag, and failure modes. See [eventstore](eventstore.md) for level 4.

CQRS is also **not** the same as MediatR, messaging, or event sourcing. A mediator is one convenient dispatch mechanism. You can do CQRS with plain interfaces and dependency injection.

### Benefits

✅ Read queries project straight to DTOs with no tracking, no aggregate loading, and no mapping layer
✅ Write side stays small and protects invariants, free of presentation-driven properties
✅ Reads and writes scale and are tuned independently (indexes, replicas, caches)
✅ Each use case is one class, easy to find, test, and change
✅ Cross-cutting behavior (validation, logging, transactions) attaches in one place
✅ Natural fit with [vertical-slice-architecture](vertical-slice-architecture.md) and [event-driven-architecture](event-driven-architecture.md)

### What CQRS is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Simple CRUD with one shape for reads and writes | The split doubles the types with no gain | Plain endpoints with EF Core |
| Strict read-your-writes everywhere | Level 3+ is eventually consistent | Level 1 or 2 in one transaction |
| Cross-service transactions | CQRS does not give atomicity across stores | Outbox and sagas, see [wolverine-outbox-messaging](wolverine-outbox-messaging.md) |
| Audit history | A command log is not a durable audit trail | [audit](../../dotnet-api/references/audit.md) |
| Hiding poor domain modeling | Handlers that are transaction scripts stay transaction scripts | [ddd](ddd.md) |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| CRUD admin screens, few rules | No CQRS, plain endpoints | No benefit from the split |
| Reads return joins, aggregates, or screen-shaped data; writes enforce rules | Level 2: aggregate write side, SQL or projection read side | Read DTOs differ from aggregates |
| Heavy read traffic, simple writes | Level 2 plus read replica and query cache | Scale reads without touching writes |
| Search, reporting, or denormalized views over many aggregates | Level 3: projection into read tables or a search index | Reads must not join across write tables |
| Need full history and temporal queries | Level 4 with an event store | Events are the source of truth |
| Need cross-cutting rules per use case | Pipeline behaviors | One place for validation and transactions |
| Team dislikes mediator indirection or license | Plain handler interfaces plus decorators | CQRS without a library |
| Client must see its own write immediately | Level 1 or 2, or return the created data from a command response projection | Avoid lag |
| Different latency budgets for dashboards and checkout | Split read and write stores | Tune each independently |

## Quick Reference

| Concern | Write side | Read side |
| --- | --- | --- |
| Input | Command (intent, imperative name: `PlaceOrder`) | Query (question: `GetOrderSummary`) |
| Model | Aggregate with invariants | DTO, view, or projection table |
| Data access | EF Core with tracking, repository or `DbContext` | EF Core `AsNoTracking` + `Select`, or Dapper |
| Returns | `Result<Id>` or `Result<Unit>` | `Result<TDto>` or the DTO or `null` |
| Transaction | Yes, one per command | No |
| Validation | FluentValidation then domain rules | Parameter validation only |
| Caching | Never | `HybridCache`, tags, short TTL |
| Retry safety | Idempotency key | Naturally idempotent |
| HTTP verbs | POST, PUT, PATCH, DELETE | GET |
| Scale | Vertical, strong consistency | Horizontal, replicas, caches |

## Structure

```
src/{Service}/
├── Common/
│   ├── Cqrs/
│   │   ├── ICommand.cs                  # ICommand<T>, IQuery<T>, handler interfaces
│   │   ├── Result.cs                    # Result<T>, Error, ErrorType
│   │   └── Behaviors/
│   │       ├── ValidationBehavior.cs
│   │       ├── LoggingBehavior.cs
│   │       ├── TransactionBehavior.cs
│   │       └── IdempotencyBehavior.cs
│   └── Http/
│       └── ResultExtensions.cs          # Result -> ProblemDetails
├── Orders/
│   ├── Domain/
│   │   └── Order.cs                     # write model
│   ├── PlaceOrder/                      # command slice
│   │   ├── PlaceOrder.cs                # command + handler
│   │   ├── PlaceOrderValidator.cs
│   │   └── PlaceOrderEndpoint.cs
│   ├── GetOrderSummary/                 # query slice
│   │   ├── GetOrderSummary.cs
│   │   └── GetOrderSummaryEndpoint.cs
│   ├── SearchOrders/
│   │   └── SearchOrders.cs              # keyset pagination
│   └── Projections/
│       └── OrderSummaryProjection.cs    # event consumer for read table
└── Persistence/
    ├── AppDbContext.cs
    └── Migrations/
```

## Templates

### Abstractions

Marker interfaces separate commands from queries so behaviors can target one side. `ICommand` is also an `IRequest<Result<T>>` when MediatR is used.

```csharp
using MediatR;

namespace Orders.Common.Cqrs;

public readonly record struct Unit;

public interface ICommandMarker;   // lets behaviors target commands only

public interface ICommand<TResponse> : IRequest<Result<TResponse>>, ICommandMarker;

public interface IQuery<TResponse> : IRequest<Result<TResponse>>;

public interface ICommandHandler<TCommand, TResponse> : IRequestHandler<TCommand, Result<TResponse>>
    where TCommand : ICommand<TResponse>;

public interface IQueryHandler<TQuery, TResponse> : IRequestHandler<TQuery, Result<TResponse>>
    where TQuery : IQuery<TResponse>;
```

### Result pattern

Expected failures (validation, not found, conflict) are values, not exceptions. Exceptions stay for unexpected faults. The static abstract factory lets generic behaviors build a failed result without reflection, and `IResultOutcome` lets the logging and transaction behaviors read the outcome without knowing `T`.

```csharp
namespace Orders.Common.Cqrs;

public enum ErrorType { Failure, Validation, NotFound, Conflict, Forbidden }

public sealed record Error(string Code, string Description, ErrorType Type)
{
    public IReadOnlyDictionary<string, string[]>? Details { get; init; }

    public static Error NotFound(string code, string description) => new(code, description, ErrorType.NotFound);
    public static Error Conflict(string code, string description) => new(code, description, ErrorType.Conflict);
    public static Error Failure(string code, string description) => new(code, description, ErrorType.Failure);
    public static Error Validation(IReadOnlyDictionary<string, string[]> details) =>
        new("validation.failed", "One or more validation errors occurred.", ErrorType.Validation) { Details = details };
}

public interface IResultFactory<TSelf>
{
    static abstract TSelf Fail(Error error);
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

    public static Result<T> Success(T value) => new(value);
    public static Result<T> Fail(Error error) => new(error);

    public static implicit operator Result<T>(T value) => Success(value);
    public static implicit operator Result<T>(Error error) => Fail(error);
}
```

### Command, handler, and aggregate

The handler loads or creates the aggregate, calls a domain method, and commits once. It returns an identifier, never a read model.

```csharp
using FluentValidation;
using Orders.Common.Cqrs;

namespace Orders.PlaceOrder;

public sealed record PlaceOrder(Guid RequestId, Guid CustomerId, IReadOnlyList<PlaceOrder.Line> Lines)
    : ICommand<Guid>, IIdempotentCommand
{
    public sealed record Line(string Sku, int Quantity, decimal UnitPrice);
}

public sealed class PlaceOrderValidator : AbstractValidator<PlaceOrder>
{
    public PlaceOrderValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.CustomerId).NotEmpty();
        RuleFor(x => x.Lines).NotEmpty().Must(l => l.Count <= 100);
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.Sku).NotEmpty().MaximumLength(64);
            line.RuleFor(l => l.Quantity).InclusiveBetween(1, 1000);
            line.RuleFor(l => l.UnitPrice).GreaterThan(0);
        });
    }
}

public sealed class PlaceOrderHandler(AppDbContext db, TimeProvider clock)
    : ICommandHandler<PlaceOrder, Guid>
{
    public async Task<Result<Guid>> Handle(PlaceOrder command, CancellationToken ct)
    {
        var customerExists = await db.Customers.AnyAsync(c => c.Id == command.CustomerId, ct);
        if (!customerExists)
            return Error.NotFound("customer.not_found", $"Customer {command.CustomerId} does not exist.");

        var order = Order.Place(command.CustomerId, clock.GetUtcNow());
        foreach (var line in command.Lines)
            order.AddLine(line.Sku, line.Quantity, line.UnitPrice);

        db.Orders.Add(order);   // committed by TransactionBehavior
        return order.Id;
    }
}
```

The aggregate guards its own invariants. See [ddd](ddd.md) and [data-entity](data-entity.md).

```csharp
public sealed class Order
{
    private readonly List<OrderLine> _lines = [];

    private Order() { }   // EF Core

    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public Guid CustomerId { get; private set; }
    public OrderStatus Status { get; private set; }
    public DateTimeOffset PlacedAt { get; private set; }
    public uint Version { get; private set; }
    public IReadOnlyList<OrderLine> Lines => _lines;

    public static Order Place(Guid customerId, DateTimeOffset now) =>
        new() { CustomerId = customerId, PlacedAt = now, Status = OrderStatus.Pending };

    public void AddLine(string sku, int quantity, decimal unitPrice)
    {
        if (Status != OrderStatus.Pending) throw new DomainException("Lines can only be added to a pending order.");
        if (quantity <= 0) throw new DomainException("Quantity must be positive.");
        _lines.Add(new OrderLine(sku, quantity, unitPrice));
    }
}
```

### Query handler with EF Core projection

Project in the database. No tracking, no `Include`, no aggregate.

```csharp
using Microsoft.EntityFrameworkCore;
using Orders.Common.Cqrs;

namespace Orders.GetOrderSummary;

public sealed record GetOrderSummary(Guid OrderId) : IQuery<OrderSummary>;

public sealed record OrderSummary(Guid Id, string Status, int LineCount, decimal Total, DateTimeOffset PlacedAt);

public sealed class GetOrderSummaryHandler(AppDbContext db) : IQueryHandler<GetOrderSummary, OrderSummary>
{
    public async Task<Result<OrderSummary>> Handle(GetOrderSummary query, CancellationToken ct)
    {
        var summary = await db.Orders
            .AsNoTracking()
            .Where(o => o.Id == query.OrderId)
            .Select(o => new OrderSummary(
                o.Id,
                o.Status.ToString(),
                o.Lines.Count,
                o.Lines.Sum(l => l.Quantity * l.UnitPrice),
                o.PlacedAt))
            .SingleOrDefaultAsync(ct);

        return summary is null
            ? Error.NotFound("order.not_found", $"Order {query.OrderId} was not found.")
            : summary;
    }
}
```

### Query handler with Dapper

Use raw SQL when the query joins many tables, needs window functions, or targets a read replica. Always parameterize. Register a separate `NpgsqlDataSource` for the replica if you have one.

```csharp
using Dapper;
using Npgsql;

namespace Orders.GetCustomerOrders;

public sealed record GetCustomerOrders(Guid CustomerId, int Take) : IQuery<IReadOnlyList<CustomerOrderRow>>;

public sealed record CustomerOrderRow(Guid OrderId, string Status, decimal Total, DateTimeOffset PlacedAt);

public sealed class GetCustomerOrdersHandler([FromKeyedServices("read")] NpgsqlDataSource readDb)
    : IQueryHandler<GetCustomerOrders, IReadOnlyList<CustomerOrderRow>>
{
    private const string Sql = """
        SELECT o.id AS OrderId, o.status AS Status,
               COALESCE(SUM(l.quantity * l.unit_price), 0) AS Total,
               o.placed_at AS PlacedAt
        FROM orders o
        LEFT JOIN order_lines l ON l.order_id = o.id
        WHERE o.customer_id = @CustomerId
        GROUP BY o.id
        ORDER BY o.placed_at DESC
        LIMIT @Take
        """;

    public async Task<Result<IReadOnlyList<CustomerOrderRow>>> Handle(GetCustomerOrders query, CancellationToken ct)
    {
        await using var connection = await readDb.OpenConnectionAsync(ct);
        var rows = await connection.QueryAsync<CustomerOrderRow>(
            new CommandDefinition(Sql, new { query.CustomerId, Take = Math.Clamp(query.Take, 1, 100) }, cancellationToken: ct));
        return rows.ToList();
    }
}
```

```csharp
builder.Services.AddNpgsqlDataSource(builder.Configuration.GetConnectionString("Write")!);
builder.Services.AddKeyedSingleton("read",
    (_, _) => NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("Read")!));
```

### Mapping Result to HTTP

One extension turns the Result into `ProblemDetails` so endpoints stay one line. See [problem-details](../../dotnet-api/references/problem-details.md) and [minimal-api-endpoint](../../dotnet-api/references/minimal-api-endpoint.md).

```csharp
using Microsoft.AspNetCore.Http.HttpResults;
using Orders.Common.Cqrs;

namespace Orders.Common.Http;

public static class ResultExtensions
{
    public static IResult ToProblem(this Error error) => error.Type switch
    {
        ErrorType.Validation => TypedResults.ValidationProblem(
            error.Details?.ToDictionary(k => k.Key, k => k.Value) ?? [],
            title: error.Description),
        ErrorType.NotFound => TypedResults.Problem(error.Description, statusCode: StatusCodes.Status404NotFound,
            title: "Not found", extensions: new Dictionary<string, object?> { ["code"] = error.Code }),
        ErrorType.Conflict => TypedResults.Problem(error.Description, statusCode: StatusCodes.Status409Conflict,
            title: "Conflict", extensions: new Dictionary<string, object?> { ["code"] = error.Code }),
        ErrorType.Forbidden => TypedResults.Problem(error.Description, statusCode: StatusCodes.Status403Forbidden,
            title: "Forbidden"),
        _ => TypedResults.Problem(error.Description, statusCode: StatusCodes.Status500InternalServerError,
            title: "Unexpected error")
    };

    public static IResult Match<T>(this Result<T> result, Func<T, IResult> onSuccess) =>
        result.IsSuccess ? onSuccess(result.Value) : result.Error.ToProblem();
}
```

### Endpoints

The command endpoint returns 201 with `Location`. The query endpoint returns the DTO. Both are thin.

```csharp
using MediatR;

namespace Orders.PlaceOrder;

public static class PlaceOrderEndpoint
{
    public sealed record Body(Guid CustomerId, IReadOnlyList<PlaceOrder.Line> Lines);

    public static RouteGroupBuilder MapPlaceOrder(this RouteGroupBuilder group)
    {
        group.MapPost("/", async (
            Body body,
            [FromHeader(Name = "Idempotency-Key")] Guid idempotencyKey,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new PlaceOrder(idempotencyKey, body.CustomerId, body.Lines), ct);
            return result.Match(id => TypedResults.Created($"/orders/{id}", new { id }));
        })
        .WithName("PlaceOrder")
        .Produces(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);
        return group;
    }
}

public static class GetOrderSummaryEndpoint
{
    public static RouteGroupBuilder MapGetOrderSummary(this RouteGroupBuilder group)
    {
        group.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetOrderSummary.GetOrderSummary(id), ct)).Match(TypedResults.Ok))
            .WithName("GetOrderSummary")
            .Produces<GetOrderSummary.OrderSummary>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        return group;
    }
}
```

### Pipeline behaviors

Order matters: logging (outermost), validation, idempotency, transaction (innermost). Behaviors apply only to commands by constraining on `ICommand<>` or on the marker interface. See [mediatr](../../dotnet-api/references/mediatr.md) for registration and the licensing note.

Logging is a pipeline concern, not a handler concern. Handlers, validators, and endpoints do not inject `ILogger` to say "started" or "finished", and there are no per-feature log classes. `LoggingBehavior` is the single place that records every use case, so a new handler is logged the moment it is registered.

```csharp
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<Program>();
    cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
    cfg.AddOpenBehavior(typeof(IdempotencyBehavior<,>));
    cfg.AddOpenBehavior(typeof(TransactionBehavior<,>));
});
builder.Services.AddValidatorsFromAssemblyContaining<Program>(includeInternalTypes: true);
```

**Validation behavior.** Runs every validator, merges failures, short-circuits with a failed Result.

```csharp
using FluentValidation;
using MediatR;

namespace Orders.Common.Cqrs.Behaviors;

public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
    where TResponse : IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        if (!validators.Any()) return await next(ct);

        var context = new ValidationContext<TRequest>(request);
        var failures = (await Task.WhenAll(validators.Select(v => v.ValidateAsync(context, ct))))
            .SelectMany(r => r.Errors)
            .Where(f => f is not null)
            .ToList();

        if (failures.Count == 0) return await next(ct);

        var details = failures
            .GroupBy(f => f.PropertyName)
            .ToDictionary(g => g.Key, g => g.Select(f => f.ErrorMessage).Distinct().ToArray());
        return TResponse.Fail(Error.Validation(details));
    }
}
```

**Logging behavior.** It is outermost, so it times the whole pipeline (validation, idempotency, transaction, handler) and sees every outcome. Three outcomes, three different log shapes:

| Outcome | Level | What is logged |
| --- | --- | --- |
| Success | `Information` (`Warning` when slower than the threshold) | Request name, elapsed ms |
| Expected failure (`Result` with an `Error`) | By `ErrorType`: `Information` for validation and not-found, `Warning` for conflict and forbidden, `Error` for `Failure` | Request name, error code, error type, elapsed ms |
| Exception | `Error` with the exception | Request name, elapsed ms; the exception is rethrown |
| Caller cancelled | `Debug` | Request name, elapsed ms; not a fault |

Rules the behavior follows: it opens a scope (`UseCase`, `UseCaseKind`) so every log line written deeper in the call (EF Core, `HttpClient`, domain services) carries the use case; it logs the error **code**, never the description or the payload (both can hold PII); it uses `[LoggerMessage]` once, in this class, not per feature. The correlation and trace IDs come from the ambient `Activity`, so the behavior does not set them. See [logging](../../dotnet-api/references/logging.md).

```csharp
using MediatR;

namespace Orders.Common.Cqrs.Behaviors;

public sealed partial class LoggingBehavior<TRequest, TResponse>
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
    where TResponse : IResultOutcome
{
    private static readonly string UseCase = typeof(TRequest).Name;
    private static readonly string UseCaseKind = typeof(ICommandMarker).IsAssignableFrom(typeof(TRequest)) ? "Command" : "Query";
    private static readonly TimeSpan SlowThreshold = TimeSpan.FromSeconds(2);

    private readonly ILogger _logger;
    private readonly TimeProvider _clock;

    public LoggingBehavior(ILogger<LoggingBehavior<TRequest, TResponse>> logger, TimeProvider clock)
    {
        _logger = logger;
        _clock = clock;
    }

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        using var scope = _logger.BeginScope(new Dictionary<string, object>
        {
            ["UseCase"] = UseCase,
            ["UseCaseKind"] = UseCaseKind
        });

        var start = _clock.GetTimestamp();
        try
        {
            var response = await next(ct);
            var elapsed = _clock.GetElapsedTime(start);

            if (response.ErrorOrNull is { } error)
                Rejected(LevelFor(error.Type), UseCase, error.Code, error.Type, elapsed.TotalMilliseconds);
            else if (elapsed > SlowThreshold)
                Slow(UseCase, elapsed.TotalMilliseconds);
            else
                Completed(UseCase, elapsed.TotalMilliseconds);

            return response;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Cancelled(UseCase, _clock.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
        catch (Exception ex)
        {
            Faulted(ex, UseCase, _clock.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }

    private static LogLevel LevelFor(ErrorType type) => type switch
    {
        ErrorType.Validation or ErrorType.NotFound => LogLevel.Information,
        ErrorType.Conflict or ErrorType.Forbidden => LogLevel.Warning,
        _ => LogLevel.Error
    };

    [LoggerMessage(EventId = 1000, Level = LogLevel.Information, Message = "{Request} completed in {ElapsedMs:N0} ms")]
    private partial void Completed(string request, double elapsedMs);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Warning, Message = "{Request} completed slowly in {ElapsedMs:N0} ms")]
    private partial void Slow(string request, double elapsedMs);

    [LoggerMessage(EventId = 1002, Message = "{Request} rejected with {ErrorCode} ({ErrorType}) in {ElapsedMs:N0} ms")]
    private partial void Rejected(LogLevel level, string request, string errorCode, ErrorType errorType, double elapsedMs);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Error, Message = "{Request} failed after {ElapsedMs:N0} ms")]
    private partial void Faulted(Exception exception, string request, double elapsedMs);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Debug, Message = "{Request} cancelled after {ElapsedMs:N0} ms")]
    private partial void Cancelled(string request, double elapsedMs);
}
```

Scopes appear only when the provider includes them (`IncludeScopes = true` on the console and OpenTelemetry log providers).

**One log per fault.** The behavior logs the exception and rethrows. The global `IExceptionHandler` then writes the `ProblemDetails` response and returns `true`; since .NET 10 the exception handler middleware does not log a second `UnhandledException` entry when `TryHandleAsync` returns `true` (`ExceptionHandlerOptions.SuppressDiagnosticsCallback` controls this). On .NET 8 and 9 set the `Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware` category to `None` to avoid the duplicate. Do not log the same exception again in the handler or in a `catch` block.

**Transaction behavior.** Commands only. Commit when the handler succeeds, skip the commit when the Result is a failure. Use the execution strategy so transient faults retry the whole unit.

```csharp
using MediatR;
using Microsoft.EntityFrameworkCore;

public sealed class TransactionBehavior<TRequest, TResponse>(AppDbContext db)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : ICommandMarker
    where TResponse : IResultFactory<TResponse>, IResultOutcome
{
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var response = await next(ct);
            if (!response.IsSuccess) return response;

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return response;
        });
}
```

`ICommand<T>` inherits `ICommandMarker` and `Result<T>` implements `IResultOutcome` (both shown above), so the constraints hold without extra interfaces.

### Idempotent commands

Clients and brokers retry. A command with a side effect must tolerate duplicates. Store the request id in a table with a unique key **in the same transaction** as the change. A second attempt hits the unique constraint and returns the earlier outcome instead of repeating the work.

```csharp
using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

public interface IIdempotentCommand { Guid RequestId { get; } }

public sealed class ProcessedRequest
{
    public Guid RequestId { get; init; }
    public string RequestType { get; init; } = "";
    public DateTimeOffset ProcessedAt { get; init; }
}

public sealed class IdempotencyBehavior<TRequest, TResponse>(AppDbContext db, TimeProvider clock)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IIdempotentCommand
    where TResponse : IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        db.Set<ProcessedRequest>().Add(new ProcessedRequest
        {
            RequestId = request.RequestId,
            RequestType = typeof(TRequest).Name,
            ProcessedAt = clock.GetUtcNow()
        });

        try
        {
            var response = await next(ct);   // TransactionBehavior saves the marker together with the change
            return response;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return TResponse.Fail(Error.Conflict("request.duplicate", "This request was already processed."));
        }
    }
}
```

Return 409 on a duplicate, or look up the stored response and replay it. Replay is friendlier for retrying clients; it needs the original result persisted with the key. Purge old keys with a scheduled job.

### Separate read model and projection

Level 3: a denormalized table updated from integration events. The write side publishes through an outbox; the consumer upserts the read row. The upsert is idempotent and ignores stale versions, so redelivery and reordering are safe. See [wolverine-outbox-messaging](wolverine-outbox-messaging.md) and [masstransit-outbox-messaging](masstransit-outbox-messaging.md).

```csharp
public sealed class OrderSummaryReadModel
{
    public Guid OrderId { get; set; }
    public string Status { get; set; } = "";
    public int LineCount { get; set; }
    public decimal Total { get; set; }
    public long Version { get; set; }          // event stream version or monotonically increasing number
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed record OrderPlacedEvent(Guid OrderId, int LineCount, decimal Total, long Version, DateTimeOffset OccurredAt);

public sealed class OrderSummaryProjection(NpgsqlDataSource db)
{
    private const string Upsert = """
        INSERT INTO order_summaries (order_id, status, line_count, total, version, updated_at)
        VALUES (@OrderId, 'Placed', @LineCount, @Total, @Version, @OccurredAt)
        ON CONFLICT (order_id) DO UPDATE
           SET status = EXCLUDED.status, line_count = EXCLUDED.line_count, total = EXCLUDED.total,
               version = EXCLUDED.version, updated_at = EXCLUDED.updated_at
         WHERE order_summaries.version < EXCLUDED.version
        """;

    public async Task Handle(OrderPlacedEvent evt, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(Upsert, evt, cancellationToken: ct));
    }
}
```

Rules for projections:

- ✅ Idempotent: applying the same event twice gives the same row
- ✅ Order tolerant: compare the version, drop older events
- ✅ Rebuildable: keep a way to truncate and replay from the source of truth
- ✅ One writer per read table, no business rules inside
- ❌ Never read the write model from the projection to "fix" data; replay events instead

### Living with eventual consistency

At level 3 the read side lags. Design the contract, do not hide it.

| Technique | How | When |
| --- | --- | --- |
| Return the id, client navigates | `201 Created` with `Location`; the GET may return 404 briefly | Default |
| Accepted and poll | `202 Accepted` with a status URL | Long-running commands |
| Minimum version | Command returns `version`; the query takes `?minVersion=` and answers 404 with `Retry-After` until the projection catches up | Read-your-writes needed |
| Optimistic UI | Client shows its own change until the next fetch | Interactive apps |
| Read from the write store for that one query | Handler reads the aggregate table directly | Rare, critical screens |

```csharp
public sealed record GetOrderSummary(Guid OrderId, long MinVersion = 0) : IQuery<OrderSummaryDto>;

public async Task<Result<OrderSummaryDto>> Handle(GetOrderSummary query, CancellationToken ct)
{
    var row = await db.OrderSummaries.AsNoTracking()
        .Where(o => o.OrderId == query.OrderId)
        .Select(o => new OrderSummaryDto(o.OrderId, o.Status, o.LineCount, o.Total, o.Version))
        .SingleOrDefaultAsync(ct);

    if (row is null || row.Version < query.MinVersion)
        return Error.NotFound("order.not_ready", "The order is not available yet. Retry shortly.");

    return row;
}
```

Monitor projection lag (event timestamp versus `updated_at`) as a metric and alert on it. See [open-telemetry](../../dotnet-api/references/open-telemetry.md).

### Pagination

**Offset** is simple and fine for small, stable data. It slows down on deep pages and skips or repeats rows when data changes.

**Keyset (seek)** stays fast at any depth and is stable under inserts. It needs a deterministic total order, so include a unique tiebreaker. Page sizes are clamped on the server.

```csharp
public sealed record SearchOrders(string? Cursor, int PageSize = 20) : IQuery<Page<OrderListItem>>;

public sealed record OrderListItem(Guid Id, string Status, decimal Total, DateTimeOffset PlacedAt);
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

public sealed class SearchOrdersHandler(NpgsqlDataSource db) : IQueryHandler<SearchOrders, Page<OrderListItem>>
{
    public async Task<Result<Page<OrderListItem>>> Handle(SearchOrders query, CancellationToken ct)
    {
        var size = Math.Clamp(query.PageSize, 1, 100);
        (DateTimeOffset At, Guid Id)? after = Cursor.TryDecode(query.Cursor);

        const string sql = """
            SELECT order_id AS Id, status AS Status, total AS Total, placed_at AS PlacedAt
            FROM order_summaries
            WHERE @HasCursor = false OR (placed_at, order_id) < (@AfterAt, @AfterId)
            ORDER BY placed_at DESC, order_id DESC
            LIMIT @Limit
            """;

        await using var connection = await db.OpenConnectionAsync(ct);
        var rows = (await connection.QueryAsync<OrderListItem>(new CommandDefinition(sql, new
        {
            HasCursor = after is not null,
            AfterAt = after?.At ?? DateTimeOffset.MaxValue,
            AfterId = after?.Id ?? Guid.Empty,
            Limit = size + 1
        }, cancellationToken: ct))).ToList();

        var hasMore = rows.Count > size;
        var items = hasMore ? rows[..size] : rows;
        return new Page<OrderListItem>(items, hasMore ? Cursor.Encode(items[^1].PlacedAt, items[^1].Id) : null);
    }
}

internal static class Cursor
{
    public static string Encode(DateTimeOffset at, Guid id) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{at.UtcTicks}:{id}"));

    public static (DateTimeOffset, Guid)? TryDecode(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor)) return null;
        try
        {
            var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split(':');
            return (new DateTimeOffset(long.Parse(parts[0]), TimeSpan.Zero), Guid.Parse(parts[1]));
        }
        catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or OverflowException)
        {
            return null;   // treat a tampered cursor as the first page
        }
    }
}
```

Fetch `size + 1` rows to know if another page exists without a `COUNT(*)`. Add an index on `(placed_at DESC, order_id DESC)`. See [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md).

### Caching queries

Cache on the read side only, with `HybridCache` (local L1 plus distributed L2, stampede protection). Tag entries so a projection or command can invalidate a group. Never cache per-user data under a shared key. See [caching](../../dotnet-api/references/caching.md).

Cache the **DTO inside the query handler**, not the `Result<T>`. A `Result<T>` has no public constructor and is not serializer-friendly, which a distributed L2 cache needs, and failures must not be cached. This is also why there is no generic `CachingBehavior` here. Logging, validation, and transactions are the same for every request, so they are behaviors. A cache key, tags, and TTL are specific to each query, so they stay with the query.

```csharp
using Microsoft.Extensions.Caching.Hybrid;

public sealed class GetOrderSummaryHandler(AppDbContext db, HybridCache cache)
    : IQueryHandler<GetOrderSummary, OrderSummary>
{
    private static readonly HybridCacheEntryOptions Options = new()
    {
        Expiration = TimeSpan.FromMinutes(2),
        LocalCacheExpiration = TimeSpan.FromSeconds(30)
    };

    public async Task<Result<OrderSummary>> Handle(GetOrderSummary query, CancellationToken ct)
    {
        var summary = await cache.GetOrCreateAsync(
            $"orders:summary:{query.OrderId}",
            async token => await db.OrderSummaries.AsNoTracking()
                .Where(o => o.OrderId == query.OrderId)
                .Select(o => new OrderSummary(o.OrderId, o.Status, o.LineCount, o.Total))
                .SingleOrDefaultAsync(token),            // null is cached briefly; keep the TTL short
            Options,
            tags: ["orders", $"order:{query.OrderId}"],
            cancellationToken: ct);

        return summary is null ? Error.NotFound("order.not_found", "Order not found.") : summary;
    }
}

// Invalidate from the projection after it applies a change
await cache.RemoveByTagAsync($"order:{evt.OrderId}", ct);
```

Short TTL plus tag invalidation keeps staleness bounded. A cache in front of an already eventually consistent read model compounds lag, so choose both TTLs together.

### Commands and queries without MediatR

Direct handler injection avoids the mediator and its license decision. Cross-cutting behavior moves to decorators.

```csharp
public interface ICommandHandler<in TCommand, TResponse> where TCommand : ICommand<TResponse>
{
    Task<Result<TResponse>> Handle(TCommand command, CancellationToken ct);
}

public sealed class ValidationDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    IEnumerable<IValidator<TCommand>> validators)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    public async Task<Result<TResponse>> Handle(TCommand command, CancellationToken ct)
    {
        var failures = (await Task.WhenAll(validators.Select(v => v.ValidateAsync(command, ct))))
            .SelectMany(r => r.Errors).ToList();
        if (failures.Count == 0) return await inner.Handle(command, ct);

        return Error.Validation(failures.GroupBy(f => f.PropertyName)
            .ToDictionary(g => g.Key, g => g.Select(f => f.ErrorMessage).ToArray()));
    }
}

// Scrutor registers handlers by convention and decorates them
builder.Services.Scan(s => s.FromAssemblyOf<Program>()
    .AddClasses(c => c.AssignableTo(typeof(ICommandHandler<,>)), publicOnly: false)
    .AsImplementedInterfaces().WithScopedLifetime());
builder.Services.Decorate(typeof(ICommandHandler<,>), typeof(ValidationDecorator<,>));
builder.Services.Decorate(typeof(ICommandHandler<,>), typeof(LoggingDecorator<,>));   // registered last = outermost
```

`LoggingDecorator<TCommand, TResponse>` has the same body as `LoggingBehavior` above (scope, timing, `Result` outcome to level mapping, rethrow), with `inner.Handle(command, ct)` in place of `next(ct)`. Same rule: the handlers themselves never log the start or end of a use case. Scrutor applies decorators in registration order, so the last `Decorate` call is the outermost.

The endpoint then takes `ICommandHandler<PlaceOrder, Guid>` as a parameter. The trade-off is explicit wiring in exchange for no runtime request resolution and no extra dependency.

## Testing

### Command handler unit test

Use a fake clock and an in-memory SQLite or Testcontainers database for the `DbContext`. Assert on the Result, not on exceptions. See [unit-testing](../../dotnet-testing/references/unit-testing.md).

```csharp
using Microsoft.Extensions.Time.Testing;

public sealed class PlaceOrderHandlerTests
{
    [Fact]
    public async Task Fails_when_customer_missing()
    {
        await using var db = TestDb.CreateEmpty();
        var handler = new PlaceOrderHandler(db, new FakeTimeProvider());

        var result = await handler.Handle(
            new PlaceOrder(Guid.NewGuid(), Guid.NewGuid(), [new("SKU-1", 1, 10m)]), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
    }

    [Fact]
    public async Task Places_order_with_clock_time()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero));
        await using var db = TestDb.WithCustomer(out var customerId);
        var handler = new PlaceOrderHandler(db, clock);

        var result = await handler.Handle(
            new PlaceOrder(Guid.NewGuid(), customerId, [new("SKU-1", 2, 5m)]), CancellationToken.None);
        await db.SaveChangesAsync();

        Assert.True(result.IsSuccess);
        var order = await db.Orders.SingleAsync();
        Assert.Equal(clock.GetUtcNow(), order.PlacedAt);
    }
}
```

### Behavior test

```csharp
public sealed class ValidationBehaviorTests
{
    [Fact]
    public async Task Short_circuits_with_validation_error_and_skips_handler()
    {
        var behavior = new ValidationBehavior<PlaceOrder, Result<Guid>>([new PlaceOrderValidator()]);
        var called = false;

        var result = await behavior.Handle(
            new PlaceOrder(Guid.Empty, Guid.Empty, []),
            _ => { called = true; return Task.FromResult(Result<Guid>.Success(Guid.NewGuid())); },
            CancellationToken.None);

        Assert.False(called);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Contains("CustomerId", result.Error.Details!.Keys);
    }
}
```

### Query integration test

Run queries against a real PostgreSQL container so SQL, projections, and keyset ordering are exercised for real. See [integration-testing](../../dotnet-testing/references/integration-testing.md).

```csharp
using Testcontainers.PostgreSql;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();
    public NpgsqlDataSource DataSource { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        DataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        await Schema.ApplyAsync(DataSource);
    }

    public async Task DisposeAsync()
    {
        await DataSource.DisposeAsync();
        await _container.DisposeAsync();
    }
}

public sealed class SearchOrdersTests(PostgresFixture fx) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Pages_without_duplicates_or_gaps()
    {
        await Seed.OrdersAsync(fx.DataSource, count: 45);
        var handler = new SearchOrdersHandler(fx.DataSource);

        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = (await handler.Handle(new SearchOrders(cursor, 20), CancellationToken.None)).Value;
            seen.AddRange(page.Items.Select(i => i.Id));
            cursor = page.NextCursor;
        } while (cursor is not null);

        Assert.Equal(45, seen.Count);
        Assert.Equal(seen.Count, seen.Distinct().Count());
    }
}
```

### Projection test

```csharp
public sealed class OrderSummaryProjectionTests(PostgresFixture fx) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Duplicate_and_stale_events_do_not_change_the_row()
    {
        var projection = new OrderSummaryProjection(fx.DataSource);
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await projection.Handle(new OrderPlacedEvent(id, 2, 20m, Version: 2, now), default);
        await projection.Handle(new OrderPlacedEvent(id, 2, 20m, Version: 2, now), default);   // duplicate
        await projection.Handle(new OrderPlacedEvent(id, 1, 10m, Version: 1, now), default);   // stale

        var row = await Seed.ReadSummaryAsync(fx.DataSource, id);
        Assert.Equal(2, row.Version);
        Assert.Equal(20m, row.Total);
    }
}
```

### Endpoint test

Post the same `Idempotency-Key` twice through `WebApplicationFactory` and assert one order exists and the second response is 409. Assert that a bad body returns `application/problem+json` with status 400.

### Logging behavior test

Test the behavior once with `FakeLogger` (`Microsoft.Extensions.Diagnostics.Testing`). Handler tests then need no logger at all.

```csharp
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

public sealed class LoggingBehaviorTests
{
    private static readonly PlaceOrder Request = new(Guid.NewGuid(), Guid.NewGuid(), []);

    [Fact]
    public async Task Not_found_is_logged_as_information_with_error_code_only()
    {
        var logger = new FakeLogger<LoggingBehavior<PlaceOrder, Result<Guid>>>();
        var behavior = new LoggingBehavior<PlaceOrder, Result<Guid>>(logger, new FakeTimeProvider());

        await behavior.Handle(Request, _ => Task.FromResult(Result<Guid>.Fail(Error.NotFound("customer.not_found", "Customer 42 not found."))), default);

        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Information, record.Level);
        Assert.Contains("customer.not_found", record.Message);
        Assert.DoesNotContain("Customer 42", record.Message);   // description may hold PII
    }

    [Fact]
    public async Task Exception_is_logged_once_and_rethrown()
    {
        var logger = new FakeLogger<LoggingBehavior<PlaceOrder, Result<Guid>>>();
        var behavior = new LoggingBehavior<PlaceOrder, Result<Guid>>(logger, new FakeTimeProvider());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            behavior.Handle(Request, _ => throw new InvalidOperationException("boom"), default));

        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.IsType<InvalidOperationException>(record.Exception);
    }
}
```

## Critical Rules

1. A command returns an identifier, a version, or nothing, never a read model. Mixing them couples the write path to read shapes.
2. A query never changes state, including "mark as viewed". Side effects in a GET break caching and retries.
3. Use `AsNoTracking` and `Select` projection for reads. Tracking and `Include` pay for features a read never uses.
4. One transaction per command, committed in one place (behavior or handler). Scattered `SaveChanges` calls break atomicity.
5. Expected failures are `Result` values; unexpected faults are exceptions handled by the global exception handler. Exceptions for control flow are slow and hide intent.
6. Validate the command shape before the handler (FluentValidation); enforce invariants inside the aggregate. Validators check input, aggregates protect truth.
7. Every command that can be retried carries an idempotency key persisted in the same transaction. Retries are normal in HTTP and messaging.
8. Projections are idempotent, version-checked, and rebuildable. Brokers deliver at least once and can reorder.
9. State the consistency of each read endpoint in its contract. Hidden lag looks like data loss.
10. Clamp page sizes, prefer keyset pagination for large or changing sets, and never return unbounded lists.
11. Parameterize every SQL statement, including Dapper reads. Concatenated SQL is injection.
12. Request logging lives in one `LoggingBehavior` (or `LoggingDecorator` without MediatR). Handlers, validators, and endpoints do not inject `ILogger` for start, end, or failure messages, and there are no per-feature log classes. Log the error code and type, never the payload or the error description.
13. Pass `CancellationToken` through every handler and query. Abandoned requests must stop work.
14. Start at level 1 or 2. Add a separate read store only when a measured read problem demands it.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: command returns a full read model, so every write path depends on read shapes
public Task<OrderSummary> Handle(PlaceOrder command, CancellationToken ct);

// ✅ CORRECT: command returns only the new identifier inside a Result
public Task<Result<Guid>> Handle(PlaceOrder command, CancellationToken ct);

// ❌ WRONG: query handler mutates state
public async Task<OrderSummary?> Handle(GetOrderSummary query, CancellationToken ct)
{
    var order = await db.Orders.FindAsync([query.OrderId], ct);
    order?.MarkViewed(DateTimeOffset.UtcNow);
    await db.SaveChangesAsync(ct);
    return order is null ? null : new OrderSummary(order.Id, order.Status.ToString(), order.Lines.Count, 0m, order.PlacedAt);
}

// ✅ CORRECT: query reads with no tracking and no side effects
public Task<OrderSummary?> Handle(GetOrderSummary query, CancellationToken ct) =>
    db.Orders.AsNoTracking()
        .Where(o => o.Id == query.OrderId)
        .Select(o => new OrderSummary(o.Id, o.Status.ToString(), o.Lines.Count, o.Lines.Sum(l => l.Quantity * l.UnitPrice), o.PlacedAt))
        .SingleOrDefaultAsync(ct);

// ❌ WRONG: read path loads the tracked aggregate graph and maps in memory
var order = await db.Orders.Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id, ct);
return mapper.Map<OrderSummary>(order);

// ✅ CORRECT: project to the DTO in the database
var summary = await db.Orders.AsNoTracking()
    .Where(o => o.Id == id)
    .Select(o => new OrderSummary(o.Id, o.Status.ToString(), o.Lines.Count, o.Lines.Sum(l => l.Quantity * l.UnitPrice), o.PlacedAt))
    .SingleOrDefaultAsync(ct);

// ❌ WRONG: expected failures thrown as exceptions and caught by the caller
if (customer is null) throw new NotFoundException("Customer not found");

// ✅ CORRECT: return a Result the endpoint maps to ProblemDetails
if (customer is null) return Error.NotFound("customer.not_found", "Customer not found.");

// ❌ WRONG: transaction behavior applies to queries as well, opening needless transactions
public sealed class TransactionBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull

// ✅ CORRECT: constrain the behavior to commands
public sealed class TransactionBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : ICommandMarker

// ❌ WRONG: handler logs its own start and end, so every handler repeats it and drifts
public sealed class PlaceOrderHandler(AppDbContext db, ILogger<PlaceOrderHandler> logger) : ICommandHandler<PlaceOrder, Guid>
{
    public async Task<Result<Guid>> Handle(PlaceOrder command, CancellationToken ct)
    {
        logger.LogInformation("Placing order for {CustomerId}", command.CustomerId);
        // ...
    }
}

// ✅ CORRECT: handler holds business logic only; LoggingBehavior logs name, outcome, error code, and duration
public sealed class PlaceOrderHandler(AppDbContext db, TimeProvider clock) : ICommandHandler<PlaceOrder, Guid>

// ❌ WRONG: handler commits mid-way and again in the behavior, giving partial writes on failure
await db.SaveChangesAsync(ct);
await publisher.PublishAsync(new OrderPlaced(order.Id), ct);   // crash here loses the event

// ✅ CORRECT: one commit; the event goes through the outbox in the same transaction
db.Orders.Add(order);
await outbox.EnqueueAsync(new OrderPlaced(order.Id), ct);   // saved atomically with the order

// ❌ WRONG: projection overwrites blindly, so a redelivered or older event corrupts the row
await db.ExecuteAsync("UPDATE order_summaries SET total = @Total WHERE order_id = @OrderId", evt);

// ✅ CORRECT: version-guarded upsert, safe under duplicates and reordering
INSERT INTO order_summaries (...) VALUES (...)
ON CONFLICT (order_id) DO UPDATE SET total = EXCLUDED.total, version = EXCLUDED.version
WHERE order_summaries.version < EXCLUDED.version;

// ❌ WRONG: offset pagination with unbounded page size and no stable order
var items = await db.Orders.Skip(page * size).Take(size).ToListAsync(ct);

// ✅ CORRECT: clamped size, deterministic order, keyset cursor
var take = Math.Clamp(size, 1, 100);
// WHERE (placed_at, order_id) < (@AfterAt, @AfterId) ORDER BY placed_at DESC, order_id DESC LIMIT @take

// ❌ WRONG: string-concatenated SQL in a Dapper query
var sql = $"SELECT * FROM orders WHERE status = '{status}'";

// ✅ CORRECT: parameterized SQL with explicit columns
const string sql = "SELECT id, status FROM orders WHERE status = @Status";
await connection.QueryAsync<OrderRow>(new CommandDefinition(sql, new { Status = status }, cancellationToken: ct));

// ❌ WRONG: CQRS applied to a plain CRUD entity, producing four types for one table
public sealed record CreateTagCommand(string Name);
public sealed record UpdateTagCommand(int Id, string Name);
public sealed record GetTagQuery(int Id);
public sealed record GetAllTagsQuery;   // plus handlers, validators, projections

// ✅ CORRECT: simple endpoints directly over the DbContext where there are no rules
app.MapGet("/tags", (AppDbContext db, CancellationToken ct) =>
    db.Tags.AsNoTracking().Select(t => new TagDto(t.Id, t.Name)).ToListAsync(ct));

// ❌ WRONG: caching command results or user-specific data under a shared key
await cache.GetOrCreateAsync("orders:mine", _ => LoadOrdersForCurrentUser(ct));

// ✅ CORRECT: cache only queries, include the user or tenant in the key, set a short TTL and tags
await cache.GetOrCreateAsync($"orders:user:{userId}", _ => LoadOrdersAsync(userId, ct), Options, tags: [$"user:{userId}"], cancellationToken: ct);
```

## Agent Gotchas

1. Agents equate CQRS with MediatR. Offer plain handlers with decorators, and flag the MediatR 13+ license before upgrading.
2. Agents split read and write into separate databases on day one. Start with one database and separate code paths.
3. Agents return the entity or a mapped DTO from a command "for convenience". Return the id, and let the client query.
4. Agents write read handlers that load aggregates with `Include` and map with AutoMapper. Project with `Select` or use Dapper.
5. Agents add a `TransactionBehavior` that wraps queries and swallows `Result` failures by committing anyway. Constrain to commands and skip the commit on failure.
6. Agents forget idempotency. Add a request id plus a unique constraint in the same transaction.
7. Agents write projections that insert only, or update with no version check, so replays duplicate or regress rows.
8. Agents use offset pagination with `COUNT(*)` on every request. Prefer keyset and the `size + 1` trick.
9. Agents cache inside command handlers or forget invalidation. Cache queries, tag entries, and invalidate from the projection.
10. Agents throw `Exception` subclasses for validation and not-found, then catch them per endpoint. Use Result and one mapping extension.
11. Agents register behaviors in the wrong order. Logging first, then validation, idempotency, transaction last.
12. Agents publish an integration event after `SaveChanges` with no outbox, so a crash loses events. Use the outbox.
13. Agents put `TimeProvider`-less `DateTime.UtcNow` in handlers, which breaks tests. Inject `TimeProvider`.
14. Agents claim "eventual consistency" and ignore the UI impact. Document the lag and offer `minVersion` or `202` flows.
15. Agents inject `ILogger<PlaceOrderHandler>` and write "Placing order..." / "Order placed" lines, or generate a `[LoggerMessage]` class per feature. That repeats in every handler and drifts. Log in `LoggingBehavior` only; a handler logs nothing unless it records a domain fact that no outcome can express.
16. Agents write the logging behavior without reading the `Result`, so every expected failure logs as a success or as an `Error`. Map `ErrorType` to level.

## Prerequisites

- .NET 10+ SDK, C# 14++ (static abstract interface members, primary constructors, collection expressions, `Guid.CreateVersion7`)
- `MediatR` 12.5.x (Apache 2.0) or 13+ with a license decision, or no mediator at all
- `FluentValidation` 12.x and `FluentValidation.DependencyInjectionExtensions`
- `Microsoft.EntityFrameworkCore` 10.x and `Npgsql.EntityFrameworkCore.PostgreSQL` 10.x
- `Dapper` 2.1.x and `Npgsql` 10.x (for `AddNpgsqlDataSource`)
- `Microsoft.Extensions.Caching.Hybrid`
- `Scrutor` (only for the plain-handler decorator approach)
- Test: `xunit`, `Microsoft.Extensions.TimeProvider.Testing`, `Microsoft.Extensions.Diagnostics.Testing` (`FakeLogger`), `Testcontainers.PostgreSql`, `Microsoft.AspNetCore.Mvc.Testing`

## Knowledge Sources

- Microsoft Learn, Azure Architecture Center: CQRS pattern (separate models, materialized views, eventual consistency, when not to use)
- Martin Fowler: CQRS bliki article (caution against applying it everywhere)
- meysamhadeli/booking-microservices: CQRS commands and queries across vertical slices (MediatR and Result pattern details unverified)
- Jimmy Bogard: vertical slices and request/handler separation
- Derek Comartin (CodeOpinion): CQRS and messaging, queries versus commands boundaries
- Oskar Dudycz (Architecture Weekly): vertical slices, CQRS, and semantic diffusion
- Milan Jovanovic: MediatR pipeline behaviors, outermost logging behavior that reads the `Result` and pushes the error into the log context
- Microsoft Learn, breaking changes in .NET 10: exception handler middleware suppresses its diagnostics when `IExceptionHandler.TryHandleAsync` returns `true` (`ExceptionHandlerOptions.SuppressDiagnosticsCallback`)
- Not independently verified: `[LoggerMessage]` generation in a generic partial class that uses an explicit `ILogger` field on every supported SDK; Scrutor `Decorate` with open generic handler registrations on the current release; `HybridCache.RemoveByTagAsync` behavior with every L2 provider; `Guid.CreateVersion7` ordering inside Npgsql indexes; Dapper support for tuple-comparison parameters on every Npgsql version.

## Related Skills

- [ddd](ddd.md) - Aggregates on the write side
- [data-entity](data-entity.md) - Entity design and persistence mapping
- [repository](repository.md) - Write-side persistence abstraction
- [vertical-slice-architecture](vertical-slice-architecture.md) - One folder per command or query
- [clean-architecture](clean-architecture.md) - Layered placement of handlers
- [event-driven-architecture](event-driven-architecture.md) - Feeding read models from events
- [eventstore](eventstore.md) - Event-sourced write side and projections
- [modular-monolith](modular-monolith.md) - Module boundaries around command and query APIs
- [microservice](microservice.md) - Read models across service boundaries
- [mediatr](../../dotnet-api/references/mediatr.md) - Dispatcher, behaviors, licensing
- [minimal-api-endpoint](../../dotnet-api/references/minimal-api-endpoint.md) - Thin endpoints
- [fluent-validation](../../dotnet-api/references/fluent-validation.md) - Command validators
- [problem-details](../../dotnet-api/references/problem-details.md) - Result to RFC 9457 mapping
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - Write and read persistence
- [caching](../../dotnet-api/references/caching.md) - HybridCache and invalidation
- [unit-testing](../../dotnet-testing/references/unit-testing.md) - Handler tests
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Query and projection tests

## References

- [Microsoft Learn: CQRS pattern](https://learn.microsoft.com/en-us/azure/architecture/patterns/cqrs)
- [Microsoft Learn: Materialized View pattern](https://learn.microsoft.com/en-us/azure/architecture/patterns/materialized-view)
- [Microsoft Learn: HybridCache in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/performance/caching/hybrid)
- [Microsoft Learn: Handle errors in ASP.NET Core APIs](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/error-handling-api)
- [Martin Fowler: CQRS](https://martinfowler.com/bliki/CQRS.html)
- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices)
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith)
- [Architecture Weekly: vertical slices, CQRS, and semantic diffusion](https://www.architecture-weekly.com/p/my-thoughts-on-vertical-slices-cqrs)
- [MediatR on GitHub](https://github.com/LuckyPennySoftware/MediatR)
