| Field | Value |
| --- | --- |
| name | end-to-end-testing |
| description | End-to-end tests for .NET 10+ distributed apps: Aspire.Hosting.Testing with DistributedApplicationTestingBuilder, API journey tests across services, Playwright for .NET UI tests, Testcontainers fallbacks, API-driven data seeding, eventual-consistency waits, flaky-test avoidance, parallelism, and CI. Use when verifying a critical user journey across service boundaries. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Aspire.Hosting.Testing, xunit 2.9+ (or xunit.v3), Microsoft.Playwright, Testcontainers, Respawn |
| source | Microsoft Learn Aspire testing docs; Playwright .NET docs; Anton Dev Tips; Milan Jovanovic; Jeremy Miller (Wolverine); NuGet package pages (checked 2026-12-21); paraphrased guidance |
| verified_with | Aspire.Hosting.Testing 13.0.0 (compile validated); xunit 2.9.3; xunit.v3 4.0.4; Testcontainers 4.17.0; Respawn 7.0.0; .NET SDK 10.0.103 |
| last_verified | 2026-12-21 |
| verification_status | partially-verified |

# End-to-End Testing

## Overview

End-to-end (E2E) tests start the real services and their real dependencies, then drive a user journey through the public surface: HTTP through the gateway, a message on a broker, or a browser. They are the slowest and most fragile tests, so keep few. Cover critical paths such as "register passenger, search flight, book seat, receive confirmation", and push detail down to [unit-testing](unit-testing.md) and [integration-testing](integration-testing.md).

For a .NET 10 system built on Aspire, the best harness is the AppHost itself: `DistributedApplicationTestingBuilder` launches the same resource graph (databases, broker, services) that developers run, so the test exercises service discovery, `WaitFor` ordering, and configuration exactly as deployed. Use Testcontainers plus `WebApplicationFactory` only when there is no AppHost or when a single service is enough.

Version check: follow [version-aware workflow](../../../version-awareness.md) and keep `Aspire.Hosting.Testing` on the project's Aspire major. `CreateAsync`, `BuildAsync`, `StartAsync`, `ResourceNotifications.WaitForResourceHealthyAsync`, and `CreateHttpClient` verified against `Aspire.Hosting.Testing` 13.0.0; newer Aspire majors can change the testing builder. xUnit 2.x and `xunit.v3` lifecycle signatures differ.

Three kinds of E2E tests are covered here:

| Kind | Driver | Use for |
| --- | --- | --- |
| API journey | `HttpClient` from the AppHost | Multi-service flows, async messaging, auth |
| Browser journey | Playwright | UI-critical flows, login redirects, forms |
| Message journey | Broker client or Wolverine tracking | Event consumers, outbox delivery |

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| Start the system | `DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>()` | Package `Aspire.Hosting.Testing` |
| Share the system | `ICollectionFixture<AppFixture>` | Start containers once per run |
| Readiness | `app.ResourceNotifications.WaitForResourceHealthyAsync(name, ct)` | Always pass a timeout token |
| Clients | `app.CreateHttpClient("booking-service")` | Aspire resolves the endpoint |
| Connection strings | `await app.GetConnectionStringAsync("flight")` | For direct DB checks and Respawn |
| Test data | Create through the public API | Unique ids per test |
| Async results | Poll with timeout (`Eventually`) | Never fixed `Task.Delay` |
| Browser | `Microsoft.Playwright` with auto-waiting locators | Record traces on failure |
| Isolation | Unique data per test, optional Respawn between classes | Do not rely on order |
| CI | Docker-enabled runner, separate job, retained logs and traces | Run after unit and integration stages |

## Structure

```
tests/
└── EndToEnd.Tests/
    ├── EndToEnd.Tests.csproj
    ├── Infrastructure/
    │   ├── AppFixture.cs              // starts AppHost once
    │   ├── E2ECollection.cs
    │   ├── Eventually.cs              // polling helper
    │   └── TestUsers.cs               // token acquisition
    ├── Journeys/
    │   ├── BookFlightJourneyTests.cs
    │   └── OrderConfirmationEventTests.cs
    └── Browser/
        ├── PlaywrightFixture.cs
        └── CheckoutUiTests.cs
```

## Project Setup

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <IsPackable>false</IsPackable>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <!-- Pin Aspire.Hosting.Testing to the same version as the AppHost's Aspire packages. Verify all versions on NuGet. -->
    <PackageReference Include="Aspire.Hosting.Testing" Version="<match AppHost Aspire version>" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="<verify on NuGet>" />
    <PackageReference Include="Microsoft.Playwright" Version="<verify on NuGet>" />
    <PackageReference Include="Respawn" Version="<verify on NuGet>" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="<verify on NuGet>" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\src\Aspire\src\AppHost\AppHost.csproj" />
  </ItemGroup>
</Project>
```

The AppHost project reference generates the `Projects.*` type used by `CreateAsync<T>()`. Pin `Aspire.Hosting.Testing` to the same version as the AppHost's Aspire packages.

## Core Pattern: Shared AppHost Fixture

Starting containers takes seconds to minutes. Build the application once and share it across every test class through a collection fixture.

```csharp
// Infrastructure/AppFixture.cs
using Aspire.Hosting.Testing;

namespace EndToEnd.Tests.Infrastructure;

public sealed class AppFixture : IAsyncLifetime
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(3);
    private DistributedApplication _app = default!;

    public DistributedApplication App => _app;

    public async Task InitializeAsync()
    {
        var builder = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.AppHost>(["--environment=Testing"]);

        builder.Services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        builder.Services.AddLogging(logging => logging
            .SetMinimumLevel(LogLevel.Information)
            .AddFilter("Aspire.Hosting.Dcp", LogLevel.Warning)
            .AddFilter("Microsoft.AspNetCore", LogLevel.Warning));

        _app = await builder.BuildAsync();
        await _app.StartAsync();

        using var cts = new CancellationTokenSource(StartupTimeout);
        foreach (var resource in new[] { "postgres", "rabbitmq", "flight-service", "booking-service", "passenger-service" })
            await _app.ResourceNotifications.WaitForResourceHealthyAsync(resource, cts.Token);
    }

    public HttpClient CreateClient(string resource) => _app.CreateHttpClient(resource);

    public Task<string?> ConnectionStringAsync(string resource) => _app.GetConnectionStringAsync(resource);

    public async Task DisposeAsync() => await _app.DisposeAsync();
}

[CollectionDefinition(Name)]
public sealed class E2ECollection : ICollectionFixture<AppFixture>
{
    public const string Name = "E2E";
}
```

Notes:

- `WaitFor(...)` in the AppHost orders startup; `WaitForResourceHealthyAsync` in the test confirms health checks pass before the first request. Both are needed.
- A resource without a health check reports healthy once running, so add readiness endpoints in [observability](../../dotnet-api/references/open-telemetry.md).
- Pass arguments to the AppHost through `CreateAsync<T>(args)` to change configuration for tests, for example to disable persistent volumes or randomize ports.
- Unverified: the `xunit.v3` lifecycle signature (`ValueTask`) for this fixture; confirm against the xunit.v3 version in use.

## API Journey Test

```csharp
// Journeys/BookFlightJourneyTests.cs
using System.Net;
using System.Net.Http.Json;

namespace EndToEnd.Tests.Journeys;

[Collection(E2ECollection.Name)]
public sealed class BookFlightJourneyTests(AppFixture fixture)
{
    [Fact]
    public async Task Booking_a_seat_confirms_the_booking_and_reserves_the_seat()
    {
        // Arrange: seed through the public API, with unique data for this test
        var token = await TestUsers.GetTokenAsync(fixture, "e2e-user");
        var flights = fixture.CreateClient("flight-service").WithBearer(token);
        var bookings = fixture.CreateClient("booking-service").WithBearer(token);
        var flightNumber = $"E2E-{Guid.NewGuid():N}"[..12];

        var flight = await flights.PostAsJsonAsync("/api/v1/flights", new
        {
            FlightNumber = flightNumber,
            DepartureAirportId = "THR",
            ArriveAirportId = "IST",
            Seats = 10,
        });
        flight.EnsureSuccessStatusCode();
        var flightId = (await flight.Content.ReadFromJsonAsync<IdResponse>())!.Id;

        // Act
        var create = await bookings.PostAsJsonAsync("/api/v1/bookings", new { FlightId = flightId, SeatNumber = "1A" });

        // Assert: the call is accepted, the final state is eventually consistent
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var bookingId = (await create.Content.ReadFromJsonAsync<IdResponse>())!.Id;

        var booking = await Eventually.WaitAsync(
            async ct => await bookings.GetFromJsonAsync<BookingResponse>($"/api/v1/bookings/{bookingId}", ct),
            b => b is { Status: "Confirmed" },
            timeout: TimeSpan.FromSeconds(30));

        Assert.Equal(flightId, booking!.FlightId);

        var seats = await Eventually.WaitAsync(
            async ct => await flights.GetFromJsonAsync<SeatResponse[]>($"/api/v1/flights/{flightId}/seats", ct),
            s => s!.Any(x => x.SeatNumber == "1A" && x.IsReserved),
            timeout: TimeSpan.FromSeconds(30));

        Assert.NotNull(seats);
    }

    private sealed record IdResponse(Guid Id);
    private sealed record BookingResponse(Guid Id, Guid FlightId, string Status);
    private sealed record SeatResponse(string SeatNumber, bool IsReserved);
}
```

Duplicate the request and response records in the test project instead of referencing service DTOs. A rename in a service then fails the E2E test, which is the point: it protects the wire contract.

## Waiting for Eventual Consistency

Outbox delivery, broker hops, and projections complete after the HTTP call returns. A fixed `Task.Delay` is either too short (flaky) or too long (slow). Poll until a condition holds, with a hard timeout.

```csharp
// Infrastructure/Eventually.cs
namespace EndToEnd.Tests.Infrastructure;

public static class Eventually
{
    public static async Task<T> WaitAsync<T>(
        Func<CancellationToken, Task<T>> probe,
        Func<T, bool> done,
        TimeSpan? timeout = null,
        TimeSpan? interval = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
        var delay = interval ?? TimeSpan.FromMilliseconds(250);
        T? last = default;
        Exception? lastError = null;

        while (!cts.IsCancellationRequested)
        {
            try
            {
                last = await probe(cts.Token);
                if (done(last)) return last;
            }
            catch (HttpRequestException ex) { lastError = ex; }
            catch (OperationCanceledException) { break; }

            try { await Task.Delay(delay, cts.Token); }
            catch (OperationCanceledException) { break; }
        }

        throw new TimeoutException(
            $"Condition not met within the timeout. Last value: {last?.ToString() ?? "<null>"}", lastError);
    }
}
```

Make failures actionable: the exception carries the last observed value. Keep timeouts generous in CI (cold containers) and fixed, not scaled up to hide slow code.

## Message Journey Test

Assert on the observable result of a consumer, not on the broker internals. When the test host runs a Wolverine service in-process, use tracked sessions; against the full AppHost, poll the effect.

```csharp
// In-process service host (WebApplicationFactory or Host) with Wolverine
var session = await host
    .TrackActivity()
    .IncludeExternalTransports()
    .Timeout(TimeSpan.FromSeconds(30))
    .InvokeMessageAndWaitAsync(new FlightCreated(flightId, "E2E-1"));

var reserved = session.Sent.SingleMessage<SeatsInitialized>();
Assert.Equal(flightId, reserved.FlightId);
```

```csharp
// Against the AppHost: poll the read side that the consumer updates
var projection = await Eventually.WaitAsync(
    ct => bookings.GetFromJsonAsync<BookingSummary>($"/api/v1/bookings/{bookingId}/summary", ct),
    s => s is { PaymentStatus: "Captured" });
```

## Authentication in E2E

Use the real identity provider from the AppHost. Create a test user once in the fixture or acquire a token through the same endpoint a client would use. Avoid bypass handlers in E2E: they hide misconfigured JWT validation, which is exactly what this layer should catch.

```csharp
public static class TestUsers
{
    public static async Task<string> GetTokenAsync(AppFixture fixture, string user)
    {
        var identity = fixture.CreateClient("identity-service");
        var response = await identity.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"] = "e2e-tests",
            ["username"] = user,
            ["password"] = "E2e-Passw0rd!",
            ["scope"] = "flight-api booking-api",
        }));
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<TokenResponse>();
        return payload!.AccessToken;
    }

    public static HttpClient WithBearer(this HttpClient client, string token)
    {
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private sealed record TokenResponse([property: JsonPropertyName("access_token")] string AccessToken);
}
```

Seed the test client and user through a test-only AppHost parameter or a seeding step triggered when `ASPNETCORE_ENVIRONMENT=Testing`. See [authentication](../../dotnet-api/references/authentication.md).

## Browser Tests with Playwright

Use Playwright when the journey crosses a real UI. Locators auto-wait for elements to be actionable, so avoid manual sleeps. Run the browser against the AppHost's frontend endpoint.

```csharp
// Browser/PlaywrightFixture.cs
using Microsoft.Playwright;

public sealed class PlaywrightFixture : IAsyncLifetime
{
    public IPlaywright Playwright { get; private set; } = default!;
    public IBrowser Browser { get; private set; } = default!;

    public async Task InitializeAsync()
    {
        Playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        Browser = await Playwright.Chromium.LaunchAsync(new() { Headless = true });
    }

    public async Task DisposeAsync()
    {
        await Browser.DisposeAsync();
        Playwright.Dispose();
    }
}
```

```csharp
// Browser/CheckoutUiTests.cs
[Collection(E2ECollection.Name)]
public sealed class CheckoutUiTests(AppFixture app, PlaywrightFixture pw) : IClassFixture<PlaywrightFixture>
{
    [Fact]
    public async Task Checkout_shows_confirmation_number()
    {
        var baseUrl = app.CreateClient("web-frontend").BaseAddress!;
        await using var context = await pw.Browser.NewContextAsync(new() { BaseURL = baseUrl.ToString() });
        await context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true });
        var page = await context.NewPageAsync();
        var passed = false;

        try
        {
            await page.GotoAsync("/flights");
            await page.GetByLabel("From").FillAsync("THR");
            await page.GetByRole(AriaRole.Button, new() { Name = "Search" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Book" }).First.ClickAsync();

            await Assertions.Expect(page.GetByTestId("confirmation-number"))
                .ToHaveTextAsync(new Regex("^BK-\\d+$"), new() { Timeout = 15_000 });
            passed = true;
        }
        finally
        {
            if (!passed)
                await context.Tracing.StopAsync(new() { Path = $"artifacts/traces/{Guid.NewGuid():N}.zip" });
            else
                await context.Tracing.StopAsync();
        }
    }
}
```

Prefer role, label, and test-id locators over CSS paths. Install browsers once in CI with `pwsh bin/Release/net10.0/playwright.ps1 install --with-deps chromium`. Traces may contain tokens and personal data: upload them only to trusted artifact stores.

## Test Data and Isolation

- Create data through the API, with unique identifiers per test (`Guid`-based flight numbers, unique emails). Tests then run in any order and in parallel.
- Reserve direct database access for cleanup or assertions that the API cannot expose. For cleanup between collections, connect with `GetConnectionStringAsync` and use Respawn.
- Never share mutable entities between tests. Treat the seeded reference data (airports, catalog) as read-only.
- Use a dedicated environment name (`Testing`) so services disable external integrations (real payment, real email) and use fake endpoints supplied as AppHost containers.

## Flaky Test Avoidance

| Cause | Fix |
| --- | --- |
| Fixed sleeps | `Eventually` polling with a timeout |
| Starting tests before health | `WaitForResourceHealthyAsync` for each dependency |
| Shared data | Unique data per test |
| Port collisions | Let Aspire allocate ports; use `CreateHttpClient`, never hard-coded URLs |
| Order dependency | One fixture, independent tests, no static state |
| Real third parties | Replace with containers or stubs in the AppHost |
| Clock dependence | Assert on ordering and ranges, not exact times |
| Slow cold start | One shared AppHost per run, images pre-pulled in CI |

Do not paper over a flaky test with blind retries. A retry hides nondeterminism that will also hit users. If you must quarantine, tag the test (`[Trait("Category", "Quarantined")]`), track it, and exclude it from the blocking job.

## Verification and CI

```bash
# Run only the E2E project, with the AppHost starting its own containers
dotnet test tests/EndToEnd.Tests --logger "trx;LogFileName=e2e.trx" --filter "Category!=Quarantined"
```

```yaml
# .github/workflows/e2e.yml (excerpt)
e2e:
  runs-on: ubuntu-latest
  needs: [unit, integration]
  steps:
    - uses: actions/checkout@v4
    - uses: actions/setup-dotnet@v4
      with: { global-json-file: global.json }
    - run: dotnet build tests/EndToEnd.Tests -c Release
    - run: pwsh tests/EndToEnd.Tests/bin/Release/net10.0/playwright.ps1 install --with-deps chromium
    - run: dotnet test tests/EndToEnd.Tests -c Release --no-build --logger "trx;LogFileName=e2e.trx"
    - uses: actions/upload-artifact@v4
      if: failure()
      with:
        name: e2e-diagnostics
        path: |
          **/TestResults/*.trx
          tests/EndToEnd.Tests/artifacts/traces/*.zip
```

Parallelism: tests in one collection run sequentially, which suits a single shared AppHost. Do not start more than one AppHost per run unless you give each its own ports and volumes. Add a global timeout on the job and a per-wait timeout in code. Run E2E after unit and integration jobs pass, and on a schedule or release branch if the suite is slow.

## Critical Rules

1. Start the system once per run with a collection fixture; per-test startup makes the suite unusable.
2. Use `WaitForResourceHealthyAsync` with a cancellation token; waiting forever hangs CI.
3. Seed data through the public API; direct writes bypass the rules you are validating.
4. Poll with `Eventually` for asynchronous outcomes; fixed sleeps are flaky or slow.
5. Give every test its own data; shared rows cause order dependence and parallel failures.
6. Resolve clients with `CreateHttpClient(resourceName)`; hard-coded hosts and ports break in CI.
7. Keep E2E tests to critical journeys; detailed rules belong in unit and integration tests.
8. Use the real identity provider; auth bypass hides misconfiguration.
9. Capture logs, TRX, and Playwright traces on failure; otherwise CI failures cannot be diagnosed.
10. Never point E2E tests at production or shared staging data.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: fixed sleep for asynchronous processing
await Task.Delay(TimeSpan.FromSeconds(5));
var booking = await bookings.GetFromJsonAsync<BookingResponse>($"/api/v1/bookings/{id}");

// ✅ CORRECT: poll until the condition holds, with a timeout
var booking = await Eventually.WaitAsync(
    ct => bookings.GetFromJsonAsync<BookingResponse>($"/api/v1/bookings/{id}", ct),
    b => b is { Status: "Confirmed" });

// ❌ WRONG: hard-coded host and port
var client = new HttpClient { BaseAddress = new Uri("http://localhost:5100") };

// ✅ CORRECT: client resolved from the running AppHost
var client = fixture.CreateClient("booking-service");

// ❌ WRONG: new AppHost for each test class
public sealed class BookingTests : IAsyncLifetime { /* builds DistributedApplication in each class */ }

// ✅ CORRECT: one AppHost shared through the collection fixture
[Collection(E2ECollection.Name)]
public sealed class BookingTests(AppFixture fixture) { }

// ❌ WRONG: seeding with direct database inserts
db.Bookings.Add(new Booking { Id = id, Status = "Confirmed" });
await db.SaveChangesAsync();

// ✅ CORRECT: seed through the public API
await bookings.PostAsJsonAsync("/api/v1/bookings", new { FlightId = flightId, SeatNumber = "1A" });

// ❌ WRONG: waiting for readiness without a timeout
await app.ResourceNotifications.WaitForResourceHealthyAsync("booking-service");

// ✅ CORRECT: bounded wait
using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
await app.ResourceNotifications.WaitForResourceHealthyAsync("booking-service", cts.Token);

// ❌ WRONG: E2E test for a rule that unit tests already cover
[Fact] public async Task Quantity_rejects_zero() { /* full stack for one validator */ }

// ✅ CORRECT: unit test the rule, keep one journey for the flow
[Fact] public void Quantity_rejects_zero() { /* pure domain test */ }

// ❌ WRONG: test data shared by all tests
const string FlightNumber = "FL-1";

// ✅ CORRECT: unique data per test
var flightNumber = $"E2E-{Guid.NewGuid():N}"[..12];

// ❌ WRONG: brittle CSS locator and manual sleep in the browser test
await page.Locator("div > div:nth-child(3) button").ClickAsync();
await Task.Delay(2000);

// ✅ CORRECT: role locator with auto-waiting expectation
await page.GetByRole(AriaRole.Button, new() { Name = "Book" }).ClickAsync();
await Assertions.Expect(page.GetByTestId("confirmation-number")).ToBeVisibleAsync();
```

---

## Agent Gotchas

1. Agents default to `WebApplicationFactory` for cross-service tests; with an AppHost, use `DistributedApplicationTestingBuilder`.
2. Agents forget to reference the AppHost project, so `Projects.AppHost` does not exist.
3. Agents create the app per test (as in the sample template) instead of sharing it; the suite takes minutes.
4. Agents add `Thread.Sleep` and `Task.Delay` for async flows; always poll.
5. Agents reuse the same flight or user across tests and then see order-dependent failures.
6. Agents call `WaitForResourceHealthyAsync` for a resource name that does not match the AppHost registration; names are case-sensitive strings.
7. Agents upload Playwright traces and logs without considering secrets.
8. Agents assert exact timestamps or counts from a shared database instead of the data created by the test.

## Prerequisites

- .NET 10+ SDK, Docker or a compatible container runtime, and an Aspire AppHost for the system
- `Aspire.Hosting.Testing` matching the AppHost's Aspire version
- Playwright browsers installed on the machine or CI runner
- A seeded test client and user in the identity provider for the Testing environment

## Knowledge Sources

This skill paraphrases the following sources:

- Microsoft Learn, Aspire "Write your first test" and "Manage the AppHost in tests": `CreateAsync<T>`, `BuildAsync`, `WaitForResourceHealthyAsync`, and AppHost lifetime in xUnit.
- Anton Dev Tips, "Aspire Integration Testing Best Practices": share the app with a collection fixture, use `WaitFor` ordering, duplicate API models in tests.
- Playwright .NET docs, "Test Runners" and "Setting up CI": run settings, traces for failing tests, and care with secrets in artifacts.
- Milan Jovanovic, "Testcontainers Best Practices for .NET Integration Testing": collection fixtures and cleaning between tests.
- Jeremy Miller and the Wolverine docs, "Testing": tracked sessions, `InvokeMessageAndWaitAsync`, `IncludeExternalTransports`, and `Timeout`.

## Related Skills

- [integration-testing](integration-testing.md) - Single-service tests with real infrastructure
- [unit-testing](unit-testing.md) - Fast tests for rules
- [aspire](../../dotnet-devops/references/aspire.md) - AppHost and resource model
- [event-driven-architecture](../../dotnet-software-architecture/references/event-driven-architecture.md) - Asynchronous flows to wait for
- [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md) - Outbox delivery behind async results

## References

- [Aspire: Write your first test](https://learn.microsoft.com/dotnet/aspire/testing/write-your-first-test)
- [Aspire: Manage the AppHost in tests](https://learn.microsoft.com/dotnet/aspire/testing/manage-app-host)
- [Playwright for .NET: Test runners](https://playwright.dev/dotnet/docs/test-runners)
- [Playwright for .NET: CI](https://playwright.dev/dotnet/docs/ci-intro)
- [Testcontainers for .NET](https://dotnet.testcontainers.org/)
- [Wolverine: Testing](https://wolverinefx.net/guide/testing)
