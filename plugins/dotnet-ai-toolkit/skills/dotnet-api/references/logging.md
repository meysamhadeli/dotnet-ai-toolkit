| Field | Value |
| --- | --- |
| name | logging |
| description | Structured logging for .NET 10 services: ILogger with message templates, compile-time LoggerMessage source generation, scopes and trace correlation, level discipline, OpenTelemetry log export, Serilog versus the built-in pipeline, PII redaction with Microsoft.Extensions.Compliance.Redaction, filtering and sampling, and log assertions with FakeLogger. |
| version | 1.0.0 |
| language | C# 14 |
| framework | .NET 10 |
| dependencies | Microsoft.Extensions.Logging, Microsoft.Extensions.Telemetry, Microsoft.Extensions.Compliance.Redaction, OpenTelemetry.Extensions.Hosting, OpenTelemetry.Exporter.OpenTelemetryProtocol, Microsoft.Extensions.Diagnostics.Testing |
| source | Microsoft Learn - compile-time logging source generation, data redaction, log sampling, high-performance logging; OpenTelemetry .NET logs documentation; Serilog documentation; paraphrased guidance |

# Logging

## Overview

Logs are the operator's narrative of what a service decided and why. In .NET they flow through `ILogger<T>`, are formatted by providers (console, OpenTelemetry, Serilog, and others), and are queried by named properties rather than by string matching. Good logging has four traits: **structured** (message templates with named placeholders), **cheap** (compile-time generated, level-checked), **correlated** (every entry carries the trace and span ID), and **safe** (personal data and secrets never reach a sink).

Logs are not audit records. Logs are sampled, filtered, rotated, and may be dropped under load; audit records are durable business facts. See [audit](audit.md).

### Benefits

✅ Named properties make logs queryable (`OrderId = 42`) instead of grep-only text
✅ `[LoggerMessage]` removes boxing, template parsing, and level-check boilerplate on hot paths
✅ `TraceId` and `SpanId` on every entry link a log line to its trace
✅ Redaction and classification stop PII leaks at the framework boundary
✅ The built-in pipeline plus OpenTelemetry keeps one vendor-neutral path to Loki or any OTLP backend

### What logging is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Durable who/what/when change history | Logs can be sampled or dropped | [audit](audit.md) |
| Latency and error-rate dashboards | Counting log lines is expensive and lossy | Metrics in [open-telemetry](open-telemetry.md) |
| Following a request across services | Needs causal structure | Traces in [open-telemetry](open-telemetry.md) |
| Returning errors to callers | Logs are internal | [problem-details](../../dotnet-api/references/problem-details.md) |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Log on a hot path or in a loop | `[LoggerMessage]` partial method | No allocations when the level is disabled |
| One-off startup or rare error log | `logger.LogError(ex, "template {Name}", name)` | Source generation is not worth it for rare calls |
| Values shared by many entries in one operation | `BeginScope` with a dictionary | Every entry inside the scope gets the properties |
| Need a log-to-trace link | Nothing extra; `Activity.Current` supplies it | Providers copy `TraceId` and `SpanId` |
| Need rich sinks (files, Seq, Elasticsearch) and enrichers | Serilog with `writeToProviders` as needed | Mature sink and enricher ecosystem |
| Send logs to a collector | `builder.Logging.AddOpenTelemetry` + OTLP exporter | Same pipeline as traces and metrics |
| Log contains emails, names, tokens | Redaction (`EnableRedaction`) with classified parameters | Enforced by the framework, not by discipline |
| Too many `Information` entries at volume | Level filters, then probabilistic sampling | Cost control without code changes |
| Assert that something was logged | `FakeLogger<T>` | No mock verification of `Log(...)` |

## Quick Reference

| Concern | Package or type | Notes |
| --- | --- | --- |
| Abstraction | `ILogger<T>` | Inject the generic form so the category is the class name |
| Source generator | `[LoggerMessage]` on `partial` methods | Part of the shared framework; no extra package |
| Scopes | `ILogger.BeginScope(state)` | Enable `IncludeScopes` on providers that need them |
| OTel export | `builder.Logging.AddOpenTelemetry(...)` | `IncludeScopes`, `IncludeFormattedMessage` |
| Redaction | `Microsoft.Extensions.Compliance.Redaction` | `AddRedaction` + `EnableRedaction` |
| Sampling | `AddRandomProbabilisticSampler`, `AddTraceBasedSampler` | `Microsoft.Extensions.Telemetry` |
| Filtering | `Logging:LogLevel` in configuration | Per-category thresholds, per-provider overrides |
| Testing | `FakeLogger<T>`, `FakeLogCollector` | `Microsoft.Extensions.Diagnostics.Testing` |
| Analyzers | CA1848, CA2254, CA2017 | Prefer generated loggers; static templates; matching placeholders |

## Structure

```
src/{Service}/
├── Common/
│   └── Logging/
│       ├── LoggingExtensions.cs          # AddServiceLogging()
│       └── LoggingBehavior.cs            # MediatR pipeline behavior
├── {Feature}/
│   └── v1/
│       ├── {Feature}Handler.cs
│       └── {Feature}Log.cs               # partial LoggerMessage methods for the feature
└── appsettings.json                      # Logging:LogLevel thresholds
```

## Templates

### Generated logger methods

Put generated methods next to the code that uses them. The class is `static partial` and the methods are extension methods on `ILogger`. The `Exception` parameter is recognized by type; every other parameter must match a template placeholder.

```csharp
using Microsoft.Extensions.Logging;

namespace Booking.Booking.Features.CreatingBooking.V1;

internal static partial class CreateBookingLog
{
    [LoggerMessage(
        EventId = 2100,
        EventName = "BookingCreated",
        Level = LogLevel.Information,
        Message = "Booking {BookingId} created for flight {FlightId} with {SeatCount} seat(s)")]
    public static partial void BookingCreated(
        this ILogger logger, long bookingId, long flightId, int seatCount);

    [LoggerMessage(
        EventId = 2101,
        EventName = "SeatUnavailable",
        Level = LogLevel.Warning,
        Message = "Seat {SeatNumber} on flight {FlightId} is already reserved")]
    public static partial void SeatUnavailable(
        this ILogger logger, string seatNumber, long flightId);

    [LoggerMessage(
        EventId = 2102,
        EventName = "BookingFailed",
        Level = LogLevel.Error,
        Message = "Creating booking for flight {FlightId} failed")]
    public static partial void BookingFailed(
        this ILogger logger, Exception exception, long flightId);
}
```

Usage:

```csharp
internal sealed class CreateBookingHandler(
    ILogger<CreateBookingHandler> logger,
    BookingDbContext db,
    TimeProvider timeProvider) : IRequestHandler<CreateBookingCommand, long>
{
    public async Task<long> Handle(CreateBookingCommand request, CancellationToken ct)
    {
        try
        {
            var booking = Models.Booking.Create(request.FlightId, request.Seats, timeProvider.GetUtcNow());
            db.Bookings.Add(booking);
            await db.SaveChangesAsync(ct);

            logger.BookingCreated(booking.Id, request.FlightId, request.Seats.Count);
            return booking.Id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.BookingFailed(ex, request.FlightId);
            throw;
        }
    }
}
```

Rules the generator enforces: the method must be `partial` and `void`, must not be generic, and must have an `ILogger` parameter (or an `ILogger` field when declared inside an instance class). A message that references a placeholder with no matching parameter, or a parameter with no placeholder, produces a compiler diagnostic.

You can pass the level at call time when one message is logged at different levels:

```csharp
[LoggerMessage(EventId = 2110, Message = "Outbox dispatch finished: {Sent} sent, {Failed} failed")]
public static partial void OutboxDispatched(this ILogger logger, LogLevel level, int sent, int failed);

logger.OutboxDispatched(failed > 0 ? LogLevel.Warning : LogLevel.Information, sent, failed);
```

### Message templates for non-hot paths

Use a static template string and pass values as arguments. Never build the template with interpolation.

```csharp
logger.LogInformation("Seat {SeatNumber} released after {Minutes} minutes", seat.Number, minutes);
logger.LogError(exception, "Payment {PaymentId} could not be captured", paymentId);
```

Placeholder rules:

- Names are PascalCase and describe the value: `{BookingId}`, not `{id}` or `{x}`.
- Placeholders match by position, not by name. Argument order must follow template order.
- Reuse the same names across the codebase so queries stay stable (`BookingId`, `FlightId`, `UserId`).
- A trailing `:format` such as `{Price:N2}` affects the rendered message only.
- Do not put prefixes like `[{Prefix}]` into templates; the category already holds the class name.

### Scopes for correlation

A scope adds properties to every entry logged inside it. Use dictionaries so each key becomes a named property.

```csharp
using (logger.BeginScope(new Dictionary<string, object>
{
    ["BookingId"] = booking.Id,
    ["FlightId"] = booking.FlightId
}))
{
    logger.LogInformation("Reserving seats");
    await seatService.ReserveAsync(booking, ct);
    logger.LogInformation("Seats reserved");
}
```

Scopes are visible only if the provider is told to include them:

```csharp
builder.Logging.AddOpenTelemetry(o => o.IncludeScopes = true);
builder.Logging.AddSimpleConsole(o => o.IncludeScopes = true);
```

You do not add `TraceId` or `SpanId` by hand. When an `Activity` is current, the OpenTelemetry logging provider attaches them to each record. For the console formatter, `ActivityTrackingOptions` controls whether trace and span IDs are added as scope values:

```csharp
builder.Logging.Configure(o => o.ActivityTrackingOptions =
    ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId);
```

For work that happens outside an HTTP request (a message consumer, a background service), start an `Activity` first (see [open-telemetry](open-telemetry.md)) so logs still get a trace ID.

### MediatR logging behavior

A pipeline behavior logs request name and duration once, for every handler. Use `TotalMilliseconds`, a generated logger, and no request body.

```csharp
using System.Diagnostics;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Common.Logging;

public sealed partial class LoggingBehavior<TRequest, TResponse>(
    ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull, IRequest<TResponse>
{
    private const double SlowThresholdMs = 3000;

    public async Task<TResponse> Handle(
        TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var requestName = typeof(TRequest).Name;
        var started = Stopwatch.GetTimestamp();

        try
        {
            var response = await next();

            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (elapsed > SlowThresholdMs)
                RequestSlow(requestName, elapsed);
            else
                RequestHandled(requestName, elapsed);

            return response;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RequestFailed(ex, requestName, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
    }

    [LoggerMessage(EventId = 1000, Level = LogLevel.Information,
        Message = "Handled {RequestName} in {ElapsedMs:N0} ms")]
    private partial void RequestHandled(string requestName, double elapsedMs);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Warning,
        Message = "Slow request {RequestName} took {ElapsedMs:N0} ms")]
    private partial void RequestSlow(string requestName, double elapsedMs);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Error,
        Message = "Request {RequestName} failed after {ElapsedMs:N0} ms")]
    private partial void RequestFailed(Exception exception, string requestName, double elapsedMs);
}
```

The behavior is generic, so the class is an instance `partial` class that uses its own `ILogger` through the primary constructor. If the generator cannot find the logger for your class shape, add an explicit `private readonly ILogger _logger` field.

Register it once for all handlers:

```csharp
services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssembly(typeof(Program).Assembly);
    cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
});
```

See [mediatr](../../dotnet-api/references/mediatr.md) for the behavior order.

### Configuration and filtering

Thresholds live in configuration so operators change them without a deploy. The most specific category wins; provider sections override the global section.

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning",
      "Microsoft.EntityFrameworkCore.Database.Command": "Warning",
      "Wolverine": "Information"
    },
    "OpenTelemetry": {
      "LogLevel": {
        "Default": "Information"
      }
    }
  }
}
```

EF Core's command category logs full SQL at `Information`; keep it at `Warning` in production unless investigating, and never enable `EnableSensitiveDataLogging` outside local development because it writes parameter values.

### Log level discipline

| Level | Use for | Typical volume |
| --- | --- | --- |
| `Trace` | Step-by-step detail, may contain data; off everywhere by default | Very high |
| `Debug` | Diagnostics useful while developing | High |
| `Information` | A business-significant event completed: booking created, payment captured | Moderate |
| `Warning` | Unexpected but handled: retry, fallback, slow request, rejected input | Low |
| `Error` | An operation failed and was not completed; someone should look | Low |
| `Critical` | The process or a core dependency is unusable | Rare |

Guidance:

- Expected business outcomes (validation failure, "seat already taken") are `Information` or `Warning`, not `Error`. An alert on `Error` rate should mean something is broken.
- Log an exception once, where it is handled. Logging at every layer while rethrowing multiplies entries and noise.
- Do not log inside tight loops at `Information`; summarize after the loop.
- Cancellation (`OperationCanceledException`) from a client disconnect is not an error.

## OpenTelemetry Log Export

The OpenTelemetry logging provider turns every `ILogger` call into an OTLP log record with trace correlation. It integrates with the built-in pipeline, so source-generated methods and normal templates both work.

```csharp
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;

builder.Logging.AddOpenTelemetry(options =>
{
    options.IncludeScopes = true;
    options.IncludeFormattedMessage = true;
    options.ParseStateValues = true;

    options.SetResourceBuilder(ResourceBuilder.CreateDefault()
        .AddService(serviceName: "booking-api", serviceVersion: "1.0.0"));

    options.AddOtlpExporter();   // reads OTEL_EXPORTER_OTLP_* environment variables
});
```

- `IncludeScopes` exports scope properties as attributes.
- `IncludeFormattedMessage` adds the rendered message besides the template and its properties.
- The exporter reads `OTEL_EXPORTER_OTLP_ENDPOINT` and `OTEL_EXPORTER_OTLP_PROTOCOL` when you do not set them in code.
- The OTel logging provider and traces/metrics share one resource (service name, version, environment) so Grafana can pivot from a log to the trace and back.

Application instrumentation is in [open-telemetry](open-telemetry.md). Collector, Loki, Tempo, and Grafana setup is in [observability](../../dotnet-devops/references/observability.md).

## Serilog or Built-in Logging

The built-in `Microsoft.Extensions.Logging` pipeline with OpenTelemetry covers most services. Serilog remains a good choice when you need its sink and enricher ecosystem.

| Criterion | Built-in + OpenTelemetry | Serilog |
| --- | --- | --- |
| Setup | Nothing extra; OTel adds export | Package, `UseSerilog`, sinks |
| Source generation | Native `[LoggerMessage]` | Works through `ILogger` as well |
| Destructuring objects (`{@Order}`) | Not supported; log specific properties | Supported, with destructuring policies |
| Sinks | Console, OTLP, plus provider packages | Large catalog (file, Seq, Elasticsearch, and more) |
| Enrichers | Scopes and OTel resource | Enrichers (machine name, thread, context) |
| Trace correlation | Automatic through the OTel provider | Enrichers or the OTel sink |
| Config reload | Built-in `Logging` section | `Serilog` section via `ReadFrom.Configuration` |
| Best fit | Containers writing to stdout or OTLP | Long-lived hosts writing to files or Seq |

If you use Serilog and also want OpenTelemetry logs, enable `writeToProviders` so Serilog forwards entries to the registered `ILoggerProvider`s, otherwise the OpenTelemetry provider sees nothing:

```csharp
builder.Host.UseSerilog(
    (context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .Enrich.FromLogContext(),
    writeToProviders: true);
```

Do not run two full pipelines to the same sink; you will get duplicates.

## Redacting Sensitive Data

Discipline alone does not stop PII leaks. `Microsoft.Extensions.Compliance.Redaction` lets you classify values and apply a redactor (erase, hash, or custom) when the log record is formatted.

### 1. Define a taxonomy

```csharp
using Microsoft.Extensions.Compliance.Classification;

public static class DataTaxonomy
{
    public static string TaxonomyName => typeof(DataTaxonomy).FullName!;

    public static DataClassification Pii => new(TaxonomyName, nameof(Pii));
    public static DataClassification Sensitive => new(TaxonomyName, nameof(Sensitive));
}

public sealed class PiiAttribute() : DataClassificationAttribute(DataTaxonomy.Pii);
public sealed class SensitiveAttribute() : DataClassificationAttribute(DataTaxonomy.Sensitive);
```

### 2. Classify log parameters

Mark parameters on a generated logger method. The classified value is passed to the matching redactor before it is written.

```csharp
internal static partial class PassengerLog
{
    [LoggerMessage(EventId = 3100, Level = LogLevel.Information,
        Message = "Passenger {PassengerId} registered with email {Email}")]
    public static partial void PassengerRegistered(
        this ILogger logger, long passengerId, [Pii] string email);
}
```

### 3. Register redactors and enable redaction

```csharp
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Telemetry;   // EnableRedaction

builder.Services.AddRedaction(redaction =>
{
    // Pii becomes a keyed hash: values stay correlatable without being readable.
    redaction.SetHmacRedactor(options =>
    {
        options.Key = Convert.ToBase64String(hmacKeyBytes);   // load from a secret store
        options.KeyId = 1;
    }, new DataClassificationSet(DataTaxonomy.Pii));

    // Sensitive is erased entirely.
    redaction.SetRedactor<ErasingRedactor>(new DataClassificationSet(DataTaxonomy.Sensitive));
});

builder.Logging.EnableRedaction();
```

Notes:

- Choose the redactor per classification: erase when nobody needs the value, HMAC when you need to correlate entries for one subject without exposing it.
- Keep the HMAC key out of source control and rotate it with `KeyId`.
- Redaction applies to values logged through classified parameters. It does not scrub text you pasted into a message string or an exception message. Treat free-form text as unclassified and keep it clean at the source.
- The same redaction services can also protect ASP.NET Core HTTP logging (`AddHttpLoggingRedaction`) and request telemetry.

### Practical PII rules

| Data | Rule |
| --- | --- |
| Passwords, tokens, API keys, connection strings, card numbers | Never log, not even redacted |
| Email, phone, full name, passport number, address | Classify and redact or hash, or log an internal ID instead |
| Request and response bodies | Do not log by default; allow-list specific fields when required |
| Exceptions | Review messages; database and HTTP client exceptions can echo parameters |
| IDs (booking, flight) | Safe to log; prefer IDs over identifying details |
| Authorization header | Excluded; HTTP logging redacts most headers unless allow-listed |

## Filtering and Sampling

Reduce cost in this order: raise thresholds for noisy categories, then drop or sample what remains.

```csharp
using Microsoft.Extensions.Logging;

// Keep every Warning and above; keep roughly 5 percent of Information.
builder.Logging.AddRandomProbabilisticSampler(0.05, LogLevel.Information);

// Alternatively, keep logs only for traces that the tracing sampler kept.
// builder.Logging.AddTraceBasedSampler();
```

- Random probabilistic sampling picks entries independently; it can keep a log whose trace was dropped.
- Trace-based sampling follows the trace sampling decision, so logs and traces stay consistent. Use it when you trace-sample at the head.
- Never sample `Error` and above.
- Sampling reduces volume at the process. If you need "keep everything around an error", do tail-based decisions in the collector instead.

## Testing

Assert on structured records with `FakeLogger<T>` rather than mocking `ILogger.Log`. Install `Microsoft.Extensions.Diagnostics.Testing`.

```csharp
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

public sealed class CreateBookingHandlerLoggingTests
{
    [Fact]
    public async Task Successful_handle_logs_booking_created_with_properties()
    {
        var logger = new FakeLogger<CreateBookingHandler>();
        var handler = CreateHandler(logger);

        var id = await handler.Handle(new CreateBookingCommand(FlightId: 7, Seats: ["12A"]), CancellationToken.None);

        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Information, record.Level);
        Assert.Equal("BookingCreated", record.Id.Name);
        Assert.Contains("Booking " + id, record.Message);
    }

    [Fact]
    public async Task Failure_is_logged_once_with_the_exception()
    {
        var logger = new FakeLogger<CreateBookingHandler>();
        var handler = CreateHandler(logger, dbThrows: new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.Handle(new CreateBookingCommand(7, ["12A"]), CancellationToken.None));

        var record = Assert.Single(logger.Collector.GetSnapshot(), r => r.Level == LogLevel.Error);
        Assert.IsType<InvalidOperationException>(record.Exception);
    }
}
```

In integration tests, register the fake provider and read from the collector:

```csharp
// WebApplicationFactory<Program>.ConfigureTestServices
services.AddLogging(b => b.AddFakeLogger());

// In the test
var collector = factory.Services.GetFakeLogCollector();
collector.Clear();
await client.PostAsJsonAsync("/api/v1/bookings", request);
Assert.DoesNotContain(collector.GetSnapshot(), r => r.Message.Contains("passenger@example.com"));
```

The last assertion is a useful regression test for PII: send a known personal value through the system and assert that it never appears in captured logs. See [integration-testing](../../dotnet-testing/references/integration-testing.md) for the factory setup.

## Critical Rules

1. Use named placeholders in a constant template; never interpolate or concatenate values into the template.
2. Pass exceptions as the exception argument, not inside the message text.
3. Use `[LoggerMessage]` on hot paths and for any message logged per request or per message.
4. Inject `ILogger<T>` with the owning class as `T`; do not create loggers with `new` or static factories.
5. Never log secrets, tokens, connection strings, card data, or full request and response bodies.
6. Classify and redact personal data, or log an internal ID instead of the value.
7. Log an exception once where it is handled, not at every layer it passes through.
8. Keep expected business outcomes below `Error`; reserve `Error` for failures someone should investigate.
9. Use a stable `EventId` range per feature and stable property names across services.
10. Keep thresholds in configuration and enable verbose categories (EF SQL, `Trace`) only temporarily.
11. Do not use logs as the audit trail; write audit records transactionally (see [audit](audit.md)).

---

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: string interpolation destroys structure and allocates even when disabled
logger.LogInformation($"Booking {booking.Id} created for flight {booking.FlightId}");

// ✅ CORRECT: constant template with named placeholders
logger.LogInformation("Booking {BookingId} created for flight {FlightId}", booking.Id, booking.FlightId);

// ❌ WRONG: exception text concatenated, so the stack trace and type are lost
logger.LogError("Payment failed: " + ex.Message);

// ✅ CORRECT: exception passed as the first argument
logger.LogError(ex, "Payment {PaymentId} could not be captured", paymentId);

// ❌ WRONG: log and rethrow at every layer produces the same failure many times
catch (Exception ex) { logger.LogError(ex, "Failed"); throw; }  // repeated in repository, handler, controller

// ✅ CORRECT: log once at the boundary that handles the exception
app.UseExceptionHandler();   // central handler logs and maps to ProblemDetails

// ❌ WRONG: personal data written directly to the log
logger.LogInformation("Registered {Email} with passport {PassportNumber}", email, passport);

// ✅ CORRECT: log an ID; classify anything else so redaction applies
logger.PassengerRegistered(passenger.Id, email);   // email parameter marked [Pii]

// ❌ WRONG: whole request serialized into the log (secrets, PII, large payloads)
logger.LogDebug("Request: {Request}", JsonSerializer.Serialize(request));

// ✅ CORRECT: only the identifying fields needed to diagnose
logger.LogDebug("Handling {RequestName} for flight {FlightId}", nameof(request), request.FlightId);

// ❌ WRONG: expected validation failure logged as Error, which pollutes error-rate alerts
logger.LogError("Seat {SeatNumber} already reserved", seatNumber);

// ✅ CORRECT: a handled business outcome is Warning or Information
logger.LogWarning("Seat {SeatNumber} already reserved on flight {FlightId}", seatNumber, flightId);

// ❌ WRONG: TimeSpan.Seconds is only the seconds component (0-59), so a 61 s request reports 1
if (elapsed.Seconds > 3) logger.LogWarning("Slow request took {Seconds} s", elapsed.Seconds);

// ✅ CORRECT: use the Total* property for the whole duration
if (elapsed.TotalSeconds > 3) logger.LogWarning("Slow request took {Seconds:N1} s", elapsed.TotalSeconds);

// ❌ WRONG: expensive argument computed even when the level is off
logger.LogDebug("State: {State}", BuildExpensiveDump(order));

// ✅ CORRECT: guard the computation (or move it into a generated method with a cheap argument)
if (logger.IsEnabled(LogLevel.Debug))
    logger.LogDebug("State: {State}", BuildExpensiveDump(order));

// ❌ WRONG: Serilog registered without forwarding, so the OpenTelemetry provider receives nothing
builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

// ✅ CORRECT: forward entries to the other registered providers
builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration), writeToProviders: true);
```

---

## Agent Gotchas

1. Agents write `$"..."` strings into `LogInformation`; analyzer CA2254 flags this, and the properties are lost.
2. Agents place the exception inside the message instead of the exception parameter, so no stack trace is recorded.
3. Agents declare a `[LoggerMessage]` method on a non-partial class, or forget `static` on an extension-style method; the generator then reports an error or generates nothing.
4. Agents give `[LoggerMessage]` placeholders names that do not match the parameter names, or omit a parameter for a placeholder.
5. Agents reuse the same `EventId` for different messages in one project, which breaks filtering by ID.
6. Agents log request bodies and DTOs "for debugging", leaking PII and secrets.
7. Agents assume `EnableRedaction` scrubs any string; it only applies to classified parameters.
8. Agents add Serilog and OpenTelemetry logging together without `writeToProviders`, producing silent exports or duplicates.
9. Agents add `BeginScope` with a formatted string; use a dictionary so each value becomes a property.
10. Agents use `Seconds` instead of `TotalSeconds`, or `DateTime.Now` in timing code; use `Stopwatch.GetElapsedTime` or `TimeProvider`.
11. Agents mock `ILogger` with a substitute and verify `Log` calls; use `FakeLogger<T>` instead.

## Prerequisites

- .NET 10 SDK; `Microsoft.Extensions.Logging` is part of the default host
- `OpenTelemetry.Extensions.Hosting` and `OpenTelemetry.Exporter.OpenTelemetryProtocol` for OTLP log export
- `Microsoft.Extensions.Telemetry` and `Microsoft.Extensions.Compliance.Redaction` for redaction and sampling
- `Microsoft.Extensions.Diagnostics.Testing` in test projects
- A collector or backend that accepts OTLP logs (for example the OpenTelemetry Collector forwarding to Loki)

## Knowledge Sources

This skill paraphrases the following sources:

- Microsoft Learn, "Compile-time logging source generation": `[LoggerMessage]` rules and generated code.
- Microsoft Learn, "High-performance logging": why generated loggers avoid boxing and repeated parsing.
- Microsoft Learn, "Data redaction in .NET": taxonomies, `AddRedaction`, `EnableRedaction`, HMAC and erasing redactors.
- Microsoft Learn, "Log sampling in .NET": probabilistic and trace-based samplers.
- OpenTelemetry .NET documentation, logs: `AddOpenTelemetry` options and OTLP export.
- Serilog documentation, ASP.NET Core integration: `UseSerilog` and `writeToProviders`.
- Microsoft Learn, "Test with fake logging" (`Microsoft.Extensions.Diagnostics.Testing`): `FakeLogger` and `FakeLogCollector`.

Not independently verified here: exact option names on `SetHmacRedactor`, the sampler overloads, and classification attributes on `[LoggerMessage]` parameters in the latest package versions; confirm against the version you install.

## Related Skills

- [open-telemetry](open-telemetry.md) - Traces, metrics, and the full OpenTelemetry pipeline
- [audit](audit.md) - Durable change history, separate from logs
- [problem-details](../../dotnet-api/references/problem-details.md) - Mapping handled exceptions to HTTP responses
- [mediatr](../../dotnet-api/references/mediatr.md) - Pipeline behaviors and ordering
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Hosting the API in tests

## References

- [Microsoft Learn: Compile-time logging source generation](https://learn.microsoft.com/dotnet/core/extensions/logger-message-generator)
- [Microsoft Learn: Logging in .NET](https://learn.microsoft.com/dotnet/core/extensions/logging)
- [Microsoft Learn: Data redaction in .NET](https://learn.microsoft.com/dotnet/core/extensions/data-redaction)
- [Microsoft Learn: Log sampling in .NET](https://learn.microsoft.com/dotnet/core/extensions/log-sampling)
- [OpenTelemetry .NET logs](https://opentelemetry.io/docs/languages/dotnet/logs/)
- [Serilog for ASP.NET Core](https://github.com/serilog/serilog-aspnetcore)
