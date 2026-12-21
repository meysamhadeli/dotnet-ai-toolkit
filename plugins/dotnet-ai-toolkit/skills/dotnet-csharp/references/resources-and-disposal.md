| Field | Value |
| --- | --- |
| name | resources-and-disposal |
| description | Resource management in C# 14+ and .NET 10+: IDisposable and IAsyncDisposable, using declarations, SafeHandle versus finalizers, disposal ownership in dependency injection, HttpClient lifetime with IHttpClientFactory, and retry and resilience for transient failures. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.DependencyInjection, Microsoft.Extensions.Http.Resilience, Polly.Core, xunit |
| source | Microsoft Learn - implementing Dispose and DisposeAsync, SafeHandle, dependency injection guidelines, IHttpClientFactory, resilience with Polly; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Resources and Disposal

## Overview

Anything that owns a handle, connection, buffer, or timer must be released deterministically, exactly once, by exactly one owner. The language provides `using` and `await using`. The DI container provides lifetime rules. Your job is to know who owns what.

## Decision Guide

| Situation | Use |
| --- | --- |
| Local disposable in one method | `using var x = ...;` |
| Async disposable | `await using var x = ...;` |
| Your class owns a disposable field | Implement `IDisposable` |
| Your class owns an unmanaged OS handle | Wrap in `SafeHandle` or use a framework `Safe*` type |
| Service injected into your constructor | Do not dispose it |
| Outbound HTTP | `IHttpClientFactory` typed client |
| Transient failure on an idempotent call | Resilience pipeline with backoff and jitter |

## Quick Reference

| Concern | Syntax | Notes |
| --- | --- | --- |
| Declaration form | `using var w = new Writer();` | Disposes at end of enclosing block |
| Async form | `await using var c = await OpenAsync();` | Awaits `DisposeAsync` |
| Scope for background work | `await using var scope = provider.CreateAsyncScope();` | Disposes scoped services |
| Safe handle | `SafeFileHandle` from `File.OpenHandle` | Released by the framework |
| Typed HTTP client | `AddHttpClient<T>()` | Factory manages handler lifetime |

## Dispose Basics

Implement `IDisposable` when your type owns a disposable member. `Dispose` must be safe to call more than once and must not throw.

```csharp
public sealed class ReportWriter : IDisposable
{
    private readonly StreamWriter _writer;
    private bool _disposed;

    public ReportWriter(string path) => _writer = new StreamWriter(path);

    public void WriteLine(string line)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _writer.WriteLine(line);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _writer.Dispose();
    }
}
```

Use the declaration form so disposal runs on normal exit and on exceptions:

```csharp
using var writer = new ReportWriter(path);
await using var connection = await factory.OpenAsync(ct);
```

For async cleanup, implement `IAsyncDisposable` and never block on it inside `Dispose`:

```csharp
public sealed class Pump : IAsyncDisposable
{
    private readonly Stream _stream;

    public Pump(Stream stream) => _stream = stream;

    public async ValueTask DisposeAsync() => await _stream.DisposeAsync();
}
```

## Unmanaged Handles: SafeHandle, Not Finalizers

A hand-written finalizer is rarely needed. Wrap OS handles in a `SafeHandle`; release logic is guaranteed and the type needs no finalizer.

```csharp
using Microsoft.Win32.SafeHandles;

public sealed class LogSegment : IDisposable
{
    private readonly SafeFileHandle _handle;
    private bool _disposed;

    public LogSegment(string path) =>
        _handle = File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.Read, FileOptions.Asynchronous);

    public async ValueTask AppendAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await RandomAccess.WriteAsync(_handle, data, offset, ct);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _handle.Dispose();
    }
}
```

Seal the type. Inheritable types with unmanaged state need the full dispose pattern with `protected virtual void Dispose(bool disposing)`, which is rarely worth writing by hand.

## Who Owns What in Dependency Injection

| Registration | Disposed by the container? |
| --- | --- |
| `AddScoped<T>()`, `AddTransient<T>()`, `AddSingleton<T>()` (container creates it) | Yes: at scope end (scoped, transient) or provider shutdown (singleton) |
| `AddSingleton<T>(factory)` (container invokes the factory) | Yes |
| `AddSingleton<T>(instance)` (you pass an existing instance) | No: you own it |
| Anything you create with `new` | No |
| Anything injected into your constructor | No: the container owns it |

Rules:

- Never call `Dispose` on an injected service.
- Do not capture a transient `IDisposable` in a singleton; it lives until shutdown.
- For background work, create a scope with `CreateAsyncScope()` and dispose it.
- Enable scope validation in development to catch a singleton that depends on a scoped service.

## HttpClient Lifetime

`new HttpClient()` per request exhausts sockets because each instance owns its own connection pool. Use `IHttpClientFactory` typed clients; the factory manages handler lifetime and DNS refresh.

```csharp
builder.Services.AddHttpClient<InventoryClient>(client =>
{
    client.BaseAddress = new Uri("https://inventory.internal/");
    client.Timeout = TimeSpan.FromSeconds(30);
})
.AddStandardResilienceHandler();

public sealed class InventoryClient(HttpClient http)
{
    public async Task<Stock?> GetAsync(string sku, CancellationToken ct) =>
        await http.GetFromJsonAsync<Stock>($"stock/{sku}", ct);
}

public sealed record Stock(string Sku, int Available);
```

Do not dispose a typed client's `HttpClient`; the factory owns it. Without the factory, keep one static `HttpClient` with `SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) }`. See [rest-http-client](../../dotnet-api/references/rest-http-client.md).

## Resilience and Retries

Retry only transient failures on operations that are safe to repeat. Use exponential backoff with jitter and a per-attempt timeout.

```csharp
using Polly;
using Polly.Retry;

var pipeline = new ResiliencePipelineBuilder()
    .AddRetry(new RetryStrategyOptions
    {
        MaxRetryAttempts = 3,
        Delay = TimeSpan.FromMilliseconds(200),
        BackoffType = DelayBackoffType.Exponential,
        UseJitter = true,
        ShouldHandle = new PredicateBuilder()
            .Handle<TimeoutException>()
            .Handle<IOException>()
    })
    .AddTimeout(TimeSpan.FromSeconds(5))
    .Build();

var value = await pipeline.ExecuteAsync(async token => await store.LoadAsync(id, token), ct);
```

Never retry validation errors, 4xx responses (except 408 and 429), or non-idempotent writes without an idempotency key. For HTTP, `AddStandardResilienceHandler` bundles these defaults; do not stack a second retry policy on top of it.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: a dependency you do not own is disposed by its consumer
public sealed class Reporter(IDbConnection connection) : IDisposable
{
    public void Dispose() => connection.Dispose();
}

// ✅ CORRECT: use it, never dispose it
public sealed class Reporter(IDbConnection connection) { }

// ❌ WRONG: new HttpClient per call leaks sockets and ignores DNS changes
using var http = new HttpClient();
var json = await http.GetStringAsync(url, ct);

// ✅ CORRECT: typed client from IHttpClientFactory
public sealed class CatalogClient(HttpClient http)
{
    public Task<string> GetAsync(string url, CancellationToken ct) => http.GetStringAsync(url, ct);
}

// ❌ WRONG: blocking on async disposal inside Dispose
public void Dispose() => _pump.DisposeAsync().AsTask().GetAwaiter().GetResult();

// ✅ CORRECT: implement IAsyncDisposable and use await using
public async ValueTask DisposeAsync() => await _pump.DisposeAsync();

// ❌ WRONG: retries everything, including bad input and non-idempotent writes
new ResiliencePipelineBuilder().AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 5 }).Build();

// ✅ CORRECT: transient failures only, with backoff and jitter (see pipeline above)

// ❌ WRONG: singleton holds a transient disposable for the app lifetime
services.AddTransient<IDbConnection, SqlConnection>();
services.AddSingleton<ReportService>();   // ReportService takes IDbConnection

// ✅ CORRECT: scope the consumer to match the resource's lifetime
services.AddTransient<IDbConnection, SqlConnection>();
services.AddScoped<ReportService>();
```

## Agent Gotchas

1. Agents dispose injected `DbContext`, `HttpClient`, or connections inside their own `Dispose`.
2. Agents register `AddSingleton(new Something())` and expect the container to dispose it; it will not.
3. Agents create `HttpClient` with `using` inside methods.
4. Agents add a Polly retry around `HttpClient` that already has the standard resilience handler, doubling attempts.
5. Agents write hand-written finalizers instead of `SafeHandle`.
6. Agents block on `DisposeAsync` with `GetAwaiter().GetResult()`.
7. Agents forget that a singleton captured scoped or transient disposables keeps them alive for the app lifetime.

## Prerequisites

- .NET 10+ SDK with C# 14++
- `Microsoft.Extensions.Http.Resilience` for `AddStandardResilienceHandler`

## Knowledge Sources

Paraphrased from Microsoft Learn: "Implement a Dispose method", "Dependency injection guidelines", "IHttpClientFactory", and "Resilience and transient-fault handling". Exact defaults of `AddStandardResilienceHandler` are not verified here; confirm against the version you install.

## Related Skills

- [exceptions](exceptions.md) - Error design and cancellation
- [dependency-injection](dependency-injection.md) - Lifetimes and captive dependencies
- [async-programming](async-programming.md) - Async disposal and cancellation
- [rest-http-client](../../dotnet-api/references/rest-http-client.md) - Typed clients and resilience in HTTP

## References

- [Microsoft Learn: Implement a Dispose method](https://learn.microsoft.com/dotnet/standard/garbage-collection/implementing-dispose)
- [Microsoft Learn: IHttpClientFactory](https://learn.microsoft.com/dotnet/core/extensions/httpclient-factory)
- [Microsoft Learn: Dependency injection guidelines](https://learn.microsoft.com/dotnet/core/extensions/dependency-injection-guidelines)
