| Field | Value |
| --- | --- |
| name | rest-http-client |
| description | Outbound HTTP for .NET 10+ with IHttpClientFactory: typed and keyed clients, the standard resilience handler, timeouts, DelegatingHandler pipelines, SocketsHttpHandler pooling, upstream error mapping, and tests with stub handlers. Use when one service calls another over HTTP. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.Http, Microsoft.Extensions.Http.Resilience, Microsoft.Extensions.Diagnostics.Testing (tests) |
| source | Microsoft Learn .NET networking and resilience docs; Mukesh Murugan; Dev Leader; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# REST HTTP Client

## Overview

Outbound HTTP is where distributed systems fail: slow upstreams, dropped connections, DNS changes, and retry storms. The framework answer is `IHttpClientFactory` for handler lifetime and configuration, plus `Microsoft.Extensions.Http.Resilience` (built on Polly v8) for retries, timeouts, and circuit breaking.

Use this skill when a service needs to call another HTTP API. For binary service-to-service calls see [grpc](grpc.md). For identity on outgoing calls see [authentication](authentication.md).

Boundaries: a client class wraps one remote API. It translates responses into domain results and exceptions. It does not hold business rules.

Version notes for .NET 10: keyed DI (`AddAsKeyed()`, `[FromKeyedServices]`) is the preferred way to inject a configured client into endpoints and singletons; `ConfigureHttpClientDefaults` applies handlers to every client; `UseSocketsHttpHandler` configures pooling through the builder.

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Registration | `AddHttpClient<T>()` or `.AddAsKeyed()` | Never `new HttpClient()` per call |
| Resilience | `AddStandardResilienceHandler()` | Rate limiter, total timeout, retry, circuit breaker, attempt timeout |
| Writes | `Retry.DisableForUnsafeHttpMethods()` | Standard handler retries POST by default |
| Timeouts | Attempt timeout < total timeout | Keep `HttpClient.Timeout` above the total timeout |
| Auth/correlation | `DelegatingHandler` | Transient; never scoped state inside |
| DNS and pooling | `PooledConnectionLifetime` | Defaults to unlimited on a bare `SocketsHttpHandler` |
| Singletons | Keyed client or `IHttpClientFactory` | Typed clients captured in singletons go stale |
| Large bodies | `HttpCompletionOption.ResponseHeadersRead` | Stream instead of buffering |
| Errors | Check status, map 404 to `null`, throw otherwise | Parse upstream problem details |

## Structure

```
src/Billing.Api/
├── Clients/
│   ├── Catalog/
│   │   ├── ICatalogClient.cs
│   │   ├── CatalogClient.cs
│   │   ├── CatalogClientOptions.cs
│   │   └── CatalogServiceCollectionExtensions.cs
│   └── Handlers/
│       ├── CorrelationIdHandler.cs
│       └── BearerTokenForwardingHandler.cs
└── Program.cs
tests/Billing.Api.Tests/
└── Clients/
    ├── StubHandler.cs
    └── CatalogClientTests.cs
```

## Template: Typed Client

A typed client takes an `HttpClient` in its constructor. The factory builds the client with the configured handler pipeline. The client class itself is transient.

```csharp
// Clients/Catalog/ICatalogClient.cs
public interface ICatalogClient
{
    Task<ProductDto?> GetProductAsync(Guid id, CancellationToken cancellationToken);
    Task<ProductDto> CreateProductAsync(CreateProductRequest request, CancellationToken cancellationToken);
    IAsyncEnumerable<ProductDto> StreamProductsAsync(CancellationToken cancellationToken);
}

// Clients/Catalog/CatalogClient.cs
public sealed class CatalogClient(HttpClient http) : ICatalogClient
{
    public async Task<ProductDto?> GetProductAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync($"api/v1/products/{id}", cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ProductDto>(cancellationToken);
    }

    public async Task<ProductDto> CreateProductAsync(CreateProductRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/v1/products")
        {
            Content = JsonContent.Create(request),
        };
        message.Headers.Add("Idempotency-Key", request.IdempotencyKey.ToString());

        using var response = await http.SendAsync(message, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        return (await response.Content.ReadFromJsonAsync<ProductDto>(cancellationToken))!;
    }

    public async IAsyncEnumerable<ProductDto> StreamProductsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // ResponseHeadersRead avoids buffering the whole body before enumeration starts.
        using var response = await http.GetAsync(
            "api/v1/products/stream", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        await foreach (var item in response.Content.ReadFromJsonAsAsyncEnumerable<ProductDto>(cancellationToken))
        {
            if (item is not null)
            {
                yield return item;
            }
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        // Upstream problem details give a useful message without leaking internals to our callers.
        var problem = response.Content.Headers.ContentType?.MediaType == "application/problem+json"
            ? await response.Content.ReadFromJsonAsync<ProblemDetails>(cancellationToken)
            : null;

        throw new UpstreamServiceException("Catalog", response.StatusCode, problem?.Detail);
    }
}

public sealed class UpstreamServiceException(string service, HttpStatusCode statusCode, string? detail)
    : Exception($"{service} returned {(int)statusCode}: {detail ?? "no detail"}")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}
```

## Template: Registration with Standard Resilience

```csharp
// Clients/Catalog/CatalogClientOptions.cs
public sealed class CatalogClientOptions
{
    public const string SectionName = "Services:Catalog";

    [Required, Url]
    public required string BaseAddress { get; init; }
}

// Clients/Catalog/CatalogServiceCollectionExtensions.cs
public static class CatalogServiceCollectionExtensions
{
    public static IServiceCollection AddCatalogClient(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<CatalogClientOptions>()
            .Bind(config.GetSection(CatalogClientOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddTransient<CorrelationIdHandler>();
        services.AddTransient<BearerTokenForwardingHandler>();

        services.AddHttpClient<ICatalogClient, CatalogClient>((sp, client) =>
            {
                var options = sp.GetRequiredService<IOptions<CatalogClientOptions>>().Value;
                client.BaseAddress = new Uri(options.BaseAddress);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("billing-api/1.0");
            })
            .AddHttpMessageHandler<CorrelationIdHandler>()
            .AddHttpMessageHandler<BearerTokenForwardingHandler>()
            .UseSocketsHttpHandler((handler, _) =>
            {
                handler.PooledConnectionLifetime = TimeSpan.FromMinutes(2);
                handler.PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1);
                handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli;
            })
            .AddStandardResilienceHandler(options =>
            {
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(5);
                options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(20);
                options.Retry.MaxRetryAttempts = 2;
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30); // at least 2x attempt timeout
                options.Retry.DisableForUnsafeHttpMethods();
            });

        return services;
    }
}
```

The standard handler chains five strategies from outermost to innermost: a rate limiter that caps concurrent requests, a total request timeout, retry, a circuit breaker, and a per-attempt timeout. Defaults are a 30 second total timeout, three retries with exponential backoff and jitter, a 10 second attempt timeout, and a circuit breaker that opens at a 10 percent failure ratio over 30 seconds. Validation rejects inconsistent settings, such as an attempt timeout longer than the total.

Handler order matters. Handlers added before `AddStandardResilienceHandler()` sit outside the resilience pipeline and run once per logical call. Handlers added after run on every retry attempt. Put token refresh that must be fresh per attempt after it. Put correlation ids before it.

## Template: DelegatingHandlers

Handlers are the HTTP equivalent of middleware. Register them transient. Do not cache scoped data inside a handler, because the factory pools and reuses the handler chain across scopes.

```csharp
// Clients/Handlers/CorrelationIdHandler.cs
public sealed class CorrelationIdHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    private const string Header = "X-Correlation-Id";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var correlationId = accessor.HttpContext?.TraceIdentifier ?? Activity.Current?.TraceId.ToString();
        if (correlationId is not null && !request.Headers.Contains(Header))
        {
            request.Headers.Add(Header, correlationId);
        }

        return base.SendAsync(request, cancellationToken);
    }
}

// Clients/Handlers/BearerTokenForwardingHandler.cs
public sealed class BearerTokenForwardingHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = accessor.HttpContext is { } context
            ? await context.GetTokenAsync("access_token")
            : null;

        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
```

Forward a user token only to first-party services that accept it. For third-party APIs use a client-credentials token with its own cache. Remember `IHttpContextAccessor` needs `AddHttpContextAccessor()` and is null in background services.

## Template: Keyed Clients and Singletons

A typed client is resolved transient. Injecting it into a singleton or hosted service pins one handler instance for the lifetime of the app, which defeats handler rotation and keeps stale DNS. Use a keyed client or `IHttpClientFactory` there.

```csharp
builder.Services
    .AddHttpClient("payments", client => client.BaseAddress = new Uri("https://payments.internal/"))
    .AddAsKeyed()
    .AddStandardResilienceHandler();

// Minimal API endpoint
app.MapPost("/payments/{orderId:guid}",
    async (Guid orderId, [FromKeyedServices("payments")] HttpClient payments, CancellationToken ct) =>
    {
        using var response = await payments.PostAsJsonAsync($"api/v1/charges", new { orderId }, ct);
        return response.IsSuccessStatusCode ? TypedResults.Accepted((string?)null) : Results.StatusCode(502);
    });

// Background service
public sealed class PriceSyncWorker(IHttpClientFactory factory) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var client = factory.CreateClient("payments"); // short-lived, cheap
            // ... call, handle HttpRequestException, TimeoutRejectedException, BrokenCircuitException
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        }
    }
}
```

An unhandled exception in a `BackgroundService` stops the host by default, so catch `HttpRequestException`, `TimeoutRejectedException` (`Polly.Timeout`), and `BrokenCircuitException` (`Polly.CircuitBreaker`) inside the loop.

## Template: Defaults for Every Client

```csharp
builder.Services.ConfigureHttpClientDefaults(http =>
{
    http.AddStandardResilienceHandler();
    http.UseSocketsHttpHandler((handler, _) => handler.PooledConnectionLifetime = TimeSpan.FromMinutes(2));
});
```

To replace the defaults on one client, call `RemoveAllResilienceHandlers()` first, then add your own pipeline with `AddResilienceHandler("name", builder => ...)`, or `AddStandardHedgingHandler()` for latency-sensitive reads against multiple replicas.

## Pooling, DNS, and Socket Exhaustion

- Creating `new HttpClient()` per request leaves sockets in `TIME_WAIT` and exhausts ports under load. Disposing the client does not release the sockets immediately.
- A single static or singleton `HttpClient` fixes exhaustion but pins connections forever. DNS changes, blue-green swaps, and load-balancer rotation go unnoticed. `SocketsHttpHandler.PooledConnectionLifetime` defaults to infinite, so set it to a few minutes.
- `IHttpClientFactory` pools the handler chain and rotates it every two minutes by default. Tune with `SetHandlerLifetime`. When using `PooledConnectionLifetime` on the primary handler, the pool already recycles connections, so long-lived singletons may set `SetHandlerLifetime(Timeout.InfiniteTimeSpan)`.
- The factory shares a `CookieContainer` across pooled handlers, so avoid it for cookie-based APIs. Use a dedicated handler with `UseCookies = false`, or an unpooled static client.
- Raise `MaxConnectionsPerServer` only with evidence. The default is unlimited, so most services never need to cap it.

## Timeouts and Cancellation

- `HttpClient.Timeout` defaults to 100 seconds and covers the whole call including retries. With the resilience handler, keep it larger than `TotalRequestTimeout` so Polly owns timeout behavior and produces a typed `TimeoutRejectedException`. Setting it to `Timeout.InfiniteTimeSpan` is acceptable when the pipeline enforces limits.
- Always pass the request's `CancellationToken`. When the caller disconnects, outbound work stops.
- Streaming and long polling endpoints need a different pipeline. Remove the total timeout for them or use a separate named client.

## Testing

Unit test clients with a stub `HttpMessageHandler`. Test resilience wiring against the real pipeline with a stub as the primary handler.

```csharp
public sealed class StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
{
    public int Calls { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(respond(request, ++Calls));
}

public sealed class CatalogClientTests
{
    private static ProductDto Product(Guid id) => new(id, "Seat", 49.90m);

    [Fact]
    public async Task GetProduct_returns_null_on_404()
    {
        var stub = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound));
        var client = new CatalogClient(new HttpClient(stub) { BaseAddress = new Uri("https://catalog.test/") });

        var result = await client.GetProductAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetProduct_throws_upstream_exception_on_500()
    {
        var stub = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var client = new CatalogClient(new HttpClient(stub) { BaseAddress = new Uri("https://catalog.test/") });

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.GetProductAsync(Guid.NewGuid(), CancellationToken.None));

        Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
    }

    [Fact]
    public async Task Resilience_pipeline_retries_transient_failures_then_succeeds()
    {
        var id = Guid.NewGuid();
        var stub = new StubHandler((_, call) => call < 3
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Product(id)) });

        var services = new ServiceCollection();
        services.AddHttpClient<ICatalogClient, CatalogClient>(c => c.BaseAddress = new Uri("https://catalog.test/"))
            .ConfigurePrimaryHttpMessageHandler(() => stub)
            .AddStandardResilienceHandler(o =>
            {
                o.Retry.MaxRetryAttempts = 3;
                o.Retry.Delay = TimeSpan.FromMilliseconds(1);
                o.Retry.UseJitter = false;
            });

        await using var provider = services.BuildServiceProvider();
        var catalog = provider.GetRequiredService<ICatalogClient>();

        var product = await catalog.GetProductAsync(id, CancellationToken.None);

        Assert.Equal(id, product!.Id);
        Assert.Equal(3, stub.Calls);
    }
}

public sealed record ProductDto(Guid Id, string Name, decimal Price);
```

For endpoint-level tests, replace the typed client in `WebApplicationFactory` with `ConfigureTestServices`, or point the base address at a `WireMock.Net` server. See [integration-testing](../../dotnet-testing/references/integration-testing.md).

## Critical Rules

1. Register clients with `AddHttpClient`. Per-call `new HttpClient()` exhausts sockets and ports.
2. Put a resilience handler on every outbound client. Unbounded calls turn one slow dependency into a full outage.
3. Disable retries on unsafe methods unless the API supports idempotency keys. The standard handler retries POST by default and can duplicate writes.
4. Use one retry layer. A hand-written retry loop plus the resilience handler multiplies attempts.
5. Keep attempt timeout below total timeout, and circuit-breaker sampling at least double the attempt timeout. The validator rejects inconsistent values at startup.
6. Do not inject typed clients into singletons. Use keyed clients or `IHttpClientFactory` so handlers rotate.
7. Register `DelegatingHandler` types as transient and keep scoped state out of them. Handlers are cached across scopes.
8. Read base addresses from validated options. Hardcoded URLs break across environments and fail late.
9. Pass the `CancellationToken` and use `ResponseHeadersRead` for large or streaming bodies.
10. Map status codes deliberately: 404 to a missing result, other failures to a typed exception. Do not swallow errors.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: New HttpClient per call exhausts sockets
using var http = new HttpClient();
var product = await http.GetFromJsonAsync<ProductDto>(url);

// ✅ CORRECT: Typed client from the factory
public sealed class CatalogClient(HttpClient http) { /* uses http.BaseAddress */ }

// ❌ WRONG: Blocking on async HTTP
var product = http.GetFromJsonAsync<ProductDto>(url).Result;

// ✅ CORRECT: Await with the request token
var product = await http.GetFromJsonAsync<ProductDto>(url, cancellationToken);

// ❌ WRONG: Every failure, including 500s, becomes null
try { return await http.GetFromJsonAsync<ProductDto>(url, ct); }
catch { return null; }

// ✅ CORRECT: Only 404 maps to null, other failures throw
using var response = await http.GetAsync(url, ct);
if (response.StatusCode == HttpStatusCode.NotFound) return null;
response.EnsureSuccessStatusCode();

// ❌ WRONG: Static client without PooledConnectionLifetime never sees DNS changes
private static readonly HttpClient Shared = new();

// ✅ CORRECT: Bounded connection lifetime
private static readonly HttpClient Shared = new(new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
});

// ❌ WRONG: Retrying a non-idempotent POST with the default pipeline
services.AddHttpClient<IPaymentClient, PaymentClient>().AddStandardResilienceHandler();

// ✅ CORRECT: Disable unsafe method retries or send an idempotency key
services.AddHttpClient<IPaymentClient, PaymentClient>()
    .AddStandardResilienceHandler(o => o.Retry.DisableForUnsafeHttpMethods());

// ❌ WRONG: Manual retry loop on top of the resilience handler
for (var i = 0; i < 3; i++)
{
    try { return await client.GetProductAsync(id, ct); } catch (HttpRequestException) { }
}

// ✅ CORRECT: Single retry layer in the pipeline
return await client.GetProductAsync(id, ct); // resilience handler already retries

// ❌ WRONG: Typed client captured in a singleton, handler never rotates
services.AddSingleton<PriceSyncWorker>(); // ctor takes CatalogClient

// ✅ CORRECT: Factory or keyed client in long-lived services
public sealed class PriceSyncWorker(IHttpClientFactory factory) { /* factory.CreateClient("catalog") */ }

// ❌ WRONG: Scoped state cached in a handler
public sealed class TenantHandler(ITenantContext tenant) : DelegatingHandler { /* tenant is scoped */ }

// ✅ CORRECT: Read per-request state from an accessor at send time
public sealed class TenantHandler(IHttpContextAccessor accessor) : DelegatingHandler { /* resolve inside SendAsync */ }
```

---

## Agent Gotchas

1. Agents wrap the client in `using` and recreate it, or call `new HttpClient()` inside a helper. Always inject.
2. Agents add Polly v7 `AddPolicyHandler` and `Policy.Handle<>` code. Use `Microsoft.Extensions.Http.Resilience` (`AddStandardResilienceHandler`, `AddResilienceHandler`).
3. Agents stack `AddStandardResilienceHandler()` with a custom retry or `AddPolicyHandler`, producing multiplied attempts.
4. Agents leave `HttpClient.Timeout` at 100 seconds and set a 30 second Polly timeout, or the reverse, then misread the exception type.
5. Agents inject a typed client into a `BackgroundService` or singleton. Use `IHttpClientFactory` or a keyed client.
6. Agents forget `DisableForUnsafeHttpMethods()` on clients that create or charge, and then see duplicate side effects.
7. Agents call `EnsureSuccessStatusCode()` and lose the upstream problem details. Read the body first when diagnosis matters.
8. Agents read large payloads with `ReadAsStringAsync` then deserialize. Use `ReadFromJsonAsync` or `ReadFromJsonAsAsyncEnumerable`.

## Prerequisites

- .NET 10+ SDK
- `Microsoft.Extensions.Http` and `Microsoft.Extensions.Http.Resilience` packages
- Validated options for each upstream base address; see [configuration](configuration.md)

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "Build resilient HTTP apps: Key development patterns", "Use the IHttpClientFactory", "HttpClient guidelines for .NET" (.NET docs)
- Mukesh Murugan, "HttpClient in .NET 10 - IHttpClientFactory and Resilience" (codewithmukesh.com), keyed clients and unsafe-method retry advice
- Dev Leader, "HttpClient DNS Issues in C# and .NET: PooledConnectionLifetime and SocketsHttpHandler" (devleader.ca)
- zamd.net, "Fix HttpClient Timeouts After .NET Upgrade" (connection pool lifetime guidance)
- Polly documentation for resilience strategies (pollydocs.org)

## Related Skills

- [grpc](grpc.md) - Binary RPC alternative
- [configuration](configuration.md) - Validated service address options
- [problem-details](problem-details.md) - Mapping upstream errors to responses
- [authentication](authentication.md) - Token forwarding and client credentials
- [caching](caching.md) - Cache upstream reads to cut outbound traffic
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Replacing clients in tests

## References

- [IHttpClientFactory with .NET](https://learn.microsoft.com/en-us/dotnet/core/extensions/httpclient-factory)
- [HTTP resilience](https://learn.microsoft.com/en-us/dotnet/core/resilience/http-resilience)
- [HttpClient guidelines](https://learn.microsoft.com/en-us/dotnet/fundamentals/networking/http/httpclient-guidelines)
- [Make HTTP requests in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/http-requests)
- [Polly documentation](https://www.pollydocs.org/)
