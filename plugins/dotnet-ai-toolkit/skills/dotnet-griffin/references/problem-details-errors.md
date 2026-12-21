| Field | Value |
| --- | --- |
| name | problem-details-errors |
| description | Griffin.ProblemDetails and Griffin.Core exceptions: which exception maps to which HTTP status, the RFC 7807 response shape, gRPC exception mapping, and known limits such as AppException always returning 400. Use when a handler needs to return an error to a client. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.ProblemDetails, Griffin.Core |
| source | Griffin src/ProblemDetails/README.md and src/Core/README.md |
| verified_with | Griffin source (local checkout); .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Problem Details and Errors

## Overview

Handlers throw Griffin exceptions. `UseCustomProblemDetails` converts them into RFC 7807 `application/problem+json` responses with a fixed status for each type. An exception that is not in the map becomes HTTP 500. The mapping table below comes from the Griffin ProblemDetails README. General guidance is in [problem-details](../../dotnet-api/references/problem-details.md).

## Quick Reference

| Exception (Griffin.Core) | HTTP status | Use for |
| --- | --- | --- |
| `NotFoundException` | 404 | Missing resource |
| `ConflictException` | 409 | State conflict |
| `BadRequestException` | 400 | Malformed request |
| `ValidationException` | 400, fixed by its only constructor | Input failure (see [validation-behavior](validation-behavior.md)) |
| `DomainException` | 500 (no mapping) | Do not use for a client error. Throw `BadRequestException` instead. |
| `AppException` | Always 400 | Do not rely on it for other statuses |
| `DbUpdateConcurrencyException` | 409 | EF Core concurrency conflict |
| `RpcException` | 400 over HTTP | gRPC call failure |
| `InternalServerException` | 500 | Explicit server-side failure, same result as an unmapped exception |
| `CustomException` (base type) | Not mapped by type | Carries a `StatusCode` that the mapping ignores, except on `ValidationException` |
| `AggregateNotFoundException` | 500 (no mapping) | Convert to `NotFoundException` inside the handler |
| Any other exception | 500 | Unexpected failure |

## Decision Guide

| Situation | Throw |
| --- | --- |
| Resource identifier does not exist | `NotFoundException` |
| Command conflicts with current state | `ConflictException` |
| Request shape is wrong and no validator caught it | `BadRequestException` |
| Business rule fails inside an aggregate | `BadRequestException` or `ConflictException` (`DomainException` returns 500) |
| EF Core concurrency token mismatch | Let `DbUpdateConcurrencyException` surface (409) |
| Unexpected infrastructure failure | Let it throw (500) and log it |
| Domain rule needs a 409 or 404 | `ConflictException` or `NotFoundException`. `DomainException` ignores the status argument and returns 500. |
| Several input errors at once | Return a validation problem from an endpoint filter. `HandleValidationAsync` raises one `ValidationException` for the first error only. |
| Message handler in Wolverine throws `ValidationException` | The message is moved to an error queue (see Agent Gotchas). No HTTP response is produced. |

## Structure

```
Orders/Features/<Action>/V1/<Verb><Entity>.cs                 // throw in the handler
Orders/Extensions/Infrastructure/InfrastructureExtensions.cs  // AddProblemDetails, UseCustomProblemDetails
```

Griffin source behind the mapping (paths relative to `src/`):

| File | Contains |
| --- | --- |
| `Core/Exception/CustomException.cs` | Base type with message, `HttpStatusCode`, and optional `int? code` |
| `Core/Exception/*.cs` | One type per status, such as `NotFoundException` and `ConflictException` |
| `ProblemDetails/Extensions.cs` | The switch that maps exception types to status, and the status-page handler |
| `Validation/Extensions.cs` | `HandleValidationAsync`, which raises the first error only |
| `EFCore/AppDbContextBase.cs` | Concurrency retry in `SaveChangesAsync` |
| `Wolverine/Extensions.cs` | `OnException<ValidationException>().MoveToErrorQueue()` for messages |
| `Core/Exception/GrpcExceptionInterceptor.cs` | Unary gRPC wrapper that converts every exception to `Internal` |

## Templates

Illustrative template, not sample code.

Handler that throws the Griffin exception matching the failure:

```csharp
internal sealed class CancelOrderCommandHandler(OrdersDbContext db) : ICommandHandler<CancelOrder, Unit>
{
    public async Task<Unit> Handle(CancelOrder command, CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([command.OrderId], cancellationToken)
            ?? throw new NotFoundException($"Order {command.OrderId} was not found.");

        if (order.IsCancelled)
        {
            throw new ConflictException("Order is already cancelled.");
        }

        order.Cancel();
        return Unit.Value;
    }
}
```

Response body for the conflict:

```json
{
  "title": "ConflictException",
  "status": 409,
  "detail": "Order is already cancelled."
}
```

Middleware order. Error handling runs before authentication and before endpoints:

```csharp
var app = builder.Build();
app.UseCustomProblemDetails();
app.UseAuthentication();
app.UseAuthorization();
app.MapMinimalEndpoints();
```

Registration in the same host. The Griffin handlers write nothing unless `IProblemDetailsService` is registered:

```csharp
builder.Services.AddProblemDetails();  // ASP.NET Core call, not defined in Griffin source
```

Domain rule that needs a client status. Use the mapped type, not `DomainException`:

```csharp
if (order.Total > limit)
{
    throw new ConflictException("Order total exceeds the limit for this customer.");
}
```

Helper that raises only the first failure. Use a validation filter when every error must reach the client:

```csharp
public static class ValidationExtensions
{
    public static async Task ValidateOrThrowAsync<T>(this IValidator<T> validator, T request)
    {
        await validator.HandleValidationAsync(request);  // throws ValidationException (400)
    }
}
```

Registration for unary gRPC services. The call is standard ASP.NET Core gRPC and is not exercised in this repo:

```csharp
builder.Services.AddGrpc(options => options.Interceptors.Add<GrpcExceptionInterceptor>());
```

## Edge Cases

- The exception switch order is `ConflictException`, `ValidationException`, `BadRequestException`, `NotFoundException`, `AppException`, `DbUpdateConcurrencyException`, `RpcException`, then a default of 500 (verified in `ProblemDetails/Extensions.cs`). A type that derives from a mapped type matches the first matching arm.
- `DomainException` derives from `CustomException` and defaults its `statusCode` argument to `BadRequest`, yet the switch has no arm for it, so it returns 500 whatever the argument says.
- `CustomException` itself is not mapped, so throwing the base type returns 500.
- `AppException` always returns 400, even when constructed with `HttpStatusCode.Locked` or another status.
- `ValidationException` returns `(int)validationException.StatusCode`. Its only constructor fixes the status at 400.
- `Title` is always the exception type name (`GetType().Name`), such as `ConflictException`, and `Detail` is always the message text.
- No `type`, `instance`, or `code` member is written. `ProblemDetailsWithCode` exists in `Griffin.Core`, but the mapping never uses it.
- A response with no body and a 4xx or 5xx status is converted by `UseStatusCodePages` to `application/problem+json` with `Detail` set to the HTTP reason phrase and `Status` set to the code. There is no `title`.
- `UseStatusCodePages` runs `IProblemDetailsService` when it is registered. Without that service, the status-page handler sets the content type and writes no body.
- In the exception handler, nothing is written when `IExceptionHandlerFeature` is absent or carries no error.
- In Development, `ProblemDetails.Extensions["exception"]` receives the full `ToString()`, including the stack trace.
- `RpcException` maps to 400 only on the HTTP path. On a gRPC call, `GrpcExceptionInterceptor` catches every exception, including an `RpcException`, and rethrows `RpcException` with `StatusCode.Internal` and the message.
- A `DomainException` thrown inside a gRPC handler therefore looks the same to a gRPC client as any other failure: `Internal`.
- `AggregateNotFoundException` carries no status and is not mapped. Its `For<T>(Guid id)` factory takes a `Guid`.
- `UseCustomProblemDetails` registers `UseStatusCodePages` and `UseExceptionHandler`, so it is middleware and belongs before the endpoints. It returns the `WebApplication`.
- Both handlers set `ContentType` to `application/problem+json` before asking `IProblemDetailsService`. A host without `AddProblemDetails()` still returns the content type with an empty body.
- The conflict arm assigns `context.Response.StatusCode` inside the tuple expression, so the switch arm has a side effect on the response.
- The switch reads from `IExceptionHandlerFeature.Error`. A middleware placed after `UseExceptionHandler` that catches the exception first leaves no feature and no response body.
- `statusCode` on `ProblemDetailsContext` is not set in the status-pages handler beyond `Detail` and `Status`, so the trace id and instance from the default service are whatever ASP.NET Core fills in.
- The Development `exception` extension uses `exceptionType.ToString()`, which includes the stack trace and any inner exception messages.
- `UseCustomProblemDetails` writes no `errors` dictionary for `ValidationException`. A client that expects field errors must map the message itself.
- `ProblemDetailsWithCode` is a `ProblemDetails` subclass in `Griffin.Core` that carries a code. It is not referenced by the middleware and not a return type of any handler.
- The exception handler swallows nothing: after writing the problem details it returns normally, and the exception is considered handled.

## Testing

- Assert the status code and the `application/problem+json` content type for each exception path.
- Assert the `detail` text only when the message is part of the contract.
- Assert that an unmapped exception returns 500 and that the real cause is logged on the server.

### Concrete test approach

- Use a `TestWriteBase` fixture (see [testbase-integration-tests](testbase-integration-tests.md)), and send requests with `Fixture.HttpClient`.
- For each mapped exception, assert the status code, `application/problem+json` in `Content.Headers.ContentType`, and the `title` and `detail` fields of the JSON body.
- Add a characterization test that pins `DomainException` to 500. A future mapping change then fails a test.
- For a routing 404, assert `detail` is `Not Found` and no `title` is present. This is read from source and unverified at runtime.
- Handler-level tests with `Assert.ThrowsAsync<NotFoundException>` around `Fixture.SendAsync` are unverified. The tracking wrapper may change the exception type.
- Assert `title` equals the exception type name (`ConflictException`), not a phrase. The mapping sets `Title` from `GetType().Name`.
- Assert the `ValidationException` status is 400 for a validation failure. Do not expect a `code` value in the body; the mapping never writes `Code`.
- Add one test per row of the Quick Reference that maps to a non-500 status.
- Add a characterization test that `new DomainException("x", HttpStatusCode.Conflict)` still returns 500. A future mapping change then fails the test.
- For a routing 404, send a path that does not exist and assert `status` 404 and `detail` `Not Found`.
- For gRPC, call through `Fixture.Channel` and assert `StatusCode.Internal` for any unary exception, including a Griffin one.
- Do not assert server logs from the handler. The Griffin handler has no logger (source), so only your own code logs.

```csharp
var response = await Fixture.HttpClient.PostAsJsonAsync($"/orders/{orderId}/cancel", new { });
var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

Assert.Equal(StatusCodes.Status409Conflict, (int)response.StatusCode);
Assert.NotNull(problem);
Assert.Equal("ConflictException", problem.Title);
```

## Critical Rules

1. Throw the Griffin exception whose status you need. Prefer `ConflictException` or `NotFoundException` when the status matters.
2. Call `UseCustomProblemDetails` before authentication and before endpoints.
3. Keep secrets and internal identifiers out of messages, because `detail` carries the message text.
4. Expect 500 for any unmapped exception. The Griffin handler does not log, so log the cause yourself.
5. Register `GrpcExceptionInterceptor` on unary gRPC services. It turns every unary exception into `RpcException` with `Internal`, so no Griffin status reaches the client.
6. Do not throw `DomainException` for a client-facing rule. It has no mapping and returns 500.
7. Convert `AggregateNotFoundException` into `NotFoundException` in the handler. It has no mapping and returns 500.
8. Keep `AppException` for 400 responses. The mapping always sets 400, whatever status it is given.
9. Use `ValidationException` only for input failures. Its constructor fixes the status at 400.
10. Call `UseCustomProblemDetails` on `WebApplication`. It extends `WebApplication`, not `IApplicationBuilder`.
11. Register `AddProblemDetails()` in the same host. Without `IProblemDetailsService`, the Griffin handlers write nothing.
12. Use the mapped exception type for the status you need. The mapping ignores `CustomException.StatusCode` except on `ValidationException`.
13. Do not put a stable error code in the body through `code`. The mapping never writes it. Add a custom field in your own response if a client needs one.
14. Throw `ValidationException` only from input checks, and expect one message. `HandleValidationAsync` raises the first error only.
15. Convert `AggregateNotFoundException` before it leaves the handler. `AggregateNotFoundException.For<T>` takes a `Guid`, so string ids do not compile.
16. Keep exception messages free of secrets. The message becomes `detail` for every status, including 500.
17. Do not rely on `DbUpdateConcurrencyException` for a 409 in normal flows. `AppDbContextBase.SaveChangesAsync` catches it once, refreshes the original values, and saves again. Only a deleted row rethrows.
18. Expect the `exception` extension only in Development. It holds the full `ToString()`, so never enable it in production.
19. Expect `title` to be the type name. Do not use it as a localized message; it is `GetType().Name`.
20. Do not depend on `type` or `instance` members in the response. The mapping writes neither.
21. Let `DbUpdateConcurrencyException` surface from the context. It maps to 409, but only when the row was deleted and the refresh retry throws.

## Anti-Patterns

❌ WRONG: `throw new AppException("Locked", HttpStatusCode.Locked)` and expecting 423.

✅ CORRECT: a Griffin exception that maps to the status you need, or a documented 400.

❌ WRONG: reading `title` as a human-readable sentence.

```csharp
// The client expects "Order already cancelled" but receives "ConflictException"
```

✅ CORRECT: read `detail` for the message and `status` for the code; treat `title` as the exception type.

❌ WRONG: relying on `code` from `CustomException` in the response body.

```csharp
throw new ConflictException("Order is already cancelled.", code: 42);  // code is never written
```

✅ CORRECT: add a machine-readable field in your own response when clients need one.

❌ WRONG: returning `Results.Problem(...)` by hand in every endpoint.

✅ CORRECT: throw the Griffin exception and let the middleware build the response.

❌ WRONG: a message that carries a connection string or a token.

✅ CORRECT: a message that names the business failure, such as "Order is already cancelled."

❌ WRONG: a `DomainException` expecting 400.

```csharp
throw new DomainException("Item is already reserved.");  // returns 500
```

✅ CORRECT: a mapped exception.

```csharp
throw new BadRequestException("Item is already reserved.");  // returns 400
```

❌ WRONG: an aggregate lookup that throws `AggregateNotFoundException` and expects 404.

```csharp
throw AggregateNotFoundException.For<Order>(orderId);  // returns 500
```

✅ CORRECT: a mapped exception with the same message.

```csharp
throw new NotFoundException($"Order {orderId} was not found.");  // returns 404
```

❌ WRONG: a gRPC handler throws `RpcException` with `StatusCode.NotFound` and expects the client to see NotFound.

```csharp
throw new RpcException(new Status(StatusCode.NotFound, "Order not found."));  // becomes Internal with the interceptor
```

✅ CORRECT: assert the status the client receives in an end-to-end gRPC test, and do not rely on the handler's status.

❌ WRONG: `DomainException` with a 409 status, expecting 409.

```csharp
throw new DomainException("Seat is already held.", HttpStatusCode.Conflict);  // returns 500
```

✅ CORRECT: the mapped type.

```csharp
throw new ConflictException("Seat is already held.");  // returns 409
```

❌ WRONG: a host without `AddProblemDetails()`, expecting a JSON error body.

✅ CORRECT: register `AddProblemDetails()` before `Build()`, so `IProblemDetailsService` resolves.

❌ WRONG: a `code` argument, expecting it in the response.

```csharp
throw new NotFoundException("Order was not found.", code: 1004);  // the mapping never writes Code
```

✅ CORRECT: a status and a message only, plus your own response field when a client needs a code.

❌ WRONG: a validation helper, expecting every error in the response.

```csharp
await validator.HandleValidationAsync(command);  // only the first error message reaches the client
```

✅ CORRECT: return a validation problem with all errors from an endpoint filter.

❌ WRONG: a streaming gRPC method, expecting the interceptor to convert its errors.

✅ CORRECT: handle errors inside the streaming method. The source overrides only `UnaryServerHandler`; streaming behavior is unverified.

## Agent Gotchas

- The `title` is the exception type name, not a standard phrase.
- In Development, the response adds an `exception` extension with the full `ToString()` text, including the stack trace. `detail` carries the raw message for every exception, including 500 errors.
- `AggregateNotFoundException` derives from `System.Exception`, so it has no status code. Map it yourself, or throw `NotFoundException` in the handler.
- `GrpcExceptionInterceptor` converts any exception from a unary gRPC handler into `RpcException` with `StatusCode.Internal` and the original message. It does not read Griffin's typed status codes, so a gRPC client cannot get `NotFound` from a `NotFoundException`.
- `DomainException` and `InternalServerException` both return 500, though their names suggest a client error.
- Routing 404s and other empty error responses come from `UseStatusCodePages`. They carry `status` and `detail` only, so clients must not depend on `title` for those.
- `GrpcExceptionInterceptor` also replaces an `RpcException` thrown by the handler, so the handler's own gRPC status is lost.
- `ValidationException` has one constructor, which fixes `StatusCode` to 400. The mapping reads that property, so the response is always 400.
- `DomainException` takes a status argument that the mapping ignores. Only `ValidationException` reads `StatusCode`, so a `DomainException` with any status still returns 500.
- The Griffin handlers write only when `IProblemDetailsService` resolves. Without it, the status is not set and the response is the framework default (unverified at runtime).
- Status-page problems have `Detail` set to the reason phrase and no `Title` in Griffin code. `IProblemDetailsService` may fill defaults; unverified.
- `CustomException` has an optional `code`, and the mapping never writes it. `ProblemDetailsWithCode` is defined in `Core/Exception` but is not used by `ProblemDetails/Extensions.cs`.
- A `ValidationException` thrown inside a Wolverine message handler moves the message to an error queue through `OnException<ValidationException>().MoveToErrorQueue()`. Messaging code produces no HTTP response.
- `DbUpdateConcurrencyException` is caught and retried once in `AppDbContextBase.SaveChangesAsync`. A 409 follows only when the row was deleted or the retry fails again.
- `GrpcExceptionInterceptor` overrides only `UnaryServerHandler`. Client-streaming and server-streaming calls are not converted (source-verified; runtime unverified).

## Prerequisites

- Griffin.ProblemDetails and Griffin.Core referenced
- `AddProblemDetails()` (ASP.NET Core; not defined in Griffin source) and `UseCustomProblemDetails()` in the composed host

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/ProblemDetails/README.md` (mapping table, development details, limitations)
- Griffin `src/Core/README.md` (exception hierarchy)
- Griffin `src/Core/Exception/*.cs` (constructors and status codes, read from source)
- Griffin `src/ProblemDetails/Extensions.cs` (mapping switch and status-page handler)
- Griffin `src/Validation/Extensions.cs` (`HandleValidationAsync`)
- Griffin `src/EFCore/AppDbContextBase.cs` (concurrency retry)
- Griffin `src/Wolverine/Extensions.cs` (error-queue policy)

## Related Skills

- [validation-behavior](validation-behavior.md)
- [minimal-endpoint-discovery](minimal-endpoint-discovery.md)
- [../../dotnet-api/references/problem-details.md](../../dotnet-api/references/problem-details.md)

## Additional Links

- [RFC 9457 Problem Details](https://www.rfc-editor.org/rfc/rfc9457)
