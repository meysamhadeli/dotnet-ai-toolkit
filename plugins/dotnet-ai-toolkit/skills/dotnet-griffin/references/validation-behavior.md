| Field | Value |
| --- | --- |
| name | validation-behavior |
| description | FluentValidation in Griffin services through the ValidationBehavior MediatR step: validator placement, registration, first-error behavior, and the response shape. Use when adding input rules to a command or query. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.Validation, FluentValidation, FluentValidation.DependencyInjectionExtensions, MediatR |
| source | Griffin src/Validation/README.md; Griffin.Core ValidationException (CustomException) |
| verified_with | Griffin source (local checkout); FluentValidation; MediatR; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Validation Behavior

## Overview

`ValidationBehavior` runs the FluentValidation validators for a request before its handler. Invalid input throws Griffin's `ValidationException`, which ProblemDetails returns as HTTP 400. The handler never sees invalid input. Keep each validator in the same file as its command. General FluentValidation patterns are in [fluent-validation](../../dotnet-api/references/fluent-validation.md).

## Quick Reference

| Concern | Use |
| --- | --- |
| Validator location | Same file as the command, `AbstractValidator<TCommand>` |
| Bulk registration | `AddValidatorsFromAssemblyContaining<PlaceOrderValidator>()` (FluentValidation.DependencyInjectionExtensions) |
| Pipeline | `ValidationBehavior<,>` added with `AddOpenBehavior`; behaviors run in registration order |
| Failure | `ValidationException` from Griffin.Core, HTTP 400 |
| Message | First failed rule only |
| Permanent failure in a consumer | Throwing `ValidationException` moves the message to the error queue without retries (see [event-driven-architecture](event-driven-architecture.md)) |

## Decision Guide

| Input problem | Where to check |
| --- | --- |
| Missing, empty, or malformed field | Validator |
| Length, range, or format | Validator |
| Customer or SKU must exist | Handler (needs state) |
| Business invariant on the aggregate | Aggregate method |
| Database or broker unavailable | Not validation. Let it throw so the transport retries. |

## Structure

```
Orders/
  Features/PlacingOrder/V1/PlaceOrder.cs   // command, validator, handler in one file
  Features/CancellingOrder/V1/CancelOrder.cs
  Extensions/MediatRRegistration.cs        // validators and pipeline behaviors
  Program.cs                               // AddValidatorsFromAssemblyContaining
```

## Templates

Illustrative template, not sample code.

```csharp
public sealed class PlaceOrderValidator : AbstractValidator<PlaceOrder>
{
    public PlaceOrderValidator()
    {
        RuleFor(x => x.CustomerId)
            .NotEmpty()
            .WithMessage("CustomerId must not be empty.");

        RuleFor(x => x.Sku)
            .NotEmpty()
            .MaximumLength(32)
            .WithMessage("Sku must be 1 to 32 characters.");

        RuleFor(x => x.Quantity)
            .GreaterThan(0)
            .WithMessage("Quantity must be at least 1.");
    }
}
```

```csharp
builder.Services.AddValidatorsFromAssemblyContaining<PlaceOrderValidator>();

builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<PlaceOrderValidator>();
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
});
```

Validator with collection and child rules:

```csharp
public sealed class PlaceOrderValidator : AbstractValidator<PlaceOrder>
{
    public PlaceOrderValidator()
    {
        RuleFor(x => x.CustomerId).NotEmpty();

        RuleFor(x => x.Items)
            .NotEmpty()
            .WithMessage("An order needs at least one item.");

        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.Sku).NotEmpty().MaximumLength(32);
            item.RuleFor(i => i.Quantity).GreaterThan(0);
        });
    }
}
```

Order of behaviors. Validation runs first so later behaviors see only valid requests:

```csharp
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<PlaceOrderValidator>();
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
    cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
    cfg.AddOpenBehavior(typeof(EfTxBehavior<,>));
});
```

Manual validation for input that does not go through MediatR:

```csharp
using Griffin.Validation;

public sealed class ImportOrdersHandler(ImportOrdersValidator validator, OrdersDbContext db)
{
    public async Task Handle(ImportFile file)
    {
        foreach (var row in file.Rows)
        {
            await validator.HandleValidationAsync(row);  // throws ValidationException on the first error
            db.Orders.Add(new Order(row.CustomerId, row.Sku, row.Quantity));
        }

        await db.SaveChangesAsync();
    }
}
```

## Edge Cases

- A request type that is a struct skips the behavior. The behavior constrains `where TRequest : class, IRequest<TResponse>` (verified in `ValidationBehavior.cs`).
- A request type with no registered validator passes through unchanged.
- Two validators for one request type: `GetService<IValidator<TRequest>>` returns the last registered one (standard DI; unverified in Griffin tests). Register one validator per request.
- `ValidationBehavior` resolves the validator once per request from the service provider. A validator with a constructor dependency that is scoped must be registered with a matching lifetime.
- The exception message is `Errors?.First()?.ErrorMessage`. If a rule has no message and FluentValidation gives a default, the caller sees that default.
- `ValidationException` carries HTTP 400 and an optional `code`. Griffin's ProblemDetails mapping writes only `title`, `detail`, and `status`, so `code` never reaches the response body (verified in `ProblemDetails/Extensions.cs`).
- `HandleValidationAsync` throws as soon as the first failure is found in the error list, so a request with four broken rules reports one message.
- `ValidationException` has no constructor overload that takes a list of failures. The behavior passes a single `ErrorMessage`, so the response cannot carry per-field errors without a custom handler.
- The behavior asks the provider for a validator on every call and keeps the last one in an instance field. A singleton registration makes that field shared across concurrent requests.
- A `ValidationException` thrown in a consumer is treated as a permanent failure (a validation problem will not fix itself on retry). See [event-driven-architecture](event-driven-architecture.md).
- `ValidationError` and `ValidationResultModel` exist in Griffin.Validation, but the behavior never constructs them. Do not expect their shape.
- A validator in an assembly that `AddValidatorsFromAssemblyContaining` does not scan is never resolved, so its rules never run.

## Testing

- Test a validator alone with `Validate`, and assert the failure message for each rule.
- Test the full behavior through an integration test. Expect a 400 response with `application/problem+json` for invalid input.
- For a consumer, test that a `ValidationException` ends the message in the error queue and does not retry.

### Validator unit test

Construct the validator directly and assert each failed rule's message. No fixture is needed.

```csharp
var result = new PlaceOrderValidator().Validate(new PlaceOrder(Guid.Empty, "SKU-1", 0));

Assert.False(result.IsValid);
Assert.Contains(result.Errors, e => e.ErrorMessage == "CustomerId must not be empty.");
Assert.Contains(result.Errors, e => e.ErrorMessage == "Quantity must be at least 1.");
```

### Behavior test through the fixture

`OrdersFixture` is a `TestWriteFixture<Program, OrdersDbContext>`, as in [testbase-integration-tests](testbase-integration-tests.md). The fixture runs the host in the `test` environment. Assert that invalid input throws and writes nothing.

```csharp
public sealed class PlaceOrderValidationTests(OrdersFixture fixture)
    : TestWriteBase<Program, OrdersDbContext>(fixture)
{
    [Fact]
    public async Task Invalid_quantity_throws_and_writes_nothing()
    {
        await Assert.ThrowsAsync<Griffin.Core.Exception.ValidationException>(() =>
            Fixture.SendAsync(new PlaceOrder(Guid.NewGuid(), "SKU-1", 0)));

        var count = await Fixture.ExecuteDbContextAsync(db => db.Orders.CountAsync());
        Assert.Equal(0, count);
    }
}
```

Unverified: `Fixture.SendAsync` may wrap the exception through `TrackActivity`. If the type does not match, assert on the inner exception. `db.Orders` is illustrative.

### HTTP contract

The route is a placeholder. The Griffin.Validation README states that ProblemDetails returns HTTP 400. Unverified: the content type in the test host.

```csharp
var response = await Fixture.HttpClient.PostAsJsonAsync("/orders", new { CustomerId = Guid.Empty, Sku = "SKU-1", Quantity = 0 });

Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
```

### Assert that a validator is registered

A validator that is not registered never runs, and the request passes through. Add a test that resolves it from DI:

```csharp
var validator = Fixture.ServiceProvider.GetService<IValidator<PlaceOrder>>();
Assert.NotNull(validator);
```

### Validator with nested rules

Assert the child rule messages, not only the parent rule:

```csharp
var result = new PlaceOrderValidator().Validate(new PlaceOrder(
    Guid.NewGuid(),
    [new OrderItem("", 0)]));

Assert.Contains(result.Errors, e => e.ErrorMessage.Contains("Sku"));
Assert.Contains(result.Errors, e => e.ErrorMessage.Contains("Quantity"));
```

### Message in the response

When the endpoint returns ProblemDetails, assert that the first rule's `WithMessage` text is in `detail`:

```csharp
var body = await response.Content.ReadAsStringAsync();
Assert.Contains("Quantity must be at least 1.", body);
```

## Critical Rules

1. Put one validator next to each command it validates.
2. Register validators with `AddValidatorsFromAssemblyContaining`, and add `ValidationBehavior<,>` with `AddOpenBehavior` before behaviors that should see only valid input.
3. Put business rules that need state in the handler or the aggregate. Validators check the shape of input.
4. Give every rule a clear `WithMessage`, because the response carries that text.
5. Throw `ValidationException` only for input that will never become valid. Use other exceptions for transient failures.
6. Register validators with `AddValidatorsFromAssemblyContaining`. `ValidationBehavior` resolves validators from DI only, so an unregistered validator never runs.
7. Order rules from basic to specific (presence, then format, then range). The first failing rule sets the only message the caller sees.
8. Keep shape rules in the validator. Put existence checks in the handler and throw `NotFoundException` there.
9. Validate each command once. Call `HandleValidationAsync` only for input that does not pass through MediatR.
10. Do not catch `ValidationException` in endpoints. Let ProblemDetails map it to HTTP 400.
11. Use a class request type. A struct request never reaches `ValidationBehavior` because of its `where TRequest : class` constraint.
12. Keep one validator per request type. The behavior resolves a single `IValidator<TRequest>`.
13. Add a test that resolves each validator from DI, so a missing assembly scan shows up before a release.
14. Pass a `code` to `ValidationException` only when the client contract needs a stable machine-readable code. Without it, ProblemDetails omits `code`.
15. Register `ValidationBehavior<,>` before behaviors that depend on valid input, such as logging, caching, or the transaction behavior.

## Anti-Patterns

❌ WRONG: manual checks in each handler.

```csharp
if (string.IsNullOrEmpty(command.Sku)) throw new BadRequestException("Sku is required.");
```

✅ CORRECT: `RuleFor(x => x.Sku).NotEmpty()` in the validator.

❌ WRONG: expecting every error in the response.

✅ CORRECT: rely on the first error. Use a manual `Validate` call in the handler only when every error is required, and return them in a documented shape.

❌ WRONG: a state-dependent rule in the validator, such as checking that a customer exists in the database.

✅ CORRECT: check it in the handler or in the aggregate factory, where the state is loaded.

❌ WRONG: validating the same command again in the endpoint.

```csharp
var result = await validator.ValidateAsync(command);  // second run of the same rules
```

✅ CORRECT: send the command through MediatR and let `ValidationBehavior` run once.

❌ WRONG: a validator that queries the database for existence.

```csharp
RuleFor(x => x.CustomerId).MustAsync((id, ct) => db.Customers.AnyAsync(c => c.Id == id, ct));
```

✅ CORRECT: load the customer in the handler and throw `NotFoundException` when it is missing.

❌ WRONG: throwing `ValidationException` for a database outage.

```csharp
catch (TimeoutException) { throw new ValidationException("Database unavailable."); }
```

✅ CORRECT: let the transient exception propagate so the caller or transport can retry.

❌ WRONG: a rule with no message, so the caller gets the FluentValidation default text.

```csharp
RuleFor(x => x.Quantity).GreaterThan(0);
```

✅ CORRECT: add `.WithMessage("Quantity must be at least 1.")`.

❌ WRONG: a struct request with rules, expecting the behavior to run.

```csharp
public readonly record struct CancelOrder(Guid OrderId) : IRequest;  // skips ValidationBehavior
```

✅ CORRECT: a class request that implements the MediatR request interface.

```csharp
public sealed record CancelOrder(Guid OrderId) : ICommand;
```

❌ WRONG: two validators for one request type, expecting both to run.

```csharp
public sealed class PlaceOrderValidator : AbstractValidator<PlaceOrder> { }
public sealed class PlaceOrderRules : AbstractValidator<PlaceOrder> { }  // last registered wins
```

✅ CORRECT: one validator per request type.

❌ WRONG: relying on `ValidationResultModel` for the response body.

```csharp
return BadRequest(new ValidationResultModel { Errors = result.Errors });  // behavior never builds this
```

✅ CORRECT: throw `ValidationException`, and let ProblemDetails map it to HTTP 400.

## Agent Gotchas

- Only the first error message is returned. Clients that need all errors need a different response path.
- A request with no registered validator passes through unchanged.
- Griffin.Validation does not reference `FluentValidation.DependencyInjectionExtensions`. Add it to the application project for `AddValidatorsFromAssemblyContaining`.
- The behavior validates with the first failed rule only, and the exception carries that message.
- A single `IValidator<TRequest>` is resolved. If two validators exist for one request type, `GetService` returns the last one registered (unverified in Griffin tests; standard DI behavior).
- Griffin does not scan validators. `AddValidatorsFromAssemblyContaining` is a FluentValidation call, so a validator in another assembly needs its own registration.
- The exception carries only the message text, not the field name. `ValidationError` and `ValidationResultModel` exist in the package, but the behavior never builds them.
- A handler called directly in a unit test skips `ValidationBehavior`. Test validation through MediatR.
- The behavior constrains `where TRequest : class`. A record struct request skips validation without a compile error.
- If no validator is registered, the behavior calls `next()` and the handler runs. A forgotten assembly scan shows up as silently missing validation.
- `HandleValidationAsync` is an extension on `IValidator<TRequest>`. On an `AbstractValidator<T>` variable, call it or cast it; it throws on the first invalid rule.
- `WithMessage` text is sent verbatim. Rules with no message return FluentValidation's default text, which changes with the FluentValidation version.
- `ValidateAsync` is used, so async rules (`MustAsync`) are allowed. Avoid database checks there, since the rule runs before the handler and outside the handler's transaction.
- The exception carries no field name. A client that needs per-field errors needs another response path.

## Prerequisites

- Griffin.Validation referenced
- `FluentValidation.DependencyInjectionExtensions` referenced by the application
- FluentValidation validators registered through assembly scanning, in every assembly that holds a validator
- The request types marked with one of the MediatR request interfaces, and defined as classes

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin with FluentValidation pipeline behavior.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/Validation/README.md`
- Griffin.Core `ValidationException` (exception hierarchy in `src/Core/README.md`)

## Related Skills

- [problem-details-errors](problem-details-errors.md)
- [cqrs-pipeline-behaviors](cqrs-pipeline-behaviors.md)
- [vertical-slice-feature-layout](vertical-slice-feature-layout.md)
- [../../dotnet-api/references/fluent-validation.md](../../dotnet-api/references/fluent-validation.md)

## Additional Links

- [FluentValidation](https://docs.fluentvalidation.net/)
