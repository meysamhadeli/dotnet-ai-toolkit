| Field | Value |
| --- | --- |
| name | rate-limiting |
| description | Built-in rate limiting for ASP.NET Core .NET 10+: fixed window, sliding window, token bucket, and concurrency limiters, partition keys, global and per-endpoint policies, 429 with Retry-After and problem details, proxy IP handling, distributed caveats, and tests. Use when protecting endpoints from abuse or overload. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.AspNetCore.RateLimiting (shared framework), Microsoft.AspNetCore.TestHost (tests) |
| source | Microsoft Learn ASP.NET Core 10 docs; Mukesh Murugan; Code Maze; Benjamin Abt; Coding Droplets; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Rate Limiting

## Overview

The rate limiting middleware ships in the ASP.NET Core shared framework (`Microsoft.AspNetCore.RateLimiting` on top of `System.Threading.RateLimiting`). It caps how many requests a caller, or the whole process, may make in a period, or how many run concurrently. Rejected requests get a status code, normally 429.

Use it for abuse protection, fair sharing between tenants, and protecting scarce resources such as database connections or CPU heavy handlers. It is not an authentication mechanism and it is not a billing quota system.

Boundaries and caveats: limiter state lives in the memory of one process. With multiple replicas each instance enforces its own limit, so the effective cluster limit is the limit times the replica count. For a true global limit enforce at the gateway, or use a shared store such as Redis through a community limiter.

Version notes: all four algorithms plus `PartitionedRateLimiter`, `IRateLimiterPolicy<T>`, `[EnableRateLimiting]`, `DisableRateLimiting()`, and the `OnRejected` callback are stable in .NET 10. The `Retry-After` value is not written automatically; copy the lease metadata yourself in `OnRejected`.

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Quota per period | Fixed window | Cheap; allows a double burst at the window boundary |
| Smoother quota | Sliding window | Splits the window into segments; more memory per partition |
| Bursts with steady refill | Token bucket | `TokenLimit` is burst, replenishment is sustained rate |
| Protect a resource | Concurrency limiter | Counts in-flight requests, not time |
| Per client | `RateLimitPartition.Get*Limiter(key, ...)` | Key is a security boundary |
| Global ceiling | `options.GlobalLimiter` | Runs before endpoint policies |
| Per endpoint | `.RequireRateLimiting("name")` or `[EnableRateLimiting]` | Group-level on `MapGroup` |
| Reject response | `OnRejected` | Set 429, `Retry-After`, problem details |
| Behind a proxy | `UseForwardedHeaders` first | Otherwise every client shares the proxy IP |

## Structure

```
src/Orders.Api/
├── Common/
│   └── RateLimiting/
│       ├── RateLimitPolicies.cs        // policy name constants
│       ├── RateLimitingOptions.cs      // bound, validated settings
│       ├── ClientKeyResolver.cs        // user id or IP
│       └── RateLimitingExtensions.cs   // AddApiRateLimiting
├── Features/Orders/V1/
│   └── OrdersEndpoints.cs              // RequireRateLimiting(...)
└── Program.cs
tests/Orders.Api.Tests/
└── RateLimitingTests.cs
```

## Choosing an Algorithm

- Fixed window counts requests in discrete windows, such as 100 per minute. It is simple and fast, but a caller can send 100 at the end of one window and 100 at the start of the next.
- Sliding window divides the window into segments and slides. It removes the boundary burst at the cost of more bookkeeping.
- Token bucket holds up to `TokenLimit` tokens, refilled by `TokensPerPeriod` every `ReplenishmentPeriod`. It permits short bursts while holding the long-run average. Size the bucket from what the backend can absorb, not only from the average.
- Concurrency limits simultaneous in-flight requests, releasing a permit when the request ends. Derive the permit count from load tests and dependency limits, not CPU count. It cannot estimate a retry time, so rejections carry no `Retry-After` metadata.

## Template: Options and Policy Names

```csharp
// Common/RateLimiting/RateLimitPolicies.cs
public static class RateLimitPolicies
{
    public const string Reads = "reads";
    public const string Writes = "writes";
    public const string Reports = "reports";
}

// Common/RateLimiting/RateLimitingOptions.cs
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    [Range(1, 100_000)] public int GlobalPermitsPerMinute { get; init; } = 1000;
    [Range(1, 10_000)] public int ReadsPerMinute { get; init; } = 300;
    [Range(1, 10_000)] public int WritesPerMinute { get; init; } = 60;
    [Range(1, 100)] public int ReportConcurrency { get; init; } = 4;
}
```

## Template: Client Key

The partition key decides who shares a budget. Use a stable identity: the authenticated user id, an API client id resolved server-side, then the IP address as the fallback for anonymous traffic.

```csharp
// Common/RateLimiting/ClientKeyResolver.cs
public interface IClientKeyResolver
{
    string Resolve(HttpContext context);
}

public sealed class ClientKeyResolver : IClientKeyResolver
{
    public string Resolve(HttpContext context)
    {
        // Only meaningful if UseAuthentication ran before UseRateLimiter.
        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } userId)
        {
            return $"user:{userId}";
        }

        // Trusted only after UseForwardedHeaders configured with known proxies.
        return $"ip:{context.Connection.RemoteIpAddress}";
    }
}
```

Never use raw `Authorization` values, API keys, query strings, user-agent strings, or arbitrary headers as a key. They are secret, attacker-controlled, or unbounded. A caller who can mint new keys per request gets a fresh budget each time and forces the server to allocate limiter state.

## Template: Registration

```csharp
// Common/RateLimiting/RateLimitingExtensions.cs
public static class RateLimitingExtensions
{
    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<RateLimitingOptions>()
            .Bind(config.GetSection(RateLimitingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IClientKeyResolver, ClientKeyResolver>();
        services.AddProblemDetails();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteRejectionAsync;

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                var settings = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.RequestServices.GetRequiredService<IClientKeyResolver>().Resolve(context);

                return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = settings.GlobalPermitsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    SegmentsPerWindow = 6,
                    QueueLimit = 0,
                });
            });

            options.AddPolicy(RateLimitPolicies.Reads, context =>
            {
                var settings = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.RequestServices.GetRequiredService<IClientKeyResolver>().Resolve(context);

                return RateLimitPartition.GetTokenBucketLimiter(key, _ => new TokenBucketRateLimiterOptions
                {
                    TokenLimit = settings.ReadsPerMinute / 3,                 // burst budget
                    TokensPerPeriod = settings.ReadsPerMinute / 12,           // sustained rate
                    ReplenishmentPeriod = TimeSpan.FromSeconds(5),
                    AutoReplenishment = true,
                    QueueLimit = 0,
                });
            });

            options.AddPolicy(RateLimitPolicies.Writes, context =>
            {
                var settings = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.RequestServices.GetRequiredService<IClientKeyResolver>().Resolve(context);

                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.WritesPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                });
            });

            // Concurrency guards a heavy resource per process, not per client.
            options.AddConcurrencyLimiter(RateLimitPolicies.Reports, limiter =>
            {
                limiter.PermitLimit = 4;
                limiter.QueueLimit = 8;
                limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
            });
        });

        return services;
    }

    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var http = context.HttpContext;
        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;

        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers.RetryAfter =
                ((long)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        await http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails =
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too many requests",
                Detail = "Rate limit exceeded. Retry after the interval in the Retry-After header.",
            },
        });

        http.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("RateLimiting")
            .LogWarning("Rate limit exceeded on {Path}", http.Request.Path);
    }
}
```

The 429 body reuses the shared problem details format. See [problem-details](problem-details.md).

## Template: Policy Class

When a policy needs injected services or is reused, implement `IRateLimiterPolicy<TKey>` and register with `AddPolicy<TKey, TPolicy>`.

```csharp
public sealed class TenantPolicy : IRateLimiterPolicy<string>
{
    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected { get; } =
        (context, _) =>
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return ValueTask.CompletedTask;
        };

    public RateLimitPartition<string> GetPartition(HttpContext httpContext)
    {
        var tenant = httpContext.User.FindFirstValue("tenant_id") ?? "anonymous";

        return RateLimitPartition.GetFixedWindowLimiter(tenant, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 500,
            Window = TimeSpan.FromMinutes(1),
        });
    }
}

// options.AddPolicy<string, TenantPolicy>("tenant");
```

A limiter is cached per partition key. If plan limits change at runtime, decide whether existing partitions must pick up the new limits, because they keep their original options until evicted.

## Template: Pipeline and Endpoints

Order matters for correct keys:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownProxies.Add(IPAddress.Parse(builder.Configuration["Proxy:Address"]!));
});

builder.Services.AddAuthentication().AddJwtBearer();
builder.Services.AddAuthorization();
builder.Services.AddApiRateLimiting(builder.Configuration);

var app = builder.Build();

app.UseForwardedHeaders();   // 1. establish the real client IP
app.UseAuthentication();     // 2. populate HttpContext.User for per-user keys
app.UseRateLimiter();        // 3. limit
app.UseAuthorization();

var orders = app.MapGroup("/api/v1/orders").RequireAuthorization();

orders.MapGet("/", ListOrders).RequireRateLimiting(RateLimitPolicies.Reads);
orders.MapPost("/", CreateOrder).RequireRateLimiting(RateLimitPolicies.Writes);
orders.MapGet("/report", BuildReport).RequireRateLimiting(RateLimitPolicies.Reports);

app.MapHealthChecks("/health").DisableRateLimiting();

app.Run();
```

Controllers use `[EnableRateLimiting("writes")]` and `[DisableRateLimiting]` on the controller or action. See [api-controller](api-controller.md).

The global limiter and an endpoint policy both apply. A request must pass the global limiter first, then the endpoint policy. To combine several global limiters, use `PartitionedRateLimiter.CreateChained`.

Behind a reverse proxy or CDN, `RemoteIpAddress` is the proxy's address unless `UseForwardedHeaders` runs with a trusted proxy list. Without it every anonymous client lands in one partition and the per-IP limit silently becomes global. Do not parse `X-Forwarded-For` yourself inside the limiter, because callers can forge it unless every upstream proxy overwrites it.

## Queueing

`QueueLimit` greater than zero parks excess requests until a permit frees up, ordered by `QueueProcessingOrder`. Queueing trades rejections for latency and holds a connection and thread pool resources while waiting. Use it for short bursts on internal APIs and for the concurrency limiter. Keep `QueueLimit = 0` for public endpoints so overload fails fast.

## Distributed Deployments

- The built-in limiters are per process. N replicas allow roughly N times the limit.
- Prefer enforcement at the ingress, API gateway, or CDN for a cluster-wide limit. For example, YARP, nginx, or a cloud gateway.
- If the application must enforce a shared limit, use a Redis backed limiter from the community and treat the Redis call as a dependency with a timeout and a fail-open or fail-closed decision.
- Keep the in-process limiter anyway as a cheap first defense and for the concurrency limiter, which is inherently local.

## Testing

A self-contained test host verifies status codes, headers, and partition isolation without the full application.

```csharp
public sealed class RateLimitingTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RateLimiting:WritesPerMinute"] = "2",
        });

        builder.Services.AddAuthentication();
        builder.Services.AddAuthorization();
        builder.Services.AddApiRateLimiting(builder.Configuration);
        // Test key comes from a header so each test client has its own partition.
        builder.Services.AddSingleton<IClientKeyResolver, HeaderKeyResolver>();

        _app = builder.Build();
        _app.UseRateLimiter();
        _app.MapPost("/orders", () => Results.Ok()).RequireRateLimiting(RateLimitPolicies.Writes);
        _app.MapGet("/health", () => Results.Ok()).DisableRateLimiting();

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<HttpResponseMessage> PostAsync(string client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/orders");
        request.Headers.Add("X-Test-Client", client);
        return await _client.SendAsync(request);
    }

    [Fact]
    public async Task Request_over_the_limit_gets_429_with_retry_after_and_problem_json()
    {
        await PostAsync("a");
        await PostAsync("a");

        var response = await PostAsync("a");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.True(response.Headers.RetryAfter is not null);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Each_client_has_its_own_budget()
    {
        await PostAsync("b");
        await PostAsync("b");
        await PostAsync("b"); // b is now limited

        var other = await PostAsync("c");

        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Fact]
    public async Task Health_endpoint_is_not_limited()
    {
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/health")).StatusCode);
        }
    }

    private sealed class HeaderKeyResolver : IClientKeyResolver
    {
        public string Resolve(HttpContext context) => context.Request.Headers["X-Test-Client"].ToString();
    }
}
```

Fixed window tests are timing sensitive at a window boundary. A 1 minute window and 2 permits is stable for a test that finishes in milliseconds. For deterministic time, inject the window as configuration and use long values in tests.

## Critical Rules

1. Return 429 and, when the lease provides it, a `Retry-After` header. Clients and gateways back off based on it.
2. Partition by a stable server-known identity, not a client-supplied value. The key is a security boundary and unbounded keys allow memory churn.
3. Run `UseForwardedHeaders` and `UseAuthentication` before `UseRateLimiter`. Otherwise keys are wrong or empty.
4. Keep `QueueLimit` at zero on public endpoints. Queues hide overload and tie up resources.
5. Apply stricter limits to writes, login, and expensive reports, and exempt health checks.
6. Use a concurrency limiter for scarce resources; use time-based limiters for quotas. They protect different things.
7. Remember limits are per process. State the replica count assumption or enforce at the gateway.
8. Read limits from validated options so operations can tune them without a rebuild.
9. Log rejections and watch the middleware metrics. A spike in 429 is either an attack or a limit that is too low.
10. Return a problem details body for 429 so clients handle all errors uniformly.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: One global bucket lets one client starve everyone
options.AddFixedWindowLimiter("global", o => { o.PermitLimit = 100; o.Window = TimeSpan.FromMinutes(1); });

// ✅ CORRECT: Partition per client identity
RateLimitPartition.GetFixedWindowLimiter(clientKey, _ => new FixedWindowRateLimiterOptions
{
    PermitLimit = 100,
    Window = TimeSpan.FromMinutes(1),
});

// ❌ WRONG: Raw Authorization header as the partition key
RateLimitPartition.GetFixedWindowLimiter(context.Request.Headers.Authorization.ToString(), factory);

// ✅ CORRECT: Resolved user id with IP fallback
RateLimitPartition.GetFixedWindowLimiter(keyResolver.Resolve(context), factory);

// ❌ WRONG: Limiter runs before authentication, every user is anonymous
app.UseRateLimiter();
app.UseAuthentication();

// ✅ CORRECT: Authenticate first so per-user keys exist
app.UseForwardedHeaders();
app.UseAuthentication();
app.UseRateLimiter();

// ❌ WRONG: Behind a proxy with no forwarded headers, every client shares one IP
var key = context.Connection.RemoteIpAddress?.ToString();

// ✅ CORRECT: Trusted forwarded headers configured, then use RemoteIpAddress
builder.Services.Configure<ForwardedHeadersOptions>(o => o.KnownProxies.Add(proxyIp));
app.UseForwardedHeaders();

// ❌ WRONG: Requests queued behind a public endpoint
new FixedWindowRateLimiterOptions { PermitLimit = 100, Window = TimeSpan.FromMinutes(1), QueueLimit = 1000 };

// ✅ CORRECT: Reject immediately when the budget is spent
new FixedWindowRateLimiterOptions { PermitLimit = 100, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 };

// ❌ WRONG: Rejection without Retry-After or a body
options.OnRejected = (ctx, _) => { ctx.HttpContext.Response.StatusCode = 429; return ValueTask.CompletedTask; };

// ✅ CORRECT: Copy lease metadata and return problem details
if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
    ctx.HttpContext.Response.Headers.RetryAfter = ((long)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

// ❌ WRONG: Treating the built-in limiter as cluster-wide
// 3 replicas, PermitLimit = 100 per minute, assumed to be 100 per minute total

// ✅ CORRECT: Enforce cluster-wide limits at the gateway, keep per-process limits as a safety net
// ingress limit 100/min, per-process limit 100/min as defense in depth

// ❌ WRONG: Health probes share the limited budget
app.MapHealthChecks("/health");

// ✅ CORRECT: Exempt infrastructure endpoints
app.MapHealthChecks("/health").DisableRateLimiting();
```

---

## Agent Gotchas

1. Agents leave `QueueLimit` at an arbitrary positive value copied from a sample. Set it deliberately; zero for public endpoints.
2. Agents call `app.UseRateLimiter()` but forget `.RequireRateLimiting("name")` or `[EnableRateLimiting]`, so named policies never apply. Only `GlobalLimiter` is automatic.
3. Agents use `Connection.RemoteIpAddress` behind a load balancer without `UseForwardedHeaders`. All callers share one budget.
4. Agents put `UseRateLimiter` before `UseAuthentication` and then partition on `User.Identity.Name`, which is empty at that point.
5. Agents set `RejectionStatusCode` and assume `Retry-After` is sent. It is not. Implement `OnRejected`.
6. Agents expect the concurrency limiter to produce `Retry-After`. It cannot estimate one.
7. Agents describe the built-in limiter as distributed. It is per process.
8. Agents forget to exempt health, metrics, and readiness endpoints, so probes get 429 and pods restart.

## Prerequisites

- .NET 10+ SDK, no extra package for the middleware
- Authentication configured if partitioning by user; see [authentication](authentication.md)
- Forwarded header configuration when running behind a proxy or ingress

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "Rate limiting middleware in ASP.NET Core" (ASP.NET Core 10 docs)
- Mukesh Murugan, "Rate Limiting in ASP.NET Core (.NET 10) - Complete Guide" (codewithmukesh.com)
- Code Maze, "Built-In Rate Limiting Middleware in ASP.NET Core" (code-maze.com)
- Benjamin Abt, "Production Rate Limiting in ASP.NET Core" (benjamin-abt.com), partition key and token bucket sizing guidance
- Coding Droplets, "Fixed Window vs Sliding Window vs Token Bucket in ASP.NET Core" (codingdroplets.com)

## Related Skills

- [problem-details](problem-details.md) - Body for the 429 response
- [authentication](authentication.md) - Identity used as the partition key
- [authorization](authorization.md) - Policies that run after the limiter
- [caching](caching.md) - Reduce load before limits apply
- [minimal-api-endpoint](minimal-api-endpoint.md) - Applying policies to groups
- [rest-http-client](rest-http-client.md) - Client side handling of 429 and Retry-After

## References

- [Rate limiting middleware](https://learn.microsoft.com/en-us/aspnet/core/performance/rate-limit)
- [Configure ASP.NET Core to work with proxy servers](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer)
- [System.Threading.RateLimiting](https://learn.microsoft.com/en-us/dotnet/api/system.threading.ratelimiting)
- [RFC 6585, 429 Too Many Requests](https://datatracker.ietf.org/doc/html/rfc6585#section-4)
