| Field | Value |
| --- | --- |
| name | caching-behaviors |
| description | Griffin.Caching MediatR behaviors: opt-in query caching with ICacheRequest, cache eviction after successful commands with IInvalidateCacheRequest, the required EasyCaching provider named mem, per-process limits of the in-memory provider, and the known TimeOfDay expiration bug. Use when a query result is cached or a write must evict a cached entry. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.Caching, EasyCaching.Core 1.9+, MediatR |
| source | Griffin src/Caching/README.md |
| verified_with | Griffin source (local checkout); EasyCaching.Core 1.9.2; MediatR; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Caching Behaviors

## Overview

Griffin.Caching adds two MediatR pipeline behaviors. `CachingBehavior` returns a cached response for a query and stores the response after the handler runs. `InvalidateCachingBehavior` removes a cache entry after a command succeeds. Handlers do not change. A request opts in by implementing a marker interface. Pipeline order is covered in [cqrs-pipeline-behaviors](cqrs-pipeline-behaviors.md).

## Quick Reference

| Item | Use |
| --- | --- |
| Registration | `builder.Services.AddEasyCaching(options => options.UseInMemory("mem"))` |
| Behaviors | `cfg.AddOpenBehavior(typeof(CachingBehavior<,>))` and `cfg.AddOpenBehavior(typeof(InvalidateCachingBehavior<,>))` |
| Query opt-in | `ICacheRequest`: `CacheKey` (string) and `AbsoluteExpirationRelativeToNow` (`DateTime?`) |
| Command opt-in | `IInvalidateCacheRequest`: `CacheKey` |
| Provider name | Both behaviors resolve the provider named `mem`. The provider must exist or resolution fails. |
| Default expiration | One hour from now when `AbsoluteExpirationRelativeToNow` is `null` |
| Known issue | `SetAsync` receives `TimeOfDay`, not a duration. See below. |
| Null handling | `TResponse` is `notnull`. A cached `null` counts as a miss. |
| Default clock | `DateTime.Now` (local time), not UTC (verified in `CachingBehavior`). |
| Cancellation | Cache calls take no request `CancellationToken` (verified in `CachingBehavior`). |
| Logging | Debug entries on hit and on store, with the request type and `CacheKey`. |
| Eviction | Runs after `next()` returns. Removes the key even when no entry exists. |

## Decision Guide

| Situation | Action |
| --- | --- |
| Read result is stable between writes | Add `ICacheRequest` to the query |
| Write changes a cached read | Add `IInvalidateCacheRequest` with the same `CacheKey` |
| Data must be current on every read | Do not cache |
| Several instances must share entries | Register a distributed provider under `mem` |
| Result depends on user or tenant | Include the user or tenant in `CacheKey` |
| Read returns a page or filtered list | Include page, size, sort, and filter values in `CacheKey` |
| Command changes data read under several keys | `IInvalidateCacheRequest` has one `CacheKey`. Redesign the keys so one key covers the group. |
| Read is cheap or changes on every call | Do not cache. The expiration bug and the eviction step add cost without benefit. |

## Structure

```
Orders/
  Features/GettingProduct/V1/GetProduct.cs        // ICacheRequest on the query
  Features/RenamingProduct/V1/RenameProduct.cs     // IInvalidateCacheRequest on the command
  Features/ProductCacheKeys.cs                     // one key function shared by both
  Program.cs                                      // AddEasyCaching and behavior registration
```

## Templates

Illustrative template, not sample code.

Registration:

```csharp
builder.Services.AddEasyCaching(options => options.UseInMemory("mem"));

builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<Program>();
    cfg.AddOpenBehavior(typeof(CachingBehavior<,>));
    cfg.AddOpenBehavior(typeof(InvalidateCachingBehavior<,>));
});
```

Cached query. The key contains every input that changes the result:

```csharp
public sealed record GetProductQuery(Guid TenantId, Guid ProductId)
    : IRequest<ProductResponse>, ICacheRequest
{
    public string CacheKey => $"tenant:{TenantId}:product:{ProductId}";
    public DateTime? AbsoluteExpirationRelativeToNow => null;
}

public sealed record ProductResponse(Guid Id, string Name);
```

Command that evicts the same key:

```csharp
public sealed record RenameProductCommand(Guid TenantId, Guid ProductId, string Name)
    : IRequest, IInvalidateCacheRequest
{
    public string CacheKey => $"tenant:{TenantId}:product:{ProductId}";
}
```

Shared key functions. The query and the command call the same method, so the keys cannot drift:

```csharp
public static class ProductCacheKeys
{
    public static string Product(Guid tenantId, Guid productId) => $"tenant:{tenantId}:product:{productId}";

    public static string ProductPage(Guid tenantId, int page, int size) =>
        $"tenant:{tenantId}:products:page:{page}:size:{size}";
}
```

Cached paged query. Every input that changes the result is in the key:

```csharp
public sealed record ListProductsQuery(Guid TenantId, int Page, int PageSize)
    : IRequest<IReadOnlyList<ProductResponse>>, ICacheRequest
{
    public string CacheKey => ProductCacheKeys.ProductPage(TenantId, Page, PageSize);
    public DateTime? AbsoluteExpirationRelativeToNow => null;
}
```

Call counter for tests. Griffin supplies none, so the test owns it:

```csharp
public sealed class CountingHandlerSpy
{
    public int Calls { get; private set; }

    public void Record() => Calls++;
}
```

Spy wired into the test host through `RegisterTestsServices`:

```csharp
public sealed class GetProductCacheTests(TestWriteFixture<Program, OrdersDbContext> fixture)
    : TestWriteBase<Program, OrdersDbContext>(fixture)
{
    private readonly CountingHandlerSpy _spy = new();

    protected override void RegisterTestsServices(IServiceCollection services)
    {
        services.AddSingleton(_spy);
    }
}
```

Cache entry assertion through the provider, when the handler cannot be spied:

```csharp
var factory = Fixture.ServiceProvider.GetRequiredService<IEasyCachingProviderFactory>();
var provider = factory.GetCachingProvider("mem");

var cached = await provider.GetAsync<ProductResponse>(
    ProductCacheKeys.Product(tenantId, productId));

Assert.True(cached.HasValue);
```

Shared provider registration. Change the provider package, keep the name:

```csharp
// A distributed package replaces UseInMemory; the provider name must stay "mem"
builder.Services.AddEasyCaching(options => options.UseInMemory("mem"));
```

## Edge Cases

- `CachingBehavior` checks `cachedResponse.Value != null`. A stored `null` is treated as a miss, so null results are never served from cache and are stored again on every call.
- Both behaviors resolve the provider in their constructor with `GetCachingProvider("mem")`. A missing provider fails when the behavior is constructed, which happens for the first request through the pipeline, not at startup.
- The hit path returns before `next()`, so handler side effects and later behaviors do not run.
- The store path runs after `next()`. A handler exception skips the store and the entry is not cached.
- `InvalidateCachingBehavior` calls `RemoveAsync` after `next()` returns, unconditionally, even when no entry exists. A handler exception skips eviction.
- The default expiration is `DateTime.Now.AddHours(1)` (local clock). This is turned into `expirationTime.TimeOfDay`, a `TimeSpan` since midnight, not a duration.
- `AbsoluteExpirationRelativeToNow` is a `DateTime?`, not a `TimeSpan?`. The name suggests a duration, but the property is an absolute time.
- The behaviors constrain `TResponse : notnull`. A request returning a nullable type is not a legal pipeline request for this behavior.
- Requests without the marker interface call `next()` immediately. Both behaviors are still constructed for every request.
- The cache entry is identified by the key string alone. The request type is not part of the key, only of the log message.
- The in-memory provider keeps entries in the process. Restarting an instance clears them; two instances have separate entries.
- `AddEasyCaching` registers the factory. Without it, `IEasyCachingProviderFactory` cannot be resolved by the behaviors.
- A `CacheKey` that is empty or contains whitespace is still used. No check exists in the behavior.
- An exception from the provider (network, serialization) propagates through the behavior, so a cache failure can fail the request.
- `CachingBehavior` logs on hit and on store at Debug with `CacheKey`. The invalidation behavior logs the removed key at Debug.
- The behaviors run for every MediatR request. A hit returns the stored `TResponse` deserialized by the provider; the type is not validated against the request.

## Testing

- Call the query twice with the same key. Assert the handler runs once.
- Run the command, then the query. Assert the query runs the handler again.
- Make the command throw. Assert the cached entry remains.
- Test two tenants with the same product id. Assert they do not share an entry.
- Request page 1 and page 2 of the same list query. Assert two entries exist.
- Build the expected key with the shared key function. Assert the query and the command produce the same string.
- Query with `ICacheRequest` whose handler throws. Call it again. Assert the handler runs again, because nothing was stored.
- Command with `IInvalidateCacheRequest` whose handler throws. Assert the cached entry remains, because eviction runs after `next()` returns.
- Flush the `mem` provider in each test's arrange step, so entries from an earlier test cannot satisfy a later assertion.

### Fixture and assertions

- Derive the test class from `TestWriteBase<TEntryPoint, TWContext>` (Griffin TestBase, verified). Its `Fixture` is a `TestWriteFixture`, which exposes `HttpClient` and `ServiceProvider`. The fake bearer token is unverified.
- Send requests with `Fixture.ExecuteDbContextAsync((db, mediator) => mediator.Send(...))`. The generic overload returns the query result.
- Override `RegisterTestsServices` (protected virtual, verified) to count handler calls with a test double. Griffin provides no counter, so the spy is test code.
- Flush the `mem` provider in test setup. `TestFixtureCore.DisposeAsync` resets Postgres, Mongo, and RabbitMQ only. Resolve `IEasyCachingProviderFactory` and flush; the flush method name is unverified.
- The fixture starts containers from `TestContainers`, which requires Docker.

### Flush helper in test setup

```csharp
public override async Task InitializeAsync()
{
    await base.InitializeAsync();
    await FlushCacheAsync();
}

private async Task FlushCacheAsync()
{
    var factory = Fixture.ServiceProvider.GetRequiredService<IEasyCachingProviderFactory>();
    var provider = factory.GetCachingProvider("mem");
    await provider.FlushAsync();  // verify the flush method name on the provider
}
```

### Hit and miss sequence

```csharp
await Fixture.ExecuteDbContextAsync(async (db, mediator) =>
{
    var first = await mediator.Send(new GetProductQuery(tenantId, productId));
    var second = await mediator.Send(new GetProductQuery(tenantId, productId));

    Assert.Equal(first, second);
    Assert.Equal(1, _spy.Calls);
});
```

### Eviction after a write

```csharp
await Fixture.ExecuteDbContextAsync(async (db, mediator) =>
{
    await mediator.Send(new RenameProductCommand(tenantId, productId, "New name"));
    await mediator.Send(new GetProductQuery(tenantId, productId));
});

Assert.Equal(2, _spy.Calls);  // the query ran again after the command
```

### Failed write keeps the entry

Run the command with a handler that throws, then query and assert the handler did not run again.

## Critical Rules

1. Cache queries only. A cached command response goes stale after the next write.
2. Include every input that changes the result in `CacheKey`, such as the tenant and the user.
3. Keep the query `CacheKey` and the command `CacheKey` in one place, so they cannot drift apart.
4. Register the `mem` provider before the behaviors resolve. Use a distributed provider under the same name when running several instances.
5. Do not rely on `AbsoluteExpirationRelativeToNow` until the `TimeOfDay` issue below is fixed. Set expiration in the provider options and verify it.
6. Treat the in-memory provider as per process. Each instance has its own entries.
7. Keep secrets and personal data out of `CacheKey`. `CachingBehavior` logs the key at Debug level.
8. Prefix each key with the resource name, so two queries with the same input do not collide.
9. Use a non-null response type. Both behaviors constrain `TResponse` to `notnull`, and a null cached value counts as a miss.
10. Pair every `IInvalidateCacheRequest` command with the query whose `CacheKey` it must evict. Build both keys from one shared function.
11. Keep failures out of the cache. Throw `NotFoundException` rather than return a placeholder, because the response is stored only after the handler returns.
12. Build the eviction key with the same function as the cache key. `IInvalidateCacheRequest` carries one `CacheKey`, so one command evicts one key.
13. Do not expect the request's `CancellationToken` to stop cache reads or writes. The behavior passes none (verified in `CachingBehavior`).
14. Assume entries may outlive their expiration. The expiration argument is unreliable (see Known issue), so eviction is the only dependable freshness rule.
15. Keep validation ahead of the caching behavior, so invalid input never reads or stores a cache entry. This follows the order in [cqrs-pipeline-behaviors](cqrs-pipeline-behaviors.md).
16. Keep `CacheKey` deterministic. A `Guid.NewGuid()`, a `DateTime.UtcNow` value, or a culture-sensitive format in the key makes every call miss.
17. Use the provider name `mem` in every environment. Change the provider registration under that name, not the name itself.
18. Expect nothing cached when a handler returns null. The hit check uses `Value != null`.
19. Do not cache responses that depend on time, request headers, or the caller's permissions unless all of them are in the key.
20. Treat a cache provider error as a request error unless you catch it. Griffin does not catch provider exceptions.
21. Keep `CacheKey` short and printable. Logs include it at Debug level and there is no length check.
22. Flush the `mem` provider in the arrange step of every cache test. The fixture does not clear it between tests.

## Anti-Patterns

❌ WRONG: caching a command.

```csharp
public sealed record CreateOrder(...) : IRequest<OrderId>, ICacheRequest { ... }  // stale after writes
```

✅ CORRECT: mark only read requests with `ICacheRequest`.

❌ WRONG: a key with only the product id in a multi-tenant service.

```csharp
public string CacheKey => ProductId.ToString();  // tenants share entries
```

✅ CORRECT: include the tenant in the key.

❌ WRONG: relying on the `TimeOfDay` expiration.

```csharp
public DateTime? AbsoluteExpirationRelativeToNow => DateTime.UtcNow.AddMinutes(5);  // see known issue
```

✅ CORRECT: set the provider's expiration in configuration, then verify the actual lifetime in your environment.

❌ WRONG: a single `mem` provider across several instances, expecting shared entries.

✅ CORRECT: a distributed provider registered under `mem`.

❌ WRONG: a provider name other than `mem`.

```csharp
builder.Services.AddEasyCaching(options => options.UseInMemory("default"));  // behaviors look up "mem"
```

✅ CORRECT: `options.UseInMemory("mem")`.

❌ WRONG: eviction nested inside `EfTxBehavior`, so the entry is removed before the transaction commits.

```csharp
cfg.AddOpenBehavior(typeof(EfTxBehavior<,>));
cfg.AddOpenBehavior(typeof(InvalidateCachingBehavior<,>));  // runs inside the transaction
```

✅ CORRECT: register `InvalidateCachingBehavior<,>` before `EfTxBehavior<,>`, so eviction runs after the commit. Derived from registration order; unverified at runtime.

❌ WRONG: returning a placeholder for a missing row, so the placeholder is cached.

```csharp
return product ?? new ProductDto(Guid.Empty, "");  // stored as a real answer
```

✅ CORRECT: throw `NotFoundException`. The response is stored only after `next()` returns, so a thrown exception caches nothing.

❌ WRONG: a query key and a command key that differ in case.

```csharp
public string CacheKey => $"Product:{ProductId}";   // query
public string CacheKey => $"product:{ProductId}";   // command: eviction may miss
```

✅ CORRECT: one shared key function used by both requests.

❌ WRONG: a key without page and size on a paged query.

```csharp
public string CacheKey => $"tenant:{TenantId}:products";  // page 2 returns page 1
```

✅ CORRECT: include `Page` and `PageSize`, as in the templates.

❌ WRONG: a non-deterministic key.

```csharp
public string CacheKey => $"product:{ProductId}:{DateTime.UtcNow.Ticks}";  // never hits
```

✅ CORRECT: a key built only from the inputs that define the result.

❌ WRONG: a handler that reads the cache itself next to the behavior.

```csharp
var cached = await cache.GetAsync<ProductResponse>(key);  // duplicates CachingBehavior
```

✅ CORRECT: mark the query with `ICacheRequest` and let the behavior read and store.

❌ WRONG: a second eviction in a handler that also has the marker.

```csharp
await provider.RemoveAsync(key);  // the behavior already removes the key after next()
```

✅ CORRECT: one eviction path, the `IInvalidateCacheRequest` marker.

❌ WRONG: caching a query that returns null for missing rows and expecting the miss to be cached.

```csharp
return product;  // null: CachingBehavior stores it, then treats it as a miss on read
```

✅ CORRECT: throw `NotFoundException` for a missing row and return a non-null response for valid input.

❌ WRONG: expecting `AddEasyCaching` to be optional.

```csharp
// no AddEasyCaching: GetCachingProvider("mem") fails when the behavior is constructed
```

✅ CORRECT: register a provider named `mem`.

```csharp
builder.Services.AddEasyCaching(options => options.UseInMemory("mem"));
```

❌ WRONG: sharing one process-wide cache for tests without flushing.

```csharp
// test 2 reads the entry test 1 stored
```

✅ CORRECT: flush the provider in arrange.

❌ WRONG: a command that evicts before the handler runs.

```csharp
// InvalidateCachingBehavior removes after next(); do not remove inside the handler before saving
```

✅ CORRECT: let the marker evict after the handler returns, and do not remove keys manually.

## Agent Gotchas

- `CachingBehavior` calls `SetAsync(cacheKey, response, expirationTime.TimeOfDay)`. `TimeOfDay` is the clock time of the expiration, not a duration. An entry set at 14:30 with a 5-minute lifetime stays for about 14 hours and 35 minutes. The one-hour default has the same error.
- Both behaviors look up the provider named `mem`. A different name causes a resolution failure.
- `InvalidateCachingBehavior` runs after the handler. If the handler throws, the entry is kept, which is intended.
- Requests with neither marker interface pass through both behaviors unchanged.
- Cache keys are case-sensitive strings (unverified for the in-memory provider). Normalize the input before building the key.
- Eviction runs after `next()` returns, not after the transaction commits. Nested inside an outer `EfTxBehavior`, a concurrent read can re-cache old data between eviction and commit. Derived from source order; unverified at runtime.
- The behaviors check only the marker interface, not the request kind. An `ICacheRequest` on a command is cached and served like a query.
- A cache hit returns before `next()`, so handler side effects such as logging and metrics do not run on hits.
- `TestFixtureCore.DisposeAsync` does not flush the `mem` provider. Clear it in test setup, or entries leak between tests.
- Both behaviors call `GetCachingProvider("mem")` in their constructors (verified). A missing `mem` provider fails when the behavior is built, which MediatR does for every request, not only cacheable ones. Derived from source; unverified at runtime.
- Both behaviors log only at Debug. Enabling Debug for `Griffin.Caching` writes cache keys to logs (verified).
- `InvalidateCachingBehavior` calls `RemoveAsync` unconditionally after `next()` (verified). Evicting a key that is absent is not an error.
- A provider exception thrown by `RemoveAsync` is not caught in the behavior. The caller can see a failure after the write has committed. Derived from source; unverified at runtime.
- The key is a plain string, and the response type is not part of it (verified in `ICacheRequest`). Two query types with the same key share one entry, and the second read can fail to cast. Derived from source; unverified at runtime.
- `AbsoluteExpirationRelativeToNow` is a `DateTime?`, not a `TimeSpan?`. Passing `DateTime.UtcNow.AddMinutes(5)` sets a local-clock absolute time later turned into a `TimeOfDay`.
- The stored null check is `Value != null`. A provider that returns a default struct for a miss has the same effect: treated as no hit.
- `InvalidateCachingBehavior` removes the key after `next()` succeeds. A command that throws leaves the entry in place.
- Provider exceptions are not caught in either behavior, so a cache outage fails the request.
- `CachingBehavior` does not validate that the cached value is a `TResponse`. Deserialization is the provider's job under the key.
- The behaviors are registered as transient, so each request constructs a new instance and resolves the provider from the factory again.

## Prerequisites

- EasyCaching.Core package with the `mem` provider, or a distributed provider registered under the same name
- `AddEasyCaching` called before the first request, so `IEasyCachingProviderFactory` resolves
- Griffin.Caching referenced. It pins `EasyCaching.Core` 1.9.2 (verified in `Griffin.Caching.csproj`).
- A logging provider, if the Debug output for cache keys is wanted.
- Docker, if the feature is tested through the fixture. The Testcontainers requirement is not checked in Griffin source.

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/Caching/README.md` (components, registration, expiration, known issue)
- EasyCaching documentation: https://github.com/dotnetcore/EasyCaching
- Griffin `src/Caching/CachingBehavior.cs` and `src/Caching/InvalidateCachingBehavior.cs` (read-through, eviction, `TimeOfDay` call)
- Griffin `src/Caching/ICacheRequest.cs` and `src/Caching/IInvalidateCacheRequest.cs` (marker contracts)
- Griffin `src/Caching/Griffin.Caching.csproj` (EasyCaching.Core version)
- Griffin `src/TestBase/TestBase.cs` (`TestWriteBase`, `TestWriteFixture`, `RegisterTestsServices`)

## Related Skills

- [cqrs-pipeline-behaviors](cqrs-pipeline-behaviors.md)
- [mongo-read-model](mongo-read-model.md)
- [../../dotnet-api/references/caching.md](../../dotnet-api/references/caching.md)

## Additional Links

- [EasyCaching](https://github.com/dotnetcore/EasyCaching)
