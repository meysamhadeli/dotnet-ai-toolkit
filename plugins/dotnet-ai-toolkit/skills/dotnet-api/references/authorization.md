| Field | Value |
| --- | --- |
| name | authorization |
| description | Policy-based authorization for ASP.NET Core .NET 10+: named policies, fallback and default policy, scope and role claims, custom requirements and handlers, resource-based ownership checks, permission policies, custom 401 and 403 responses, and tests with a fake authentication handler. Use when restricting endpoints by role, scope, claim, or resource ownership. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.AspNetCore.Authorization, Microsoft.AspNetCore.TestHost (tests) |
| source | Microsoft Learn ASP.NET Core 10 docs; Mukesh Murugan; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Authorization

## Overview

Authorization decides what an authenticated caller may do. Authentication ([authentication](authentication.md)) produces a `ClaimsPrincipal`; authorization evaluates policies against it and, for some rules, against the resource being touched.

Building blocks:

- A policy is a named set of requirements. All requirements must pass.
- A requirement is a small data class that describes a condition.
- A handler evaluates one requirement. If a requirement has several handlers, any one succeeding is enough.
- A resource-based check calls `IAuthorizationService` from the endpoint, because the resource is only known after loading it.

Boundaries: authorization lives at the HTTP edge and in handlers that implement requirements. Domain invariants, such as "an order cannot be cancelled after shipment", are business rules and stay in the domain. Never confuse the two: a 403 means "you may not", a 409 or 422 means "the state does not allow it".

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Register policy | `AddAuthorizationBuilder().AddPolicy(name, p => ...)` | Fluent registration in .NET 8+ |
| Apply to endpoint | `.RequireAuthorization("policy")` | Prefer on `MapGroup` |
| Default deny | `FallbackPolicy = RequireAuthenticatedUser()` | Covers endpoints with no metadata |
| Opt out | `.AllowAnonymous()` | Explicit and reviewable |
| Claim rule | `RequireClaim("scope", "orders.write")` | Space-delimited scope needs a custom check |
| Role rule | `RequireRole("admin")` | Roles are just claims |
| Complex rule | `IAuthorizationRequirement` plus handler | Injectable, testable |
| Resource rule | `authz.AuthorizeAsync(user, resource, policy)` | Ownership, tenant, state |
| Custom response | `IAuthorizationMiddlewareResultHandler` | Problem details for 401 and 403 |
| Status codes | 401 anonymous, 403 authenticated but denied | Do not mix up |

## Structure

```
src/Orders.Api/
├── Common/
│   └── Security/
│       ├── Policies.cs                     // names as constants
│       ├── AuthorizationExtensions.cs      // AddApiAuthorization
│       ├── ScopeRequirement.cs             // scope claim parsing
│       ├── OrderOwnerRequirement.cs        // requirement and handlers
│       └── ProblemDetailsAuthorizationHandler.cs
├── Features/Orders/...
└── Program.cs
tests/Orders.Api.Tests/
└── AuthorizationTests.cs
```

## Template: Policies as Constants

```csharp
public static class Policies
{
    public const string OrdersRead = "orders:read";
    public const string OrdersWrite = "orders:write";
    public const string OrderOwner = "orders:owner";
    public const string Admin = "admin";
}
```

Constants prevent typos in strings that fail silently. A policy name that is not registered throws at request time, not at startup, so keep the list small and shared.

## Template: Registering Policies

```csharp
public static class AuthorizationExtensions
{
    public static IServiceCollection AddApiAuthorization(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            // Every endpoint without explicit metadata requires a signed-in caller.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build())
            .AddPolicy(Policies.OrdersRead, p => p.RequireAuthenticatedUser().AddRequirements(new ScopeRequirement("orders.read")))
            .AddPolicy(Policies.OrdersWrite, p => p.RequireAuthenticatedUser().AddRequirements(new ScopeRequirement("orders.write")))
            .AddPolicy(Policies.Admin, p => p.RequireRole("admin"))
            .AddPolicy(Policies.OrderOwner, p => p.RequireAuthenticatedUser().AddRequirements(new OrderOwnerRequirement()));

        services.AddSingleton<IAuthorizationHandler, ScopeHandler>();
        services.AddScoped<IAuthorizationHandler, OrderOwnerHandler>();
        services.AddScoped<IAuthorizationHandler, AdminOrderHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, ProblemDetailsAuthorizationHandler>();
        return services;
    }
}
```

How the three policy levels relate:

- The default policy applies to a bare `[Authorize]` or `RequireAuthorization()` with no name. It requires an authenticated user.
- The fallback policy applies to endpoints that carry no authorization metadata at all. With it set, forgetting an attribute no longer exposes an endpoint.
- Explicit policies on an endpoint override both for that endpoint. `AllowAnonymous` removes the check.

Register handlers as singletons when they are stateless and scoped when they use scoped services such as a `DbContext`.

## Template: Scope Requirement

OAuth scopes arrive as one space-delimited `scope` claim (some providers send several `scp` claims). `RequireClaim("scope", "orders.write")` would fail against `"orders.read orders.write"`, so parse it.

```csharp
public sealed record ScopeRequirement(string Scope) : IAuthorizationRequirement;

public sealed class ScopeHandler : AuthorizationHandler<ScopeRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ScopeRequirement requirement)
    {
        var scopes = context.User.FindAll("scope")
            .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        if (scopes.Contains(requirement.Scope, StringComparer.Ordinal))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
```

Because the token's claim names stay as issued (`MapInboundClaims = false`), policies read `scope`, `role`, and `sub` directly.

## Template: Applying Policies to Endpoints

```csharp
public static RouteGroupBuilder MapOrders(this IEndpointRouteBuilder app)
{
    var group = app.MapGroup("/api/v1/orders")
        .WithTags("Orders")
        .RequireAuthorization(Policies.OrdersRead);   // default for the group

    group.MapGet("/", ListOrders);
    group.MapGet("/{id:guid}", GetOrder);

    group.MapPost("/", CreateOrder).RequireAuthorization(Policies.OrdersWrite);
    group.MapDelete("/{id:guid}", CancelOrder).RequireAuthorization(Policies.OrdersWrite);

    app.MapGet("/health/live", () => Results.Ok()).AllowAnonymous();
    return group;
}
```

When an endpoint repeats `RequireAuthorization` on top of a group policy, both apply, so the caller needs read and write scopes. That is usually intended. To loosen a group policy for one endpoint, build the group without it and apply per endpoint.

## Template: Resource-Based Ownership

Route level policies cannot know who owns order `{id}`. Load the resource, then authorize against it.

```csharp
public sealed record OrderOwnerRequirement : IAuthorizationRequirement;

// Owner may act on their own order.
public sealed class OrderOwnerHandler : AuthorizationHandler<OrderOwnerRequirement, Order>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, OrderOwnerRequirement requirement, Order order)
    {
        if (Guid.TryParse(context.User.FindFirstValue("sub"), out var userId) && order.CustomerId == userId)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

// An admin may act on any order. Two handlers for one requirement mean OR.
public sealed class AdminOrderHandler : AuthorizationHandler<OrderOwnerRequirement, Order>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, OrderOwnerRequirement requirement, Order order)
    {
        if (context.User.IsInRole("admin"))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
```

Endpoint:

```csharp
private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> CancelOrder(
    Guid id,
    ClaimsPrincipal user,
    IOrderRepository orders,
    IAuthorizationService authz,
    CancellationToken ct)
{
    var order = await orders.FindAsync(id, ct);
    if (order is null)
    {
        return TypedResults.NotFound();
    }

    var result = await authz.AuthorizeAsync(user, order, Policies.OrderOwner);
    if (!result.Succeeded)
    {
        return TypedResults.Forbid();
    }

    order.Cancel();
    await orders.SaveAsync(ct);
    return TypedResults.NoContent();
}
```

Notes:

- Handlers can be typed on the resource, so the handler only runs when you pass a matching resource.
- Missing resource and forbidden resource leak different facts. For private data where existence is itself sensitive, return `NotFound` for both cases. For ordinary tenant APIs, 403 is acceptable.
- For lists, filter in the query (`WHERE CustomerId = @user`) rather than loading everything and authorizing each row.
- A handler that does not call `Succeed` does not deny by itself, it just does not approve. Call `context.Fail()` only for a hard denial that no other handler may override, such as a suspended account.

## Template: Permission Policies

Role strings spread through code age badly. Map roles to fine-grained permissions in one place, and let policies ask for permissions.

```csharp
public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

public sealed class PermissionHandler(IPermissionService permissions)
    : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (!Guid.TryParse(context.User.FindFirstValue("sub"), out var userId))
        {
            return;
        }

        if (await permissions.HasAsync(userId, requirement.Permission))
        {
            context.Succeed(requirement);
        }
    }
}
```

Register one policy per permission in a loop over a known list. A custom `IAuthorizationPolicyProvider` can build policies from names on demand, but it adds moving parts, so use it only when the permission list is truly dynamic. Cache `IPermissionService` results, see [caching](caching.md), because handlers run on every request.

## Template: Custom 401 and 403 Responses

By default the middleware writes an empty 401 or 403 through the authentication scheme. Replace the result handler to return problem details while keeping the default behavior for success.

```csharp
public sealed class ProblemDetailsAuthorizationHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(
        RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (result.Forbidden)
        {
            var service = context.RequestServices.GetRequiredService<IProblemDetailsService>();
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await service.WriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails = { Status = 403, Title = "Forbidden", Detail = "You do not have permission for this action." },
            });
            return;
        }

        await _default.HandleAsync(next, context, policy, result);
    }
}
```

Anonymous callers (`result.Challenged`) can keep the default so the scheme adds its `WWW-Authenticate` header. See [problem-details](problem-details.md).

## Pipeline Order

```csharp
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseRateLimiter();      // after authentication so limits can key on the user
app.UseAuthorization();
app.MapOrders();
```

`UseRouting` is implicit in minimal APIs, so authorization sees the matched endpoint and its metadata. Authorization handlers run even when authentication failed, and handlers can run in any order, so never rely on order and never assume `User.Identity` is authenticated inside a handler without checking.

## Testing

Swap the real scheme for a fake that builds a principal from request headers. That lets each test choose scopes, roles, and the user id without minting tokens, while the policies run for real.

```csharp
public sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme = "Test";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Test-User", out var user))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim> { new("sub", user.ToString()) };
        if (Request.Headers.TryGetValue("X-Test-Scope", out var scope)) claims.Add(new("scope", scope.ToString()));
        if (Request.Headers.TryGetValue("X-Test-Role", out var role)) claims.Add(new("role", role.ToString()));

        var identity = new ClaimsIdentity(claims, Scheme, nameType: "sub", roleType: "role");
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
    }
}

public sealed class AuthorizationTests : IAsyncLifetime
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Stranger = Guid.NewGuid();
    private static readonly Guid OrderId = Guid.NewGuid();

    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(TestAuthHandler.Scheme).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.Scheme, null);
        builder.Services.AddApiAuthorization();
        builder.Services.AddProblemDetails();
        builder.Services.AddSingleton<IOrderRepository>(new InMemoryOrderRepository(new Order(OrderId, Owner)));

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapOrders();
        _app.MapGet("/public", () => "open").AllowAnonymous();
        _app.MapGet("/unmarked", () => "fallback"); // no metadata: fallback policy must protect it

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, Guid? user = null, string? scope = null, string? role = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (user is not null) request.Headers.Add("X-Test-User", user.ToString());
        if (scope is not null) request.Headers.Add("X-Test-Scope", scope);
        if (role is not null) request.Headers.Add("X-Test-Role", role);
        return _client.SendAsync(request);
    }

    [Fact]
    public async Task Fallback_policy_blocks_unmarked_endpoint_for_anonymous() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/unmarked")).StatusCode);

    [Fact]
    public async Task AllowAnonymous_endpoint_is_open() =>
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/public")).StatusCode);

    [Fact]
    public async Task Missing_scope_returns_403() =>
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendAsync(HttpMethod.Get, "/api/v1/orders", Owner, scope: "profile")).StatusCode);

    [Fact]
    public async Task Space_delimited_scope_is_parsed() =>
        Assert.Equal(HttpStatusCode.OK,
            (await SendAsync(HttpMethod.Get, "/api/v1/orders", Owner, scope: "profile orders.read")).StatusCode);

    [Fact]
    public async Task Owner_can_cancel_own_order() =>
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendAsync(HttpMethod.Delete, $"/api/v1/orders/{OrderId}", Owner, scope: "orders.read orders.write")).StatusCode);

    [Fact]
    public async Task Stranger_cannot_cancel_order() =>
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendAsync(HttpMethod.Delete, $"/api/v1/orders/{OrderId}", Stranger, scope: "orders.read orders.write")).StatusCode);

    [Fact]
    public async Task Admin_can_cancel_any_order() =>
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendAsync(HttpMethod.Delete, $"/api/v1/orders/{OrderId}", Stranger, scope: "orders.read orders.write", role: "admin")).StatusCode);
}
```

Each test builds its own host in `InitializeAsync`, so state changed by one test (the cancelled order) never leaks into another. Test handlers directly with `AuthorizationHandlerContext` for pure unit tests, and keep end-to-end cases for wiring: group policy, fallback, and 401 versus 403. See [integration-testing](../../dotnet-testing/references/integration-testing.md).

## Critical Rules

1. Set a fallback policy requiring an authenticated user. Opt out with `AllowAnonymous` so exposure is deliberate.
2. Use named policies from shared constants, not role strings scattered through endpoints.
3. Return 401 for anonymous callers and 403 for authenticated callers who lack permission.
4. Check resource ownership or tenant in a handler after loading the resource. A route policy alone does not prove ownership.
5. Filter list queries by the caller instead of loading everything then authorizing row by row.
6. Multiple handlers for one requirement mean OR, multiple requirements in a policy mean AND. Design with that in mind.
7. Call `context.Fail()` only for hard denial. Otherwise just do not call `Succeed`.
8. Keep handlers fast and cache permission lookups, because they run on every request.
9. Authorization is not validation of business state. Use 409 or 422 for state conflicts.
10. Read the user id from the `sub` claim as issued. Never trust an id supplied in the body or query.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: Any authenticated user can delete any order
group.MapDelete("/{id:guid}", async (Guid id, IOrderService orders) =>
{
    await orders.DeleteAsync(id);
    return Results.NoContent();
});

// ✅ CORRECT: Load, authorize against the resource, then act
var order = await orders.FindAsync(id, ct);
if (order is null) return TypedResults.NotFound();
if (!(await authz.AuthorizeAsync(user, order, Policies.OrderOwner)).Succeeded) return TypedResults.Forbid();

// ❌ WRONG: Role string repeated across endpoints
[Authorize(Roles = "Admin")]
public IActionResult Cancel(Guid id) => Ok();

// ✅ CORRECT: Named policy shared by all endpoints
group.MapDelete("/{id:guid}", CancelOrder).RequireAuthorization(Policies.OrdersWrite);

// ❌ WRONG: Scope claim compared as a whole string
policy.RequireClaim("scope", "orders.write"); // fails for "orders.read orders.write"

// ✅ CORRECT: Split the claim and check membership
policy.AddRequirements(new ScopeRequirement("orders.write"));

// ❌ WRONG: Endpoint without metadata is public by accident
app.MapGet("/internal/report", GenerateReport);

// ✅ CORRECT: Fallback policy requires sign-in unless you say otherwise
options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();

// ❌ WRONG: Caller identity taken from the request body
app.MapPost("/orders", (CreateOrder cmd) => Create(cmd.CustomerId, cmd));

// ✅ CORRECT: Identity from the authenticated principal
app.MapPost("/orders", (CreateOrder cmd, ClaimsPrincipal user) => Create(Guid.Parse(user.FindFirstValue("sub")!), cmd));

// ❌ WRONG: Load all rows, filter by permission in memory
var all = await db.Orders.ToListAsync(ct);
return all.Where(o => CanSee(user, o));

// ✅ CORRECT: Filter in the query
var mine = await db.Orders.Where(o => o.CustomerId == userId).ToListAsync(ct);

// ❌ WRONG: Handler fails everything on a normal mismatch
if (order.CustomerId != userId) context.Fail(); // blocks other handlers such as admin

// ✅ CORRECT: Succeed only when the rule matches, let others decide
if (order.CustomerId == userId) context.Succeed(requirement);

// ❌ WRONG: 403 used for a business state conflict
if (order.IsShipped) return TypedResults.Forbid();

// ✅ CORRECT: 409 for state, 403 for permission
if (order.IsShipped) return TypedResults.Conflict();
```

---

## Agent Gotchas

1. Agents write `[Authorize(Roles = "...")]` everywhere. Use named policies and a fallback policy.
2. Agents forget ownership checks, leaving insecure direct object reference holes, and treat a route level role as enough.
3. Agents use `RequireClaim("scope", ...)` for OAuth scopes. Scopes are usually one space-delimited claim.
4. Agents call `context.Fail()` on mismatch in an owner handler, which breaks admin-override handlers.
5. Agents register a scoped handler as a singleton and fail with a captive dependency error on the first request.
6. Agents return `Results.Unauthorized()` for denied users. Authenticated but denied is 403.
7. Agents put `UseAuthorization()` before `UseAuthentication()`, so every policy sees an anonymous user.
8. Agents trust a `userId` field from the request body or route for ownership instead of the `sub` claim.

## Prerequisites

- .NET 10+ SDK
- Working authentication that yields `sub`, `scope`, and `role` claims, see [authentication](authentication.md)
- An error format for 401 and 403, see [problem-details](problem-details.md)

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "Policy-based authorization in ASP.NET Core" and "Resource-based authorization in ASP.NET Core" (ASP.NET Core 10 docs)
- Microsoft Learn, "Customize the behavior of AuthorizationMiddleware"
- Mukesh Murugan, "Policy-Based Authorization in ASP.NET Core - A .NET 10 Guide" (codewithmukesh.com)
- C# Corner, "Enforcing Role-Based Policies and Resource-Ownership Checks in ASP.NET Core"

## Related Skills

- [authentication](authentication.md) - Establishes the identity and claims
- [problem-details](problem-details.md) - Error body for 401 and 403
- [minimal-api-endpoint](minimal-api-endpoint.md) - Applying policies to endpoints and groups
- [api-controller](api-controller.md) - `[Authorize]` in controllers
- [caching](caching.md) - Caching permission lookups
- [rate-limiting](rate-limiting.md) - Per-user limits after authentication
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Hosting the API in tests

## References

- [Policy-based authorization](https://learn.microsoft.com/en-us/aspnet/core/security/authorization/policies)
- [Resource-based authorization](https://learn.microsoft.com/en-us/aspnet/core/security/authorization/resourcebased)
- [Customize AuthorizationMiddleware behavior](https://learn.microsoft.com/en-us/aspnet/core/security/authorization/customizingauthorizationmiddlewareresponse)
- [Authorization in minimal APIs](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/security)
