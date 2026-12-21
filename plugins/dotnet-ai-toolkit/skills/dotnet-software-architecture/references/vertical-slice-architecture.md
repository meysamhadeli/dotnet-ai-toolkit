| Field | Value |
| --- | --- |
| name | vertical-slice-architecture |
| description | Vertical slice architecture for .NET 10+: organize by feature instead of layer, one slice per use case (endpoint, request, validator, handler, response), MapGroup per feature, minimal-API and MediatR slice templates, shared kernel rules, cross-slice communication through domain events and integration events, architecture tests with NetArchTest and ArchUnitNET, slice versioning, evolving to a modular monolith, and testing slices. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | ASP.NET Core minimal APIs, FluentValidation, Microsoft.EntityFrameworkCore, MediatR, Microsoft.Extensions.Diagnostics.Testing, Asp.Versioning.Http, NetArchTest.Rules or TngTech.ArchUnitNET.xUnit, Microsoft.AspNetCore.Mvc.Testing, Testcontainers.PostgreSql |
| source | Jimmy Bogard (vertical slice architecture, "Contoso University" slices); meysamhadeli (booking-microservices, booking-modular-monolith: vertical slices, feature folders); Derek Comartin (CodeOpinion); Oskar Dudycz (Architecture Weekly); Steve Smith (Ardalis, architecture tests and feature folders); Microsoft Learn (minimal APIs route groups, organizing endpoints); paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Vertical Slice Architecture

## Overview

Vertical slice architecture (VSA) organizes code by **use case**, not by technical layer. A slice holds everything one request needs: route, request and response types, validation, handler logic, and data access. Instead of passing a request through Controller, Service, Repository, and Entity layers that each know a little about every feature, a request enters one slice and leaves it.

Jimmy Bogard's framing: minimize coupling **between** slices and maximize coupling **within** a slice. Each slice picks the simplest approach that fits its need. A read slice can run SQL or an EF projection; a complex write slice can load an aggregate. There is no single "correct layer stack" imposed on every feature.

```
Layered (horizontal)                    Vertical slices
Controllers/  ├ Orders  ├ Customers     Features/Orders/PlaceOrder/       (all layers inside)
Services/     ├ Orders  ├ Customers     Features/Orders/GetOrder/
Repositories/ ├ Orders  ├ Customers     Features/Customers/RegisterCustomer/
```

Adding or changing a feature touches one folder. Deleting a feature deletes one folder.

### Benefits

✅ High cohesion: everything for a use case is in one place, one pull request touches one folder
✅ Low coupling between features, so teams and changes do not collide
✅ Each slice chooses its own complexity (SQL, EF projection, aggregate, saga) without a global rule
✅ Fits CQRS naturally: one slice is one command or one query, see [cqrs](cqrs.md)
✅ Easy onboarding: find the feature name, open the folder
✅ Slices are the natural seam for splitting into modules or services later
✅ Removes abstraction layers that only forward calls

### What VSA is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Hiding that business rules are duplicated | Slices that copy rules drift apart | Put rules in the domain, see [ddd](ddd.md) |
| A pure CRUD admin tool with one entity | A folder per verb is overhead | Plain endpoints, one file per resource |
| Enforcing strict dependency direction between layers | Slices do not define layers | [clean-architecture](clean-architecture.md) |
| A substitute for module boundaries | Slices share one process and one model by default | [modular-monolith](modular-monolith.md) |
| Replacing a domain model | VSA says where code lives, not how to model | [ddd](ddd.md), [data-entity](data-entity.md) |
| Generic repository abstraction | Slices query the `DbContext` directly | [repository](repository.md) only when a domain needs it |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| New service with many distinct use cases | VSA with feature folders | Cohesion per use case |
| Team keeps editing five folders for one feature | Move to slices | Change locality |
| Simple CRUD, trivial logic | Handler is a few lines over the `DbContext` | No extra layers needed |
| Complex invariants on writes | Slice loads an aggregate, calls domain methods | Rules live in the domain, not the slice |
| Complex read with joins | Slice uses SQL or EF `Select` | No aggregate needed |
| Same rule needed by two slices | Domain method or domain service in shared domain | Avoid slice-to-slice calls |
| Slice A must react to slice B | Domain event or integration event | Loose coupling |
| Repeated infrastructure (logging, validation, transactions) | MediatR pipeline behaviors registered once, see [cqrs](cqrs.md) | One place for cross-cutting; no slice logs its own start and end |
| Feature will be extracted later | Keep slice free of other slices, test with architecture tests | Extraction becomes a move |
| Breaking API change | New `V2` slice next to `V1` | Old clients keep working |
| Many teams, strong autonomy | Slices grouped into modules with public contracts | Slices alone do not enforce boundaries |

## Quick Reference

| Concern | Pattern |
| --- | --- |
| Folder | `Features/{Feature}/{UseCase}/`, named for the use case (`PlaceOrder`) |
| Slice contents | Endpoint, request, response, validator, handler, mapping |
| Feature registration | One `Map{Feature}` method per feature using `MapGroup` |
| Endpoints | Minimal API with `TypedResults`, see [minimal-api-endpoint](../../dotnet-api/references/minimal-api-endpoint.md) |
| Validation | `FluentValidation` via an endpoint filter, see [fluent-validation](../../dotnet-api/references/fluent-validation.md) |
| Handler | MediatR handler with pipeline behaviors (default), or a static method with endpoint filters when no mediator is wanted |
| Data access | Inject `DbContext` into the slice, no generic repository |
| Sharing | Domain model, infrastructure, and a small `Common` folder only |
| Slice to slice | Never directly. Domain events or integration events |
| Enforcement | Architecture tests (NetArchTest, ArchUnitNET) in CI |
| Versioning | `V1`, `V2` folders inside the slice, version set per group |
| Testing | Integration test per slice through the HTTP endpoint |

## Structure

```
src/{Service}/
├── Program.cs
├── Features/
│   ├── Orders/
│   │   ├── OrdersFeature.cs                 # MapGroup("/orders") + maps each slice
│   │   ├── PlaceOrder/
│   │   │   └── PlaceOrder.cs                # command, response, validator, handler, endpoint
│   │   ├── GetOrder/
│   │   │   └── GetOrder.cs
│   │   ├── CancelOrder/
│   │   │   ├── CancelOrder.cs
│   │   │   └── OrderCancelledHandler.cs     # reacts to an event
│   │   └── SearchOrders/
│   │       └── SearchOrders.cs
│   └── Customers/
│       ├── CustomersFeature.cs
│       └── RegisterCustomer/
│           └── RegisterCustomer.cs
├── Domain/                                  # shared domain model (aggregates, value objects, events)
│   ├── Orders/
│   │   ├── Order.cs
│   │   └── Events/OrderPlaced.cs
│   └── Customers/Customer.cs
├── Infrastructure/                          # DbContext, outbox, clients, email
│   ├── Persistence/AppDbContext.cs
│   └── Messaging/
└── Common/                                  # tiny shared kernel: Result, behaviors, filters, extensions
    ├── Behaviors/                           # LoggingBehavior, ValidationBehavior, TransactionBehavior (one each, for every slice)
    ├── Endpoints/ValidationFilter.cs        # only for slices without a mediator
    └── Results/ResultExtensions.cs
```

Rules for the tree:

- A slice may use `Domain`, `Infrastructure`, and `Common`
- A slice may not use another slice's namespace
- `Domain` and `Common` may not use any slice
- Tests mirror the feature folders under `tests/{Service}.Tests/Features/`
- A slice folder holds no logging code: no log class, no `ILogger` field, no start/end messages. `Common/Behaviors/LoggingBehavior` logs every slice

## Templates

### Program wiring

Explicit registration keeps startup readable and trim and AOT friendly. Each feature exposes one `Map` method.

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddValidatorsFromAssemblyContaining<Program>(includeInternalTypes: true);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

// One registration of cross-cutting behavior serves every slice. Order = outermost first.
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<Program>();
    cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
    cfg.AddOpenBehavior(typeof(TransactionBehavior<,>));
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

var api = app.MapGroup("/api").RequireAuthorization();
api.MapOrdersFeature();
api.MapCustomersFeature();

app.Run();

public partial class Program { }   // for WebApplicationFactory<Program>
```

### Feature group

`MapGroup` applies the prefix, tags, authorization, and filters once for the whole feature. Slices register themselves on the group.

```csharp
namespace Shop.Features.Orders;

public static class OrdersFeature
{
    public static IEndpointRouteBuilder MapOrdersFeature(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/orders")
            .WithTags("Orders")
            .RequireAuthorization("orders:write");     // default policy for the feature

        group.MapPlaceOrder();
        group.MapCancelOrder();
        group.MapGetOrder().RequireAuthorization("orders:read");     // narrower per slice
        group.MapSearchOrders().RequireAuthorization("orders:read");
        return app;
    }
}
```

Note: policies added with `RequireAuthorization` on the group are combined with endpoint-level ones. Check the effective policy set when a slice needs a different rule than the group; keep the group default the strictest.

### Slice: minimal API with a static handler

The mediator-free variant. Choose it for a small service or when the MediatR license is a blocker. One file, no mediator. The handler is a static method whose parameters are resolved from DI and the request. Nested types keep names short (`PlaceOrder.Request`). Without pipeline behaviors, cross-cutting work moves to endpoint filters on the group (`ValidationFilter<T>` below, plus a request-logging filter shaped like the `LoggingBehavior` in [cqrs](cqrs.md)); the handler still logs nothing itself.

```csharp
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Shop.Features.Orders.PlaceOrder;

public static class PlaceOrder
{
    public sealed record Request(Guid CustomerId, IReadOnlyList<Line> Lines);
    public sealed record Line(string Sku, int Quantity, decimal UnitPrice);
    public sealed record Response(Guid OrderId);

    public sealed class Validator : AbstractValidator<Request>
    {
        public Validator()
        {
            RuleFor(x => x.CustomerId).NotEmpty();
            RuleFor(x => x.Lines).NotEmpty().Must(l => l.Count <= 100);
            RuleForEach(x => x.Lines).ChildRules(l =>
            {
                l.RuleFor(x => x.Sku).NotEmpty().MaximumLength(64);
                l.RuleFor(x => x.Quantity).InclusiveBetween(1, 1000);
                l.RuleFor(x => x.UnitPrice).GreaterThan(0);
            });
        }
    }

    public static RouteGroupBuilder MapPlaceOrder(this RouteGroupBuilder group)
    {
        group.MapPost("/", Handle)
            .AddEndpointFilter<ValidationFilter<Request>>()
            .WithName("PlaceOrder")
            .WithSummary("Places a new order for a customer.");
        return group;
    }

    internal static async Task<Results<Created<Response>, NotFound<ProblemDetails>>> Handle(
        Request request,
        AppDbContext db,
        TimeProvider clock,
        CancellationToken ct)
    {
        var customerExists = await db.Customers.AnyAsync(c => c.Id == request.CustomerId, ct);
        if (!customerExists)
            return TypedResults.NotFound(new ProblemDetails { Title = "Customer not found", Status = 404 });

        var order = Order.Place(request.CustomerId, clock.GetUtcNow());
        foreach (var line in request.Lines)
            order.AddLine(line.Sku, line.Quantity, line.UnitPrice);

        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);

        return TypedResults.Created($"/api/orders/{order.Id}", new Response(order.Id));
    }
}
```

`Results<...>` documents every response type in OpenAPI without `Produces` calls. See [minimal-api-endpoint](../../dotnet-api/references/minimal-api-endpoint.md) and [problem-details](../../dotnet-api/references/problem-details.md).

### Validation endpoint filter

A single generic filter replaces per-endpoint validation code. It lives in `Common`.

```csharp
using FluentValidation;

namespace Shop.Common.Endpoints;

public sealed class ValidationFilter<T>(IValidator<T> validator) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var argument = context.Arguments.OfType<T>().FirstOrDefault();
        if (argument is null)
            return TypedResults.Problem("Request body is required.", statusCode: StatusCodes.Status400BadRequest);

        var result = await validator.ValidateAsync(argument, context.HttpContext.RequestAborted);
        return result.IsValid
            ? await next(context)
            : TypedResults.ValidationProblem(result.ToDictionary());
    }
}
```

.NET 10 also ships built-in minimal API validation (`builder.Services.AddValidation()`), which works with DataAnnotations attributes. Use it when attributes are enough; keep FluentValidation for rule-heavy or cross-field validation.

### Slice: query with a projection

Read slices skip the domain entirely.

```csharp
namespace Shop.Features.Orders.GetOrder;

public static class GetOrder
{
    public sealed record Response(Guid Id, string Status, int LineCount, decimal Total, DateTimeOffset PlacedAt);

    public static RouteGroupBuilder MapGetOrder(this RouteGroupBuilder group)
    {
        group.MapGet("/{id:guid}", Handle).WithName("GetOrder");
        return group;
    }

    private static async Task<Results<Ok<Response>, NotFound>> Handle(Guid id, AppDbContext db, CancellationToken ct)
    {
        var order = await db.Orders
            .AsNoTracking()
            .Where(o => o.Id == id)
            .Select(o => new Response(
                o.Id, o.Status.ToString(), o.Lines.Count,
                o.Lines.Sum(l => l.Quantity * l.UnitPrice), o.PlacedAt))
            .SingleOrDefaultAsync(ct);

        return order is null ? TypedResults.NotFound() : TypedResults.Ok(order);
    }
}
```

### Slice: MediatR handler

The default when a service has cross-cutting needs. Pipeline behaviors (`LoggingBehavior`, `ValidationBehavior`, `TransactionBehavior`) are written once in `Common/Behaviors` and wrap every slice, so a new slice gets logging, validation, and a transaction by existing. The slice keeps the same shape: request, validator, handler, endpoint in one folder, and contains no logging code. Handlers return `Result<T>`; the `LoggingBehavior` reads it and logs the outcome, error code, and duration. See [mediatr](../../dotnet-api/references/mediatr.md), including the 13+ license note, and [cqrs](cqrs.md) for the Result type, the behavior set, and the canonical `LoggingBehavior`.

```csharp
namespace Shop.Features.Orders.CancelOrder;

public static class CancelOrder
{
    public sealed record Command(Guid OrderId, string Reason) : ICommand<Unit>;

    public sealed class Validator : AbstractValidator<Command>
    {
        public Validator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }

    internal sealed class Handler(AppDbContext db, TimeProvider clock) : ICommandHandler<Command, Unit>
    {
        public async Task<Result<Unit>> Handle(Command command, CancellationToken ct)
        {
            var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.OrderId, ct);
            if (order is null) return Error.NotFound("order.not_found", "Order not found.");

            var outcome = order.Cancel(command.Reason, clock.GetUtcNow());   // domain rule
            return outcome.IsAllowed ? new Unit() : Error.Conflict("order.not_cancellable", outcome.Reason);
        }
    }

    public sealed record Body(string Reason);

    public static RouteGroupBuilder MapCancelOrder(this RouteGroupBuilder group)
    {
        group.MapPost("/{id:guid}/cancel", async (Guid id, Body body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new Command(id, body.Reason), ct)).Match(_ => TypedResults.NoContent()))
            .WithName("CancelOrder");
        return group;
    }
}
```

### Where business rules live

A slice is not a transaction script by default. Keep it thin and push invariants into the domain.

| Logic | Location |
| --- | --- |
| Request shape, lengths, formats | Slice validator |
| Existence, authorization, orchestration | Slice handler |
| Invariants, state transitions | Aggregate method in `Domain` |
| Rule shared by several aggregates | Domain service |
| Persistence queries for one screen | Slice (EF `Select` or SQL) |

Start with logic in the handler. When a second slice needs the same rule, move it to the domain (rule of three is a good threshold for helpers, but a business rule copied twice should move immediately).

```csharp
public sealed class Order
{
    public OrderStatus Status { get; private set; }

    public CancelOutcome Cancel(string reason, DateTimeOffset now)
    {
        if (Status is OrderStatus.Shipped or OrderStatus.Cancelled)
            return CancelOutcome.Denied($"An order in status {Status} cannot be cancelled.");

        Status = OrderStatus.Cancelled;
        Raise(new OrderCancelled(Id, reason, now));
        return CancelOutcome.Allowed;
    }
}
```

### Shared kernel rules

Sharing is the main risk in VSA. Too much and slices re-couple through a fat `Shared` project; too little and rules are duplicated.

| Can be shared | Reason |
| --- | --- |
| Domain model (aggregates, value objects, domain events) | Single source of business truth |
| Infrastructure (`DbContext`, outbox, HTTP clients) | Technical plumbing, not features |
| `Result`, `Error`, pagination primitives, endpoint filters | Feature-neutral helpers |
| Authentication and authorization setup | Cross-cutting |

| Must not be shared | Instead |
| --- | --- |
| Request and response DTOs between slices | Each slice owns its own types, even when identical today |
| Handlers or services called from another slice | Move the rule to the domain, or use an event |
| A generic `IRepository<T>` and "base handler" hierarchy | Inject `DbContext`, compose with functions |
| A `Helpers` or `Utils` bucket | Name by purpose or keep local to the slice |
| AutoMapper profiles spanning features | Map inline with `Select` or a local method |

Duplication test: duplicated **mapping or DTO code** is cheap, duplicated **business rules** is a defect. Extract rules, tolerate DTO duplication.

### Cross-slice communication

Slices must not call each other's handlers. Pick the lightest mechanism that fits.

| Need | Mechanism | Coupling |
| --- | --- | --- |
| Same rule in two slices | Domain method or domain service | Both depend on the domain only |
| React after something happened, same process and transaction | Domain event dispatched on `SaveChanges` | Subscriber depends on the event type |
| React in another module or service, must survive crashes | Integration event through an outbox | Contract only, see [wolverine-outbox-messaging](wolverine-outbox-messaging.md) and [masstransit-outbox-messaging](masstransit-outbox-messaging.md) |
| Need data owned by another feature | Query the shared persistence model for a read, or call that module's public contract | Read-only dependency |
| UI composes data from several features | Frontend or BFF calls each slice | No server coupling |

**Domain event handled by another slice.** The event type is shared (it is part of the domain). The subscriber lives in the slice that owns the reaction.

```csharp
// Domain/Orders/Events/OrderPlaced.cs
public interface IDomainEvent : INotification;
public sealed record OrderPlaced(Guid OrderId, Guid CustomerId, DateTimeOffset OccurredAt) : IDomainEvent;

// Features/Customers/UpdateLoyalty/UpdateLoyaltyOnOrderPlaced.cs  (different slice, reacts to event)
internal sealed class UpdateLoyaltyOnOrderPlaced(AppDbContext db) : INotificationHandler<OrderPlaced>
{
    public async Task Handle(OrderPlaced evt, CancellationToken ct)
    {
        var customer = await db.Customers.FindAsync([evt.CustomerId], ct);
        customer?.AddLoyaltyPoints(10);        // saved by the same SaveChanges
    }
}
```

**Dispatching domain events on save** with an EF Core `SaveChangesInterceptor` and MediatR's `IPublisher`. Raise events inside the aggregate, collect them, dispatch before commit (same transaction) or after commit (separate failure domain). Choose before-commit for in-transaction consistency and outbox for anything crossing a process.

```csharp
public sealed class DomainEventInterceptor(IPublisher publisher) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        var context = eventData.Context!;
        var events = context.ChangeTracker.Entries<IHasDomainEvents>()
            .SelectMany(e => e.Entity.DequeueEvents())
            .ToList();

        foreach (var evt in events)
            await publisher.Publish(evt, ct);   // resolves INotificationHandler<T> by the runtime event type

        return result;
    }
}

// Scoped, so handlers can use the same DbContext
builder.Services.AddScoped<DomainEventInterceptor>();
builder.Services.AddDbContext<AppDbContext>((sp, o) => o
    .UseNpgsql(builder.Configuration.GetConnectionString("Default"))
    .AddInterceptors(sp.GetRequiredService<DomainEventInterceptor>()));
```

`IPublisher.Publish` replaces a reflection or `dynamic` dispatcher: MediatR already caches the handler lookup per event type. Dispatching before commit means a handler failure aborts the whole save. Notifications do not pass through `IPipelineBehavior` (behaviors wrap requests only), so the `LoggingBehavior` of the originating command is what records the outcome; an event handler does not log its own start and end either. If the event fan-out itself needs visibility, log it once inside the interceptor (infrastructure code, not a slice).

### Persistence in a slice

Inject the `DbContext` and write the query the slice needs. Do not hide EF Core behind a generic repository: it blocks projections and `ExecuteUpdate`. See [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) and [repository](repository.md) for the cases where a repository is justified (aggregate persistence boundary).

```csharp
// Bulk change without loading entities: stays inside the slice
await db.Orders
    .Where(o => o.Status == OrderStatus.Pending && o.PlacedAt < cutoff)
    .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Expired), ct);
```

### Feature registration by scanning (optional)

Scanning removes the `Map` list at the cost of reflection. It is fine for non-AOT services.

```csharp
public interface IEndpoint
{
    void MapEndpoint(IEndpointRouteBuilder app);
}

public static class EndpointExtensions
{
    public static IServiceCollection AddEndpoints(this IServiceCollection services, Assembly assembly)
    {
        var descriptors = assembly.DefinedTypes
            .Where(t => t is { IsAbstract: false, IsInterface: false } && t.IsAssignableTo(typeof(IEndpoint)))
            .Select(t => ServiceDescriptor.Transient(typeof(IEndpoint), t));
        services.TryAddEnumerable(descriptors);
        return services;
    }

    public static IApplicationBuilder MapEndpoints(this WebApplication app, RouteGroupBuilder? group = null)
    {
        foreach (var endpoint in app.Services.GetRequiredService<IEnumerable<IEndpoint>>())
            endpoint.MapEndpoint(group ?? (IEndpointRouteBuilder)app);
        return app;
    }
}
```

Explicit `Map{Feature}` methods are easier to read and debug; prefer them until the list becomes a merge-conflict hotspot.

### Versioning slices

Version the contract, not the domain. A breaking change adds a `V2` folder with its own request, response, and endpoint. Both versions call the same domain. See [versioning](../../dotnet-api/references/versioning.md).

```
Features/Orders/PlaceOrder/
├── V1/PlaceOrderV1.cs        # original contract
└── V2/PlaceOrderV2.cs        # adds currency, new response
```

```csharp
var versions = app.NewApiVersionSet()
    .HasApiVersion(new ApiVersion(1, 0))
    .HasApiVersion(new ApiVersion(2, 0))
    .ReportApiVersions()
    .Build();

var orders = app.MapGroup("/api/v{version:apiVersion}/orders")
    .WithApiVersionSet(versions)
    .WithTags("Orders");

orders.MapPlaceOrderV1().MapToApiVersion(1, 0);
orders.MapPlaceOrderV2().MapToApiVersion(2, 0);
```

Mark `V1` deprecated through the version set when `V2` ships, keep it until a published sunset date, then delete the folder.

### Cross-cutting behavior

| Concern | Mechanism |
| --- | --- |
| Validation | `ValidationBehavior` (MediatR), or `ValidationFilter<T>` when there is no mediator |
| Authorization | `RequireAuthorization` on the group or endpoint |
| Unhandled errors | `IExceptionHandler` returning ProblemDetails |
| Transactions | `TransactionBehavior` on commands (one commit per request) |
| Logging | One `LoggingBehavior` for every request (name, outcome, error code, duration, scope). Slices never log start/end, and there are no per-slice log classes |
| Rate limiting | `RequireRateLimiting` on the group |
| Caching | `CacheOutput` or `HybridCache` inside the read slice, see [caching](../../dotnet-api/references/caching.md) |

### Architecture tests with NetArchTest

Conventions do not survive without enforcement. Architecture tests turn the rules into failing CI builds. NetArchTest reads compiled assemblies, so these tests run as ordinary unit tests.

```csharp
using NetArchTest.Rules;

public sealed class ArchitectureTests
{
    private static readonly Assembly App = typeof(Program).Assembly;
    private const string Root = "Shop";

    [Fact]
    public void Domain_does_not_depend_on_features_or_infrastructure()
    {
        var result = Types.InAssembly(App)
            .That().ResideInNamespace($"{Root}.Domain")
            .ShouldNot().HaveDependencyOnAny($"{Root}.Features", $"{Root}.Infrastructure", "Microsoft.AspNetCore")
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(result));
    }

    [Fact]
    public void Common_does_not_depend_on_features()
    {
        var result = Types.InAssembly(App)
            .That().ResideInNamespace($"{Root}.Common")
            .ShouldNot().HaveDependencyOn($"{Root}.Features")
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(result));
    }

    public static IEnumerable<object[]> FeaturePairs()
    {
        var features = App.GetTypes()
            .Select(t => t.Namespace)
            .Where(n => n is not null && n.StartsWith($"{Root}.Features."))
            .Select(n => n!.Split('.')[2])
            .Distinct()
            .ToList();

        foreach (var feature in features)
            yield return [feature, features.Where(f => f != feature).ToArray()];
    }

    [Theory]
    [MemberData(nameof(FeaturePairs))]
    public void Feature_does_not_depend_on_other_features(string feature, string[] others)
    {
        var forbidden = others.Select(o => $"{Root}.Features.{o}").ToArray();

        var result = Types.InAssembly(App)
            .That().ResideInNamespaceStartingWith($"{Root}.Features.{feature}")
            .ShouldNot().HaveDependencyOnAny(forbidden)
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(result));
    }

    [Fact]
    public void Handlers_are_not_public()
    {
        var result = Types.InAssembly(App)
            .That().HaveNameEndingWith("Handler")
            .And().ResideInNamespaceStartingWith($"{Root}.Features")
            .Should().NotBePublic()
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(result));
    }

    private static string Describe(TestResult r) =>
        r.IsSuccessful ? "" : "Violations: " + string.Join(", ", r.FailingTypeNames ?? []);
}
```

Allow-list exceptions explicitly (a named shared slice such as `Features.Shared`) rather than loosening the rule.

### Architecture tests with ArchUnitNET

ArchUnitNET gives a richer rule language and a diagram-style slice check, useful for larger solutions.

```csharp
using ArchUnitNET.Domain;
using ArchUnitNET.Loader;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using Architecture = ArchUnitNET.Domain.Architecture;

public sealed class ArchUnitRules
{
    private static readonly Architecture Arch =
        new ArchLoader().LoadAssemblies(typeof(Program).Assembly).Build();

    private static readonly IObjectProvider<IType> Orders = Types().That().ResideInNamespace("Shop.Features.Orders", true).As("Orders slice");
    private static readonly IObjectProvider<IType> Customers = Types().That().ResideInNamespace("Shop.Features.Customers", true).As("Customers slice");

    [Fact]
    public void Orders_and_customers_are_independent()
    {
        Types().That().Are(Orders).Should().NotDependOnAny(Customers).Check(Arch);
        Types().That().Are(Customers).Should().NotDependOnAny(Orders).Check(Arch);
    }
}
```

`Check` comes from the `TngTech.ArchUnitNET.xUnit` package (or the NUnit and MSTest variants). Both libraries inspect IL, so they do not catch dependencies made through reflection or DI by string name.

### Evolving to a modular monolith

Slices scale to a point; a very large single project hides ownership. The path is incremental and each step is shippable.

| Step | Change | Check |
| --- | --- | --- |
| 1. Slices in one project | Folders per use case, shared `Domain` | Architecture tests green |
| 2. Features own their model | Split `Domain` into `Domain/Orders`, `Domain/Customers`; one aggregate set per feature | No feature touches another's aggregates |
| 3. Separate DbContext or schema per feature | `OrdersDbContext` with schema `orders` | No cross-feature joins in code |
| 4. Public contracts | `Orders.Contracts` with commands, queries, events; internal types become `internal` | Other features reference contracts only |
| 5. Projects per module | `Orders`, `Customers` assemblies, one host | Compiler enforces the boundary |
| 6. Extract a service | Replace in-process contract calls with HTTP or messages | Outbox for events, see [microservice](microservice.md) |

Do steps 2 to 4 only when a boundary is real; premature modules recreate the layered problem at a larger scale. See [modular-monolith](modular-monolith.md).

## Testing

### Slice integration test

A slice is best tested through its HTTP endpoint against a real database. One test class per slice, with a shared factory.

```csharp
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.PostgreSql;

public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();

    public Task InitializeAsync() => _db.StartAsync();
    public new Task DisposeAsync() => _db.DisposeAsync().AsTask();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Default", _db.GetConnectionString());
        builder.ConfigureTestServices(s =>
            s.AddAuthentication(TestAuthHandler.Scheme).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.Scheme, _ => { }));
    }
}

public sealed class PlaceOrderTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Returns_201_and_persists_the_order()
    {
        var customerId = await factory.SeedCustomerAsync();

        var response = await _client.PostAsJsonAsync("/api/orders",
            new PlaceOrder.Request(customerId, [new("SKU-1", 2, 10m)]));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<PlaceOrder.Response>();
        Assert.NotNull(response.Headers.Location);
        Assert.True(await factory.OrderExistsAsync(body!.OrderId));
    }

    [Fact]
    public async Task Returns_400_problem_details_for_invalid_body()
    {
        var response = await _client.PostAsJsonAsync("/api/orders",
            new PlaceOrder.Request(Guid.Empty, []));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Returns_404_when_customer_is_unknown()
    {
        var response = await _client.PostAsJsonAsync("/api/orders",
            new PlaceOrder.Request(Guid.NewGuid(), [new("SKU-1", 1, 5m)]));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
```

See [integration-testing](../../dotnet-testing/references/integration-testing.md) for container fixtures, respawn, and authentication test handlers.

### Domain unit test

Rules in the domain are tested without HTTP or a database. See [unit-testing](../../dotnet-testing/references/unit-testing.md).

```csharp
public sealed class OrderCancelTests
{
    [Fact]
    public void Shipped_order_cannot_be_cancelled()
    {
        var clock = new FakeTimeProvider();
        var order = OrderBuilder.Shipped(clock.GetUtcNow());

        var outcome = order.Cancel("changed mind", clock.GetUtcNow());

        Assert.False(outcome.IsAllowed);
        Assert.Equal(OrderStatus.Shipped, order.Status);
    }
}
```

### Handler test without HTTP

When a handler is a static method, call it directly with a test `DbContext` for fast edge-case coverage, and keep one HTTP test per slice for wiring.

```csharp
[Fact]
public async Task Handle_returns_not_found_for_unknown_customer()
{
    await using var db = TestDb.CreateEmpty();

    var result = await PlaceOrder.Handle(
        new PlaceOrder.Request(Guid.NewGuid(), [new("SKU-1", 1, 5m)]), db, new FakeTimeProvider(), default);

    Assert.IsType<NotFound<ProblemDetails>>(result.Result);
}
```

The handler is `internal` and exposed to the test project with `InternalsVisibleTo`, not made public.

### Event reaction test

Raise the domain event in a slice test and assert the other slice's reaction happened (loyalty points added). This verifies the loose coupling works without referencing the other slice's code.

### Architecture tests in CI

The architecture test project runs with the normal test command. A violation fails the build with the offending type names, so the rule is learned at the moment it is broken.

## Critical Rules

1. Organize by use case. A folder is named for the feature (`PlaceOrder`), not for a technical role (`Services`). Role folders spread one change across many places.
2. A slice never references another slice's types. Coupling between slices recreates the layered coupling VSA removes.
3. Each slice owns its request and response types. Sharing DTOs ties unrelated features together.
4. Business rules live in the domain, not in the endpoint lambda. Rules in endpoints get duplicated and are untestable without HTTP.
5. Put shared code in `Domain`, `Infrastructure`, or a tiny `Common`. A large `Shared` project re-couples every slice.
6. Inject the `DbContext` into slices. Skip generic repositories and base handlers: they block projections and bulk operations.
7. Use `MapGroup` per feature for prefix, tags, authorization, and filters. Repeating them per endpoint causes drift and security gaps.
8. Return typed results (`TypedResults`, `Results<...>`). They document the API and keep status codes consistent.
9. Validate input at the slice boundary with one shared filter or behavior. Duplicate validation code is skipped by the next author.
10. Cross-slice reactions go through domain events or integration events. Events across processes use an outbox for durability.
11. Slices run in one transaction per request unless an outbox boundary says otherwise. Partial writes are the usual VSA data bug.
12. Enforce the rules with architecture tests in CI. Rules that are not checked erode.
13. Version contracts by adding a new slice folder. Do not change a released contract in place.
14. Keep handlers `internal` and expose only the feature `Map` method. Smaller public surface, easier extraction.
15. Move to modules only when a boundary is real. Slices alone are enough for most services.
16. Log in one `LoggingBehavior` (or one group-level filter without a mediator). A slice never injects `ILogger` to log use-case start, end, or failure, and never adds a per-slice log class. One place keeps names, levels, and PII rules identical across slices.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: slice constructs and calls another slice's handler, coupling the two slices
var created = await new CreateCustomer.Handler(db).Handle(new CreateCustomer.Command(name), ct);

// ✅ CORRECT: shared rule lives in the domain; each slice calls the domain
var customer = Customer.Create(name, clock.GetUtcNow());
db.Customers.Add(customer);

// ❌ WRONG: slice reuses another slice's response type
using Shop.Features.Customers.GetCustomer;
return new GetCustomer.Response(customer.Id, customer.Name);

// ✅ CORRECT: each slice defines its own response type
public sealed record CustomerSummary(Guid Id, string Name);
return new CustomerSummary(customer.Id, customer.Name);

// ❌ WRONG: business rule written in the endpoint lambda
app.MapPost("/orders/{id}/lines", async (Guid id, AddLine.Request req, AppDbContext db) =>
{
    if (req.Quantity <= 0) return Results.BadRequest();
    var order = await db.Orders.FindAsync(id);
    order!.Lines.Add(new OrderLine(req.Sku, req.Quantity, req.UnitPrice));   // no status check, public list
    await db.SaveChangesAsync();
    return Results.NoContent();
});

// ✅ CORRECT: the aggregate enforces the rule; the slice orchestrates
var order = await db.Orders.FindAsync([id], ct);
if (order is null) return TypedResults.NotFound();
order.AddLine(req.Sku, req.Quantity, req.UnitPrice);   // throws DomainException when invalid
await db.SaveChangesAsync(ct);
return TypedResults.NoContent();

// ❌ WRONG: a generic repository and unit of work hide EF Core inside every slice
public sealed class PlaceOrderHandler(IRepository<Order> orders, IRepository<Customer> customers, IUnitOfWork uow) { }

// ✅ CORRECT: the slice uses the DbContext directly and writes the query it needs
public sealed class PlaceOrderHandler(AppDbContext db) { }

// ❌ WRONG: a Shared project that grows into a hidden service layer used by every slice
Shared/Services/OrderService.cs
Shared/Helpers/Mapper.cs
Shared/Dtos/CustomerDto.cs

// ✅ CORRECT: shared code is the domain, infrastructure, and a few feature-neutral helpers
Domain/Orders/Order.cs
Infrastructure/Persistence/AppDbContext.cs
Common/Results/Result.cs

// ❌ WRONG: endpoints registered with repeated prefix, tags, and auth on each call
app.MapPost("/api/orders", PlaceOrder).RequireAuthorization().WithTags("Orders");
app.MapGet("/api/orders/{id}", GetOrder).WithTags("Orders");   // authorization forgotten

// ✅ CORRECT: one group per feature carries the shared configuration
var group = app.MapGroup("/api/orders").WithTags("Orders").RequireAuthorization();
group.MapPost("/", PlaceOrder);
group.MapGet("/{id:guid}", GetOrder);

// ❌ WRONG: slice-to-slice call through MediatR to reuse logic
var customer = await sender.Send(new GetCustomer.Query(customerId), ct);   // from the Orders slice

// ✅ CORRECT: the slice reads what it needs itself, or reacts to an event
var customerName = await db.Customers.AsNoTracking()
    .Where(c => c.Id == customerId).Select(c => c.Name).SingleAsync(ct);

// ❌ WRONG: breaking a released contract in place
public sealed record Response(Guid OrderId, decimal Total);   // was: (Guid Id, int Total) in production

// ✅ CORRECT: add a V2 slice next to V1 and map both versions to the same domain
Features/Orders/PlaceOrder/V1/PlaceOrderV1.cs   // unchanged
Features/Orders/PlaceOrder/V2/PlaceOrderV2.cs   // new contract

// ❌ WRONG: one giant file or folder holding every endpoint of a feature
Features/Orders/OrdersEndpoints.cs   // 1,500 lines, 14 handlers

// ✅ CORRECT: one folder per use case, a small feature file that only maps
Features/Orders/OrdersFeature.cs
Features/Orders/PlaceOrder/PlaceOrder.cs
Features/Orders/CancelOrder/CancelOrder.cs

// ❌ WRONG: rules documented in a wiki and never enforced
// "Slices must not reference each other" (comment in README)

// ✅ CORRECT: the rule is a failing test
var result = Types.InAssembly(App).That().ResideInNamespaceStartingWith("Shop.Features.Orders")
    .ShouldNot().HaveDependencyOn("Shop.Features.Customers").GetResult();
Assert.True(result.IsSuccessful);

// ❌ WRONG: public handler classes and types leak out of the feature
public sealed class PlaceOrderHandler { }

// ✅ CORRECT: only the Map method is public; everything else is internal
internal sealed class Handler { }
public static RouteGroupBuilder MapPlaceOrder(this RouteGroupBuilder group) => group;
```

## Agent Gotchas

1. Agents recreate `Controllers/`, `Services/`, `Repositories/` folders inside a project and call it "slices". Organize by use case.
2. Agents add `IRepository<T>` and `IUnitOfWork` to every slice. Inject the `DbContext` unless a documented aggregate boundary needs a repository.
3. Agents create a shared `Dtos` folder and reuse DTOs across slices. Give every slice its own request and response.
4. Agents call one slice's handler from another through `ISender`. Use a domain event, a domain service, or a direct read instead.
5. Agents put all rules in handlers and end up with anemic aggregates. Move invariants into the domain.
6. Agents forget `MapGroup` and repeat auth, tags, and prefixes, then miss a `RequireAuthorization`. Put defaults on the group.
7. Agents hand-write logging, validation, and transaction code in every slice, or generate a log class per slice. Register `LoggingBehavior`, `ValidationBehavior`, and `TransactionBehavior` once and keep slices free of them. Use a static handler with filters only for a mediator-free service, and note the MediatR 13+ license.
8. Agents skip architecture tests. Add NetArchTest or ArchUnitNET rules in the first commit.
9. Agents mix DTO duplication anxiety with rule duplication. DTO duplication is acceptable; rule duplication is not.
10. Agents place `V2` code by editing `V1` DTOs. Add a new version folder and keep V1 stable.
11. Agents use public types for handlers, validators, and responses. Default to `internal` and public only what other assemblies need.
12. Agents call `SaveChangesAsync` twice in one slice. Use one commit per request and an outbox for events.
13. Agents use `Results.Ok(...)` untyped, which hides response types from OpenAPI. Use `TypedResults` and `Results<...>`.
14. Agents expand a slice into a mini-layered stack (controller, service, repository) inside its folder. Keep the slice flat: endpoint, validator, handler.
15. Agents split into modules or microservices too early. Slices in one project are enough until a boundary is proven.

## Prerequisites

- .NET 10+ SDK, C# 14++
- `FluentValidation.DependencyInjectionExtensions` 12.x (or the built-in `AddValidation()` for DataAnnotations)
- `Microsoft.EntityFrameworkCore` 10.x and `Npgsql.EntityFrameworkCore.PostgreSQL` 10.x
- `MediatR` 12.5.x or 13+ with a license decision (default; omit only for the mediator-free variant)
- `Asp.Versioning.Http` 8.x (for versioned groups)
- Tests: `xunit`, `Microsoft.AspNetCore.Mvc.Testing`, `Testcontainers.PostgreSql`, `Microsoft.Extensions.TimeProvider.Testing`
- Architecture tests: `NetArchTest.Rules` or `TngTech.ArchUnitNET.xUnit`

## Knowledge Sources

- Jimmy Bogard: vertical slice architecture, minimize coupling between slices and maximize coupling within a slice, choose approach per slice
- meysamhadeli/booking-microservices and booking-modular-monolith: vertical slice architecture with feature folders (endpoint registration details unverified)
- Derek Comartin (CodeOpinion): slices versus layers, cross-slice communication
- Oskar Dudycz (Architecture Weekly): vertical slices, CQRS, and semantic diffusion
- Milan Jovanovic: MediatR pipeline behaviors (logging, validation) applied to every slice in a vertical slice architecture
- Steve Smith (Ardalis): feature folders, architecture tests
- Microsoft Learn: minimal APIs route groups, organizing endpoints, built-in validation in .NET 10
- Not independently verified: events published from a `SavingChangesAsync` interceptor and the `DbContext` change detection of changes made by those handlers; exact matching semantics of NetArchTest `HaveDependencyOn` and `ResideInNamespaceStartingWith` across package versions; `ResideInNamespace(name, true)` signature in the installed ArchUnitNET version; group-level and endpoint-level `RequireAuthorization` policy combination order; `Asp.Versioning.Http` version number for .NET 10.

## Related Skills

- [cqrs](cqrs.md) - One slice is one command or one query
- [ddd](ddd.md) - Rules stay in the domain model
- [data-entity](data-entity.md) - Entity design behind slices
- [repository](repository.md) - When a repository is still justified
- [clean-architecture](clean-architecture.md) - Layered alternative and comparison
- [modular-monolith](modular-monolith.md) - Module boundaries above slices
- [microservice](microservice.md) - Extracting a slice group into a service
- [event-driven-architecture](event-driven-architecture.md) - Events between slices and modules
- [eventstore](eventstore.md) - Event-sourced slices
- [minimal-api-endpoint](../../dotnet-api/references/minimal-api-endpoint.md) - Endpoint form used in slices
- [mediatr](../../dotnet-api/references/mediatr.md) - Dispatching within a slice
- [fluent-validation](../../dotnet-api/references/fluent-validation.md) - Slice validators
- [problem-details](../../dotnet-api/references/problem-details.md) - Error responses
- [versioning](../../dotnet-api/references/versioning.md) - Version sets and sunset policy
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Slice tests through HTTP
- [unit-testing](../../dotnet-testing/references/unit-testing.md) - Domain and handler tests

## References

- [Jimmy Bogard: Vertical slice architecture](https://www.jimmybogard.com/vertical-slice-architecture/)
- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices)
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith)
- [Architecture Weekly: Vertical slices, CQRS, semantic diffusion](https://www.architecture-weekly.com/p/my-thoughts-on-vertical-slices-cqrs)
- [Microsoft Learn: Minimal APIs, route groups](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/route-handlers#route-groups)
- [Microsoft Learn: Minimal API responses and TypedResults](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/responses)
- [Microsoft Learn: Minimal API filters](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/min-api-filters)
- [NetArchTest on GitHub](https://github.com/BenMorris/NetArchTest)
- [ArchUnitNET on GitHub](https://github.com/TNG/ArchUnitNET)
- [Asp.Versioning on GitHub](https://github.com/dotnet/aspnet-api-versioning)
