| Field | Value |
| --- | --- |
| name | module-map-and-registration |
| description | Griffin module map, the full layout of a Griffin service (solution, host, domain and feature project, infrastructure extensions, marker type, tests), and the AddInfrastructure and UseInfrastructure composition pattern. Use when creating a new service, wiring Griffin modules, or deciding which module to add. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.* modules (Core, Web, EFCore, Mongo, EventStoreDB, Wolverine, Validation, Caching, ProblemDetails, Mapster, Jwt, OpenTelemetryCollector, HealthCheck, OpenApi, TestBase, Log) |
| source | Griffin repository AGENTS.md, docs/how-it-works.md, src/<Module>/README.md; src/Web/MinimalApiExtensions.cs; src/Wolverine/Extensions.cs |
| verified_with | Griffin source (local checkout); .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Module Map and Registration

## Overview

Griffin is a set of independent class libraries under `src/<Module>`. Referencing a library enables nothing. A service opts in by calling each module's registration extension. A Griffin service keeps all registration in one `Extensions/Infrastructure/InfrastructureExtensions.cs` file, with `AddInfrastructure` on `WebApplicationBuilder` and `UseInfrastructure` on `WebApplication`. `Program.cs` stays short and calls only those methods. This reference gives the whole service layout, the registration order, and a template for each file.

## Quick Reference

| Module | Owns | Registration call |
| --- | --- | --- |
| Core | `ICommand`, `IQuery`, events, exceptions, `Aggregate<TId>` | None (contracts only) |
| Web | `IMinimalEndpoint`, versioning, correlation ID, options binding, `ICurrentUserProvider` | `AddMinimalEndpoints`, `AddCustomVersioning`, `MapMinimalEndpoints`, `UseCorrelationId` |
| EFCore | PostgreSQL `DbContext` base, migrations, `EfTxBehavior` | `AddCustomDbContext<T>(name)`, `UseMigration<T>()` |
| Mongo | Read-side context, repository, unit of work | `AddMongoDbContext<T>()` |
| EventStoreDB | Event-sourced aggregates, projections, subscription | `AddEventStore(config, assemblies)`, `AddEventStoreDBSubscriptionToAll()` |
| Wolverine | Integration messaging, outbox, inbox, retries, event dispatch | `AddCustomWolverine(env, TransportType.RabbitMq, name, assemblies)` |
| Validation | `ValidationBehavior` | Pipeline registration (see [validation-behavior](validation-behavior.md)) |
| Caching | `CachingBehavior`, `InvalidateCachingBehavior` | Pipeline registration plus `AddEasyCaching` |
| ProblemDetails | RFC 7807 error mapping | `AddProblemDetails()` (ASP.NET Core built-in), `UseCustomProblemDetails()` (Griffin) |
| Mapster | Shared `IMapper` from `IRegister` types | `AddCustomMapster(assemblies)` |
| Jwt | Bearer authentication and policies | `AddJwt()` |
| OpenTelemetryCollector | Traces, metrics, logs | `AddCustomObservability()`, `UseCustomObservability()` |
| HealthCheck | `/health`, `/alive`, `/health-ui` | `AddCustomHealthCheck()`, `UseCustomHealthCheck()` |
| OpenApi | Document, Swagger UI, Scalar | `AddAspnetOpenApi()`, `UseAspnetOpenApi()` |
| TestBase | Container-backed fixtures | Test project reference only |
| Log | `LoggingBehavior<,>` in `src/Log/LoggingBehavior.cs` | Griffin registers no behavior; the host adds it to MediatR. |

## Decision Guide

| Deployment shape | Layout |
| --- | --- |
| One deployable, one team | One service, feature folders inside it |
| One deployable, several bounded contexts | One module per context, each with its own registration method |
| Several deployables | One service per deployable, each composing only the Griffin modules it needs |
| Module needs another module's data | Integration event, not a direct reference |

## Structure

A complete Griffin service. The Aspire host project, when used, lives outside the service (see [aspire](../../dotnet-devops/references/aspire.md)).

```
Orders/                                         // solution root
├── Orders.sln
├── src/
│   ├── Orders.Api/                             // host project: Program.cs only
│   │   ├── Program.cs
│   │   └── appsettings.json
│   └── Orders/                                 // domain, features, infrastructure
│       ├── OrdersRoot.cs                       // empty marker type for assembly scanning
│       ├── Extensions/
│       │   └── Infrastructure/
│       │       ├── InfrastructureExtensions.cs // AddInfrastructure / UseInfrastructure
│       │       └── MediatRExtensions.cs        // AddCustomMediatR and pipeline order
│       ├── Orders/                             // one folder per bounded aggregate group
│       │   ├── Features/
│       │   │   ├── OrderMappings.cs            // IRegister type mappings
│       │   │   └── PlacingOrder/V1/PlaceOrder.cs
│       │   ├── Models/Order.cs                 // aggregate (event-sourced here)
│       │   ├── Exceptions/
│       │   └── ValueObjects/Quantity.cs
│       ├── Data/                               // EF Core context and configurations (if any)
│       │   └── OrdersDbContext.cs
│       ├── OrderEventMapper.cs                 // IEventMapper for this service
│       └── OrderProjection.cs                  // IProjectionProcessor for EventStoreDB
└── tests/
    └── Orders.IntegrationTests/
        ├── OrdersFixture.cs                    // TestBase fixture
        ├── PlaceOrderTests.cs
        └── Seeders/
```

Rules that follow from the layout:

- The marker type (`OrdersRoot`) sits in the feature project's root namespace. Every scanner (`AddMinimalEndpoints`, `AddValidatorsFromAssembly`, `AddCustomMapster`, `AddCustomWolverine`, `AddEventStore`) receives its assembly.
- The API project references the feature project. The feature project never references the API project.
- Test projects reference the API project through `WebApplicationFactory`, so the entry point must be visible (`public partial class Program { }` in the API project).

## Templates

Illustrative template, not sample code.

Program.cs, kept thin:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.AddInfrastructure();

var app = builder.Build();

app.UseInfrastructure();
app.MapMinimalEndpoints();

app.Run();

public partial class Program { }
```

Infrastructure registration. Each module's extension appears once, grouped by concern:

```csharp
using Griffin.EFCore;
using Griffin.EventStoreDB;
using Griffin.Jwt;
using Griffin.Mongo;
using Griffin.OpenApi;
using Griffin.ProblemDetails;
using Griffin.Web;
using Griffin.Wolverine;

public static class InfrastructureExtensions
{
    public static WebApplicationBuilder AddInfrastructure(this WebApplicationBuilder builder)
    {
        var assembly = typeof(OrdersRoot).Assembly;

        builder.AddMinimalEndpoints(assemblies: assembly);
        builder.Services.AddCustomVersioning();
        builder.Services.AddJwt();
        builder.Services.AddAspnetOpenApi();
        builder.Services.AddProblemDetails();
        builder.Services.AddCustomMapster(assembly);
        builder.Services.AddValidatorsFromAssembly(assembly);
        builder.Services.AddCustomMediatR();

        builder.AddCustomDbContext<OrdersDbContext>(nameof(Orders));
        builder.Services.AddEventStore(builder.Configuration, assembly)
            .AddEventStoreDBSubscriptionToAll();
        builder.AddCustomWolverine(builder.Environment, TransportType.RabbitMq, nameof(Orders), assembly);
        builder.Services.AddCustomHealthCheck();
        builder.Services.AddCustomObservability();

        return builder;
    }

    public static WebApplication UseInfrastructure(this WebApplication app)
    {
        app.UseCorrelationId();
        app.UseCustomProblemDetails();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAspnetOpenApi();
        app.UseMigration<OrdersDbContext>();
        app.UseCustomHealthCheck();
        app.UseCustomObservability();

        return app;
    }
}
```

Configuration for the composed service:

```json
{
  "ConnectionStrings": {
    "orders": "Host=localhost;Database=orders;Username=postgres;Password=postgres",
    "wolverine": "Host=localhost;Database=orders;Username=postgres;Password=postgres"
  },
  "MongoOptions": {
    "ConnectionString": "mongodb://localhost:27017",
    "DatabaseName": "orders"
  },
  "EventStoreOptions": { "ConnectionString": "esdb://localhost:2113?tls=false" },
  "RabbitMqOptions": {
    "HostName": "localhost",
    "UserName": "guest",
    "Password": "guest",
    "Port": 5672
  },
  "Jwt": {
    "Authority": "https://identity.internal.example",
    "Audience": "orders-api"
  },
  "HealthOptions": { "Enabled": true }
}
```

Pipeline order in `AddCustomMediatR`. Registration order is execution order, outermost first. `AddCustomMediatR` is a service-local helper that wraps `AddMediatR`; Griffin does not define it (verified: no match in `src`):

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

A second boundary in the same deployable. Give each module its own registration method that receives its own marker assembly:

```csharp
public static class ModuleRegistrationExtensions
{
    public static WebApplicationBuilder AddOrdersModule(this WebApplicationBuilder builder)
    {
        var assembly = typeof(OrdersRoot).Assembly;

        builder.AddMinimalEndpoints(assemblies: assembly);
        builder.Services.AddCustomMapster(assembly);
        builder.Services.AddValidatorsFromAssembly(assembly);
        builder.AddCustomDbContext<OrdersDbContext>(nameof(Orders));

        return builder;
    }
}
```

Middleware order in `UseInfrastructure`. Correlation and error handling run before authentication, and endpoints are mapped after all of them.

## Edge Cases

- `AddCustomVersioning` sets `ReportApiVersions = true`, `AssumeDefaultVersionWhenUnspecified = true`, `DefaultApiVersion = new ApiVersion(1, 0)`, and readers `HeaderApiVersionReader("api-version")` plus `UrlSegmentApiVersionReader()` (verified in `ApiVersioningExtensions.cs`). The configurator runs after those defaults, so it can replace them.
- `AddCustomVersioning` returns `void`, so it cannot be chained.
- `AddAspnetOpenApi` registers a single OpenAPI document named `v1` with `SecuritySchemeDocumentTransformer`. Another version needs your own `AddOpenApi` call.
- `UseAspnetOpenApi` maps `/openapi`, a Swagger UI with one endpoint per described API version, and Scalar at the default route reading `/openapi/{documentName}.json`.
- `UseCustomProblemDetails` maps: `ConflictException` 409, `ValidationException` its `StatusCode`, `BadRequestException` 400, `NotFoundException` 404, `AppException` 400, `DbUpdateConcurrencyException` 409, `RpcException` 400, everything else 500. `Title` is the exception type name and `Detail` is the message. In Development the exception text is added as an `exception` extension.
- For a response with no body and a 4xx/5xx status, the status-code handler writes `application/problem+json` with `Detail` set to the reason phrase and `Status` set to the code. No `title` is present.
- `UseCorrelationId` reads the request header `correlationId`, generates a 32-hex Guid when absent, and stores it in `HttpContext.Items`. It does not echo a response header.
- `GetCorrelationId` returns a new Guid when the item is absent, so code that calls it outside the middleware sees a different id than the log scope.
- `AddValidateOptions<T>` binds the section named after the type (`typeof(T).Name`), validates data annotations, and registers the bound value as a singleton.
- `GetOptions` on `IServiceCollection` builds a temporary service provider to read `IConfiguration`. Registration-time option reads therefore reflect the configuration present in the collection at that moment.
- `UseMigration<T>` runs inside `UseInfrastructure`, so it executes before the host starts listening. When several replicas start, they all run migrations.
- `AddMinimalEndpoints` with no assemblies scans referenced assemblies and application part assemblies of the calling assembly. Named assemblies narrow that scan.
- `AddCustomWolverine` requires a resolvable persistence connection string, otherwise registration throws `ArgumentException`. Read [wolverine-integration-events](wolverine-integration-events.md) before you register it.

## Testing

Use `Griffin.TestBase` fixtures for integration tests against the composed host. See [testbase-integration-tests](testbase-integration-tests.md). Do not test the registration extensions in isolation unless a bug requires it.

### Base classes and fixtures

| Class | Use |
| --- | --- |
| `TestWriteBase<TEntryPoint, TWContext>` | EF Core writes. Takes `TestWriteFixture<TEntryPoint, TWContext>`. |
| `TestReadBase<TEntryPoint, TRContext>` | Mongo reads. Takes `TestReadFixture<TEntryPoint, TRContext>`. |
| `TestBase<TEntryPoint, TWContext, TRContext>` | Both stores. Takes `TestFixture<TEntryPoint, TWContext, TRContext>`. |

- Every fixture derives from `TestFixture<TEntryPoint>`, which exposes `HttpClient` and `RegisterServices`.
- `ExecuteDbContextAsync` (EF Core) and `ExecuteReadContextAsync` (Mongo) read persisted state after an HTTP call.
- `TestFixtureCore` has a private `SeedDataAsync` that calls `ISeedManager.ExecuteTestSeedAsync()`. It runs in `InitializeAsync` for each test class, only when a PostgreSQL connection string is set and a `dbContextType` is passed (verified in `TestBase.cs`).

### Composition test

Test that the composed host resolves the registrations the service relies on. This catches a forgotten registration before an endpoint test fails:

```csharp
[Fact]
public void Host_resolves_required_services()
{
    Assert.NotNull(Fixture.ServiceProvider.GetService<IEventMapper>());
    Assert.NotNull(Fixture.ServiceProvider.GetService<IMapper>());
    Assert.NotNull(Fixture.ServiceProvider.GetService<IEventDispatcher>());
}
```

### Route mapping test

Every mapped endpoint must answer. Request one route per feature and assert that none returns 404 for a missing route. A missing assembly or marker in `UseInfrastructure` shows up as a 404 here.

### Correlation test

Send a request with the `correlationId` header and assert the value appears in log scopes or downstream message headers. Without a header, assert a generated id is used.

## Critical Rules

1. Enable a module only when a feature uses it. Griffin registration is opt-in.
2. Keep all registration in one `InfrastructureExtensions.cs`. `Program.cs` calls only `AddInfrastructure` and `UseInfrastructure`.
3. Pass the marker type's assembly to every scanner, so handlers, mappers, validators, and endpoints are found.
4. Register `UseCorrelationId`, `UseCustomProblemDetails`, and authentication in the order `UseInfrastructure` documents. Keep `UseAuthentication` before `UseAuthorization`.
5. Call `UseMigration<T>()` once at startup.
6. Reference only the `Griffin.*` packages the service calls.
7. Give each database and bus connection a name, and keep the name stable across environments.
8. Call `AddEventStore` with the feature assembly. Without assemblies it scans the entry assembly.
9. Give `AddCustomWolverine` a persistence connection name. Its parameter defaults to `null`.
10. Call `AddCustomObservability()` in `AddInfrastructure` and `UseCustomObservability()` in `UseInfrastructure`.
11. Call `AddCustomVersioning()` once per service. It sets the default API version to 1.0.
12. Change versioning defaults through the `configurator` argument of `AddCustomVersioning`.
13. Call `AddCustomHealthCheck()` and `UseCustomHealthCheck()` as a pair, in the same two methods.
14. Call `AddCustomObservability()` and `UseCustomObservability()` as a pair, with a non-empty `InstrumentationName` in options.
15. Keep `ConnectionStrings:<module>` names equal to the names passed to `AddCustomDbContext`, `AddCustomWolverine`, and the module options.
16. Call `AddCustomVersioning()` before mapping endpoints. Without it, `HasApiVersion` has no version set to attach.
17. Keep registration-time option reads side-effect free. `GetOptions` on `IServiceCollection` builds a temporary container.
18. Do not register the same module twice when two module extension methods are composed. Exactly one `AddCustomDbContext` per context type.
19. Map every endpoint through `MapMinimalEndpoints` after `UseInfrastructure`, so authentication and error handling run before the endpoint.
20. Call `UseCustomProblemDetails` before authentication so an exception thrown during authentication is mapped.

## Anti-Patterns

❌ WRONG: one convenience package that pulls in every module.

✅ CORRECT: reference only the `Griffin.*` packages the service calls.

❌ WRONG: module calls spread across `Program.cs`, so the order is unclear.

✅ CORRECT: one `AddInfrastructure` and one `UseInfrastructure` that document the order.

❌ WRONG: `UseAuthorization()` before `UseAuthentication()`. Authorization sees no user, so valid tokens are rejected.

✅ CORRECT: `UseAuthentication()` before `UseAuthorization()`, in the order `UseInfrastructure` documents.

❌ WRONG: a marker type in a different assembly from the handlers. Scanners find nothing and the service starts with no endpoints or handlers.

✅ CORRECT: the marker type in the feature project that holds the handlers.

❌ WRONG: `AddEventStore(builder.Configuration)` with no assemblies when projections live in the feature assembly.

```csharp
builder.Services.AddEventStore(builder.Configuration);
```

✅ CORRECT: `builder.Services.AddEventStore(builder.Configuration, assembly);`

❌ WRONG: `AddCustomWolverine` with no persistence name and no assemblies.

```csharp
builder.AddCustomWolverine(builder.Environment, TransportType.RabbitMq);
```

✅ CORRECT: `builder.AddCustomWolverine(builder.Environment, TransportType.RabbitMq, nameof(Orders), assembly);`

❌ WRONG: `AddCustomMapster()` with no assemblies, expecting feature mappings to load (unverified outcome).

```csharp
builder.Services.AddCustomMapster();
```

✅ CORRECT: `builder.Services.AddCustomMapster(assembly);`

❌ WRONG: `builder.Services.AddProblemDetails();` alone, expecting Griffin's error mapping.

✅ CORRECT: also call `app.UseCustomProblemDetails();`, which Griffin defines.

❌ WRONG: expecting a `correlationId` response header from `UseCorrelationId`.

```csharp
app.UseCorrelationId();  // reads the request header and stores the value in HttpContext.Items only
```

✅ CORRECT: read the id from `HttpContext.Items` or from `GetCorrelationId()` in logs and messages.

❌ WRONG: two modules passing the same assembly to `AddMinimalEndpoints`.

```csharp
builder.AddMinimalEndpoints(assemblies: typeof(OrdersRoot).Assembly);
builder.AddMinimalEndpoints(assemblies: typeof(OrdersRoot).Assembly);  // duplicate endpoint registrations
```

✅ CORRECT: one call per assembly.

❌ WRONG: calling `AddCustomVersioning` after endpoints are mapped.

✅ CORRECT: call it in `AddInfrastructure`, before `Build()`.

❌ WRONG: expecting `AddAspnetOpenApi` to describe API version 2.

```csharp
builder.Services.AddAspnetOpenApi();  // registers only the "v1" document
```

✅ CORRECT: add your own `AddOpenApi("v2", ...)` for other versions.

## Agent Gotchas

- Griffin's documentation and the reference layout disagree on one order: whether endpoints are mapped before or after `UseInfrastructure`. Use the order in the template, which maps endpoints last.
- `AddCustomWolverine` takes the persistence connection name as its third argument. The name is resolved from configuration as described in [event-driven-architecture](event-driven-architecture.md#quick-reference).
- The Aspire host project supplies connection strings by resource name. The names must match the arguments in `AddCustomDbContext`, `AddCustomWolverine`, and `AddEventStore`.
- `AddCustomMediatR` is not defined in the local Griffin source (grep found no match), yet the template calls it. Unverified. Check the MediatR setup in the service before you copy the template.
- `AddProblemDetails()` is an ASP.NET Core built-in. Griffin defines only `UseCustomProblemDetails()`.
- `AddEventStore` with no assemblies scans `Assembly.GetEntryAssembly()`, not the calling assembly.
- `AddCustomVersioning` returns `void`, so it cannot be chained into a `Services` call.
- `AddMinimalEndpoints` without assemblies scans referenced assemblies. Pass the assembly explicitly so discovery does not depend on references.
- `UseCorrelationId` stores the id in `HttpContext.Items["correlationId"]` only. It sets no response header.
- `AddCustomVersioning` accepts a configurator that runs after Griffin's defaults, so it can change readers, the default version, or the report flag.
- `UseCustomProblemDetails` registers a status-code handler and an exception handler. A 401 with no body is written as problem+json with `Detail` set to the status reason phrase.
- `UseAspnetOpenApi` builds Swagger endpoints from `app.DescribeApiVersions()`. Without `AddCustomVersioning`, there are no described versions.
- `AddValidateOptions<T>` requires a configuration section named after the type. The bound value is registered as a singleton.
- `AddCustomObservability` reads `InstrumentationName` and throws when it is empty, so options must set it.
- `GetOptions<T>` on `IServiceCollection` calls `BuildServiceProvider()`. Compose modules in one method so the configuration is present, and do not call it from inside a service factory.

## Prerequisites

- .NET 10+ SDK
- PostgreSQL for EF Core and Wolverine persistence, MongoDB for read models, RabbitMQ for messaging, EventStoreDB when aggregates are event-sourced
- Griffin packages or project references for each module used

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin, one service per deployable.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin, one module per bounded context.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin repository: `AGENTS.md`, `docs/how-it-works.md`, and `src/<Module>/README.md` (local checkout)
- Griffin source: `src/Web/MinimalApiExtensions.cs`, `src/Wolverine/Extensions.cs`
- ASP.NET Core minimal APIs and host configuration: https://learn.microsoft.com/aspnet/core/fundamentals/minimal-apis

## Related Skills

- [vertical-slice-feature-layout](vertical-slice-feature-layout.md)
- [minimal-endpoint-discovery](minimal-endpoint-discovery.md)
- [event-driven-architecture](event-driven-architecture.md)
- [../../dotnet-devops/references/aspire.md](../../dotnet-devops/references/aspire.md)

## Additional Links

- [Griffin repository](https://github.com/meysamhadeli/griffin)
