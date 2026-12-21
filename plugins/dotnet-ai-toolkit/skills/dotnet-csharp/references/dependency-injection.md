| Field | Value |
| --- | --- |
| name | dependency-injection |
| description | Dependency injection with Microsoft.Extensions.DependencyInjection in .NET 10+: service lifetimes, captive dependencies, ValidateScopes and ValidateOnBuild, keyed services, IServiceScopeFactory in background services, factories and ActivatorUtilities, open generics, decorators and Scrutor pitfalls, TryAdd and TryAddEnumerable, options injection, avoiding the service locator, disposal ownership, constructor over-injection, and testing with ServiceCollection and WebApplicationFactory. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.DependencyInjection, Microsoft.Extensions.DependencyInjection.Abstractions, Microsoft.Extensions.Hosting, Microsoft.Extensions.Options, Scrutor (optional), Microsoft.AspNetCore.Mvc.Testing, xunit |
| source | Microsoft Learn - .NET dependency injection overview, DI guidelines, keyed services, scope validation, IHttpClientFactory keyed DI, .NET 10 breaking change for AnyKey; Mark Seemann on captive dependencies; Scrutor documentation and community pitfall write-ups; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Dependency Injection

## Overview

The built-in container in `Microsoft.Extensions.DependencyInjection` builds object graphs from constructor parameters and decides how long each instance lives. Everything in ASP.NET Core and the generic host (logging, options, `HttpClient`, `DbContext`, hosted services) is wired through it, so correct use is mostly about three things: **lifetimes** (how long an instance lives and who may hold it), **ownership** (who disposes it), and **visibility** (explicit constructor dependencies instead of hidden lookups).

The container is deliberately small. It has no property injection, no child containers, and no convention scanning. That keeps behavior predictable; reach for a third-party container only when you truly need one of those features.

### Benefits

✅ Dependencies are explicit in constructors, so classes are easy to read and test
✅ Lifetimes are declared once at the composition root, not scattered through code
✅ The container disposes what it creates, removing most manual cleanup
✅ Scope validation and build-time validation turn lifetime bugs into startup failures
✅ Keyed services, factories, and open generics cover most variation without another container

### What DI is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Holding request or user data (a shopping cart, current user DTO) | The container is for services, not state | Pass data as method arguments or use a scoped context object |
| Configuration values | Strings and numbers do not belong in the container | Options pattern, see [configuration](../../dotnet-api/references/configuration.md) |
| Global static access (`ServiceLocator.Current`) | Hides dependencies and defeats testing | Constructor injection |
| Async initialization of a service | Constructors and factories cannot be awaited | An `IHostedService` initializer or an async method called after resolution |
| Cross-cutting behavior around handlers | A pipeline is clearer than ad-hoc wrappers | Pipeline behaviors in [mediatr](../../dotnet-api/references/mediatr.md) |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Stateless service or one expensive, thread-safe shared object | `AddSingleton` | One instance, must be thread safe |
| Per-request unit of work (`DbContext`, current-user accessor) | `AddScoped` | One instance per HTTP request or per explicit scope |
| Cheap, stateless, short-lived helper | `AddTransient` | New instance each resolve; avoid for `IDisposable` |
| Singleton or hosted service needs a scoped service | Inject `IServiceScopeFactory`, create a scope per unit of work | A singleton cannot hold a scoped instance |
| Several implementations of one interface chosen by name | Keyed services (`AddKeyedScoped`, `[FromKeyedServices]`) | Explicit selection without a factory class |
| Run all implementations (handlers, validators, health checks) | Inject `IEnumerable<T>` | Container returns registrations in order |
| Instance needs both container services and runtime values | Factory class using `ActivatorUtilities.CreateInstance` | Mixes DI and caller-supplied arguments |
| Generic abstraction over entities | Open generic registration `typeof(IRepo<>)` | One line serves all closed types |
| Wrap a service with logging or caching | Decorator (manual factory or Scrutor `Decorate`) | Behavior added without touching the implementation |
| Library registers defaults the app may override | `TryAdd*` and `TryAddEnumerable` | Does not clobber an app registration |
| Fail fast on wiring mistakes | `ValidateScopes` + `ValidateOnBuild` | Startup throws instead of a runtime 500 |
| Register an `HttpClient` | `AddHttpClient`, see [rest-http-client](../../dotnet-api/references/rest-http-client.md) | Handler pooling and rotation |
| Need a value from the container while registering | `Add*` overload taking `IServiceProvider` | Never call `BuildServiceProvider` mid-registration |

## Quick Reference

| Concern | API | Notes |
| --- | --- | --- |
| Register | `AddSingleton<TService, TImpl>()`, `AddScoped`, `AddTransient` | Factory overload: `(sp) => new Impl(sp.GetRequiredService<X>())` |
| Keyed register | `AddKeyedSingleton<T, TImpl>(key)` | Key is any `object` with correct `Equals` |
| Keyed inject | `[FromKeyedServices("key")]` on a parameter | Works in constructors and minimal API handlers |
| Keyed fallback | `KeyedService.AnyKey` | Factory receives `(sp, key)`; .NET 10 rejects resolving a single service with `AnyKey` |
| Resolve | `GetRequiredService<T>()` | Prefer over `GetService<T>()` unless the service is optional |
| Scope | `IServiceScopeFactory.CreateAsyncScope()` | `await using` the scope |
| Conditional add | `TryAddSingleton`, `TryAddEnumerable` | Namespace `Microsoft.Extensions.DependencyInjection.Extensions` |
| Remove | `RemoveAll<T>()`, `Replace(descriptor)` | Mostly for test overrides |
| Validation | `UseDefaultServiceProvider(o => { o.ValidateScopes = true; o.ValidateOnBuild = true; })` | Both default to on in the Development environment |
| Options | `IOptions<T>`, `IOptionsSnapshot<T>`, `IOptionsMonitor<T>` | Singleton, scoped, singleton with change callback |
| Non-container construction | `ActivatorUtilities.CreateInstance<T>(sp, args)` | Container supplies what it can, you supply the rest |
| Disposal | Container disposes what it created | Instances passed to `AddSingleton(instance)` are yours to dispose |

## Structure

```
src/{Service}/
├── Program.cs                       # builder.Services.AddXxx() calls only
├── Common/
│   └── DependencyInjection/
│       ├── ServiceCollectionExtensions.cs   # AddServiceDefaults(), AddMessaging()
│       └── Decorators/
│           └── CachingProductReaderDecorator.cs
├── Products/
│   ├── IProductReader.cs
│   ├── ProductReader.cs
│   └── ProductsModule.cs             # AddProductsModule(this IServiceCollection)
└── Infrastructure/
    └── Background/
        └── OutboxPublisher.cs        # BackgroundService using IServiceScopeFactory
```

One `AddXxx` extension per feature or module keeps `Program.cs` readable and lets each module own its lifetimes.

## Templates

### Lifetimes in one picture

| Lifetime | Created | Disposed | May depend on |
| --- | --- | --- | --- |
| Singleton | Once per container, on first resolve | When the root provider is disposed | Singleton only |
| Scoped | Once per scope (per HTTP request in ASP.NET Core) | When the scope is disposed | Scoped, singleton, transient |
| Transient | Every resolve | With the scope (or root) that resolved it | Anything |

The rule is simple: **a service may only depend on services that live at least as long as it does.** Violating it creates a captive dependency.

### Module registration extensions

Group related registrations and return `IServiceCollection` so calls chain.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Shop.Products;

public static class ProductsModule
{
    public static IServiceCollection AddProductsModule(this IServiceCollection services)
    {
        services.AddScoped<IProductReader, ProductReader>();
        services.AddScoped<IProductWriter, ProductWriter>();
        services.AddSingleton<IProductSkuGenerator, ProductSkuGenerator>();   // stateless and thread safe
        services.TryAddSingleton(TimeProvider.System);                        // do not override a test clock

        return services;
    }
}

// Program.cs
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddProductsModule();
```

### Detecting captive dependencies

A captive dependency is a longer-lived service holding a shorter-lived one. The classic case is a singleton constructor that takes a scoped `DbContext`: the context is created once and reused by every request, across threads.

```csharp
// Registered: AddSingleton<ReportCache>(), AddScoped<ShopDbContext>()
public sealed class ReportCache(ShopDbContext db)     // captive: db lives as long as the singleton
{
    public Task<int> CountAsync(CancellationToken ct) => db.Orders.CountAsync(ct);
}
```

Scope validation reports it as soon as the singleton is resolved:

```
InvalidOperationException: Cannot consume scoped service 'ShopDbContext' from singleton 'ReportCache'.
```

Turn validation on explicitly so staging and production behave like development:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Host.UseDefaultServiceProvider((context, options) =>
{
    options.ValidateScopes = true;      // scoped service resolved from root, or captured by a singleton
    options.ValidateOnBuild = true;     // walks registrations and checks constructors can be satisfied
});
```

What each flag catches:

| Flag | Catches | Does not catch |
| --- | --- | --- |
| `ValidateScopes` | Resolving a scoped service from the root provider; a singleton depending on a scoped service (when that singleton is resolved) | Problems inside code that calls `GetService` at runtime with a name you computed |
| `ValidateOnBuild` | Missing registrations and unresolvable constructor parameters, at `Build()` | What an implementation-factory lambda resolves internally; some open-generic combinations |

`ValidateOnBuild` fails at startup, which is what you want, but it needs registrations to be reachable at build time. Keep the flag on in CI via an integration test (see Testing).

### Fixing a captive dependency

Pick the fix that matches the real need:

```csharp
// Fix 1: shorten the consumer's lifetime to match the dependency
builder.Services.AddScoped<ReportCache>();

// Fix 2: keep the singleton, resolve a short-lived context per operation
public sealed class ReportCache(IDbContextFactory<ShopDbContext> factory)
{
    public async Task<int> CountAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Orders.CountAsync(ct);
    }
}

// Fix 3: singleton asks for a scope when it needs scoped services
public sealed class ReportCache(IServiceScopeFactory scopes)
{
    public async Task<int> CountAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDbContext>();
        return await db.Orders.CountAsync(ct);
    }
}
```

Fix 2 is best for `DbContext`; fix 3 is the general escape hatch.

### Background services and scopes

`BackgroundService` and every other `IHostedService` is a singleton. It cannot take scoped services in its constructor. Create a scope per unit of work.

```csharp
using Microsoft.Extensions.Hosting;

namespace Shop.Infrastructure.Background;

public sealed class OutboxPublisher(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<OutboxPublisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), time);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();     // fresh DbContext every tick
                var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
                await dispatcher.DispatchAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Outbox dispatch failed");
            }
        }
    }
}
```

The loop mechanics (timers, cancellation, shutdown) are in [async-programming](async-programming.md). The same pattern applies to `Parallel.ForEachAsync` bodies, message consumers, and any code that runs outside an HTTP request: there is no ambient scope, so create one.

Middleware has the same constraint. The middleware instance is a singleton, so constructor parameters must be singleton-safe; scoped services go on the `InvokeAsync` method:

```csharp
public sealed class TenantMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, ITenantResolver tenants)   // scoped OK here
    {
        await tenants.ApplyAsync(context);
        await next(context);
    }
}
```

### Keyed services

Keyed services replace "named" registrations. Register several implementations under keys and request one by key.

```csharp
builder.Services.AddKeyedScoped<IPaymentGateway, StripeGateway>("stripe");
builder.Services.AddKeyedScoped<IPaymentGateway, AdyenGateway>("adyen");

public sealed class CheckoutService(
    [FromKeyedServices("stripe")] IPaymentGateway primary,
    [FromKeyedServices("adyen")] IPaymentGateway fallback)
{
    public async Task<PaymentResult> ChargeAsync(Money amount, CancellationToken ct)
    {
        var result = await primary.ChargeAsync(amount, ct);
        return result.Succeeded ? result : await fallback.ChargeAsync(amount, ct);
    }
}

// Minimal API parameter
app.MapPost("/pay", ([FromKeyedServices("stripe")] IPaymentGateway gateway, PayRequest r, CancellationToken ct)
    => gateway.ChargeAsync(r.Amount, ct));
```

Rules and edge cases:

- The key can be any object whose `Equals` is correct; prefer a `const string` or an `enum` over inline literals.
- `KeyedService.AnyKey` registers a fallback for every key through a factory that receives the key: `AddKeyedSingleton<ICache>(KeyedService.AnyKey, (sp, key) => new MemoryCache((string)key!))`.
- In .NET 10, `GetKeyedService(type, KeyedService.AnyKey)` throws `InvalidOperationException`, and `GetKeyedServices(type, KeyedService.AnyKey)` no longer returns `AnyKey` registrations. Use concrete keys when you resolve.
- Unkeyed `GetService<T>()` does not return keyed registrations unless you also register an unkeyed one.
- `IHttpClientFactory` can register named clients as keyed services with `AddAsKeyed()`; see [rest-http-client](../../dotnet-api/references/rest-http-client.md).

When the choice depends on runtime data (a payment method on the request), a keyed lookup through a small resolver is fine; the resolver is a legitimate factory, not a service locator, as long as it is the only place that does the lookup.

```csharp
public sealed class PaymentGatewayResolver(IServiceProvider provider)
{
    public IPaymentGateway For(string method) =>
        provider.GetRequiredKeyedService<IPaymentGateway>(method);
}
```

### Factories

Use a factory when the object needs both container services and values only known at runtime.

```csharp
public sealed class ExportJobFactory(IServiceProvider provider)
{
    // ActivatorUtilities fills registered dependencies; the caller supplies the rest by type.
    public ExportJob Create(long orderId, ExportFormat format) =>
        ActivatorUtilities.CreateInstance<ExportJob>(provider, orderId, format);
}

public sealed class ExportJob(
    long orderId, ExportFormat format,          // runtime values
    IOrderReader orders, ILogger<ExportJob> logger)   // container values
{
    public async Task RunAsync(CancellationToken ct)
    {
        var order = await orders.GetAsync(orderId, ct);
        logger.LogInformation("Exporting {OrderId} as {Format}", orderId, format);
        // ...
    }
}
```

Registration-time factories take the provider and run once per resolution (singleton: once ever):

```csharp
builder.Services.AddSingleton<IClock>(sp =>
{
    var options = sp.GetRequiredService<IOptions<ClockOptions>>().Value;
    return new OffsetClock(TimeProvider.System, options.Offset);
});
```

Keep factories fast and synchronous. An async factory that blocks with `.Result` deadlocks; do async work in a hosted initializer.

### Open generics

One registration serves every closed type.

```csharp
builder.Services.AddScoped(typeof(IRepository<>), typeof(EfRepository<>));
builder.Services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));

// A closed registration beats the open one for that type
builder.Services.AddScoped<IRepository<Customer>, CachedCustomerRepository>();
```

Notes:

- Constraints on the implementation (`where T : class, IEntity`) are respected: if a closed type fails them, the container reports no registration for it.
- Several open registrations for the same service run in registration order when you inject `IEnumerable<>`.
- Open generics and `ValidateOnBuild` do not mix perfectly; cover them with a resolution test.

See [repository](../../dotnet-software-architecture/references/repository.md) for when a generic repository is worth it at all.

### Decorators

A decorator implements the same interface, wraps the real service, and adds behavior (caching, logging, retry).

```csharp
public sealed class CachingProductReader(IProductReader inner, IMemoryCache cache) : IProductReader
{
    public async Task<ProductDto?> GetAsync(long id, CancellationToken ct) =>
        await cache.GetOrCreateAsync($"product:{id}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            return await inner.GetAsync(id, ct);
        });
}
```

**Without a library**, register the inner type under its concrete class and compose in a factory:

```csharp
builder.Services.AddScoped<ProductReader>();
builder.Services.AddScoped<IProductReader>(sp =>
    ActivatorUtilities.CreateInstance<CachingProductReader>(sp, sp.GetRequiredService<ProductReader>()));
```

**With Scrutor**, `Decorate` replaces the existing registration with a wrapped one:

```csharp
builder.Services.AddScoped<IProductReader, ProductReader>();
builder.Services.Decorate<IProductReader, CachingProductReader>();
builder.Services.Decorate<IProductReader, LoggingProductReader>();   // outermost: Logging -> Caching -> Reader
```

Pitfalls:

- `Decorate` throws if no registration for the service exists yet; order matters.
- It decorates **every** registration of that service type, which surprises you with multi-registered interfaces.
- The last `Decorate` call is the outermost layer; people often assume the opposite.
- The decorated registration keeps the original lifetime. A scoped inner with a singleton decorator is still a captive dependency.
- Scanning with `Scan(...)` registers as transient unless you chain `WithScopedLifetime()` or similar; never rely on the default.
- Business rules in a decorator are hidden from readers; decorators are for cross-cutting concerns only.
- Open generics are decorated through the non-generic overload: `Decorate(typeof(IRepository<>), typeof(LoggingRepository<>))`.
- For request/response handlers a pipeline behavior (see [mediatr](../../dotnet-api/references/mediatr.md)) is usually clearer than decorators.

### TryAdd for libraries and defaults

`Add*` always appends. `TryAdd*` appends only if the service type is not registered yet, so a library's defaults never override the app.

```csharp
using Microsoft.Extensions.DependencyInjection.Extensions;

public static IServiceCollection AddAuditing(this IServiceCollection services)
{
    services.TryAddSingleton<IAuditClock, SystemAuditClock>();                    // overridable default

    // Multiple implementations of one service: TryAddEnumerable skips duplicates of the same pair.
    services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuditSink, DatabaseAuditSink>());
    services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuditSink, LogAuditSink>());

    return services;
}
```

`TryAddEnumerable` makes a module idempotent: calling `AddAuditing()` twice does not run every sink twice.

### Options injection

| Type | Lifetime | Reloads | Use for |
| --- | --- | --- | --- |
| `IOptions<T>` | Singleton | No | Values fixed for the process |
| `IOptionsSnapshot<T>` | Scoped | Per request | Values that may change between requests |
| `IOptionsMonitor<T>` | Singleton | Yes, with `OnChange` | Singletons and background services that must see changes |

```csharp
builder.Services
    .AddOptions<PaymentOptions>()
    .BindConfiguration("Payments")
    .ValidateDataAnnotations()
    .ValidateOnStart();                 // fail at startup, not at first use

public sealed class PaymentOptions
{
    [Required, Url] public string BaseUrl { get; init; } = "";
    [Range(1, 60)] public int TimeoutSeconds { get; init; } = 10;
}

public sealed class PaymentClient(IOptionsMonitor<PaymentOptions> options)   // safe in a singleton
{
    public TimeSpan Timeout => TimeSpan.FromSeconds(options.CurrentValue.TimeoutSeconds);
}
```

Inject `IOptions<T>` or `IOptionsMonitor<T>`, not the bound class registered as a singleton value, unless you accept that it never changes. Injecting `IOptionsSnapshot<T>` into a singleton is a captive dependency. Binding details: [configuration](../../dotnet-api/references/configuration.md).

### Avoiding the service locator

Injecting `IServiceProvider` and calling `GetRequiredService` inside business code hides dependencies, breaks `ValidateOnBuild`, and makes tests construct a container.

```csharp
public sealed class OrderService(IServiceProvider provider)     // hides what the class needs
{
    public Task PlaceAsync(Order o, CancellationToken ct) =>
        provider.GetRequiredService<IOrderRepository>().AddAsync(o, ct);
}
```

Legitimate uses of `IServiceProvider` are narrow: a factory or resolver that is itself registered at the composition root, `IServiceScopeFactory` in a singleton, framework glue such as `InvokeAsync` middleware parameters, and keyed lookups by a runtime key. Everywhere else, declare the dependency.

### Disposal and ownership

| Situation | Who disposes |
| --- | --- |
| Service created by the container (type or factory) | The container, at scope end (scoped, transient) or provider disposal (singleton) |
| Instance passed to `AddSingleton(instance)` | You |
| Service you received through DI | Not you; never call `Dispose` on an injected dependency |
| Transient `IDisposable` resolved from the root provider | Nobody until app shutdown: a leak |
| Object you built with `new` or `ActivatorUtilities` | You |

```csharp
// The container disposes this at shutdown
builder.Services.AddSingleton<IMetricsExporter, MetricsExporter>();

// You own this: dispose it when the application stops
var exporter = new MetricsExporter();
builder.Services.AddSingleton<IMetricsExporter>(exporter);
app.Lifetime.ApplicationStopped.Register(exporter.Dispose);
```

Avoid registering `IDisposable` as transient. If you must create short-lived disposables on demand, inject a factory and dispose the product yourself, or create a scope.

### Constructor over-injection

Count the constructor parameters. More than about four or five distinct dependencies usually means the class does too much.

```csharp
// Smell: orchestration, persistence, messaging, caching, and mapping in one class
public sealed class OrderService(
    IOrderRepository orders, ICustomerRepository customers, IInventoryClient inventory,
    IPaymentGateway payments, IEmailSender email, IMessageBus bus,
    IMemoryCache cache, IMapper mapper, ILogger<OrderService> logger, IClock clock) { /* ... */ }
```

Remedies, in order of preference:

1. Split by use case: one handler per command or query (see [vertical-slice-architecture](../../dotnet-software-architecture/references/vertical-slice-architecture.md) and [cqrs](../../dotnet-software-architecture/references/cqrs.md)).
2. Extract a cohesive collaborator (`PricingService`) that groups the dependencies that always travel together.
3. Move cross-cutting dependencies (logging, caching, validation) into pipeline behaviors or decorators.

A facade that merely bundles ten services into one parameter hides the smell and keeps every drawback.

### Primary constructors and DI

Primary constructor parameters are captured per instance and are mutable inside the class. Treat them as read-only and copy into a field if you need to guarantee that.

```csharp
public sealed class PricingService(IDiscountRules rules, TimeProvider time)
{
    public Money Price(Order order) => rules.Apply(order, time.GetUtcNow());
}
```

Do not reassign a primary constructor parameter; it silently changes behavior for later calls and is invisible to readers.

## Testing

### Unit tests: no container

Constructor injection means unit tests call `new`. Use fakes or substitutes; do not build a container for a single class.

```csharp
public sealed class PricingServiceTests
{
    [Fact]
    public void Price_uses_rules_with_the_current_time()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero));
        var rules = new StubRules(discount: 0.1m);
        var sut = new PricingService(rules, time);

        var price = sut.Price(new Order(Total: 100m));

        Assert.Equal(90m, price.Amount);
    }
}
```

See [unit-testing](../../dotnet-testing/references/unit-testing.md) for conventions.

### Registration tests: validate the graph

Build a real provider with validation on and resolve every root service. This single test catches missing registrations and captive dependencies before deployment.

```csharp
using Microsoft.Extensions.DependencyInjection;

public sealed class CompositionTests
{
    [Fact]
    public void Container_builds_with_scope_and_build_validation()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddProductsModule();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IProductReader>());
    }

    [Fact]
    public void Scoped_service_cannot_be_resolved_from_the_root_provider()
    {
        var services = new ServiceCollection();
        services.AddScoped<IProductReader, ProductReader>();
        using var provider = services.BuildServiceProvider(validateScopes: true);

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IProductReader>());
    }

    [Fact]
    public void Keyed_services_resolve_by_key()
    {
        var services = new ServiceCollection();
        services.AddKeyedSingleton<IPaymentGateway, StripeGateway>("stripe");
        services.AddKeyedSingleton<IPaymentGateway, AdyenGateway>("adyen");
        using var provider = services.BuildServiceProvider();

        Assert.IsType<AdyenGateway>(provider.GetRequiredKeyedService<IPaymentGateway>("adyen"));
    }
}
```

### Integration tests: replace services in the real host

Use `WebApplicationFactory<Program>` and replace only the edges (clock, external gateways). Run the host in the Development environment so validation is on.

```csharp
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection.Extensions;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");      // ValidateScopes and ValidateOnBuild default to true here

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway, FakePaymentGateway>();

            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        });
    }
}

public sealed class OrdersApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Host_starts_and_serves_requests_with_validated_container()
    {
        var client = factory.CreateClient();                 // starting the host triggers ValidateOnBuild

        var response = await client.GetAsync("/health");

        response.EnsureSuccessStatusCode();
    }
}
```

`ConfigureTestServices` runs after the app's registrations, so `RemoveAll` plus a new `Add` is deterministic. For keyed services remove with `RemoveAllKeyed<T>(key)`. Fuller factory setup: [integration-testing](../../dotnet-testing/references/integration-testing.md).

## Critical Rules

1. A service may only depend on services with an equal or longer lifetime; singletons never take scoped services.
2. Turn on `ValidateScopes` and `ValidateOnBuild` everywhere, not only in Development, and cover them with a test.
3. Use `IServiceScopeFactory` (and `await using`) to get scoped services inside singletons, hosted services, and parallel loops.
4. Never call `BuildServiceProvider` while configuring services; use the overload that receives `IServiceProvider`.
5. Do not use the service locator in business code; declare constructor dependencies.
6. Do not register `IDisposable` types as transient or resolve them from the root provider; the container will hold them until shutdown.
7. The container disposes only what it creates. Dispose instances you pass to `AddSingleton(instance)` yourself, and never dispose injected services.
8. Keep registration factories fast and synchronous; never block on async work inside them.
9. Use `TryAdd*` in reusable modules so applications can override defaults, and `TryAddEnumerable` for multi-implementation services.
10. Prefer `IOptionsMonitor<T>` in singletons and `ValidateOnStart()` for options that must be valid.
11. Treat many constructor parameters as a design problem and split the class instead of adding a facade.
12. Make singletons thread safe; the container guarantees safe resolution, not safe instances.

---

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: singleton captures a scoped DbContext, so one context is shared by all requests and threads
builder.Services.AddSingleton<ReportCache>();
public sealed class ReportCache(ShopDbContext db) { }

// ✅ CORRECT: use a factory (or a scope) so each operation gets its own context
public sealed class ReportCache(IDbContextFactory<ShopDbContext> factory) { }

// ❌ WRONG: service locator hides dependencies and defeats ValidateOnBuild
public sealed class OrderService(IServiceProvider provider)
{
    public Task PlaceAsync(Order o, CancellationToken ct) =>
        provider.GetRequiredService<IOrderRepository>().AddAsync(o, ct);
}

// ✅ CORRECT: declare what the class needs
public sealed class OrderService(IOrderRepository orders)
{
    public Task PlaceAsync(Order o, CancellationToken ct) => orders.AddAsync(o, ct);
}

// ❌ WRONG: building a second container during registration duplicates singletons and leaks
services.AddSingleton<IFoo>(_ => new Foo(services.BuildServiceProvider().GetRequiredService<IBar>()));

// ✅ CORRECT: use the provider the container passes to the factory
services.AddSingleton<IFoo>(sp => new Foo(sp.GetRequiredService<IBar>()));

// ❌ WRONG: blocking on async inside a factory can deadlock the container
services.AddSingleton<IConfigClient>(sp => LoadAsync(sp).Result);

// ✅ CORRECT: register synchronously and initialize in a hosted service
services.AddSingleton<IConfigClient, ConfigClient>();
services.AddHostedService<ConfigClientInitializer>();

// ❌ WRONG: a hosted service constructor takes a scoped service, so startup throws or the instance is captive
public sealed class Worker(ShopDbContext db) : BackgroundService { /* ... */ }

// ✅ CORRECT: create a scope for each unit of work
public sealed class Worker(IServiceScopeFactory scopes) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDbContext>();
    }
}

// ❌ WRONG: the container does not dispose an instance you created, so it leaks
services.AddSingleton<IMetricsExporter>(new MetricsExporter());

// ✅ CORRECT: let the container create (and dispose) it
services.AddSingleton<IMetricsExporter, MetricsExporter>();

// ❌ WRONG: library module uses Add, so it overwrites or duplicates the application's registration
services.AddSingleton<IAuditClock, SystemAuditClock>();

// ✅ CORRECT: TryAdd leaves an existing registration in place
services.TryAddSingleton<IAuditClock, SystemAuditClock>();

// ❌ WRONG: HttpClient registered as a singleton instance ignores handler rotation and DNS changes
services.AddSingleton(new HttpClient());

// ✅ CORRECT: use the factory-managed typed client
services.AddHttpClient<IInventoryClient, InventoryClient>();

// ❌ WRONG: ten dependencies show a class with too many responsibilities
public sealed class OrderService(IA a, IB b, IC c, ID d, IE e, IF f, IG g, IH h, II i, IJ j) { }

// ✅ CORRECT: one handler per use case with the few dependencies it needs
public sealed class PlaceOrderHandler(IOrderRepository orders, IPaymentGateway payments, TimeProvider time) { }

// ❌ WRONG: IOptionsSnapshot is scoped, so injecting it into a singleton is a captive dependency
public sealed class Poller(IOptionsSnapshot<PollOptions> options) { }

// ✅ CORRECT: IOptionsMonitor is a singleton and observes changes
public sealed class Poller(IOptionsMonitor<PollOptions> options) { }
```

---

## Agent Gotchas

1. Agents register everything as `AddSingleton` "for performance" and then inject `DbContext` or `HttpContext` into it; scope validation reports the error only if it is enabled.
2. Agents inject `ShopDbContext` into `BackgroundService` or `IHostedService` constructors; use `IServiceScopeFactory`.
3. Agents call `services.BuildServiceProvider()` inside `ConfigureServices` to read a value, producing a second container.
4. Agents add an `interface` for every class and register it, even for classes that are never replaced; register the concrete type when there is only one implementation and no test seam is needed.
5. Agents use `GetService<T>()` (nullable) and then dereference without a null check; use `GetRequiredService<T>()`.
6. Agents forget that `AddHttpClient<TClient>` registers the typed client as transient and inject it into a singleton; the captured client then outlives handler rotation.
7. Agents call `services.AddScoped<IFoo, Foo>()` twice (module plus Program.cs) and expect an override; the last registration wins for single injection, but both appear in `IEnumerable<IFoo>`.
8. Agents use `Scrutor.Scan` without a lifetime, so repositories silently become transient.
9. Agents decorate a service before registering it, which throws at startup.
10. Agents pass `new` instances to `AddSingleton` for disposable types and never dispose them.
11. Agents mock `IServiceProvider` in unit tests; construct the class with its real dependencies or fakes instead.
12. Agents use `[FromKeyedServices]` on a type registered without a key, getting a runtime "no service" error; the key must match exactly, including its type (`"1"` is not `1`).
13. Agents call `GetKeyedService` with `KeyedService.AnyKey` on .NET 10, which now throws.

## Prerequisites

- .NET 10+ SDK (`Microsoft.Extensions.DependencyInjection` 10+ is part of the default host)
- `Microsoft.Extensions.DependencyInjection.Abstractions` in class libraries that only register services
- `Scrutor` only if you adopt assembly scanning or `Decorate`
- `Microsoft.AspNetCore.Mvc.Testing` and `Microsoft.Extensions.TimeProvider.Testing` in test projects

## Knowledge Sources

This skill paraphrases:

- Microsoft Learn, "Dependency injection guidelines": disposal rules, captive dependency, async factory deadlock, `IDisposable` transients, singleton drawbacks, thread safety.
- Microsoft Learn, ".NET dependency injection" and ASP.NET Core "Dependency injection": lifetimes, keyed services, `ValidateScopes` and `ValidateOnBuild` defaults in Development.
- Microsoft Learn compatibility note, `GetKeyedService` and `GetKeyedServices` with `AnyKey` in .NET 10.
- Microsoft Learn, keyed DI in `IHttpClientFactory`.
- Mark Seemann, captive dependency definition.
- Scrutor repository and community pitfall articles: default transient lifetime for scanned types, decorator order, overlapping scans.

Not independently verified here: the exact set of cases `ValidateOnBuild` skips (factory lambdas and some open generics are described from experience), `RemoveAllKeyed` availability in every package version, and Scrutor's behavior with keyed services in the latest release; confirm against the version you install.

## Related Skills

- [async-programming](async-programming.md) - Hosted service loops, cancellation, scopes in parallel code
- [resources-and-disposal](resources-and-disposal.md) - `IDisposable`, `IAsyncDisposable`, and ownership rules
- [generics](generics.md) - Open generics and constraints
- [collections](collections.md) - `IEnumerable<T>` and read-only injection
- [serialization](serialization.md) - Registering shared `JsonSerializerOptions` and contexts
- [modern-csharp-features](modern-csharp-features.md) - Extension members for registration helpers, `field` keyword
- [collections](collections.md) - Allocation-aware collection choices on hot paths
- [nullable-reference-types](nullable-reference-types.md) - `GetService` versus `GetRequiredService` nullability
- [records](records.md) - Immutable options and messages
- [linq-syntax](linq-syntax.md) - Resolving and filtering `IEnumerable<T>` registrations
- [configuration](../../dotnet-api/references/configuration.md) - Options pattern and validation
- [rest-http-client](../../dotnet-api/references/rest-http-client.md) - `IHttpClientFactory`, typed and keyed clients
- [mediatr](../../dotnet-api/references/mediatr.md) - Pipeline behaviors instead of decorators
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - `DbContext` lifetimes and `IDbContextFactory`
- [repository](../../dotnet-software-architecture/references/repository.md) - When generic repositories pay off
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - `WebApplicationFactory` setup
- [unit-testing](../../dotnet-testing/references/unit-testing.md) - Constructing classes without a container

## References

- [Microsoft Learn: Dependency injection in .NET](https://learn.microsoft.com/dotnet/core/extensions/dependency-injection/overview)
- [Microsoft Learn: Dependency injection guidelines](https://learn.microsoft.com/dotnet/core/extensions/dependency-injection/guidelines)
- [Microsoft Learn: Dependency injection in ASP.NET Core](https://learn.microsoft.com/aspnet/core/fundamentals/dependency-injection)
- [Microsoft Learn: Keyed DI support in IHttpClientFactory](https://learn.microsoft.com/dotnet/core/extensions/httpclient-factory-keyed-di)
- [Microsoft Learn: GetKeyedService with AnyKey breaking change](https://learn.microsoft.com/dotnet/core/compatibility/extensions/10.0/getkeyedservice-anykey)
- [Microsoft Learn: Options pattern](https://learn.microsoft.com/dotnet/core/extensions/options)
- [Scrutor on GitHub](https://github.com/khellang/Scrutor)
- [Mark Seemann: Captive Dependency](https://blog.ploeh.dk/2014/06/02/captive-dependency)
