| Field | Value |
| --- | --- |
| name | api-controller |
| description | ASP.NET Core MVC API controllers for .NET 10+: [ApiController] behaviors, ActionResult<T>, ProducesResponseType metadata, ApiBehaviorOptions, action filters, thin controllers that dispatch to handlers, and WebApplicationFactory tests. Use when exposing HTTP endpoints with controllers instead of minimal APIs. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.AspNetCore.Mvc (shared framework), Microsoft.AspNetCore.Mvc.Testing (tests) |
| source | Microsoft Learn ASP.NET Core 10 web API docs; Code Maze; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# API Controller

## Overview

A controller groups related actions in one class and gets MVC features for free: model binding, model validation, filters, content negotiation, and conventions. Choose controllers when the team already depends on MVC filters, `ApiExplorer` conventions, JSON Patch, or OData-style extensions. Choose [minimal-api-endpoint](minimal-api-endpoint.md) for new slices when none of that is needed.

Boundaries: a controller validates input shape, calls a handler or service, and maps the outcome to HTTP. Business rules live elsewhere. See [mediatr](mediatr.md) and [cqrs](../../dotnet-software-architecture/references/cqrs.md).

Both styles can live in one app. Do not mix them inside the same feature.

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Base class | `ControllerBase` | `Controller` adds view support you do not need |
| Marker | `[ApiController]` on each controller or a shared base | Enables automatic 400s, binding inference, problem details |
| Route | `[Route("api/v{version:apiVersion}/[controller]")]` | Attribute routing is mandatory with `[ApiController]` |
| Return type | `ActionResult<T>` | Lets the action return `T` or any status result |
| Response metadata | `[ProducesResponseType<T>(201)]` | Generic attribute is available in .NET 10+ |
| Error shape | `ProblemDetails` | Automatic for 4xx via `ClientErrorMapping`, see [problem-details](problem-details.md) |
| Cross-cutting | Action or result filters | Prefer a global exception handler over exception filters |
| Streaming | `IAsyncEnumerable<T>` | Buffered by default, so only use for large sets |

## Structure

```
src/Orders/
├── Features/
│   └── Orders/
│       ├── OrdersController.cs
│       ├── Contracts/
│       │   ├── CreateOrderRequest.cs
│       │   └── OrderResponse.cs
│       └── Filters/
│           └── IdempotencyKeyFilter.cs
├── Common/
│   └── ApiControllerBase.cs
└── Program.cs
```

## Template: Controller Registration

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddControllers(options =>
    {
        options.SuppressAsyncSuffixInActionNames = true;
        options.ReturnHttpNotAcceptable = true;
    })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        options.JsonSerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
    })
    .ConfigureApiBehaviorOptions(options =>
    {
        // Keep automatic 400s but add the correlation id to every validation response
        options.InvalidModelStateResponseFactory = context =>
        {
            var problem = new ValidationProblemDetails(context.ModelState)
            {
                Status = StatusCodes.Status400BadRequest,
                Instance = context.HttpContext.Request.Path,
            };
            problem.Extensions["traceId"] = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;

            return new BadRequestObjectResult(problem) { ContentTypes = { "application/problem+json" } };
        };
    });

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.MapControllers();
app.Run();

public partial class Program { }
```

## What [ApiController] Does

| Behavior | Detail | Opt-out |
| --- | --- | --- |
| Automatic HTTP 400 | Invalid `ModelState` short-circuits before the action | `SuppressModelStateInvalidFilter` |
| Binding source inference | Complex types come from the body, `IFormFile` from the form, route-matching names from the route, the rest from the query | `SuppressInferBindingSourcesForParameters` |
| `multipart/form-data` inference | Form binding is inferred for file parameters | `SuppressConsumesConstraintForFormFileParameters` |
| Problem details for errors | Status results such as 404 get a `ProblemDetails` body | `SuppressMapClientErrors` |
| Attribute routing required | Conventional routes cannot reach the controller | none |

Only one parameter per action may be inferred from the body. A second complex parameter throws at startup, so mark it `[FromServices]` or `[FromQuery]`.

## Template: Base Class

```csharp
[ApiController]
[Produces("application/json")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")]
public abstract class ApiControllerBase : ControllerBase;
```

## Template: Orders Controller

```csharp
[Route("api/v1/orders")]
[Authorize]
public sealed class OrdersController(ISender sender) : ApiControllerBase
{
    [HttpPost]
    [ProducesResponseType<OrderResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OrderResponse>> Create(
        [FromBody] CreateOrderRequest request,
        CancellationToken cancellationToken)
    {
        var order = await sender.Send(new CreateOrderCommand(request.CustomerId, request.Lines), cancellationToken);

        return CreatedAtAction(nameof(GetById), new { id = order.Id }, order);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType<OrderResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OrderResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var order = await sender.Send(new GetOrderQuery(id), cancellationToken);

        return order is null ? NotFound() : order;
    }

    [HttpGet]
    public async Task<ActionResult<PagedResponse<OrderResponse>>> List(
        [FromQuery] ListOrdersQuery query,
        CancellationToken cancellationToken) =>
        await sender.Send(query, cancellationToken);

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken cancellationToken)
    {
        await sender.Send(new CancelOrderCommand(id), cancellationToken);

        return NoContent();
    }
}
```

`ActionResult<T>` accepts `return order;` directly, so a 200 needs no `Ok(...)` wrapper. Interfaces such as `IEnumerable<T>` cannot convert implicitly, so return a concrete type like `List<T>` or a response record.

## Template: Request and Response Contracts

Use dedicated contracts, never entities, so the wire format can change independently of persistence.

```csharp
public sealed record CreateOrderRequest(
    [property: Required, StringLength(36)] string CustomerId,
    [property: Required, MinLength(1)] IReadOnlyList<OrderLineRequest> Lines);

public sealed record OrderLineRequest(
    [property: Required] string Sku,
    [property: Range(1, 100)] int Quantity);

public sealed record ListOrdersQuery(
    [property: Range(1, int.MaxValue)] int Page = 1,
    [property: Range(1, 100)] int PageSize = 20) : IRequest<PagedResponse<OrderResponse>>;

public sealed record OrderResponse(Guid Id, string CustomerId, string Status, decimal Total);
public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);
```

Rules that DataAnnotations cannot express go to FluentValidation. See [fluent-validation](fluent-validation.md).

## Template: Action Filter

Filters suit cross-cutting concerns that need access to the bound arguments or result.

```csharp
public sealed class IdempotencyKeyFilter(IIdempotencyStore store) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!context.HttpContext.Request.Headers.TryGetValue("Idempotency-Key", out var key) || string.IsNullOrWhiteSpace(key))
        {
            context.Result = new BadRequestObjectResult(new ProblemDetails
            {
                Title = "Missing Idempotency-Key header",
                Status = StatusCodes.Status400BadRequest,
            });
            return;
        }

        if (await store.TryGetAsync(key.ToString(), context.HttpContext.RequestAborted) is { } cached)
        {
            context.Result = new ObjectResult(cached.Body) { StatusCode = cached.StatusCode };
            return;
        }

        var executed = await next();

        if (executed.Result is ObjectResult { StatusCode: { } status } result)
        {
            await store.SaveAsync(key.ToString(), status, result.Value, context.HttpContext.RequestAborted);
        }
    }
}

// Apply to one action
[HttpPost, ServiceFilter<IdempotencyKeyFilter>]
public Task<ActionResult<OrderResponse>> Create(...)
```

Register it with `builder.Services.AddScoped<IdempotencyKeyFilter>();`. Use `ServiceFilter` when the filter needs constructor injection.

## Edge Cases

- `CreatedAtAction(nameof(GetById), ...)` needs the target action to exist and be routable. Renaming `GetById` breaks the `Location` header silently at runtime.
- With `SuppressAsyncSuffixInActionNames = true`, `nameof(GetByIdAsync)` no longer matches the action name. Keep the flag and the method names consistent.
- `[FromQuery]` complex types need a public constructor or a record with parameters. Missing values take the C# default, so set defaults in the record.
- Returning `null` from `ActionResult<T>` yields a 204. Return `NotFound()` explicitly.
- Request bodies are limited by Kestrel's `MaxRequestBodySize`. Use `[RequestSizeLimit]` on upload actions only.
- `[ApiController]` 400 responses skip the action, so logging inside it never runs. Log in a filter or middleware when you need to see rejected requests.

## Testing

Integration test routing, binding, validation, and status codes through the real pipeline. See [integration-testing](../../dotnet-testing/references/integration-testing.md).

```csharp
public sealed class OrdersControllerTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
            services.AddSingleton<ISender, FakeSender>();
        })).CreateClient();

    [Fact]
    public async Task Create_ValidBody_Returns201AndLocationHeader()
    {
        var body = new CreateOrderRequest("cust-1", [new("SKU-1", 1)]);

        var response = await _client.PostAsJsonAsync("/api/v1/orders", body);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
    }

    [Fact]
    public async Task Create_EmptyLines_Returns400WithProblemJson()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/orders", new CreateOrderRequest("cust-1", []));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
```

Unit test an action by calling it and inspecting `ActionResult<T>`:

```csharp
[Fact]
public async Task GetById_Missing_ReturnsNotFound()
{
    var controller = new OrdersController(new FakeSender(returns: null));

    var result = await controller.GetById(Guid.NewGuid(), CancellationToken.None);

    Assert.IsType<NotFoundResult>(result.Result);
}
```

## Critical Rules

1. Put `[ApiController]` on a shared base class so no controller forgets automatic 400s and binding inference.
2. Return `ActionResult<T>` and declare every status with `[ProducesResponseType]` so OpenAPI is complete.
3. Use `CreatedAtAction` or `CreatedAtRoute` for 201, so the `Location` header is correct.
4. Accept `CancellationToken` in every async action, so abandoned requests stop work.
5. Keep controllers thin: bind, dispatch, map. Business rules in a handler make them testable without HTTP.
6. Use request and response records, never entities, so persistence changes do not break clients.
7. Handle exceptions once with `IExceptionHandler`, not `try/catch` in actions. See [problem-details](problem-details.md).
8. Name routes with `Route("api/v1/[controller]")` plus explicit verbs, so versioning has a stable prefix. See [versioning](versioning.md).

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: Business logic in the controller action
[HttpPost]
public IActionResult Create(CreateOrderRequest request)
{
    if (request.Lines.Sum(l => l.Quantity) > 100) return BadRequest();
    _db.Orders.Add(new Order(request));
    _db.SaveChanges();
    return Ok();
}

// ✅ CORRECT: Action dispatches a command through MediatR
[HttpPost]
public async Task<ActionResult<OrderResponse>> Create(CreateOrderRequest request, CancellationToken ct)
{
    var order = await sender.Send(new CreateOrderCommand(request.CustomerId, request.Lines), ct);
    return CreatedAtAction(nameof(GetById), new { id = order.Id }, order);
}

// ❌ WRONG: Returning the entity (leaks persistence shape)
public async Task<Order> Get(Guid id) => await _db.Orders.FindAsync(id);

// ✅ CORRECT: Return a response record through ActionResult<T>
public async Task<ActionResult<OrderResponse>> Get(Guid id, CancellationToken ct) =>
    await sender.Send(new GetOrderQuery(id), ct) is { } order ? order : NotFound();

// ❌ WRONG: Blocking on async work starves the thread pool
var flight = _flights.GetAsync(id).Result;

// ✅ CORRECT: Await and pass the request token
var flight = await _flights.GetAsync(id, cancellationToken);

// ❌ WRONG: Swallowing exceptions and returning 200
try { await _booking.CancelAsync(id); } catch { }
return Ok();

// ✅ CORRECT: Let the exception handler produce the problem response
await _booking.CancelAsync(id, cancellationToken);
return NoContent();

// ❌ WRONG: Manual ModelState check that [ApiController] already performs
if (!ModelState.IsValid) return BadRequest(ModelState);

// ✅ CORRECT: Rely on [ApiController] automatic 400 responses
[ApiController]
public sealed class OrdersController : ControllerBase

// ❌ WRONG: Ad hoc error bodies per action
return BadRequest(new { error = "bad order" });

// ✅ CORRECT: ProblemDetails with a status and title
return Problem(title: "Invalid order", statusCode: StatusCodes.Status422UnprocessableEntity);

// ❌ WRONG: Interface as the type argument blocks implicit conversion of the return value
public async Task<ActionResult<IEnumerable<OrderResponse>>> List() => await GetAsync();

// ✅ CORRECT: Concrete or wrapper type
public async Task<ActionResult<PagedResponse<OrderResponse>>> List() => await GetAsync();
```

---

## Agent Gotchas

1. Agents inherit from `Controller` instead of `ControllerBase`. API controllers do not need view support.
2. Agents omit `[ApiController]` and then add manual `ModelState.IsValid` checks. Add the attribute instead.
3. Agents return `IActionResult` everywhere. Use `ActionResult<T>` so OpenAPI infers the success type.
4. Agents forget `[ProducesResponseType]` for 400, 404, and 409, so generated clients miss error cases.
5. Agents use `Results.Ok(...)` or `TypedResults` in controllers. Those belong to minimal APIs, use MVC result helpers here.
6. Agents bind two complex parameters from the body. Only one `[FromBody]` is allowed per action.
7. Agents add `Async` suffix to a method and then reference it by the old name in `CreatedAtAction`. Match `SuppressAsyncSuffixInActionNames`.
8. Agents catch exceptions in the action and rewrap them. Throw domain exceptions and map them in the exception handler.

## Prerequisites

- .NET 10+ SDK
- A handler layer (MediatR or services) behind the controller
- Optional: `Asp.Versioning.Mvc` for versioned routes, see [versioning](versioning.md)

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "Create web APIs with ASP.NET Core" (ASP.NET Core 10 docs)
- Microsoft Learn, "Controller action return types in ASP.NET Core web API"
- Microsoft Learn, "Handle errors in ASP.NET Core APIs"
- Code Maze, "ASP.NET Core Web API Return Types" (code-maze.com)

## Related Skills

- [minimal-api-endpoint](minimal-api-endpoint.md) - Endpoints without controllers
- [problem-details](problem-details.md) - Error responses
- [openapi](openapi.md) - Documenting controller endpoints
- [versioning](versioning.md) - Versioned controllers
- [mediatr](mediatr.md) - Dispatching requests from controllers
- [fluent-validation](fluent-validation.md) - Rich request validation
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Hosting the API in tests

## References

- [Create web APIs with ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/web-api/)
- [Controller action return types](https://learn.microsoft.com/en-us/aspnet/core/web-api/action-return-types)
- [Handle errors in ASP.NET Core APIs](https://learn.microsoft.com/en-us/aspnet/core/web-api/handle-errors)
- [Filters in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/mvc/controllers/filters)
