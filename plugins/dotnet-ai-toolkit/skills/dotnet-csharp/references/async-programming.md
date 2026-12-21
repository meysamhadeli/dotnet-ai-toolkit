| Field | Value |
| --- | --- |
| name | async-programming |
| description | Asynchronous programming in C# 14+ and .NET 10+: async/await mechanics, Task versus ValueTask, ConfigureAwait, cancellation tokens and TimeProvider timeouts, Task.WhenAll/WhenAny/WhenEach, Parallel.ForEachAsync and SemaphoreSlim throttling, Channels, IAsyncEnumerable, PeriodicTimer, BackgroundService, AsyncLocal, thread pool starvation, and testing with FakeTimeProvider. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.Hosting, Microsoft.Extensions.TimeProvider.Testing, System.Threading.Channels (in the shared framework), xunit |
| source | Microsoft Learn - asynchronous programming, TAP, Task.WhenEach, System.Threading.Lock, PeriodicTimer, Channels; Stephen Toub and Stephen Cleary writing on async internals and best practices; David Fowler async guidance; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Async Programming

## Overview

`async`/`await` lets a method give its thread back while it waits for I/O and resume later. The compiler rewrites each `async` method into a state machine; the method returns a `Task` (or `ValueTask`) that represents the rest of the work. The goal in a service is throughput and responsiveness: many requests share few threads because no thread sits blocked waiting on a database, socket, or file.

Async code has three recurring failure modes: **blocking** (`.Result`, `.Wait()`) that starves the thread pool, **losing control** (fire-and-forget, `async void`, ignored cancellation) that leaks work and hides exceptions, and **unbounded concurrency** (`Task.WhenAll` over a huge list) that overwhelms a downstream system. The rules below prevent all three.

### Benefits

✅ Threads are released during I/O, so one process serves many concurrent requests
✅ `CancellationToken` gives cooperative shutdown, timeouts, and client-disconnect handling
✅ `TimeProvider` makes delays, timeouts, and timers deterministic in tests
✅ Channels and `Parallel.ForEachAsync` give bounded, back-pressured concurrency
✅ `IAsyncEnumerable<T>` streams results without buffering whole result sets

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Method does I/O | `async Task<T>` returning method, token as the last parameter | Standard task-based pattern |
| Result usually available synchronously (cache hit) | `ValueTask<T>` | Avoids a `Task` allocation on the fast path |
| Everything else | `Task<T>` | Safe to await many times, store, and combine |
| Run N independent calls and need all results | `Task.WhenAll` over a small, known set | One await, concurrent calls |
| Run thousands of items with a limit | `Parallel.ForEachAsync` with `MaxDegreeOfParallelism` | Bounded concurrency, built-in cancellation |
| Timeout an operation you own | Linked `CancellationTokenSource` plus `CancelAfter` | The work actually stops |
| Stop waiting on an operation you do not own | `Task.WaitAsync(timeout, timeProvider, ct)` | Caller stops waiting, work continues |
| Producer and consumer at different speeds | `Channel.CreateBounded<T>` | Back pressure |
| Stream large result sets | `IAsyncEnumerable<T>` | Lazy, cancellable, low memory |
| Protect a critical section containing `await` | `SemaphoreSlim(1, 1)` | `lock` cannot span `await` |
| Fire-and-forget work | Channel plus hosted service | Observed exceptions, graceful shutdown |

## Async Fundamentals

### Task or ValueTask

Default to `Task<T>`. `ValueTask<T>` is for hot paths that frequently complete synchronously, such as cache hits or buffered reads, and where profiling shows the allocation matters.

```csharp
public sealed class ProductCache(IMemoryCache cache, IProductStore store)
{
    public ValueTask<Product?> GetAsync(long id, CancellationToken ct)
    {
        if (cache.TryGetValue(id, out Product? hit))
            return ValueTask.FromResult(hit);

        return new ValueTask<Product?>(LoadAsync(id, ct));
    }

    private async Task<Product?> LoadAsync(long id, CancellationToken ct)
    {
        var product = await store.FindAsync(id, ct);
        if (product is not null)
            cache.Set(id, product, TimeSpan.FromMinutes(5));
        return product;
    }
}
```

`ValueTask` contract, enforced by the CA2012 analyzer:

- Await it **once**. Never await it twice, never call `.Result` or `.GetAwaiter().GetResult()` before it completes.
- Do not store it in a field or hand it to multiple consumers. If you need that, call `.AsTask()` once and use the task.
- `Task.WhenAll` and `WhenAny` take `Task`, so convert with `.AsTask()` first.

### ConfigureAwait

| Where the code runs | Guidance |
| --- | --- |
| ASP.NET Core, worker services, console apps | No `SynchronizationContext` exists, so `ConfigureAwait(false)` changes nothing. Plain `await` is fine |
| Reusable library that may be called from WPF, WinForms, MAUI, or legacy ASP.NET | Use `ConfigureAwait(false)` on every await that does not need the caller context |
| UI event handlers | Plain `await` so the continuation returns to the UI thread |

.NET 8 added `ConfigureAwaitOptions`. `SuppressThrowing` awaits a task without rethrowing its exception, which is useful for cleanup after cancellation:

```csharp
// Wait for the worker to finish after cancelling it, ignoring its failure.
await cts.CancelAsync();
await workerTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
```

## Cancellation

Cancellation is cooperative. The caller owns the `CancellationTokenSource`; every callee accepts a `CancellationToken` and passes it along. In ASP.NET Core, endpoint handlers can take `CancellationToken` as a parameter; it is bound to `HttpContext.RequestAborted` and fires when the client disconnects.

### Timeouts that actually stop work

Link the caller's token with a timeout so either source cancels the operation. Distinguish a timeout from a real cancellation by checking the caller's token.

```csharp
public sealed class QuoteClient(IQuoteApi api, TimeProvider time)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public async Task<Quote> GetAsync(string symbol, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(Timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        try
        {
            return await api.GetQuoteAsync(symbol, linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Quote for {symbol} did not return within {Timeout.TotalSeconds:N0}s");
        }
    }
}

public interface IQuoteApi { Task<Quote> GetQuoteAsync(string symbol, CancellationToken ct); }
public sealed record Quote(string Symbol, decimal Price);
```

`CancellationTokenSource.CancelAfter(TimeSpan)` is the non-`TimeProvider` equivalent. Use the `TimeProvider` form in code you intend to test. Always dispose the source; a pending timer keeps it alive.

## Composing Tasks

### Task.WhenAll for a small, known set

Start all tasks first, then await once. Starting inside the `await` expression runs them sequentially.

```csharp
public async Task<Dashboard> LoadAsync(long customerId, CancellationToken ct)
{
    var profileTask = profiles.GetAsync(customerId, ct);
    var ordersTask = orders.GetRecentAsync(customerId, ct);
    var balanceTask = billing.GetBalanceAsync(customerId, ct);

    await Task.WhenAll(profileTask, ordersTask, balanceTask);

    return new Dashboard(await profileTask, await ordersTask, await balanceTask);
}
```

Awaiting an already completed task a second time is free and returns the stored result.

### Exceptions in WhenAll

`await Task.WhenAll(...)` throws only the **first** exception. The aggregate with every failure is on the combined task's `Exception` property.

```csharp
var all = Task.WhenAll(tasks);
try
{
    await all;
}
catch
{
    foreach (var failure in all.Exception?.InnerExceptions ?? [])
        logger.LogError(failure, "One of the parallel operations failed");
    throw;
}
```

If one task faults, `WhenAll` still waits for the others to finish. Pass a shared token and cancel it on first failure when the remaining work is pointless.

### Task.WhenEach (.NET 9+)

`Task.WhenEach` yields tasks in completion order. It replaces the old `while (tasks.Count > 0) { await WhenAny; tasks.Remove }` loop, which was O(n²).

```csharp
public async Task<IReadOnlyList<PriceResult>> FetchAsync(
    IReadOnlyList<string> symbols, CancellationToken ct)
{
    var tasks = symbols.Select(s => prices.GetAsync(s, ct)).ToList();   // materialize first
    var results = new List<PriceResult>(tasks.Count);

    await foreach (var finished in Task.WhenEach(tasks).WithCancellation(ct))
    {
        if (finished.IsCompletedSuccessfully)
            results.Add(finished.Result);
        else
            logger.LogWarning(finished.Exception, "Price lookup failed");
    }

    return results;
}
```

Each yielded task is already complete, so `.Result` here is safe. Faulted tasks are yielded, not thrown, so you choose how to handle them.

## Bounding Concurrency

Never start work for every item of a large collection at once. Limits protect the database, a rate-limited API, and your own memory.

### Parallel.ForEachAsync

```csharp
public async Task ReindexAsync(IReadOnlyList<long> ids, CancellationToken ct)
{
    var options = new ParallelOptions
    {
        MaxDegreeOfParallelism = 8,
        CancellationToken = ct
    };

    await Parallel.ForEachAsync(ids, options, async (id, token) =>
    {
        await using var scope = scopes.CreateAsyncScope();   // new scope per item
        var indexer = scope.ServiceProvider.GetRequiredService<IIndexer>();
        await indexer.IndexAsync(id, token);
    });
}
```

- The body receives its own token; use it, not `ct`.
- Create one DI scope per iteration. `DbContext` is not thread safe, so one context must not be shared across iterations.
- Without `MaxDegreeOfParallelism`, the default is the processor count, which is wrong for I/O-bound work that talks to a shared dependency.

### SemaphoreSlim throttling

```csharp
public sealed class ThrottledRunner(int maxConcurrency) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(maxConcurrency, maxConcurrency);

    public async Task<TResult[]> RunAsync<TItem, TResult>(
        IEnumerable<TItem> items, Func<TItem, CancellationToken, Task<TResult>> work, CancellationToken ct)
    {
        var tasks = items.Select(async item =>
        {
            await _gate.WaitAsync(ct);          // outside try: if it throws, nothing to release
            try { return await work(item, ct); }
            finally { _gate.Release(); }
        }).ToArray();

        return await Task.WhenAll(tasks);
    }

    public void Dispose() => _gate.Dispose();
}
```

This still creates one task object per item. For millions of items use `Parallel.ForEachAsync` or a channel with a fixed number of consumers.

## Channels (Producer and Consumer)

`System.Threading.Channels` is the in-process queue for async code. A bounded channel applies back pressure: when full, writers wait.

```csharp
using System.Threading.Channels;

public sealed class WorkQueue<T>(int capacity = 1_000)
{
    private readonly Channel<T> _channel = Channel.CreateBounded<T>(
        new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });

    public ValueTask EnqueueAsync(T item, CancellationToken ct = default) =>
        _channel.Writer.WriteAsync(item, ct);

    public bool TryEnqueue(T item) => _channel.Writer.TryWrite(item);   // caller decides what "full" means

    public IAsyncEnumerable<T> ReadAllAsync(CancellationToken ct = default) =>
        _channel.Reader.ReadAllAsync(ct);

    public void Complete() => _channel.Writer.TryComplete();
}
```

Multiple consumers read the same channel safely:

```csharp
public async Task RunConsumersAsync<T>(
    WorkQueue<T> queue, Func<T, CancellationToken, Task> handle, int consumers, CancellationToken ct)
{
    var workers = Enumerable.Range(0, consumers).Select(_ => Task.Run(async () =>
    {
        await foreach (var item in queue.ReadAllAsync(ct))
            await handle(item, ct);
    }, ct));

    await Task.WhenAll(workers);
}
```

Choose the `FullMode` deliberately: `Wait` for back pressure, `DropOldest` or `DropNewest` for lossy telemetry. `Channel.CreateUnbounded` is an unbounded memory commitment; use it only when producers are provably limited. A channel is in-memory: anything in it is lost on crash. Use an outbox when the work must not be lost.

## IAsyncEnumerable

`IAsyncEnumerable<T>` streams items as they become available. Put `[EnumeratorCancellation]` on the token parameter so `WithCancellation` flows into the iterator.

```csharp
using System.Runtime.CompilerServices;

public sealed class OrderExporter(DbContext db)
{
    public async IAsyncEnumerable<OrderDto> StreamAsync(
        DateOnly from,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var query = db.Set<OrderEntity>()
            .AsNoTracking()
            .Where(o => o.Total > 0)
            .OrderBy(o => o.Id)
            .Select(o => new OrderDto(o.Id, o.Number, o.Total))
            .AsAsyncEnumerable();

        await foreach (var order in query.WithCancellation(ct))
            yield return order;
    }
}

// Consumption
await foreach (var order in exporter.StreamAsync(from).WithCancellation(ct))
    await writer.WriteLineAsync($"{order.Id},{order.Number}");
```

ASP.NET Core minimal APIs return it directly and stream JSON as the sequence is produced:

```csharp
app.MapGet("/orders/export", (OrderExporter exporter, CancellationToken ct) =>
    exporter.StreamAsync(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)), ct));
```

Notes:

- The iterator runs lazily. Nothing executes until the first `MoveNextAsync`.
- Always `await foreach` (not `ToListAsync`) when the point is not buffering.
- Operators such as `Where`, `Select`, `Take`, and `ToListAsync` for `IAsyncEnumerable<T>` live in `System.Linq.AsyncEnumerable`; see [linq-syntax](linq-syntax.md).

## Background Work

### PeriodicTimer in a BackgroundService

`PeriodicTimer` never overlaps ticks: if one iteration takes longer than the period, the next tick fires right after, not concurrently. Pass `TimeProvider` so tests control time.

```csharp
public sealed class OutboxPoller(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<OutboxPoller> logger) : BackgroundService
{
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Period, time);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
                    await dispatcher.DispatchPendingAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Outbox dispatch failed; will retry on the next tick");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // normal shutdown
        }
    }
}
```

## Locks and Shared State

### AsyncLocal

`AsyncLocal<T>` carries ambient data (correlation ID, tenant) along the async flow. Values flow **down** into awaited calls and child tasks; changes made in a callee do **not** flow back to the caller.

```csharp
public static class AmbientTenant
{
    private static readonly AsyncLocal<string?> Current = new();

    public static string? Id
    {
        get => Current.Value;
        set => Current.Value = value;
    }
}
```

Prefer explicit parameters or DI (`IHttpContextAccessor`, scoped services) for anything the code needs to be correct. Use `AsyncLocal` for diagnostics and framework-style ambient context, and remember that captured contexts keep large objects alive.

## Blocking, Starvation, and Fire-and-Forget

### Fire-and-forget

`_ = DoSomethingAsync();` loses exceptions, ignores shutdown, and often outlives the scoped services (`DbContext`) it captured. Hand the work to a channel consumed by a hosted service (see Background Work), or to a message broker if it must be durable. If you truly need a detached task, observe it:

```csharp
public static class TaskExtensions
{
    public static void Forget(this Task task, ILogger logger) =>
        _ = task.ContinueWith(
            t => logger.LogError(t.Exception, "Background task faulted"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
```

## Testing

Use `FakeTimeProvider` from `Microsoft.Extensions.TimeProvider.Testing` so tests never sleep. Every time-based API above accepts a `TimeProvider`.

```csharp
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class AsyncTimeTests
{
    [Fact]
    public async Task Delay_completes_only_after_time_is_advanced()
    {
        var time = new FakeTimeProvider();

        var delay = Task.Delay(TimeSpan.FromSeconds(30), time);
        Assert.False(delay.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(delay.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(1));
        await delay;
    }

    [Fact]
    public async Task WaitAsync_times_out_when_the_task_never_completes()
    {
        var time = new FakeTimeProvider();
        var never = new TaskCompletionSource();

        var waiting = never.Task.WaitAsync(TimeSpan.FromSeconds(5), time);
        time.Advance(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<TimeoutException>(() => waiting);
    }

    [Fact]
    public async Task PeriodicTimer_ticks_when_the_period_elapses()
    {
        var time = new FakeTimeProvider();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), time);

        var tick = timer.WaitForNextTickAsync().AsTask();
        Assert.False(tick.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await tick);
    }
}
```

Test concurrency limits, `WhenAll` exceptions, channels, and `AsyncLocal` behavior:

```csharp
public sealed class ConcurrencyTests
{
    [Fact]
    public async Task ForEachAsync_never_exceeds_the_configured_parallelism()
    {
        var running = 0;
        var peak = 0;

        await Parallel.ForEachAsync(
            Enumerable.Range(0, 40),
            new ParallelOptions { MaxDegreeOfParallelism = 3 },
            async (_, token) =>
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref peak, now);
                await Task.Delay(5, token);
                Interlocked.Decrement(ref running);
            });

        Assert.InRange(peak, 1, 3);

        static void InterlockedMax(ref int target, int value)
        {
            int current;
            while (value > (current = Volatile.Read(ref target)))
                if (Interlocked.CompareExchange(ref target, value, current) == current) return;
        }
    }

    [Fact]
    public async Task WhenAll_exposes_every_failure_on_the_combined_task()
    {
        var all = Task.WhenAll(
            Task.FromException(new InvalidOperationException("a")),
            Task.FromException(new ArgumentException("b")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => all);   // only the first is thrown

        Assert.Equal(2, all.Exception!.InnerExceptions.Count);
    }

    [Fact]
    public async Task Bounded_channel_applies_back_pressure()
    {
        var queue = new WorkQueue<int>(capacity: 1);
        Assert.True(queue.TryEnqueue(1));
        Assert.False(queue.TryEnqueue(2));          // full

        var blocked = queue.EnqueueAsync(2).AsTask();
        Assert.False(blocked.IsCompleted);

        using var cts = new CancellationTokenSource();
        await using var e = queue.ReadAllAsync(cts.Token).GetAsyncEnumerator(cts.Token);
        Assert.True(await e.MoveNextAsync());
        Assert.Equal(1, e.Current);

        await blocked;                              // a slot opened
    }

    [Fact]
    public async Task AsyncLocal_changes_in_a_callee_do_not_reach_the_caller()
    {
        AmbientTenant.Id = null;

        static async Task SetInCalleeAsync()
        {
            AmbientTenant.Id = "tenant-1";
            await Task.Yield();
        }

        await SetInCalleeAsync();

        Assert.Null(AmbientTenant.Id);
    }
}
```

When a hosted service is under test, call `ExecuteAsync` through `StartAsync(ct)`, advance the `FakeTimeProvider`, and stop with `StopAsync`. Do not use `Task.Delay` or `Thread.Sleep` in tests to wait for background work.

## Critical Rules

1. Async all the way: once a call chain is async, every caller awaits. Never mix with `.Result` or `.Wait()`; blocking starves the pool and deadlocks in contexts.
2. Never use `async void` except for event handlers; exceptions escape to the synchronization context and crash the process.
3. Accept a `CancellationToken` as the last parameter of every async method that does I/O, and pass it to every call inside.
4. Dispose every `CancellationTokenSource` you create; linked and timer-backed sources hold resources.
5. Cap concurrency for any fan-out over an unbounded collection (`Parallel.ForEachAsync`, `SemaphoreSlim`, channels).
6. Await a `ValueTask` exactly once and never store it.
7. Do not hold a `lock` across an `await`; use `SemaphoreSlim`. Prefer the `Lock` type for synchronous critical sections.
8. Create a DI scope per unit of work in hosted services and parallel loops; singletons must not capture scoped services.
9. Treat `OperationCanceledException` from your own token as normal control flow, not as an error.
10. Inject `TimeProvider` and pass it to `Task.Delay`, `PeriodicTimer`, `WaitAsync`, and timeout sources so tests can control time.
11. Do not start fire-and-forget tasks in request code; use a queue and a hosted service, or a broker for durability.
12. Use `ConfigureAwait(false)` in reusable libraries; omit it in ASP.NET Core application code.

---

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: blocking on a task ties up a pool thread and can deadlock in contexts
var order = orderClient.GetAsync(id, ct).Result;

// ✅ CORRECT: await it
var order = await orderClient.GetAsync(id, ct);

// ❌ WRONG: async void cannot be awaited and its exceptions crash the process
public async void Process(Order order) => await handler.HandleAsync(order);

// ✅ CORRECT: return Task so callers can await and observe failures
public async Task ProcessAsync(Order order, CancellationToken ct) => await handler.HandleAsync(order, ct);

// ❌ WRONG: unbounded fan-out sends every item at once and overwhelms the dependency
await Task.WhenAll(ids.Select(id => api.GetAsync(id, ct)));   // 50,000 ids

// ✅ CORRECT: cap concurrency
await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct },
    async (id, token) => await api.GetAsync(id, token));

// ❌ WRONG: the token is accepted but never forwarded, so cancellation is ignored
public async Task<Order?> GetAsync(long id, CancellationToken ct) =>
    await db.Orders.FirstOrDefaultAsync(o => o.Id == id);

// ✅ CORRECT: forward the token to every async call
public async Task<Order?> GetAsync(long id, CancellationToken ct) =>
    await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);

// ❌ WRONG: blocking while holding a lock (and a lock cannot contain await)
lock (_gate) { _token = RefreshAsync().GetAwaiter().GetResult(); }

// ✅ CORRECT: async critical section with SemaphoreSlim
await _gate.WaitAsync(ct);
try { _token = await RefreshAsync(ct); }
finally { _gate.Release(); }

// ❌ WRONG: fire-and-forget captures a scoped DbContext and loses exceptions
_ = Task.Run(() => emailService.SendAsync(order));

// ✅ CORRECT: enqueue for a hosted service that creates its own scope
await queue.EnqueueAsync(new EmailJob(Guid.NewGuid(), order.Email, "Order confirmed"), ct);

// ❌ WRONG: ValueTask awaited twice; the second await is undefined behavior
ValueTask<Product?> pending = cache.GetAsync(id, ct);
var a = await pending;
var b = await pending;

// ✅ CORRECT: await once, or convert to Task when you need to share it
var shared = cache.GetAsync(id, ct).AsTask();
var a = await shared;
var b = await shared;

// ❌ WRONG: [EnumeratorCancellation] is missing, so WithCancellation never reaches the iterator
public async IAsyncEnumerable<Row> ReadAsync(CancellationToken ct) { /* ... */ yield break; }

// ✅ CORRECT: the attribute links the consumer's token to the parameter
public async IAsyncEnumerable<Row> ReadAsync([EnumeratorCancellation] CancellationToken ct = default) { /* ... */ yield break; }
```

---

## Agent Gotchas

1. Agents write `.Result` or `.GetAwaiter().GetResult()` "just in this one place", usually in constructors or DI factories. Move the work to an async initializer or a lazy async accessor.
2. Agents add `ConfigureAwait(false)` to every await in an ASP.NET Core app; it is noise there. Keep it for library code.
3. Agents omit the `CancellationToken` parameter or accept it and forget to forward it. Check every `await` in the method.
4. Agents use `Task.Delay` in tests to wait for background work, producing flaky tests. Use `FakeTimeProvider` and explicit completion signals.
5. Agents forget `[EnumeratorCancellation]` on async iterators, so `WithCancellation` is silently ignored.
6. Agents inject scoped services (`DbContext`) into a `BackgroundService` constructor; the container throws at startup or the instance leaks. Use `IServiceScopeFactory`.
7. Agents swallow `OperationCanceledException` in a general `catch (Exception)` and log it at `Error`. Exclude it with `when (ex is not OperationCanceledException)`.
8. Agents use the community `System.Linq.Async` package on .NET 10 together with the built-in async LINQ, causing ambiguous calls. Pick one.

## Knowledge Sources

Paraphrased from Microsoft Learn (async/await, TAP, what's new in .NET 9, Channels, `PeriodicTimer`, `FakeTimeProvider`), Stephen Toub (ConfigureAwait FAQ, `WaitAsync`), Stephen Cleary (blocking pitfalls, `AsyncLocal`), and David Fowler (ASP.NET Core diagnostic scenarios: thread pool starvation).

Not independently verified here: the exact `BackgroundServiceExceptionBehavior` shutdown behavior across all host versions, the `PeriodicTimer` plus `FakeTimeProvider` interplay on every runtime build, and whether `System.Linq.AsyncEnumerable` ships in the shared framework or as a package reference on your SDK; confirm against the version you install.

## Related Skills

- [linq-syntax](linq-syntax.md) - Async LINQ and deferred execution
- [exceptions](exceptions.md) - Cancellation handling, `AggregateException`, async disposal
- [nullable-reference-types](nullable-reference-types.md) - Nullability in async returns (`Task<T?>`)
- [records](records.md) - Immutable messages passed through channels
- [rest-http-client](../../dotnet-api/references/rest-http-client.md) - Timeouts and resilience for outbound calls
- [logging](../../dotnet-api/references/logging.md) - Logging inside background services
- [unit-testing](../../dotnet-testing/references/unit-testing.md) - xUnit conventions
- [event-driven-architecture](../../dotnet-software-architecture/references/event-driven-architecture.md) - Durable messaging instead of in-process fire-and-forget
