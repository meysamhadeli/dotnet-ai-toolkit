| Field | Value |
| --- | --- |
| name | problem-details |
| description | RFC 9457 problem details for ASP.NET Core .NET 10+: AddProblemDetails, chained IExceptionHandler implementations for validation, domain and unexpected errors, IProblemDetailsService, CustomizeProblemDetails, status code pages, and tests for error contracts. Use when standardizing error responses. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | None (FluentValidation optional) |
| source | Microsoft Learn ASP.NET Core 10 error handling docs; Milan Jovanovic; RFC 9457; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Problem Details

## Overview

RFC 9457 defines a machine-readable error body served as `application/problem+json` with `type`, `title`, `status`, `detail`, and `instance`, plus optional extension members. ASP.NET Core implements it through `AddProblemDetails`, `IProblemDetailsService`, and `IExceptionHandler`. Every error from the API, whether a thrown exception, a 404, or a validation failure, should come out in this one shape.

Rules of the design:

- Throw exceptions for unexpected or exceptional business failures, and map them in handlers, not in endpoints.
- Return `TypedResults.Problem` or `ValidationProblem` for expected failures that the caller should branch on.
- Never expose stack traces or internal messages for 5xx responses.

Version facts: `IExceptionHandler` arrived in .NET 8. From .NET 10 the exception handler middleware no longer logs or emits diagnostics for exceptions that an `IExceptionHandler` handles (returns `true`). `ExceptionHandlerOptions.SuppressDiagnosticsCallback` restores the .NET 8 and 9 behavior. Minimal API validation error responses can be customized through `IProblemDetailsService` too.

Related: validation rules in [fluent-validation](fluent-validation.md), endpoint result types in [minimal-api-endpoint](minimal-api-endpoint.md), logging in [logging](../../dotnet-api/references/logging.md).

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Services | `AddProblemDetails()` | Enables `IProblemDetailsService` and default writers |
| Pipeline | `UseExceptionHandler()` then `UseStatusCodePages()` | Exception handler first, as early as possible |
| Unhandled and domain errors | Chain of `IExceptionHandler` | First handler returning `true` wins |
| Add trace id, instance | `CustomizeProblemDetails` | Applies to every generated problem |
| Expected failures | `TypedResults.Problem(...)` | No exception cost |
| Validation failures | `TypedResults.ValidationProblem(errors)` | 400 with an `errors` dictionary |
| Empty 4xx and 5xx bodies | `UseStatusCodePages()` | Fills in a problem body for bare status codes |
| Controllers | `ClientErrorMapping`, `ProblemDetailsFactory` | Same shape through MVC |

## Structure

```
src/Orders/
├── Common/
│   └── Errors/
│       ├── DomainException.cs
│       ├── NotFoundException.cs
│       ├── ValidationExceptionHandler.cs
│       ├── DomainExceptionHandler.cs
│       ├── GlobalExceptionHandler.cs
│       └── ProblemDetailsExtensions.cs
└── Program.cs
```

## Template: Exception Types

```csharp
public abstract class DomainException(string message, string code, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}

public sealed class NotFoundException(string resource, object key)
    : DomainException($"{resource} '{key}' was not found.", "resource_not_found");

public sealed class BusinessRuleException(string message, string code) : DomainException(message, code);
```

## Template: Registration and Pipeline

```csharp
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        var problem = context.ProblemDetails;
        problem.Instance ??= $"{context.HttpContext.Request.Method} {context.HttpContext.Request.Path}";
        problem.Extensions["traceId"] = Activity.Current?.TraceId.ToString() ?? context.HttpContext.TraceIdentifier;
    };
});

// Registration order is execution order: specific handlers first, fallback last
builder.Services.AddExceptionHandler<ValidationExceptionHandler>();
builder.Services.AddExceptionHandler<DomainExceptionHandler>();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
```

A bare `app.UseExceptionHandler()` relies on `AddProblemDetails()` being registered, since there is no error path to re-execute.

## Template: Chained Exception Handlers

Each handler owns one concern and returns `false` for exceptions it does not recognize.

```csharp
public sealed class ValidationExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not ValidationException validation) return false;

        var errors = validation.Errors
            .GroupBy(e => e.PropertyName)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());

        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;

        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ValidationProblemDetails(errors)
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
                Title = "One or more validation errors occurred.",
                Status = StatusCodes.Status400BadRequest,
            },
        });
    }
}

public sealed class DomainExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not DomainException domain) return false;

        var (status, title) = domain switch
        {
            NotFoundException => (StatusCodes.Status404NotFound, "Resource not found"),
            _ => (StatusCodes.Status422UnprocessableEntity, "Business rule violated"),
        };

        httpContext.Response.StatusCode = status;

        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = domain.Message,
                Extensions = { ["code"] = domain.Code },
            },
        });
    }
}

public sealed class GlobalExceptionHandler(IProblemDetailsService problems, ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        logger.LogError(exception, "Unhandled exception for {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;

        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "An unexpected error occurred",
                Detail = "Contact support with the trace id.",
            },
        });
    }
}
```

Using `IProblemDetailsService` instead of `WriteAsJsonAsync` keeps content negotiation and `CustomizeProblemDetails` working, and honors a client that does not accept JSON.

## Template: Expected Failures Without Exceptions

```csharp
private static async Task<Results<Ok<OrderResponse>, NotFound<ProblemDetails>, Conflict<ProblemDetails>>> Cancel(
    Guid id, IOrderService orders, CancellationToken ct)
{
    return await orders.CancelAsync(id, ct) switch
    {
        { IsNotFound: true } => TypedResults.NotFound(new ProblemDetails { Title = "Order not found", Status = 404 }),
        { IsAlreadyShipped: true } => TypedResults.Conflict(new ProblemDetails { Title = "Order already shipped", Status = 409 }),
        var ok => TypedResults.Ok(ok.Order),
    };
}

// Inline problem with extension members
return TypedResults.Problem(
    title: "Seat unavailable",
    detail: $"Seat {seat} was taken.",
    statusCode: StatusCodes.Status409Conflict,
    type: "https://api.example.com/errors/seat-unavailable",
    extensions: new Dictionary<string, object?> { ["seat"] = seat });
```

Use exceptions for the unexpected and typed results for outcomes the caller routinely handles. Exceptions are slower and noisier in telemetry.

## Template: Controllers

```csharp
builder.Services.AddControllers().ConfigureApiBehaviorOptions(options =>
{
    options.ClientErrorMapping[StatusCodes.Status404NotFound].Link = "https://api.example.com/errors/not-found";
});

// In an action
return Problem(title: "Invalid order", detail: "Lines cannot be empty.", statusCode: StatusCodes.Status422UnprocessableEntity);
```

## Edge Cases

- If the response has already started, the handler cannot change the status. Check `httpContext.Response.HasStarted` and rethrow or abort.
- Handlers run in registration order. A broad `Exception` handler registered first shadows all others.
- Set CORS headers in middleware that runs before the exception handler, so error responses keep them.
- `OperationCanceledException` from an aborted request is not a server fault. Return `true` without writing a body and log at debug.
- Behavior for clients with unusual `Accept` headers is unverified. Test the body for each client type.
- `ProblemDetails.Extensions` serialization depends on the JSON options in `ConfigureHttpJsonOptions`, so custom converters apply.
- Do not put `exception.Message` in `Detail` for 5xx. Domain messages written for end users are fine for 4xx.

## Testing

```csharp
public sealed class ErrorContractTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private HttpClient CreateClient(Exception toThrow) => factory.WithWebHostBuilder(b =>
        b.ConfigureTestServices(services =>
            services.AddScoped<IOrderService>(_ => new ThrowingOrderService(toThrow)))).CreateClient();

    [Fact]
    public async Task NotFoundException_Returns404ProblemJson()
    {
        var client = CreateClient(new NotFoundException("Order", "42"));

        var response = await client.GetAsync($"/api/v1/orders/{Guid.NewGuid()}");
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(404, problem!.Status);
        Assert.Equal("resource_not_found", problem.Extensions["code"]?.ToString());
        Assert.True(problem.Extensions.ContainsKey("traceId"));
    }

    [Fact]
    public async Task UnexpectedException_Returns500_WithoutLeakingDetails()
    {
        var client = CreateClient(new InvalidOperationException("connection string password=secret"));

        var response = await client.GetAsync($"/api/v1/orders/{Guid.NewGuid()}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("secret", body);
        Assert.DoesNotContain("InvalidOperationException", body);
    }

    [Fact]
    public async Task UnknownRoute_Returns404WithProblemBody()
    {
        var response = await factory.CreateClient().GetAsync("/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
```

## Critical Rules

1. Return `application/problem+json` for every error, including 404s and validation failures, so clients parse one shape.
2. Chain focused `IExceptionHandler` classes and end with a fallback, so each exception type has one owner.
3. Write through `IProblemDetailsService`, so customization and content negotiation always apply.
4. Never include stack traces, SQL, or `exception.Message` in 5xx responses, because they leak internals.
5. Log unhandled exceptions with the exception object in the fallback handler. On .NET 10 the middleware does not log handled exceptions.
6. Add `traceId` through `CustomizeProblemDetails`, so support can correlate a response with logs.
7. Place `UseExceptionHandler` first in the pipeline, so it catches errors from later middleware.
8. Use typed results for expected outcomes and exceptions for the unexpected, to keep the hot path cheap.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: Ad hoc error shape per endpoint
return Results.BadRequest(new { error = "bad" });

// ✅ CORRECT: One problem shape produced by the handler or a typed result
return TypedResults.Problem(title: "Invalid order", statusCode: StatusCodes.Status400BadRequest);

// ❌ WRONG: Exception details leaked to the client
return Results.Problem(ex.ToString(), statusCode: 500);

// ✅ CORRECT: In the fallback IExceptionHandler, generic message, details stay in logs
logger.LogError(ex, "Unhandled error for {Path}", path);
return TypedResults.Problem(title: "Unexpected error", statusCode: 500);

// ❌ WRONG: Logging only the message, so the stack trace is lost
logger.LogError(ex.Message);

// ✅ CORRECT: Log the exception object with context
logger.LogError(ex, "Failed to cancel booking {BookingId}", bookingId);

// ❌ WRONG: One giant middleware with try/catch and a switch for every type
app.Use(async (ctx, next) => { try { await next(); } catch (Exception ex) { /* switch on 20 types */ } });

// ✅ CORRECT: Small chained handlers registered with AddExceptionHandler
builder.Services.AddExceptionHandler<ValidationExceptionHandler>();
builder.Services.AddExceptionHandler<DomainExceptionHandler>();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// ❌ WRONG: Writing JSON manually, bypassing customization
await httpContext.Response.WriteAsJsonAsync(new ProblemDetails { Status = 500 }, ct);

// ✅ CORRECT: Use IProblemDetailsService
await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem });

// ❌ WRONG: Catching exceptions in every endpoint
try { await orders.CancelAsync(id, ct); } catch (Exception) { return TypedResults.BadRequest(); }

// ✅ CORRECT: Let the exception handler map it
await orders.CancelAsync(id, ct);

// ❌ WRONG: Treating a client abort as a server error
catch (OperationCanceledException) { return TypedResults.Problem(statusCode: 500); }

// ✅ CORRECT: Ignore cancellation caused by the request token
if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested) return true;
```

---

## Agent Gotchas

1. Agents write one `UseExceptionHandler(app => ...)` lambda with `WriteAsJsonAsync`. Use `IExceptionHandler` plus `IProblemDetailsService`.
2. Agents forget `AddProblemDetails()`, so `IProblemDetailsService` cannot be resolved and `UseStatusCodePages` stays plain text.
3. Agents register the catch-all handler first. Registration order is execution order.
4. Agents put `exception.Message` into `Detail` for 500 responses.
5. Agents return `400` for business rule failures. Use `422` for semantic rule violations and `409` for state conflicts.
6. Agents hand-build `type` as a random string. Use an absolute URI you control, or the RFC 9110 link for generic statuses.
7. Agents add `app.UseDeveloperExceptionPage()` in all environments. Only enable it in development.
8. Agents add a `LogLevel.None` override for `ExceptionHandlerMiddleware` on .NET 10. The default already suppresses diagnostics for handled exceptions, so remove that override.

## Prerequisites

- .NET 10+ SDK
- Logging configured, see [logging](../../dotnet-api/references/logging.md)
- A domain exception hierarchy or a result type

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "Handle errors in ASP.NET Core" (IExceptionHandler, SuppressDiagnosticsCallback; checked against the live page)
- Microsoft Learn, "Breaking change: Exception diagnostics are suppressed when IExceptionHandler.TryHandleAsync returns true" (.NET 10)
- Microsoft Learn, "Handle errors in ASP.NET Core APIs" (ASP.NET Core 10)
- Milan Jovanovic, "Global Error Handling in ASP.NET Core" (milanjovanovic.tech)
- IETF, RFC 9457 "Problem Details for HTTP APIs"
- Code Maze, "Using the ProblemDetails Class in ASP.NET Core Web API" (code-maze.com)

## Related Skills

- [minimal-api-endpoint](minimal-api-endpoint.md) - Typed validation and problem results
- [api-controller](api-controller.md) - Controller error responses
- [openapi](openapi.md) - Documenting error responses
- [fluent-validation](fluent-validation.md) - Source of validation exceptions
- [logging](../../dotnet-api/references/logging.md) - Structured error logging
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Error contract tests

## References

- [Handle errors in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/error-handling)
- [Handle errors in ASP.NET Core APIs](https://learn.microsoft.com/en-us/aspnet/core/web-api/handle-errors)
- [RFC 9457: Problem Details for HTTP APIs](https://www.rfc-editor.org/rfc/rfc9457)
- [What's new in ASP.NET Core 10](https://learn.microsoft.com/en-us/aspnet/core/release-notes/aspnetcore-10.0)
