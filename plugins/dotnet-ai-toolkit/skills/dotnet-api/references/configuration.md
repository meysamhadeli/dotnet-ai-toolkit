| Field | Value |
| --- | --- |
| name | configuration |
| description | Production-grade configuration for ASP.NET Core .NET 10+: options pattern, IOptions vs IOptionsSnapshot vs IOptionsMonitor, ValidateOnStart, DataAnnotations and IValidateOptions, the OptionsValidator source generator, named options, user secrets, environment variables, Key Vault, and reloading. Use when binding settings, adding an options class, or handling secrets. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.Options.DataAnnotations (included in the shared framework), Azure.Extensions.AspNetCore.Configuration.Secrets and Azure.Identity (optional), Microsoft.AspNetCore.Mvc.Testing (tests) |
| source | Microsoft Learn options pattern and configuration docs; Milan Jovanovic; CodeWithMukesh; Bart Wullems; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Configuration

## Overview

ASP.NET Core builds one `IConfiguration` from layered providers: `appsettings.json`, `appsettings.{Environment}.json`, user secrets (Development only), environment variables, then command-line arguments. Later providers override earlier ones. Application code should not read raw keys from it. Bind each section to a strongly typed options class, validate it, and inject the typed class.

The goal is a fail-fast deployment. A missing connection string or a negative timeout must stop the host at startup, not surface as a 500 on the first request that happens to use it.

Boundaries: options carry settings, not behavior and not request data. Request input is validated with [fluent-validation](fluent-validation.md). Secrets never live in files that are committed.

## Quick Reference

| Need | Use | Notes |
| --- | --- | --- |
| Read once, app lifetime | `IOptions<T>` | Singleton, no reload, no named options |
| Fresh value per request/scope | `IOptionsSnapshot<T>` | Scoped, supports named options, cannot be injected into singletons |
| React to changes at runtime | `IOptionsMonitor<T>` | Singleton, `CurrentValue`, `OnChange`, named options |
| Bind a section | `AddOptions<T>().BindConfiguration("Section")` | Returns `OptionsBuilder<T>` so validation can chain |
| Fail at startup | `.ValidateOnStart()` | Without it, validation runs on first resolve |
| Attribute rules | `.ValidateDataAnnotations()` | Reflection based |
| Trim/AOT friendly attribute rules | `[OptionsValidator]` partial class | Source generated `IValidateOptions<T>` |
| Cross-property or service-backed rules | `IValidateOptions<T>` | Registered as a singleton service |
| Several instances of one shape | Named options | `Configure<T>("name", ...)` plus `Get("name")` |
| Local secrets | `dotnet user-secrets` | Development only, stored outside the repo |
| Container secrets | Environment variables with `__` separator | `Jwt__SigningKey` maps to `Jwt:SigningKey` |
| Cloud secrets | Key Vault configuration provider | Secret names use `--` for `:` |

## Structure

```
src/Booking/
├── Common/
│   └── Options/
│       ├── DatabaseOptions.cs
│       ├── BookingOptions.cs
│       ├── JwtOptions.cs
│       ├── PaymentGatewayOptions.cs
│       ├── JwtOptionsValidator.cs        // IValidateOptions<JwtOptions>
│       └── OptionsExtensions.cs          // AddApplicationOptions()
├── appsettings.json                      // non-secret defaults
├── appsettings.Development.json
└── Program.cs
```

## Template: Options Classes

One class per section. Use `init` plus `required` so a half-populated instance cannot be built by code, and use attributes for the simple rules.

```csharp
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    [Required, MinLength(1)]
    public required string ConnectionString { get; init; }

    [Range(1, 10)]
    public int MaxRetryCount { get; init; } = 3;

    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

public sealed class BookingOptions
{
    public const string SectionName = "Booking";

    [Range(1, 9)]
    public int MaxSeatsPerBooking { get; init; } = 6;

    [Range(typeof(TimeSpan), "00:01:00", "1.00:00:00")]
    public TimeSpan HoldDuration { get; init; } = TimeSpan.FromMinutes(15);

    [Required]
    public required string DefaultCurrency { get; init; }
}
```

`required` members work with the configuration binder. If the key is absent, binding leaves the property at its default, and `[Required]` is what turns that into a startup failure. Keep both.

The matching `appsettings.json` holds only non-secret defaults:

```json
{
  "Booking": { "MaxSeatsPerBooking": 6, "HoldDuration": "00:15:00", "DefaultCurrency": "EUR" },
  "Database": { "MaxRetryCount": 3 }
}
```

## Template: Registration With Startup Validation

Group registrations in one extension so `Program.cs` stays small and every options type gets the same treatment.

```csharp
public static class OptionsExtensions
{
    public static IServiceCollection AddApplicationOptions(this IServiceCollection services)
    {
        services.AddOptions<DatabaseOptions>()
            .BindConfiguration(DatabaseOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<BookingOptions>()
            .BindConfiguration(BookingOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(o => o.HoldDuration > TimeSpan.Zero, "Booking:HoldDuration must be positive.")
            .ValidateOnStart();

        services.AddOptions<JwtOptions>()
            .BindConfiguration(JwtOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>();

        return services;
    }
}

// Program.cs
builder.Services.AddApplicationOptions();
```

`BindConfiguration` returns an `OptionsBuilder<T>`. The older `services.Configure<T>(section)` returns `IServiceCollection`, so there is nothing to chain validation onto. Prefer `AddOptions<T>()`. The shorthand `AddOptionsWithValidateOnStart<T>()` registers the options and the startup check in one call.

## Template: Complex Validation With IValidateOptions

Use `IValidateOptions<T>` when a rule spans properties, needs a service, or must not depend on attributes. It receives the options name, so it can skip named instances it does not own.

```csharp
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    public string Issuer { get; init; } = "";
    public string Audience { get; init; } = "";
    public string SigningKey { get; init; } = "";
    public TimeSpan AccessTokenLifetime { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan RefreshTokenLifetime { get; init; } = TimeSpan.FromDays(7);
}

public sealed class JwtOptionsValidator(IHostEnvironment environment) : IValidateOptions<JwtOptions>
{
    public ValidateOptionsResult Validate(string? name, JwtOptions options)
    {
        List<string> failures = [];

        if (string.IsNullOrWhiteSpace(options.Issuer)) failures.Add("Jwt:Issuer is required.");
        if (string.IsNullOrWhiteSpace(options.Audience)) failures.Add("Jwt:Audience is required.");

        if (options.SigningKey.Length < 32)
            failures.Add("Jwt:SigningKey must be at least 32 characters.");

        if (options.RefreshTokenLifetime <= options.AccessTokenLifetime)
            failures.Add("Jwt:RefreshTokenLifetime must be longer than AccessTokenLifetime.");

        if (!environment.IsDevelopment() && options.SigningKey.StartsWith("dev-", StringComparison.Ordinal))
            failures.Add("A development signing key is configured outside Development.");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
```

The validator is a singleton, so it can only take singleton-safe dependencies. For a scoped dependency, create a scope inside the method.

## Template: Compile-Time Validation With OptionsValidator

`ValidateDataAnnotations()` walks attributes with reflection at runtime, which raises trimming and Native AOT warnings. The options validation source generator (available since .NET 8) emits a typed `IValidateOptions<T>` at build time from the same attributes.

```csharp
[OptionsValidator]
public sealed partial class DatabaseOptionsValidator : IValidateOptions<DatabaseOptions> { }

public sealed class PaymentGatewayOptions
{
    public const string SectionName = "PaymentGateway";

    [Required, Url]
    public required string BaseUrl { get; init; }

    [Range(1, 120)]
    public int TimeoutSeconds { get; init; } = 10;

    [ValidateObjectMembers]
    public RetryPolicyOptions Retry { get; init; } = new();
}

public sealed class RetryPolicyOptions
{
    [Range(0, 10)]
    public int MaxAttempts { get; init; } = 3;
}

// Registration: use the generated validator instead of ValidateDataAnnotations()
services.AddOptions<DatabaseOptions>()
    .BindConfiguration(DatabaseOptions.SectionName)
    .ValidateOnStart();
services.AddSingleton<IValidateOptions<DatabaseOptions>, DatabaseOptionsValidator>();
```

Nested option objects need `[ValidateObjectMembers]`, and collections need `[ValidateEnumeratedItems]`. Without them the generator does not descend into the child.

## Template: Choosing the Interface

```csharp
// Singleton consumer: read once at construction.
public sealed class SeatHoldPolicy(IOptions<BookingOptions> options)
{
    private readonly BookingOptions _booking = options.Value;
    public bool IsExpired(DateTimeOffset heldAt, DateTimeOffset now) => now - heldAt > _booking.HoldDuration;
}

// Scoped or transient consumer: a fresh value per request when the file changes.
public sealed class CreateBookingHandler(IOptionsSnapshot<BookingOptions> options, IBookingRepository bookings)
{
    public async Task Handle(CreateBooking command, CancellationToken ct)
    {
        if (command.Seats.Count > options.Value.MaxSeatsPerBooking)
            throw new BookingRuleViolationException("Too many seats.");
        // ...
    }
}

// Singleton that must see live changes: monitor, always read CurrentValue.
public sealed class HoldCleanupService(IOptionsMonitor<BookingOptions> monitor, ILogger<HoldCleanupService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var subscription = monitor.OnChange(o => logger.LogInformation("Hold duration is now {Hold}", o.HoldDuration));

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(monitor.CurrentValue.HoldDuration / 3, stoppingToken);
            // use monitor.CurrentValue each iteration, never cache it
        }
    }
}
```

Reloading only works when the underlying provider reloads. JSON files added by the default host builder use `reloadOnChange: true`. Environment variables, user secrets and a plain Key Vault provider do not reload on their own. Key Vault offers a polling `ReloadInterval` option.

## Template: Named Options

Use named options when one shape is configured several times, such as several payment providers. `IOptionsSnapshot<T>.Get(name)` and `IOptionsMonitor<T>.Get(name)` resolve by name. `IOptions<T>` does not support names.

```csharp
public sealed class PaymentProviderOptions
{
    [Required, Url] public required string BaseUrl { get; init; }
    [Required] public required string ApiKey { get; init; }
}

builder.Services.AddOptions<PaymentProviderOptions>("stripe")
    .BindConfiguration("Payments:Stripe").ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<PaymentProviderOptions>("adyen")
    .BindConfiguration("Payments:Adyen").ValidateDataAnnotations().ValidateOnStart();

public sealed class PaymentClientFactory(IOptionsMonitor<PaymentProviderOptions> options)
{
    public HttpClient Create(string provider, IHttpClientFactory http)
    {
        var settings = options.Get(provider);
        var client = http.CreateClient(provider);
        client.BaseAddress = new Uri(settings.BaseUrl);
        return client;
    }
}
```

## Template: Options That Need Other Services

Build options from DI services with the `OptionsBuilder<T>.Configure<TDep>` overloads, or with `IConfigureOptions<T>` for larger cases. Never call `BuildServiceProvider()` inside registration.

```csharp
builder.Services.AddOptions<BookingOptions>()
    .Configure<IHostEnvironment>((o, env) =>
    {
        if (env.IsDevelopment()) { /* tune defaults for local runs */ }
    });

public sealed class JwtBearerPostConfigure(IOptions<JwtOptions> jwt) : IPostConfigureOptions<JwtBearerOptions>
{
    public void PostConfigure(string? name, JwtBearerOptions options)
    {
        options.TokenValidationParameters.ValidIssuer = jwt.Value.Issuer;
        options.TokenValidationParameters.ValidAudience = jwt.Value.Audience;
        options.TokenValidationParameters.IssuerSigningKey =
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Value.SigningKey));
    }
}
```

`[ConfigurationKeyName("max_seats")]` on a property maps a differently named key without renaming the C# member.

## Secrets and Environments

| Environment | Where secrets live | How they arrive |
| --- | --- | --- |
| Local development | `dotnet user-secrets` (per-user store outside the repo) | Loaded automatically when environment is Development |
| CI | Pipeline secret variables | Environment variables |
| Containers and Kubernetes | Kubernetes Secrets or mounted files | Environment variables with `__`, or key-per-file provider |
| Azure | Key Vault with managed identity | `AddAzureKeyVault` with `DefaultAzureCredential` |

```bash
dotnet user-secrets init --project src/Booking
dotnet user-secrets set "Jwt:SigningKey" "local-dev-only-key-at-least-32-chars-long" --project src/Booking
```

```csharp
// Program.cs: Key Vault as an additional source outside Development.
if (!builder.Environment.IsDevelopment())
{
    var vaultUri = builder.Configuration["KeyVault:Uri"]
        ?? throw new InvalidOperationException("KeyVault:Uri is not set.");

    builder.Configuration.AddAzureKeyVault(new Uri(vaultUri), new DefaultAzureCredential());
}
```

A Key Vault secret named `Jwt--SigningKey` becomes the key `Jwt:SigningKey`, so the same options class works everywhere. Use a managed identity in production rather than a client secret, so there is no credential to leak.

Environment variables use a double underscore for hierarchy: `Database__ConnectionString`. Use the `ASPNETCORE_ENVIRONMENT` (or `DOTNET_ENVIRONMENT`) variable to pick the `appsettings.{Environment}.json` layer.

## .NET 10 and Newer Notes

- Microsoft's `aspnetcore-11.0` options documentation describes asynchronous options validation run through host `StartAsync` (`IAsyncStartupValidator` and an async `ValidateAsync` on `IValidateOptions<T>`). Those paths do not run for `IOptions<T>.Value`, `IOptionsSnapshot<T>` or monitor reloads. Treat this as a newer-than-.NET-10 feature and verify against your target version before relying on it.
- Prefer `ValidateOnStart` plus synchronous validators on .NET 10, and do remote reachability checks in health checks, not in options validators.

## Testing

Test the options contract directly, then test that the host refuses to start with bad input.

```csharp
public sealed class BookingOptionsTests
{
    private static ServiceProvider Build(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddOptions<BookingOptions>()
            .BindConfiguration(BookingOptions.SectionName)
            .ValidateDataAnnotations();

        return services.BuildServiceProvider();
    }

    [Fact]
    public void ValidValues_Bind()
    {
        using var provider = Build(new()
        {
            ["Booking:MaxSeatsPerBooking"] = "4",
            ["Booking:DefaultCurrency"] = "EUR"
        });

        var options = provider.GetRequiredService<IOptions<BookingOptions>>().Value;

        Assert.Equal(4, options.MaxSeatsPerBooking);
        Assert.Equal("EUR", options.DefaultCurrency);
    }

    [Fact]
    public void OutOfRangeSeats_FailsWithMessage()
    {
        using var provider = Build(new()
        {
            ["Booking:MaxSeatsPerBooking"] = "50",
            ["Booking:DefaultCurrency"] = "EUR"
        });

        var ex = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<BookingOptions>>().Value);

        Assert.Contains(ex.Failures, f => f.Contains("MaxSeatsPerBooking"));
    }
}

public sealed class StartupValidationTests
{
    [Fact]
    public async Task MissingConnectionString_HostFailsToStart()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddOptions<DatabaseOptions>()
            .BindConfiguration(DatabaseOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        using var host = builder.Build();

        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
    }

    [Fact]
    public void JwtValidator_RejectsShortKey()
    {
        var validator = new JwtOptionsValidator(
            new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Production });

        var result = validator.Validate(null, new JwtOptions { Issuer = "i", Audience = "a", SigningKey = "short" });

        Assert.True(result.Failed);
        Assert.Contains("SigningKey", result.FailureMessage);
    }
}
```

For API tests, override values with `factory.WithWebHostBuilder(b => b.UseSetting("Booking:MaxSeatsPerBooking", "2"))` or `ConfigureAppConfiguration`. See [integration-testing](../../dotnet-testing/references/integration-testing.md).

## Critical Rules

1. Inject typed options, never `IConfiguration`, into application services, so keys are not scattered and typos are caught in one place.
2. Register with `AddOptions<T>().BindConfiguration(...)`, not `Configure<T>`, so validation can be chained.
3. Always call `ValidateOnStart()`, because otherwise invalid settings only fail on first use.
4. Never commit secrets to `appsettings*.json`, because git history is permanent. Use user secrets, environment variables or a vault.
5. Match lifetime to interface: `IOptions<T>` and `IOptionsMonitor<T>` in singletons, `IOptionsSnapshot<T>` only in scoped or transient services.
6. Read `IOptionsMonitor<T>.CurrentValue` at the point of use and do not cache it, otherwise reloads are ignored.
7. Use `[ValidateObjectMembers]` and `[ValidateEnumeratedItems]` for nested options, because attribute validation does not recurse by default.
8. Keep options immutable (`init`), so no code mutates shared settings at runtime.
9. Do not call `BuildServiceProvider()` during registration, because it creates a second container with duplicated singletons.
10. Put reachability checks in health checks, not options validators, so a dependency outage does not block startup of unrelated settings.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: String keys scattered through services, no validation
var conn = builder.Configuration["Database:ConnectionString"];
int max = int.Parse(cfg["Booking:MaxSeats"]!);

// ✅ CORRECT: Typed options bound once and validated at startup
builder.Services.AddOptions<DatabaseOptions>()
    .BindConfiguration(DatabaseOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

// ❌ WRONG: Configure<T> cannot chain validation, bad values pass silently
builder.Services.Configure<BookingOptions>(builder.Configuration.GetSection("Booking"));

// ✅ CORRECT: OptionsBuilder allows ValidateDataAnnotations and ValidateOnStart
builder.Services.AddOptions<BookingOptions>().BindConfiguration("Booking").ValidateDataAnnotations().ValidateOnStart();

// ❌ WRONG: IOptionsSnapshot injected into a singleton (fails scope validation)
public sealed class HoldCleanupService(IOptionsSnapshot<BookingOptions> options) : BackgroundService

// ✅ CORRECT: IOptionsMonitor in a singleton, read CurrentValue each time
public sealed class HoldCleanupService(IOptionsMonitor<BookingOptions> options) : BackgroundService

// ❌ WRONG: Caching CurrentValue, so reloads never apply
private readonly BookingOptions _options = monitor.CurrentValue;

// ✅ CORRECT: Read at the point of use
private TimeSpan Hold => monitor.CurrentValue.HoldDuration;

// ❌ WRONG: Secret committed in appsettings.json or set in code
builder.Configuration["Jwt:SigningKey"] = "hardcoded-secret";

// ✅ CORRECT: Secret from user secrets, environment or Key Vault, validated at startup
services.AddOptions<JwtOptions>().BindConfiguration("Jwt").ValidateOnStart();

// ❌ WRONG: Second container built during registration
var sp = services.BuildServiceProvider();
var jwt = sp.GetRequiredService<IOptions<JwtOptions>>().Value;

// ✅ CORRECT: Resolve dependencies lazily through the options builder or IConfigureOptions<T>
services.AddOptions<JwtBearerOptions>().Configure<IOptions<JwtOptions>>((bearer, jwt) => { /* ... */ });

// ❌ WRONG: Mutating shared options at runtime
options.Value.MaxSeatsPerBooking = 10;

// ✅ CORRECT: Immutable options, change the source and let the monitor reload
public int MaxSeatsPerBooking { get; init; } = 6;

// ❌ WRONG: Environment-specific if/else in code
var url = env.IsProduction() ? "https://pay.example.com" : "https://sandbox.example.com";

// ✅ CORRECT: Same code, different appsettings.{Environment}.json or environment variable
var url = options.Value.BaseUrl;
```

---

## Agent Gotchas

1. Agents write `Configuration.GetValue<string>("X")` in handlers. Create an options class instead.
2. Agents register `Configure<T>` and forget `ValidateOnStart`, so the app boots with broken settings.
3. Agents inject `IOptionsSnapshot<T>` into singletons or background services. That throws; use `IOptionsMonitor<T>`.
4. Agents claim `IOptions<T>` reloads on file change. It does not; only snapshot and monitor see changes.
5. Agents add `[Required]` on a non-nullable `string` and assume that is enough. Binding can leave empty strings, so add `MinLength(1)` or `[Required]` with `required` and test it.
6. Agents put real keys into `appsettings.json` examples. Use placeholders and point to user secrets.
7. Agents use `:` in environment variable names on Linux containers. Use `__`.
8. Agents omit `[ValidateObjectMembers]`, so nested options are never validated.

## Prerequisites

- .NET 10+ SDK
- `Microsoft.Extensions.Options.DataAnnotations` (already in the ASP.NET Core shared framework) for attribute validation
- `Azure.Identity` and `Azure.Extensions.AspNetCore.Configuration.Secrets` only if Key Vault is used
- xUnit and `Microsoft.AspNetCore.Mvc.Testing` for tests

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "Options pattern in .NET" and "Options pattern in ASP.NET Core" (interface lifetimes, `ValidateOnStart`, `IValidateOptions`, named options, post-configure)
- Milan Jovanovic, "Options Pattern Validation in ASP.NET Core With FluentValidation" (milanjovanovic.tech)
- Mukesh Murugan, "Options Pattern in ASP.NET Core - IOptions vs Snapshot vs Monitor" (codewithmukesh.com) and the Configuration skill in dotnet-claude-kit
- Bart Wullems, "Compile-time options validation with the OptionsValidator source generator" (bartwullems.blogspot.com)
- Developers Voice, "Production-Grade Configuration in ASP.NET Core" (Key Vault and environment-safe defaults)

## Related Skills

- [authentication](authentication.md) - Authority, audience and signing key settings
- [rest-http-client](rest-http-client.md) - Service base addresses and timeouts from options
- [fluent-validation](fluent-validation.md) - Request validation, as opposed to settings validation
- [openapi](openapi.md) - Settings for documentation endpoints
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Overriding configuration in API tests

## References

- [Options pattern in .NET](https://learn.microsoft.com/en-us/dotnet/core/extensions/options)
- [Options pattern in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/options)
- [Configuration in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/)
- [Safe storage of app secrets in development](https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets)
- [Azure Key Vault configuration provider](https://learn.microsoft.com/en-us/aspnet/core/security/key-vault-configuration)
- [Compile-time options validation source generation](https://learn.microsoft.com/en-us/dotnet/core/extensions/options-validation-generator)
