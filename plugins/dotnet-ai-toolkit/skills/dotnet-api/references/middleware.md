| Field | Value |
| --- | --- |
| name | middleware |
| description | ASP.NET Core request pipeline middleware in .NET 10+: pipeline order, Use, Run, and Map, custom middleware with a constructor and InvokeAsync, IMiddleware with per-request activation, short-circuiting, exception handling placement, and common ordering mistakes. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.AspNetCore.App (shared framework) |
| source | Microsoft Learn: "Write custom ASP.NET Core middleware" and "Factory-based middleware activation in ASP.NET Core" (checked against Learn, ASP.NET Core 11 pages, which cover .NET 10 behavior for these APIs). |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Middleware

## Overview

Middleware is a chain of components that handle each HTTP request in order. Each component can inspect or change the request, call the next component, and inspect or change the response. Order decides behavior: authentication must run before authorization, and exception handling must run before code that throws.

## Decision Guide

| Need | Use |
| --- | --- |
| Cross-cutting logic for all requests (correlation id, timing) | Custom middleware class with `InvokeAsync` |
| Per-request scoped dependency inside middleware | `IMiddleware` registered with `AddScoped` or `AddTransient` |
| Terminal response with no next step | `app.Run(...)` |
| Pipeline branch for a path prefix | `app.Map(...)` or `app.MapWhen(...)` |
| Inline one-off logic | `app.Use(...)` with a lambda |
| Global error handling | `app.UseExceptionHandler()` as one of the first components |

## Quick Reference

| Concern | Syntax | Notes |
| --- | --- | --- |
| Add middleware | `app.UseMiddleware<T>()` | Constructor injection of singletons and per-invoke parameters |
| Register class-based | `builder.Services.AddTransient<T>()` | Only if the type implements `IMiddleware` |
| Next step | `await next(context);` | Omit to short-circuit |
| Terminal | `app.Run(async context => ...)` | Does not call next |
| Branch | `app.Map("/health", branch => ...)` | Separate pipeline for the prefix |

## Typical Pipeline Order

Order matters. A common order for an API is:

```csharp
var app = builder.Build();

app.UseExceptionHandler();        // first: catches errors from everything after it
app.UseHsts();                    // production only
app.UseHttpsRedirection();
app.UseCorrelationId();           // custom
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();          // before authorization
app.UseAuthorization();           // after authentication
app.UseOutputCache();
app.MapControllers();             // or endpoints
app.Run();
```

Rules:

- Put exception handling first so it wraps the rest of the pipeline.
- Put authentication before authorization.
- Put routing before components that depend on the matched endpoint.
- Put static files and health checks early when they should bypass auth.

## Custom Middleware with a Convention

```csharp
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    private const string HeaderName = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers[HeaderName].FirstOrDefault()
            ?? Guid.NewGuid().ToString("N");

        context.Items[HeaderName] = correlationId;
        context.Response.Headers[HeaderName] = correlationId;

        await next(context);
    }
}

public static class CorrelationIdMiddlewareExtensions
{
    public static IApplicationBuilder UseCorrelationId(this IApplicationBuilder app) =>
        app.UseMiddleware<CorrelationIdMiddleware>();
}
```

The constructor receives `RequestDelegate` and singleton services. Parameters on `InvokeAsync` after `HttpContext` are resolved per request, which is how scoped services are passed in.

```csharp
public async Task InvokeAsync(HttpContext context, IAuditWriter audit)
{
    await next(context);
    await audit.WriteAsync(context.Request.Path, context.Response.StatusCode, context.RequestAborted);
}
```

## Class-Based Middleware with IMiddleware

Use `IMiddleware` when the middleware needs scoped services in its constructor. The framework creates it per request from the container.

```csharp
public sealed class TenantMiddleware(ITenantResolver tenants) : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var tenant = await tenants.ResolveAsync(context, context.RequestAborted);
        if (tenant is null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        context.Items["Tenant"] = tenant;
        await next(context);
    }
}

// Program.cs
builder.Services.AddScoped<TenantMiddleware>();
app.UseMiddleware<TenantMiddleware>();
```

Register `IMiddleware` implementations in the container. If the type is not registered, resolution fails at runtime when the middleware is invoked.

## Short-Circuiting

A middleware that does not call `next` ends the request. Use this for rejection paths, and always set the status code before returning.

```csharp
if (!context.Request.Headers.ContainsKey("X-Api-Key"))
{
    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
    return;   // no next call
}
```

## Branching

```csharp
app.Map("/internal", internalApp =>
{
    internalApp.UseMiddleware<InternalOnlyMiddleware>();
    internalApp.Run(context => context.Response.WriteAsync("internal"));
});

app.MapWhen(ctx => ctx.Request.Query.ContainsKey("debug"), branch =>
{
    branch.Run(context => context.Response.WriteAsync("debug"));
});
```

`Map` matches a path prefix and removes it from the path inside the branch. `MapWhen` matches on any predicate.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: authorization before authentication; the user is never set
app.UseAuthorization();
app.UseAuthentication();

// ✅ CORRECT
app.UseAuthentication();
app.UseAuthorization();

// ❌ WRONG: exception handler registered after the code that throws
app.MapGet("/boom", () => throw new InvalidOperationException());
app.UseExceptionHandler();

// ✅ CORRECT: handler first
app.UseExceptionHandler();
app.MapGet("/boom", () => throw new InvalidOperationException());

// ❌ WRONG: scoped service in a convention middleware constructor
public sealed class BadMiddleware(IScopedService svc, RequestDelegate next) { }

// ✅ CORRECT: scoped service as InvokeAsync parameter, or use IMiddleware

// ❌ WRONG: writing the response after next has started it
await next(context);
await context.Response.WriteAsync("extra");   // fails if the response has started

// ✅ CORRECT: check HasStarted or write before next

// ❌ WRONG: long synchronous work blocking the request thread
Thread.Sleep(2000);

// ✅ CORRECT: await async work
await Task.Delay(TimeSpan.FromSeconds(2), context.RequestAborted);
```

## Agent Gotchas

1. Agents place `UseAuthorization` before `UseAuthentication`, so the user is always anonymous.
2. Agents register exception handling after the endpoints that throw.
3. Agents inject scoped services into a convention middleware constructor and get a captive dependency or runtime error.
4. Agents forget `IMiddleware` requires registration in DI.
5. Agents call `next` and then try to change headers, which fails after the response starts.
6. Agents short-circuit without setting a status code.

## Prerequisites

- .NET 10+ SDK with ASP.NET Core
- Understanding of the endpoint routing model (see [minimal-api-endpoint](minimal-api-endpoint.md))

## Knowledge Sources

Paraphrased from Microsoft Learn: "ASP.NET Core Middleware", "Write custom ASP.NET Core middleware" (middleware dependencies, per-request dependencies), and "Factory-based middleware activation in ASP.NET Core" (`IMiddleware` is activated per request and must be scoped or transient). Checked against the Learn pages in this revision. The exact `Map` prefix-stripping behavior is unverified; confirm before relying on it.

## Related Skills

- [authentication](authentication.md) - Authentication middleware placement
- [authorization](authorization.md) - Authorization after authentication
- [problem-details](problem-details.md) - Exception handling output
- [rate-limiting](rate-limiting.md) - Rate limiter placement
- [open-telemetry](open-telemetry.md) - Tracing middleware

## References

- [Microsoft Learn: ASP.NET Core Middleware](https://learn.microsoft.com/aspnet/core/fundamentals/middleware/)
- [Microsoft Learn: Write custom ASP.NET Core middleware](https://learn.microsoft.com/aspnet/core/fundamentals/middleware/write)
