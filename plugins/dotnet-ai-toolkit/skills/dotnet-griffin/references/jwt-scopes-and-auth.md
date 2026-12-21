| Field | Value |
| --- | --- |
| name | jwt-scopes-and-auth |
| description | Griffin.Jwt authentication: AddJwt bearer setup from the Jwt configuration section, API scope and admin role policies applied to endpoints, outbound token forwarding with AuthHeaderHandler, and the limits of startup validation. Use when an API validates bearer tokens or enforces scopes and roles. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.Jwt (Duende.IdentityServer.EntityFramework 7.4+, Microsoft.AspNetCore.Authentication.JwtBearer 10+), Griffin.Core, Griffin.Web |
| source | Griffin src/Jwt/README.md, JwtExtensions.cs, AuthHeaderHandler.cs |
| verified_with | Griffin source (local checkout); Duende.IdentityServer.EntityFramework 7.4.5; Microsoft.AspNetCore.Authentication.JwtBearer 10.0.3; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# JWT Scopes and Auth

## Overview

Griffin.Jwt configures ASP.NET Core JWT bearer authentication from a `Jwt` configuration section. It defines authorization policies for an API scope and for admin roles, and it provides a delegating handler that forwards the caller's token to outbound calls. Endpoint wiring is in [minimal-endpoint-discovery](minimal-endpoint-discovery.md). The identity provider and token issuance are outside this module. For the general concepts, see [authentication](../../dotnet-api/references/authentication.md) and [authorization](../../dotnet-api/references/authorization.md).

## Quick Reference

| Item | Use |
| --- | --- |
| Registration | `builder.Services.AddJwt()` |
| Pipeline | `app.UseAuthentication()` then `app.UseAuthorization()` |
| Configuration | `Jwt:Authority` and `Jwt:Audience` |
| Scope policy | `nameof(ApiScope)` (string `"ApiScope"`): the `scope` claim equals `Jwt:Audience` |
| Role policies | `IdentityConstant.Role.Admin` and `IdentityConstant.Role.User` |
| Endpoint protection | `.RequireAuthorization(nameof(ApiScope))` |
| Token forwarding | `AuthHeaderHandler` added with `AddHttpMessageHandler<AuthHeaderHandler>()` |
| Clock skew | 2 seconds |
| Claim mapping | `MapInboundClaims` is `false` |
| Current user | `ICurrentUserProvider.GetCurrentUserId()` returns `long?`, but `0` when the claim is missing or not numeric |

## Decision Guide

| Situation | Use |
| --- | --- |
| Any authenticated caller of the API | Scope policy `nameof(ApiScope)` |
| Administrative action | Role policy `IdentityConstant.Role.Admin` |
| Call another service on the caller's behalf | `AuthHeaderHandler` on that client |
| Call a third-party service | Separate client with its own credentials |
| Check a claim inline in a handler | Do not. Use a named policy. |

## Structure

```
Orders/
  Extensions/Security/JwtConfiguration.cs      // AddJwt, if the service keeps it in one place
  Features/GettingOrders/V1/GetOrders.cs        // RequireAuthorization
  Infrastructure/Http/OrdersHttpClients.cs      // AuthHeaderHandler on the typed client
  appsettings.json                              // Jwt:Authority, Jwt:Audience
```

## Templates

Illustrative template, not sample code.

Registration and pipeline:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddJwt();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.Run();
```

Configuration:

```json
{
  "Jwt": {
    "Authority": "https://identity.internal.example",
    "Audience": "orders-api"
  }
}
```

Endpoint protected by the scope policy:

```csharp
public sealed class GetOrdersEndpoint : IMinimalEndpoint
{
    public IEndpointRouteBuilder MapEndpoint(IEndpointRouteBuilder builder)
    {
        builder.MapGet("/orders", GetOrders)
            .RequireAuthorization(nameof(ApiScope));

        return builder;
    }
}
```

Admin-only endpoint:

```csharp
builder.MapDelete("/orders/{id:guid}", DeleteOrder)
    .RequireAuthorization(IdentityConstant.Role.Admin);
```

Forwarding the caller's token to another service:

```csharp
builder.Services.AddHttpContextAccessor();
builder.Services.AddTransient<AuthHeaderHandler>();

builder.Services.AddHttpClient<InventoryClient>()
    .AddHttpMessageHandler<AuthHeaderHandler>();
```

Bearer validation settings that `AddJwt` applies (verified in `JwtExtensions.cs`):

| Option | Value |
| --- | --- |
| `Authority` | `Jwt:Authority` |
| `Audience` | `Jwt:Audience` |
| `RequireHttpsMetadata` | `false` |
| `ValidateIssuer` | `true`, `ValidIssuers = [Authority]` |
| `ValidateAudience` | `true`, `ValidAudiences = [Audience]` |
| `ValidateLifetime` | `true`, `ClockSkew = 2 seconds` |
| `ValidateIssuerSigningKey` | `true` |
| `NameClaimType` | `name` |
| `RoleClaimType` | `role` |
| `MapInboundClaims` | `false` |

Policies that `AddJwt` defines:

| Policy | Name | Requirement |
| --- | --- | --- |
| API scope | `nameof(ApiScope)` (`"ApiScope"`) | JwtBearer scheme, authenticated user, claim `scope` equals `Jwt:Audience` |
| Admin | `IdentityConstant.Role.Admin` (`"admin"`) | JwtBearer scheme, role `admin` |
| User | `IdentityConstant.Role.User` (`"user"`) | JwtBearer scheme, role `user` |

Protect a route group, so every endpoint inherits the scope policy:

```csharp
var orders = builder.MapGroup("/orders")
    .RequireAuthorization(nameof(ApiScope));

orders.MapGet("/", GetOrders);
orders.MapPost("/", PlaceOrder);
```

Require the scope and the admin role together. Policies in one `RequireAuthorization` call are combined with AND:

```csharp
builder.MapDelete("/orders/{id:guid}", DeleteOrder)
    .RequireAuthorization(nameof(ApiScope), IdentityConstant.Role.Admin);
```

Reading the current user in a handler. `GetCurrentUserId()` returns `long?`, and `0` when the claim is missing:

```csharp
public sealed class GetMyOrdersHandler(OrdersDbContext db, ICurrentUserProvider currentUser)
    : IQueryHandler<GetMyOrders, List<OrderDto>>
{
    public async Task<List<OrderDto>> Handle(GetMyOrders request, CancellationToken cancellationToken)
    {
        var userId = currentUser.GetCurrentUserId();

        // 0 means no NameIdentifier claim, not a user with id 0
        if (userId is null or 0)
            return [];

        return await db.Orders
            .Where(o => o.CreatedBy == userId)
            .Select(o => new OrderDto(o.Id, o.Status))
            .ToListAsync(cancellationToken);
    }
}
```

`ICurrentUserProvider` is defined in Griffin.Web but Griffin does not register an implementation. Add it in the composition root:

```csharp
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserProvider, CurrentUserProvider>();
```

## Edge Cases

- `AddJwt` binds the `Jwt` section to `JwtBearerOptions`. Only `Authority` and `Audience` feed the validation parameters; other keys in the section are ignored.
- An empty `Authority` or `Audience` is not rejected at startup. Requests fail with 401 until both are set.
- `MapInboundClaims` is `false`, so claims stay raw: `sub`, `name`, `role`, `scope`. `User.Identity.Name` reads the `name` claim and `User.IsInRole` reads the `role` claim, because `NameClaimType` and `RoleClaimType` are set.
- `CurrentUserProvider.GetCurrentUserId()` reads `ClaimTypes.NameIdentifier`. With raw claims, a token that carries only `sub` does not populate that type, so the method returns `0` (source-derived; runtime unverified). Read the `sub` claim, or map the claim in the token, if you need the id.
- The scope policy requires the `scope` claim to equal `Jwt:Audience` exactly. Multiple scopes in one token are space-delimited; the policy requires a claim with that exact value.
- `RequireHttpsMetadata` is `false`. Metadata is fetched and validated over whatever scheme `Authority` uses; TLS is the deployment's job.
- The role and admin policies name the JwtBearer scheme explicitly. `TestFixture` swaps the default scheme for FakeJwtBearer and overrides only `ApiScope`, so a role-policy test depends on scheme replacement (unverified).
- `AuthHeaderHandler` strips the literal prefix `Bearer ` case-sensitively. An inbound header written as `bearer <token>` is not stripped and the outbound header repeats the prefix.
- With no inbound `Authorization` header, the handler sets `Bearer` with a null parameter, so the outbound request carries an `Authorization: Bearer` header with no token (source-derived; exact header string unverified).
- `ICurrentUserProvider` is not registered by any Griffin module. Without a manual registration, injecting it into `AppDbContextBase` or a handler fails at resolve time.

## Testing

- Derive from `TestFixture<TEntryPoint>` in [testbase-integration-tests](testbase-integration-tests.md). Its `HttpClient` sends a fake bearer token with a name claim, role `admin`, and a hard-coded `scope` literal. The fixture overrides only the `ApiScope` policy.
- 401: send a request with an anonymous client, `new HttpClient { BaseAddress = fixture.HttpClient.BaseAddress }`, and assert `Unauthorized` on each protected route.
- 403 scope: call `SetFakeBearerToken` on the client you send with, using a `scope` claim that differs from the fixture literal. Assert `Forbidden`.
- 403 role: call `SetFakeBearerToken` with `ClaimTypes.Role` set to `user` on an admin-only route, and assert `Forbidden` (unverified: the fixture does not override the role policy, so this depends on the claim type matching).
- Forwarding: set `Request.Headers["Authorization"]` on `fixture.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext`. The fixture registers that accessor as a substitute singleton. Call the client, and assert a stub `DelegatingHandler` receives the same value.

### Anonymous request returns 401

```csharp
var anonymous = new HttpClient { BaseAddress = fixture.HttpClient.BaseAddress };

var response = await anonymous.GetAsync("/orders");

Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
```

### Wrong scope returns 403

The fixture token carries the scope `flight-api`. Set a different scope on the client you send with:

```csharp
var client = fixture.Factory.CreateClient();
client.SetFakeBearerToken(new Dictionary<string, object>
{
    { ClaimTypes.Name, "test@sample.com" },
    { "scope", "another-api" },
});

var response = await client.GetAsync("/orders");

Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
```

### Forwarded header reaches the outbound request

```csharp
var context = fixture.ServiceProvider
    .GetRequiredService<IHttpContextAccessor>().HttpContext!;

context.Request.Headers["Authorization"] = "Bearer abc123";

var captured = new List<string?>();
var handler = new AuthHeaderHandler(context) { InnerHandler = new CaptureHandler(captured) };

await new HttpClient(handler).GetAsync("http://inventory/ping");

Assert.Equal("Bearer abc123", captured.Single());
```

`CaptureHandler` is a stub `DelegatingHandler` that records `request.Headers.Authorization?.ToString()`. The value shows the `Bearer ` prefix is removed and re-added once.

### Current user in a handler

Set `ClaimTypes.NameIdentifier` on the fake context and assert that `ICurrentUserProvider.GetCurrentUserId()` returns the value. Without the claim, assert `0`, which is the documented missing-claim result.

## Critical Rules

1. Set `Jwt:Authority` and `Jwt:Audience` in every environment. Check them at deployment, because a missing value is not reported at startup.
2. Protect endpoints with `RequireAuthorization` using a named policy. Do not check claims inline.
3. Call `UseAuthentication` before `UseAuthorization`, and both before endpoints.
4. Register `IHttpContextAccessor` before `AuthHeaderHandler` is used.
5. Forward the token only to services you trust. A handler sends the caller's credentials to whatever URL the client uses.
6. Use role policies for administrative actions and scope policies for API access.
7. Keep the audience equal to the service's API scope name, because the scope policy checks it.
8. Set `Jwt:Authority` to the exact `iss` value. `ValidIssuers` is set to `Authority`, so a trailing-slash mismatch fails validation.
9. Read the user id from the raw `sub` claim. `MapInboundClaims` is `false`, so `ClaimTypes.NameIdentifier` is not populated (source-derived; unverified).
10. Check roles against `IdentityConstant.Role.Admin` (`"admin"`) rather than literal strings.
11. Terminate TLS at the edge. `AddJwt` sets `RequireHttpsMetadata = false`.
12. Do not issue tokens that expire within the 2-second `ClockSkew` window.
13. Register `ICurrentUserProvider` yourself. `AddJwt` does not register it, so `AppDbContextBase` and handlers that inject it fail until you do.
14. Read the `sub` claim when you need the user id. `GetCurrentUserId()` reads `ClaimTypes.NameIdentifier`, which a raw `sub` claim does not populate.
15. Check `RequireAuthorization` policy names against the module constants: `nameof(ApiScope)` is the literal `"ApiScope"`, and the role names come from `IdentityConstant.Role`.
16. Combine policies in one call only when both must pass. `RequireAuthorization("A", "B")` requires A and B; separate calls also require both.
17. Send lowercase or consistent `Bearer ` casing in inbound headers when `AuthHeaderHandler` strips the prefix.

## Anti-Patterns

❌ WRONG: checking the claim inside the handler.

```csharp
if (!user.HasClaim("scope", "orders-api")) return Results.Forbid();
```

✅ CORRECT: `.RequireAuthorization(nameof(ApiScope))` on the route.

❌ WRONG: forwarding the header to a third-party host.

```csharp
builder.Services.AddHttpClient("partner").AddHttpMessageHandler<AuthHeaderHandler>();
```

✅ CORRECT: forward only to services you own, and use a separate client for third parties with its own credentials.

❌ WRONG: `UseAuthorization` before `UseAuthentication`.

✅ CORRECT: `UseAuthentication` first, then `UseAuthorization`.

❌ WRONG: a missing `IHttpContextAccessor` registration.

✅ CORRECT: `AddHttpContextAccessor()` in `Program`.

❌ WRONG: an API route with `RequireAuthorization()` and no policy. It checks only that a user is authenticated.

```csharp
builder.MapGet("/orders", GetOrders).RequireAuthorization();
```

✅ CORRECT: `.RequireAuthorization("ApiScope")`, which requires the scope claim.

❌ WRONG: reading the user id from `ClaimTypes.NameIdentifier`. With `MapInboundClaims` false, the token's `sub` claim is not mapped to it.

```csharp
var id = user.FindFirstValue(ClaimTypes.NameIdentifier);
```

✅ CORRECT: `var id = user.FindFirstValue("sub");` (source-derived; unverified).

❌ WRONG: checking the role with different casing.

```csharp
if (user.IsInRole("Admin")) { }  // the constant is "admin"
```

✅ CORRECT: protect the route with the `IdentityConstant.Role.Admin` policy.

❌ WRONG: setting a manual header on a client that uses `AuthHeaderHandler`.

```csharp
request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", serviceToken);  // handler overwrites this
```

✅ CORRECT: use a separate client without `AuthHeaderHandler` for service tokens.

❌ WRONG: relying on `GetCurrentUserId()` with raw claims and no `NameIdentifier` claim.

```csharp
var userId = currentUser.GetCurrentUserId();  // 0 when ClaimTypes.NameIdentifier is absent
var orders = await db.Orders.Where(o => o.CreatedBy == userId).ToListAsync(ct);  // queries user 0
```

✅ CORRECT: read the `sub` claim, or check for `0` and return early.

❌ WRONG: a handler that injects `ICurrentUserProvider` without registering it.

```csharp
builder.Services.AddJwt();  // does not register ICurrentUserProvider
```

✅ CORRECT: `builder.Services.AddScoped<ICurrentUserProvider, CurrentUserProvider>();` after `AddHttpContextAccessor()`.

❌ WRONG: a non-generic `RequireAuthorization()` on an API route, expecting the scope check.

✅ CORRECT: name the policy, for example `.RequireAuthorization(nameof(ApiScope))`.

❌ WRONG: assuming a role name is case-insensitive.

```csharp
if (user.IsInRole("Admin")) { }  // the role claim value is "admin"
```

✅ CORRECT: use the `IdentityConstant.Role.Admin` policy, which checks the `role` claim with the configured `RoleClaimType`.

❌ WRONG: sending the caller's token to a URL from configuration you do not control.

```csharp
builder.Services.AddHttpClient("external").AddHttpMessageHandler<AuthHeaderHandler>();
```

✅ CORRECT: forward only to owned services, and use credentials for external APIs.

## Agent Gotchas

- The policy name is the string `"ApiScope"`. `nameof(ApiScope)` compiles only where Duende's `ApiScope` type is imported, which `JwtExtensions.cs` does, so consumers should use the string.
- `AddJwt` binds `Jwt`. A missing `Authority` or `Audience` is not reported at startup, so the first request fails instead.
- `MapInboundClaims` is `false`, so claim types are the raw JWT names, such as `scope` and `role`, not the mapped .NET claim types.
- `ClockSkew` is 2 seconds. Tokens that expire in less than two seconds are rejected earlier than you might expect.
- `GetCurrentUserId()` reads `ClaimTypes.NameIdentifier` and parses it as `long`. A missing claim gives `0`, not `null`. Check for `0`.
- TestBase fake tokens use a fixed admin role and a fixed scope. Do not write tests that depend on other roles without changing the fixture.
- The fixture's `ApiScope` policy requires its hard-coded scope literal. A test token with any other scope gets 403.
- `AuthHeaderHandler` always replaces `Authorization`. With no inbound token it sends `Bearer` with no value (unverified exact header string).
- `ValidIssuers` is set to `Authority` only. A token whose `iss` differs by a trailing slash fails with 401 (verified in `JwtExtensions.cs`; runtime effect unverified).
- `JwtExtensions.cs` imports `Duende.IdentityServer.EntityFramework` for the `ApiScope` name. `Griffin.Jwt.csproj` references that package at 7.4.5 with no `PrivateAssets`, so consumers receive it transitively.
- `NameClaimType` is `name` and `RoleClaimType` is `role`. A token without a `name` claim gives an empty `User.Identity.Name` without an error.
- Policies set `AuthenticationSchemes.Add(JwtBearerDefaults.AuthenticationScheme)`, so they use the Bearer scheme explicitly rather than the default scheme.
- `AuthHeaderHandler` resolves `IHttpContextAccessor` in its constructor. Register the accessor before the client is built.
- `ICurrentUserProvider` is defined in Griffin.Web but never registered by Griffin. `AppDbContextBase` takes it as optional; a handler that injects it directly fails at resolve time.
- The fixture token does not include `ClaimTypes.NameIdentifier`, so `GetCurrentUserId()` returns `0` in `TestFixture` tests.

## Prerequisites

- An OpenID Connect or OAuth identity provider that issues the access tokens
- Griffin.Jwt referenced, and `Jwt` configured
- Griffin.Web for `IMinimalEndpoint` and `ICurrentUserProvider`
- `AddHttpContextAccessor()` and an `ICurrentUserProvider` registration when handlers or the DbContext read the current user

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin with an identity service.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/Jwt/README.md` (registration, policies, forwarding, limitations)
- Griffin `src/Jwt/JwtExtensions.cs` (bearer options, policies, clock skew)
- Griffin `src/Jwt/AuthHeaderHandler.cs` (token forwarding)
- Microsoft JWT bearer documentation: https://learn.microsoft.com/aspnet/core/security/authentication/jwt-authn

## Related Skills

- [minimal-endpoint-discovery](minimal-endpoint-discovery.md)
- [testbase-integration-tests](testbase-integration-tests.md)
- [../../dotnet-api/references/authentication.md](../../dotnet-api/references/authentication.md)
- [../../dotnet-api/references/authorization.md](../../dotnet-api/references/authorization.md)

## Additional Links

- [ASP.NET Core JWT bearer](https://learn.microsoft.com/aspnet/core/security/authentication/jwt-authn)
