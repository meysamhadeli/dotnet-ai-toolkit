| Field | Value |
| --- | --- |
| name | microservice |
| description | Microservice architecture for .NET 10+: service boundaries from bounded contexts, database per service, synchronous versus asynchronous communication, YARP API gateway and BFF, service discovery, resilience with Microsoft.Extensions.Http.Resilience, sagas, transactional outbox, idempotent consumers, distributed tracing, contract versioning, contract tests, health checks, independent deployment, team topology, the distributed monolith smell, and strangler fig migration. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.Http.Resilience, Microsoft.Extensions.ServiceDiscovery, Yarp.ReverseProxy, Grpc.AspNetCore, Npgsql.EntityFrameworkCore.PostgreSQL, OpenTelemetry.Extensions.Hosting, AspNetCore.HealthChecks.NpgSql, Aspire.Hosting, PactNet |
| source | Microsoft Learn - .NET microservices architecture guide, HTTP resilience, YARP, health checks; Martin Fowler and James Lewis on microservices; Chris Richardson (microservices.io patterns); Sam Newman; Team Topologies; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Microservice

## Overview

A microservice is an independently deployable service that owns one bounded context and the data behind it. Other services never touch its database; they use its public API or react to the events it publishes. The point is not small code. The point is **independent change**: a team can build, test, deploy, scale, and fail one service without coordinating a release with anyone else.

That independence is paid for with a distributed system: partial failure, latency, eventual consistency, schema evolution across versions, and a much larger operational surface. Microservices are an organizational and scaling answer, not a code-quality answer. A tangled monolith split into services becomes a tangled network.

### Benefits

✅ Independent deployment: a change to one context ships without a release train
✅ Independent scaling: only the hot service gets more replicas
✅ Fault isolation: a failing recommendation service does not have to take checkout down
✅ Technology freedom per service where it pays off (storage engine, runtime)
✅ Team autonomy: ownership of one context fits a stream-aligned team
✅ Smaller blast radius for dependency upgrades

### What microservices are not for

| Not here | Why | Use instead |
| --- | --- | --- |
| A small team with one product and unclear boundaries | Wrong boundaries are expensive to fix across network and data | [monolith](monolith.md), then [modular-monolith](modular-monolith.md) |
| "Clean code" or "better structure" | Structure comes from design, not deployment units | [clean-architecture](clean-architecture.md), [vertical-slice-architecture](vertical-slice-architecture.md) |
| Strong cross-entity transactions everywhere | You lose ACID across services | One service or one database transaction boundary |
| Fixing slow code | A network hop is slower than a method call | Profile and fix the hot path |
| Sharing a database "for convenience" | It creates a distributed monolith | Database per service plus events or APIs |
| Reporting that joins every context | Cross-service joins do not exist | A read model, data warehouse, or API composition |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Boundary unclear or domain still being discovered | Modular monolith first | Moving a module line is cheap; moving a service line is not |
| Query needs data owned by another service, result needed now | Synchronous call (HTTP or gRPC) with deadline and resilience | Caller needs the answer to continue |
| Another service should react to something that happened | Integration event through a broker | Decouples in time and availability |
| Need to change local state and notify others atomically | Transactional outbox | Avoids the dual-write problem |
| Business process spans several services | Saga (orchestrated or choreographed) | No distributed ACID transaction available |
| Many UI screens need data from several services | BFF or gateway aggregation | One round trip for the client, client-specific shape |
| Single public entry point, routing, auth, rate limits | API gateway (YARP) | Keeps cross-cutting edge concerns out of services |
| Service calls another by name in dev and prod | Service discovery (`https+http://name`) | No hard-coded addresses |
| Downstream is flaky or slow | Timeout, retry with jitter, circuit breaker | Fail fast, recover, protect resources |
| Retry could duplicate a write | Idempotency key or idempotent consumer | At-least-once delivery is the norm |
| Consumers upgrade at different times | Additive contract changes, versioned events and APIs | Compatibility without lock-step releases |
| Two teams keep editing the same service | Re-draw the boundary or merge services | Ownership is the point |
| Migrating a legacy system gradually | Strangler fig behind a gateway | Replace slice by slice, keep the system running |

## Quick Reference

| Concern | Approach | Notes |
| --- | --- | --- |
| Service boundary | One bounded context per service | See [ddd](ddd.md) |
| Data | Private database per service | No shared schema, no cross-service joins |
| Sync communication | HTTP or gRPC | Always deadline plus resilience |
| Async communication | Events on a broker | Outbox for publish, inbox or idempotency for consume |
| Edge | YARP gateway or BFF | Auth, rate limiting, routing, aggregation |
| Discovery | `Microsoft.Extensions.ServiceDiscovery` | `https+http://service-name` addresses |
| Resilience | `AddStandardResilienceHandler()` | Rate limiter, total timeout, retry, breaker, attempt timeout |
| Consistency | Sagas and eventual consistency | Compensating actions, not rollbacks |
| Tracing | OpenTelemetry, W3C `traceparent` | Propagate through HTTP and message headers |
| Health | `/health/live`, `/health/ready` | Liveness cheap, readiness checks dependencies |
| Local run | Aspire AppHost | See [aspire](../../dotnet-devops/references/aspire.md) |
| Deploy | One container image, one pipeline per service | See [docker](../../dotnet-devops/references/docker.md), [kubernetes](../../dotnet-devops/references/kubernetes.md) |
| Contracts | Consumer-driven contract tests | Catch breaking changes before deploy |

## Structure

```
src/
├── ApiGateway/                     # YARP edge, one entry point
│   ├── Program.cs
│   └── appsettings.json            # Routes and clusters
├── Services/
│   ├── Orders/
│   │   ├── Orders.Api/             # Host, features, EF Core, outbox
│   │   │   ├── Features/{Feature}/v1/
│   │   │   ├── Domain/
│   │   │   ├── Data/               # DbContext, migrations
│   │   │   ├── Messaging/          # Consumers, outbox dispatcher
│   │   │   ├── Clients/            # Typed clients to other services
│   │   │   └── Dockerfile
│   │   ├── Orders.Contracts/       # Public events and DTOs (published package)
│   │   └── Orders.Tests/
│   └── Catalog/ ...                # Same shape, own database, own pipeline
├── ServiceDefaults/                # Shared hosting: OTel, health, resilience, discovery
└── AppHost/                        # Aspire orchestration for local development
tests/
└── Contracts/                      # Consumer pact tests and provider verification
```

Share only contracts and hosting defaults. Never share domain models, entities, or `DbContext` types between services.

## Templates

### Finding service boundaries

Start from business capabilities and bounded contexts, not from nouns in a database schema. A service boundary is right when a business change usually touches one service, and wrong when most changes ripple through several.

| Signal | Reading |
| --- | --- |
| The same word means different things to different teams ("Customer" in Sales vs Support) | Two contexts; two models; likely two services |
| One team owns the language, rules, and data | Strong candidate for one service |
| Entities must change together in one transaction | Keep them in the same service |
| Two services always deploy together | Probably one service |
| A service needs 5 calls to others to answer one query | Boundary is too fine, or data ownership is wrong |
| Data has a different consistency, scale, or compliance need | Reason to separate |

Draw a context map before coding: which context is upstream (publishes a model), which is downstream (conforms or translates), and where an anti-corruption layer is needed. See [ddd](ddd.md) for context mapping and aggregates.

Aggregates inside a service remain the unit of consistency. An aggregate must never span two services.

### Service host

A service is an ordinary ASP.NET Core host plus shared defaults. Put OpenTelemetry, health checks, service discovery, and the default resilience handler into one `ServiceDefaults` extension.

```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace ServiceDefaults;

public static class Extensions
{
    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddServiceDiscovery();

        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            http.AddStandardResilienceHandler();   // one resilience handler per client
            http.AddServiceDiscovery();            // resolve https+http://name
        });

        builder.Services.AddOpenTelemetry()
            .WithTracing(t => t
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSource("Orders.Messaging"))
            .WithMetrics(m => m
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation());

        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"]);

        return builder;
    }

    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = r => r.Tags.Contains("live")
        });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = r => r.Tags.Contains("ready")
        });
        return app;
    }
}
```

A service `Program.cs` composes it with its own database:

```csharp
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddDbContext<OrdersDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("ordersdb")));

builder.Services.AddHealthChecks()
    .AddDbContextCheck<OrdersDbContext>("orders-db", tags: ["ready"]);

builder.Services.AddSingleton(TimeProvider.System);

var app = builder.Build();

app.MapDefaultEndpoints();

app.MapGet("/api/v1/orders/{id:guid}",
    async Task<Results<Ok<OrderResponse>, NotFound>> (Guid id, OrdersDbContext db, CancellationToken ct) =>
    {
        var order = await db.Orders.AsNoTracking()
            .Where(o => o.Id == id)
            .Select(o => new OrderResponse(o.Id, o.CustomerId, o.Total, o.Status))
            .SingleOrDefaultAsync(ct);

        return order is null ? TypedResults.NotFound() : TypedResults.Ok(order);
    });

app.Run();

public sealed record OrderResponse(Guid Id, Guid CustomerId, decimal Total, string Status);
```

See [vertical-slice-architecture](vertical-slice-architecture.md) for organizing features inside the service and [cqrs](cqrs.md) for command and query separation.

### Database per service

Each service owns its storage engine, schema, and migrations. Other services get the data through an API or by keeping a **local read model** fed by events.

```csharp
// Catalog publishes; Orders keeps only what it needs to price and validate an order.
public sealed class ProductSnapshot
{
    public Guid ProductId { get; init; }
    public string Name { get; set; } = "";
    public decimal UnitPrice { get; set; }
    public bool IsAvailable { get; set; }
    public long SourceVersion { get; set; }   // ignore stale or out-of-order events
}

internal sealed class ProductPriceChangedConsumer(OrdersDbContext db)
{
    public async Task Handle(ProductPriceChanged e, CancellationToken ct)
    {
        var snapshot = await db.ProductSnapshots.FindAsync([e.ProductId], ct);
        if (snapshot is null)
        {
            db.ProductSnapshots.Add(new ProductSnapshot
            {
                ProductId = e.ProductId,
                Name = e.Name,
                UnitPrice = e.NewPrice,
                IsAvailable = true,
                SourceVersion = e.Version
            });
        }
        else if (e.Version > snapshot.SourceVersion)
        {
            snapshot.UnitPrice = e.NewPrice;
            snapshot.SourceVersion = e.Version;
        }

        await db.SaveChangesAsync(ct);
    }
}
```

Guidance:

- Copy **data you need to decide** (price, availability), not the whole foreign entity.
- Keep a version or timestamp so redelivered or reordered events do not move state backwards.
- Cross-service reporting belongs in a read model, a warehouse, or an API composition layer. Never grant one service credentials to another's database.
- Pick storage per service by need (PostgreSQL, MongoDB, event store) but do not diversify without a reason; each engine is another thing to operate.

### Synchronous communication with resilience

Synchronous calls are right when the caller cannot proceed without the answer. They couple availability: if Catalog is down, Orders' call fails. Treat every remote call as failing.

`Microsoft.Extensions.Http.Resilience` provides a standard pipeline. It chains, outermost to innermost, a rate limiter, a total request timeout, retry, a circuit breaker, and a per-attempt timeout. Documented defaults: total timeout 30 s, three retries with exponential backoff and jitter (2 s base delay), circuit breaker at 10 percent failure ratio with 100 minimum throughput over a 30 s sampling window and 5 s break, and a 10 s attempt timeout.

```csharp
using Microsoft.Extensions.Http.Resilience;
using Polly;

builder.Services
    .AddHttpClient<CatalogClient>(c => c.BaseAddress = new Uri("https+http://catalog"))
    .AddStandardResilienceHandler(options =>
    {
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(3);
        options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(10);
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30);
        options.Retry.MaxRetryAttempts = 2;

        // POST, PUT, PATCH, DELETE are not retried: a retry could duplicate the write.
        options.Retry.DisableForUnsafeHttpMethods();
    });
```

A typed client that maps resilience outcomes to domain results:

```csharp
using Polly.CircuitBreaker;
using Polly.Timeout;

public sealed class CatalogClient(HttpClient http, ILogger<CatalogClient> logger)
{
    public async Task<ProductDto?> GetProductAsync(Guid id, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"/api/v1/products/{id}", ct);

            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<ProductDto>(ct);
        }
        catch (TimeoutRejectedException ex)          // resilience timeout, NOT HttpRequestException
        {
            logger.LogWarning(ex, "Catalog timed out for product {ProductId}", id);
            throw new DependencyUnavailableException("catalog", ex);
        }
        catch (BrokenCircuitException ex)            // breaker open: fail fast
        {
            logger.LogWarning("Catalog circuit open for product {ProductId}", id);
            throw new DependencyUnavailableException("catalog", ex);
        }
    }
}

public sealed class DependencyUnavailableException(string dependency, Exception inner)
    : Exception($"Dependency '{dependency}' is unavailable", inner);
```

Notes that surprise people:

- The standard handler throws `TimeoutRejectedException` on its own timeouts. It is not an `HttpRequestException`, so `catch (HttpRequestException)` misses it. `HttpClient.Timeout` (default 100 s) fires a `TaskCanceledException` instead.
- After retries run out, the handler returns the last failed response rather than throwing; your code must check it (`EnsureSuccessStatusCode`).
- Use **one** resilience handler per client. Stacking `AddStandardResilienceHandler` with your own retry multiplies attempts. To customize, use `AddResilienceHandler` instead, or `RemoveAllResilienceHandlers()` first.
- Keep total timeout greater than the attempt timeout times attempts you accept, and give a downstream budget smaller than the caller's own deadline so timeouts nest correctly.
- Hedging (`AddStandardHedgingHandler`) sends parallel attempts to cut tail latency; use it only for idempotent reads against replicated endpoints.

Custom pipeline when the standard one does not fit:

```csharp
builder.Services.AddHttpClient<PricingClient>(c => c.BaseAddress = new Uri("https+http://pricing"))
    .AddResilienceHandler("pricing", pipeline =>
    {
        pipeline.AddTimeout(TimeSpan.FromSeconds(5));
        pipeline.AddRetry(new HttpRetryStrategyOptions
        {
            MaxRetryAttempts = 3,
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            Delay = TimeSpan.FromMilliseconds(200)
        });
        pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
        {
            SamplingDuration = TimeSpan.FromSeconds(20),
            FailureRatio = 0.5,
            MinimumThroughput = 20,
            BreakDuration = TimeSpan.FromSeconds(15)
        });
        pipeline.AddTimeout(TimeSpan.FromSeconds(2));   // innermost: per attempt
    });
```

### gRPC between services

gRPC suits internal, chatty, low-latency calls with a strict contract. Always set a deadline; use the UTC clock for it. Retries for gRPC are better configured through the gRPC service config (status-code based) than through the HTTP handler, because gRPC failures can arrive as trailers on an HTTP 200 response. See [grpc](../../dotnet-api/references/grpc.md).

```csharp
builder.Services
    .AddGrpcClient<Catalog.CatalogClient>(o => o.Address = new Uri("https+http://catalog"))
    .ConfigureChannel(o => o.ServiceConfig = new ServiceConfig
    {
        MethodConfigs =
        {
            new MethodConfig
            {
                Names = { MethodName.Default },
                RetryPolicy = new RetryPolicy
                {
                    MaxAttempts = 3,
                    InitialBackoff = TimeSpan.FromMilliseconds(100),
                    MaxBackoff = TimeSpan.FromSeconds(1),
                    BackoffMultiplier = 2,
                    RetryableStatusCodes = { StatusCode.Unavailable }
                }
            }
        }
    });

var reply = await client.GetProductAsync(
    new GetProductRequest { Id = id.ToString() },
    deadline: DateTime.UtcNow.AddSeconds(3),
    cancellationToken: ct);
```

For REST client conventions, see [rest-http-client](../../dotnet-api/references/rest-http-client.md).

### Asynchronous communication with events

Events publish facts that already happened (`OrderPlaced`, `PaymentCaptured`). Producers do not know who listens. Consumers react in their own time, so an outage downstream does not fail the producer.

```csharp
namespace Orders.Contracts.Events.V1;

public sealed record OrderPlaced(
    Guid EventId,
    Guid OrderId,
    Guid CustomerId,
    IReadOnlyList<OrderLine> Lines,
    decimal Total,
    DateTimeOffset OccurredAt);

public sealed record OrderLine(Guid ProductId, int Quantity, decimal UnitPrice);
```

Guidelines:

- Name events in the past tense; carry an `EventId` (for deduplication) and `OccurredAt`.
- Include enough data for consumers to act without calling back (event-carried state transfer), but not internal entity structure.
- Commands (`ReserveStock`) have one intended handler; events can have many. Do not disguise commands as events.
- Choose between choreography (services react to each other's events) and orchestration (one coordinator sends commands) deliberately; see the saga section.

See [event-driven-architecture](event-driven-architecture.md) for patterns, and the two outbox references for broker integration.

### Transactional outbox

Saving to the database and publishing to a broker are two operations on two systems. A crash between them loses or invents events. The outbox writes the event to a table in the **same transaction** as the state change; a dispatcher publishes it afterwards (at-least-once).

```csharp
public sealed class OutboxMessage
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public string Type { get; init; } = "";
    public string Payload { get; init; } = "";
    public DateTimeOffset OccurredAt { get; init; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public string? TraceParent { get; init; }   // keep the trace linked across the broker
}

public sealed class PlaceOrderHandler(OrdersDbContext db, TimeProvider clock)
{
    public async Task<Guid> Handle(PlaceOrderCommand cmd, CancellationToken ct)
    {
        var order = Order.Place(cmd.CustomerId, cmd.Lines, clock.GetUtcNow());
        db.Orders.Add(order);

        var evt = new OrderPlaced(Guid.CreateVersion7(), order.Id, order.CustomerId,
            [.. order.Lines.Select(l => new OrderLine(l.ProductId, l.Quantity, l.UnitPrice))],
            order.Total, clock.GetUtcNow());

        db.Outbox.Add(new OutboxMessage
        {
            Id = evt.EventId,
            Type = typeof(OrderPlaced).AssemblyQualifiedName!,
            Payload = JsonSerializer.Serialize(evt),
            OccurredAt = evt.OccurredAt,
            TraceParent = Activity.Current?.Id
        });

        await db.SaveChangesAsync(ct);   // one transaction: order + outbox row
        return order.Id;
    }
}
```

The dispatcher polls and publishes. `FOR UPDATE SKIP LOCKED` lets several replicas run it without double sending:

```csharp
public sealed class OutboxDispatcher(IServiceScopeFactory scopes, IMessageBus bus, ILogger<OutboxDispatcher> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await DispatchBatchAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Outbox dispatch failed; will retry");
            }
        }
    }

    private async Task DispatchBatchAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var batch = await db.Outbox
            .FromSqlRaw("""
                SELECT * FROM outbox
                WHERE processed_at IS NULL
                ORDER BY occurred_at
                LIMIT 50
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);

        foreach (var message in batch)
        {
            await bus.PublishAsync(message.Type, message.Payload, message.Id, ct);
            message.ProcessedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
```

Publish may succeed and the commit fail, so consumers will see duplicates. That is expected; consumers must be idempotent. Prefer a library that already implements this (Wolverine or MassTransit) over a hand-rolled version: see [wolverine-outbox-messaging](wolverine-outbox-messaging.md) and [masstransit-outbox-messaging](masstransit-outbox-messaging.md). Delete or archive processed rows on a schedule so the table does not grow without bound.

### Idempotent consumer (inbox)

Brokers deliver at least once. A consumer records the message ID and its effect in one transaction; a unique key makes the second delivery a no-op.

```csharp
public sealed class InboxMessage
{
    public Guid MessageId { get; init; }
    public string Consumer { get; init; } = "";
    public DateTimeOffset ReceivedAt { get; init; }
}

// Composite key (MessageId, Consumer) configured in OnModelCreating.
public sealed class IdempotentConsumer(OrdersDbContext db, TimeProvider clock)
{
    public async Task HandleOnce<T>(Guid messageId, Func<CancellationToken, Task> work, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        db.Inbox.Add(new InboxMessage
        {
            MessageId = messageId,
            Consumer = typeof(T).Name,
            ReceivedAt = clock.GetUtcNow()
        });

        try
        {
            await db.SaveChangesAsync(ct);   // unique violation here means already processed
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return;
        }

        await work(ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
```

For HTTP writes that clients may retry, accept an `Idempotency-Key` header and store the key plus the response in the same way.

### Sagas

A saga is a sequence of local transactions with **compensations**. There is no distributed rollback; you undo business effects with new business actions (`ReleaseStock`, `RefundPayment`).

| Style | How it works | Pick it when |
| --- | --- | --- |
| Choreography | Each service reacts to events and emits the next event | Few steps, few participants, simple flow |
| Orchestration | A coordinator keeps state and sends commands | Many steps, branching, timeouts, need visibility of the process state |

An orchestrated saga as an explicit, persisted state machine:

```csharp
public enum CheckoutStep { Started, StockReserved, PaymentCaptured, Completed, Compensating, Failed }

public sealed class CheckoutSaga
{
    public Guid OrderId { get; init; }
    public CheckoutStep Step { get; private set; } = CheckoutStep.Started;
    public DateTimeOffset? DeadlineAt { get; private set; }

    public ReserveStock Start(IReadOnlyList<OrderLine> lines, DateTimeOffset now)
    {
        DeadlineAt = now.AddMinutes(15);
        return new ReserveStock(OrderId, lines);
    }

    public IMessage? On(StockReserved _)
    {
        if (Step != CheckoutStep.Started) return null;   // duplicate or out of order
        Step = CheckoutStep.StockReserved;
        return new CapturePayment(OrderId);
    }

    public IMessage? On(PaymentCaptured _)
    {
        if (Step != CheckoutStep.StockReserved) return null;
        Step = CheckoutStep.Completed;
        return new ConfirmOrder(OrderId);
    }

    public IMessage? On(PaymentFailed _)
    {
        if (Step is CheckoutStep.Completed or CheckoutStep.Failed) return null;
        Step = CheckoutStep.Compensating;
        return new ReleaseStock(OrderId);   // compensation
    }

    public IMessage? On(StockReleased _)
    {
        Step = CheckoutStep.Failed;
        return new CancelOrder(OrderId);
    }
}
```

Rules for sagas: persist state with the outgoing messages in one transaction (outbox), make every step idempotent, guard transitions so duplicates are no-ops, add a timeout that triggers compensation, and keep a correlation ID equal to the business identifier. Wolverine sagas and MassTransit state machines implement this model for you; see the outbox references.

### API gateway with YARP

A gateway is the single public entry point. It terminates TLS, authenticates, rate limits, routes to clusters, and sometimes aggregates. Keep it thin: no business rules, no database. YARP is Microsoft's reverse proxy library that fits ASP.NET Core pipelines.

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddAuthentication().AddJwtBearer();
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("customer", p => p.RequireAuthenticatedUser().RequireClaim("scope", "orders.read"));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddFixedWindowLimiter("per-client", w =>
    {
        w.PermitLimit = 100;
        w.Window = TimeSpan.FromMinutes(1);
    });
});

builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .AddServiceDiscoveryDestinationResolver();   // resolve service names in cluster destinations

var app = builder.Build();

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapReverseProxy();
app.Run();
```

```json
{
  "ReverseProxy": {
    "Routes": {
      "orders": {
        "ClusterId": "orders",
        "AuthorizationPolicy": "customer",
        "RateLimiterPolicy": "per-client",
        "Match": { "Path": "/api/orders/{**catch-all}" },
        "Transforms": [ { "PathPattern": "/api/v1/orders/{**catch-all}" } ]
      },
      "catalog": {
        "ClusterId": "catalog",
        "AuthorizationPolicy": "anonymous",
        "Match": { "Path": "/api/products/{**catch-all}" }
      }
    },
    "Clusters": {
      "orders": {
        "HealthCheck": { "Active": { "Enabled": true, "Path": "/health/ready" } },
        "Destinations": { "d1": { "Address": "https+http://orders" } }
      },
      "catalog": {
        "Destinations": { "d1": { "Address": "https+http://catalog" } }
      }
    }
  }
}
```

Gateway guidance:

- Authenticate at the edge; pass a validated identity downstream (token forwarding or an internal token). Services still authorize; never trust "it came through the gateway" alone.
- Apply rate limits and request timeouts at the edge, and per-route policies by name.
- Do not let the gateway become a shared change point for every feature; keep routes in configuration and prefer one route per service area.
- YARP supports health checks, load balancing, session affinity, transforms, and timeouts. Service-discovery destination resolution is a separate package; check its current name and registration for your version.

### Backend for frontend (BFF)

A BFF is a gateway owned by one client team (web, mobile) that composes data in the shape that client needs. It reduces round trips and keeps client-specific logic out of services.

```csharp
app.MapGet("/bff/order-summary/{id:guid}",
    async Task<Results<Ok<OrderSummary>, NotFound>> (
        Guid id, OrdersClient orders, CatalogClient catalog, CancellationToken ct) =>
    {
        var order = await orders.GetOrderAsync(id, ct);
        if (order is null) return TypedResults.NotFound();

        // Fan out in parallel; each call already has timeouts and a breaker.
        var products = await Task.WhenAll(
            order.Lines.Select(l => catalog.GetProductAsync(l.ProductId, ct)));

        var lines = order.Lines.Zip(products, (l, p) =>
            new SummaryLine(l.ProductId, p?.Name ?? "Unavailable", l.Quantity, l.UnitPrice));

        return TypedResults.Ok(new OrderSummary(order.Id, order.Status, [.. lines]));
    });
```

Degrade gracefully: if Catalog is unavailable, return the order with placeholders instead of failing the whole screen. Avoid a chatty BFF; if it needs 8 calls, the boundary or the read model is wrong.

### Service discovery and local orchestration

Hard-coded addresses break the moment a service moves. `Microsoft.Extensions.ServiceDiscovery` resolves logical names (`https+http://catalog`) from configuration, DNS, Kubernetes, or the Aspire host. The `https+http` scheme means "prefer HTTPS, fall back to HTTP".

The Aspire AppHost declares the topology for local development and can emit deployment manifests:

```csharp
var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres");
var ordersDb = postgres.AddDatabase("ordersdb");
var catalogDb = postgres.AddDatabase("catalogdb");
var broker = builder.AddRabbitMQ("broker");

var catalog = builder.AddProject<Projects.Catalog_Api>("catalog")
    .WithReference(catalogDb).WithReference(broker)
    .WaitFor(catalogDb).WaitFor(broker);

var orders = builder.AddProject<Projects.Orders_Api>("orders")
    .WithReference(ordersDb).WithReference(broker).WithReference(catalog)
    .WaitFor(ordersDb).WaitFor(broker);

builder.AddProject<Projects.ApiGateway>("gateway")
    .WithExternalHttpEndpoints()
    .WithReference(orders).WithReference(catalog);

builder.Build().Run();
```

One Postgres server with several databases is fine in development. In production each service should have its own database and credentials so one service cannot read another's data. See [aspire](../../dotnet-devops/references/aspire.md) and [kubernetes](../../dotnet-devops/references/kubernetes.md).

### Distributed tracing across HTTP and messages

HTTP propagation of the W3C `traceparent` header is automatic with `AddHttpClientInstrumentation` and `AddAspNetCoreInstrumentation`. Message brokers need explicit propagation unless the library does it. Inject on publish, extract on consume, and start a consumer span linked to the producer.

```csharp
using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;

public static class MessagingTelemetry
{
    public static readonly ActivitySource Source = new("Orders.Messaging");

    public static void Inject(IDictionary<string, object?> headers)
    {
        Propagators.DefaultTextMapPropagator.Inject(
            new PropagationContext(Activity.Current?.Context ?? default, Baggage.Current),
            headers,
            static (h, key, value) => h[key] = value);
    }

    public static Activity? StartConsume(string messageType, IDictionary<string, object?> headers)
    {
        var parent = Propagators.DefaultTextMapPropagator.Extract(
            default, headers,
            static (h, key) => h.TryGetValue(key, out var v) && v is string s ? [s] : []);

        return Source.StartActivity($"{messageType} process", ActivityKind.Consumer,
            parent.ActivityContext);
    }
}
```

Also:

- Put a `service.name` on every service's resource so traces show distinct nodes.
- Log with the trace ID (the logging pipeline does this automatically when an `Activity` is current).
- Do not put PII in baggage; baggage flows to every downstream service.
- A saga or outbox hop breaks the trace unless you store and restore the trace parent (see `TraceParent` in the outbox row).

See [open-telemetry](../../dotnet-api/references/open-telemetry.md) for the instrumentation setup.

### Versioning contracts

Contracts (HTTP APIs, gRPC protos, events) are promises to consumers you do not control. Make changes in a compatible order.

| Change | Compatible | Notes |
| --- | --- | --- |
| Add an optional field | ✅ | Consumers must ignore unknown fields (tolerant reader) |
| Add a new endpoint or event type | ✅ | |
| Remove or rename a field | ❌ | Expand, migrate consumers, then contract |
| Change a field's type or meaning | ❌ | Create a new version |
| Make an optional field required | ❌ | |
| Change an event's semantics | ❌ | New event type or `V2` namespace |

Run old and new versions side by side until the last consumer has moved:

```csharp
namespace Orders.Contracts.Events.V1 { public sealed record OrderPlaced(Guid OrderId, decimal Total); }
namespace Orders.Contracts.Events.V2 { public sealed record OrderPlaced(Guid OrderId, decimal Total, string Currency); }

// During migration the producer publishes both; consumers move one at a time.
db.Outbox.Add(OutboxMessage.From(new V1.OrderPlaced(order.Id, order.Total)));
db.Outbox.Add(OutboxMessage.From(new V2.OrderPlaced(order.Id, order.Total, order.Currency)));
```

Publish contracts as a small versioned package or a schema registry. Deserialize with `System.Text.Json` defaults that ignore unknown properties (the default). Never delete a version before checking consumers.

### Health checks and graceful shutdown

Separate liveness from readiness. Liveness says "restart me if this fails" and must not call dependencies; otherwise a database blip restarts every replica. Readiness says "send me traffic" and checks what the instance needs.

```csharp
builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
    .AddNpgSql(builder.Configuration.GetConnectionString("ordersdb")!, name: "postgres", tags: ["ready"])
    .AddRabbitMQ(name: "broker", tags: ["ready"]);

builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
```

Run readiness probes against `/health/ready`, liveness against `/health/live`, and use a startup probe for slow starts. Stop consuming messages and finish in-flight work when `ApplicationStopping` fires. Health endpoints that expose detail should not be public.

### Independent deployment

A service is independent only if you can ship it alone.

- One repository path (or repo) and one pipeline per service; trigger on that path only.
- One container image per service, tagged with the commit SHA; no shared base logic beyond `ServiceDefaults`.
- Database migrations belong to the service and run as a separate step or job before the new version takes traffic.
- Use **expand and contract**: add the new column or field (expand), deploy code that writes both, migrate data, deploy code that reads the new one, then remove the old (contract). A deploy must never require another service to deploy at the same time.
- Feature flags decouple deploy from release; roll out by percentage and watch error budgets.
- Deploy in rolling or blue/green fashion with readiness probes so old and new versions overlap safely.

See [docker](../../dotnet-devops/references/docker.md) and [kubernetes](../../dotnet-devops/references/kubernetes.md).

### Team topology

Conway's law: the architecture mirrors the communication structure. Use it on purpose.

| Practice | Effect |
| --- | --- |
| One stream-aligned team owns a service end to end (code, data, on-call) | Fast decisions, clear accountability |
| A service has exactly one owning team | No "shared service" that nobody maintains |
| A platform team provides the paved road (pipelines, `ServiceDefaults`, observability) | Product teams do not reinvent operations |
| Service count is bounded by what the team can operate | Avoid more services than people who can carry the pager |
| API-first contracts reviewed with consumers | Cross-team changes become conversations, not incidents |

If three teams must agree on every change to one service, re-draw the boundary or the teams.

### The distributed monolith smell

A distributed monolith has the deployment cost of microservices and the coupling of a monolith. It is the most common failure mode.

| Symptom | Cause | Fix |
| --- | --- | --- |
| Services must be released together | Shared contract changes without compatibility | Additive changes, versioned contracts, expand and contract |
| Several services read one database | Shared schema | Database per service, events or API |
| A request fans through 5+ synchronous hops | Boundaries too fine, or orchestration by chained calls | Merge services, use events, or a read model |
| One service going down takes the system down | No timeouts, breakers, or fallbacks | Resilience and graceful degradation |
| A shared "common" library with domain types | Hidden coupling at build time | Share contracts only; duplicate internal models |
| Integration tests need all services running | No contract tests | Consumer-driven contracts plus per-service tests |
| One team edits many services per feature | Wrong cut | Re-cut along business capability |

### When not to use microservices

Prefer a monolith or modular monolith when:

- the team is small (a single team can keep one codebase healthy);
- the domain is new and boundaries move weekly;
- you lack automated CI/CD, centralized logs, traces, and an on-call practice;
- most features need strong transactions across entities;
- scale needs are uniform and modest;
- the problem is code organization or coupling, which modular structure solves without a network.

A well-structured modular monolith can carry most products far. Split a module out when a measured need appears: independent scaling, a team that needs its own release cadence, or a different compliance or runtime profile. See [monolith](monolith.md) and [modular-monolith](modular-monolith.md).

### Strangler fig migration

Replace a legacy system slice by slice behind a facade, never in a big-bang rewrite. The gateway routes migrated paths to new services and everything else to the legacy app. Specific routes need a lower `Order` (evaluated first) than the legacy catch-all.

```json
{
  "ReverseProxy": {
    "Routes": {
      "orders-new": {
        "Order": 1,
        "ClusterId": "orders-service",
        "Match": { "Path": "/api/orders/{**catch-all}" }
      },
      "legacy": {
        "Order": 1000,
        "ClusterId": "legacy-app",
        "Match": { "Path": "/{**catch-all}" }
      }
    },
    "Clusters": {
      "orders-service": { "Destinations": { "d1": { "Address": "https://orders.internal/" } } },
      "legacy-app": { "Destinations": { "d1": { "Address": "https://legacy.internal/" } } }
    }
  }
}
```

Steps: pick a slice with clear edges; put the facade in front; build the new service with its own database; add an **anti-corruption layer** that translates between legacy and new models; sync data (events, change data capture, or dual write behind a flag with reconciliation); shift traffic gradually (by route, then by percentage); delete the legacy code for that slice; repeat. Keep a rollback route until metrics prove the new slice.

## Testing

### Consumer-driven contract tests

Contract tests verify that a consumer's expectations match what the provider actually serves, without running both together. The consumer writes a pact; the provider verifies it in its own pipeline.

```csharp
using PactNet;
using PactNet.Matchers;

public sealed class CatalogClientContractTests
{
    [Fact]
    public async Task Get_product_matches_the_pact()
    {
        var pact = Pact.V4("orders", "catalog", new PactConfig { PactDir = "../../../../../pacts/" })
            .WithHttpInteractions();

        pact.UponReceiving("a request for an existing product")
            .Given("product 11111111-1111-1111-1111-111111111111 exists")
            .WithRequest(HttpMethod.Get, "/api/v1/products/11111111-1111-1111-1111-111111111111")
            .WillRespond()
            .WithStatus(HttpStatusCode.OK)
            .WithJsonBody(new
            {
                id = Match.Type("11111111-1111-1111-1111-111111111111"),
                name = Match.Type("Widget"),
                unitPrice = Match.Decimal(9.99m)
            });

        await pact.VerifyAsync(async ctx =>
        {
            var client = new CatalogClient(new HttpClient { BaseAddress = ctx.MockServerUri },
                NullLogger<CatalogClient>.Instance);

            var product = await client.GetProductAsync(
                Guid.Parse("11111111-1111-1111-1111-111111111111"), CancellationToken.None);

            Assert.NotNull(product);
        });
    }
}
```

Without a broker, a lighter alternative is a serialization snapshot test on the contract assembly: serialize each published event and compare to a stored JSON file, so any shape change fails a test and forces a conscious version decision.

```csharp
[Fact]
public void OrderPlaced_v1_shape_is_stable()
{
    var evt = new Orders.Contracts.Events.V1.OrderPlaced(
        Guid.Empty, Guid.Empty, Guid.Empty, [], 0m, DateTimeOffset.UnixEpoch);

    var json = JsonSerializer.Serialize(evt, new JsonSerializerOptions { WriteIndented = true });

    Assert.Equal(File.ReadAllText("Snapshots/OrderPlaced.v1.json"), json);
}
```

### Resilience behavior

Test the handler pipeline with a fake primary handler rather than a real network.

```csharp
public sealed class CatalogResilienceTests
{
    [Fact]
    public async Task Transient_503_is_retried_then_succeeds()
    {
        var calls = 0;
        var handler = new StubHandler(_ => ++calls < 3
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK)
              { Content = JsonContent.Create(new ProductDto(Guid.NewGuid(), "Widget", 9.99m)) });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient<CatalogClient>(c => c.BaseAddress = new Uri("http://catalog"))
            .ConfigurePrimaryHttpMessageHandler(() => handler)
            .AddStandardResilienceHandler(o => o.Retry.Delay = TimeSpan.Zero);

        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<CatalogClient>();

        var product = await client.GetProductAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.NotNull(product);
        Assert.Equal(3, calls);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(respond(request));
    }
}
```

### Outbox and idempotency

Run against a real PostgreSQL container so the transaction, unique constraint, and `SKIP LOCKED` behave as in production. See [integration-testing](../../dotnet-testing/references/integration-testing.md).

```csharp
[Fact]
public async Task Placing_an_order_writes_the_outbox_row_in_the_same_transaction()
{
    var id = await handler.Handle(new PlaceOrderCommand(customerId, lines), CancellationToken.None);

    await using var db = fixture.CreateDbContext();
    Assert.True(await db.Orders.AnyAsync(o => o.Id == id));
    Assert.Single(await db.Outbox.Where(m => m.Payload.Contains(id.ToString())).ToListAsync());
}

[Fact]
public async Task Duplicate_delivery_has_one_effect()
{
    var messageId = Guid.NewGuid();

    await consumer.HandleOnce<OrderPlaced>(messageId, ct => ReserveAsync(ct), CancellationToken.None);
    await consumer.HandleOnce<OrderPlaced>(messageId, ct => ReserveAsync(ct), CancellationToken.None);

    Assert.Equal(1, reservations);
}
```

Also cover:

- Each service with its own integration test suite against its own database.
- A small number of cross-service journeys; see [end-to-end-testing](../../dotnet-testing/references/end-to-end-testing.md).
- Failure injection (slow or failing downstream) in a staging environment to confirm timeouts, breakers, and fallbacks.

## Critical Rules

1. One bounded context per service; one owning team per service. Boundaries decide everything else.
2. Each service owns its database; no other service has credentials to it.
3. Every remote call has a deadline and a resilience policy, and the caller handles the failure outcome.
4. One resilience handler per client; do not stack retries, or attempts multiply.
5. Never retry unsafe methods (POST, PUT, PATCH, DELETE) without an idempotency key.
6. Publish events through a transactional outbox; never save and publish as two separate steps.
7. Make consumers idempotent; at-least-once delivery means duplicates will arrive.
8. Handle business processes that span services with sagas and compensations, not distributed transactions.
9. Change contracts compatibly (additive), version breaking changes, and run versions side by side.
10. Authenticate at the edge but also authorize inside services; the gateway is not a security boundary alone.
11. Propagate trace context through HTTP and message headers, and never place PII in baggage.
12. Separate liveness from readiness; liveness must not call dependencies.
13. A service must deploy alone; if it cannot, it is part of a distributed monolith.
14. Start with a modular monolith unless team size, scale, or release cadence demands otherwise.

---

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: two services share one database and schema; a schema change breaks both
builder.Services.AddDbContext<SharedDbContext>(o => o.UseNpgsql("Host=shared;Database=app"));

// ✅ CORRECT: each service owns its database and exposes data through an API or events
builder.Services.AddDbContext<OrdersDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("ordersdb")));

// ❌ WRONG: save and publish are separate; a crash between them loses the event
await db.SaveChangesAsync(ct);
await bus.PublishAsync(new OrderPlaced(order.Id), ct);

// ✅ CORRECT: the event is written to an outbox in the same transaction as the state change
db.Orders.Add(order);
db.Outbox.Add(OutboxMessage.From(new OrderPlaced(order.Id)));
await db.SaveChangesAsync(ct);

// ❌ WRONG: new HttpClient per call exhausts sockets and has no resilience or discovery
using var http = new HttpClient { BaseAddress = new Uri("http://10.0.0.12:8080") };
var product = await http.GetFromJsonAsync<ProductDto>($"/products/{id}");

// ✅ CORRECT: typed client from IHttpClientFactory, discovered by name, with resilience
builder.Services.AddHttpClient<CatalogClient>(c => c.BaseAddress = new Uri("https+http://catalog"))
    .AddStandardResilienceHandler();

// ❌ WRONG: retries stacked on top of the standard handler multiply attempts (3 x 3 = 9 calls)
builder.Services.AddHttpClient<CatalogClient>()
    .AddStandardResilienceHandler()
    .AddResilienceHandler("extra", p => p.AddRetry(new HttpRetryStrategyOptions { MaxRetryAttempts = 3 }));

// ✅ CORRECT: one pipeline; customize its options or define a single custom pipeline
builder.Services.AddHttpClient<CatalogClient>()
    .AddStandardResilienceHandler(o => o.Retry.MaxRetryAttempts = 2);

// ❌ WRONG: retrying a POST can create two orders when the first response was lost
builder.Services.AddHttpClient<PaymentsClient>().AddStandardResilienceHandler();
await payments.PostAsJsonAsync("/charges", charge, ct);

// ✅ CORRECT: disable unsafe-method retries and send an idempotency key the server honors
builder.Services.AddHttpClient<PaymentsClient>()
    .AddStandardResilienceHandler(o => o.Retry.DisableForUnsafeHttpMethods());
request.Headers.Add("Idempotency-Key", charge.Id.ToString());

// ❌ WRONG: HttpRequestException catch misses the resilience timeout, so the failure escapes
try { await client.GetAsync(url, ct); }
catch (HttpRequestException) { return Fallback(); }

// ✅ CORRECT: handle the resilience exceptions explicitly
try { await client.GetAsync(url, ct); }
catch (Exception ex) when (ex is TimeoutRejectedException or BrokenCircuitException or HttpRequestException)
{
    return Fallback();
}

// ❌ WRONG: consumer applies the effect on every delivery; redelivery double-charges
public async Task Handle(PaymentRequested e) => await gateway.ChargeAsync(e.OrderId, e.Amount);

// ✅ CORRECT: record the message ID with the effect; a duplicate is a no-op
await idempotent.HandleOnce<PaymentRequested>(e.EventId,
    ct => gateway.ChargeAsync(e.OrderId, e.Amount, idempotencyKey: e.EventId.ToString()), ct);

// ❌ WRONG: liveness probe checks the database; a DB blip restarts every replica at once
app.MapHealthChecks("/health/live");   // includes the Npgsql check

// ✅ CORRECT: liveness runs only self checks; readiness runs dependency checks
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") });

// ❌ WRONG: shared "Common" project with domain entities used by every service
public class Order : Orders.Common.BaseEntity { }   // referenced by Billing, Shipping, Catalog

// ✅ CORRECT: share only versioned contracts; each service keeps its own internal model
public sealed record OrderPlaced(Guid OrderId, decimal Total);   // in Orders.Contracts

// ❌ WRONG: breaking an event shape in place; consumers on the old version fail
public sealed record OrderPlaced(Guid OrderId, decimal Total, string Currency);   // field added as required, Total renamed

// ✅ CORRECT: additive change in a new version, published alongside the old until consumers move
namespace Orders.Contracts.Events.V2 { public sealed record OrderPlaced(Guid OrderId, decimal Total, string? Currency = null); }

// ❌ WRONG: gRPC call with no deadline hangs as long as the server does
var item = await catalogClient.GetItemAsync(new GetItemRequest { Id = id });

// ✅ CORRECT: bounded by a UTC deadline
var item = await catalogClient.GetItemAsync(new GetItemRequest { Id = id },
    deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: ct);
```

---

## Agent Gotchas

1. Agents default to splitting a system into many services on request; ask whether boundaries are proven, and suggest a modular monolith first.
2. Agents create a shared `Common` or `Shared.Domain` project with entities; share only contracts.
3. Agents give two services one connection string "to keep it simple".
4. Agents call `SaveChangesAsync` and then publish to the bus, producing the dual-write bug.
5. Agents add retries on non-idempotent POSTs, or add `AddStandardResilienceHandler` plus a Polly retry on top.
6. Agents catch `HttpRequestException` only and miss `TimeoutRejectedException` and `BrokenCircuitException`.
7. Agents forget `DateTime.UtcNow` for gRPC deadlines or omit deadlines entirely.
8. Agents hard-code `http://localhost:5001` addresses instead of logical service names.
9. Agents make a liveness probe depend on the database or broker.
10. Agents forget that gRPC retry policy lives in service config; the HTTP retry handler does not see `grpc-status` trailers.
11. Agents treat the gateway as the only security layer and remove authorization inside services.
12. Agents write consumers that are not idempotent and ignore message ordering and redelivery.
13. Agents introduce a distributed transaction (two-phase commit) instead of a saga with compensations.
14. Agents put business logic into the gateway or BFF, making it a hidden monolith.
15. Agents drop the trace context at the broker boundary, so traces end at the producer.
16. Agents rename or retype event fields in place; compatible evolution is additive.

## Prerequisites

- .NET 10+ SDK, C# 14++
- `Microsoft.Extensions.Http.Resilience` 10.x for `AddStandardResilienceHandler`, `AddResilienceHandler`, `AddStandardHedgingHandler`
- `Microsoft.Extensions.ServiceDiscovery` (and its YARP integration package for gateway destinations)
- `Yarp.ReverseProxy` for the gateway
- `Grpc.AspNetCore` and `Grpc.Net.ClientFactory` for gRPC services and clients
- `Npgsql.EntityFrameworkCore.PostgreSQL` and `AspNetCore.HealthChecks.NpgSql` for data and readiness
- A broker (RabbitMQ or Kafka) and a messaging library (Wolverine or MassTransit)
- `OpenTelemetry.Extensions.Hosting` and OTLP exporter for tracing
- `PactNet` for consumer-driven contract tests; Testcontainers for real dependencies
- Docker and Kubernetes or Aspire for orchestration

## Knowledge Sources

This skill paraphrases the following sources:

- Microsoft Learn, "Build resilient HTTP apps: key development patterns": standard resilience handler order and defaults, custom handlers, hedging, disabling retries for unsafe methods.
- Microsoft Learn and Dev Proxy docs on timeout behavior: `TimeoutRejectedException` versus `TaskCanceledException`, last response returned after retries.
- Microsoft Learn, YARP documentation: configuration from files and memory, transforms, timeouts, middleware.
- Microsoft Learn, ".NET Microservices: Architecture for containerized .NET applications": circuit breaker, resilient applications, health checks, API gateway patterns.
- Martin Fowler and James Lewis, "Microservices"; Martin Fowler, "MonolithFirst" and "StranglerFigApplication".
- Chris Richardson, microservices.io: database per service, saga, transactional outbox, API composition, idempotent consumer.
- Team Topologies (Skelton and Pais): stream-aligned and platform teams; Conway's law.
- Community writing on the distributed monolith anti-pattern and strangler fig migration with bounded contexts.

Not independently verified here: the exact YARP service-discovery resolver package name and `AddServiceDiscoveryDestinationResolver` signature, `PactNet` v5 fluent API member names, the `MethodConfig`/`RetryPolicy` gRPC service-config property names in your `Grpc.Net.Client` version, `AddRabbitMQ` health check overloads, and the validation rule that the circuit breaker sampling duration must be at least twice the attempt timeout. Confirm against the versions you install.

## Related Skills

- [monolith](monolith.md) - the single-deployable starting point
- [modular-monolith](modular-monolith.md) - draw module boundaries before splitting
- [ddd](ddd.md) - bounded contexts, context maps, aggregates
- [cqrs](cqrs.md) - command and query separation inside a service
- [vertical-slice-architecture](vertical-slice-architecture.md) - feature folders inside a service
- [clean-architecture](clean-architecture.md) - layering inside a service
- [event-driven-architecture](event-driven-architecture.md) - events, choreography, eventual consistency
- [wolverine-outbox-messaging](wolverine-outbox-messaging.md) - outbox, inbox, and sagas with Wolverine
- [masstransit-outbox-messaging](masstransit-outbox-messaging.md) - outbox and state machines with MassTransit
- [rest-http-client](../../dotnet-api/references/rest-http-client.md) - typed HTTP clients
- [grpc](../../dotnet-api/references/grpc.md) - gRPC services and clients
- [open-telemetry](../../dotnet-api/references/open-telemetry.md) - tracing, metrics, logs
- [aspire](../../dotnet-devops/references/aspire.md) - local orchestration and service discovery
- [docker](../../dotnet-devops/references/docker.md) - container images
- [kubernetes](../../dotnet-devops/references/kubernetes.md) - probes, rollout, scaling
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - real dependencies in tests

## References

- [Microsoft Learn: .NET microservices architecture guide](https://learn.microsoft.com/dotnet/architecture/microservices/)
- [Microsoft Learn: Build resilient HTTP apps](https://learn.microsoft.com/dotnet/core/resilience/http-resilience)
- [Microsoft Learn: YARP overview](https://learn.microsoft.com/aspnet/core/fundamentals/servers/yarp/yarp-overview)
- [Microsoft Learn: .NET service discovery](https://learn.microsoft.com/dotnet/core/extensions/service-discovery)
- [Microsoft Learn: Health checks in ASP.NET Core](https://learn.microsoft.com/aspnet/core/host-and-deploy/health-checks)
- [Microsoft Learn: Aspire overview](https://learn.microsoft.com/dotnet/aspire/get-started/aspire-overview)
- [Martin Fowler: Microservices](https://martinfowler.com/articles/microservices.html)
- [Martin Fowler: Strangler Fig Application](https://martinfowler.com/bliki/StranglerFigApplication.html)
- [microservices.io: Patterns](https://microservices.io/patterns/index.html)
- [Pact documentation](https://docs.pact.io/)
