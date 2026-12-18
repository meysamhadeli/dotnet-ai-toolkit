| Field | Value |
| --- | --- |
| name | minimal-api-endpoint |
| description | Production-grade ASP.NET Core Minimal API endpoints for .NET 10: IEndpoint modules, MapGroup, TypedResults unions, parameter binding, built-in AddValidation, endpoint filters, and WebApplicationFactory tests. Use when adding HTTP endpoints without controllers. |
| version | 1.0.0 |
| language | C# 14 |
| framework | .NET 10 |
| dependencies | Microsoft.AspNetCore.OpenApi, Microsoft.AspNetCore.Mvc.Testing (tests) |
| source | Microsoft Learn ASP.NET Core 10 docs; Milan Jovanovic; CodeWithMukesh; paraphrased guidance |

# Minimal API Endpoint

## Overview

Minimal APIs map HTTP routes to handler delegates with no controller base class. In .NET 10 they cover everything controllers do for a typical service: route groups, endpoint filters, typed results, built-in DataAnnotations validation, problem details, OpenAPI 3.1 metadata, and authorization policies.

Use this style for new services and vertical slices. Use controllers when the team already relies on MVC filters, model binders, or `[ApiController]` conventions. See [api-controller](api-controller.md).

Boundaries: the endpoint only translates HTTP to a command or query and back. Business rules belong in a handler, domain service, or aggregate. See [mediatr](mediatr.md) and [vertical-slice-architecture](../../dotnet-software-architecture/references/vertical-slice-architecture.md).

.NET 10 additions used here: `AddValidation()` for automatic DataAnnotations validation, `[SkipValidation]`, OpenAPI 3.1 metadata, and `TypedResults.ServerSentEvents`.

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Organize endpoints | `IEndpoint` module per feature | Registered by assembly scan, mapped once in `Program.cs` |
| Shared prefix, tags, auth | `app.MapGroup("/api/v1/orders")` | Filters and metadata on the group apply to every child |
| Return types | `Results<Ok<T>, NotFound>` with `TypedResults` | Compile-time contract and OpenAPI inference |
| Request validation | `AddValidation()` plus DataAnnotations on records | Failures return a 400 problem response before the handler runs |
| Complex validation | `IEndpointFilter` with FluentValidation | See [fluent-validation](fluent-validation.md) |
| Many parameters | `[AsParameters]` on a record | Keeps signatures short, binds simple types only |
| Cross-cutting logic | `AddEndpointFilter<T>()` | First registered runs outermost |
| Cancellation | `CancellationToken` parameter | Bound from `HttpContext.RequestAborted` |
| Streaming | `TypedResults.ServerSentEvents` | .NET 10, wraps `IAsyncEnumerable<T>` |

## Structure

```
src/Orders/
├── Features/
│   └── Orders/
│       ├── V1/
│       │   ├── CreateOrder.cs      // request record, handler, IEndpoint
│       │   ├── GetOrder.cs
│       │   └── ListOrders.cs
│       └── OrdersGroup.cs          // shared group configuration
├── Common/
│   ├── Endpoints/
│   │   ├── IEndpoint.cs
│   │   └── EndpointExtensions.cs
│   └── Filters/
│       ├── RequestLoggingFilter.cs
│       └── ValidationFilter.cs
└── Program.cs
```

## Template: Endpoint Module Discovery

One `IEndpoint` implementation per use case avoids a growing `Program.cs` and keeps each slice self-contained.

```csharp
// Common/Endpoints/IEndpoint.cs
public interface IEndpoint
{
    void MapEndpoint(IEndpointRouteBuilder app);
}

// Common/Endpoints/EndpointExtensions.cs
public static class EndpointExtensions
{
    public static IServiceCollection AddEndpoints(this IServiceCollection services, Assembly assembly)
    {
        ServiceDescriptor[] descriptors = assembly
            .DefinedTypes
            .Where(t => t is { IsAbstract: false, IsInterface: false } && t.IsAssignableTo(typeof(IEndpoint)))
            .Select(t => ServiceDescriptor.Transient(typeof(IEndpoint), t))
            .ToArray();

        services.TryAddEnumerable(descriptors);
        return services;
    }

    public static WebApplication MapEndpoints(this WebApplication app, RouteGroupBuilder? group = null)
    {
        IEndpointRouteBuilder builder = group is null ? app : group;

        foreach (var endpoint in app.Services.GetRequiredService<IEnumerable<IEndpoint>>())
        {
            endpoint.MapEndpoint(builder);
        }

        return app;
    }
}
```

## Template: Program.cs Wiring

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddEndpoints(typeof(Program).Assembly);
builder.Services.AddScoped<IOrderService, OrderService>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

var api = app.MapGroup("/api/v1")
    .AddEndpointFilter<RequestLoggingFilter>();

app.MapEndpoints(api);
app.Run();

// Makes the entry point visible to WebApplicationFactory<Program>
public partial class Program { }
```

## Template: Create and Get Endpoints

Request and response records, validation attributes, and the handler live in one file per use case.

```csharp
// Features/Orders/V1/CreateOrder.cs
public sealed record CreateOrderRequest(
    [property: Required, StringLength(36, MinimumLength = 1)] string CustomerId,
    [property: Required, MinLength(1)] IReadOnlyList<OrderLineRequest> Lines);

public sealed record OrderLineRequest(
    [property: Required] string Sku,
    [property: Range(1, 100)] int Quantity);

public sealed record OrderResponse(Guid Id, string CustomerId, string Status, decimal Total);

public sealed class CreateOrderEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapGroup("/orders")
            .WithTags("Orders")
            .RequireAuthorization()
            .MapPost("/", Handle)
            .WithName("CreateOrder")
            .WithSummary("Create an order");

    private static async Task<Results<Created<OrderResponse>, Conflict<ProblemDetails>>> Handle(
        CreateOrderRequest request,
        IOrderService orders,
        CancellationToken cancellationToken)
    {
        var result = await orders.CreateAsync(request, cancellationToken);

        return result.IsDuplicate
            ? TypedResults.Conflict(new ProblemDetails { Title = "Duplicate order", Status = 409 })
            : TypedResults.Created($"/api/v1/orders/{result.Order.Id}", result.Order);
    }
}
```

```csharp
// Features/Orders/V1/GetOrder.cs
public sealed class GetOrderEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapGroup("/orders")
            .WithTags("Orders")
            .RequireAuthorization()
            .MapGet("/{id:guid}", Handle)
            .WithName("GetOrder");

    private static async Task<Results<Ok<OrderResponse>, NotFound>> Handle(
        Guid id,
        IOrderService orders,
        CancellationToken cancellationToken)
    {
        var order = await orders.GetAsync(id, cancellationToken);

        return order is null ? TypedResults.NotFound() : TypedResults.Ok(order);
    }
}
```

## Template: Parameter Binding

Use `[AsParameters]` to group query, header, and service parameters in one record. Binding works for simple types only, not nested models.

```csharp
public sealed record ListOrdersQuery(
    [FromQuery] int Page = 1,
    [FromQuery] int PageSize = 20,
    [FromQuery] string[]? Status = null,
    [FromHeader(Name = "X-Tenant-Id")] string? TenantId = null);

app.MapGet("/orders", async (
    [AsParameters] ListOrdersQuery query,
    IOrderService orders,
    CancellationToken cancellationToken) =>
{
    var page = await orders.ListAsync(query.Page, Math.Clamp(query.PageSize, 1, 100), query.Status, cancellationToken);
    return TypedResults.Ok(page);
});
```

Custom types bind through a static `TryParse` (route and query) or `BindAsync` (anything on `HttpContext`). Keyed services bind with `[FromKeyedServices("stripe")] IPaymentGateway gateway`.

## Template: Endpoint Filters

```csharp
public sealed class RequestLoggingFilter(ILogger<RequestLoggingFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var path = context.HttpContext.Request.Path;
        var started = Stopwatch.GetTimestamp();

        var result = await next(context);

        logger.LogInformation("Handled {Path} in {Elapsed}ms", path, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return result;
    }
}

// FluentValidation variant for rules DataAnnotations cannot express
public sealed class ValidationFilter<T>(IValidator<T> validator) : IEndpointFilter where T : class
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (context.Arguments.OfType<T>().FirstOrDefault() is not { } argument)
            return TypedResults.Problem("Request body is required.", statusCode: StatusCodes.Status400BadRequest);

        var result = await validator.ValidateAsync(argument, context.HttpContext.RequestAborted);

        return result.IsValid ? await next(context) : TypedResults.ValidationProblem(result.ToDictionary());
    }
}
```

Filters run in registration order on the way in and reverse order on the way out: `Filter1 -> Filter2 -> Handler -> Filter2 -> Filter1`.

## Built-in Validation (.NET 10)

`AddValidation()` makes the framework validate bound parameters with DataAnnotations before the handler runs. A failure produces a 400 problem response, and nested members use paths such as `Lines[0].Quantity`. A source generator builds metadata for the assembly that calls `AddValidation()`, including endpoint parameter types. Types declared in another assembly need extra registration (see Microsoft Learn, "Register validation across assemblies").

- `[SkipValidation]` on a parameter, property, or type opts out.
- Implement `IValidatableObject` or a custom `ValidationAttribute` for cross-field rules.
- Unknown JSON properties are ignored by default. Set `JsonUnmappedMemberHandling.Disallow` on the JSON options when strict bodies are required.
- Customize the error body with an `IProblemDetailsService` or `CustomizeProblemDetails`. See [problem-details](problem-details.md).

## Edge Cases

- A `Results<...>` union accepts up to six result types. Split the endpoint if it needs more.
- Return `TypedResults.ServerSentEvents(...)`, not a raw `IAsyncEnumerable<SseItem<T>>`; the raw form serializes as JSON.
- Handlers that return only `string` or `IResult` carry no JSON metadata, so cookie auth redirects unauthenticated callers to login. Return a `TypedResults` type on API endpoints.
- On .NET 10, empty form strings bind to `null` for nullable value types inside `[FromForm]` complex models.

## Testing

Use `WebApplicationFactory<Program>` and replace external dependencies with fakes. See [integration-testing](../../dotnet-testing/references/integration-testing.md) for Testcontainers-backed databases.

```csharp
public sealed class OrderEndpointTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.AddScoped<IOrderService, InMemoryOrderService>();
            services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
        })).CreateClient();

    [Fact]
    public async Task Create_ValidRequest_Returns201WithLocation()
    {
        var request = new CreateOrderRequest("cust-1", [new("SKU-1", 2)]);

        var response = await _client.PostAsJsonAsync("/api/v1/orders", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
    }

    [Fact]
    public async Task Create_InvalidQuantity_Returns400ProblemWithFieldError()
    {
        var request = new CreateOrderRequest("cust-1", [new("SKU-1", 0)]);

        var response = await _client.PostAsJsonAsync("/api/v1/orders", request);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(problem);
        Assert.Contains(problem.Errors.Keys, key => key.Contains("Quantity"));
    }
}
```

Unit test handlers directly: they are static methods, so call them and pattern-match the `Results<...>` result through its `Result` property. See [unit-testing](../../dotnet-testing/references/unit-testing.md).

## Critical Rules

1. Declare `Results<...>` with `TypedResults` so the compiler and OpenAPI both see every response.
2. Group with `MapGroup` and set prefix, tags, authorization, and filters once, not per endpoint.
3. Give every endpoint a unique `.WithName` because it becomes the OpenAPI operation ID.
4. Keep handlers thin and delegate business rules to a handler or service, so they stay unit testable.
5. Always accept a `CancellationToken` and pass it down, so abandoned requests stop work.
6. Call `AddValidation()` when using DataAnnotations, otherwise attributes are silently ignored.
7. Use endpoint filters for cross-cutting logic, so handlers contain no repeated boilerplate.
8. Expose `public partial class Program { }` so integration tests can start the host.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: Lambdas with business logic in Program.cs
app.MapPost("/orders", async (CreateOrderRequest r, AppDbContext db) =>
{
    if (r.Lines.Sum(l => l.Quantity) > 100) return Results.BadRequest();
    db.Orders.Add(new Order(r));
    await db.SaveChangesAsync();
    return Results.Ok();
});

// ✅ CORRECT: Handler method calls the service or command via MediatR
app.MapPost("/orders", CreateOrder);
private static async Task<Results<Created<OrderResponse>, ValidationProblem>> CreateOrder(
    CreateOrderRequest request, ISender sender, CancellationToken ct) =>
    TypedResults.Created("/orders", await sender.Send(new CreateOrderCommand(request), ct));

// ❌ WRONG: Returning IResult (not type-safe)
private static async Task<IResult> GetOrder(Guid id, IOrderService orders)

// ✅ CORRECT: Explicit return type with TypedResults
private static async Task<Results<Ok<OrderResponse>, NotFound>> GetOrder(Guid id, IOrderService orders)

// ❌ WRONG: Reading the body manually from HttpContext
app.MapPost("/orders", async (HttpContext ctx) => await ctx.Request.ReadFromJsonAsync<CreateOrderRequest>());

// ✅ CORRECT: Let parameter binding deserialize the body
app.MapPost("/orders", (CreateOrderRequest request) => TypedResults.Ok(request));

// ❌ WRONG: No CancellationToken, work continues after the client disconnects
app.MapGet("/flights", async (IFlightService flights) => await flights.ListAsync());

// ✅ CORRECT: Pass the request token
app.MapGet("/flights", async (IFlightService flights, CancellationToken ct) => await flights.ListAsync(ct));

// ❌ WRONG: Repeating prefix, tags, and auth on every endpoint
app.MapGet("/api/v1/orders", ListOrders).WithTags("Orders").RequireAuthorization();
app.MapPost("/api/v1/orders", CreateOrder).WithTags("Orders").RequireAuthorization();

// ✅ CORRECT: Configure once on a route group
var orders = app.MapGroup("/api/v1/orders").WithTags("Orders").RequireAuthorization();
orders.MapGet("/", ListOrders);
orders.MapPost("/", CreateOrder);

// ❌ WRONG: Catching exceptions in the endpoint and returning ad hoc bodies
try { return TypedResults.Ok(await orders.GetAsync(id, ct)); }
catch (Exception ex) { return TypedResults.BadRequest(ex.Message); }

// ✅ CORRECT: Let the exception handler produce problem details
return TypedResults.Ok(await orders.GetAsync(id, ct));
```

---

## Agent Gotchas

1. Agents return `Results.Ok(...)` out of habit. Use `TypedResults` and declare the `Results<...>` union.
2. Agents forget `AddValidation()` and assume DataAnnotations run. Without it the attributes do nothing.
3. Agents put `[property: Required]` as plain `[Required]` on record parameters. Use the `property:` target so the attribute lands on the property.
4. Agents add `builder.Services.AddControllers()` to a Minimal API project. It is not required and adds MVC overhead.
5. Agents omit `public partial class Program { }`, so `WebApplicationFactory<Program>` fails to compile.
6. Agents bind complex nested objects with `[AsParameters]`. It supports simple types only.
7. Agents wrap `Created` with a hard-coded string URL. Build it from the route constant or use `LinkGenerator`.
8. Agents add `.Produces<T>()` next to a `Results<...>` return type. The union already declares the responses, so extra metadata only drifts out of sync.

## Prerequisites

- .NET 10 SDK and `Microsoft.AspNetCore.OpenApi`
- `Microsoft.AspNetCore.Mvc.Testing` and xUnit for the tests
- A service or MediatR handler layer behind the endpoints

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "Minimal APIs quick reference", "Parameter binding", "Handle errors in ASP.NET Core APIs", "Validation in ASP.NET Core" (ASP.NET Core 10 docs)
- Milan Jovanovic, "Minimal APIs in .NET - Complete Guide With Examples" (milanjovanovic.tech)
- Mukesh Murugan, "Minimal APIs in ASP.NET Core .NET 10 - Routing, Binding & Validation" (codewithmukesh.com)
- Microsoft Learn, "What's new in ASP.NET Core in .NET 10"

## Related Skills

- [api-controller](api-controller.md) - Controller-based alternative
- [openapi](openapi.md) - Documenting endpoints
- [problem-details](problem-details.md) - Error responses
- [versioning](versioning.md) - Versioned route groups
- [fluent-validation](fluent-validation.md) - Validation filter rules
- [mediatr](mediatr.md) - Dispatching requests from endpoints
- [authorization](authorization.md) - Policies on groups
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Hosting the API in tests

## References

- [Minimal APIs quick reference](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/overview)
- [Route handlers and route groups](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/route-handlers)
- [Parameter binding in Minimal APIs](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/parameter-binding)
- [Create responses in Minimal APIs](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/responses)
- [Validation in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/validation)
- [What's new in ASP.NET Core 10](https://learn.microsoft.com/en-us/aspnet/core/release-notes/aspnetcore-10.0)
