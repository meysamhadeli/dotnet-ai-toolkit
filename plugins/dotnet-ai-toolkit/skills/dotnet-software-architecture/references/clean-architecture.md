| Field | Value |
| --- | --- |
| name | clean-architecture |
| description | Clean Architecture for .NET 10+ and C# 14+: Domain, Application, Infrastructure and Presentation projects with inward-only dependencies, ports and adapters, per-layer DI, Result pattern, EF Core isolation, MediatR pipeline behaviors (logging, validation) for cross-cutting concerns, NetArchTest architecture tests, per-layer testing, and a comparison with vertical slices. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.EntityFrameworkCore, Npgsql.EntityFrameworkCore.PostgreSQL, MediatR, FluentValidation, Microsoft.Extensions.Http.Resilience, NetArchTest.Rules, Microsoft.Extensions.Diagnostics.Testing, xunit |
| source | Robert C. Martin (The Clean Architecture); Microsoft Learn - Common web application architectures, Architectural principles; Jason Taylor and Steve Smith (Ardalis) templates; Milan Jovanovic (MediatR pipeline behaviors); meysamhadeli (booking-monolith, booking-modular-monolith); paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Clean Architecture

## Overview

Clean Architecture arranges code as concentric rings: business rules in the centre, use cases around them, and frameworks, databases, brokers, and HTTP on the outside. The **dependency rule** is the whole idea: source-code dependencies point inward only. When an inner ring needs something from the outside (storage, email, payment, clock), it declares an interface (a **port**); an outer ring implements it (an **adapter**).

In .NET the rings become four projects:

- **Domain**: entities, value objects, aggregates, domain events, domain errors. BCL only.
- **Application**: use cases (commands, queries), ports, DTOs, validation, pipeline behaviors. References Domain.
- **Infrastructure**: EF Core, HTTP clients, messaging, system clock. References Application. Implements ports.
- **Presentation**: endpoints, workers, composition root. References Application, and Infrastructure only to call its DI extension.

Microsoft's guidance describes the same shape as an Application Core that Infrastructure and UI depend on, never the reverse. The Jason Taylor and Ardalis templates differ in naming and mediator choice but agree on the rule.

### Benefits

✅ Business rules run in plain unit tests: no database, web host, or container
✅ Swapping storage or transport touches only outer rings
✅ Project references turn the dependency rule into a compile error
✅ HTTP, workers, and CLI share the same use cases
✅ Framework upgrades stay away from the domain model

### What Clean Architecture is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| CRUD-heavy tools with little logic | Layers add ceremony without protecting a rule | [monolith](monolith.md) or [vertical slices](vertical-slice-architecture.md) |
| Prototypes | Structure cost is paid before the domain is understood | One project, split later |
| Isolating bounded contexts in one deployable | Layers separate technology, not business areas | [modular monolith](modular-monolith.md) |
| Independent deployment and scaling | Layers are an in-process concern | [microservice](microservice.md) |
| Designing the domain model itself | Architecture gives the model a home, not its shape | [ddd](ddd.md) |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Rich invariants, long-lived product | Clean Architecture | Domain outlives delivery technology |
| Mostly row read/write with validation | Vertical slices | Layers would only forward calls |
| Use case needs an external service | Port in Application, adapter in Infrastructure | Handler testable with a fake |
| Complex read screens | Query port returning a projection | No aggregate loading just to map |
| Expected business failure | `Result<T>` with typed `Error` | Failures are values, not exceptions |
| Unexpected failure | Exception + `IExceptionHandler` | See [problem-details](../../dotnet-api/references/problem-details.md) |
| Logging, validation, transactions | MediatR pipeline behaviors in Application | One place, handlers stay clean and never log start/end |
| Prove layers hold in CI | NetArchTest tests | Catches namespace leaks references miss |
| Several bounded contexts | One stack per module | See [modular-monolith](modular-monolith.md) |

## Quick Reference

| Layer | Contains | May reference | Must not reference |
| --- | --- | --- | --- |
| Domain | Entities, value objects, events, errors | BCL | EF Core, ASP.NET Core, any I/O package |
| Application | Handlers, ports, validators, pipeline behaviors | Domain, MediatR | Infrastructure, Presentation, EF Core, `HttpContext` |
| Infrastructure | `DbContext`, adapters, options, jobs | Application | Presentation |
| Presentation | Endpoints, contracts, composition root | Application, Infrastructure (DI call) | Domain internals when avoidable |

| Concern | Where |
| --- | --- |
| Entity mapping (`IEntityTypeConfiguration`) | Infrastructure |
| `IOrderRepository`, `IUnitOfWork`, `IPaymentGateway` | Application (declared), Infrastructure (implemented) |
| Request validation | Application |
| `Result` to `ProblemDetails` | Presentation |
| Time | `TimeProvider`, injected |

## Structure

```
Ordering/
├── src/
│   ├── Ordering.Domain/          Abstractions/, Orders/ (Order, OrderLine, OrderErrors), Shared/Money
│   ├── Ordering.Application/     Abstractions/, Behaviors/, Orders/PlaceOrder/, Orders/GetOrder/, DependencyInjection.cs
│   ├── Ordering.Infrastructure/  Persistence/ (DbContext, Configurations/), Payments/, DependencyInjection.cs
│   └── Ordering.Api/             Endpoints/, Infrastructure/ (ResultExtensions), Program.cs
└── tests/
    ├── Ordering.Domain.UnitTests/
    ├── Ordering.Application.UnitTests/
    ├── Ordering.Infrastructure.IntegrationTests/
    ├── Ordering.Api.IntegrationTests/
    └── Ordering.ArchitectureTests/
```

Inside Application, group by feature (`Orders/PlaceOrder`), not by technical type, so command, handler, and validator live together.

## Templates

### Project references (compile-time enforcement)

The strongest guard is the project graph: if Application has no `ProjectReference` to Infrastructure, the compiler refuses the leak.

Domain references nothing; Application references Domain; Infrastructure references Application; Api references Application and Infrastructure. Use central package management (`Directory.Packages.props`) so versions are declared once.

### Domain: entity, value objects, aggregate

Aggregates raise domain events as plain data; they never publish. Strongly typed ids stop an `OrderId` being passed where a `CustomerId` is expected. See [ddd](ddd.md) and [data-entity](data-entity.md).

```csharp
namespace Ordering.Domain.Abstractions;

public interface IDomainEvent { }

public abstract class Entity<TId> where TId : notnull
{
    private readonly List<IDomainEvent> _domainEvents = [];

    protected Entity() => Id = default!; // EF Core materialization
    protected Entity(TId id) => Id = id;

    public TId Id { get; private set; }
    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    protected void Raise(IDomainEvent e) => _domainEvents.Add(e);
    public void ClearDomainEvents() => _domainEvents.Clear();
}
```

```csharp
namespace Ordering.Domain.Orders;

public readonly record struct OrderId(Guid Value)
{
    public static OrderId New() => new(Guid.CreateVersion7());
}

public readonly record struct CustomerId(Guid Value);

public readonly record struct Money(decimal Amount, string Currency)
{
    public static Money operator *(Money price, int quantity) => new(price.Amount * quantity, price.Currency);
}

public enum OrderStatus { Draft, Placed, Cancelled }

public sealed record OrderPlaced(OrderId OrderId, CustomerId CustomerId, decimal Total) : IDomainEvent;

public sealed class OrderLine
{
    private OrderLine() { }

    internal OrderLine(Guid productId, string productName, Money unitPrice, int quantity) =>
        (ProductId, ProductName, UnitPrice, Quantity) = (productId, productName, unitPrice, quantity);

    public Guid ProductId { get; private set; }
    public string ProductName { get; private set; } = string.Empty;
    public Money UnitPrice { get; private set; }
    public int Quantity { get; private set; }
}

public sealed class Order : Entity<OrderId>
{
    private readonly List<OrderLine> _lines = [];

    private Order() { }

    private Order(OrderId id, CustomerId customerId, DateTimeOffset createdAt) : base(id) =>
        (CustomerId, CreatedAt, Status) = (customerId, createdAt, OrderStatus.Draft);

    public CustomerId CustomerId { get; private set; }
    public OrderStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public IReadOnlyList<OrderLine> Lines => _lines;
    public decimal Total => _lines.Sum(l => (l.UnitPrice * l.Quantity).Amount);

    public static Order Create(CustomerId customerId, DateTimeOffset now) => new(OrderId.New(), customerId, now);

    public Result AddLine(Guid productId, string name, Money unitPrice, int quantity)
    {
        if (Status != OrderStatus.Draft) return OrderErrors.NotEditable;
        if (quantity is < 1 or > 100) return OrderErrors.InvalidQuantity;

        _lines.Add(new OrderLine(productId, name, unitPrice, quantity));
        return Result.Success();
    }

    public Result Place()
    {
        if (Status != OrderStatus.Draft) return OrderErrors.NotEditable;
        if (_lines.Count == 0) return OrderErrors.Empty;

        Status = OrderStatus.Placed;
        Raise(new OrderPlaced(Id, CustomerId, Total));
        return Result.Success();
    }
}

public static class OrderErrors
{
    public static readonly Error NotFound = Error.NotFound("Orders.NotFound", "The order was not found.");
    public static readonly Error NotEditable = Error.Conflict("Orders.NotEditable", "Only draft orders can change.");
    public static readonly Error Empty = Error.Validation("Orders.Empty", "An order needs at least one line.");
    public static readonly Error InvalidQuantity = Error.Validation("Orders.InvalidQuantity", "Quantity must be 1 to 100.");
}
```

### Domain: Result pattern

Expected business outcomes are values. The implicit conversion from `Error` keeps domain methods short. Use `Result` for outcomes the caller can act on (not found, conflict, rule violation); throw for bugs and infrastructure faults.

```csharp
namespace Ordering.Domain.Abstractions;

public enum ErrorType { Failure, Validation, NotFound, Conflict, Forbidden }

public sealed record Error(string Code, string Description, ErrorType Type)
{
    public static readonly Error None = new(string.Empty, string.Empty, ErrorType.Failure);

    public static Error Validation(string code, string text) => new(code, text, ErrorType.Validation);
    public static Error NotFound(string code, string text) => new(code, text, ErrorType.NotFound);
    public static Error Conflict(string code, string text) => new(code, text, ErrorType.Conflict);
    public static Error Forbidden(string code, string text) => new(code, text, ErrorType.Forbidden);
}

public class Result : IResultOutcome
{
    protected Result(bool isSuccess, Error error)
    {
        if (isSuccess == (error != Error.None))
            throw new ArgumentException("Success and error are inconsistent.", nameof(error));
        (IsSuccess, Error) = (isSuccess, error);
    }

    public bool IsSuccess { get; }
    public bool IsFailure => !IsSuccess;
    public Error Error { get; }
    Error? IResultOutcome.ErrorOrNull => IsFailure ? Error : null;

    public static Result Success() => new(true, Error.None);
    public static implicit operator Result(Error error) => new(false, error);
}

// Lets Application behaviors read any outcome without knowing T. BCL only, so Domain stays pure.
public interface IResultOutcome
{
    bool IsSuccess { get; }
    Error? ErrorOrNull { get; }
}

public sealed class Result<T> : Result
{
    private readonly T? _value;

    private Result(T? value, bool ok, Error error) : base(ok, error) => _value = value;

    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("A failed result has no value.");

    public static implicit operator Result<T>(T value) => new(value, true, Error.None);
    public static implicit operator Result<T>(Error error) => new(default, false, error);
}
```

### Application: ports and handler abstractions

Ports are declared by the layer that needs them, in that layer's vocabulary. Application uses MediatR as its use-case dispatcher: commands and queries are `IRequest<Result<T>>`, so every use case runs through one pipeline where behaviors apply logging, validation, and the rest. MediatR is a dependency of Application only (Domain stays BCL-only), and the thin `ICommand`/`IQuery` interfaces keep handler signatures short. See [mediatr](../../dotnet-api/references/mediatr.md) for the license note and [cqrs](cqrs.md) for the Result and behavior set. The write side uses an aggregate repository ([repository](repository.md)); the read side uses a projection port, which is CQRS at the port level.

```csharp
namespace Ordering.Application.Abstractions;

public interface ICommandMarker;   // lets behaviors target commands only

public interface ICommand<TResponse> : IRequest<Result<TResponse>>, ICommandMarker;
public interface IQuery<TResponse> : IRequest<Result<TResponse>>;

public interface ICommandHandler<in TCommand, TResponse> : IRequestHandler<TCommand, Result<TResponse>>
    where TCommand : ICommand<TResponse>;

public interface IQueryHandler<in TQuery, TResponse> : IRequestHandler<TQuery, Result<TResponse>>
    where TQuery : IQuery<TResponse>;

public interface IUnitOfWork { Task<int> SaveChangesAsync(CancellationToken ct = default); }

public interface IOrderRepository
{
    Task<Order?> GetAsync(OrderId id, CancellationToken ct);
    void Add(Order order);
}

public interface IOrderReadStore { Task<OrderDetailsResponse?> GetDetailsAsync(Guid id, CancellationToken ct); }

public interface IPaymentGateway
{
    Task<Result<string>> AuthorizeAsync(Guid orderId, decimal amount, string currency, CancellationToken ct);
}
```

### Application: use case and pipeline behaviors

```csharp
namespace Ordering.Application.Orders.PlaceOrder;

public sealed record PlaceOrderCommand(Guid CustomerId, IReadOnlyList<PlaceOrderLine> Lines) : ICommand<Guid>;
public sealed record PlaceOrderLine(Guid ProductId, string ProductName, decimal UnitPrice, int Quantity);

internal sealed class PlaceOrderValidator : AbstractValidator<PlaceOrderCommand>
{
    public PlaceOrderValidator()
    {
        RuleFor(x => x.CustomerId).NotEmpty();
        RuleFor(x => x.Lines).NotEmpty().Must(l => l.Count <= 50);
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.UnitPrice).GreaterThan(0);
            line.RuleFor(l => l.Quantity).InclusiveBetween(1, 100);
        });
    }
}

internal sealed class PlaceOrderHandler(IOrderRepository orders, IUnitOfWork uow, TimeProvider time)
    : ICommandHandler<PlaceOrderCommand, Guid>
{
    public async Task<Result<Guid>> Handle(PlaceOrderCommand command, CancellationToken ct)
    {
        var order = Order.Create(new CustomerId(command.CustomerId), time.GetUtcNow());

        foreach (var l in command.Lines)
        {
            var added = order.AddLine(l.ProductId, l.ProductName, new Money(l.UnitPrice, "USD"), l.Quantity);
            if (added.IsFailure) return added.Error;
        }

        var placed = order.Place();
        if (placed.IsFailure) return placed.Error;

        orders.Add(order);
        await uow.SaveChangesAsync(ct);
        return order.Id.Value;
    }
}
```

```csharp
namespace Ordering.Application.Orders.GetOrder;

public sealed record GetOrderQuery(Guid OrderId) : IQuery<OrderDetailsResponse>;
public sealed record OrderDetailsResponse(Guid Id, string Status, decimal Total, IReadOnlyList<OrderLineResponse> Lines);
public sealed record OrderLineResponse(Guid ProductId, string ProductName, int Quantity, decimal LineTotal);

internal sealed class GetOrderHandler(IOrderReadStore store) : IQueryHandler<GetOrderQuery, OrderDetailsResponse>
{
    public async Task<Result<OrderDetailsResponse>> Handle(GetOrderQuery query, CancellationToken ct) =>
        await store.GetDetailsAsync(query.OrderId, ct) is { } details ? details : OrderErrors.NotFound;
}
```

Behaviors add cross-cutting work without touching handlers. They live in `Application/Behaviors` and wrap every use case. Order matters: logging outermost so it sees validation failures and faults too, then validation. A handler contains business orchestration only: it injects ports and `TimeProvider`, never `ILogger` for start/end messages. Validation failures throw an application exception that the exception handler maps to a 400; this keeps `Result<T>` construction simple.

```csharp
namespace Ordering.Application.Behaviors;

public sealed class RequestValidationException(IReadOnlyDictionary<string, string[]> errors)
    : Exception("One or more validation errors occurred.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

internal sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        if (!validators.Any()) return await next(ct);

        var context = new ValidationContext<TRequest>(request);
        var results = await Task.WhenAll(validators.Select(v => v.ValidateAsync(context, ct)));
        var failures = results.SelectMany(r => r.Errors)
            .GroupBy(f => f.PropertyName)
            .ToDictionary(g => g.Key, g => g.Select(f => f.ErrorMessage).ToArray());

        if (failures.Count > 0) throw new RequestValidationException(failures);
        return await next(ct);
    }
}
```

`LoggingBehavior<TRequest, TResponse>` sits in the same folder with the canonical body from [cqrs](cqrs.md#pipeline-behaviors). It needs only `ILogger`, `TimeProvider`, MediatR, and the Domain `IResultOutcome`, so it respects the dependency rule. It opens a scope (`UseCase`, `UseCaseKind`), maps `ErrorType` to a level (validation and not-found `Information`, conflict and forbidden `Warning`, failure `Error`), logs the error code but never the description or payload, and logs a thrown exception once before rethrowing. Because validation here signals failure by exception, the logging behavior needs one extra clause ahead of the generic `catch (Exception)`, so a bad request is not recorded as a fault:

```csharp
catch (RequestValidationException ex)
{
    ValidationRejected(UseCase, ex.Errors.Count, _clock.GetElapsedTime(start).TotalMilliseconds);   // Information, field count only
    throw;
}
```

The log carries the number of invalid fields, not the field values or messages. Teams that prefer validation as a `Result` failure can follow the `IResultFactory` approach in [cqrs](cqrs.md), after which this clause is unnecessary.

### Per-layer DI wiring

Each layer exposes one extension method; the host calls them and nothing else crosses layers. Behaviors run in registration order: the first `AddOpenBehavior` is the outermost.

```csharp
namespace Ordering.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);               // finds internal handlers too
            cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));          // outermost
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });

        services.AddValidatorsFromAssembly(assembly, includeInternalTypes: true);
        return services;
    }
}
```

```csharp
namespace Ordering.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.AddDbContext<OrderingDbContext>(o => o.UseNpgsql(
            config.GetConnectionString("Orders"),
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations", "ordering")));

        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<OrderingDbContext>());
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<IOrderReadStore, OrderReadStore>();
        services.AddSingleton(TimeProvider.System);

        services.AddOptions<PaymentOptions>()
            .BindConfiguration(PaymentOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddHttpClient<IPaymentGateway, HttpPaymentGateway>((sp, client) =>
                client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<PaymentOptions>>().Value.BaseUrl))
            .AddStandardResilienceHandler();

        return services;
    }
}
```

Options are bound and validated at startup (see [configuration](../../dotnet-api/references/configuration.md)). Secrets such as `PaymentOptions.ApiKey` come from user secrets or a vault, never from source.

### Infrastructure: persistence and adapters

EF mapping stays here; the domain has private setters and constructors. See [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md).

```csharp
namespace Ordering.Infrastructure.Persistence;

internal sealed class OrderingDbContext(DbContextOptions<OrderingDbContext> options) : DbContext(options), IUnitOfWork
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("ordering");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrderingDbContext).Assembly);
    }
}

internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).HasConversion(id => id.Value, v => new OrderId(v)).ValueGeneratedNever();
        builder.Property(o => o.CustomerId).HasConversion(id => id.Value, v => new CustomerId(v));
        builder.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
        builder.Ignore(o => o.Total);
        builder.Ignore(o => o.DomainEvents);

        builder.OwnsMany(o => o.Lines, lines =>
        {
            lines.Property<int>("Id");
            lines.HasKey("Id");
            lines.OwnsOne(l => l.UnitPrice);
        });
        builder.Navigation(o => o.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class OrderRepository(OrderingDbContext db) : IOrderRepository
{
    public Task<Order?> GetAsync(OrderId id, CancellationToken ct) =>
        db.Orders.Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id, ct);

    public void Add(Order order) => db.Orders.Add(order);
}

internal sealed class OrderReadStore(OrderingDbContext db) : IOrderReadStore
{
    public Task<OrderDetailsResponse?> GetDetailsAsync(Guid id, CancellationToken ct) =>
        db.Orders.AsNoTracking()
            .Where(o => o.Id == new OrderId(id))
            .Select(o => new OrderDetailsResponse(
                o.Id.Value, o.Status.ToString(), o.Lines.Sum(l => l.UnitPrice.Amount * l.Quantity),
                o.Lines.Select(l => new OrderLineResponse(l.ProductId, l.ProductName, l.Quantity, l.UnitPrice.Amount * l.Quantity)).ToList()))
            .FirstOrDefaultAsync(ct);
}
```

Domain events: dispatching after `SaveChanges` can lose an event if the process dies between commit and publish. When delivery must be guaranteed, write events to an outbox in the same transaction ([wolverine-outbox-messaging](wolverine-outbox-messaging.md), [masstransit-outbox-messaging](masstransit-outbox-messaging.md)).

An external adapter (`HttpPaymentGateway : IPaymentGateway`) is a typed `HttpClient` wrapper registered with `AddHttpClient<IPaymentGateway, HttpPaymentGateway>().AddStandardResilienceHandler()`; it maps HTTP failures to `Result` errors.

### Presentation: endpoints and Result mapping

The endpoint translates HTTP to a command and a `Result` to an HTTP response. It holds no business rule, and request/response records belong to Presentation.

```csharp
namespace Ordering.Api.Endpoints;

public static class OrderEndpoints
{
    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/orders").WithTags("Orders").RequireAuthorization();
        group.MapPost("/", PlaceOrder);
        group.MapGet("/{id:guid}", GetOrder);
        return app;
    }

    private static async Task<Results<Created<PlaceOrderResponse>, ProblemHttpResult>> PlaceOrder(
        PlaceOrderRequest request, ISender sender, CancellationToken ct)
    {
        var command = new PlaceOrderCommand(
            request.CustomerId,
            [.. request.Lines.Select(l => new PlaceOrderLine(l.ProductId, l.ProductName, l.UnitPrice, l.Quantity))]);

        var result = await sender.Send(command, ct);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/orders/{result.Value}", new PlaceOrderResponse(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<OrderDetailsResponse>, ProblemHttpResult>> GetOrder(
        Guid id, ISender sender, CancellationToken ct)
    {
        var result = await sender.Send(new GetOrderQuery(id), ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.Error.ToProblem();
    }
}

public sealed record PlaceOrderRequest(Guid CustomerId, IReadOnlyList<PlaceOrderLineRequest> Lines);
public sealed record PlaceOrderLineRequest(Guid ProductId, string ProductName, decimal UnitPrice, int Quantity);
public sealed record PlaceOrderResponse(Guid Id);

public static class ResultExtensions
{
    public static ProblemHttpResult ToProblem(this Error error) => TypedResults.Problem(
        title: error.Code,
        detail: error.Description,
        statusCode: error.Type switch
        {
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.Forbidden => StatusCodes.Status403Forbidden,
            ErrorType.Validation => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status500InternalServerError,
        });
}
```

`Program.cs` is the only place that knows every layer: `builder.Services.AddApplication().AddInfrastructure(builder.Configuration)`, `AddProblemDetails()`, an `IExceptionHandler` that maps `RequestValidationException` to 400, authentication, then `app.MapOrderEndpoints()`.

### Cross-cutting concerns map

| Concern | Layer and mechanism |
| --- | --- |
| Validation, use-case logging | Application pipeline behaviors (`ValidationBehavior`, `LoggingBehavior`) |
| Transactions | `IUnitOfWork.SaveChangesAsync`; one aggregate per transaction |
| AuthN/AuthZ | Presentation; pass identity inward through an `ICurrentUser` port |
| Caching | Inside the query handler (cache the DTO) or an adapter behind a port |
| Retries, timeouts | Resilience handler on the adapter's `HttpClient` |
| Telemetry | Infrastructure and Presentation; Application emits no vendor types |

### Architecture tests with NetArchTest

Project references stop most leaks but not a Domain type importing `Microsoft.EntityFrameworkCore` after somebody adds a package, nor a `public` handler. NetArchTest scans type dependencies by namespace prefix, so avoid colliding prefixes.

```csharp
using NetArchTest.Rules;

namespace Ordering.ArchitectureTests;

public sealed class LayerTests
{
    private static readonly Assembly Domain = typeof(Ordering.Domain.Abstractions.Result).Assembly;
    private static readonly Assembly Application = typeof(Ordering.Application.DependencyInjection).Assembly;

    [Fact]
    public void Domain_has_no_outward_dependencies()
    {
        var result = Types.InAssembly(Domain).ShouldNot()
            .HaveDependencyOnAny("Ordering.Application", "Ordering.Infrastructure", "Ordering.Api",
                "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore")
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(result));
    }

    [Fact]
    public void Application_does_not_depend_on_outer_layers()
    {
        var result = Types.InAssembly(Application).ShouldNot()
            .HaveDependencyOnAny("Ordering.Infrastructure", "Ordering.Api",
                "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore")
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(result));
    }

    [Fact]
    public void Entities_are_sealed_with_no_public_setters()
    {
        var entities = Domain.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false }
            && t.BaseType is { IsGenericType: true } b && b.GetGenericTypeDefinition() == typeof(Entity<>));

        Assert.NotEmpty(entities); // guards against a vacuous pass
        foreach (var e in entities)
        {
            Assert.True(e.IsSealed, $"{e.Name} must be sealed");
            Assert.DoesNotContain(e.GetProperties(), p => p.SetMethod is { IsPublic: true });
        }
    }

    private static string Describe(TestResult r) => "Violations: " + string.Join(", ", r.FailingTypeNames ?? []);
}
```

Print `FailingTypeNames` in the message; otherwise a red test only says "false". Alternatives: ArchUnitNET (slices, cycles) and NsDepCop (compile-time rules, used by the Ardalis template).

## Testing

Each layer has a different cheapest honest test. See [unit-testing](../../dotnet-testing/references/unit-testing.md) and [integration-testing](../../dotnet-testing/references/integration-testing.md).

**Domain: pure unit tests.** No fakes, no container.

```csharp
public sealed class OrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Place_with_no_lines_fails_and_raises_nothing()
    {
        var order = Order.Create(new CustomerId(Guid.NewGuid()), Now);

        var result = order.Place();

        Assert.Equal(OrderErrors.Empty, result.Error);
        Assert.Empty(order.DomainEvents);
    }
}
```

**Application: handlers with in-memory fakes.** Hand-written fakes for simple ports survive refactoring better than mocks.

```csharp
[Fact]
public async Task Invalid_quantity_returns_error_and_saves_nothing()
{
    var orders = new FakeOrderRepository();
    var uow = new FakeUnitOfWork();
    var handler = new PlaceOrderHandler(orders, uow, new FakeTimeProvider());
    var command = new PlaceOrderCommand(Guid.NewGuid(), [new(Guid.NewGuid(), "Widget", 9.99m, 500)]);

    var result = await handler.Handle(command, TestContext.Current.CancellationToken);

    Assert.Equal(OrderErrors.InvalidQuantity, result.Error);
    Assert.Equal(0, uow.SaveCount);
}
```

`TestContext.Current.CancellationToken` is the xUnit v3 pattern; with v2 use `CancellationToken.None`.

**Application: behaviors once.** Test `LoggingBehavior` and `ValidationBehavior` in isolation with `FakeLogger<T>` (`Microsoft.Extensions.Diagnostics.Testing`): assert level, error code, and that no payload text appears for each outcome. See the sample in [cqrs](cqrs.md#logging-behavior-test). Handler tests then need no logger.

**Infrastructure: real database.** Round-trip an aggregate with owned lines against a Testcontainers PostgreSQL instance and assert the read projection. The EF in-memory provider hides mapping and relational bugs.

**Presentation: full pipeline.** `WebApplicationFactory<Program>` exercises routing, auth, serialization, pipeline behaviors, and `ProblemDetails`. Replace only true externals (payment gateway) and assert `application/problem+json` bodies for failures.

## Clean Architecture versus Vertical Slices

| Dimension | Clean Architecture | Vertical slice |
| --- | --- | --- |
| Grouping | By layer (then feature inside Application) | By feature, all concerns together |
| Cost of one feature | Up to four projects | One folder |
| Domain protection | Strong, compile-time | Convention and tests |
| Abstraction overhead | Ports, mappers, DTOs at each boundary | Only when slices share logic |
| Best for | Rich domain, long life, many delivery channels | Mostly independent features, fast iteration |
| Main risk | Pass-through handlers, anemic services | Duplicated rules if no domain model |

They combine well: keep Domain as a protected core, group Application and Presentation by feature, and let simple slices read through a projection port while complex slices go through aggregates. See [vertical-slice-architecture](vertical-slice-architecture.md). When contexts grow apart, give each its own stack inside a [modular monolith](modular-monolith.md).

## Critical Rules

1. Dependencies point inward. An inner-to-outer project reference is a defect because it destroys the point of layering.
2. Domain references the BCL only; any package there couples rules to technology.
3. Application declares ports; Infrastructure implements them, which lets handlers run against fakes.
4. Presentation calls Application, never Infrastructure types; it references Infrastructure only to call `AddInfrastructure`.
5. EF mapping lives in `IEntityTypeConfiguration` classes in Infrastructure so the domain changes without migrations driving it.
6. Never return entities or `DbContext` types across the Application boundary; return response records or `Result`.
7. `Result` for expected failures, exceptions for faults; map both to `ProblemDetails` once, in Presentation.
8. One aggregate per transaction through one `IUnitOfWork`; cross-aggregate consistency is eventual.
9. Inject `TimeProvider`; `DateTime.UtcNow` in Domain or Application makes tests time-dependent.
10. Handlers and adapters are `internal`; expose commands, queries, responses, and the DI extension.
11. Enforce twice: project references at compile time, architecture tests for namespaces and conventions.
12. Do not add a layer to satisfy a diagram; simplify a feature whose layer only forwards calls.
13. Cross-cutting use-case concerns (logging, validation) are MediatR pipeline behaviors in Application, registered once. Handlers, validators, and endpoints do not log start, end, or failure of a use case, and there are no per-feature log classes. Logging order: outermost.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: entity carries ORM attributes, so Domain depends on EF Core
[Table("orders")]
public class Order { [Key] public Guid Id { get; set; } }

// ✅ CORRECT: plain entity; mapping lives in Infrastructure
public sealed class Order : Entity<OrderId> { private Order() { } }

// ❌ WRONG: endpoint takes the DbContext and skips the use case
app.MapPost("/orders", async (PlaceOrderRequest r, OrderingDbContext db) => { db.Orders.Add(/* ... */); await db.SaveChangesAsync(); });

// ✅ CORRECT: endpoint delegates to an Application use case through the pipeline
app.MapPost("/orders", (PlaceOrderRequest r, ISender sender, CancellationToken ct) => sender.Send(Map(r), ct));

// ❌ WRONG: handler logs its own start and end, so behavior differs per handler and payloads leak
internal sealed class PlaceOrderHandler(IOrderRepository orders, IUnitOfWork uow, ILogger<PlaceOrderHandler> logger) { }

// ✅ CORRECT: handler has only ports; LoggingBehavior logs every use case the same way
internal sealed class PlaceOrderHandler(IOrderRepository orders, IUnitOfWork uow, TimeProvider time) { }

// ❌ WRONG: handler returns the persistence model, leaking EF types and navigations
public Task<Order> Handle(GetOrderQuery q, CancellationToken ct) => db.Orders.Include(o => o.Lines).FirstAsync(o => o.Id == new OrderId(q.OrderId), ct);

// ✅ CORRECT: handler returns a response record from a projection port
public async Task<Result<OrderDetailsResponse>> Handle(GetOrderQuery q, CancellationToken ct) =>
    await store.GetDetailsAsync(q.OrderId, ct) is { } d ? d : OrderErrors.NotFound;

// ❌ WRONG: Application takes IQueryable or DbSet, so it needs EF Core
internal sealed class ListOrdersHandler(IQueryable<Order> orders) { }

// ✅ CORRECT: Application asks a port for a ready-made projection
internal sealed class ListOrdersHandler(IOrderReadStore store) { }

// ❌ WRONG: expected business failure thrown as an exception
if (order.Lines.Count == 0) throw new InvalidOperationException("Empty order");

// ✅ CORRECT: expected failure returned as a typed Result
if (order.Lines.Count == 0) return OrderErrors.Empty;

// ❌ WRONG: domain method reads the system clock, making tests time-dependent
public void Place() => PlacedAt = DateTime.UtcNow;

// ✅ CORRECT: time passed in from a TimeProvider owned by the handler
public Result Place(DateTimeOffset now) { PlacedAt = now; return Result.Success(); }

// ❌ WRONG: public setters let any layer bypass invariants (anemic model)
public OrderStatus Status { get; set; }

// ✅ CORRECT: state changes only through behaviour methods that check rules
public OrderStatus Status { get; private set; }

// ❌ WRONG: Application registers infrastructure, hiding the composition root
services.AddDbContext<OrderingDbContext>(); // inside Ordering.Application

// ✅ CORRECT: each layer registers its own types; the host composes them
builder.Services.AddApplication().AddInfrastructure(builder.Configuration);

// ❌ WRONG: service locator inside a handler
var gateway = ServiceLocator.Provider.GetRequiredService<IPaymentGateway>();

// ✅ CORRECT: constructor injection of the port
internal sealed class PayOrderHandler(IPaymentGateway gateway) { }
```

```xml
<!-- ❌ WRONG: Application references Infrastructure "for one helper", breaking the rule at compile level -->
<ProjectReference Include="..\Ordering.Infrastructure\Ordering.Infrastructure.csproj" />

<!-- ✅ CORRECT: Application references Domain only; the helper becomes a port with an adapter -->
<ProjectReference Include="..\Ordering.Domain\Ordering.Domain.csproj" />
```

## Agent Gotchas

1. Agents put `[Key]`, `[Table]`, or `[JsonPropertyName]` on domain entities. Use configuration classes.
2. Agents add `Microsoft.EntityFrameworkCore` to Application for `Include` or `ToListAsync`. Move the query behind a port.
3. Agents return `IResult` or `IActionResult` from handlers. Handlers return `Result<T>`; Presentation maps it.
5. Agents wrap `DbContext` in a generic `IRepository<T>` and call it Clean. Prefer aggregate repositories and projection ports ([repository](repository.md)).
6. Agents register behaviors in the wrong order; the first `AddOpenBehavior` is outermost, so register logging first.
7. Agents add an interface per class or make handlers `public` for tests. Interfaces belong on boundaries; use `InternalsVisibleTo`.
9. Agents publish domain events before `SaveChanges` and then the save fails. Dispatch after commit or use an outbox.
10. Agents write architecture tests that pass vacuously (wrong namespace, empty set). Assert non-empty sets and watch the test fail once on a deliberate violation.
11. Agents put `HttpContext` or `ClaimsPrincipal` in commands. Pass a `UserId` or an `ICurrentUser` port.
12. Agents inject `ILogger<T>` into every handler and write "Handling X" / "Handled X" lines, or create a log class per feature. Move it to `LoggingBehavior`; a handler logs only what no outcome can express.
13. Agents use Scrutor `Decorate` for cross-cutting even when MediatR is already the dispatcher. Use pipeline behaviors; decorators are for a mediator-free design, see [cqrs](cqrs.md).

## Prerequisites

- .NET 10+ SDK and C# 14++ (`net10.0`)
- `Microsoft.EntityFrameworkCore`, `Npgsql.EntityFrameworkCore.PostgreSQL` 10.x (Infrastructure)
- `MediatR` 12.5.x or 13+ with a license decision (Application), `FluentValidation.DependencyInjectionExtensions`
- `Microsoft.Extensions.Http.Resilience` (Infrastructure)
- `NetArchTest.Rules` 1.3.x, `Microsoft.Extensions.TimeProvider.Testing`, and `Microsoft.Extensions.Diagnostics.Testing` (tests)
- Central package management and `TreatWarningsAsErrors` in `Directory.Build.props`

## Knowledge Sources

- Robert C. Martin, "The Clean Architecture": rings and the dependency rule.
- Microsoft Learn, "Common web application architectures" and "Architectural principles": Application Core, Infrastructure and UI depending on it, dependency inversion.
- Steve Smith (Ardalis) Clean Architecture template and its dependency-rule docs (NsDepCop rules per layer and feature).
- Jason Taylor Clean Architecture template: Application-centred layout, MediatR with pipeline behaviors for logging, validation, and performance in Application.
- Milan Jovanovic: MediatR pipeline behaviors in a Clean Architecture solution (outermost logging behavior that reads the `Result`).
- meysamhadeli/booking-monolith: layered Domain, Application, Infrastructure structure (architecture-test rules unverified against the repo).
- Kamil Grzybek, architecture enforcement: static analysis, architecture tests, and code review as layered controls.

Not independently verified: MediatR scanning of `internal` handler types on the current release; the explicit interface implementation of `IResultOutcome` on `Result`; NetArchTest `NotBePublic`, `BeSealed`, `DoNotHaveNameEndingWith` predicate names; EF Core 10 owned-collection mapping with a shadow key as written; xUnit v3 `TestContext.Current`.

## Related Skills

- [DDD](ddd.md), [Data entity](data-entity.md), [Repository](repository.md), [CQRS](cqrs.md): domain model, persistence shape, ports, command/query split
- [Vertical slice architecture](vertical-slice-architecture.md), [Modular monolith](modular-monolith.md), [Monolith](monolith.md), [Microservice](microservice.md): alternative and neighbouring structures
- [Event-driven architecture](event-driven-architecture.md), [Wolverine outbox messaging](wolverine-outbox-messaging.md), [MassTransit outbox messaging](masstransit-outbox-messaging.md): events and reliable publishing
- [MediatR](../../dotnet-api/references/mediatr.md), [EF Core PostgreSQL](../../dotnet-api/references/ef-core-postgres.md), [Problem details](../../dotnet-api/references/problem-details.md), [Configuration](../../dotnet-api/references/configuration.md)
- [Unit testing](../../dotnet-testing/references/unit-testing.md), [Integration testing](../../dotnet-testing/references/integration-testing.md)

## References

- [Microsoft: Common web application architectures](https://learn.microsoft.com/en-us/dotnet/architecture/modern-web-apps-azure/common-web-application-architectures)
- [Microsoft: Architectural principles](https://learn.microsoft.com/en-us/dotnet/architecture/modern-web-apps-azure/architectural-principles)
- [Robert C. Martin: The Clean Architecture](https://blog.cleancoder.com/uncle-bob/2012/08/13/the-clean-architecture.html)
- [Ardalis Clean Architecture template](https://github.com/ardalis/CleanArchitecture)
- [Ardalis: Enforcing dependency rules](https://cleanarchitecture.ardalis.com/dependency-rules)
- [Jason Taylor Clean Architecture template](https://github.com/jasontaylordev/CleanArchitecture)
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith)
- [NetArchTest.Rules on NuGet](https://www.nuget.org/packages/NetArchTest.Rules)
