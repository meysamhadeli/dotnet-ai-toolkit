| Field | Value |
| --- | --- |
| name | integration-testing |
| description | Self-contained integration tests for .NET 10+ services: WebApplicationFactory hosts the API in-process, Testcontainers runs PostgreSQL (and RabbitMQ or MongoDB when needed) shared through an xUnit collection fixture, Respawn resets data, a test authentication handler replaces real identity, external services are faked, FakeTimeProvider controls time, Verify snapshots responses, and Wolverine tracked sessions test message flows. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.AspNetCore.Mvc.Testing, Testcontainers.PostgreSql 4+, Testcontainers.RabbitMq 4+, Respawn 7+, xunit 2.9+, Verify.Xunit, Microsoft.Extensions.TimeProvider.Testing, Npgsql.EntityFrameworkCore.PostgreSQL |
| source | Microsoft Learn - Integration tests in ASP.NET Core; Testcontainers for .NET; Respawn (jbogard/Respawn); xUnit shared context; Milan Jovanovic; Verify (Simon Cropp); Wolverine testing docs; NuGet package pages (checked 2026-12-21); paraphrased guidance |
| verified_with | Testcontainers 4.x (4.17.0 latest stable); Respawn 7.0.0; xunit 2.9.3; Microsoft.Extensions.TimeProvider.Testing 11.1.0 (NuGet checked 2026-12-21); .NET SDK 10.0.103 |
| last_verified | 2026-12-21 |
| verification_status | partially-verified |

# Integration Testing

## Overview

Integration tests call the API over HTTP and run it against real infrastructure. The host is `WebApplicationFactory<Program>`, Testcontainers starts Docker containers, a collection fixture shares one set of containers across test classes, and Respawn clears tables before each test. Authentication and third-party calls are replaced with test doubles; everything else is real, so routing, binding, validation, DI wiring, EF Core translation, and constraints are all exercised together.

### Version Compatibility

See [version-aware workflow](../../../version-awareness.md) before changing test infrastructure packages. `Microsoft.AspNetCore.Mvc.Testing` must match the project's ASP.NET Core major (10.x for .NET 10). Testcontainers 4.x, Respawn 7.x, and the xUnit major should match the project; the package versions in `verified_with` were checked on NuGet on 2026-12-21. Confirm unverified APIs noted below against the installed versions.

### Benefits

✅ Validates routing, model binding, validation, DI wiring, and persistence together
✅ Real PostgreSQL behavior: constraints, SQL translation, and transactions are exercised
✅ One container per collection, not per test class, keeps the suite fast
✅ Respawn resets data in milliseconds without recreating the schema
✅ No wrapper library: the setup is visible in the skill and portable across repositories

### Where integration tests stop

| Not here | Why | Use instead |
| --- | --- | --- |
| Business rules in aggregates | Slow feedback for pure logic | [unit-testing](unit-testing.md) |
| Cross-service journeys | Needs several running services | [end-to-end-testing](end-to-end-testing.md) |
| Third-party sandboxes | Flaky and outside your control | Fakes or contract tests |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Testing an HTTP endpoint end to end | `WebApplicationFactory<Program>` | Covers the full middleware pipeline |
| Testing a query or constraint only | Direct `DbContext` test in the same collection | Cheaper than an HTTP round trip |
| Handler commits its own transaction | Respawn reset before each test | Transaction rollback cannot undo committed data |
| Single `DbContext`, no commits | Transaction rollback | Fastest reset |
| Test changes the schema or needs full isolation | Dedicated container for that test class | Slow, but isolated |
| Many classes share one database | `ICollectionFixture<T>` | One container start for the whole collection |
| External HTTP or gRPC dependency | Fake service or stub `HttpMessageHandler` | Keep the database real, fake the rest |
| Endpoint behind `[Authorize]` | Test authentication handler | No token server in the loop |
| Time-dependent rule | `FakeTimeProvider` registered in the factory | Deterministic expiry and scheduling |
| Large JSON response | Verify snapshot with scrubbing | Avoids dozens of brittle asserts |
| Message consumer or outbox | Wolverine tracked session or RabbitMQ container | Waits for the whole async chain |

## Quick Reference

| Concern | Package or type | Notes |
| --- | --- | --- |
| In-process host | `WebApplicationFactory<TEntryPoint>` | Needs `Program` visible to the test project |
| Container | `PostgreSqlBuilder` (Testcontainers.PostgreSql) | Pin the image, e.g. `postgres:17-alpine` |
| Shared lifetime | `ICollectionFixture<T>` and `[Collection]` | One fixture instance per collection |
| Schema | `Database.MigrateAsync()` | Use migrations, not `EnsureCreated()` |
| Data reset | `Respawner` (Respawn) with `DbAdapter.Postgres` | Create after migrations so it sees the tables |
| Auth | Custom `AuthenticationHandler<T>` | Claims supplied through a header |
| Time | `FakeTimeProvider` | Replace `TimeProvider` in `ConfigureTestServices` |
| Snapshots | `Verify.Xunit` | Review `.received` files, commit `.verified` |
| Broker | `RabbitMqBuilder` or stubbed transports | Wolverine: `StubAllExternalTransports()` |

## Structure

```
tests/{Name}.IntegrationTests/
├── {Name}.IntegrationTests.csproj
├── Infrastructure/
│   ├── ApiFactory.cs
│   ├── IntegrationTestCollection.cs
│   ├── IntegrationTestBase.cs
│   ├── TestAuthHandler.cs
│   ├── FakePaymentGateway.cs
│   └── TestLoggingExtensions.cs
├── Orders/
│   ├── CreateOrderTests.cs
│   ├── OrderExpiryTests.cs
│   └── GetOrderSnapshotTests.cs
└── Messaging/
    └── OrderPlacedConsumerTests.cs
```

## Templates

### Test project

The test SDK and runner versions follow your repository's existing pins. The repository uses xunit 2.9.3; for `xunit.v3`, lifecycle methods return `ValueTask` and the project is an executable.

```xml
<!-- tests/{Name}.IntegrationTests/{Name}.IntegrationTests.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <!-- Versions: confirm the latest patch on NuGet before pinning; Respawn and Testcontainers majors are the ones used here -->
    <PackageReference Include="Microsoft.AspNetCore.Mvc.Testing" Version="<verify on NuGet>" />
    <PackageReference Include="Microsoft.Extensions.TimeProvider.Testing" Version="<verify on NuGet>" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="<verify on NuGet>" />
    <PackageReference Include="Respawn" Version="7.x" />
    <PackageReference Include="Testcontainers.PostgreSql" Version="4.x" />
    <PackageReference Include="Testcontainers.RabbitMq" Version="4.x" />
    <PackageReference Include="Verify.Xunit" Version="<verify on NuGet>" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="<verify on NuGet>" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\src\{Name}.Api\{Name}.Api.csproj" />
  </ItemGroup>
</Project>
```

Expose the entry point once in the API project:

```csharp
// src/{Name}.Api/Program.cs (bottom)
public partial class Program { }
```

### API factory

The factory owns the containers, replaces the app's `DbContext` registration with the container connection string, swaps the clock, authentication, and external gateway for test doubles, and resets data with Respawn.

```csharp
// tests/{Name}.IntegrationTests/Infrastructure/ApiFactory.cs
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Respawn;
using Testcontainers.PostgreSql;
using Xunit;
using {Name}.Api.Data;

namespace {Name}.IntegrationTests.Infrastructure;

public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public static readonly DateTimeOffset StartTime = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private NpgsqlConnection _connection = default!;
    private Respawner _respawner = default!;

    public FakeTimeProvider Clock { get; } = new(StartTime);
    public FakePaymentGateway Payments { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options =>
                options.UseNpgsql(_postgres.GetConnectionString())
                       .UseSnakeCaseNamingConvention());

            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);

            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(Payments);

            services.AddAuthentication(TestAuthHandler.Scheme)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.Scheme, _ => { });
        });
    }

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.MigrateAsync();
        }

        _connection = new NpgsqlConnection(_postgres.GetConnectionString());
        await _connection.OpenAsync();
        _respawner = await Respawner.CreateAsync(_connection, new RespawnerOptions
        {
            DbAdapter = DbAdapter.Postgres,
            TablesToIgnore = ["__EFMigrationsHistory"],
        });
    }

    public async Task ResetAsync()
    {
        await _respawner.ResetAsync(_connection);
        Clock.SetUtcNow(StartTime);
        Payments.Reset();
    }

    public new async Task DisposeAsync()
    {
        await _connection.DisposeAsync();
        await _postgres.DisposeAsync();
        await base.DisposeAsync();
    }
}
```

Notes: `ConfigureTestServices` runs after the application's registrations, so the removal and replacement win. Accessing `Services` creates the host, which is why the container must be started first. In `xunit.v3`, `DisposeAsync` returns `ValueTask` and conflicts with `WebApplicationFactory.DisposeAsync`; implement `IAsyncLifetime` on a separate fixture class that owns the factory in that case.

### Collection and base class

The collection shares one container; the base class resets data before every test.

```csharp
// tests/{Name}.IntegrationTests/Infrastructure/IntegrationTestCollection.cs
using Xunit;

namespace {Name}.IntegrationTests.Infrastructure;

[CollectionDefinition(Name)]
public sealed class IntegrationTestCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "Integration";
}
```

```csharp
// tests/{Name}.IntegrationTests/Infrastructure/IntegrationTestBase.cs
using Xunit;

namespace {Name}.IntegrationTests.Infrastructure;

[Collection(IntegrationTestCollection.Name)]
public abstract class IntegrationTestBase(ApiFactory factory) : IAsyncLifetime
{
    protected ApiFactory Factory { get; } = factory;
    protected HttpClient Client { get; } = factory.CreateClient();

    // xUnit creates a new instance per test, so this resets before each one.
    public Task InitializeAsync() => Factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    protected HttpClient ClientFor(string userId, params string[] roles)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, userId);
        if (roles.Length > 0)
            client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, string.Join(',', roles));
        return client;
    }
}
```

### Feature test

Tests call the real endpoint and check the database through a scope.

```csharp
// tests/{Name}.IntegrationTests/Orders/CreateOrderTests.cs
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using {Name}.Api.Data;
using {Name}.IntegrationTests.Infrastructure;

namespace {Name}.IntegrationTests.Orders;

public sealed class CreateOrderTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Create_ValidRequest_Returns201AndPersistsOrder()
    {
        // Arrange
        var client = ClientFor("user-1", "customer");
        var request = new { OrderNumber = "ORD-123", Lines = new[] { new { Sku = "SKU-1", Quantity = 2 } } };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/orders", request);

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var order = await db.Orders.AsNoTracking().SingleAsync(o => o.OrderNumber == "ORD-123");
        Assert.Equal(ApiFactory.StartTime, order.PlacedAt);
    }

    [Fact]
    public async Task Create_WithoutCredentials_Returns401()
    {
        var response = await Client.PostAsJsonAsync("/api/v1/orders", new { OrderNumber = "ORD-124" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Create_DuplicateOrderNumber_Returns409()
    {
        var client = ClientFor("user-1", "customer");
        var request = new { OrderNumber = "ORD-125", Lines = new[] { new { Sku = "SKU-1", Quantity = 1 } } };
        await client.PostAsJsonAsync("/api/v1/orders", request);

        var second = await client.PostAsJsonAsync("/api/v1/orders", request);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }
}
```

The 409 test proves the unique index and the exception-to-problem-details mapping work with real PostgreSQL, which an in-memory provider cannot show. See [problem-details](../../dotnet-api/references/problem-details.md).

## Authentication in Tests

Replace the real scheme with a handler that builds a principal from request headers. This keeps `[Authorize]`, role, and policy checks active without a token server. Requests without the header stay anonymous, so 401 and 403 paths are testable.

```csharp
// tests/{Name}.IntegrationTests/Infrastructure/TestAuthHandler.cs
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace {Name}.IntegrationTests.Infrastructure;

public sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme = "Test";
    public const string UserHeader = "X-Test-User";
    public const string RolesHeader = "X-Test-Roles";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(UserHeader, out var user))
            return Task.FromResult(AuthenticateResult.NoResult());

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.ToString()),
            new(ClaimTypes.Name, user.ToString()),
        };

        if (Request.Headers.TryGetValue(RolesHeader, out var roles))
            claims.AddRange(roles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(r => new Claim(ClaimTypes.Role, r)));

        var identity = new ClaimsIdentity(claims, Scheme);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
```

Keep the handler in the test project only; never reference it from production code. Add a small number of tests against the real JWT scheme (a locally signed token) if token validation settings are part of what you must prove. See [authorization](../../dotnet-api/references/authorization.md).

## Fake External Services

Fake at the port. A hand-written fake is shared across tests and can record calls and simulate failures.

```csharp
// tests/{Name}.IntegrationTests/Infrastructure/FakePaymentGateway.cs
public sealed class FakePaymentGateway : IPaymentGateway
{
    private readonly List<ChargeRequest> _charges = [];

    public IReadOnlyList<ChargeRequest> Charges => _charges;
    public bool ShouldFail { get; set; }

    public Task<ChargeResult> ChargeAsync(ChargeRequest request, CancellationToken ct)
    {
        _charges.Add(request);
        return Task.FromResult(ShouldFail
            ? ChargeResult.Declined("insufficient_funds")
            : ChargeResult.Approved($"ch_{_charges.Count}"));
    }

    public void Reset()
    {
        _charges.Clear();
        ShouldFail = false;
    }
}
```

For typed `HttpClient` dependencies, replace the primary handler instead of the client interface so serialization and resilience handlers still run:

```csharp
services.AddHttpClient<IFlightClient>()
    .ConfigurePrimaryHttpMessageHandler(() => new StubHttpMessageHandler(request =>
        request.RequestUri!.AbsolutePath == "/api/v1/flights/FL-1"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { Id = "FL-1", Seats = 3 }) }
            : new HttpResponseMessage(HttpStatusCode.NotFound)));
```

Test failure paths too: set `ShouldFail`, assert the endpoint returns the mapped status, and check that no order was persisted.

## Controlling Time

Register `FakeTimeProvider` in the factory (shown above) and advance it from the test.

```csharp
public sealed class OrderExpiryTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Unpaid_order_expires_after_thirty_minutes()
    {
        var client = ClientFor("user-1", "customer");
        var created = await client.PostAsJsonAsync("/api/v1/orders", new { OrderNumber = "ORD-9", Lines = new[] { new { Sku = "SKU-1", Quantity = 1 } } });
        var id = (await created.Content.ReadFromJsonAsync<IdResponse>())!.Id;

        Factory.Clock.Advance(TimeSpan.FromMinutes(31));
        var order = await client.GetFromJsonAsync<OrderResponse>($"/api/v1/orders/{id}");

        Assert.Equal("Expired", order!.Status);
    }

    private sealed record IdResponse(Guid Id);
    private sealed record OrderResponse(string Status);
}
```

Database defaults such as `now()` bypass the fake clock; set timestamps in code through `TimeProvider`, or assert only on values that the application sets.

## Snapshot Testing with Verify

Use snapshots for large, stable response shapes. Verify serializes the object, scrubs GUIDs and dates by default, and compares with a committed `.verified.txt` file. Review each change as a diff.

```csharp
using VerifyXunit;

[UsesVerify]
public sealed class GetOrderSnapshotTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Get_returns_expected_shape()
    {
        var client = ClientFor("user-1", "customer");
        await client.PostAsJsonAsync("/api/v1/orders", new { OrderNumber = "ORD-77", Lines = new[] { new { Sku = "SKU-1", Quantity = 3 } } });

        var json = await client.GetStringAsync("/api/v1/orders/by-number/ORD-77");

        await Verifier.VerifyJson(json);
    }
}
```

Keep snapshots small and scrub non-deterministic values (ids, timestamps, tokens). Do not snapshot entire databases or huge payloads: reviewers stop reading them, and then approvals become rubber stamps. The `[UsesVerify]` attribute is needed for xUnit 2 (confirm for your Verify version; unverified for xUnit v3).

## Messaging Tests

Choose the fidelity that matches the risk:

| Level | Setup | Proves |
| --- | --- | --- |
| Stubbed transport | Wolverine `StubAllExternalTransports()` or `DisableAllExternalWolverineTransports()` | Handler logic, outbox rows, published messages |
| Real broker | `RabbitMqBuilder` container | Topology, serialization, routing keys, redelivery |

Stubbed transports with a tracked session wait for the whole handler chain, including cascading messages:

```csharp
// ApiFactory.ConfigureTestServices
services.DisableAllExternalWolverineTransports();
```

```csharp
using Wolverine.Tracking;

public sealed class OrderPlacedConsumerTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Placing_an_order_publishes_OrderPlaced_and_reserves_stock()
    {
        // Unverified: confirm the Wolverine host accessor for your version before using this call.
        var session = await Factory.Services.GetRequiredService<IHost>()
            .InvokeMessageAndWaitAsync(new PlaceOrder("ORD-5", "SKU-1", 2));

        var published = session.Sent.SingleMessage<OrderPlaced>();
        Assert.Equal("ORD-5", published.OrderNumber);

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(98, (await db.Stock.SingleAsync(s => s.Sku == "SKU-1")).Available);
    }
}
```

For a real broker, add the container to the factory and wire its connection string:

```csharp
private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder().WithImage("rabbitmq:4-management").Build();

// InitializeAsync: await _rabbit.StartAsync();
// ConfigureWebHost: builder.UseSetting("ConnectionStrings:rabbitmq", _rabbit.GetConnectionString());
```

Start independent containers in parallel with `Task.WhenAll`. Unique queue names per test run, and polling with a timeout for results, prevent cross-test interference. See [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md).

## Diagnostics: Capture Logs on Failure

Route application logs to the xUnit output so CI failures are explained. The shared factory holds the current test's output helper; the base class sets it in its constructor, which is safe because tests in one collection run sequentially.

```csharp
// Infrastructure/TestLoggingExtensions.cs
public sealed class OutputLoggerProvider(Func<ITestOutputHelper?> output) : ILoggerProvider
{
    public ILogger CreateLogger(string category) => new OutputLogger(category, output);
    public void Dispose() { }

    private sealed class OutputLogger(string category, Func<ITestOutputHelper?> output) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Information;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level)) return;
            try { output()?.WriteLine($"[{level}] {category}: {formatter(state, ex)}{(ex is null ? "" : Environment.NewLine + ex)}"); }
            catch (InvalidOperationException) { /* test already finished */ }
        }
    }
}
```

```csharp
// ApiFactory
public ITestOutputHelper? Output { get; set; }

// ApiFactory.ConfigureWebHost
builder.ConfigureLogging(logging =>
{
    logging.ClearProviders();
    logging.AddProvider(new OutputLoggerProvider(() => Output));
});
```

Accept `ITestOutputHelper` in the test class constructor and assign `factory.Output = output`. Raise the filter for `Microsoft.EntityFrameworkCore.Database.Command` only when debugging a query.

## Verification and CI

```bash
dotnet test tests/{Name}.IntegrationTests --logger "trx;LogFileName=integration.trx"
```

- Docker must be running; the first run pulls pinned images, so cache or pre-pull them in CI.
- Tests in one collection run sequentially, so resets cannot race. Different collections run in parallel, so give each its own container.
- Replace external HTTP or gRPC clients in `ConfigureTestServices` with fakes; never call real services.
- Run integration tests after unit tests and before end-to-end tests. Publish TRX and snapshot `.received` files on failure.
- Ryuk (Testcontainers resource reaper) cleans stray containers; disable it only in restricted CI, and then remove containers explicitly.

## Critical Rules

1. Use `WebApplicationFactory<Program>` for HTTP tests; add `public partial class Program { }` to top-level-statement apps
2. Start containers in `InitializeAsync` and dispose them in `DisposeAsync`
3. One collection fixture per collection; never start a container per test class or per test
4. Use the container connection string; never hardcode ports or hosts
5. Run `MigrateAsync()` before creating the Respawner
6. Reset data in the base class, not inside individual tests
7. Pin image tags (`postgres:17-alpine`); never use `latest`
8. Keep each test independent: it must pass alone and in any order
9. Pass `CancellationToken` through async calls in test helpers
10. Replace authentication, clock, and external gateways in `ConfigureTestServices`, not in production code
11. Scrub non-deterministic values before snapshot comparison

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: hard-coded local database that CI cannot reach
options.UseNpgsql("Host=localhost;Database=orders;");

// ✅ CORRECT: connection string from the Testcontainers instance
options.UseNpgsql(_postgres.GetConnectionString());

// ❌ WRONG: new container for every test class
public class CreateOrderTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder().Build();
}

// ✅ CORRECT: one container shared through the collection fixture
[Collection(IntegrationTestCollection.Name)]
public sealed class CreateOrderTests(ApiFactory factory) : IntegrationTestBase(factory) { }

// ❌ WRONG: EnsureCreated skips migrations, so Respawn and EF history drift apart
await db.Database.EnsureCreatedAsync();

// ✅ CORRECT: apply the same migrations that production uses
await db.Database.MigrateAsync();

// ❌ WRONG: floating image tag changes under the suite
new PostgreSqlBuilder().WithImage("postgres:latest").Build();

// ✅ CORRECT: pinned image tag
new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();

// ❌ WRONG: InMemory provider hides constraints and SQL translation bugs
services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase("tests"));

// ✅ CORRECT: real PostgreSQL in a container
services.AddDbContext<AppDbContext>(o => o.UseNpgsql(_postgres.GetConnectionString()));

// ❌ WRONG: tests forge JWTs with a hard-coded key copied from production config
var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(signingCredentials: prodCredentials));

// ✅ CORRECT: test authentication handler that sets claims from headers
client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, "user-1");

// ❌ WRONG: Thread.Sleep waits for a background consumer
Thread.Sleep(3000);

// ✅ CORRECT: tracked session or bounded polling
var session = await host.InvokeMessageAndWaitAsync(new PlaceOrder("ORD-5", "SKU-1", 2));

// ❌ WRONG: tests depend on the real clock
Assert.True(order.PlacedAt > DateTimeOffset.UtcNow.AddSeconds(-5));

// ✅ CORRECT: FakeTimeProvider registered in the factory
Assert.Equal(ApiFactory.StartTime, order.PlacedAt);

// ❌ WRONG: a dozen field-by-field asserts on a large response
Assert.Equal("ORD-77", order.OrderNumber);
Assert.Equal("Placed", order.Status);
Assert.Equal(3, order.Lines[0].Quantity); // ...and so on

// ✅ CORRECT: one reviewed snapshot; Verify scrubs GUIDs and dates by default
await Verifier.VerifyJson(json);
```

---

## Agent Gotchas

1. Agents call `Respawner.CreateAsync` before migrations run, so Respawn sees no tables and resets nothing.
2. Agents register the `DbContext` in the factory without `RemoveAll<DbContextOptions<T>>`, leaving two providers and unpredictable behavior.
3. Agents use the `InMemory` EF provider "for speed"; it lacks constraints, transactions, and real SQL translation.
4. Agents access `Services` or `CreateClient()` in the factory constructor, building the host before the container connection string exists.
5. Agents forget `public partial class Program { }`, so `WebApplicationFactory<Program>` cannot see the entry point.
6. Agents mix xUnit v2 and v3 lifecycle signatures (`Task` versus `ValueTask`) and the factory stops compiling.
7. Agents add `Thread.Sleep` for consumers and outbox dispatch instead of tracked sessions or polling.
8. Agents create a separate container for every class and parallelize classes, making the suite slow and flaky.

## Prerequisites

- .NET 10+ SDK and Docker (or compatible runtime) available to the test runner
- An API project exposing `Program` and registering `TimeProvider` and its external ports for substitution
- EF Core migrations for the database under test
- For message tests: Wolverine (or the broker client) referenced by the API project

## Knowledge Sources

This skill paraphrases the following sources:

- Microsoft Learn, "Integration tests in ASP.NET Core": `WebApplicationFactory`, `ConfigureTestServices`, and test authentication patterns.
- Milan Jovanovic, "Testcontainers Best Practices for .NET Integration Testing": collection fixtures for shared containers and cleaning between tests.
- Testcontainers for .NET docs and the PostgreSQL module: builders, connection strings, image pinning.
- Jimmy Bogard, Respawn repository: resetting data without recreating the schema.
- Wolverine docs, "Test Automation Support": tracked sessions, `StubAllExternalTransports()`, `DisableAllExternalWolverineTransports()`.
- Code Maze and David Gardiner on Verify: snapshot workflow, default scrubbing of GUIDs and dates.
- xUnit.net, "Shared context": collection fixtures.

## Related Skills

- [unit-testing](unit-testing.md) - Isolated tests without infrastructure
- [end-to-end-testing](end-to-end-testing.md) - Full stack tests
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - DbContext and migrations under test
- [cqrs](../../dotnet-software-architecture/references/cqrs.md) - Commands and queries sent through the API
- [authorization](../../dotnet-api/references/authorization.md) - Auth in test hosts
- [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md) - Outbox and tracked sessions

## References

- [Microsoft Learn: Integration tests in ASP.NET Core](https://learn.microsoft.com/aspnet/core/test/integration-tests)
- [Testcontainers for .NET](https://dotnet.testcontainers.org/)
- [Testcontainers PostgreSQL module](https://dotnet.testcontainers.org/modules/postgres/)
- [Respawn on GitHub](https://github.com/jbogard/Respawn)
- [xUnit.net shared context](https://xunit.net/docs/shared-context)
- [Verify on GitHub](https://github.com/VerifyTests/Verify)
- [Wolverine: Test automation support](https://wolverinefx.net/guide/testing)
