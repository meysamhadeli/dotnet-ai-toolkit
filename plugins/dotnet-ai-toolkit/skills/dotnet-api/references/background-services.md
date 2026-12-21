| Field | Value |
| --- | --- |
| name | background-services |
| description | Long-running work in ASP.NET Core and .NET 10+ hosts with BackgroundService and IHostedService: ExecuteAsync lifetime, graceful shutdown with HostOptions.ShutdownTimeout, sequential or concurrent start and stop, scoped dependencies through IServiceScopeFactory, periodic work with PeriodicTimer, and failure handling. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.Hosting, Microsoft.Extensions.Hosting.Abstractions, Microsoft.Extensions.DependencyInjection, Microsoft.Extensions.Logging |
| source | Microsoft Learn - Background tasks with hosted services, BackgroundService, HostOptions; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Background Services

## Overview

A hosted service runs inside the same process as the web app or worker and starts and stops with the host. Use `BackgroundService` for long-running loops such as queue consumers, outbox dispatchers, and scheduled jobs. Use a plain `IHostedService` only when you need explicit start and stop logic without a loop.

## Decision Guide

| Need | Use |
| --- | --- |
| Loop until shutdown (queue poll, outbox sweep) | `BackgroundService` overriding `ExecuteAsync` |
| Run something once at startup, then stop | `IHostedService.StartAsync` |
| Periodic work on a fixed interval | `BackgroundService` with `PeriodicTimer` |
| Work needs scoped services (DbContext, repositories) | `IServiceScopeFactory` per unit of work |
| Work must be durable across restarts | Outbox or message broker, not in-memory state |
| Heavy CPU work per item | Bounded channel plus fixed worker count |

## Quick Reference

| Concern | Syntax | Notes |
| --- | --- | --- |
| Register | `builder.Services.AddHostedService<OutboxDispatcher>();` | Singleton lifetime |
| Main loop | `protected override Task ExecuteAsync(CancellationToken stoppingToken)` | Runs for host lifetime |
| Shutdown timeout | `builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));` | Default 30s |
| Start concurrently | `HostOptions.ServicesStartConcurrently = true` | Default sequential |
| Stop concurrently | `HostOptions.ServicesStopConcurrently = true` | Default reverse, sequential |
| Scoped work | `IServiceScopeFactory.CreateAsyncScope()` | One scope per iteration |

## Minimal Example

```csharp
using Microsoft.Extensions.Hosting;

public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var outbox = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
                var published = await outbox.PublishPendingAsync(stoppingToken);
                logger.LogDebug("Published {Count} outbox messages", published);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox dispatch failed; retrying on next tick");
            }
        }
    }
}

// Program.cs
builder.Services.AddHostedService<OutboxDispatcher>();
```

Points to note:

- `WaitForNextTickAsync` throws `OperationCanceledException` on shutdown. The `when` filter keeps the loop from logging shutdown as an error.
- A new scope per iteration gives each run a fresh `DbContext`. Do not inject a scoped service into the singleton directly.
- Catching all exceptions keeps the loop alive. Log them with context so failures are visible.

## Scoped Dependencies

A `BackgroundService` is a singleton. Injecting a scoped service (such as `DbContext`) into its constructor creates a captive dependency and fails validation in Development.

```csharp
// ❌ WRONG: scoped DbContext injected into a singleton
public sealed class ReportWorker(AppDbContext db) : BackgroundService { }

// ✅ CORRECT: resolve per unit of work from a scope
public sealed class ReportWorker(IServiceScopeFactory scopes) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // use db
    }
}
```

## Graceful Shutdown

When the host stops, it cancels `stoppingToken` and waits up to `HostOptions.ShutdownTimeout` (default 30 seconds) for services to finish. Pass the token into every awaited call so work stops promptly.

```csharp
builder.Services.Configure<HostOptions>(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(20);
    options.ServicesStopConcurrently = false;   // stop in reverse registration order
});
```

Rules:

- Honor `stoppingToken` in loops and inside `await` calls.
- Finish or re-queue the current item before returning. Do not drop in-flight work silently.
- Keep shutdown work shorter than `ShutdownTimeout`; otherwise the host kills the process.

## Overriding StartAsync and StopAsync

When you override `StartAsync` or `StopAsync` on `IHostedService` or `BackgroundService`, call the base implementation.

```csharp
public sealed class CacheWarmer : BackgroundService
{
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // one-time setup before ExecuteAsync begins
        await base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // flush state before the loop stops
        await base.StopAsync(cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
}
```

Skipping `base.StartAsync` leaves the hosted service without the token and loop bootstrap that `BackgroundService` depends on.

## Concurrency and Startup Order

- Services start one after another in registration order by default. A slow start blocks later services. Set `ServicesStartConcurrently = true` when services are independent.
- Stop runs in reverse order by default, which lets later services drain before earlier dependencies close.
- `ExecuteAsync` runs without waiting for startup to finish. Do not assume an HTTP server is listening when the loop begins.

## Failure Behavior

- An unhandled exception in `ExecuteAsync` stops the service. In .NET 6 and later the host stops the whole application by default when a hosted service fails. Catch and log errors inside the loop unless the failure should stop the host.
- Use retry with backoff inside the loop, not a tight restart loop.
- Health checks can report unhealthy state from the service (see [observability](../../dotnet-devops/references/observability.md)).

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: ignores the cancellation token
protected override async Task ExecuteAsync(CancellationToken stoppingToken)
{
    while (true)
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        await ProcessAsync();
    }
}

// ✅ CORRECT: honors the token
protected override async Task ExecuteAsync(CancellationToken stoppingToken)
{
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
    while (await timer.WaitForNextTickAsync(stoppingToken))
    {
        await ProcessAsync(stoppingToken);
    }
}

// ❌ WRONG: Thread.Sleep or blocking in the loop
Thread.Sleep(5000);

// ✅ CORRECT: async delay or PeriodicTimer

// ❌ WRONG: Task.Run fire-and-forget inside ExecuteAsync
_ = Task.Run(() => DoWork());

// ✅ CORRECT: await the work, or use a bounded channel with a fixed set of workers

// ❌ WRONG: in-memory queue as the only record of work
private readonly Queue<Order> _pending = new();

// ✅ CORRECT: outbox table or broker so work survives restarts
```

## Agent Gotchas

1. Agents inject `DbContext` or other scoped services into a `BackgroundService` constructor.
2. Agents write `while (true)` loops that ignore `stoppingToken`.
3. Agents forget that `OperationCanceledException` on shutdown is expected and log it as an error.
4. Agents assume the default 30-second shutdown is enough for long batches.
5. Agents skip `base.StartAsync` or `base.StopAsync` when they override them.
6. Agents store pending work only in memory and lose it on restart.

## Prerequisites

- .NET 10+ SDK
- Hosted services run in the same process; for separate scaling, use a separate worker project

## Knowledge Sources

Paraphrased from Microsoft Learn: "Background tasks with hosted services in ASP.NET Core", "BackgroundService class", and "HostOptions". Default timeout and start and stop order are the documented defaults.

## Related Skills

- [dependency-injection](../../dotnet-csharp/references/dependency-injection.md) - Lifetimes and captive dependencies
- [async-programming](../../dotnet-csharp/references/async-programming.md) - Cancellation and async loops
- [logging](logging.md) - Logging failures with context
- [open-telemetry](open-telemetry.md) - Tracing background work
- [dotnet-devops](../../dotnet-devops/SKILL.md) - Deploying workers

## References

- [Microsoft Learn: Background tasks with hosted services](https://learn.microsoft.com/aspnet/core/fundamentals/host/hosted-services)
- [Microsoft Learn: BackgroundService class](https://learn.microsoft.com/dotnet/api/microsoft.extensions.hosting.backgroundservice)
