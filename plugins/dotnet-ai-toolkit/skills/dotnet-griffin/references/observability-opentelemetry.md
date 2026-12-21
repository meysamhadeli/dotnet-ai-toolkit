| Field | Value |
| --- | --- |
| name | observability-opentelemetry |
| description | Griffin.OpenTelemetryCollector setup: AddCustomObservability and UseCustomObservability, ObservabilityOptions for metrics, tracing, logging, and exporters (Prometheus, OTLP, Aspire, Jaeger, Zipkin, Grafana, console), built-in instrumentation, and the default-true OTLP pitfall. Use when a Griffin service must emit traces, metrics, or logs. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.OpenTelemetryCollector, Griffin.Core, Griffin.Web, OpenTelemetry.* packages |
| source | Griffin src/OpenTelemetryCollector/README.md, Extensions.cs |
| verified_with | Griffin source (local checkout); OpenTelemetry.*; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Observability with OpenTelemetry

## Overview

Griffin.OpenTelemetryCollector configures OpenTelemetry for an ASP.NET Core service with one call on each side of the builder. It turns on instrumentation for ASP.NET Core, HttpClient, the gRPC client, EF Core, Npgsql, and the runtime, and exports through the exporters chosen in `ObservabilityOptions`. The source adds gRPC client instrumentation only, not gRPC server instrumentation. The collector backends are described in [observability](../../dotnet-devops/references/observability.md). Logging conventions are in [logging](../../dotnet-api/references/logging.md) and [open-telemetry](../../dotnet-api/references/open-telemetry.md).

## Quick Reference

| Item | Use |
| --- | --- |
| Registration | `builder.AddCustomObservability()` before `Build()` |
| Pipeline | `app.UseCustomObservability()` maps `/metrics` when Prometheus is on |
| Required option | `InstrumentationName` names the meter and activity source |
| Signals | `MetricsEnabled`, `TracingEnabled`, `LoggingEnabled` (all `true` by default) |
| Exporters | `UsePrometheusExporter` and `UseOTLPExporter` default `true`. `UseAspireOTLPExporter` defaults `true`. Jaeger, Zipkin, Grafana, and console default `false`. |
| OTLP endpoint | `OTLPOptions:OTLPGrpcExporterEndpoint` (source default `http://localhost:4317`) |
| Aspire endpoint | `AspireDashboardOTLPOptions:OTLPGrpcExporterEndpoint` (source default `http://localhost:4319`). Both sections must be bound when the Aspire flag is on. |
| Jaeger and Zipkin | `JaegerOptions` (OTLP gRPC, default `http://localhost:14317`) and `ZipkinOptions:HttpExporterEndpoint`. Used only when their flags are on, and only for traces. |
| Metric names | `{InstrumentationName}.command.handler.total.count` and siblings `.success.count`, `.failed.count`, `.active.count`, `.duration`. Which family a request lands in is inverted (see Agent Gotchas). |
| Span names | `{InstrumentationName}.CommandHandler.{Handler}/{Command}`, created by `CommandHandlerActivity` |
| Excluded paths | Inbound tracing skips `/health` and `/alive`. `UseCustomObservability` disables HTTP metric tags for the exact paths `/metrics` and `/health`. |
| Behavior | `ObservabilityPipelineBehavior<,>` adds telemetry around MediatR requests |

## Decision Guide

| Question | Signal |
| --- | --- |
| Where did this request spend its time | Traces |
| How often does this error happen | Metrics |
| What happened for one specific request | Logs with the correlation id |
| Which service sent this message | Trace context carried in message headers |

## Structure

```
Orders/Program.cs                         // AddCustomObservability, UseCustomObservability
Orders/appsettings.json                   // ObservabilityOptions
Orders/Orders/Telemetry/OrdersMetrics.cs  // Meter named after InstrumentationName
```

Option classes in `ObservabilityOptions.cs`. Every parent property is declared with `default!`, so an unbound section stays `null` at runtime:

| Property | Endpoint field used | Source default | Null handling |
| --- | --- | --- | --- |
| `OTLPOptions` | `OTLPGrpcExporterEndpoint` | `http://localhost:4317` | `ArgumentNullException.ThrowIfNull` in traces, metrics, and logs |
| `AspireDashboardOTLPOptions` | `OTLPGrpcExporterEndpoint` | `http://localhost:4319` | Dereferenced without a check, so a null value throws `NullReferenceException` |
| `JaegerOptions` | `OTLPGrpcExporterEndpoint` | `http://localhost:14317` | `ArgumentNullException.ThrowIfNull` (traces only) |
| `ZipkinOptions` | `HttpExporterEndpoint` | `http://localhost:9411/api/v2/spans` | `ArgumentNullException.ThrowIfNull` (traces only) |

## Templates

Illustrative template, not sample code.

Registration:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.AddCustomObservability();

var app = builder.Build();

app.UseCustomObservability();
app.Run();
```

Options:

```json
{
  "ObservabilityOptions": {
    "InstrumentationName": "Orders.Api",
    "ServiceName": "orders-api",
    "MetricsEnabled": true,
    "TracingEnabled": true,
    "LoggingEnabled": true,
    "UsePrometheusExporter": true,
    "UseOTLPExporter": true,
    "UseAspireOTLPExporter": false,
    "OTLPOptions": {
      "OTLPGrpcExporterEndpoint": "http://localhost:4317"
    }
  }
}
```

A custom metric that uses the instrumentation name:

```csharp
public static class OrdersMetrics
{
    private static readonly Meter Meter = new("Orders.Api");
    public static readonly Counter<long> OrdersPlaced = Meter.CreateCounter<long>("orders_placed");
}
```

Increment the counter in the handler after the work succeeds:

```csharp
OrdersMetrics.OrdersPlaced.Add(1);
```

Bounded tag on a counter. The tag value comes from a fixed set, never from an id:

```csharp
OrdersMetrics.OrdersPlaced.Add(1, new KeyValuePair<string, object?>("status", "accepted"));
```

Fixed span name with the id as a tag. `StartActivity` returns `null` when nothing listens:

```csharp
private static readonly ActivitySource Source = new("Orders.Api");

using var activity = Source.StartActivity("ReserveStock");
activity?.SetTag("order.id", orderId);
```

Behavior registration. Griffin does not register `ObservabilityPipelineBehavior`, so the host adds the open generic. The MediatR registration API is unverified in this repo:

```csharp
// Griffin does not register this behavior; the host adds the open generic.
builder.Services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ObservabilityPipelineBehavior<,>));
```

Development override. The Aspire branch still checks `OTLPOptions`, so the base settings file must bind it:

```json
{
  "ObservabilityOptions": {
    "UseOTLPExporter": false,
    "UseAspireOTLPExporter": true,
    "AspireDashboardOTLPOptions": {
      "OTLPGrpcExporterEndpoint": "http://localhost:4319"
    }
  }
}
```

## Edge Cases

- `AddCustomObservability` sets `Activity.DefaultIdFormat = ActivityIdFormat.W3C` for the process.
- The resource carries `service.environment` set to the environment name, `service.name` from `ServiceName ?? ApplicationName`, `service.version` from the calling assembly, and `service.instance.id` from `Environment.MachineName`.
- The logging branch sets the resource builder twice. The second `SetResourceBuilder` call creates a fresh builder with only the service fields, so `service.environment` is missing from logs.
- Logging options set `IncludeScopes`, `ParseStateValues`, and `IncludeFormattedMessage`.
- In Development, tracing uses `AlwaysOnSampler`. Outside Development the sampler is the OpenTelemetry default (parent-based).
- The ASP.NET Core tracing filter excludes paths that start with `/health` or `/alive` (case-insensitive segment match). The HTTP metrics filter in `UseCustomObservability` disables tags only for the exact paths `/metrics` and `/health`.
- Metrics disabled/tracing disabled both true returns after the logging setup. All three false returns before any provider is added, but `UseCustomObservability` still maps `/metrics` when `UsePrometheusExporter` is on.
- The Prometheus exporter sets `DisableTotalNameSuffixForCounters = true`, so a counter named `foo` is exported as `foo`.
- Tracing sources added: `InstrumentationName`, `Microsoft.AspNetCore.Hosting`, and `Microsoft.AspNetCore.Server.Kestrel`, plus ASP.NET Core, gRPC client, HTTP client, EF Core, and Npgsql instrumentation.
- `ObservabilityPipelineBehavior` short-circuits for a request that is neither an `ICommand<T>` nor an `IQuery<T>`: it calls `next()` with no metrics and no activity span.
- The active counter is incremented in `StartExecuting` and decremented in `FinishExecuting`. If the duration histogram is disabled, `FinishExecuting` returns before recording the duration and before incrementing the success counter.
- `FailedCommand` increments only the failed counter. The active counter is not decremented on an exception, so a failed request leaves the active value raised.
- Handler lookup scans `typeof(TCommand).Assembly.GetTypes()` on every start, finish, and failure call. A handler in another assembly yields null handler tags.
- `ObservabilityOptions` defaults: all three signals `true`; Prometheus, OTLP, and Aspire OTLP exporters `true`; Jaeger, Zipkin, Grafana, and console exporters `false`.
- `AddCustomObservability` reads the options with `GetOptions` at registration time and also calls `AddValidateOptions<ObservabilityOptions>()`.
- The options section name is `ObservabilityOptions`, the type name. A section with a different name is ignored.

## Testing

- Set `UsePrometheusExporter` to `true` in a test and call `/metrics`, then assert the response contains the custom counter.
- Set all exporters to `false` in the `test` environment, so tests do not send data to a collector.
- Assert that a request produces an activity by listening with an `ActivityListener` on the source name.

### Concrete test approach

- Use a fixture from [testbase-integration-tests](testbase-integration-tests.md). In the `test` environment, set `UseOTLPExporter` and `UseAspireOTLPExporter` to `false`, and keep `UsePrometheusExporter` on.
- Run the endpoint that increments the custom counter, then call `GET /metrics` with `Fixture.HttpClient` and assert the body contains the counter name without `_total`.
- For spans, attach an `ActivityListener` with `ShouldListenTo` matching `InstrumentationName` and `Sample` returning `ActivitySamplingResult.AllDataAndRecorded`. The `AlwaysOnSampler` branch does not run in `test`, so the listener controls sampling.
- Expect an `ArgumentException` when `InstrumentationName` is empty. The source uses `ArgumentException.ThrowIfNullOrEmpty` inside `AddCustomObservability`, so the failure happens at registration (verified in source).
- Set exporter flags in test configuration, not in code. `TestFixture` exposes no config hook. Use the test settings file or environment variables such as `ObservabilityOptions__UseOTLPExporter=false`. Whether this host applies those overrides is unverified.
- Assert the counter `{InstrumentationName}.command.handler.total.count` after one command. Check the inverted command and query split before you assert which counter moved.
- Assert the span name `{InstrumentationName}.CommandHandler.{Handler}/{Command}` with an `ActivityListener` on the source name. Use this listener template:

```csharp
using var listener = new ActivityListener
{
    ShouldListenTo = source => source.Name == "Orders.Api",
    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
};
ActivitySource.AddActivityListener(listener);
```

- Assert that a `/health` request produces no inbound request span. The runtime span name is unverified here, so filter by the request path tag instead.
- Run observability tests in a single collection. `ObservabilityConstant.InstrumentationName` is a process-wide static, so two hosts in one process share the last value.

### Startup characterization

- Add one test that starts the host with only `InstrumentationName` set. Expect a failure, because `UseOTLPExporter` and `UseAspireOTLPExporter` default to `true` and `OTLPOptions` is null. This follows from source and is unverified at runtime.

## Critical Rules

1. Set `InstrumentationName` in every environment. It is required and names the meter and activity source.
2. Pick exporters on purpose. Set `UseAspireOTLPExporter` or `UseOTLPExporter` to `false` for the one you do not use.
3. Set `OTLPOptions` in every environment where an OTLP or Aspire exporter is on. The source throws `ArgumentNullException` when it is null.
4. Call `AddCustomObservability` before `Build()` and `UseCustomObservability` after it.
5. Use the `InstrumentationName` as the meter name for custom metrics.
6. Keep high-cardinality values such as ids out of metric tags. Put them in traces or logs.
7. Set `ServiceName` when it differs from the application name. Otherwise the resource uses `ApplicationName`.
8. Expect no telemetry when `MetricsEnabled`, `TracingEnabled`, and `LoggingEnabled` are all `false`. The method returns before any exporter is added.
9. Use `AlwaysOnSampler` only in Development. The source sets it only when `IsDevelopment()` is true, so set sampling explicitly elsewhere.
10. Do not assert traces for `/health` or `/alive`. The inbound HTTP tracing filter excludes them.
11. Turn `UsePrometheusExporter` on only where a scraper reads `/metrics`. The endpoint is mapped only when it is on.
12. Bind `AspireDashboardOTLPOptions` whenever `UseAspireOTLPExporter` is `true`. The Aspire branch dereferences it without a null check.
13. Bind `JaegerOptions` or `ZipkinOptions` only when their flag is on. Each throws `ArgumentNullException` when it is null and its flag is on.
14. Set the exporter flags explicitly in every settings file, because `UseOTLPExporter` and `UseAspireOTLPExporter` default to `true`.
15. Use `InstrumentationName` as the exact string for every `Meter` and `ActivitySource`, including case. Any other name is not exported.
16. Check metric and duration values against one real request before you build an alert. The command and query split is inverted, and duration uses `Elapsed.Seconds`.
17. Keep span names fixed and put ids in tags, because span names group traces.
18. Protect `/metrics` at the network level. The source maps the Prometheus endpoint without an authorization call.
19. Name the configuration section `ObservabilityOptions`. `AddCustomObservability` reads options from that section name.
20. Do not start two hosted services in one test process with different `InstrumentationName` values. The name is a process-wide static.
21. Do not rely on the active-commands gauge for a failure story; a failed request leaves it raised.

## Anti-Patterns

❌ WRONG: leaving both OTLP exporters on by default in one environment.

```json
{ "UseOTLPExporter": true, "UseAspireOTLPExporter": true }  // traces go to two endpoints
```

✅ CORRECT: turn one of them off for each environment.

❌ WRONG: a metric tagged with a per-order id.

```csharp
OrdersPlaced.Add(1, new KeyValuePair<string, object?>("order_id", orderId));  // unbounded series
```

✅ CORRECT: tag with a bounded value, such as a status or a region.

❌ WRONG: a meter name that differs from `InstrumentationName`. The meter is not exported.

```csharp
private static readonly Meter Meter = new("Orders");  // AddMeter("Orders.Api") does not match
```

✅ CORRECT: use the same name as `InstrumentationName`.

```csharp
private static readonly Meter Meter = new("Orders.Api");
```

❌ WRONG: querying a Prometheus counter with a `_total` suffix.

```text
orders_placed_total   # the source sets DisableTotalNameSuffixForCounters = true
```

✅ CORRECT: query the counter by its name without `_total`. The exporter sets `DisableTotalNameSuffixForCounters = true` (verified in source).

❌ WRONG: expecting OpenTelemetry logs from a Serilog-only setup.

✅ CORRECT: enable `WriteToProviders` in the Serilog setup. The source comment says OTel logging needs it (Serilog API unverified).

❌ WRONG: a custom `ActivitySource` whose name differs from `InstrumentationName`. Its spans are not exported.

```csharp
private static readonly ActivitySource Source = new("Orders");  // only AddSource("Orders.Api") is registered
```

✅ CORRECT: use the same name as `InstrumentationName`.

```csharp
private static readonly ActivitySource Source = new("Orders.Api");
```

❌ WRONG: an Aspire exporter with `AspireDashboardOTLPOptions` left unbound. Only `OTLPOptions` is null-checked, so the endpoint read fails when the exporter is configured.

```json
{ "UseAspireOTLPExporter": true, "OTLPOptions": { "OTLPGrpcExporterEndpoint": "http://localhost:4317" } }
```

✅ CORRECT: bind both sections whenever the Aspire flag is on.

```json
{
  "UseAspireOTLPExporter": true,
  "OTLPOptions": { "OTLPGrpcExporterEndpoint": "http://localhost:4317" },
  "AspireDashboardOTLPOptions": { "OTLPGrpcExporterEndpoint": "http://localhost:4319" }
}
```

❌ WRONG: relying on defaults with no `OTLPOptions` section. `UseOTLPExporter` defaults to `true`, so the null check throws when the providers are built.

✅ CORRECT: bind `OTLPOptions`, or set `UseOTLPExporter` to `false` in that environment.

❌ WRONG: reading the command counter as command-only. Requests that implement `IQuery` also increment it, because `isCommand` is inverted in `ObservabilityPipelineBehavior`.

```text
Orders.Api.command.handler.total.count   // includes query requests
```

✅ CORRECT: send one command and one query, check which counters move, and then build the dashboard.

❌ WRONG: a span name that carries an id. Each id creates a new span name.

```csharp
source.StartActivity($"ReserveStock {orderId}");
```

✅ CORRECT: a fixed name with the id as a tag.

```csharp
using var activity = source.StartActivity("ReserveStock");
activity?.SetTag("order.id", orderId);
```

❌ WRONG: a duration from `Stopwatch.Elapsed.Seconds`. It returns only the seconds component (0 to 59).

✅ CORRECT: `Elapsed.TotalSeconds` in your own histogram.

```csharp
DurationHistogram.Record(stopwatch.Elapsed.TotalSeconds);
```

## Agent Gotchas

- `UseOTLPExporter` and `UseAspireOTLPExporter` both default to `true`. Without explicit configuration, traces go to two OTLP endpoints.
- The Aspire branch checks `OTLPOptions` with `ArgumentNullException.ThrowIfNull`, then reads `AspireDashboardOTLPOptions` with no check. Bind both sections, or the endpoint read fails with `NullReferenceException`.
- Inbound HTTP tracing uses a request filter in `Extensions.cs`. Check that filter before you assume which requests appear in traces.
- `UseCustomObservability` maps `/metrics` only when the Prometheus exporter is on.
- `ObservabilityPipelineBehavior<,>` is a MediatR behavior. Griffin source does not register it, so the host must. The `AddOpenBehavior` call is unverified. Check its order relative to `EfTxBehavior`.
- `ObservabilityConstant.InstrumentationName` is a process-wide static set in `AddCustomObservability`. Two hosts in one process share the last value.
- The command and query split in `ObservabilityPipelineBehavior` is inverted in source: `isCommand` tests `IQuery<TResponse>` and `isQuery` tests `ICommand<TResponse>`. Check metric names against a real request before you build a dashboard on them.
- `OTLPOptions` defaults to `null!`. With an OTLP or Aspire exporter on and the section unbound, `ArgumentNullException.ThrowIfNull` throws when the providers are built.
- `UseCustomObservability` maps `/metrics` whenever `UsePrometheusExporter` is `true`, even when `MetricsEnabled` is `false`. No meter provider is added in that case, so the body is expected to be empty (inferred from source; unverified at runtime).
- `AddCustomObservability` returns early when all three of `MetricsEnabled`, `TracingEnabled`, and `LoggingEnabled` are `false`. Nothing is exported, but `UseCustomObservability` still reads the Prometheus flag.
- Handler spans exist only when `TracingEnabled` is `true`. Otherwise `CustomeDiagnosticsProvider` runs the handler with a `null` activity.
- Handler names come from a search of the command's own assembly for `ICommandHandler<,>`. A handler in another assembly produces a `null` handler tag, and the span name contains `null`.
- `TelemetryTags` builds metric and span names from `ObservabilityConstant.InstrumentationName` on first access of each nested class. Call `AddCustomObservability` before any handler or tag runs.
- `CommandHandlerMetrics.FinishExecuting` reads `_timer.Elapsed.Seconds` (the seconds component, 0 to 59). Treat recorded durations as suspect until checked.
- `ObservabilityPipelineBehavior` needs four transient services (`CommandHandlerActivity`, `CommandHandlerMetrics`, `QueryHandlerActivity`, `QueryHandlerMetrics`). `AddCoreDiagnostics` registers them inside `AddCustomObservability`, so the behavior fails to resolve without that call.
- Inbound tracing skips `/health` and `/alive` by path prefix. The metric-tag switch in `UseCustomObservability` matches `/metrics` and `/health` exactly. The two filters differ.
- The logging resource builder is set twice; the second one drops `service.environment`. Logs from a Development host therefore omit that attribute.
- The ASP.NET Core tracing filter uses `StartsWithSegments` with `StringComparison.OrdinalIgnoreCase`, so `/HEALTH/ready` is excluded too.
- Metrics disabled or tracing disabled early returns leave no metrics or tracing provider, and `ObservabilityPipelineBehavior` still resolves because the four diagnostic services are registered before the check.
- The success counter is only incremented when the duration histogram is enabled. A pipeline that filters out the histogram loses the success count.
- A failed request increments the failed counter but does not decrement the active counter.
- `InstrumentationName` is checked with `ArgumentException.ThrowIfNullOrEmpty`, so an empty string fails during `AddCustomObservability`, not at first request.

## Prerequisites

- An OTLP collector, the Aspire dashboard, Prometheus, or another configured exporter
- Griffin.OpenTelemetryCollector referenced
- `OTLPOptions` bound, and `AspireDashboardOTLPOptions` bound when the Aspire flag is on

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin with OpenTelemetry and Aspire.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/OpenTelemetryCollector/README.md` (options, defaults, instrumentation)
- Griffin `src/OpenTelemetryCollector/Extensions.cs` (registration and pipeline)
- Griffin `src/OpenTelemetryCollector/ObservabilityOptions.cs` (option classes and defaults)
- Griffin `src/OpenTelemetryCollector/TelemetryTags.cs` (metric and span name builders)
- Griffin `src/OpenTelemetryCollector/CoreDiagnostics/Commands/CommandHandlerMetrics.cs` and `DiagnosticsProvider/CustomeDiagnosticsProvider.cs`
- Griffin `src/OpenTelemetryCollector/Behaviors/ObservabilityPipelineBehavior.cs` (command and query split)
- OpenTelemetry .NET documentation: https://opentelemetry.io/docs/languages/net/

## Related Skills

- [health-checks](health-checks.md)
- [event-driven-architecture](event-driven-architecture.md)
- [../../dotnet-devops/references/observability.md](../../dotnet-devops/references/observability.md)
- [../../dotnet-api/references/open-telemetry.md](../../dotnet-api/references/open-telemetry.md)

## Additional Links

- [OpenTelemetry .NET](https://opentelemetry.io/docs/languages/net/)
