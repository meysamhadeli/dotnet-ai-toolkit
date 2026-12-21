| Field | Value |
| --- | --- |
| name | unit-testing |
| description | Fast, deterministic unit tests for .NET 10+ with xUnit (2.9 and v3), AAA structure, theories, test data builders, fakes over mocks, FakeTimeProvider, and tests for aggregates, handlers, validators, and pipeline behaviors. Covers Microsoft.Testing.Platform, coverage, and Stryker mutation testing. Use when testing logic without infrastructure. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | xunit (2.9+) or xunit.v3, NSubstitute, Microsoft.Extensions.TimeProvider.Testing, FluentValidation, Microsoft.Testing.Extensions.CodeCoverage, dotnet-stryker |
| source | xunit.net docs; Microsoft Learn (MTP, FakeTimeProvider, mutation testing); Stryker Mutator docs; FluentValidation docs (testing); fluentassertions.com license page; NuGet package pages (checked 2026-12-20 and 2026-12-21); Milan Jovanovic; InfoQ on FluentAssertions licensing; paraphrased guidance |
| verified_with | xunit 2.9.3; xunit.v3 4.0.4; NSubstitute 6.2.0; Microsoft.Extensions.TimeProvider.Testing 11.1.0 (NuGet checked 2026-12-21); .NET SDK 10.0.103 |
| last_verified | 2026-12-21 |
| verification_status | partially-verified |

# Unit Testing

## Overview

A unit test runs one behavior in memory, with every slow or non-deterministic collaborator replaced. It finishes in milliseconds, needs no Docker, and fails for one reason only. In a vertical-slice service the units worth testing are aggregates, handlers, validators, pipeline behaviors, and pure helpers. Persistence, routing, and serialization belong in [integration-testing](integration-testing.md).

### Version Compatibility

See [version-aware workflow](../../../version-awareness.md) before changing test packages. xUnit 2.x and `xunit.v3` differ in lifecycle signatures and package layout; Testcontainers and Verify majors also differ. The NuGet versions in `verified_with` were checked on 2026-12-21; confirm version-specific APIs against the installed package.

Principles that hold the suite together:

- Test behavior through the public surface, never private members.
- Prefer real domain objects and hand-written fakes. Use a substitute library only at true boundaries.
- Control time and randomness through injected abstractions (`TimeProvider`, `Guid` factories).
- Keep tests deterministic and independent so they can run in parallel.

xUnit has two lines. The repository pins `xunit` 2.9.3 (VSTest). New projects can use `xunit.v3`, which is a standalone executable with a native Microsoft.Testing.Platform (MTP) runner. Examples below compile on both unless marked.

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Test framework | xUnit `[Fact]` / `[Theory]` | v3 for new projects, 2.9.3 for existing ones |
| Naming | `Method_condition_expected` | Reads as a sentence in the test explorer |
| Structure | Arrange, Act, Assert | One act per test |
| Input variations | `[InlineData]`, `[MemberData]`, `TheoryData<T>` | Strongly typed `TheoryData` beats `object[]` |
| Test data | Builder with sensible defaults | Tests override only what they assert on |
| Collaborators | Hand-written fake first, NSubstitute second | Assert outcomes, not call counts |
| Time | `TimeProvider` + `FakeTimeProvider` | Package `Microsoft.Extensions.TimeProvider.Testing` |
| Assertions | xUnit `Assert`, Shouldly, or AwesomeAssertions | FluentAssertions 8+ is commercial, see below |
| Validators | `TestValidateAsync` from FluentValidation | Never mock the validator |
| Runner | VSTest or MTP | MTP opt-in through `global.json` on SDK 10 |
| Coverage | `Microsoft.Testing.Extensions.CodeCoverage` or `coverlet.collector` | Pick the one that matches the runner |
| Test quality | Stryker.NET mutation testing | Run on critical domain projects, not everywhere |

## Structure

```
tests/
└── Orders.UnitTests/
    ├── Orders.UnitTests.csproj
    ├── Builders/
    │   ├── OrderBuilder.cs
    │   └── CreateOrderRequestBuilder.cs
    ├── Fakes/
    │   └── FakeOrderRepository.cs
    ├── Domain/
    │   └── OrderTests.cs
    ├── Features/
    │   ├── CreateOrderHandlerTests.cs
    │   └── CreateOrderValidatorTests.cs
    ├── Behaviors/
    │   └── ValidationBehaviorTests.cs
    └── stryker-config.json
```

## Test Project Setup

```xml
<!-- Orders.UnitTests.csproj (xUnit v3 on MTP) -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="xunit.v3" Version="4.0.4" />
    <PackageReference Include="NSubstitute" Version="6.2.0" />
    <PackageReference Include="FluentValidation" Version="12.2.0" />
    <PackageReference Include="Microsoft.Extensions.TimeProvider.Testing" Version="11.1.0" />
    <PackageReference Include="Microsoft.Testing.Extensions.CodeCoverage" Version="18.12.0" />
    <PackageReference Include="Microsoft.Testing.Extensions.TrxReport" Version="2.5.3" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\src\Orders\Orders.csproj" />
  </ItemGroup>
</Project>
```

For an existing 2.9.3 project keep `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, and `coverlet.collector`; the test code below does not change.

### Choosing the runner

`global.json` selects the `dotnet test` runner on SDK 10. Without it, the SDK uses VSTest.

```json
{
  "sdk": { "version": "10.0.103", "rollForward": "latestFeature" },
  "test": { "runner": "Microsoft.Testing.Platform" }
}
```

Verified on Microsoft Learn: on the .NET 10 SDK, `dotnet test` runs MTP projects only in the MTP mode selected above, and the MTP v2 line no longer runs under the VSTest-based `dotnet test`. The MTP mode needs `Microsoft.Testing.Platform` 1.7 or later. On .NET 9 SDK and earlier, MTP runs through the `TestingPlatformDotnetTestSupport` opt-in and needs `--` before test-runner arguments. Keep the runner choice and the xUnit major version in one decision per repository; check the xunit.net release notes for the exact package line that matches your SDK.

## Naming, AAA, and Facts

```csharp
public sealed class OrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AddLine_with_zero_quantity_throws()
    {
        // Arrange
        var order = new OrderBuilder().Build();

        // Act
        var act = () => order.AddLine("SKU-1", Money.Of(10, "USD"), quantity: 0);

        // Assert
        var ex = Assert.Throws<InvalidOrderLineException>(act);
        Assert.Equal("SKU-1", ex.Sku);
    }

    [Fact]
    public void Cancel_after_shipping_throws()
    {
        var order = new OrderBuilder().Shipped().Build();

        Assert.Throws<InvalidOrderStateException>(() => order.Cancel(Now));
    }

    [Fact]
    public void Cancel_raises_OrderCancelled_once()
    {
        var order = new OrderBuilder().WithLine("SKU-1", 2).Build();
        order.ClearDomainEvents();

        order.Cancel(Now);

        var raised = Assert.Single(order.DomainEvents);
        var cancelled = Assert.IsType<OrderCancelled>(raised);
        Assert.Equal(order.Id, cancelled.OrderId);
    }
}
```

Rules of thumb: no logic (`if`, loops) in a test, one reason to fail, and the name states the condition and the expected result. Use `Assert.Throws<T>` for exact type and `Assert.ThrowsAny<T>` for derived types. Use `Assert.Single`, `Assert.Collection`, and `Assert.Equivalent` for collections and structural comparison.

## Theories and Member Data

```csharp
public sealed class MoneyTests
{
    [Theory]
    [InlineData(100, 0, 100)]
    [InlineData(100, 10, 90)]
    [InlineData(100, 100, 0)]
    public void ApplyDiscount_returns_reduced_amount(decimal amount, int percent, decimal expected)
    {
        var result = Money.Of(amount, "USD").ApplyDiscount(percent);

        Assert.Equal(expected, result.Amount);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void ApplyDiscount_rejects_out_of_range_percent(int percent)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Money.Of(100, "USD").ApplyDiscount(percent));
    }

    public static TheoryData<Money, Money, Money> Sums => new()
    {
        { Money.Of(1, "USD"), Money.Of(2, "USD"), Money.Of(3, "USD") },
        { Money.Of(0.10m, "EUR"), Money.Of(0.20m, "EUR"), Money.Of(0.30m, "EUR") },
    };

    [Theory]
    [MemberData(nameof(Sums))]
    public void Add_sums_amounts_in_same_currency(Money left, Money right, Money expected)
    {
        Assert.Equal(expected, left.Add(right));
    }
}
```

Use `TheoryData<...>` rather than `IEnumerable<object[]>` so mismatched arguments fail at compile time. Complex values must be serializable for the test explorer to show each row separately; otherwise rows collapse into one entry. Use `[ClassData]` when several test classes share the same cases.

## Test Data Builders

A builder hides irrelevant construction details. Defaults produce a valid object. Each test changes only the part it asserts on.

```csharp
public sealed class OrderBuilder
{
    private Guid _customerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private DateTimeOffset _placedAt = new(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
    private readonly List<(string Sku, decimal Price, int Quantity)> _lines = [("SKU-DEFAULT", 10m, 1)];
    private bool _shipped;

    public OrderBuilder ForCustomer(Guid id) { _customerId = id; return this; }

    public OrderBuilder WithLine(string sku, int quantity, decimal price = 10m)
    {
        _lines.Add((sku, price, quantity));
        return this;
    }

    public OrderBuilder Empty() { _lines.Clear(); return this; }
    public OrderBuilder Shipped() { _shipped = true; return this; }

    public Order Build()
    {
        var clock = new FakeTimeProvider(_placedAt);
        var order = Order.Place(_customerId, clock);
        foreach (var (sku, price, quantity) in _lines)
            order.AddLine(sku, Money.Of(price, "USD"), quantity);
        if (_shipped) order.Ship(clock.GetUtcNow());
        return order;
    }
}
```

Keep builders in the test project. Do not add test-only constructors or setters to production types. Fixed GUIDs and dates make failures reproducible; random data (Bogus, AutoFixture) is useful for property-style coverage but must use a fixed seed.

## Fakes vs Mocks

| Use | When |
| --- | --- |
| Hand-written fake | Repository, outbox, clock: simple behavior, many tests share it |
| Stub (NSubstitute `Returns`) | One-off query to an external port such as a catalog lookup |
| Mock (verify a call) | The call is the behavior: publishing a message, sending an email |

```csharp
public sealed class FakeOrderRepository : IOrderRepository
{
    private readonly Dictionary<Guid, Order> _store = [];

    public IReadOnlyCollection<Order> Saved => _store.Values;

    public Task AddAsync(Order order, CancellationToken ct)
    {
        _store[order.Id] = order;
        return Task.CompletedTask;
    }

    public Task<Order?> FindAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(_store.GetValueOrDefault(id));
}
```

NSubstitute and Moq caveats:

- NSubstitute can only intercept interfaces and virtual members; `Received()` on a non-virtual member silently does nothing useful. Substitute the interface, not the class.
- Argument matchers (`Arg.Any<T>()`) must be used for every argument in a call or none. Mixing raw values and matchers fails or matches the wrong call.
- For async methods return `Task.FromResult(x)` or use `Returns(x)` on `Task<T>`; a substitute returns a completed task by default for `Task`, but `ValueTask` needs explicit setup.
- `Arg.Any<CancellationToken>()` everywhere hides bugs where the token is dropped. Pass `TestContext.Current.CancellationToken` (v3) and match it when it matters.
- Moq 4.20.0 shipped a SponsorLink analyzer that read git email at build time. It was removed in a later 4.20.x, but many teams moved to NSubstitute. Treat dependency telemetry and license changes as a review item.

## Time and TimeProvider

Inject `TimeProvider`, register `TimeProvider.System` in production, and use `FakeTimeProvider` from `Microsoft.Extensions.TimeProvider.Testing` in tests.

```csharp
public sealed class ReservationTests
{
    [Fact]
    public void Reservation_expires_after_fifteen_minutes()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
        var reservation = Reservation.Create("SEAT-12A", clock);

        clock.Advance(TimeSpan.FromMinutes(14));
        Assert.False(reservation.IsExpired(clock));

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(reservation.IsExpired(clock));
    }

    [Fact]
    public async Task Retry_delay_completes_when_clock_advances()
    {
        var clock = new FakeTimeProvider();

        Task delay = Task.Delay(TimeSpan.FromMinutes(5), clock);
        Assert.False(delay.IsCompleted);

        clock.Advance(TimeSpan.FromMinutes(5));
        await delay.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
```

`FakeTimeProvider` only controls code that reads time or creates timers through the provider. `DateTime.UtcNow` and `Task.Delay(TimeSpan)` without the provider still use the real clock. `SetUtcNow` jumps to a time, `Advance` moves forward and fires due timers, and `CreateTimer` returns a timer that fires on `Advance`.

With xUnit 2.9.3, a test that uses `ConfigureAwait(false)` continuations with `FakeTimeProvider` can hang. Call `SynchronizationContext.SetSynchronizationContext(null)` first. xUnit v3 removed the custom context, so the workaround is not needed there.

## Handler Tests

```csharp
public sealed class CreateOrderHandlerTests
{
    private readonly FakeOrderRepository _orders = new();
    private readonly IProductCatalog _catalog = Substitute.For<IProductCatalog>();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly CreateOrderHandler _handler;

    public CreateOrderHandlerTests() => _handler = new CreateOrderHandler(_orders, _catalog, _clock);

    [Fact]
    public async Task Handle_creates_order_with_catalog_prices()
    {
        _catalog.GetPriceAsync("SKU-1", Arg.Any<CancellationToken>()).Returns(Money.Of(25, "USD"));
        var command = new CreateOrderCommand(Guid.NewGuid(), [new("SKU-1", 2)]);

        var result = await _handler.Handle(command, CancellationToken.None);

        var order = Assert.Single(_orders.Saved);
        Assert.Equal(result.OrderId, order.Id);
        Assert.Equal(Money.Of(50, "USD"), order.Total);
        Assert.Equal(_clock.GetUtcNow(), order.PlacedAt);
    }

    [Fact]
    public async Task Handle_unknown_sku_returns_not_found_and_saves_nothing()
    {
        _catalog.GetPriceAsync("SKU-X", Arg.Any<CancellationToken>()).Returns((Money?)null);

        await Assert.ThrowsAsync<ProductNotFoundException>(() =>
            _handler.Handle(new CreateOrderCommand(Guid.NewGuid(), [new("SKU-X", 1)]), CancellationToken.None));

        Assert.Empty(_orders.Saved);
    }
}
```

xUnit builds a new class instance per test, so the constructor is the arrange step and fields never leak between tests.

## Validator Tests

Treat validators as black boxes. See [fluent-validation](../../dotnet-api/references/fluent-validation.md).

```csharp
public sealed class CreateOrderValidatorTests
{
    private readonly CreateOrderValidator _validator = new(new FakeTimeProvider());

    [Fact]
    public async Task Valid_request_passes()
    {
        var result = await _validator.TestValidateAsync(new CreateOrderRequestBuilder().Build());

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task Non_positive_quantity_fails(int quantity)
    {
        var request = new CreateOrderRequestBuilder().WithQuantity(quantity).Build();

        var result = await _validator.TestValidateAsync(request);

        result.ShouldHaveValidationErrorFor("Lines[0].Quantity");
    }
}
```

`ShouldNotHaveAnyValidationErrors` is unverified in the FluentValidation docs; the documented form is `ShouldNotHaveValidationErrorFor(...)` per property.

## Pipeline Behavior Tests

Call `Handle` directly and pass a delegate as `next`. A flag proves whether the handler ran.

```csharp
public sealed class ValidationBehaviorTests
{
    [Fact]
    public async Task Invalid_request_short_circuits_before_next()
    {
        var behavior = new ValidationBehavior<CreateOrderCommand, CreateOrderResult>(
            [new CreateOrderCommandValidator()]);
        var nextCalled = false;

        var act = () => behavior.Handle(
            new CreateOrderCommand(Guid.Empty, []),
            () => { nextCalled = true; return Task.FromResult(new CreateOrderResult(Guid.NewGuid())); },
            CancellationToken.None);

        await Assert.ThrowsAsync<ValidationException>(act);
        Assert.False(nextCalled);
    }
}
```

## Assertion Libraries and Licensing

FluentAssertions 8 and later are free only for open-source and non-commercial use; commercial use requires a paid Xceed license (fluentassertions.com, NuGet 8.12.0 page). Version 7 remains open source. Options: plain xUnit `Assert` (no dependency, recommended default), Shouldly, or AwesomeAssertions (a community Apache 2.0 fork of the FluentAssertions 7 API). If you keep FluentAssertions, pin an exact 7.x version `<verify on NuGet>` and check your organization's policy. Never let a floating version cross the license boundary.

## Mutation Testing with Stryker

Coverage tells you code ran. Mutation testing tells you tests would notice a bug: Stryker changes operators, constants, and conditions, then reruns your tests. A surviving mutant is a missing assertion.

```json
{
  "stryker-config": {
    "project": "Orders.csproj",
    "reporters": ["html", "progress"],
    "thresholds": { "high": 85, "low": 65, "break": 65 },
    "mutate": ["!**/Migrations/**", "!**/*.Designer.cs"],
    "ignore-methods": ["*Logger.Log*"]
  }
}
```

Run `dotnet tool install -g dotnet-stryker`, then `dotnet stryker` from the test project folder. The run fails when the score drops strictly below `break`. Aim for high-risk domain code, not 100 percent everywhere. Stryker also has a preview MTP runner, selected with `--test-runner mtp` or `"test-runner": "mtp"` in the config (preview; verify results).

## Verification and CI

```bash
# VSTest (xunit 2.9.3)
dotnet test --filter "FullyQualifiedName~Orders.UnitTests" --collect:"XPlat Code Coverage"

# MTP with global.json opt-in (SDK 10)
dotnet test --project tests/Orders.UnitTests --coverage --coverage-output-format cobertura --report-trx
dotnet test -- --filter-class "*OrderTests"
```

```yaml
# .github/workflows/tests.yml (excerpt)
- uses: actions/setup-dotnet@v4
  with: { global-json-file: global.json }
- run: dotnet test --solution my-solution.sln --report-trx --coverage
- run: dotnet stryker --break-at 65
  working-directory: src/Services/Booking/tests/Orders.UnitTests
```

xUnit runs test collections (classes) in parallel by default. Share mutable static state only inside one `[Collection]`. Disable parallelism for an assembly with `[assembly: CollectionBehavior(DisableTestParallelization = true)]` only as a last resort. In v3, forward `TestContext.Current.CancellationToken` into async calls so cancelled runs stop promptly; the xUnit1051 analyzer flags missed spots.

## Critical Rules

1. Never read the wall clock or random source in code under test; inject `TimeProvider` and ID factories so tests stay deterministic.
2. Name tests `Method_condition_expected`; a vague name hides what broke.
3. One act and one behavior per test; multiple acts turn failures into guesswork.
4. Use real aggregates and value objects; mocking domain types tests the mock.
5. Prefer hand-written fakes for repositories; substitutes for ports with one-off behavior.
6. Assert outcomes (state, return values, raised events); verify calls only when the call is the behavior.
7. Use builders for test data; avoid test-only setters or constructors in production types.
8. Never mock validators; run them with `TestValidateAsync` against bad input.
9. Pin assertion library versions that have a license change (an exact FluentAssertions 7.x version) or use xUnit `Assert`.
10. Run mutation testing on critical domain code; coverage alone does not prove assertions exist.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: wall clock makes the test fail at midnight
var order = Order.Place(customerId, TimeProvider.System);

// ✅ CORRECT: FakeTimeProvider with a fixed start
var order = Order.Place(customerId, new FakeTimeProvider(new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero)));

// ❌ WRONG: vague name and multiple behaviors in one test
[Fact] public void Test1() { /* place, cancel, ship, assert everything */ }

// ✅ CORRECT: one behavior, sentence-style name
[Fact] public void Cancel_after_shipping_throws() { /* ... */ }

// ❌ WRONG: mocking the aggregate under test
var order = Substitute.For<Order>();

// ✅ CORRECT: real domain object from a builder
var order = new OrderBuilder().WithLine("SKU-1", 2).Build();

// ❌ WRONG: asserting an internal call count instead of the outcome
await repository.Received(1).AddAsync(Arg.Any<Order>(), Arg.Any<CancellationToken>());

// ✅ CORRECT: assert what was stored
var order = Assert.Single(_orders.Saved);
Assert.Equal(Money.Of(50, "USD"), order.Total);

// ❌ WRONG: Task.Delay with real time inside a test
await Task.Delay(TimeSpan.FromSeconds(2));

// ✅ CORRECT: advance the fake clock
clock.Advance(TimeSpan.FromSeconds(2));

// ❌ WRONG: loosely typed theory data that fails at runtime
public static IEnumerable<object[]> Cases => [[1, "a"], ["b", 2]];

// ✅ CORRECT: TheoryData checked by the compiler
public static TheoryData<int, string> Cases => new() { { 1, "a" }, { 2, "b" } };

// ❌ WRONG: mocking the validator to test the handler's validation
var validator = Substitute.For<IValidator<CreateOrderCommand>>();

// ✅ CORRECT: real validator, bad input
var result = await new CreateOrderCommandValidator().TestValidateAsync(invalidCommand);

// ❌ WRONG: floating FluentAssertions version crosses the license boundary
<PackageReference Include="FluentAssertions" Version="*" />

// ✅ CORRECT: xUnit Assert, or pin the Apache-licensed line
<PackageReference Include="FluentAssertions" Version="<verify 7.x on NuGet>" />
```

---

## Agent Gotchas

1. Agents write `async void` tests or forget `await`. xUnit v3 rejects `async void`; always return `Task` or `ValueTask`.
2. Agents mix v2 and v3 APIs: `IAsyncLifetime` returns `Task` in 2.9 and `ValueTask` in v3. Check which package the project references.
3. Agents add `Moq` or `FluentAssertions` by default. Check the existing test packages and the license first.
4. Agents call `DateTime.UtcNow` or `Guid.NewGuid()` inside assertions and expected values, making tests flaky.
5. Agents mock everything including the aggregate and the validator. Use real objects.
6. Agents write `dotnet test -- --filter ...` for VSTest projects. MTP arguments after `--` apply only in MTP mode; VSTest uses `--filter` directly.
7. Agents forget to assign `TimeProvider` to `Task.Delay` and then `Advance` the clock without effect.
8. Agents enable coverage with `--collect:"XPlat Code Coverage"` on an MTP project, where that VSTest collector is ignored.

## Prerequisites

- .NET 10+ SDK and a test project referencing the production project
- `xunit` 2.9.3 with `xunit.runner.visualstudio`, or `xunit.v3`
- `Microsoft.Extensions.TimeProvider.Testing` for `FakeTimeProvider`
- `dotnet-stryker` as a local or global tool for mutation testing

## Knowledge Sources

This skill paraphrases the following sources:

- xunit.net, Getting started with Microsoft Testing Platform (xUnit v3): runner opt-in through `global.json` and command options.
- Microsoft Learn, "Testing with dotnet test" and "Testing with FakeTimeProvider": MTP mode and `Advance` and `SetUtcNow` behavior.
- Microsoft Learn, "Mutation testing": Stryker thresholds, `break` semantics, and "don't chase 100 percent".
- Stryker Mutator blog, "Introducing the Microsoft Testing Platform runner for Stryker.NET": `--test-runner mtp`.
- Milan Jovanovic, "TimeProvider and FakeTimeProvider in .NET Tests": delays must use the same provider.
- InfoQ, "Fluent Assertions Library v8 Abandons Apache Licensing", and the AwesomeAssertions repository: license change and fork.
- fluentassertions.com and NuGet FluentAssertions 8.12.0: commercial terms for v8 and later.
- docs.fluentvalidation.net, Test Extensions: `TestValidateAsync`, `ShouldHaveValidationErrorFor`.
- xunit/xunit issue 3646 and community `global.json` notes: `xunit.v3` 4.x defaults to MTP v2; claims in this skill about version-specific behavior should be re-checked on release.

## Related Skills

- [integration-testing](integration-testing.md) - Tests with real infrastructure
- [end-to-end-testing](end-to-end-testing.md) - Cross-service journeys
- [ddd](../../dotnet-software-architecture/references/ddd.md) - Aggregates under test
- [mediatr](../../dotnet-api/references/mediatr.md) - Handlers and pipeline behaviors
- [fluent-validation](../../dotnet-api/references/fluent-validation.md) - Validators and `TestValidate`

## References

- [xUnit.net documentation](https://xunit.net/docs/getting-started/v3/microsoft-testing-platform)
- [Microsoft Learn: Testing with dotnet test](https://learn.microsoft.com/dotnet/core/testing/unit-testing-platform-integration-dotnet-test)
- [Microsoft Learn: Testing with FakeTimeProvider](https://learn.microsoft.com/dotnet/core/extensions/timeprovider-testing)
- [Microsoft Learn: Mutation testing](https://learn.microsoft.com/dotnet/core/testing/mutation-testing)
- [Stryker.NET](https://stryker-mutator.io/docs/stryker-net/introduction/)
- [Microsoft Learn: Unit testing best practices](https://learn.microsoft.com/dotnet/core/testing/unit-testing-best-practices)
