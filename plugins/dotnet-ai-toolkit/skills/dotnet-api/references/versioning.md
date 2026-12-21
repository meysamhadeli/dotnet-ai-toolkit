| Field | Value |
| --- | --- |
| name | versioning |
| description | API versioning for ASP.NET Core .NET 10+ with Asp.Versioning: URL-segment versions for minimal APIs and controllers, NewVersionedApi, deprecation and sunset policies, version-specific contracts, and one OpenAPI document per version. Use when changing an API contract without breaking existing clients. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Asp.Versioning.Http, Asp.Versioning.Mvc, Asp.Versioning.Mvc.ApiExplorer, Asp.Versioning.OpenApi |
| source | .NET Blog "Combining API versioning with OpenAPI in .NET 10"; Asp.Versioning repository; CodeWithMukesh; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# API Versioning

## Overview

Version an API when a change breaks existing clients. Add new fields and endpoints without a new version, and announce the end of an old version with deprecation and sunset signals before removal.

The `Asp.Versioning` family handles the mechanics: reading the requested version, routing to the matching endpoint, reporting supported versions, and shaping the OpenAPI output. Packages:

| Package | Use |
| --- | --- |
| `Asp.Versioning.Http` | Minimal APIs |
| `Asp.Versioning.Mvc` | Controllers |
| `Asp.Versioning.Mvc.ApiExplorer` | Version-aware API explorer for both styles |
| `Asp.Versioning.OpenApi` | Integration with the built-in `Microsoft.AspNetCore.OpenApi` (v10 and later) |

Version 10 of the library removes the need to call `AddOpenApi` once per version. One `AddOpenApi()` on the versioning builder plus `WithDocumentPerVersion()` on the document route produces a document per version. It also adds first-class sunset (RFC 8594) and deprecation (RFC 9745) policies.

Boundaries: contract documentation is in [openapi](openapi.md). Protobuf contracts version differently, see [grpc](grpc.md).

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Scheme | URL segment `/api/v1/orders` | Most visible, cacheable, easy to test |
| Reader | `UrlSegmentApiVersionReader` | Be explicit, do not rely on the default query string reader |
| Default | `AssumeDefaultVersionWhenUnspecified = false` | Forces clients to pin a version |
| Advertise | `ReportApiVersions = true` | Adds `api-supported-versions` and `api-deprecated-versions` headers |
| Minimal API | `app.NewVersionedApi("Orders")` then `MapGroup(...).HasApiVersion(1.0)` | One group per version |
| Controllers | `[ApiVersion(1.0)]` on the class, `[MapToApiVersion(2.0)]` on an action | Attribute based |
| Deprecate | `HasDeprecatedApiVersion(1.0)` or `[ApiVersion(1.0, Deprecated = true)]` | Reported in headers |
| Sunset | `options.Policies.Sunset(1.0).Effective(...)` | Emits the `Sunset` header |
| OpenAPI | `.AddOpenApi()` plus `MapOpenApi().WithDocumentPerVersion()` | One document per version |

## Structure

```
src/Orders/
├── Features/
│   └── Orders/
│       ├── V1/
│       │   ├── Contracts.cs             // OrderResponse (v1 shape)
│       │   └── OrderEndpointsV1.cs
│       ├── V2/
│       │   ├── Contracts.cs             // OrderResponse (v2 shape)
│       │   └── OrderEndpointsV2.cs
│       └── Shared/
│           └── OrderHandlers.cs         // one implementation, mapped per version
├── Versioning/
│   └── VersioningExtensions.cs
└── Program.cs
```

## What Is a Breaking Change

| Change | Breaking | Action |
| --- | --- | --- |
| Add an optional response field | No | Ship in the current version |
| Add a new endpoint | No | Ship in the current version |
| Add an optional request field | No | Ship in the current version |
| Remove or rename a field | Yes | New major version |
| Change a field type or meaning | Yes | New major version |
| Make an optional request field required | Yes | New major version |
| Change status code semantics | Yes | New major version |
| Tighten validation | Usually | New major version or announce it |

Use the major version for breaking changes only. Minor versions add little for REST over HTTP, so expose just the major number in the URL.

## Template: Registration

```csharp
builder.Services
    .AddApiVersioning(options =>
    {
        options.DefaultApiVersion = new ApiVersion(1, 0);
        options.AssumeDefaultVersionWhenUnspecified = false;
        options.ReportApiVersions = true;
        options.ApiVersionReader = new UrlSegmentApiVersionReader();

        // Lifecycle policies surface as headers and as x-api-versioning in OpenAPI
        options.Policies.Sunset(1.0)
            .Effective(2027, 6, 1)
            .Link("https://api.example.com/docs/versioning-policy")
            .Title("Versioning Policy")
            .Type("text/html");

        options.Policies.Deprecate(1.0)
            .Effective(DateTimeOffset.UtcNow)
            .Link("https://api.example.com/docs/migration-guide")
            .Title("Migration Guide")
            .Type("text/html");
    })
    .AddApiExplorer(options =>
    {
        options.GroupNameFormat = "'v'VVV";         // v1, v2
        options.SubstituteApiVersionInUrl = true;   // replace {version} in generated docs
    })
    .AddOpenApi();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().WithDocumentPerVersion();   // /openapi/v1.json, /openapi/v2.json
}
```

To accept the version from several places during a migration, combine readers: `ApiVersionReader.Combine(new UrlSegmentApiVersionReader(), new HeaderApiVersionReader("X-Api-Version"))`. Pick one primary scheme and treat it as a one-way door, because changing it later breaks every client.

## Template: Versioned Minimal APIs

`NewVersionedApi` declares a named API. Each `MapGroup` hangs one version off it, and the shared route template carries the version.

```csharp
public static class OrderEndpointsV1
{
    public static void MapOrdersV1(this IEndpointRouteBuilder app)
    {
        var group = app.NewVersionedApi("Orders")
            .MapGroup("/api/v{version:apiVersion}/orders")
            .HasDeprecatedApiVersion(1.0)
            .WithTags("Orders");

        group.MapGet("/{id:guid}", GetOrder).WithName("GetOrderV1");
    }

    private static async Task<Results<Ok<V1.OrderResponse>, NotFound>> GetOrder(Guid id, IOrderHandlers handlers, CancellationToken ct) =>
        await handlers.GetAsync(id, ct) is { } order ? TypedResults.Ok(V1.OrderResponse.From(order)) : TypedResults.NotFound();
}

public static class OrderEndpointsV2
{
    public static void MapOrdersV2(this IEndpointRouteBuilder app)
    {
        var group = app.NewVersionedApi("Orders")
            .MapGroup("/api/v{version:apiVersion}/orders")
            .HasApiVersion(2.0)
            .WithTags("Orders");

        group.MapGet("/{id:guid}", GetOrder).WithName("GetOrderV2");
    }

    private static async Task<Results<Ok<V2.OrderResponse>, NotFound>> GetOrder(Guid id, IOrderHandlers handlers, CancellationToken ct) =>
        await handlers.GetAsync(id, ct) is { } order ? TypedResults.Ok(V2.OrderResponse.From(order)) : TypedResults.NotFound();
}
```

Operation names must differ per version (`GetOrderV1`, `GetOrderV2`), otherwise the documents collide in client generators.

## Template: Version-Specific Contracts

Share the handler and domain model. Only the wire contract changes between versions.

```csharp
namespace Orders.Features.Orders.V1
{
    public sealed record OrderResponse(Guid Id, string CustomerId, decimal Total)
    {
        public static OrderResponse From(Order o) => new(o.Id, o.CustomerId, o.Total.Amount);
    }
}

namespace Orders.Features.Orders.V2
{
    // Total became a money object, a breaking change, so it needed v2
    public sealed record OrderResponse(Guid Id, string CustomerId, MoneyDto Total, IReadOnlyList<OrderLineDto> Lines)
    {
        public static OrderResponse From(Order o) => new(o.Id, o.CustomerId, new(o.Total.Amount, o.Total.Currency), [.. o.Lines.Select(OrderLineDto.From)]);
    }
}
```

Never fork business logic per version. Fork only the mapping layer, so a bug fix lands once.

## Template: Versioned Controllers

```csharp
[ApiController]
[ApiVersion(1.0, Deprecated = true)]
[ApiVersion(2.0)]
[Route("api/v{version:apiVersion}/[controller]")]
public sealed class OrdersController(IOrderHandlers handlers) : ControllerBase
{
    [HttpGet("{id:guid}"), MapToApiVersion(1.0)]
    public async Task<ActionResult<V1.OrderResponse>> GetV1(Guid id, CancellationToken ct) =>
        await handlers.GetAsync(id, ct) is { } order ? V1.OrderResponse.From(order) : NotFound();

    [HttpGet("{id:guid}"), MapToApiVersion(2.0)]
    public async Task<ActionResult<V2.OrderResponse>> GetV2(Guid id, CancellationToken ct) =>
        await handlers.GetAsync(id, ct) is { } order ? V2.OrderResponse.From(order) : NotFound();

    // Same shape in every version
    [HttpGet("health"), ApiVersionNeutral]
    public IActionResult Health() => Ok();
}
```

Controllers use `Asp.Versioning.Mvc` and the same `AddApiVersioning` call. Without `[MapToApiVersion]`, an action serves every version declared on the class.

## Template: Date-Based Versions

Version 10 adds typed constructors for date-based versions, such as `[ApiVersion(2026, 4, 1)]`, instead of a string. Prefer integer majors for public REST APIs, since date versions suit services that release on a calendar.

## Version Lifecycle

```mermaid
flowchart LR
    A[Active] --> B[Deprecated]
    B --> C[Sunset date reached]
    C --> D[Removed]
```

1. Active: current version, advertised in `api-supported-versions`.
2. Deprecated: still works, listed in `api-deprecated-versions`, `Deprecation` header present.
3. Sunset announced: `Sunset` header carries the removal date and a link to a migration guide.
4. Removed: the version returns 400 for an unsupported version, with the supported ones in the body.

Keep at most two or three versions alive, so the maintenance burden stays bounded.

## Edge Cases

- A request without a version returns 400 when `AssumeDefaultVersionWhenUnspecified` is false. Set it only to keep legacy unversioned clients working, and record that as debt.
- An unsupported version returns 400 with an `UnsupportedApiVersion` error, and the response includes the supported versions in headers when `ReportApiVersions` is on.
- A route missing `{version:apiVersion}` with the URL segment reader never matches. Add the constraint to every versioned group.
- OpenAPI operation IDs must be unique across the document, so suffix per-version names.
- Gateway routes must forward the version segment untouched. See [microservice](../../dotnet-software-architecture/references/microservice.md).

## Testing

```csharp
public sealed class VersioningTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.WithWebHostBuilder(b => b.UseEnvironment("Development")).CreateClient();

    [Fact]
    public async Task V2_ReturnsMoneyObject()
    {
        var id = await SeedOrderAsync();

        var json = await _client.GetFromJsonAsync<JsonElement>($"/api/v2/orders/{id}");

        Assert.Equal(JsonValueKind.Object, json.GetProperty("total").ValueKind);
    }

    [Fact]
    public async Task V1_IsReportedAsDeprecated()
    {
        var id = await SeedOrderAsync();

        var response = await _client.GetAsync($"/api/v1/orders/{id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("1.0", response.Headers.GetValues("api-deprecated-versions").Single());
        Assert.True(response.Headers.Contains("Sunset"));
    }

    [Fact]
    public async Task UnsupportedVersion_Returns400()
    {
        var response = await _client.GetAsync($"/api/v9/orders/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("/openapi/v1.json")]
    [InlineData("/openapi/v2.json")]
    public async Task OpenApi_HasADocumentPerVersion(string path)
    {
        var response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
```

`SeedOrderAsync` is a test helper that creates an order through a fake `IOrderHandlers`, see [integration-testing](../../dotnet-testing/references/integration-testing.md).

## Critical Rules

1. Add fields and endpoints without a version bump when the change is backward compatible, so clients are not forced to migrate.
2. Bump the major version for removed or retyped fields, because clients cannot adapt silently.
3. Version from day one with an explicit `UrlSegmentApiVersionReader`, because retrofitting a scheme breaks all clients.
4. Set `ReportApiVersions = true`, so clients can discover supported and deprecated versions.
5. Announce removal with deprecation and `Sunset` policies before deleting a version, so consumers have a migration window.
6. Share handlers across versions and fork only the contract mapping, so fixes apply once.
7. Use unique operation names per version, so the OpenAPI documents and generated clients stay valid.
8. Test every supported version and the unsupported case, since version routing regressions are silent.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: Breaking change under the same version
public sealed record OrderResponse(Guid Id, decimal Total);   // Total changed from string to decimal

// ✅ CORRECT: New version and contract for the breaking change
namespace V2 { public sealed record OrderResponse(Guid Id, MoneyDto Total); }

// ❌ WRONG: Version missing from the route
app.MapGroup("/orders");

// ✅ CORRECT: Version declared in the route and the API set
app.NewVersionedApi("Orders").MapGroup("/api/v{version:apiVersion}/orders").HasApiVersion(1.0);

// ❌ WRONG: Old version removed with no deprecation notice
.HasApiVersion(2.0);   // v1 simply deleted

// ✅ CORRECT: Mark deprecated first, then add a sunset policy
.HasDeprecatedApiVersion(1.0);
options.Policies.Sunset(1.0).Effective(2027, 6, 1);

// ❌ WRONG: Legacy NewApiVersionSet pattern with per-version AddOpenApi calls
var set = app.NewApiVersionSet().HasApiVersion(1.0).Build();
builder.Services.AddOpenApi("v1");
builder.Services.AddOpenApi("v2");

// ✅ CORRECT: NewVersionedApi with a single AddOpenApi and one document per version
builder.Services.AddApiVersioning().AddApiExplorer().AddOpenApi();
app.MapOpenApi().WithDocumentPerVersion();

// ❌ WRONG: Defaulting an unspecified version silently
options.AssumeDefaultVersionWhenUnspecified = true;

// ✅ CORRECT: Require clients to pin a version
options.AssumeDefaultVersionWhenUnspecified = false;
options.ReportApiVersions = true;

// ❌ WRONG: Duplicating business logic per version
static async Task<Ok<V2.OrderResponse>> GetV2(...) { /* copied v1 logic with a tweak */ }

// ✅ CORRECT: One handler, version-specific mapping
return TypedResults.Ok(V2.OrderResponse.From(await handlers.GetAsync(id, ct)));

// ❌ WRONG: Same operation name in each version
group.MapGet("/{id:guid}", GetOrder).WithName("GetOrder");   // in V1 and V2

// ✅ CORRECT: Suffix the name per version
group.MapGet("/{id:guid}", GetOrder).WithName("GetOrderV2");
```

---

## Agent Gotchas

1. Agents generate `NewApiVersionSet` and `WithApiVersionSet`. Prefer `NewVersionedApi` with a `MapGroup` per version.
2. Agents call `AddOpenApi("v1")` and `AddOpenApi("v2")`. With `Asp.Versioning.OpenApi` v10 call `.AddOpenApi()` once and `WithDocumentPerVersion()`.
3. Agents install only `Asp.Versioning.Mvc` for minimal APIs. Minimal APIs need `Asp.Versioning.Http`.
4. Agents forget `{version:apiVersion}` in the route and then cannot match any request.
5. Agents leave the default query string reader and then wonder why `/api/v2/...` fails. Set `UrlSegmentApiVersionReader`.
6. Agents version every minor change. Use new versions only for breaking changes.
7. Agents drop a version without `Sunset` and deprecation signals.
8. Agents reuse the same `WithName` for each version, which breaks OpenAPI client generation.

## Prerequisites

- .NET 10+ SDK
- `Asp.Versioning.Http` (minimal APIs) or `Asp.Versioning.Mvc` (controllers), plus `Asp.Versioning.Mvc.ApiExplorer` and `Asp.Versioning.OpenApi`
- Built-in OpenAPI, see [openapi](openapi.md)

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- .NET Blog, "Combining API versioning with OpenAPI in .NET 10 applications" (devblogs.microsoft.com/dotnet)
- Mukesh Murugan, "API Versioning in ASP.NET Core - The .NET 10 Guide" (codewithmukesh.com)
- The Runtime, "Asp.Versioning Meets Built-In OpenAPI: Versioned API Documentation in .NET 10" (the-runtime.dev)
- Asp.Versioning project documentation (github.com/dotnet/aspnet-api-versioning)
- IETF, RFC 8594 (Sunset header) and RFC 9745 (Deprecation header)

## Related Skills

- [openapi](openapi.md) - Per-version documents
- [minimal-api-endpoint](minimal-api-endpoint.md) - Versioned route groups
- [api-controller](api-controller.md) - Versioned controllers
- [problem-details](problem-details.md) - Unsupported version errors
- [grpc](grpc.md) - Versioning protobuf contracts
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Hosting the API in tests

## References

- [Asp.Versioning wiki](https://github.com/dotnet/aspnet-api-versioning/wiki)
- [Combining API versioning with OpenAPI in .NET 10 applications](https://devblogs.microsoft.com/dotnet/api-versioning-in-dotnet-10-applications)
- [API versioning in ASP.NET Core, .NET 10 guide](https://codewithmukesh.com/blog/api-versioning-in-aspnet-core)
- [Microsoft Learn: Create web APIs with ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/web-api/)
