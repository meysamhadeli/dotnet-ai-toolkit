| Field | Value |
| --- | --- |
| name | openapi |
| description | OpenAPI 3.1 document generation for ASP.NET Core .NET 10+ with Microsoft.AspNetCore.OpenApi: endpoint metadata, XML comments, document, operation and schema transformers, JWT security schemes, multiple documents, build-time generation, and Scalar UI. Use when documenting or publishing an API contract. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.AspNetCore.OpenApi, Scalar.AspNetCore, Microsoft.Extensions.ApiDescription.Server (optional) |
| source | Microsoft Learn ASP.NET Core 10 OpenAPI docs; Scalar documentation; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# OpenAPI

## Overview

.NET 10 generates OpenAPI documents with the built-in `Microsoft.AspNetCore.OpenApi` package, with no Swashbuckle needed. The document is built from endpoint metadata: route, parameters, `TypedResults` unions, `Produces` calls, attributes, and XML comments. Customization happens through transformers that run on the document, each operation, or each schema.

Version facts for .NET 10:

- The default output is OpenAPI 3.1 with JSON Schema 2020-12. Set `OpenApiVersion` to fall back to 3.0 for older tooling.
- The underlying `Microsoft.OpenApi` library moved to 2.0. Transformer code that used `Microsoft.OpenApi.Models` or `OpenApiString` must be updated, even when you stay on 3.0 output.
- .NET 11 moves to `Microsoft.OpenApi` 3.x and makes OpenAPI 3.2 the default. Transformer code written for 2.x needs another update then (see the .NET 11 breaking change on `Microsoft.OpenApi` 3.x).
- YAML output is available by mapping a route that ends in `.yaml`.
- XML documentation comments feed descriptions through a source generator.

Boundaries: this file covers the contract. Response shapes come from [minimal-api-endpoint](minimal-api-endpoint.md) or [api-controller](api-controller.md). Version-specific documents are in [versioning](versioning.md).

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Services | `builder.Services.AddOpenApi()` | One call per named document |
| Serve document | `app.MapOpenApi()` | Default route `/openapi/{documentName}.json` |
| YAML | `app.MapOpenApi("/openapi/{documentName}.yaml")` | Same document, YAML encoding |
| Document info | `AddDocumentTransformer` | Title, servers, security schemes |
| Per-operation change | `AddOperationTransformer` | Headers, deprecation, extensions |
| Per-schema change | `AddSchemaTransformer` | Examples, formats, descriptions |
| Operation ID | `.WithName("CreateOrder")` | Must be unique, becomes client method name |
| Descriptions | XML comments or `.WithSummary` | `GenerateDocumentationFile` required for XML |
| Hide endpoint | `.ExcludeFromDescription()` | Removes it from every document |
| UI | `Scalar.AspNetCore` | Development only unless docs are public |
| CI artifact | `Microsoft.Extensions.ApiDescription.Server` | Writes the document at build time |

## Structure

```
src/Orders/
├── OpenApi/
│   ├── OpenApiExtensions.cs            // AddOrdersOpenApi, MapOrdersOpenApi
│   ├── BearerSecuritySchemeTransformer.cs
│   ├── CorrelationIdOperationTransformer.cs
│   └── MoneySchemaTransformer.cs
├── Features/Orders/...                 // endpoints with metadata
└── Program.cs
```

## Template: Registration

```csharp
builder.Services.AddOpenApi(options =>
{
    // 3.1 is the .NET 10 default. Pin it so an SDK upgrade cannot change the contract version
    options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;

    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info = new OpenApiInfo
        {
            Title = "Orders API",
            Version = "v1",
            Description = "Create, query and cancel orders.",
            Contact = new OpenApiContact { Name = "Platform Team", Email = "platform@example.com" },
        };
        return Task.CompletedTask;
    });
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();                                      // /openapi/v1.json
    app.MapOpenApi("/openapi/{documentName}.yaml");        // /openapi/v1.yaml
    app.MapScalarApiReference();                           // /scalar/v1
}
```

## Template: Endpoint Metadata

Metadata comes from three places that stack: inferred (return types, parameters), fluent calls, and attributes.

```csharp
group.MapPost("/", CreateOrder)
    .WithName("CreateOrder")
    .WithSummary("Create an order")
    .WithDescription("Creates an order for a customer. Returns 409 when the idempotency key was already used.")
    .WithTags("Orders")
    .Accepts<CreateOrderRequest>("application/json")
    .ProducesProblem(StatusCodes.Status409Conflict);

// Attribute style on a handler method
[EndpointSummary("Get an order")]
[EndpointDescription("Returns 404 when the order does not exist or belongs to another tenant.")]
[Tags("Orders")]
private static async Task<Results<Ok<OrderResponse>, NotFound>> GetOrder(Guid id, IOrderService orders, CancellationToken ct) =>
    await orders.GetAsync(id, ct) is { } order ? TypedResults.Ok(order) : TypedResults.NotFound();
```

A `Results<Ok<T>, NotFound>` return type already declares 200 and 404, so do not duplicate them with `.Produces`. Use `.Produces` for responses the type cannot express, such as `ProducesProblem` for the 4xx problem body, or for `IResult` handlers you have not converted yet.

Controllers use `[ProducesResponseType<T>(StatusCodes.Status200OK)]` and `[EndpointSummary]` the same way.

## Template: XML Documentation Comments

The package includes a source generator that turns XML comments into summaries, parameter descriptions, and response descriptions.

```xml
<PropertyGroup>
  <GenerateDocumentationFile>true</GenerateDocumentationFile>
  <NoWarn>$(NoWarn);CS1591</NoWarn>
</PropertyGroup>
```

```csharp
/// <summary>Creates an order.</summary>
/// <param name="request">Customer and order lines.</param>
/// <response code="201">The order was created.</response>
/// <response code="409">An order with the same idempotency key already exists.</response>
private static async Task<Results<Created<OrderResponse>, Conflict>> CreateOrder(
    CreateOrderRequest request, IOrderService orders, CancellationToken ct) { ... }
```

Rules: use named methods, because lambdas cannot carry XML comments, and call `AddOpenApi` with a literal document name or none, because the interceptor skips calls with a variable name.

## Template: Transformers

Transformers run in a fixed order: schema transformers first, then operation transformers, then document transformers. With several documents, each document runs its own pipeline.

```csharp
// Document transformer: JWT bearer scheme plus global requirement
internal sealed class BearerSecuritySchemeTransformer(IAuthenticationSchemeProvider schemes) : IOpenApiDocumentTransformer
{
    public async Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken ct)
    {
        var all = await schemes.GetAllSchemesAsync();
        if (!all.Any(s => s.Name == JwtBearerDefaults.AuthenticationScheme)) return;

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
        };

        document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] }];
    }
}

// Operation transformer: add a header to every operation
internal sealed class CorrelationIdOperationTransformer : IOpenApiOperationTransformer
{
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken ct)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = "X-Correlation-Id",
            In = ParameterLocation.Header,
            Required = false,
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
        });
        return Task.CompletedTask;
    }
}

// Registration, including an inline schema transformer (examples are JsonNode in .NET 10)
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
    options.AddOperationTransformer<CorrelationIdOperationTransformer>();
    options.AddSchemaTransformer((schema, context, _) =>
    {
        if (context.JsonTypeInfo.Type == typeof(OrderResponse))
        {
            schema.Example = new JsonObject
            {
                ["id"] = "3f2b5c1e-8a77-4d1b-9a4e-0d2a1c3b5e6f",
                ["customerId"] = "cust-1",
                ["status"] = "Pending",
                ["total"] = 129.90,
            };
        }
        return Task.CompletedTask;
    });
});
```

Class-based transformers are resolved from DI, so they can read configuration or services. Inline lambdas suit one-off changes.

## Template: Multiple Documents

```csharp
builder.Services.AddOpenApi("public", o => o.ShouldInclude = d => d.GroupName is null or "public");
builder.Services.AddOpenApi("internal", o => o.ShouldInclude = d => d.GroupName == "internal");

app.MapOpenApi();   // /openapi/public.json and /openapi/internal.json

// Assign endpoints to a document through the group name
group.MapGet("/audit", GetAudit).WithGroupName("internal");
```

## Template: Build-Time Generation

Generate the document during `dotnet build` for client generation and contract diffs in CI.

```xml
<ItemGroup>
  <PackageReference Include="Microsoft.Extensions.ApiDescription.Server" Version="10.0.*">
    <PrivateAssets>all</PrivateAssets>
    <IncludeAssets>runtime; build; native; contentfiles; analyzers</IncludeAssets>
  </PackageReference>
</ItemGroup>
<PropertyGroup>
  <OpenApiDocumentsDirectory>$(MSBuildProjectDirectory)/openapi</OpenApiDocumentsDirectory>
</PropertyGroup>
```

The build output lands in the configured directory. Commit it or diff it in CI, so breaking contract changes show up in pull requests.

## Template: Scalar UI

```csharp
app.MapScalarApiReference(options =>
{
    options.WithTitle("Orders API")
           .AddPreferredSecuritySchemes("Bearer")
           .WithPersistentAuthentication();
});
```

Scalar reads the generated document and renders a browsable reference plus a request client. Microsoft guidance is to enable OpenAPI UIs in development. For public docs, publish the build-time document to a hosted reference instead of serving it from the API.

## OpenAPI 3.1 Notes

- Nullable types render as a type array such as `["string", "null"]` instead of `nullable: true`.
- Schema examples and defaults are `JsonNode` values, not `OpenApiString` or `OpenApiInteger`.
- Enums render as numbers unless `JsonStringEnumConverter` is registered in the JSON options.
- Types are referenced through `$ref` components, so a schema transformer that adds a new type must register it with `document.AddComponent`.

## Testing

```csharp
public sealed class OpenApiContractTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.WithWebHostBuilder(b => b.UseEnvironment("Development")).CreateClient();

    [Fact]
    public async Task Document_IsOpenApi31_AndHasUniqueOperationIds()
    {
        var response = await _client.GetAsync("/openapi/v1.json");
        response.EnsureSuccessStatusCode();

        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.StartsWith("3.1", json.RootElement.GetProperty("openapi").GetString());

        var operationIds = json.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject())
            .Select(op => op.Value.GetProperty("operationId").GetString())
            .ToList();

        Assert.NotEmpty(operationIds);
        Assert.Equal(operationIds.Count, operationIds.Distinct().Count());
        Assert.Contains("CreateOrder", operationIds);
    }

    [Fact]
    public async Task Document_NotServed_InProduction()
    {
        var production = factory.WithWebHostBuilder(b => b.UseEnvironment("Production")).CreateClient();

        var response = await production.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
```

## Critical Rules

1. Set `.WithName` on every endpoint, because it becomes the operation ID that client generators use.
2. Declare each response through a `Results<...>` union or `Produces`, so the contract is complete.
3. Include `ProducesProblem` or a problem response for error statuses, so clients can model the error type.
4. Serve the document and UI only in development or behind authorization, so internal routes are not exposed.
5. Update transformers for `Microsoft.OpenApi` 2.0 types (`JsonNode` examples, no `Models` namespace), otherwise the build breaks on .NET 10.
6. Add `GenerateDocumentationFile` before expecting XML comments, because the generator reads the compiler's XML output.
7. Keep title and version in one transformer and bump the version for breaking changes. See [versioning](versioning.md).
8. Generate the document at build time in CI and diff it, so contract drift is caught in review.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: No names or response types, so generated clients have weak methods
group.MapGet("/", GetAll);

// ✅ CORRECT: Named operation with a typed union
group.MapGet("/", GetAll).WithName("ListOrders");
private static async Task<Ok<IReadOnlyList<OrderResponse>>> GetAll(IOrderService orders, CancellationToken ct) => ...

// ❌ WRONG: Using Swashbuckle for a new .NET 10 project
builder.Services.AddSwaggerGen();
app.UseSwaggerUI();

// ✅ CORRECT: Built-in generator plus Scalar
builder.Services.AddOpenApi();
app.MapOpenApi();
app.MapScalarApiReference();

// ❌ WRONG: OpenAPI 3.0 transformer types after the 3.1 upgrade
schema.Example = new OpenApiString("Pending");
using Microsoft.OpenApi.Models;

// ✅ CORRECT: JsonNode examples and the Microsoft.OpenApi namespace
schema.Example = JsonValue.Create("Pending");
using Microsoft.OpenApi;

// ❌ WRONG: OpenAPI document exposed anonymously in production
app.MapOpenApi().AllowAnonymous();

// ✅ CORRECT: Development only, or authorized
if (app.Environment.IsDevelopment()) { app.MapOpenApi(); }
else { app.MapOpenApi().RequireAuthorization("OpenApiAccess"); }

// ❌ WRONG: Duplicating the union with Produces, which then drifts
group.MapGet("/{id:guid}", GetOrder).Produces<OrderResponse>().Produces(404);

// ✅ CORRECT: Let Results<Ok<T>, NotFound> declare the responses
private static async Task<Results<Ok<OrderResponse>, NotFound>> GetOrder(Guid id) => ...

// ❌ WRONG: XML comments on a lambda or without the documentation file
app.MapGet("/orders", () => ...);   // /// <summary> above is ignored

// ✅ CORRECT: Named method with GenerateDocumentationFile enabled
app.MapGet("/orders", ListOrders);

// ❌ WRONG: Security scheme added to Components only (no requirement, UI cannot authorize)
document.Components!.SecuritySchemes!["Bearer"] = scheme;

// ✅ CORRECT: Scheme plus a document-level security requirement
document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] }];
```

---

## Agent Gotchas

1. Agents recommend `Swashbuckle.AspNetCore` and `AddSwaggerGen`. For .NET 10 use `Microsoft.AspNetCore.OpenApi`.
2. Agents write `using Microsoft.OpenApi.Models;`. In .NET 10 the types live in `Microsoft.OpenApi`.
3. Agents use `new OpenApiString(...)` and `OpenApiObject` for examples. Use `JsonValue` and `JsonObject`.
4. Agents call `app.UseSwagger()` or `app.UseSwaggerUI()`. Neither exists in the built-in stack.
5. Agents forget that `MapOpenApi()` serves `/openapi/v1.json`, and wire the UI to `/swagger/v1/swagger.json`.
6. Agents set `.WithOpenApi()`. It is superseded by built-in metadata and transformers in .NET 10.
7. Agents expect XML comments without `GenerateDocumentationFile`.
8. Agents leave the UI route mapped in production. Wrap it in an environment check.

## Prerequisites

- .NET 10+ SDK, `Microsoft.AspNetCore.OpenApi`
- `Scalar.AspNetCore` for the UI
- Typed endpoints per [minimal-api-endpoint](minimal-api-endpoint.md) so metadata is inferred

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "Generate OpenAPI documents", "Customize OpenAPI documents", "Include OpenAPI metadata", "XML documentation comment support" (ASP.NET Core 10)
- Microsoft Learn, "What's new in ASP.NET Core in .NET 10" (OpenAPI 3.1 breaking changes)
- Scalar documentation, ASP.NET Core integration and authentication guides (scalar.com, github.com/scalar/scalar)
- Mukesh Murugan, ".NET Swagger alternatives and OpenAPI" (codewithmukesh.com)

## Related Skills

- [minimal-api-endpoint](minimal-api-endpoint.md) - Source of endpoint metadata
- [api-controller](api-controller.md) - Controller metadata
- [versioning](versioning.md) - One document per API version
- [problem-details](problem-details.md) - Documenting error bodies
- [authentication](authentication.md) - Security schemes in the document
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Contract tests

## References

- [Generate OpenAPI documents](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/openapi/aspnetcore-openapi)
- [Customize OpenAPI documents](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/openapi/customize-openapi)
- [Include OpenAPI metadata](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/openapi/include-metadata)
- [XML documentation comment support](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/openapi/openapi-comments)
- [Scalar for ASP.NET Core](https://scalar.com/docs-for/dotnet)
