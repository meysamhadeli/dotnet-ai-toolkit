| Field | Value |
| --- | --- |
| name | minimal-endpoint-discovery |
| description | Griffin.Web endpoint discovery with IMinimalEndpoint, AddMinimalEndpoints and MapMinimalEndpoints, API versioning per endpoint, endpoint metadata for OpenAPI, the middleware order endpoints need, and current-user access. Use when adding or changing an HTTP endpoint in a Griffin service. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.Web, Griffin.OpenApi, Asp.Versioning.Http, MediatR, Mapster |
| source | Griffin src/Web/MinimalApiExtensions.cs, CorrelationExtensions.cs, CurrentUserProvider.cs, ApiVersioningExtensions.cs, src/Web/README.md; src/OpenApi/Extensions.cs, src/OpenApi/README.md |
| verified_with | Griffin source (local checkout); .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Minimal Endpoint Discovery

## Overview

An endpoint is a class that implements `IMinimalEndpoint` and maps its routes in `MapEndpoint`. `AddMinimalEndpoints` scans the assemblies it receives and registers each concrete `IMinimalEndpoint` with the chosen lifetime (scoped by default). `MapMinimalEndpoints` then calls every endpoint once. A new endpoint needs no manual registration. The endpoint converts HTTP input to a command or query, sends it through MediatR, and maps the result to a response. General Minimal API guidance is in [minimal-api-endpoint](../../dotnet-api/references/minimal-api-endpoint.md).

## Quick Reference

| Concern | Griffin or ASP.NET API | Notes |
| --- | --- | --- |
| Discovery | `builder.AddMinimalEndpoints(assemblies: ...)` | Registers each concrete `IMinimalEndpoint`. Default lifetime is scoped. |
| Mapping | `app.MapMinimalEndpoints()` | Call once, after middleware. |
| Versioning | `AddCustomVersioning()`, `NewApiVersionSet(...)`, `HasApiVersion(1.0)` | Header or URL segment. |
| Correlation | `app.UseCorrelationId()`, `context.GetCorrelationId()` | Stores the ID in `HttpContext.Items`. |
| Current user | `ICurrentUserProvider.GetCurrentUserId()` | Returns `long?`, but the source returns `0` when the claim is missing or not numeric. |
| Authorization | `RequireAuthorization("ApiScope")` | See [jwt-scopes-and-auth](jwt-scopes-and-auth.md). |
| OpenAPI | `WithName`, `WithSummary`, `WithDescription`, `WithOpenApi()` | See the OpenAPI section. |
| Responses | `Results.Ok(response)`, `Produces<T>()`, `ProducesProblem(400)` | Errors come from ProblemDetails. |
| Lifetime | `AddMinimalEndpoints(ServiceLifetime.X, assemblies)` | The lifetime is the first argument and is optional. Scoped is the default. |
| Endpoint scope | `MapMinimalEndpoints()` creates one scope and never disposes it | Source: `src/Web/MinimalApiExtensions.cs`. |
| Default version | `AddCustomVersioning()` sets 1.0 and reads the `api-version` header or a URL segment | Requests without a version run as 1.0. |
| OpenAPI documents | `AddAspnetOpenApi()` registers only `v1` | The version list is hard-coded in source. |
| Correlation response | Not written by Griffin | Add your own middleware (see Templates). |
| Current user registration | `AddHttpContextAccessor()` and `AddScoped<ICurrentUserProvider, CurrentUserProvider>()` | Griffin does not register either one. |

## Decision Guide

| Situation | Action |
| --- | --- |
| New use case with HTTP entry point | One `IMinimalEndpoint` class in the feature folder |
| Route needs a caller identity | `RequireAuthorization` and `ICurrentUserProvider` |
| Route is public | Omit `RequireAuthorization`, and state why in the PR |
| Breaking response change | New `HasApiVersion` on a new endpoint, keep the old one |
| Endpoint needs a different base path | Set it in the service, since Griffin does not define one |
| Endpoint needs per-request scoped services | Take them as lambda parameters, not constructor parameters |
| Swagger and Scalar must stay off in production | Guard `UseAspnetOpenApi()` with `IsDevelopment()` in the service |
| Clients need the correlation ID back | Add response-header middleware in the service |
| Several OpenAPI documents, one per version | Unverified. Griffin registers only `v1`. Check before promising it. |

## Structure

```
Orders/Orders/Features/PlacingOrder/V1/PlaceOrder.cs   // IMinimalEndpoint lives beside its command
Orders.Api/Program.cs                                  // AddInfrastructure, UseInfrastructure, MapMinimalEndpoints
```

### Startup sequence

1. `AddMinimalEndpoints` runs during builder setup. It appends one Scrutor registration per concrete `IMinimalEndpoint` (`src/Web/MinimalApiExtensions.cs`).
2. `AddCustomVersioning` configures `ApiVersioningOptions`. It must run before `Build()`.
3. `UseCorrelationId` runs as middleware on each request.
4. `MapMinimalEndpoints` creates one scope, resolves every endpoint from it, and calls `MapEndpoint` once for each. It does not dispose the scope.
5. Middleware that guards routes (authentication, authorization, error handling) is added in `UseInfrastructure`, before `MapMinimalEndpoints` is called, as the Web README shows.

## Templates

Illustrative template, not sample code.

Endpoint class:

```csharp
public sealed class PlaceOrderEndpoint : IMinimalEndpoint
{
    public IEndpointRouteBuilder MapEndpoint(IEndpointRouteBuilder builder)
    {
        var versionSet = builder.NewApiVersionSet("Orders").Build();

        builder.MapPost("/api/orders", async (
                PlaceOrderRequestDto request,
                IMediator mediator,
                IMapper mapper,
                CancellationToken cancellationToken) =>
            {
                var command = mapper.Map<PlaceOrder>(request);
                var result = await mediator.Send(command, cancellationToken);
                return Results.Ok(mapper.Map<PlaceOrderResponseDto>(result));
            })
            .RequireAuthorization("ApiScope")
            .WithName("PlaceOrder")
            .WithApiVersionSet(versionSet)
            .HasApiVersion(1.0)
            .Produces<PlaceOrderResponseDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Place an order")
            .WithDescription("Places an order for a SKU and quantity.")
            .WithOpenApi();

        return builder;
    }
}
```

Program.cs order. Middleware runs before endpoints are mapped:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddInfrastructure();

var app = builder.Build();
app.UseInfrastructure();          // correlation, ProblemDetails, authentication, authorization
app.MapMinimalEndpoints();
app.Run();
```

Current-user services, as in the Web README quick start:

```csharp
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserProvider, CurrentUserProvider>();
```

Discovery with an explicit lifetime. Use `Transient` or `Singleton` only when the endpoint has no scoped dependency:

```csharp
builder.AddMinimalEndpoints(ServiceLifetime.Transient, typeof(OrdersRoot).Assembly);
```

Guarded OpenAPI. Griffin's `UseAspnetOpenApi()` maps the document, Swagger UI, and Scalar with no environment check:

```csharp
if (app.Environment.IsDevelopment())
{
    app.UseAspnetOpenApi();
}
```

Correlation ID echoed to the response. Griffin reads the request header `correlationId` and writes nothing back:

```csharp
app.UseCorrelationId();

app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Correlation-Id"] = context.GetCorrelationId().ToString();
        return Task.CompletedTask;
    });

    await next();
});
```

Endpoint that takes a scoped service as a lambda parameter, so it resolves per request:

```csharp
public sealed class ListOrdersEndpoint : IMinimalEndpoint
{
    public IEndpointRouteBuilder MapEndpoint(IEndpointRouteBuilder builder)
    {
        builder.MapGet("/api/orders", async (IMediator mediator, CancellationToken cancellationToken) =>
                Results.Ok(await mediator.Send(new ListOrders(), cancellationToken)))
            .RequireAuthorization("ApiScope")
            .WithName("ListOrders");

        return builder;
    }
}
```

Reading the current user inside a handler or endpoint:

```csharp
internal sealed class PlaceOrderCommandHandler(ICurrentUserProvider currentUser)
    : ICommandHandler<PlaceOrder, PlaceOrderResult>
{
    public Task<PlaceOrderResult> Handle(PlaceOrder command, CancellationToken cancellationToken)
    {
        var userId = currentUser.GetCurrentUserId();
        if (userId is not > 0)
            throw new UnauthorizedAccessException("The caller has no user id claim.");

        // Use userId in the aggregate or the command result.
        throw new NotImplementedException();
    }
}
```

## OpenAPI

- `AddAspnetOpenApi()` registers the `v1` document with a bearer security scheme.
- `UseAspnetOpenApi()` maps the JSON document, Swagger UI, and Scalar. Restrict it to Development unless the API is public.
- Each extra API version needs its own document. Register it with the same version name that the versioning reports.

## Testing

- Call the endpoint through the TestBase fixture's `HttpClient`. See [testbase-integration-tests](testbase-integration-tests.md).
- Assert the status code, and the `application/problem+json` body for error cases.
- `TestWriteFixture<TEntryPoint, TWContext>` (EF Core) and `TestReadFixture<TEntryPoint, TRContext>` (Mongo) both expose `HttpClient`. Use `TestWriteBase<TEntryPoint, TWContext>` as the test base class.
- Check persisted state after the call with `Fixture.ExecuteDbContextAsync`, not with the endpoint's response.

### Endpoint test

Illustrative test, not sample code.

```csharp
public sealed class PlaceOrderEndpointTests(TestWriteFixture<Program, OrdersDbContext> fixture, ITestOutputHelper output)
    : TestWriteBase<Program, OrdersDbContext>(fixture, output)
{
    [Fact]
    public async Task Invalid_quantity_returns_problem_json()
    {
        var response = await Fixture.HttpClient.PostAsJsonAsync("/api/orders", new { sku = "A-1", quantity = 0 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
```

### Routing and auth tests

Illustrative test, not sample code.

```csharp
[Fact]
public async Task Route_without_token_returns_401()
{
    var response = await Fixture.HttpClient.PostAsJsonAsync("/api/orders", new { sku = "A-1", quantity = 1 });

    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
}

[Fact]
public void Every_endpoint_class_is_registered()
{
    var endpoints = Fixture.ServiceProvider.GetServices<IMinimalEndpoint>().ToList();

    Assert.Equal(typeof(OrdersRoot).Assembly.GetTypes().Count(t => typeof(IMinimalEndpoint).IsAssignableFrom(t) && t.IsClass && !t.IsAbstract), endpoints.Count);
}
```

- The 401 expectation assumes the Jwt scheme rejects a missing token. Runtime behavior is unverified here.
- Assert `api-supported-versions` on a versioned route. `AddCustomVersioning` sets `ReportApiVersions` to true (source).
- Start the test host with `ASPNETCORE_ENVIRONMENT=test`. Griffin's Wolverine extension then stubs external transports (`src/Wolverine/Extensions.cs`).
- Check the Production behavior of OpenAPI in a separate host, so the guard in the service is covered.

## Critical Rules

1. Implement `IMinimalEndpoint` in the feature file that owns the use case. Discovery is automatic.
2. Pass the service's assembly to `AddMinimalEndpoints`, and call `MapMinimalEndpoints` once.
3. Map endpoints after middleware, so authentication and error handling apply to every route.
4. Set `RequireAuthorization` on every route that is not public.
5. Set a version on every route with `WithApiVersionSet` and `HasApiVersion`.
6. Keep request DTOs at the edge. The command carries the business intent.
7. Declare `Produces` and `ProducesProblem`, so OpenAPI describes the real contract.
8. Treat a `GetCurrentUserId()` result of `0` as unauthenticated. The source never returns `null`.
9. Inject only singleton or transient services into the endpoint constructor. Scoped services are captured by the startup scope.
10. Read the correlation ID with `GetCorrelationId()`, not from `HttpContext.Items`.
11. Pass the feature assembly to `AddMinimalEndpoints`. A call without assemblies scans referenced assemblies.
12. Call `AddCustomVersioning()` on `builder.Services` before `Build()`. It returns `void`, so it cannot chain.
13. Register `ICurrentUserProvider` as scoped, with `AddHttpContextAccessor()`. Griffin registers neither.
14. Take per-request services as lambda parameters, not constructor parameters, in every endpoint.
15. Call `UseCorrelationId()` before any code that reads the correlation ID.
16. Add your own middleware to return the correlation ID when clients need it. Griffin only reads the request header.
17. Guard `UseAspnetOpenApi()` with `IsDevelopment()`, because Griffin maps the documents unconditionally.
18. Keep the default Scoped lifetime unless the endpoint has no scoped dependency. Then pass the lifetime explicitly.
19. Validate the `correlationId` request header before the pipeline when clients are untrusted. A non-GUID value makes `GetCorrelationId()` throw `FormatException`.

## Anti-Patterns

❌ WRONG: registering each endpoint by hand in `Program.cs`.

✅ CORRECT: one `IMinimalEndpoint` class per use case, discovered by `AddMinimalEndpoints`.

❌ WRONG: calling `MapMinimalEndpoints()` more than once.

✅ CORRECT: call it once, after all middleware.

❌ WRONG: checking the user id for null only. The source returns `0`, not `null`, when the claim is missing.

```csharp
var userId = currentUser.GetCurrentUserId() ?? throw new UnauthorizedAccessException();
```

✅ CORRECT: treat `0` as unauthenticated.

```csharp
var userId = currentUser.GetCurrentUserId();
if (userId is not > 0) return Results.Unauthorized();
```

❌ WRONG: injecting a scoped service such as a DbContext into the endpoint constructor.

```csharp
public sealed class PlaceOrderEndpoint(OrdersDbContext db) : IMinimalEndpoint
```

✅ CORRECT: take the service as a lambda parameter, so it resolves from the request scope.

❌ WRONG: reading the correlation ID from `HttpContext.Items`.

```csharp
var id = context.Items["correlationId"];
```

✅ CORRECT: `var id = context.GetCorrelationId();`

❌ WRONG: calling `AddMinimalEndpoints()` with no assemblies in a service that has feature assemblies.

```csharp
builder.AddMinimalEndpoints();
```

✅ CORRECT: `builder.AddMinimalEndpoints(assemblies: typeof(OrdersRoot).Assembly);`

❌ WRONG: calling `UseAspnetOpenApi()` without a check. Griffin maps the document, Swagger UI, and Scalar with no environment test.

```csharp
app.UseAspnetOpenApi();
```

✅ CORRECT: guard the call in the service.

```csharp
if (app.Environment.IsDevelopment())
{
    app.UseAspnetOpenApi();
}
```

❌ WRONG: a singleton endpoint that takes the scoped `ICurrentUserProvider` in its constructor. The Web README registers the provider as scoped, so the singleton captures it.

```csharp
builder.AddMinimalEndpoints(ServiceLifetime.Singleton, typeof(OrdersRoot).Assembly);

public sealed class GetMeEndpoint(ICurrentUserProvider currentUser) : IMinimalEndpoint
```

✅ CORRECT: keep the endpoint scoped and take the provider as a lambda parameter.

```csharp
builder.MapGet("/me", (ICurrentUserProvider currentUser) => Results.Ok(currentUser.GetCurrentUserId()));
```

❌ WRONG: calling `GetCorrelationId()` without `UseCorrelationId()`. With no stored value, each call returns a new GUID.

```csharp
app.MapGet("/ping", (HttpContext context) => context.GetCorrelationId());
```

✅ CORRECT: register the middleware before mapping.

```csharp
app.UseCorrelationId();
app.MapMinimalEndpoints();
```

❌ WRONG: expecting Griffin to echo the correlation ID in the response.

✅ CORRECT: add response middleware, as in Templates.

## Agent Gotchas

- Discovery scans only the assemblies passed in. An endpoint in an assembly you did not pass is silently absent.
- `UseCorrelationId` reads the request header `correlationId`, stores the raw value in `HttpContext.Items`, and writes no response header.
- `GetCorrelationId()` returns a new random `Guid` when the item is missing, so the value changes on each call. A non-GUID header value throws `FormatException`.
- `CurrentUserProvider` parses the `NameIdentifier` claim with `long.TryParse`, so a missing or non-numeric claim yields `0`.
- `AddCustomVersioning` sets `AssumeDefaultVersionWhenUnspecified` to true with default version 1.0. Requests without a version are served as 1.0.
- `MapMinimalEndpoints` resolves endpoints from a scope it creates at startup, not per request. It never disposes that scope (source and Web README).
- `NewApiVersionSet` and `HasApiVersion` come from Asp.Versioning. The builder call shape in the template is unverified against the installed version. Check the Asp.Versioning API before you pin it.
- Keep one base path constant per service, defined in the service. Griffin does not define one.
- The Web README says endpoint constructors can take scoped services. The source shows the startup scope resolves them and is never disposed, so prefer lambda parameters.
- `AddAspnetOpenApi` registers only `v1`, hard-coded in `src/OpenApi/Extensions.cs`. A second document needs your own `AddOpenApi` call (unverified).
- `UseAspnetOpenApi` builds its Swagger endpoints from `DescribeApiVersions()`. Call `AddCustomVersioning()` first, because it adds the API explorer.
- `UseCustomProblemDetails` writes a JSON body only when `IProblemDetailsService` is registered (`src/ProblemDetails/Extensions.cs`). Register `AddProblemDetails()` in the service.
- `SecuritySchemeDocumentTransformer` adds two schemes when they are absent: `Bearer` (HTTP bearer, format JWT, `Authorization` header) and `ApiKey` (`X-API-KEY` header). Both come from `src/OpenApi/SecuritySchemeDocumentTransformer.cs`.
- `AddMinimalEndpoints` returns `IServiceCollection`, not the builder, so do not chain builder calls onto its result.

## Prerequisites

- Griffin.Web referenced, with `AddCustomVersioning` if versioned routes are used
- `IHttpContextAccessor` registered when the current user is read
- `ICurrentUserProvider` registered as scoped in the service
- `AddProblemDetails()` registered in the service, for `UseCustomProblemDetails()` to write bodies
- `AddCustomVersioning()` called before `UseAspnetOpenApi()` when the API is versioned

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin with minimal API endpoints.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/Web/README.md` (endpoint discovery, mapping order, correlation ID, current user)
- Griffin `src/OpenApi/README.md` (document, UI, versions)
- Griffin source: `src/Web/MinimalApiExtensions.cs` (discovery, scope, mapping)
- Griffin source: `src/Web/CorrelationExtensions.cs` (correlation middleware and `GetCorrelationId`)
- Griffin source: `src/Web/CurrentUserProvider.cs` (claim parsing, `0` fallback)
- Griffin source: `src/Web/ApiVersioningExtensions.cs` (versioning defaults)
- Griffin source: `src/OpenApi/Extensions.cs` (document list, unconditional mapping)
- Griffin source: `src/ProblemDetails/Extensions.cs` (`IProblemDetailsService` dependency)

## Related Skills

- [vertical-slice-feature-layout](vertical-slice-feature-layout.md)
- [cqrs-pipeline-behaviors](cqrs-pipeline-behaviors.md)
- [problem-details-errors](problem-details-errors.md)
- [../../dotnet-api/references/versioning.md](../../dotnet-api/references/versioning.md)
- [../../dotnet-api/references/openapi.md](../../dotnet-api/references/openapi.md)

## Additional Links

- [Minimal APIs in ASP.NET Core](https://learn.microsoft.com/aspnet/core/fundamentals/minimal-apis)
