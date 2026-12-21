| Field | Value |
| --- | --- |
| name | open-telemetry |
| description | Application-side OpenTelemetry for .NET 10+: SDK setup for traces, metrics and logs, ASP.NET Core, HttpClient, runtime, EF Core, Npgsql, gRPC and SqlClient instrumentation, OTLP export and environment variables, custom ActivitySource spans, W3C context propagation across message brokers, baggage, System.Diagnostics.Metrics instruments with IMeterFactory, semantic conventions, cardinality, sampling, exemplars, health checks, and tests with in-memory exporters. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | OpenTelemetry.Extensions.Hosting, OpenTelemetry.Exporter.OpenTelemetryProtocol, OpenTelemetry.Instrumentation.AspNetCore, OpenTelemetry.Instrumentation.Http, OpenTelemetry.Instrumentation.Runtime, OpenTelemetry.Instrumentation.EntityFrameworkCore, Npgsql.OpenTelemetry, OpenTelemetry.Instrumentation.GrpcNetClient, OpenTelemetry.Instrumentation.SqlClient, OpenTelemetry.Exporter.Prometheus.AspNetCore, OpenTelemetry.Exporter.InMemory, Microsoft.Extensions.Diagnostics.Testing |
| source | Microsoft Learn - .NET distributed tracing and metrics instrumentation; OpenTelemetry .NET documentation and repository READMEs; OpenTelemetry semantic conventions; community write-ups on trace propagation through message brokers; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# OpenTelemetry

## Overview

OpenTelemetry (OTel) is the vendor-neutral standard for emitting **traces**, **metrics**, and **logs** from a service. In .NET the instrumentation APIs are part of the runtime (`System.Diagnostics.ActivitySource` for spans, `System.Diagnostics.Metrics.Meter` for metrics, `ILogger` for logs). The OpenTelemetry SDK is the *collector of that data*: it listens to the sources you name, applies sampling and resource attributes, and exports through OTLP to a collector or backend.

This split matters. Your code depends only on BCL types. The SDK, exporters, and instrumentation packages are wired once at startup and can be changed without touching business code.

This file covers the **application side**: what the service emits and how. The collector, Tempo, Loki, Prometheus, and Grafana side is in [observability](../../dotnet-devops/references/observability.md). Logs have their own file: [logging](logging.md).

### Benefits

✅ One setup call gives distributed traces, RED metrics, runtime metrics, and correlated logs
✅ Instrumentation uses BCL types, so libraries and your code emit telemetry with no vendor dependency
✅ W3C `traceparent` propagation stitches HTTP, gRPC, and message-broker hops into one trace
✅ OTLP plus environment variables lets operations change endpoints and sampling without a rebuild
✅ Exemplars link a latency spike on a metric chart to a concrete trace
✅ In-memory exporters and `MetricCollector<T>` make telemetry testable

### What OpenTelemetry is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Durable who-changed-what history | Telemetry is sampled, dropped, and expires | [audit](audit.md) |
| Business reporting and analytics | Metrics are aggregated and low-cardinality | A data warehouse or reporting store |
| Per-user or per-entity metrics | High-cardinality tags explode storage | Span attributes or logs, queried by ID |
| Free-text diagnostics | Spans are not a log store | [logging](logging.md) |
| Running the collector, storage, dashboards | Backend concern | [observability](../../dotnet-devops/references/observability.md) |
| Health probes for orchestrators | Probes answer yes/no quickly | Health checks (section below) |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Inbound HTTP and gRPC server spans and metrics | `AddAspNetCoreInstrumentation()` | Covers Kestrel requests, including gRPC services |
| Outbound HTTP calls | `AddHttpClientInstrumentation()` | Creates client spans and injects `traceparent` |
| Outbound gRPC calls | `AddGrpcClientInstrumentation()` | Client spans for `Grpc.Net.Client` |
| PostgreSQL queries | `Npgsql.OpenTelemetry` (`AddNpgsql()`) | Driver-level spans with accurate durations |
| EF Core operations | `AddEntityFrameworkCoreInstrumentation()` | Pre-release package; use if the Npgsql spans are not enough |
| GC, thread pool, exceptions | `AddRuntimeInstrumentation()` | Runtime metrics from the runtime's own meters |
| Your own business operation | `ActivitySource.StartActivity` | A span with domain attributes |
| Count or time something | `Meter` from `IMeterFactory` | DI-friendly, testable, disposed by the factory |
| Message published or consumed | Producer and consumer spans plus inject/extract | Brokers do not carry context by default |
| Same trace for every request's logs | Nothing extra; `Activity.Current` supplies IDs | See [logging](logging.md) |
| Reduce trace volume | Head sampling (`ParentBased` + ratio) | Cheap, decided at the root |
| Keep all errors and slow traces | Tail sampling in the collector | Needs the complete trace, which a single process never has |
| Prometheus must pull metrics | `AddPrometheusExporter()` + scrape endpoint | Pull model; otherwise prefer OTLP push |
| Orchestrator needs liveness and readiness | `AddHealthChecks()` with tags | Different questions, different endpoints |
| Assert that a span or metric is emitted | In-memory exporter, `ActivityListener`, `MetricCollector<T>` | Fast tests without a backend |

## Quick Reference

| Concern | Package or type | Notes |
| --- | --- | --- |
| Host integration | `OpenTelemetry.Extensions.Hosting` | `services.AddOpenTelemetry()` |
| OTLP export | `OpenTelemetry.Exporter.OpenTelemetryProtocol` | `UseOtlpExporter()` for all signals, or `AddOtlpExporter()` per signal |
| Server spans and metrics | `OpenTelemetry.Instrumentation.AspNetCore` | `Filter`, `RecordException`, enrichment callbacks |
| Client spans | `OpenTelemetry.Instrumentation.Http` | `FilterHttpRequestMessage` |
| Runtime metrics | `OpenTelemetry.Instrumentation.Runtime` | GC, heap, thread pool, exceptions |
| PostgreSQL | `Npgsql.OpenTelemetry` | `AddNpgsql()`; `Npgsql` is the source and meter name |
| EF Core | `OpenTelemetry.Instrumentation.EntityFrameworkCore` | Pre-release; conventions still experimental |
| gRPC client | `OpenTelemetry.Instrumentation.GrpcNetClient` | `AddGrpcClientInstrumentation()` |
| SQL Server | `OpenTelemetry.Instrumentation.SqlClient` | SQL text off by default; keep it off |
| Prometheus | `OpenTelemetry.Exporter.Prometheus.AspNetCore` | Pre-release; `MapPrometheusScrapingEndpoint()` |
| Spans | `ActivitySource`, `Activity` | Register the source name with `AddSource` |
| Metrics | `Meter`, `Counter<T>`, `Histogram<T>`, `UpDownCounter<T>`, `ObservableGauge<T>` | Register the meter name with `AddMeter` |
| Propagation | `Propagators.DefaultTextMapPropagator` | `Inject` and `Extract` for brokers |
| Baggage | `OpenTelemetry.Baggage` | Propagates key-values to downstream services |
| Sampling | `ParentBasedSampler`, `TraceIdRatioBasedSampler` | `OTEL_TRACES_SAMPLER` env var as an alternative |
| Exemplars | `SetExemplarFilter(ExemplarFilterType.TraceBased)` | On the meter provider builder |
| Tests | `OpenTelemetry.Exporter.InMemory`, `MetricCollector<T>` | `MetricCollector` is in `Microsoft.Extensions.Diagnostics.Testing` |

## Structure

```
src/{Service}/
├── Common/
│   └── Telemetry/
│       ├── TelemetryExtensions.cs        # AddServiceTelemetry(): traces, metrics, logs, exporters
│       ├── TelemetryFilters.cs           # Paths excluded from tracing and metrics
│       └── TraceContext.cs               # Inject/Extract helpers for message headers
├── {Feature}/
│   ├── {Feature}Telemetry.cs             # ActivitySource and tag names for the feature
│   └── {Feature}Metrics.cs               # Meter, instruments, record methods (IMeterFactory)
├── Health/
│   └── HealthEndpoints.cs                # /health/live and /health/ready mapping
└── appsettings.json                      # Telemetry:TraceSampleRatio, OTLP settings via env
```

## Templates

### SDK setup

Configure all three signals once. `IHostApplicationBuilder` works for web apps and worker services alike.

```csharp
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Common.Telemetry;

public static class TelemetryExtensions
{
    public static TBuilder AddServiceTelemetry<TBuilder>(
        this TBuilder builder, string serviceName, params string[] extraSources)
        where TBuilder : IHostApplicationBuilder
    {
        var ratio = builder.Configuration.GetValue("Telemetry:TraceSampleRatio", 1.0);

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(
                    serviceName: serviceName,
                    serviceVersion: typeof(TBuilder).Assembly.GetName().Version?.ToString() ?? "0.0.0"))
            .WithTracing(tracing =>
            {
                tracing
                    .SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(ratio)))
                    .AddAspNetCoreInstrumentation(o =>
                    {
                        o.Filter = TelemetryFilters.ShouldTrace;
                        o.RecordException = true;
                    })
                    .AddHttpClientInstrumentation()
                    .AddGrpcClientInstrumentation()
                    .AddNpgsql()
                    .AddEntityFrameworkCoreInstrumentation();

                foreach (var source in extraSources)
                    tracing.AddSource(source);
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation()
                    .AddMeter("Npgsql")
                    .SetExemplarFilter(ExemplarFilterType.TraceBased);

                foreach (var meter in extraSources)
                    metrics.AddMeter(meter);
            })
            .WithLogging(
                configureBuilder: null,
                configureOptions: o =>
                {
                    o.IncludeScopes = true;
                    o.IncludeFormattedMessage = true;
                })
            .UseOtlpExporter();     // one call exports traces, metrics, and logs

        return builder;
    }
}
```

Notes:

- `AddSource` and `AddMeter` take **names**. A span or metric from a source nobody registered is silently dropped. This is the most common reason "my custom telemetry does not show up".
- `UseOtlpExporter()` configures all signals in one call. Do not mix it with `AddOtlpExporter()` on the same builder; the SDK rejects the combination at startup.
- The `ParentBasedSampler` honors the caller's sampling decision, so a trace is either complete across services or absent, never half sampled.
- `ConfigureResource` runs for every signal. Set the service name once here; deployment-specific attributes come from `OTEL_RESOURCE_ATTRIBUTES`.
- Use `AddSource` with a wildcard (`"Shop.*"`) when a service owns several sources.
- `WithLogging` registers the OpenTelemetry logging provider. Do not also call `builder.Logging.AddOpenTelemetry(...)` for the same pipeline, or entries may be exported twice (see [logging](logging.md) for the logging-only form).

Program.cs:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.AddServiceTelemetry("orders-api", OrdersTelemetry.SourceName);

var app = builder.Build();
app.MapHealthEndpoints();
app.Run();
```

### Configuration with environment variables

OTLP and resource settings belong in the environment so the same image runs in every environment.

| Variable | Example | Purpose |
| --- | --- | --- |
| `OTEL_SERVICE_NAME` | `orders-api` | Logical service name; shown in every backend |
| `OTEL_RESOURCE_ATTRIBUTES` | `service.namespace=shop,deployment.environment.name=prod,service.version=1.4.2` | Extra resource attributes, comma separated |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `http://otel-collector:4317` | Collector address; signal paths are appended for HTTP |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | `grpc` or `http/protobuf` | The .NET default is gRPC on port 4317; HTTP uses 4318 |
| `OTEL_EXPORTER_OTLP_HEADERS` | `authorization=<token>` | Backend auth; inject from a secret store |
| `OTEL_TRACES_SAMPLER` | `parentbased_traceidratio` | Sampler by name |
| `OTEL_TRACES_SAMPLER_ARG` | `0.1` | Ratio for ratio-based samplers |
| `OTEL_METRIC_EXPORT_INTERVAL` | `15000` | Metric export period in milliseconds |
| `OTEL_SDK_DISABLED` | `true` | Turns the SDK off (useful in some test environments) |

```yaml
# docker-compose fragment
environment:
  OTEL_SERVICE_NAME: orders-api
  OTEL_EXPORTER_OTLP_ENDPOINT: http://otel-collector:4317
  OTEL_RESOURCE_ATTRIBUTES: service.namespace=shop,deployment.environment.name=staging
  OTEL_TRACES_SAMPLER: parentbased_traceidratio
  OTEL_TRACES_SAMPLER_ARG: "0.25"
```

Rules of thumb: keep the endpoint and headers out of `appsettings.json`; never commit backend tokens; use TLS (`https://`) when the collector is not on a trusted local network.

### Filtering noisy endpoints

Health probes and scrape endpoints run every few seconds. Tracing them costs storage and buries real traffic.

```csharp
namespace Common.Telemetry;

public static class TelemetryFilters
{
    private static readonly string[] Ignored = ["/health", "/alive", "/ready", "/metrics", "/favicon.ico"];

    public static bool ShouldTrace(HttpContext context) =>
        !Ignored.Any(prefix => context.Request.Path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));
}
```

Returning `false` from `Filter` stops a span from being created for that request. For metrics, mark the endpoints themselves instead of filtering after the fact:

```csharp
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false })
   .DisableHttpMetrics()   // .NET 8+: omit the endpoint from http.server.* metrics
   .ShortCircuit();        // skip the rest of the middleware pipeline
```

Also filter outbound noise when needed (for example calls to the collector or a metadata endpoint):

```csharp
.AddHttpClientInstrumentation(o =>
    o.FilterHttpRequestMessage = request => request.RequestUri?.Host != "otel-collector");
```

### Custom spans with `ActivitySource`

Declare one `ActivitySource` per module and name it with the module's root namespace. It is a static, thread-safe singleton.

```csharp
using System.Diagnostics;

namespace Shop.Orders;

public static class OrdersTelemetry
{
    public const string SourceName = "Shop.Orders";

    public static readonly ActivitySource Source = new(SourceName, version: "1.0.0");
}
```

`StartActivity` returns `null` when no listener is subscribed or the span is sampled out. Always use `?.` and wrap the span in `using`.

```csharp
using System.Diagnostics;

namespace Shop.Orders.Features.PlacingOrder.V1;

internal sealed class PlaceOrderHandler(
    OrdersDbContext db,
    IPaymentGateway payments,
    OrderMetrics metrics,
    TimeProvider timeProvider)
{
    public async Task<long> Handle(PlaceOrder command, CancellationToken ct)
    {
        using var activity = OrdersTelemetry.Source.StartActivity("order.place");
        activity?.SetTag("order.channel", command.Channel);
        activity?.SetTag("order.line_count", command.Lines.Count);

        var started = Stopwatch.GetTimestamp();
        try
        {
            var order = Order.Create(command, timeProvider.GetUtcNow());
            db.Orders.Add(order);

            var payment = await payments.AuthorizeAsync(order.Total, ct);
            activity?.AddEvent(new ActivityEvent(
                "payment.authorized",
                tags: new ActivityTagsCollection { ["payment.provider"] = payment.Provider }));

            await db.SaveChangesAsync(ct);

            activity?.SetTag("order.id", order.Id);   // an ID is fine on a span; never on a metric
            metrics.OrderPlaced(command.Channel, Stopwatch.GetElapsedTime(started));
            return order.Id;
        }
        catch (OperationCanceledException)
        {
            throw;   // a client disconnect is not a failure
        }
        catch (Exception ex)
        {
            activity?.AddException(ex);                                  // .NET 9+: records exception.* event
            activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            metrics.OrderFailed(command.Channel, ex.GetType().Name);
            throw;
        }
    }
}
```

Span guidance:

- **Name**: low-cardinality verb phrase (`order.place`, `publish orders`). Never put IDs or SQL parameters in the name.
- **Attributes (tags)**: set what helps you filter and diagnose. High-cardinality values such as order IDs are acceptable on spans (they are stored per trace) but not as metric tags.
- **Events**: timestamped moments inside a span (`payment.authorized`, `cache.miss`). Use events for a few milestones, not a log line per loop iteration.
- **Status**: leave `Unset` on success. Set `Error` only for real failures. A server span for a handled 4xx is not an error.
- **Exceptions**: `Activity.AddException` (.NET 9 and later) adds an event with `exception.type`, `exception.message`, and `exception.stacktrace`. Prefer the exception *type* in the status description, since messages may contain personal data.
- **Kind**: `Internal` by default; use `Client`, `Server`, `Producer`, `Consumer` for boundary spans so backends draw them correctly.
- **Expensive attributes**: guard with `if (activity is { IsAllDataRequested: true })` so unsampled spans cost nothing.

Convenience helper for repeated try/catch patterns:

```csharp
public static class ActivityExtensions
{
    public static void RecordFailure(this Activity? activity, Exception exception)
    {
        if (activity is null) return;
        activity.AddException(exception);
        activity.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
    }
}
```

### Context propagation across HTTP and brokers

HTTP and gRPC clients inject the W3C `traceparent` (and `tracestate`, `baggage`) headers automatically when the instrumentation packages are registered. Message brokers do not: `Activity.Current` lives in `AsyncLocal` and stops at the process boundary. You must **inject** the context into message headers on publish and **extract** it on consume.

```csharp
using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;

namespace Common.Telemetry;

public static class TraceContext
{
    public static readonly ActivitySource Messaging = new("Shop.Messaging", "1.0.0");

    // Carrier is a plain string map; map it to RabbitMQ headers, Kafka headers, or Service Bus properties.
    public static void Inject(Activity? activity, IDictionary<string, string> headers)
    {
        var context = new PropagationContext(activity?.Context ?? Activity.Current?.Context ?? default, Baggage.Current);

        Propagators.DefaultTextMapPropagator.Inject(
            context, headers, static (carrier, key, value) => carrier[key] = value);
    }

    public static PropagationContext Extract(IReadOnlyDictionary<string, string> headers) =>
        Propagators.DefaultTextMapPropagator.Extract(
            default,
            headers,
            static (carrier, key) => carrier.TryGetValue(key, out var value) ? [value] : []);
}
```

Publisher:

```csharp
public async Task PublishAsync<T>(string topic, T message, CancellationToken ct)
{
    using var activity = TraceContext.Messaging.StartActivity($"publish {topic}", ActivityKind.Producer);
    activity?.SetTag("messaging.system", "rabbitmq");
    activity?.SetTag("messaging.destination.name", topic);
    activity?.SetTag("messaging.operation.type", "publish");

    var headers = new Dictionary<string, string>();
    TraceContext.Inject(activity, headers);

    await transport.SendAsync(topic, JsonSerializer.SerializeToUtf8Bytes(message), headers, ct);
}
```

Consumer:

```csharp
public async Task ConsumeAsync(string queue, IReadOnlyDictionary<string, string> headers, byte[] body, CancellationToken ct)
{
    var parent = TraceContext.Extract(headers);
    Baggage.Current = parent.Baggage;   // restore baggage for this logical operation

    using var activity = TraceContext.Messaging.StartActivity(
        $"process {queue}", ActivityKind.Consumer, parent.ActivityContext);
    activity?.SetTag("messaging.system", "rabbitmq");
    activity?.SetTag("messaging.destination.name", queue);
    activity?.SetTag("messaging.operation.type", "process");

    try
    {
        await handler.HandleAsync(body, ct);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        activity.RecordFailure(ex);
        throw;
    }
}
```

Points that decide whether the trace actually joins up:

- The consumer span is **parented** to the extracted `ActivityContext`. Without that argument it starts a new trace.
- Broker header value types differ: RabbitMQ and Kafka headers are `byte[]` (UTF-8 encode on inject, decode on extract), Azure Service Bus `ApplicationProperties` hold `object`. Adapt the carrier, not the propagator.
- For **batches** or messages processed long after they were sent, use a span **link** (`links: [new ActivityLink(parent.ActivityContext)]`) instead of a parent, so one batch span can reference many producers.
- With an **outbox**, the publish happens later in a dispatcher. Capture the `traceparent` when you write the outbox row and extract it in the dispatcher. Libraries such as Wolverine and MassTransit do this for you and ship their own `ActivitySource` names that you register with `AddSource`; see [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md) and [masstransit-outbox-messaging](../../dotnet-software-architecture/references/masstransit-outbox-messaging.md).
- Messaging span names follow `{operation} {destination}`: `publish orders`, `process orders`.

### Baggage

Baggage is a set of key-value pairs that travels with the trace to every downstream service (`baggage` header). Use it for a few low-risk, request-scoped values you want downstream code to read.

```csharp
Baggage.SetBaggage("tenant.id", tenantId);

// downstream
var tenant = Baggage.GetBaggage("tenant.id");
```

- Baggage is **not** automatically copied onto spans or metrics. Add it explicitly (a span processor or `SetTag`) if you want it queryable.
- Baggage is sent on every outbound HTTP call, including calls to third parties through an instrumented `HttpClient`. Never put secrets, personal data, or anything you would not email to a vendor in baggage.
- Keep it small; large baggage inflates every request header.

### Custom metrics

Create instruments from `IMeterFactory` so they are tied to the DI container, disposed with it, and isolated in tests.

```csharp
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Shop.Orders;

public sealed class OrderMetrics
{
    public const string MeterName = "Shop.Orders";

    private readonly Counter<long> _placed;
    private readonly Counter<long> _failed;
    private readonly Histogram<double> _duration;
    private readonly UpDownCounter<long> _inFlight;
    private int _pendingPayments;

    public OrderMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);

        _placed = meter.CreateCounter<long>(
            "shop.orders.placed", unit: "{order}", description: "Orders accepted");

        _failed = meter.CreateCounter<long>(
            "shop.orders.failed", unit: "{order}", description: "Orders that failed to be placed");

        _duration = meter.CreateHistogram<double>(
            "shop.orders.place.duration", unit: "s", description: "Time to place an order",
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.01, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5] });

        _inFlight = meter.CreateUpDownCounter<long>(
            "shop.orders.in_flight", unit: "{order}", description: "Orders currently being placed");

        meter.CreateObservableGauge(
            "shop.payments.pending", () => Volatile.Read(ref _pendingPayments),
            unit: "{payment}", description: "Payments awaiting capture");
    }

    public void OrderPlaced(string channel, TimeSpan elapsed)
    {
        var tags = new TagList { { "order.channel", channel } };
        _placed.Add(1, tags);
        _duration.Record(elapsed.TotalSeconds, tags);
    }

    public void OrderFailed(string channel, string errorType)
    {
        _failed.Add(1, new TagList { { "order.channel", channel }, { "error.type", errorType } });
    }

    public void SetPendingPayments(int count) => Volatile.Write(ref _pendingPayments, count);

    public IDisposable TrackInFlight()
    {
        _inFlight.Add(1);
        return new InFlightScope(_inFlight);
    }

    private sealed class InFlightScope(UpDownCounter<long> counter) : IDisposable
    {
        public void Dispose() => counter.Add(-1);
    }
}
```

```csharp
builder.Services.AddSingleton<OrderMetrics>();   // Meter is created from the injected IMeterFactory
```

Instrument choice:

| Instrument | Use for | Example |
| --- | --- | --- |
| `Counter<T>` | Values that only go up, recorded as increments | Orders placed, bytes sent |
| `UpDownCounter<T>` | Values that rise and fall, recorded as deltas | In-flight requests, items in a queue |
| `Histogram<T>` | Distributions: latency, payload size | Request duration |
| `ObservableGauge<T>` | A current value read on demand | Cache size, pending payments |
| `ObservableCounter<T>` / `ObservableUpDownCounter<T>` | An externally maintained total read on demand | Total processed by a library |

Naming and units:

- Lowercase dotted names: `shop.orders.placed`. Put the unit in the `unit` argument (`s`, `By`, `{order}`), not in the name. No `_total` suffix; Prometheus export adds suffixes when needed.
- Report durations in **seconds** as `double`. Tag names are lowercase dotted, reused with the same meaning everywhere.
- Pass up to three tags inline or use `TagList` to avoid allocations on hot paths.
- `InstrumentAdvice<T>` (System.Diagnostics.DiagnosticSource 9.0 and later) suggests histogram bucket boundaries that the SDK honors by default; a `View` can override them.

### Tag cardinality

Each unique combination of tag values creates a separate time series stored by the backend. A tag such as `customer.id` on a counter with a million customers produces a million series: memory grows, queries slow, and the bill rises.

| Tag | Verdict | Why |
| --- | --- | --- |
| `order.channel` (web, mobile, partner) | ✅ | Handful of values |
| `http.response.status_code` | ✅ | Bounded |
| `error.type` (exception type name) | ✅ | Bounded by your code |
| `http.route` (`/orders/{id}`) | ✅ | The template, not the path |
| `url.path` (`/orders/8841`) | ❌ on metrics | Unbounded |
| `user.id`, `order.id`, `email`, `trace.id` | ❌ on metrics | Unbounded or personal; put on spans or logs |
| Free-text error message | ❌ | Unbounded |

Enforce limits centrally with views when a library emits too many dimensions:

```csharp
.WithMetrics(metrics => metrics
    // Keep only the tags you want on this instrument.
    .AddView(
        instrumentName: "shop.orders.placed",
        metricStreamConfiguration: new MetricStreamConfiguration { TagKeys = ["order.channel"] })
    // Drop an instrument entirely.
    .AddView("some.noisy.instrument", MetricStreamConfiguration.Drop))
```

The SDK also caps the number of distinct streams per metric (the default limit is 2000). An overflow attribute appears when the cap is hit, which is a sign of a cardinality bug rather than a reason to raise the cap.

### Semantic conventions

Use the standard attribute names so dashboards and backends understand your data. Prefer an attribute from the convention over a custom one; add your own under a namespace you control (`shop.*`, `order.*`).

| Area | Common attributes |
| --- | --- |
| HTTP server and client | `http.request.method`, `http.response.status_code`, `http.route`, `url.path` (server), `server.address`, `error.type` |
| Database | `db.system.name`, `db.operation.name`, `db.collection.name`, `db.namespace` (avoid recording full SQL with values) |
| Messaging | `messaging.system`, `messaging.destination.name`, `messaging.operation.type`, `messaging.message.id` |
| RPC / gRPC | `rpc.system`, `rpc.service`, `rpc.method`, `rpc.grpc.status_code` |
| Resource | `service.name`, `service.namespace`, `service.version`, `service.instance.id`, `deployment.environment.name` |
| Errors | `error.type`; exception events carry `exception.type`, `exception.message`, `exception.stacktrace` |
| GenAI | `gen_ai.operation.name`, `gen_ai.request.model`, `gen_ai.response.model`, `gen_ai.usage.input_tokens`, `gen_ai.usage.output_tokens` |

Several conventions are still evolving (database and GenAI in particular). Pin package versions, read release notes before upgrading, and expect attribute renames. The `OTEL_SEMCONV_STABILITY_OPT_IN` environment variable controls which generation of names some instrumentations emit during migrations.

**GenAI**: when calling language models, the `Microsoft.Extensions.AI` chat client builder has a `UseOpenTelemetry()` step that emits spans and metrics with the `gen_ai.*` names above. Register its source name with `AddSource`. Treat prompt and completion content as sensitive: leave content capture off unless it is scrubbed.

### Sampling

| Where | How | Strengths | Limits |
| --- | --- | --- | --- |
| **Head** (in the SDK) | `ParentBasedSampler(new TraceIdRatioBasedSampler(0.1))` or `OTEL_TRACES_SAMPLER=parentbased_traceidratio` | Cheap; reduces cost at the source | Decides before the outcome is known; may drop the one failing trace |
| **Tail** (in the collector) | `tail_sampling` processor with policies for errors, latency, and a baseline ratio | Keeps all errors and slow traces | Needs the whole trace in one place; run a load-balancing tier keyed by trace ID |

```csharp
// Sample 10 percent of new traces, follow the parent's decision otherwise.
tracing.SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(0.10)));
```

- Always use `ParentBased` around the ratio sampler, otherwise a downstream service re-samples and breaks traces.
- Ratio sampling is deterministic from the trace ID, so every service reaches the same decision for the same trace.
- Do not try to do tail sampling inside the application. The service never sees the full trace. Configure it in the collector; see [observability](../../dotnet-devops/references/observability.md).
- Metrics are **not** sampled, so RED dashboards stay accurate even when traces are sampled. With sampling on, enable exemplars so metrics still link to the traces that were kept.

### Exemplars

An exemplar is a sample measurement stored with a metric point, carrying the `trace_id` and `span_id` active when it was recorded. In Grafana you can click a latency spike and jump to the trace.

```csharp
.WithMetrics(metrics => metrics
    .AddAspNetCoreInstrumentation()
    .SetExemplarFilter(ExemplarFilterType.TraceBased))   // only measurements inside a sampled span
```

No change to instrument code is needed; exemplars attach when a measurement is recorded inside a sampled `Activity`. The backend must support them (Prometheus needs exemplar storage enabled, Grafana needs the trace data source linked). Dropped tags (via views) are preserved on exemplars as filtered tags.

### Prometheus scrape endpoint or OTLP push

| Option | When | Trade-off |
| --- | --- | --- |
| **OTLP push** to a collector (default choice) | Containers and Kubernetes with a collector | One pipeline for all signals; collector exports to Prometheus remote write or the OTLP receiver |
| **Prometheus scrape** from the app | Existing Prometheus scraping, no collector | Pull model, an extra endpoint to secure; exporter package is pre-release |
| Both | Migration periods | Double storage if both reach the same Prometheus |

```csharp
// dotnet add package OpenTelemetry.Exporter.Prometheus.AspNetCore --prerelease
.WithMetrics(metrics => metrics
    .AddAspNetCoreInstrumentation()
    .AddPrometheusExporter());

app.MapPrometheusScrapingEndpoint()        // default path: /metrics
   .DisableHttpMetrics()
   .RequireHost("*:9464");                 // serve only on an internal port
```

The `/metrics` endpoint is unauthenticated by default. Bind it to an internal port or network policy rather than exposing it on the public listener.

### Health checks

Telemetry and health checks answer different questions. A health check is a fast yes/no for an orchestrator.

| Probe | Question | Checks | On failure |
| --- | --- | --- | --- |
| **Liveness** `/health/live` | Is the process wedged? | Nothing external; return healthy if the app responds | Restart the container |
| **Readiness** `/health/ready` | Can it serve traffic now? | Critical dependencies: database, broker, required downstream | Remove from the load balancer, do not restart |
| **Startup** (optional) | Has initialization finished? | Migrations, cache warm-up | Delay the other probes |

A liveness probe that checks the database turns a database outage into a restart storm. Keep liveness trivial.

```csharp
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Health;

public static class HealthEndpoints
{
    public static IServiceCollection AddServiceHealth(this IServiceCollection services, string connectionString)
    {
        services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
            .AddNpgSql(connectionString, name: "postgres", tags: ["ready"])           // AspNetCore.HealthChecks.NpgSql
            .AddDbContextCheck<OrdersDbContext>("orders-db", tags: ["ready"]);       // Diagnostics.HealthChecks.EntityFrameworkCore

        return services;
    }

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") })
            .DisableHttpMetrics()
            .ShortCircuit();

        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") })
            .DisableHttpMetrics()
            .ShortCircuit();

        return app;
    }
}
```

- Return a minimal body (`Healthy`, `Unhealthy`) on public endpoints. Detailed JSON with dependency names and exception messages helps attackers.
- Dependency checks must be cheap and time-bounded (set `timeout` on the check registration), otherwise slow probes cause cascading failures.
- Do not call health endpoints with an authenticated user in production; restrict by network or host instead (`RequireHost`).
- To publish health as a metric, add an `IHealthCheckPublisher` that records an `ObservableGauge` per check.

### Logs

Logs go through `ILogger` and the same OTLP exporter, correlated with the active trace. Setup, redaction, and sampling are in [logging](logging.md). The only telemetry-specific rule: start an `Activity` in background work (consumers, hosted services) so log entries carry a `TraceId`.

### Hosted services and background work

Background work has no incoming request, so create the root span yourself and give it a descriptive name.

```csharp
internal sealed class ReservationExpiryWorker(IServiceScopeFactory scopes, ILogger<ReservationExpiryWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            using var activity = OrdersTelemetry.Source.StartActivity("reservation.expire", ActivityKind.Internal);
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ExpireReservations>().RunAsync(stoppingToken);
        }
    }
}
```

When the work is long-lived, one root span per iteration keeps traces short and searchable. Do not wrap the entire `ExecuteAsync` loop in a single span.

## Testing

### Spans with the in-memory exporter

```csharp
using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

public sealed class PlaceOrderTelemetryTests
{
    [Fact]
    public async Task Placing_an_order_emits_a_span_with_expected_tags()
    {
        var exported = new List<Activity>();
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddSource(OrdersTelemetry.SourceName)
            .AddInMemoryExporter(exported)
            .Build();

        var handler = TestFactory.CreatePlaceOrderHandler();
        await handler.Handle(new PlaceOrder("web", [new OrderLine("sku-1", 2)]), CancellationToken.None);

        var span = Assert.Single(exported, a => a.OperationName == "order.place");
        Assert.Equal("web", span.GetTagItem("order.channel"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
    }

    [Fact]
    public async Task Failure_marks_the_span_as_error_and_records_the_exception()
    {
        var exported = new List<Activity>();
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddSource(OrdersTelemetry.SourceName)
            .AddInMemoryExporter(exported)
            .Build();

        var handler = TestFactory.CreatePlaceOrderHandler(paymentThrows: new InvalidOperationException("declined"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.Handle(new PlaceOrder("web", [new OrderLine("sku-1", 1)]), CancellationToken.None));

        var span = Assert.Single(exported);
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Contains(span.Events, e => e.Name == "exception");
    }
}
```

### A lightweight `ActivityListener`

When you only need to observe spans from one source and do not want the SDK package in a unit-test project:

```csharp
var captured = new List<Activity>();
using var listener = new ActivityListener
{
    ShouldListenTo = source => source.Name == OrdersTelemetry.SourceName,
    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    ActivityStopped = captured.Add
};
ActivitySource.AddActivityListener(listener);
```

Without a listener, `StartActivity` returns `null` and your tags are never set, which can make a test pass vacuously. Always attach a listener or provider in tests that assert on spans.

### Propagation round trip

```csharp
[Fact]
public void Consumer_span_joins_the_producer_trace()
{
    var exported = new List<Activity>();
    using var provider = Sdk.CreateTracerProviderBuilder()
        .AddSource(TraceContext.Messaging.Name)
        .AddInMemoryExporter(exported)
        .Build();

    var headers = new Dictionary<string, string>();
    using (var producer = TraceContext.Messaging.StartActivity("publish orders", ActivityKind.Producer))
        TraceContext.Inject(producer, headers);

    Assert.True(headers.ContainsKey("traceparent"));

    var parent = TraceContext.Extract(headers);
    using var consumer = TraceContext.Messaging.StartActivity("process orders", ActivityKind.Consumer, parent.ActivityContext);

    Assert.Equal(exported[0].TraceId, consumer!.TraceId);
    Assert.Equal(exported[0].SpanId, consumer.ParentSpanId);
}
```

### Metrics with `MetricCollector<T>`

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using System.Diagnostics.Metrics;

public sealed class OrderMetricsTests
{
    [Fact]
    public void OrderPlaced_increments_the_counter_with_the_channel_tag()
    {
        var services = new ServiceCollection()
            .AddMetrics()
            .AddSingleton<OrderMetrics>()
            .BuildServiceProvider();

        var metrics = services.GetRequiredService<OrderMetrics>();
        var collector = new MetricCollector<long>(
            services.GetRequiredService<IMeterFactory>(), OrderMetrics.MeterName, "shop.orders.placed");

        metrics.OrderPlaced("web", TimeSpan.FromMilliseconds(120));

        var measurement = Assert.Single(collector.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal("web", measurement.Tags["order.channel"]);
    }
}
```

One collector observes one instrument; create one per instrument you assert on. Using `IMeterFactory` per test provider keeps tests isolated, which a static `Meter` would not.

### Filter and health tests

```csharp
[Theory]
[InlineData("/health/live", false)]
[InlineData("/metrics", false)]
[InlineData("/api/v1/orders", true)]
public void ShouldTrace_skips_operational_endpoints(string path, bool expected)
{
    var context = new DefaultHttpContext { Request = { Path = path } };
    Assert.Equal(expected, TelemetryFilters.ShouldTrace(context));
}
```

For end-to-end checks, host the API in `WebApplicationFactory` and add the in-memory exporter with `services.ConfigureOpenTelemetryTracerProvider((_, b) => b.AddInMemoryExporter(exported))`. See [integration-testing](../../dotnet-testing/references/integration-testing.md).

## Critical Rules

1. Register every `ActivitySource` and `Meter` name with `AddSource` and `AddMeter`; unregistered telemetry is dropped silently.
2. Always `using var activity = source.StartActivity(...)` and access it with `?.`; it is `null` when unsampled or unlistened.
3. Use `ParentBasedSampler` for head sampling so distributed traces stay complete or absent; do tail sampling in the collector.
4. Propagate context across message brokers explicitly (inject on publish, extract on consume) and parent the consumer span to the extracted context.
5. Create meters from `IMeterFactory`; do not scatter `new Meter(...)` statics in DI code.
6. Keep metric tags low-cardinality and bounded. IDs, emails, and raw paths belong on spans or logs.
7. Set span status to `Error` only for genuine failures; do not mark handled 4xx or cancellations as errors.
8. Never put secrets, personal data, SQL parameter values, or tokens into attributes, events, or baggage.
9. Keep OTLP endpoints, headers, and sampler settings in environment variables, not committed files.
10. Exclude health and metrics endpoints from tracing and HTTP metrics.
11. Keep liveness probes dependency-free; put dependency checks in readiness only.
12. Report durations in seconds with units in the `unit` argument and follow semantic-convention names where they exist.
13. Do not expose `/metrics` or detailed health output on the public listener.
14. Telemetry is not an audit trail; write durable records through [audit](audit.md).

---

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: the source is never registered, so spans from it are discarded
tracing.AddAspNetCoreInstrumentation();   // OrdersTelemetry.Source produces nothing

// ✅ CORRECT: register the source name used by the ActivitySource
tracing.AddAspNetCoreInstrumentation().AddSource(OrdersTelemetry.SourceName);

// ❌ WRONG: activity is null when no listener or when sampled out, so this throws
var activity = Source.StartActivity("order.place");
activity.SetTag("order.id", id);

// ✅ CORRECT: null-conditional access and a using to stop the span
using var activity = Source.StartActivity("order.place");
activity?.SetTag("order.id", id);

// ❌ WRONG: unbounded tag on a metric creates one time series per customer
_placed.Add(1, new KeyValuePair<string, object?>("customer.id", customerId));

// ✅ CORRECT: bounded dimension on the metric, the ID goes on the span
_placed.Add(1, new KeyValuePair<string, object?>("order.channel", channel));
Activity.Current?.SetTag("customer.id", customerId);

// ❌ WRONG: a static Meter ignores DI lifetime and cannot be isolated per test
private static readonly Meter Meter = new("Shop.Orders");

// ✅ CORRECT: create the meter from the factory
public OrderMetrics(IMeterFactory factory) => _meter = factory.Create("Shop.Orders");

// ❌ WRONG: the consumer starts a fresh trace, so the broker hop breaks the trace
using var activity = source.StartActivity("process orders", ActivityKind.Consumer);

// ✅ CORRECT: extract the context from message headers and use it as parent
var parent = Propagators.DefaultTextMapPropagator.Extract(default, headers, GetHeader);
using var activity = source.StartActivity("process orders", ActivityKind.Consumer, parent.ActivityContext);

// ❌ WRONG: plain ratio sampler without ParentBased, each service re-rolls the dice
tracing.SetSampler(new TraceIdRatioBasedSampler(0.1));

// ✅ CORRECT: honor the upstream decision
tracing.SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(0.1)));

// ❌ WRONG: every probe becomes a trace and an http.server.request.duration sample
app.MapHealthChecks("/health");

// ✅ CORRECT: skip tracing in the filter, and exclude the endpoint from HTTP metrics
o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health");
app.MapHealthChecks("/health/live").DisableHttpMetrics();

// ❌ WRONG: liveness depends on the database, so a DB outage restarts every pod
app.MapHealthChecks("/health/live");   // runs all checks including Postgres

// ✅ CORRECT: liveness runs only checks tagged "live"
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") });

// ❌ WRONG: exception message and SQL values copied into span attributes leak personal data
activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
activity?.SetTag("db.statement", $"SELECT * FROM users WHERE email = '{email}'");

// ✅ CORRECT: type name as status text, parameterized and value-free operation names
activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
activity?.SetTag("db.operation.name", "SELECT");

// ❌ WRONG: UseOtlpExporter combined with a per-signal exporter fails at startup
builder.Services.AddOpenTelemetry().UseOtlpExporter().WithTracing(t => t.AddOtlpExporter());

// ✅ CORRECT: choose one style per builder
builder.Services.AddOpenTelemetry().UseOtlpExporter();

// ❌ WRONG: duration reported in milliseconds as an int with the unit baked into the name
meter.CreateHistogram<int>("order_duration_ms");

// ✅ CORRECT: seconds as double, unit declared separately
meter.CreateHistogram<double>("shop.orders.place.duration", unit: "s");
```

---

## Agent Gotchas

1. Agents install instrumentation packages but forget `AddSource` and `AddMeter` for custom telemetry, so nothing appears.
2. Agents call `StartActivity` and dereference the result without `?.`, or forget `using`, leaving spans open and parented incorrectly.
3. Agents put IDs, emails, or URLs with IDs in metric tags, causing cardinality explosions.
4. Agents mix `UseOtlpExporter()` with `AddOtlpExporter()` on one builder.
5. Agents assume brokers propagate `traceparent` automatically and skip inject/extract, or extract but do not pass the parent context to `StartActivity`.
6. Agents set the endpoint in code with a path-less URL for HTTP/protobuf; with the HTTP protocol the signal path (`/v1/traces`) is needed when set in code, while the environment variable appends it. Prefer the environment variables.
7. Agents implement tail sampling inside the application; it belongs in the collector.
8. Agents use `Counter` for values that go down, or `ObservableGauge` for events, and read the wrong shape on dashboards.
9. Agents add `static Meter` fields and then cannot test them; use `IMeterFactory` and `MetricCollector<T>`.
10. Agents mark every non-2xx or every exception (including `OperationCanceledException`) as span `Error`.
11. Agents make the liveness endpoint check the database or message broker.
12. Agents expose `/metrics` and `/health` with detailed output on the public port and leave them in the trace stream.
13. Agents add `EnableSensitiveDataLogging`-style options or SQL text recording to production instrumentation.
14. Agents record the OTLP token or connection details in `appsettings.json` instead of secrets or environment variables.
15. Agents upgrade pre-release instrumentation packages (EF Core, Prometheus exporter) without reading release notes, and attribute names change.

## Prerequisites

- .NET 10+ SDK
- `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Exporter.OpenTelemetryProtocol`, and the instrumentation packages you use (EF Core, Prometheus exporter and others are pre-release; add `--prerelease` and pin versions)
- `Npgsql.OpenTelemetry` for PostgreSQL driver spans
- `AspNetCore.HealthChecks.NpgSql` and `Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore` for the readiness checks shown
- Test projects: `OpenTelemetry.Exporter.InMemory`, `Microsoft.Extensions.Diagnostics.Testing`
- An OTLP endpoint, usually an OpenTelemetry Collector; see [observability](../../dotnet-devops/references/observability.md)

## Knowledge Sources

This skill paraphrases the following sources:

- Microsoft Learn, ".NET distributed tracing instrumentation walkthroughs": `ActivitySource`, `Activity`, tags, events, status, kind.
- Microsoft Learn, "Creating metrics" and metrics instrumentation: `Meter`, `IMeterFactory`, instrument types, tag guidance and cardinality, `InstrumentAdvice`, `MetricCollector<T>` testing.
- OpenTelemetry .NET documentation: exemplars (`SetExemplarFilter(ExemplarFilterType.TraceBased)`), samplers, resource configuration.
- OpenTelemetry .NET repository READMEs: Prometheus AspNetCore exporter (`MapPrometheusScrapingEndpoint`, `UseOpenTelemetryPrometheusScrapingEndpoint`), SqlClient and EF Core instrumentation stability notes.
- OpenTelemetry sampling documentation: `ParentBasedSampler`, `TraceIdRatioBasedSampler`, `OTEL_TRACES_SAMPLER` values.
- Community articles on propagating trace context through RabbitMQ, Kafka, and Azure Service Bus with `Propagators.DefaultTextMapPropagator`, including the producer/consumer span kinds and parenting rule.
- OpenTelemetry semantic conventions: HTTP, database, messaging, RPC, resource, and GenAI attribute names.

Not independently verified here: exact option names on pre-release instrumentation packages (EF Core, SqlClient, Prometheus exporter) in the latest versions; resolution order when both `OTEL_SERVICE_NAME` and `AddService` are set; the default per-metric stream cap of 2000 and its overflow behavior; whether `MapPrometheusScrapingEndpoint()` returns a builder that accepts `RequireHost` in every version; `AddNpgsql()` registering the Npgsql meter (the explicit `AddMeter("Npgsql")` is used above); built-in source names of messaging libraries; the `Microsoft.Extensions.AI` `UseOpenTelemetry()` option names; and the `WithLogging(configureBuilder, configureOptions)` parameter names. Confirm against the versions you install.

## Related Skills

- [logging](logging.md) - Structured logs, redaction, and OTLP log export
- [audit](audit.md) - Durable audit records, separate from telemetry
- [grpc](grpc.md) - gRPC services and clients that these spans instrument
- [mediatr](mediatr.md) - Pipeline behaviors where per-request spans can live
- [ef-core-postgres](ef-core-postgres.md) - Database access instrumented by Npgsql and EF Core packages
- [observability](../../dotnet-devops/references/observability.md) - Collector, Tempo, Loki, Prometheus, Grafana
- [aspire](../../dotnet-devops/references/aspire.md) - Service defaults that wire OpenTelemetry for local orchestration
- [event-driven-architecture](../../dotnet-software-architecture/references/event-driven-architecture.md) - Messaging patterns that need propagation
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Hosting the API in tests

## References

- [Microsoft Learn: .NET distributed tracing](https://learn.microsoft.com/dotnet/core/diagnostics/distributed-tracing)
- [Microsoft Learn: Add distributed tracing instrumentation](https://learn.microsoft.com/dotnet/core/diagnostics/distributed-tracing-instrumentation-walkthroughs)
- [Microsoft Learn: Creating metrics](https://learn.microsoft.com/dotnet/core/diagnostics/metrics-instrumentation)
- [Microsoft Learn: Health checks in ASP.NET Core](https://learn.microsoft.com/aspnet/core/host-and-deploy/health-checks)
- [OpenTelemetry .NET documentation](https://opentelemetry.io/docs/languages/dotnet/)
- [OpenTelemetry .NET: Using exemplars](https://opentelemetry.io/docs/languages/dotnet/metrics/exemplars/)
- [OpenTelemetry environment variable specification](https://opentelemetry.io/docs/specs/otel/configuration/sdk-environment-variables/)
- [OpenTelemetry semantic conventions](https://opentelemetry.io/docs/specs/semconv/)
- [OpenTelemetry .NET repository](https://github.com/open-telemetry/opentelemetry-dotnet)
- [Npgsql OpenTelemetry](https://www.npgsql.org/doc/diagnostics/overview.html)
