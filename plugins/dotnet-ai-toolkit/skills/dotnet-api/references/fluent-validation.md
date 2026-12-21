| Field | Value |
| --- | --- |
| name | fluent-validation |
| description | Request validation with FluentValidation 12 on .NET 10+: validators, rule composition, async and custom rules, DI auto-registration, minimal API endpoint filters, MediatR pipeline integration, ProblemDetails mapping, comparison with .NET 10+ built-in AddValidation, localization, and validator tests. Use when validating commands or request DTOs before handling them. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | FluentValidation, FluentValidation.DependencyInjectionExtensions, Microsoft.AspNetCore.Mvc.Testing (tests) |
| source | FluentValidation official docs; Milan Jovanovic; CodeWithMukesh; Ivan Gechev; Coding Droplets; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14; FluentValidation 12.x (12.2.0 latest stable on NuGet 2026-12-21) |
| last_verified | 2026-12-20 |
| verification_status | verified |

# FluentValidation

## Overview

FluentValidation expresses validation as a strongly typed, testable class per request type, kept separate from the DTO. It is the right tool when rules are conditional, cross-field, need services, or must call async resources such as a database or catalog.

Scope of a validator: shape and request-level rules (required, length, range, format, cross-field consistency, "does this SKU exist"). Invariants that must hold for every code path, such as "a confirmed order cannot be modified", belong in the domain model, because validators are skipped by background jobs, consumers and tests that construct aggregates directly.

The official guidance is to not use the `FluentValidation.AspNetCore` auto-validation package for new work. It is MVC-only, synchronous, hard to debug, and does not apply to minimal APIs. Call validators explicitly: from an endpoint filter, a MediatR behavior, or a handler.

## Quick Reference

| Need | Use | Notes |
| --- | --- | --- |
| Define rules | `AbstractValidator<T>` | One per request type, sealed |
| Register all validators | `AddValidatorsFromAssemblyContaining<T>()` | Default lifetime is scoped |
| Minimal API validation | Generic `IEndpointFilter` | Returns `TypedResults.ValidationProblem` |
| CQRS validation | `IPipelineBehavior` that throws `ValidationException` | Exception handler maps it to a 400 |
| Rule needing I/O | `MustAsync` and `ValidateAsync` | Never call sync `Validate` on such a validator |
| Stop at first failure | `RuleLevelCascadeMode = CascadeMode.Stop` | Avoids noisy duplicate messages and wasted async calls |
| Collections | `RuleForEach` + `SetValidator` or `ChildRules` | Error keys include the index |
| Conditions | `When` and `Unless` | Applies to the preceding rule or a block |
| Reuse a rule set | `Include(new OtherValidator())` or extension methods | Avoid inheritance chains |
| Test | `TestValidate` and `ShouldHaveValidationErrorFor` | Treat validators as black boxes, do not mock |
| Built-in alternative | `AddValidation()` on .NET 10 | DataAnnotations, sync only |

## Structure

```
src/Orders/
├── Features/Orders/V1/
│   ├── CreateOrder.cs                 // request record + endpoint
│   └── CreateOrderValidator.cs
├── Common/
│   ├── Validation/
│   │   ├── ValidationFilter.cs        // IEndpointFilter
│   │   ├── ValidationBehavior.cs      // MediatR IPipelineBehavior
│   │   ├── ValidationExceptionHandler.cs
│   │   └── RuleExtensions.cs          // reusable rules (Sku, Currency)
└── Program.cs

tests/Orders.UnitTests/Validators/
└── CreateOrderValidatorTests.cs
```

## Template: Validator

```csharp
public sealed record CreateOrderRequest(
    string CustomerId,
    string Currency,
    string? CouponCode,
    DateOnly? RequestedDelivery,
    IReadOnlyList<OrderLineRequest> Lines);

public sealed record OrderLineRequest(string Sku, int Quantity, decimal UnitPrice);

public sealed class CreateOrderValidator : AbstractValidator<CreateOrderRequest>
{
    public CreateOrderValidator(TimeProvider clock, IProductCatalog catalog)
    {
        RuleLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.CustomerId).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Currency).IsCurrencyCode();

        RuleFor(x => x.CouponCode)
            .Matches("^[A-Z0-9]{6,12}$")
            .When(x => x.CouponCode is not null)
            .WithMessage("Coupon codes are 6 to 12 upper-case letters or digits.");

        RuleFor(x => x.RequestedDelivery)
            .Must(d => d!.Value >= DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
            .When(x => x.RequestedDelivery.HasValue)
            .WithMessage("Delivery date cannot be in the past.");

        RuleFor(x => x.Lines).NotEmpty().Must(l => l.Count <= 100).WithMessage("At most 100 lines per order.");

        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.Sku).NotEmpty().MaximumLength(32);
            line.RuleFor(l => l.Quantity).InclusiveBetween(1, 1000);
            line.RuleFor(l => l.UnitPrice).GreaterThan(0).PrecisionScale(10, 2, ignoreTrailingZeros: true);
        });

        // Async rule: one catalog round trip for the whole list, not one per line.
        RuleFor(x => x.Lines)
            .MustAsync(async (lines, ct) =>
                await catalog.AllExistAsync(lines.Select(l => l.Sku).Distinct(), ct))
            .WithErrorCode("sku_unknown")
            .WithMessage("One or more SKUs do not exist.");
    }
}
```

Key points: `NotEmpty` rejects null, empty and whitespace strings (`NotNull` accepts empty strings). Error keys for collection items look like `Lines[0].Quantity`. Rules with `When` apply to the rule they follow; use `ApplyConditionTo.AllValidators` only when you mean it.

## Template: Reusable Custom Rules

Extension methods keep common rules in one place and read like built-ins.

```csharp
public static class RuleExtensions
{
    public static IRuleBuilderOptions<T, string> IsCurrencyCode<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty()
            .Length(3)
            .Must(code => code.All(char.IsAsciiLetterUpper))
            .WithMessage("'{PropertyName}' must be a three-letter ISO 4217 code.");
}
```

For a rule that needs its own state or localized message key, subclass `PropertyValidator<T, TProperty>`:

```csharp
public sealed class PositiveMoneyValidator<T> : PropertyValidator<T, decimal>
{
    public override string Name => "PositiveMoneyValidator";

    public override bool IsValid(ValidationContext<T> context, decimal value)
    {
        if (value > 0 && decimal.Round(value, 2) == value) return true;
        context.MessageFormatter.AppendArgument("Min", 0.01m);
        return false;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) =>
        "'{PropertyName}' must be at least {Min} with two decimals at most.";
}

RuleFor(x => x.Total).SetValidator(new PositiveMoneyValidator<Order>());
```

Use `Custom((value, context) => context.AddFailure(...))` for one-off rules that emit several failures.

## Template: DI Registration

```csharp
// Program.cs
builder.Services.AddValidatorsFromAssemblyContaining<CreateOrderValidator>(
    ServiceLifetime.Scoped,
    includeInternalTypes: true);
builder.Services.AddSingleton(TimeProvider.System);
```

Validators are scoped by default so they can take scoped services such as `DbContext`. Do not register a validator as a singleton if it depends on scoped services. If a validator is stateless and has only singleton dependencies, a singleton registration avoids rebuilding the rule tree per request.

## Template: Minimal API Endpoint Filter

The filter finds the argument of type `T`, resolves `IValidator<T>`, awaits `ValidateAsync`, and short-circuits with a standard validation problem.

```csharp
public sealed class ValidationFilter<T> : IEndpointFilter where T : class
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (context.Arguments.OfType<T>().FirstOrDefault() is not { } request)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Request body is required.");
        }

        var validator = context.HttpContext.RequestServices.GetRequiredService<IValidator<T>>();
        var result = await validator.ValidateAsync(request, context.HttpContext.RequestAborted);

        return result.IsValid
            ? await next(context)
            : TypedResults.ValidationProblem(result.ToDictionary());
    }
}

public static class ValidationExtensions
{
    public static RouteHandlerBuilder WithValidation<T>(this RouteHandlerBuilder builder) where T : class =>
        builder.AddEndpointFilter<ValidationFilter<T>>().ProducesValidationProblem();
}

// Usage
group.MapPost("/", CreateOrder).WithValidation<CreateOrderRequest>();
```

`ToDictionary()` groups messages by property name into the `string[]` shape that `ValidationProblem` expects. Declare `ValidationProblem` in the handler's `Results<...>` union or via `ProducesValidationProblem()` so OpenAPI documents it. See [problem-details](problem-details.md).

## Template: MediatR Pipeline Behavior

Use the behavior when every request goes through MediatR and you want zero validation code at the edge. All validators for the request run, failures are aggregated, and a `ValidationException` is thrown.

```csharp
public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        if (!validators.Any()) return await next(ct);

        var context = new ValidationContext<TRequest>(request);
        var results = await Task.WhenAll(validators.Select(v => v.ValidateAsync(context, ct)));

        var failures = results.SelectMany(r => r.Errors).Where(f => f is not null).ToList();
        if (failures.Count > 0) throw new ValidationException(failures);

        return await next(ct);
    }
}

// Program.cs
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<CreateOrderValidator>();
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
});
```

Newer MediatR versions pass a `CancellationToken` to `next`. On MediatR 12.x, call `next()` with no argument. Behaviors run in registration order, so register validation after logging and before any transaction behavior. See [mediatr](mediatr.md).

Do not combine the endpoint filter and the behavior for the same request, or the validator runs twice.

## Template: Mapping ValidationException to ProblemDetails

```csharp
public sealed class ValidationExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        if (exception is not ValidationException validation) return false;

        var errors = validation.Errors
            .GroupBy(e => e.PropertyName)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());

        context.Response.StatusCode = StatusCodes.Status400BadRequest;

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = new HttpValidationProblemDetails(errors)
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "One or more validation errors occurred."
            }
        });
    }
}

// Program.cs
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ValidationExceptionHandler>();
app.UseExceptionHandler();
```

Register this handler before the general fallback handler so it is tried first.

## FluentValidation vs .NET 10 Built-In Validation

.NET 10 adds `builder.Services.AddValidation()`, which validates minimal API parameters using DataAnnotations and `IValidatableObject`, source-generated for AOT, with `[SkipValidation]` to opt out. See [minimal-api-endpoint](minimal-api-endpoint.md).

| Aspect | `AddValidation()` | FluentValidation |
| --- | --- | --- |
| Rules defined in | Attributes on the DTO | Separate validator class |
| Async rules (DB, HTTP) | Not supported | `MustAsync`, `WhenAsync` |
| Conditional / cross-field | `IValidatableObject` imperative code | `When`, `Unless`, `Include`, dependent rules |
| Service injection | Awkward | Constructor injection |
| Works outside HTTP (consumers, jobs) | No | Yes, plain object |
| Dependencies | None | Package |
| Invalid-request speed | Slightly faster in one published benchmark | Comparable on valid requests |
| .NET 9 and earlier | Not available | Available |

Guidance: use built-in validation for plain required/length/range checks on a new .NET 10 API. Use FluentValidation when rules are async, conditional, shared across transports, or the team already has a validator library. They can coexist, but disable one per request type (put `[SkipValidation]` on the type, or do not annotate it) so validation does not run twice. The benchmark claim is from one author's measurements; treat the difference as minor.

## Template: Localization

FluentValidation ships translations for default messages and uses `CultureInfo.CurrentUICulture`. For your own messages, inject `IStringLocalizer<T>`:

```csharp
public sealed class RegisterPassengerValidator : AbstractValidator<RegisterPassengerRequest>
{
    public RegisterPassengerValidator(IStringLocalizer<ValidationMessages> localizer)
    {
        RuleFor(x => x.Email)
            .NotEmpty().WithMessage(_ => localizer["EmailRequired"])
            .EmailAddress().WithMessage(_ => localizer["EmailInvalid"]);
    }
}

// Force English default messages (for example, log-friendly APIs):
ValidatorOptions.Global.LanguageManager.Enabled = false;
```

Add `app.UseRequestLocalization(...)` so the culture is set per request. Prefer error codes (`WithErrorCode`) in API responses and let clients translate when the API is consumed by a UI.

## Testing

Validators are plain objects. Test them with real instances and known-bad input, and do not mock them.

```csharp
public sealed class CreateOrderValidatorTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly FakeCatalog _catalog = new(["SKU-1", "SKU-2"]);
    private readonly CreateOrderValidator _validator;

    public CreateOrderValidatorTests() => _validator = new CreateOrderValidator(_clock, _catalog);

    private static CreateOrderRequest Valid() =>
        new("cust-1", "EUR", null, null, [new("SKU-1", 2, 9.99m)]);

    [Fact]
    public async Task ValidRequest_Passes()
    {
        var result = await _validator.TestValidateAsync(Valid());

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankCustomer_Fails(string customerId)
    {
        var result = await _validator.TestValidateAsync(Valid() with { CustomerId = customerId });

        result.ShouldHaveValidationErrorFor(x => x.CustomerId);
    }

    [Fact]
    public async Task ZeroQuantity_FailsOnTheLineItem()
    {
        var request = Valid() with { Lines = [new("SKU-1", 0, 9.99m)] };

        var result = await _validator.TestValidateAsync(request);

        result.ShouldHaveValidationErrorFor("Lines[0].Quantity");
    }

    [Fact]
    public async Task UnknownSku_FailsWithErrorCode()
    {
        var request = Valid() with { Lines = [new("NOPE", 1, 5m)] };

        var result = await _validator.TestValidateAsync(request);

        result.ShouldHaveValidationErrorFor(x => x.Lines).WithErrorCode("sku_unknown");
    }

    [Fact]
    public async Task PastDelivery_Fails()
    {
        var result = await _validator.TestValidateAsync(Valid() with { RequestedDelivery = new DateOnly(2026, 5, 1) });

        result.ShouldHaveValidationErrorFor(x => x.RequestedDelivery);
    }
}

public sealed class OrderValidationEndpointTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task InvalidBody_Returns400ValidationProblem()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/orders",
            new CreateOrderRequest("", "EUR", null, null, []));
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull(problem);
        Assert.Contains("CustomerId", problem.Errors.Keys);
        Assert.Contains("Lines", problem.Errors.Keys);
    }
}
```

`FakeTimeProvider` comes from `Microsoft.Extensions.TimeProvider.Testing`. Implement `FakeCatalog` as a small `IProductCatalog` stub.

## Critical Rules

1. One validator per request type, so rules are discoverable and testable in isolation.
2. Call `ValidateAsync` whenever any rule is async, because sync `Validate` throws on async rules.
3. Do not use `FluentValidation.AspNetCore` auto-validation in new projects: it is deprecated by the maintainers and does not run for minimal APIs.
4. Validate in exactly one place per request (filter or behavior), so rules never run twice.
5. Return `ValidationProblem` or `HttpValidationProblemDetails`, so clients get the standard RFC 9457 shape.
6. Use `NotEmpty` for strings, because `NotNull` lets empty values through.
7. Set `CascadeMode.Stop` at rule level for rules followed by expensive checks, so later rules do not run on invalid data.
8. Keep validators free of business side effects and writes, so they stay safe to re-run.
9. Register validators scoped (the default) when they take scoped dependencies, so lifetimes match.
10. Keep domain invariants in aggregates, because validators are bypassed outside HTTP.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: Validation inline in each endpoint
if (string.IsNullOrWhiteSpace(request.CustomerId)) return TypedResults.BadRequest();

// ✅ CORRECT: Validator registered once and run by an endpoint filter
group.MapPost("/", CreateOrder).WithValidation<CreateOrderRequest>();

// ❌ WRONG: Validator constructed manually, bypassing DI and services
var result = new CreateOrderValidator(clock, catalog).Validate(request);

// ✅ CORRECT: Resolve from DI and await
var result = await validator.ValidateAsync(request, ct);

// ❌ WRONG: Sync Validate on a validator that has MustAsync (throws at runtime)
var result = validator.Validate(request);

// ✅ CORRECT: ValidateAsync handles sync and async rules
var result = await validator.ValidateAsync(request, ct);

// ❌ WRONG: NotNull accepts empty strings
RuleFor(x => x.CustomerId).NotNull();

// ✅ CORRECT: NotEmpty rejects null, empty and whitespace
RuleFor(x => x.CustomerId).NotEmpty();

// ❌ WRONG: One database call per line item inside RuleForEach
RuleForEach(x => x.Lines).MustAsync(async (l, ct) => await catalog.ExistsAsync(l.Sku, ct));

// ✅ CORRECT: One batched check for the whole collection
RuleFor(x => x.Lines).MustAsync(async (lines, ct) => await catalog.AllExistAsync(lines.Select(l => l.Sku), ct));

// ❌ WRONG: Business writes inside a validator
RuleFor(x => x.CouponCode).MustAsync(async (c, ct) => { await coupons.MarkUsedAsync(c, ct); return true; });

// ✅ CORRECT: Validator reads only, handler performs the state change
RuleFor(x => x.CouponCode).MustAsync(async (c, ct) => await coupons.IsRedeemableAsync(c!, ct));

// ❌ WRONG: Filter and pipeline behavior both validate the same request
group.MapPost("/", CreateOrder).WithValidation<CreateOrder>(); // plus ValidationBehavior registered

// ✅ CORRECT: Pick one place; with MediatR use the behavior and omit the filter
group.MapPost("/", CreateOrder);

// ❌ WRONG: Mocking the validator in tests
var validator = Substitute.For<IValidator<CreateOrderRequest>>();

// ✅ CORRECT: Real validator with bad input and TestValidate
var result = await new CreateOrderValidator(clock, catalog).TestValidateAsync(invalidRequest);
```

---

## Agent Gotchas

1. Agents add `AddFluentValidationAutoValidation()` to a minimal API project. It never fires there. Use an endpoint filter or behavior.
2. Agents use `Validate` for validators that contain `MustAsync`. Always use `ValidateAsync`.
3. Agents register validators as singletons while injecting `DbContext`, causing captive dependency errors.
4. Agents forget `AddValidatorsFromAssemblyContaining<T>()`, so the validator exists but never runs and the endpoint filter silently passes.
5. Agents return `BadRequest(result.Errors)`, which exposes internal types. Return `ValidationProblem(result.ToDictionary())`.
6. Agents enable `AddValidation()` and FluentValidation together and get duplicate errors.
7. Agents write `RuleFor(x => x.Lines).NotNull()` and miss the empty list case. Use `NotEmpty()`.
8. Agents call `next()` in a MediatR behavior on newer versions where `next(ct)` is the expected form. Match the installed MediatR version.

## Prerequisites

- .NET 10+ SDK
- `FluentValidation` and `FluentValidation.DependencyInjectionExtensions` (12.x)
- `MediatR` only if using the pipeline behavior
- `Microsoft.Extensions.TimeProvider.Testing` and `Microsoft.AspNetCore.Mvc.Testing` for tests

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- FluentValidation documentation: ASP.NET Core integration (auto-validation deprecated), Asynchronous Validation, Localization, Test Extensions (docs.fluentvalidation.net)
- Mukesh Murugan, "FluentValidation in ASP.NET Core .NET 10" and "Validation with MediatR Pipeline Behavior and FluentValidation" (codewithmukesh.com)
- Ivan Gechev, "FluentValidation vs .NET 10 Built-In Validation: Performance Benchmark" (ivangechev.com)
- Coding Droplets, "7 Common FluentValidation Mistakes in ASP.NET Core" and "Minimal API Validation: Enterprise Decision Guide"
- Milan Jovanovic, validation and options-pattern articles (milanjovanovic.tech)
- Microsoft Learn, "Filters in Minimal API apps" and "Validation in ASP.NET Core"

## Related Skills

- [problem-details](problem-details.md) - Shape of validation error responses
- [minimal-api-endpoint](minimal-api-endpoint.md) - Endpoint filters and built-in `AddValidation()`
- [api-controller](api-controller.md) - Controllers and `[ApiController]` automatic 400 responses
- [mediatr](mediatr.md) - Pipeline behaviors for commands and queries
- [configuration](configuration.md) - Validating settings, not requests
- [ddd](../../dotnet-software-architecture/references/ddd.md) - Domain invariants that validators must not replace
- [unit-testing](../../dotnet-testing/references/unit-testing.md) - Test conventions

## References

- [FluentValidation documentation](https://docs.fluentvalidation.net/en/latest/)
- [FluentValidation: ASP.NET Core](https://docs.fluentvalidation.net/en/latest/aspnet.html)
- [FluentValidation: Asynchronous validation](https://docs.fluentvalidation.net/en/latest/async.html)
- [FluentValidation: Localization](https://docs.fluentvalidation.net/en/latest/localization.html)
- [FluentValidation: Test extensions](https://docs.fluentvalidation.net/en/latest/testing.html)
- [Filters in Minimal API apps](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/min-api-filters)
- [Validation in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/validation)
