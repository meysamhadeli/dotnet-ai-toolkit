| Field | Value |
| --- | --- |
| name | caching |
| description | Caching for ASP.NET Core .NET 10+: HybridCache with stampede protection and tags, output caching policies and tag eviction, IMemoryCache, response caching headers, distributed L2 with Redis, key design, invalidation, and tests. Use when reducing repeated reads or setting cache headers. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.Caching.Hybrid, Microsoft.Extensions.Caching.StackExchangeRedis (optional L2), Microsoft.AspNetCore.TestHost (tests) |
| source | Microsoft Learn ASP.NET Core 10 docs; Mukesh Murugan; NashTech; pacyfist.dev; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Caching

## Overview

Caching trades freshness for speed and load reduction. ASP.NET Core 10 offers four layers, each with a different job:

- `HybridCache` caches application data (query results, lookups). Two levels: in-process L1 and an optional distributed L2. Concurrent misses for the same key share one factory call inside a process.
- Output caching stores whole HTTP responses on the server and serves them without running the endpoint. Policies, tags, and vary rules control it.
- `IMemoryCache` is a plain in-process dictionary with expiration. No stampede protection and no shared state.
- Response caching middleware and `Cache-Control` headers let browsers and CDNs cache. The server only emits headers.

Use data caching behind query handlers and output caching for identical public responses. Do not cache before you know the read is hot and tolerant of staleness. Always define expiration and invalidation first.

Boundaries: caches are an optimization, never the source of truth. Code must stay correct when an entry vanishes. See [mediatr](mediatr.md) for a caching pipeline behavior over queries.

Version notes: `HybridCache` arrived in .NET 9 and is the recommended data cache in .NET 10. Output caching is stable since .NET 7 and supports Redis through `AddStackExchangeRedisOutputCache`.

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Data cache | `HybridCache.GetOrCreateAsync` | L1 plus optional L2, stampede protected per process |
| Whole response | `AddOutputCache` + `.CacheOutput("policy")` | Only 200 GET/HEAD; skips requests with `Authorization` and responses with `Set-Cookie` |
| Group eviction | Tags | `RemoveByTagAsync` (hybrid), `EvictByTagAsync` (output) |
| Vary | `SetVaryByQuery`, `SetVaryByHeader`, `SetVaryByRouteValue` | Missing vary leaks one caller's data to another |
| Distributed | `AddStackExchangeRedisCache` (L2), `AddStackExchangeRedisOutputCache` | Hybrid uses any `IDistributedCache` |
| Browser/CDN | `Cache-Control` headers | `[ResponseCache]` or `.CacheOutput` plus headers |
| Simple local | `IMemoryCache` | Single value, no herd protection |

## Structure

```
src/Catalog.Api/
├── Common/
│   └── Caching/
│       ├── CacheKeys.cs             // key and tag builders
│       ├── CacheTags.cs
│       └── CachingExtensions.cs     // AddApiCaching
├── Features/Products/V1/
│   ├── GetProduct.cs                // HybridCache in the query handler
│   ├── UpdateProduct.cs             // invalidation after commit
│   └── ProductsEndpoints.cs         // CacheOutput on public lists
└── Program.cs
tests/Catalog.Api.Tests/
└── CachingTests.cs
```

## Template: Key and Tag Builders

Centralize keys so reads and invalidation cannot drift apart.

```csharp
public static class CacheKeys
{
    public static string Product(Guid id) => $"product:{id:N}";
    public static string ProductList(string? category, int page) => $"products:list:{category ?? "all"}:{page}";
    public static string UserBookings(string userId) => $"bookings:user:{userId}";
}

public static class CacheTags
{
    public const string Products = "products";
    public static string Product(Guid id) => $"product:{id:N}";
}
```

Key rules: lowercase, colon separated, versioned when the cached shape changes (`product:v2:{id}`), include tenant or user identity when the value is per caller, never include secrets or unbounded free text. Keys are limited in length by default.

## Template: Registration

```csharp
// Common/Caching/CachingExtensions.cs
public static class CachingExtensions
{
    public static IServiceCollection AddApiCaching(this IServiceCollection services, IConfiguration config)
    {
        // L2 is optional. Without it HybridCache runs L1 only.
        if (config.GetConnectionString("Redis") is { Length: > 0 } redis)
        {
            services.AddStackExchangeRedisCache(options => options.Configuration = redis);
            services.AddStackExchangeRedisOutputCache(options => options.Configuration = redis);
        }

        services.AddHybridCache(options =>
        {
            options.MaximumPayloadBytes = 1024 * 1024;
            options.MaximumKeyLength = 512;
            options.DefaultEntryOptions = new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromMinutes(10),           // L2 lifetime
                LocalCacheExpiration = TimeSpan.FromMinutes(1),  // L1 lifetime; also the staleness window across pods
            };
        });

        services.AddOutputCache(options =>
        {
            options.AddBasePolicy(policy => policy.Expire(TimeSpan.FromSeconds(30)));

            options.AddPolicy("products-list", policy => policy
                .Expire(TimeSpan.FromMinutes(1))
                .SetVaryByQuery("category", "page")
                .Tag(CacheTags.Products));

            options.AddPolicy("product-detail", policy => policy
                .Expire(TimeSpan.FromMinutes(5))
                .SetVaryByRouteValue("id")
                .Tag(CacheTags.Products));

            options.AddPolicy("no-cache", policy => policy.NoCache());
        });

        return services;
    }
}
```

## Template: HybridCache in a Query Handler

Pass dependencies through the `state` parameter with a `static` lambda. That avoids a closure allocation on every call and makes captured variables explicit.

```csharp
// Features/Products/V1/GetProduct.cs
public sealed record GetProductQuery(Guid Id) : IRequest<ProductResponse?>;

public sealed class GetProductHandler(HybridCache cache, CatalogDbContext db)
    : IRequestHandler<GetProductQuery, ProductResponse?>
{
    public async Task<ProductResponse?> Handle(GetProductQuery query, CancellationToken cancellationToken)
    {
        return await cache.GetOrCreateAsync(
            CacheKeys.Product(query.Id),
            (db, query.Id),
            static async (state, token) =>
            {
                var (context, id) = state;
                return await context.Products
                    .AsNoTracking()
                    .Where(p => p.Id == id)
                    .Select(p => new ProductResponse(p.Id, p.Name, p.Price))
                    .FirstOrDefaultAsync(token);
            },
            new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromMinutes(10),
                LocalCacheExpiration = TimeSpan.FromMinutes(1),
            },
            tags: [CacheTags.Products, CacheTags.Product(query.Id)],
            cancellationToken: cancellationToken);
    }
}

// Immutable, serializable payload. L1 can hand the same instance to concurrent callers.
public sealed record ProductResponse(Guid Id, string Name, decimal Price);
```

What `HybridCache` gives you:

- One factory call per key per process while concurrent callers wait for the result.
- Serialization with `System.Text.Json` by default for L2. Register `AddSerializer<T>()` or a serializer factory for protobuf or custom formats.
- Per-entry flags: `HybridCacheEntryFlags.DisableLocalCache`, `DisableDistributedCache`, `DisableUnderlyingData`, and compression flags for special cases.
- A null result is cached too. Avoid caching "not found" for long, since a new row then looks missing; use a short `Expiration` for those, or return a non-cacheable result by throwing out of the factory.

## Template: Invalidation After Commit

Invalidate after the write is durable, not before. If the cache is cleared first, a concurrent read can repopulate it with old data.

```csharp
// Features/Products/V1/UpdateProduct.cs
public sealed class UpdateProductHandler(CatalogDbContext db, HybridCache cache, IOutputCacheStore outputCache)
    : IRequestHandler<UpdateProductCommand, bool>
{
    public async Task<bool> Handle(UpdateProductCommand command, CancellationToken cancellationToken)
    {
        var product = await db.Products.FindAsync([command.Id], cancellationToken);
        if (product is null)
        {
            return false;
        }

        product.Rename(command.Name);
        product.Reprice(command.Price);
        await db.SaveChangesAsync(cancellationToken);

        await cache.RemoveByTagAsync(CacheTags.Product(command.Id), cancellationToken);
        await outputCache.EvictByTagAsync(CacheTags.Products, cancellationToken);
        return true;
    }
}
```

Tag invalidation details worth knowing:

- `RemoveByTagAsync` is logical. It records "ignore anything created before now" for that tag. Old bytes stay in L1 and L2 until they expire.
- Other processes keep serving their L1 copy until `LocalCacheExpiration` runs out. The staleness window across pods is the local expiration. Keep it short for data that must converge fast, or accept it explicitly.
- Tags are exact matches. There is no wildcard or prefix matching.
- Combine a cheap per-entity tag with a coarse list tag, as above, to evict both detail and listing caches.

## Template: Output Caching Endpoints

```csharp
// Features/Products/V1/ProductsEndpoints.cs
var products = app.MapGroup("/api/v1/products").WithTags("Products");

products.MapGet("/", async (string? category, int page, ISender sender, CancellationToken ct) =>
        TypedResults.Ok(await sender.Send(new ListProductsQuery(category, page == 0 ? 1 : page), ct)))
    .CacheOutput("products-list");

products.MapGet("/{id:guid}", async Task<Results<Ok<ProductResponse>, NotFound>> (Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetProductQuery(id), ct) is { } product ? TypedResults.Ok(product) : TypedResults.NotFound())
    .CacheOutput("product-detail");

// Per-user data must never share an entry.
app.MapGet("/api/v1/me/bookings", GetMyBookings).CacheOutput("no-cache").RequireAuthorization();
```

Pipeline order: place `UseOutputCache()` after `UseCors()` and before the endpoints. Confirm its position relative to `UseAuthorization()` against the Learn order-of-middleware page for your app shape.

Behavior to remember:

- Resource locking is on by default: one request computes the response while identical requests wait, which prevents a thundering herd. Disable with `SetLocking(false)` only for slow, rarely hit endpoints where waiting is worse.
- By default only status 200 GET and HEAD responses are cached. Requests carrying an `Authorization` header and responses that set cookies are not cached unless a custom policy overrides that.
- Output cache keys include the path and query by default. Narrow with `SetVaryByQuery`, widen with `SetVaryByHeader`, `SetVaryByRouteValue`, or `VaryByValue`.
- Entries are in process memory by default. Register Redis output cache to share across replicas.
- Cache revalidation honors `If-None-Match` and `If-Modified-Since` automatically.

## Template: Client Caching Headers

Output caching is a server feature. Browsers and CDNs follow `Cache-Control`.

```csharp
products.MapGet("/{id:guid}/image", GetImage)
    .CacheOutput(p => p.Expire(TimeSpan.FromHours(1)))
    .AddEndpointFilter(async (context, next) =>
    {
        context.HttpContext.Response.Headers.CacheControl = "public,max-age=3600";
        return await next(context);
    });

// Authenticated, private data: tell shared caches not to keep it.
app.MapGet("/api/v1/me", GetProfile).RequireAuthorization()
    .AddEndpointFilter(async (context, next) =>
    {
        context.HttpContext.Response.Headers.CacheControl = "private,no-store";
        return await next(context);
    });
```

`IMemoryCache` remains useful for a single small lookup that never needs distribution, such as a compiled regex or a parsed config. Always set `AbsoluteExpirationRelativeToNow` and a `SizeLimit` on the cache if you set sizes. Unlike `HybridCache`, it does not stop concurrent factory runs.

## Distributed and Multi-Pod Notes

- Without L2, every pod has its own L1 and each pod refreshes independently. That is fine for slowly changing reference data.
- With Redis as L2, a cold key is read from Redis first. If both levels miss, each pod still runs the factory once. Stampede protection coordinates callers inside one process, not across the cluster, so N pods can produce N rebuilds of a popular key. Mitigate with jittered expirations, longer L2 lifetimes, or warming.
- Cache values must be serializable. Mutable shared state from L1 can be handed to several callers, so cache immutable records.
- Treat Redis as a dependency. Set connect and operation timeouts, and accept that a Redis outage should degrade to factory calls, not errors.

## Testing

`HybridCache` runs with L1 only when no distributed cache is registered, which makes tests fast and deterministic.

```csharp
public sealed class CachingTests
{
    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHybridCache();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Second_call_is_served_from_cache()
    {
        await using var provider = BuildProvider();
        var cache = provider.GetRequiredService<HybridCache>();
        var calls = 0;

        for (var i = 0; i < 2; i++)
        {
            await cache.GetOrCreateAsync("k", async _ => { calls++; await Task.Yield(); return "v"; });
        }

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Concurrent_misses_share_one_factory_call()
    {
        await using var provider = BuildProvider();
        var cache = provider.GetRequiredService<HybridCache>();
        var calls = 0;

        var tasks = Enumerable.Range(0, 50).Select(_ => cache.GetOrCreateAsync("hot", async ct =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(100, ct);
            return 42;
        }).AsTask());

        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.Equal(42, r));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RemoveByTag_forces_a_fresh_read()
    {
        await using var provider = BuildProvider();
        var cache = provider.GetRequiredService<HybridCache>();
        var calls = 0;

        async ValueTask<int> Load() => await cache.GetOrCreateAsync("p:1", _ => ValueTask.FromResult(++calls), tags: ["products"]);

        Assert.Equal(1, await Load());
        Assert.Equal(1, await Load());

        await cache.RemoveByTagAsync("products");

        Assert.Equal(2, await Load());
    }
}

public sealed class OutputCacheTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private int _hits;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddOutputCache(o => o.AddPolicy("p", b => b.Expire(TimeSpan.FromMinutes(1)).Tag("products")));

        _app = builder.Build();
        _app.UseOutputCache();
        _app.MapGet("/products", () => Interlocked.Increment(ref _hits).ToString()).CacheOutput("p");
        _app.MapPost("/evict", async (IOutputCacheStore store, CancellationToken ct) =>
        {
            await store.EvictByTagAsync("products", ct);
            return Results.NoContent();
        });

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Fact]
    public async Task Cached_until_tag_is_evicted()
    {
        var first = await _client.GetStringAsync("/products");
        var second = await _client.GetStringAsync("/products");
        Assert.Equal(first, second);

        await _client.PostAsync("/evict", null);

        var third = await _client.GetStringAsync("/products");
        Assert.NotEqual(first, third);
    }
}
```

## Critical Rules

1. Give every entry an expiration. An unbounded cache serves stale data forever and leaks memory.
2. Invalidate after the write commits, using tags. Expiration alone is not correctness.
3. Include user or tenant identity in the key, or do not cache. Shared keys for per-user data leak data between callers.
4. Declare vary rules for every output cached endpoint that depends on query, header, or route. Missing vary returns the wrong response.
5. Never output cache authenticated responses without explicit vary-by-identity policy. Prefer `NoCache` for them.
6. Cache immutable payloads. L1 hands one instance to concurrent callers, so mutation corrupts others.
7. Use `static` lambdas with the `state` overload on hot paths to avoid closure allocations.
8. Expect staleness equal to `LocalCacheExpiration` across pods after invalidation. Document it.
9. Do not rely on stampede protection across pods. It coordinates callers within a single process.
10. The cache must be optional. A miss, eviction, or Redis outage must still produce a correct response.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: No expiration, stale forever
await cache.GetOrCreateAsync(key, ct => repo.GetAsync(id, ct), cancellationToken: ct);

// ✅ CORRECT: Bounded entry with tags for invalidation
await cache.GetOrCreateAsync(key, ct => repo.GetAsync(id, ct),
    new HybridCacheEntryOptions { Expiration = TimeSpan.FromMinutes(5) },
    tags: [CacheTags.Product(id)], cancellationToken: ct);

// ❌ WRONG: Per-user data under a shared key
await cache.GetOrCreateAsync("bookings", ct => bookings.ListAsync(userId, ct), cancellationToken: ct);

// ✅ CORRECT: Key varies by caller
await cache.GetOrCreateAsync(CacheKeys.UserBookings(userId), ct => bookings.ListAsync(userId, ct), cancellationToken: ct);

// ❌ WRONG: Cache still serves the old product after save
await db.SaveChangesAsync(ct);

// ✅ CORRECT: Invalidate the tag after the commit
await db.SaveChangesAsync(ct);
await cache.RemoveByTagAsync(CacheTags.Product(id), ct);

// ❌ WRONG: Hand-rolled IMemoryCache plus semaphore for stampede control
if (!memory.TryGetValue(key, out Product? p)) { await gate.WaitAsync(); /* ... */ }

// ✅ CORRECT: HybridCache coalesces concurrent misses
var product = await cache.GetOrCreateAsync(key, ct => repo.GetAsync(id, ct), cancellationToken: ct);

// ❌ WRONG: Output cache on a query-dependent endpoint without vary rules
app.MapGet("/products", ListProducts).CacheOutput(p => p.Expire(TimeSpan.FromMinutes(5)));

// ✅ CORRECT: Vary by the inputs that change the response
options.AddPolicy("list", p => p.Expire(TimeSpan.FromMinutes(5)).SetVaryByQuery("category", "page"));

// ❌ WRONG: Closure captures allocate on every hot call
await cache.GetOrCreateAsync(key, async ct => await db.Products.FindAsync([id], ct));

// ✅ CORRECT: static lambda with explicit state
await cache.GetOrCreateAsync(key, (db, id), static async (s, ct) => await s.db.Products.FindAsync([s.id], ct));

// ❌ WRONG: Caching a mutable entity that callers modify
var order = await cache.GetOrCreateAsync(key, ct => repo.GetOrderAsync(id, ct));
order.Status = OrderStatus.Cancelled; // mutates the shared cached instance

// ✅ CORRECT: Cache an immutable DTO
public sealed record OrderSummary(Guid Id, string Status, decimal Total);

// ❌ WRONG: Expecting wildcard tag invalidation
await cache.RemoveByTagAsync("product:*", ct);

// ✅ CORRECT: Exact tags, one per entity plus a group tag
await cache.RemoveByTagAsync(CacheTags.Products, ct);
```

---

## Agent Gotchas

1. Agents reach for `IMemoryCache` or `IDistributedCache` with manual serialization. Prefer `HybridCache`.
2. Agents write `GetOrCreateAsync` with a lambda capturing `HttpContext` or a scoped `DbContext` from the wrong scope. Pass dependencies via `state` and keep factories scope-safe.
3. Agents forget `app.UseOutputCache()` after registering policies, so `.CacheOutput()` does nothing.
4. Agents add `.CacheOutput()` to authenticated endpoints and assume it varies per user. By default it skips requests with `Authorization`, and custom policies can silently allow sharing.
5. Agents claim `RemoveByTagAsync` deletes entries everywhere immediately. It is logical, and other pods' L1 stays until local expiration.
6. Agents describe HybridCache stampede protection as cluster-wide. It is per process.
7. Agents cache `null` for "not found" with the default long expiration. New records then appear missing.
8. Agents mix `[ResponseCache]` attributes with output caching and expect the same semantics. One sets headers; the other stores responses.

## Prerequisites

- .NET 10+ SDK, `Microsoft.Extensions.Caching.Hybrid`
- Redis for shared L2 and shared output cache in multi-replica deployments (optional)
- Authentication in place before caching user-specific data; see [authentication](authentication.md)

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "HybridCache library in ASP.NET Core" and "Output caching middleware in ASP.NET Core" (ASP.NET Core 10 docs)
- Mukesh Murugan, "HybridCache in ASP.NET Core .NET 10 - Complete Guide" (codewithmukesh.com)
- NashTech, "HybridCache in .NET 10: Stampede Protection, Two Cache Levels, and an Invalidation Catch" (blog.nashtechglobal.com), cross-pod L1 staleness after invalidation
- pacyfist.dev, ".NET HybridCache Setup: The Multi-Pod Stampede Trap", `state` and `static` lambda usage and multi-pod caveats
- Logan Vosson, "How HybridCache Prevents Cache Stampedes in ASP.NET Core and Where It Stops" (itnext.io)

## Related Skills

- [rate-limiting](rate-limiting.md) - Protecting endpoints that bypass the cache
- [authorization](authorization.md) - Varying cache by identity
- [mediatr](mediatr.md) - Caching behind query handlers
- [minimal-api-endpoint](minimal-api-endpoint.md) - Applying cache policies to endpoints
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - Query design behind cached reads
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Hosting the API in tests

## References

- [HybridCache](https://learn.microsoft.com/en-us/aspnet/core/performance/caching/hybrid)
- [Output caching](https://learn.microsoft.com/en-us/aspnet/core/performance/caching/output)
- [Response caching middleware](https://learn.microsoft.com/en-us/aspnet/core/performance/caching/middleware)
- [Distributed caching](https://learn.microsoft.com/en-us/aspnet/core/performance/caching/distributed)
- [In-memory caching](https://learn.microsoft.com/en-us/aspnet/core/performance/caching/memory)
