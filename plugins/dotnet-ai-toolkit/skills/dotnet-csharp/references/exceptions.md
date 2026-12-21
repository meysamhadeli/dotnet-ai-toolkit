| Field | Value |
| --- | --- |
| name | exceptions |
| description | Exception design and handling in C# 14+ and .NET 10+: returning results for expected failures, choosing exception types, custom domain exceptions, guard clauses, throw versus throw ex, exception filters, wrapping with inner exceptions, ExceptionDispatchInfo, IExceptionHandler mapping to ProblemDetails, and OperationCanceledException handling. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.AspNetCore.Diagnostics (IExceptionHandler, shared framework), xunit |
| source | Microsoft Learn - best practices for exceptions, exception-handling statements, ExceptionDispatchInfo, IExceptionHandler; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Exceptions

## Overview

Two kinds of failure exist. Expected outcomes (a record is missing, input is invalid, a seat is taken) are normal business flow and belong in return values. Exceptional conditions (a bug, a broken invariant, an unavailable dependency, a cancelled operation) interrupt the current operation and belong in exceptions. Mixing the two makes code slow and hard to test.

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Input wrong, entity not found, rule violated | Return a result or a `Try...` method | Expected, cheap |
| Programming error, invalid argument | Throw `ArgumentException` family or `InvalidOperationException` | Caller must be fixed |
| Dependency down, timeout, unexpected state | Throw and let it propagate | Handled at one boundary |
| Business rule that callers must distinguish | Custom domain exception | Mapped once to HTTP |
| Validate arguments | `ThrowIfNull` and friends | Correct type and parameter name |
| Rethrow in a catch | `throw;` | Preserves stack trace |
| Stored exception rethrown later | `ExceptionDispatchInfo` | Preserves original stack |

## Quick Reference

| Concern | Syntax | Notes |
| --- | --- | --- |
| Null argument | `ArgumentNullException.ThrowIfNull(x)` | Uses the caller's parameter name |
| Blank string | `ArgumentException.ThrowIfNullOrWhiteSpace(s)` | |
| Range | `ArgumentOutOfRangeException.ThrowIfNegativeOrZero(n)` | |
| Rethrow | `throw;` | Never `throw ex;` |
| Filter | `catch (X ex) when (cond)` | Runs before unwinding |
| Keep stack | `ExceptionDispatchInfo.Capture(ex).Throw()` | Rethrow from elsewhere |

## Result Type for Expected Failures

```csharp
public readonly record struct Error(string Code, string Message);

public readonly struct Result<T>
{
    private readonly T? _value;

    private Result(T value) { _value = value; IsSuccess = true; Error = default; }
    private Result(Error error) { Error = error; }

    public bool IsSuccess { get; }
    public Error Error { get; }

    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Result failed with {Error.Code}; it has no value");

    public static Result<T> Success(T value) => new(value);
    public static Result<T> Failure(Error error) => new(error);

    public static implicit operator Result<T>(T value) => Success(value);
    public static implicit operator Result<T>(Error error) => Failure(error);

    public TOut Match<TOut>(Func<T, TOut> ok, Func<Error, TOut> failed) =>
        IsSuccess ? ok(_value!) : failed(Error);
}
```

A service returns the result; the endpoint maps it once at the edge:

```csharp
public sealed class OrderService(IOrderStore store)
{
    public async Task<Result<OrderDto>> GetAsync(long id, CancellationToken ct)
    {
        var order = await store.FindAsync(id, ct);
        return order is null
            ? new Error("order.not_found", $"Order {id} does not exist")
            : new OrderDto(order.Id, order.Number);
    }
}

public sealed record OrderDto(long Id, string Number);

app.MapGet("/orders/{id:long}", async (long id, OrderService orders, CancellationToken ct) =>
{
    var result = await orders.GetAsync(id, ct);
    return result.Match<IResult>(
        ok: order => TypedResults.Ok(order),
        failed: error => error.Code == "order.not_found"
            ? TypedResults.NotFound()
            : TypedResults.Problem(detail: error.Message, statusCode: 400));
});
```

## Choosing Exception Types

| Throw | When |
| --- | --- |
| `ArgumentNullException`, `ArgumentException`, `ArgumentOutOfRangeException` | Caller passed a bad argument |
| `InvalidOperationException` | Object state does not allow the call |
| `ObjectDisposedException` | Used after disposal |
| `NotSupportedException` | Operation is intentionally unsupported |
| Custom domain exception | Business rule violated and callers must distinguish it |
| Never | `Exception`, `ApplicationException`, `SystemException`, `NullReferenceException` |

## Custom Exceptions

Create one only when callers catch or map it specifically. Seal leaf types, carry data in properties, and keep messages safe to show.

```csharp
public abstract class DomainException(string message, Exception? inner = null)
    : Exception(message, inner);

public sealed class NotFoundException(string resource, object key)
    : DomainException($"{resource} '{key}' was not found")
{
    public string Resource { get; } = resource;
    public object Key { get; } = key;
}

public sealed class ConflictException(string message, Exception? inner = null)
    : DomainException(message, inner);
```

Binary serialization constructors are obsolete and not needed.

## Guard Clauses

```csharp
public Order Create(string number, int quantity, DateTimeOffset placedAt)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(number);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(quantity, 1_000);

    return new Order(number, quantity, placedAt);
}
```

## Catching Correctly

### `throw;` versus `throw ex;`

```csharp
try
{
    await gateway.ChargeAsync(order, ct);
}
catch (PaymentException ex) when (ex.IsTransient)
{
    logger.LogWarning(ex, "Transient payment failure for order {OrderId}", order.Id);
    throw;                      // keeps the original stack trace
}
```

`throw ex;` resets the stack trace to the current line, and analyzer CA2200 flags it.

### Exception filters

A filter runs before the stack unwinds. If it returns false, the exception continues as if the catch did not exist, with the stack intact.

```csharp
try
{
    await client.SendAsync(request, ct);
}
catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests)
{
    return Result<Response>.Failure(new Error("upstream.busy", "Try again shortly"));
}
```

### Wrapping and inner exceptions

Wrap only to add context, and always pass the original as the inner exception:

```csharp
try { await repository.SaveAsync(order, ct); }
catch (DbUpdateException ex) when (IsUniqueViolation(ex))
{
    throw new ConflictException($"Order {order.Number} already exists", ex);
}
```

### ExceptionDispatchInfo

To rethrow an exception later, from outside its catch block, and keep its original stack:

```csharp
using System.Runtime.ExceptionServices;

ExceptionDispatchInfo? captured = null;
try { Work(); }
catch (Exception ex) { captured = ExceptionDispatchInfo.Capture(ex); }

Cleanup();
captured?.Throw();
```

## Global Handling in ASP.NET Core

Map domain exceptions to ProblemDetails once, in an `IExceptionHandler`. Response shape is covered in [problem-details](../../dotnet-api/references/problem-details.md).

```csharp
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

internal sealed class DomainExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<DomainExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title) = exception switch
        {
            NotFoundException => (StatusCodes.Status404NotFound, "Resource not found"),
            ConflictException => (StatusCodes.Status409Conflict, "Conflict"),
            _ => (0, "")
        };

        if (status == 0) return false;

        logger.LogInformation(exception, "Handled domain exception {Type}", exception.GetType().Name);
        httpContext.Response.StatusCode = status;

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails { Status = status, Title = title, Detail = exception.Message }
        });
    }
}

// Program.cs
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<DomainExceptionHandler>();
app.UseExceptionHandler();
```

Expose `exception.Message` only for exceptions designed to be shown. Everything else gets a generic 500.

## Cancellation

Cancellation is a normal outcome. Do not log it as an error and do not convert it into a failure result.

```csharp
try
{
    await ProcessAsync(ct);
}
catch (OperationCanceledException) when (ct.IsCancellationRequested)
{
    logger.LogInformation("Processing cancelled by the caller");
    throw;
}
catch (OperationCanceledException)
{
    throw new TimeoutException("An inner operation timed out");
}
```

`TaskCanceledException` derives from `OperationCanceledException`; catch the base type. See [async-programming](async-programming.md).

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: throw ex resets the stack trace
try { Process(); } catch (Exception ex) { logger.LogError(ex, "failed"); throw ex; }

// ✅ CORRECT: throw; preserves the original stack
try { Process(); } catch (Exception ex) { logger.LogError(ex, "failed"); throw; }

// ❌ WRONG: empty catch hides every failure
try { await SaveAsync(order, ct); } catch { }

// ✅ CORRECT: handle one case, let the rest propagate
try { await SaveAsync(order, ct); }
catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Result<Order>.Failure(new Error("order.duplicate", "Already exists")); }

// ❌ WRONG: exceptions as control flow for expected input
int quantity;
try { quantity = int.Parse(text); } catch (FormatException) { quantity = 1; }

// ✅ CORRECT: Try pattern
if (!int.TryParse(text, out var quantity)) quantity = 1;

// ❌ WRONG: cancellation logged as an error
catch (Exception ex) { logger.LogError(ex, "Failed"); }

// ✅ CORRECT: exclude cancellation
catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Failed"); throw; }

// ❌ WRONG: returns internals to the client
return Results.Problem(ex.ToString());

// ✅ CORRECT: generic message; details go to logs
return Results.Problem("An unexpected error occurred.");
```

## Agent Gotchas

1. Agents write `throw ex;` or `throw new Exception(ex.Message)`, losing the stack and the inner exception.
2. Agents add `catch (Exception) { }` "to be safe"; remove it or handle a specific case.
3. Agents use exceptions for validation and not-found cases, then wrap the API in a global try/catch.
4. Agents log `OperationCanceledException` as an error during shutdown or client disconnect.
5. Agents return `ex.Message` or stack traces in API responses.
6. Agents create an exception type for every error; add one only when a caller must distinguish it.
7. Agents forget that async methods report exceptions on the returned task; tests need `ThrowsAsync` and an `await`.

## Prerequisites

- .NET 10+ SDK with C# 14++
- ASP.NET Core for `IExceptionHandler`

## Knowledge Sources

Paraphrased from Microsoft Learn: "Best practices for exceptions", "Exception-handling statements", "ExceptionDispatchInfo", and "Handle errors in ASP.NET Core". Exact stack frame output depends on JIT inlining; not verified here.

## Related Skills

- [resources-and-disposal](resources-and-disposal.md) - `using` and disposal rules
- [pattern-matching](pattern-matching.md) - Result hierarchies and switch expressions
- [async-programming](async-programming.md) - Cancellation and async exceptions
- [problem-details](../../dotnet-api/references/problem-details.md) - Error responses
- [logging](../../dotnet-api/references/logging.md) - Logging exceptions once

## References

- [Microsoft Learn: Best practices for exceptions](https://learn.microsoft.com/dotnet/standard/exceptions/best-practices-for-exceptions)
- [Microsoft Learn: Exception-handling statements](https://learn.microsoft.com/dotnet/csharp/language-reference/statements/exception-handling-statements)
- [Microsoft Learn: Handle errors in ASP.NET Core](https://learn.microsoft.com/aspnet/core/fundamentals/error-handling)
