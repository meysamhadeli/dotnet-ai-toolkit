| Field | Value |
| --- | --- |
| name | vertical-slice-feature-layout |
| description | Folder and file layout for vertical slice features in Griffin services: Features/<Action>/V1 use case files, the marker type for assembly scanning, mapping registration, and read-model side files. Use when adding a feature or use case to a Griffin service. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.Core, Griffin.Web, Mapster, FluentValidation, MediatR |
| source | Griffin src/Core (ICommand, IQuery, IInternalCommand), src/Web/MinimalApiExtensions.cs; the Griffin reference layout for slices |
| verified_with | Griffin source (local checkout); Mapster; FluentValidation; MediatR; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Vertical Slice Feature Layout

## Overview

Each use case is one file under `Features/<Action>/V1/`. The file holds the command, its result, its domain event, the request and response DTOs, the minimal endpoint, the validator, and the handler. A change to one use case lands in one place. Features are grouped by action first, so the folder list reads as the service's capabilities. The concept and trade-offs are in [vertical-slice-architecture](../../dotnet-software-architecture/references/vertical-slice-architecture.md).

## Quick Reference

| Item | Location | Example |
| --- | --- | --- |
| Use case file | `Features/<Action>/V1/<Verb><Entity>.cs` | `Orders/Features/PlacingOrder/V1/PlaceOrder.cs` |
| Read-model side handler | `Features/<Action>/V1/<Verb><Entity>Projection.cs` or `...Mongo.cs` | `PlaceOrderMongo.cs` |
| Mapping registrations | `Features/<Entity>Mappings.cs` | `Orders/Features/OrderMappings.cs` |
| Assembly marker | `<Service>Root.cs` at the feature project root | `OrdersRoot.cs` |
| Aggregate | `Models/<Entity>.cs` | `Orders/Models/Order.cs` |
| Value object | `ValueObjects/<Name>.cs` | `Quantity.cs` |
| Custom exception | `Exceptions/<Name>Exception.cs` | `InsufficientStockException.cs` |

## Decision Guide

| Code is | Place it |
| --- | --- |
| Used by one feature only | In that feature's folder |
| Used by several features in one module | In the module's shared folder |
| Infrastructure registration | In `Extensions/` |
| Needed by another module | Expose through an integration event or a public contract, never a feature type |

## Structure

```
Orders/                                        // feature project
├── OrdersRoot.cs                              // empty marker
├── Orders/
│   ├── Features/
│   │   ├── OrderMappings.cs
│   │   ├── PlacingOrder/
│   │   │   └── V1/
│   │   │       ├── PlaceOrder.cs              // command, event, DTOs, endpoint, validator, handler
│   │   │       └── PlaceOrderMongo.cs         // internal command that writes the read model
│   │   └── CancellingOrder/
│   │       └── V1/
│   │           └── CancelOrder.cs
│   ├── Models/Order.cs
│   ├── ValueObjects/Quantity.cs
│   └── Exceptions/InsufficientStockException.cs
├── Data/OrdersDbContext.cs
└── OrderEventMapper.cs
```

## Templates

Illustrative template, not sample code.

Use case file. Everything for one use case sits together:

```csharp
namespace Orders.Orders.Features.PlacingOrder.V1;

public sealed record PlaceOrder(Guid CustomerId, string Sku, int Quantity)
    : ICommand<PlaceOrderResult>;

public sealed record PlaceOrderResult(Guid OrderId);

public sealed record OrderPlacedDomainEvent(Guid MessageId, Guid OrderId, Guid CustomerId, DateTime PlacedAt)
    : IDomainEvent;

public sealed record PlaceOrderRequestDto(Guid CustomerId, string Sku, int Quantity);

public sealed record PlaceOrderResponseDto(Guid OrderId);

public sealed class PlaceOrderEndpoint : IMinimalEndpoint
{
    public IEndpointRouteBuilder MapEndpoint(IEndpointRouteBuilder builder)
    {
        // Full endpoint shape is in minimal-endpoint-discovery.
        return builder;
    }
}

public sealed class PlaceOrderValidator : AbstractValidator<PlaceOrder>
{
    public PlaceOrderValidator()
    {
        RuleFor(x => x.CustomerId).NotEmpty().WithMessage("CustomerId must not be empty.");
        RuleFor(x => x.Quantity).GreaterThan(0).WithMessage("Quantity must be at least 1.");
    }
}

internal sealed class PlaceOrderCommandHandler : ICommandHandler<PlaceOrder, PlaceOrderResult>
{
    public Task<PlaceOrderResult> Handle(PlaceOrder command, CancellationToken cancellationToken)
    {
        // Create the aggregate, add it to the repository or DbContext, return the result.
        throw new NotImplementedException();
    }
}
```

Marker type at the feature project root:

```csharp
namespace Orders;

public sealed class OrdersRoot;
```

Mapping registration for Mapster:

```csharp
public sealed class OrderMappings : IRegister
{
    public void Register(TypeAdapterConfig config)
    {
        config.NewConfig<PlaceOrderRequestDto, PlaceOrder>();
    }
}
```

Query use case file. Queries use `IQuery<T>` and `IQueryHandler<TQuery, TResponse>`:

```csharp
namespace Orders.Orders.Features.GettingOrder.V1;

public sealed record GetOrder(Guid OrderId) : IQuery<OrderDto>;

public sealed record OrderDto(Guid OrderId, string Status, int Quantity);

public sealed class GetOrderEndpoint : IMinimalEndpoint
{
    public IEndpointRouteBuilder MapEndpoint(IEndpointRouteBuilder builder)
    {
        builder.MapGet("/orders/{orderId:guid}", GetOrder)
            .WithName("GetOrder")
            .Produces<OrderDto>();

        return builder;
    }

    private static async Task<IResult> GetOrder(
        Guid orderId,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetOrder(orderId), cancellationToken);
        return TypedResults.Ok(result);
    }
}

internal sealed class GetOrderHandler(OrdersDbContext db) : IQueryHandler<GetOrder, OrderDto>
{
    public async Task<OrderDto> Handle(GetOrder query, CancellationToken cancellationToken)
    {
        var order = await db.Orders
            .Where(o => o.Id == query.OrderId)
            .Select(o => new OrderDto(o.Id, o.Status, o.Quantity))
            .FirstOrDefaultAsync(cancellationToken);

        return order ?? throw new NotFoundException($"Order {query.OrderId} was not found.");
    }
}
```

Internal command that writes the read model. `InternalCommand` is a record that is both an `IEvent` and an `ICommand`:

```csharp
namespace Orders.Orders.Features.PlacingOrder.V1;

public sealed record PlaceOrderMongo : InternalCommand
{
    public Guid OrderId { get; init; }
}

internal sealed class PlaceOrderMongoHandler(
    IMongoRepository<OrderView, Guid> views) : ICommandHandler<PlaceOrderMongo>
{
    public async Task Handle(PlaceOrderMongo command, CancellationToken cancellationToken)
    {
        await views.AddAsync(new OrderView { Id = command.OrderId }, cancellationToken);
    }
}
```

Feature-specific exception. Use `BadRequestException` or a subclass when the input is wrong, and `NotFoundException` when an entity is missing:

```csharp
public sealed class InsufficientStockException(string message)
    : BadRequestException(message);
```

Registration of the slice pieces in the composition root:

```csharp
builder.Services.AddCustomVersioning();
builder.AddMinimalEndpoints(assemblies: typeof(OrdersRoot).Assembly);
builder.Services.AddCustomMapster(typeof(OrdersRoot).Assembly);
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblies(typeof(OrdersRoot).Assembly);
});
```

## Edge Cases

- A command with no result implements `ICommand`, which derives from `ICommand<Unit>`. Its handler implements `ICommandHandler<TCommand>`.
- A command with a result implements `ICommand<TResult>`, and a query implements `IQuery<TResult>`. `IQueryHandler<TQuery, TResponse>` and `ICommandHandler<TCommand, TResponse>` both derive from `IRequestHandler<,>`.
- `ICommand<out T>` and `IQuery<out T>` declare `where T : notnull`, so a nullable or void-like result is not a legal type argument. Use `ICommand` when there is no result.
- `InternalCommand` is a record that implements `IInternalCommand` and `ICommand`. A feature can publish it as an event to local handlers without a controller or endpoint.
- `AddMinimalEndpoints` scans classes assignable to `IMinimalEndpoint` with Scrutor `RegistrationStrategy.Append` and lifetime `Scoped` by default. Two classes can map the same route; both are registered, and routing fails at runtime.
- `AddCustomMapster` scans `TypeAdapterConfig.GlobalSettings` and registers one singleton `IMapper`. Mapping state is global to the process.
- `MapEndpoint` receives the `IEndpointRouteBuilder` from `MapMinimalEndpoints` and returns it. Return the same instance; do not build a second `WebApplication` there.
- A `V2` folder sits beside `V1` under the same action folder: `Features/PlacingOrder/V1` and `Features/PlacingOrder/V2`.
- A feature file holds several types, only the endpoint class is `public` where tests need it. The handler, validator, and command are reachable through MediatR or the endpoint.
- The feature project's marker type is a class, not a struct. Any type in the assembly is enough; the class gives it a stable name.

## Testing

- Unit-test a handler by constructing it directly with its dependencies. Pipeline behaviors do not run in that case.
- Integration-test the full endpoint through the TestBase fixture. See [testbase-integration-tests](testbase-integration-tests.md).

### Handler unit test

Construct the handler with fakes for its dependencies and assert the result. Pipeline behaviors do not run. The template handler is `internal`, so test through the endpoint unless the test project has `InternalsVisibleTo` (unverified).

```csharp
var handler = new PlaceOrderCommandHandler();
var result = await handler.Handle(new PlaceOrder(Guid.NewGuid(), "SKU-1", 2), CancellationToken.None);

Assert.NotEqual(Guid.Empty, result.OrderId);
```

### Endpoint integration test

Use `TestWriteBase` with a `TestWriteFixture`, post a valid body, then check the stored row with `ExecuteDbContextAsync`. The route is a placeholder.

```csharp
var response = await Fixture.HttpClient.PostAsJsonAsync("/orders", new PlaceOrderRequestDto(Guid.NewGuid(), "SKU-1", 2));

Assert.True(response.IsSuccessStatusCode);
```

### Discovery check

A feature whose assembly is missing from `AddMinimalEndpoints` is never mapped, so its route returns 404. For a route that needs no seeded data, assert that the status is not 404 to catch a missed assembly.

### Endpoint test for a query

```csharp
var response = await Fixture.HttpClient.GetAsync($"/orders/{seededOrderId}");

response.EnsureSuccessStatusCode();
var dto = await response.Content.ReadFromJsonAsync<OrderDto>();
Assert.Equal(seededOrderId, dto!.OrderId);
```

### Missing entity returns 404

```csharp
var response = await Fixture.HttpClient.GetAsync($"/orders/{Guid.NewGuid()}");

Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
```

### Validation runs through the endpoint

Post an invalid body and assert 400, then assert that no row was written. This proves the validator is registered for the assembly:

```csharp
var response = await Fixture.HttpClient.PostAsJsonAsync(
    "/orders", new PlaceOrderRequestDto(Guid.Empty, "SKU-1", 0));

Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
```

### Mapping profile test

Resolve `IMapper` and assert one mapping, so a missed assembly in `AddCustomMapster` fails the test:

```csharp
var mapper = Fixture.ServiceProvider.GetRequiredService<IMapper>();
var command = mapper.Map<PlaceOrder>(new PlaceOrderRequestDto(Guid.NewGuid(), "SKU-1", 2));
Assert.Equal("SKU-1", command.Sku);
```

## Critical Rules

1. One use case per file. Keep the command, result, event, DTOs, endpoint, validator, and handler together.
2. Put the version in the folder path (`V1`) and in the endpoint's `HasApiVersion`.
3. Keep one marker type at the project root and pass its assembly to `AddMinimalEndpoints`, `AddValidatorsFromAssembly`, `AddCustomMapster`, `AddEventStore`, and `AddCustomWolverine`.
4. Write read models in a separate `...Mongo.cs` or `...Projection.cs` file, through an internal command. Do not write read models from the endpoint.
5. Keep aggregates in `Models/`. Let them raise domain events from their own methods.
6. Name files after the verb and entity, for example `PlaceOrder`, `CancelOrder`.
7. Implement `ICommandHandler`, not the raw MediatR handler, so the Griffin pipeline applies.
8. Pass the feature assembly explicitly to `AddMinimalEndpoints`, `AddCustomMapster`, `AddEventStore`, and `AddCustomWolverine`. Do not rely on their defaults.
9. Map endpoints once, with `app.MapMinimalEndpoints()` on the built app. Do not call `MapEndpoint` from other code.
10. Keep `MapEndpoint` to route mapping and one send. Put branching and persistence in the handler.
11. Keep one folder per API version. Griffin's `AddCustomVersioning` reads `api-version` from the header or the URL segment. Add `V2/` rather than editing `V1/` in place.
12. Put Mapster profiles in the feature folder as `IRegister` types, and pass the assembly to `AddCustomMapster`, which calls `TypeAdapterConfig.Scan(assemblies)` (verified in `Mapster/Extensions.cs`).
13. Use `ICommand` for a command with no result and `ICommand<TResult>` for one with a result. The no-result handler is `ICommandHandler<TCommand>`, which returns `Unit`.
14. Use `IQuery<TResult>` for reads. Keep a query handler free of aggregate mutation and side effects.
15. Keep one endpoint class per use case file. Two classes that map the same route fail at runtime, not at startup.
16. Return `TypedResults` from endpoint delegates so the response type is part of the signature.
17. Raise a feature exception type from the handler, and let ProblemDetails map it. Do not build error responses in the endpoint.
18. Put a read-model write in its own internal command file (`...Mongo.cs` or `...Projection.cs`), not in the endpoint delegate.

## Anti-Patterns

❌ WRONG: one `OrderService` class with every order operation.

✅ CORRECT: one feature file per use case, each with its own handler.

❌ WRONG: a shared `Dtos/` folder used by every feature.

✅ CORRECT: DTOs and the command live beside the endpoint that uses them.

❌ WRONG: an endpoint that calls `DbContext` directly.

✅ CORRECT: the endpoint maps the request to a command, sends it through MediatR, and maps the result.

❌ WRONG: a handler implementing `IRequestHandler` directly, which drops the Griffin command contract.

```csharp
public class PlaceOrderHandler : IRequestHandler<PlaceOrder, PlaceOrderResult> { }
```

✅ CORRECT: `ICommandHandler<PlaceOrder, PlaceOrderResult>`. The behaviors constrain `IRequest<TResponse>`, so they apply either way; the typed contract is the convention.

❌ WRONG: a mapping configured in `Program.cs`, far from the feature.

```csharp
TypeAdapterConfig.GlobalSettings.NewConfig<PlaceOrderRequestDto, PlaceOrder>();
```

✅ CORRECT: an `IRegister` class in the feature folder, passed to `AddCustomMapster`.

❌ WRONG: one endpoint class that maps several use cases.

```csharp
public sealed class OrdersEndpoints : IMinimalEndpoint { /* maps PlaceOrder and CancelOrder */ }
```

✅ CORRECT: one `IMinimalEndpoint` per use case file.

❌ WRONG: a feature that uses another module's feature type.

```csharp
using Inventory.Features.ReservingStock.V1;
```

✅ CORRECT: an integration event contract in a shared contracts project, as in [wolverine-integration-events](wolverine-integration-events.md).

❌ WRONG: editing `V1/PlaceOrder.cs` in place for a breaking change.

✅ CORRECT: add `Features/PlacingOrder/V2/PlaceOrder.cs` and keep `V1` until clients move.

❌ WRONG: an endpoint delegate that writes to the database and returns a result.

```csharp
builder.MapPost("/orders", async (PlaceOrderRequestDto dto, OrdersDbContext db) =>
{
    db.Orders.Add(new Order(dto.CustomerId, dto.Sku, dto.Quantity));
    await db.SaveChangesAsync();
    return Results.Ok();
});
```

✅ CORRECT: map the DTO to a command, send it through MediatR, and return `TypedResults`.

❌ WRONG: a command with no result declared as `ICommand<Unit>`.

```csharp
public sealed record CancelOrder(Guid OrderId) : ICommand<Unit>;  // use ICommand
```

✅ CORRECT: `public sealed record CancelOrder(Guid OrderId) : ICommand;` and `ICommandHandler<CancelOrder>`.

❌ WRONG: a query handler that saves changes.

```csharp
internal sealed class GetOrderHandler(OrdersDbContext db) : IQueryHandler<GetOrder, OrderDto>
{
    public async Task<OrderDto> Handle(GetOrder q, CancellationToken ct)
    {
        db.Orders.Remove(await db.Orders.FirstAsync(ct));  // a read wrote
        return new OrderDto(q.OrderId, "", 0);
    }
}
```

✅ CORRECT: reads only in a query handler. Mutations belong in a command handler.

❌ WRONG: a feature type from another module in a `using`.

✅ CORRECT: a contract in a shared project, as in [wolverine-integration-events](wolverine-integration-events.md).

## Agent Gotchas

- Griffin's behaviors constrain `IRequest<TResponse>` (verified in source; see [cqrs-pipeline-behaviors](cqrs-pipeline-behaviors.md)), so a handler on the raw MediatR interface still runs them. The convention is `ICommandHandler` and `IQueryHandler` for a shared vocabulary.
- The marker type must live in the project whose handlers it scans. Moving a feature to another project means moving the marker, or passing the new assembly.
- Mapster registrations are discovered only from the assemblies passed to `AddCustomMapster`.
- The marker type is a convention. Griffin takes an `Assembly`, so any type in the feature assembly works.
- `AddMinimalEndpoints` with no assemblies scans the referenced assemblies of the calling assembly. Passing assemblies narrows the scan.
- `IMinimalEndpoint` classes are registered as scoped by default (the `lifetime` parameter). Keep them free of singleton state.
- `AddValidatorsFromAssembly` is a FluentValidation call that Griffin does not make. See [validation-behavior](validation-behavior.md) for registration.
- `ICommand<T>` and `IQuery<T>` constrain `where T : notnull`. `Unit` or a record result is fine; a nullable result type is not.
- `ICommandHandler<TCommand>` is the no-result handler interface; it derives from `ICommandHandler<TCommand, Unit>`. A handler that returns a value uses the two-parameter version.
- `InternalCommand` is a record, so it has value equality and can be published as a local event. Adding `init` properties keeps it a record.
- `AddCustomMapster` registers a single `IMapper` singleton built from `TypeAdapterConfig.GlobalSettings`. A mapping configured in one assembly scan is visible everywhere.
- `AddMinimalEndpoints` uses Scrutor `RegistrationStrategy.Append`. Re-registering the same endpoint class adds a duplicate registration.
- `MapEndpoint` must return the builder it received. The scan ignores a returned alternate route builder, so a route mapped on a new builder is lost.
- The default scan with no assemblies uses the calling assembly's referenced assemblies and application part assemblies. Passing `typeof(OrdersRoot).Assembly` is narrower and predictable.
- A read-model projection that runs in its own handler cannot rely on the write path's transaction; make it idempotent.

## Prerequisites

- Griffin.Core and Griffin.Web referenced by the service
- A marker type in the feature project
- `AddMinimalEndpoints`, `AddCustomMapster`, and MediatR registration call the feature assembly
- Mapster and FluentValidation packages referenced by the feature project

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin using vertical slices and feature folders.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin using vertical slices.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin using vertical slices.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/Core/README.md` (CQRS contracts)
- Griffin `src/Web/README.md` (endpoint discovery)
- [Vertical slice architecture](../../dotnet-software-architecture/references/vertical-slice-architecture.md) in this toolkit

## Related Skills

- [module-map-and-registration](module-map-and-registration.md)
- [minimal-endpoint-discovery](minimal-endpoint-discovery.md)
- [cqrs-pipeline-behaviors](cqrs-pipeline-behaviors.md)
- [domain-events-and-mapping](domain-events-and-mapping.md)

## Additional Links

- [Griffin repository](https://github.com/meysamhadeli/griffin)
