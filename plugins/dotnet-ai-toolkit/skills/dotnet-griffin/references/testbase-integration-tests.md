| Field | Value |
| --- | --- |
| name | testbase-integration-tests |
| description | Griffin.TestBase integration testing: TestWriteFixture, TestReadFixture, and TestFixture over WebApplicationFactory with container-backed PostgreSQL, MongoDB, RabbitMQ, and EventStoreDB, ITestDataSeeder, RegisterServices, SendAsync, Publish, and the fixed fake JWT claims. Use when writing integration tests for a Griffin service. |
| language | C# 14+ |
| framework | .NET 10+, xUnit |
| dependencies | Griffin.TestBase, Griffin.Core, Griffin.EFCore, Griffin.Mongo, Griffin.Web, xUnit, Testcontainers |
| source | Griffin src/TestBase/README.md, TestBase.cs |
| verified_with | Griffin source (local checkout); xUnit; Testcontainers; .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# TestBase Integration Tests

## Overview

Griffin.TestBase provides fixtures that start the service under test with `WebApplicationFactory`, run its dependencies in containers, seed data, and issue fake JWT claims. Tests use the same pipeline as production, including MediatR behaviors, EF Core transactions, and projections. Docker must be running. Fixtures start containers during `InitializeAsync`. For general testing strategy, see [testing](../../dotnet-testing/SKILL.md).

Class chain in `TestBase.cs`. `TestFixture<TEntryPoint>` owns the host, the containers, and the fake auth. `TestWriteFixture`, `TestReadFixture`, and the combined `TestFixture<TEntryPoint, TWContext, TRContext>` (same name, different arity) build on it. Test classes derive from `TestWriteBase`, `TestReadBase`, or `TestBase`, all over `TestFixtureCore`, which implements `IAsyncLifetime` and runs the reset and seed hooks.

## Quick Reference

| Item | Use |
| --- | --- |
| Write fixture | `TestWriteFixture<TEntryPoint, TWContext>` with the test class `TestWriteBase<TEntryPoint, TWContext>` |
| Read fixture | `TestReadFixture<TEntryPoint, TRContext>` for a Mongo read context |
| Combined fixture | `TestFixture<TEntryPoint, TWContext, TRContext>` |
| Service overrides | `RegisterServices(Action<IServiceCollection>)` in the fixture constructor |
| Database access | `ExecuteDbContextAsync`, `ExecuteReadContextAsync`, `InsertAsync`, `FindAsync<T, TKey>(id)`, `FirstOrDefaultAsync<T>()` (no predicate) |
| Mongo seed | `InsertMongoDbContextAsync` |
| Requests | `HttpClient`, `SendAsync` |
| Messages | `Publish`, then `WaitForPublishing` or `WaitUntilAsync` |
| Seed hook | Classes implementing `ITestDataSeeder` run before each test class instance, after the schema is created |
| gRPC client | `Fixture.Channel`, a `GrpcChannel` over `Fixture.HttpClient` (same fake token) |
| Container ports | Random host ports. Read them with `GetMappedPublicPort` (source uses `WithPortBinding(port, true)`). |
| Container images | Postgres `postgres:17`, Mongo `mongo:8.0`, RabbitMQ `rabbitmq:4.3.6-management`, EventStoreDB `eventstore/eventstore:24.10.5-bookworm-slim` (source defaults in `TestContainers.cs`) |
| Wait helpers | `WaitUntilAsync` (120 s timeout, 200 ms poll), `WaitForPublishing<TMessage>` (both return `bool`) |

## Decision Guide

| Test needs | Use |
| --- | --- |
| Only write-side behavior | `TestWriteFixture` with `TestWriteBase` |
| Only read-side projections | `TestReadFixture` |
| Write then read in one test | `TestFixture` |
| Other claims or roles | Change the fixture, not the individual test |
| Replace an external HTTP or gateway client | `RegisterServices` with a fake |
| Replace the database or the bus | Do not. Use the container-backed resource. |
| Mongo read model without Postgres | `TestReadBase`. No schema, no seeding, no Postgres reset. Mongo and RabbitMQ are still reset. |
| Several classes need one container set | A `[Collection]` with `ICollectionFixture<T>`. `IClassFixture` starts one set per class. |

## Structure

```
Orders.Tests/Integration/OrdersFixture.cs          // TestWriteFixture subclass
Orders.Tests/Integration/PlacingOrderTests.cs      // TestWriteBase subclass
Orders.Tests/Integration/Seeders/ItemTestSeeder.cs // ITestDataSeeder
```

## Templates

Illustrative template, not sample code.

Fixture:

```csharp
public sealed class OrdersFixture : TestWriteFixture<Program, OrdersDbContext>
{
    public OrdersFixture()
    {
        RegisterServices(services =>
            services.AddSingleton<IPaymentGateway, FakePaymentGateway>());
    }
}
```

Test class:

```csharp
public sealed class PlacingOrderTests(OrdersFixture fixture)
    : TestWriteBase<Program, OrdersDbContext>(fixture), IClassFixture<OrdersFixture>
{
    [Fact]
    public async Task Placing_an_order_persists_it()
    {
        var response = await Fixture.HttpClient.PostAsJsonAsync("/orders", new { sku = "SKU-001", quantity = 2 });

        response.EnsureSuccessStatusCode();

        var order = await Fixture.ExecuteDbContextAsync(db => db.Orders.FirstOrDefaultAsync(o => o.Sku == "SKU-001"));
        Assert.NotNull(order);
    }
}
```

Test seeder. The fixture finds it by assembly scan and runs `SeedAllAsync` during `InitializeAsync`:

```csharp
public sealed class ItemTestSeeder(OrdersDbContext db) : ITestDataSeeder
{
    public async Task SeedAllAsync()
    {
        db.Items.Add(new Item("SKU-001", 10));
        await db.SaveChangesAsync();
    }
}
```

Program entry point, required for the fixture type argument:

```csharp
public partial class Program { }
```

The base classes leave `IClassFixture` commented out in source, so the test class declares it, as in the template above. Use either `IClassFixture<T>` or `[Collection]`, not both.

Shared fixture through a collection (standard xUnit; not exercised in this repo):

```csharp
[CollectionDefinition("orders")]
public sealed class OrdersCollection : ICollectionFixture<OrdersFixture> { }

[Collection("orders")]
public sealed class CancellingOrderTests(OrdersFixture fixture)
    : TestWriteBase<Program, OrdersDbContext>(fixture)
{
}
```

Read-side test over a Mongo fixture (illustrative). `InsertMongoDbContextAsync` takes `params T[]`, so pass items or an array:

```csharp
public sealed class OrderProjectionTests(OrdersReadFixture fixture)
    : TestReadBase<Program, OrdersMongoContext>(fixture), IClassFixture<OrdersReadFixture>
{
    [Fact]
    public async Task Projected_order_is_readable()
    {
        await Fixture.InsertMongoDbContextAsync("orders", new OrderReadModel("SKU-001", 2));

        var found = await Fixture.ExecuteReadContextAsync(db =>
            db.GetCollection<OrderReadModel>("orders").Find(_ => true).FirstOrDefaultAsync());

        Assert.NotNull(found);
    }
}
```

gRPC call through the fixture channel (illustrative generated client):

```csharp
var client = new OrdersGrpc.OrdersGrpcClient(Fixture.Channel);
var reply = await client.GetOrderAsync(new GetOrderRequest { Id = orderId });
```

## Edge Cases

- `TestFixture<TEntryPoint>` starts four containers in this order: Mongo, Postgres, RabbitMQ, EventStoreDB. Use `TestContainers` options to change image, name, port, or credentials; the defaults generate GUID names and credentials per process.
- The Postgres container starts with `-c max_prepared_transactions=10`. The `TransactionScope` based EF Core behavior needs that setting.
- `EnsureTestDatabasesExistAsync` creates the databases `booking_test`, `flight_test`, `identity_test`, and `passenger_test` in the container. A service whose database name is not in that list must create it through its own fixture hook.
- `ApplyTestEnvironmentVariables` writes `ConnectionStrings__postgres`, `__wolverine`, `__booking`, `__flight`, `__identity`, `__passenger`, `PostgresOptions__ConnectionString`, and `PostgresOptions__ConnectionString__Booking|Flight|Identity|Passenger`. Original values are restored on dispose.
- The in-memory configuration sets `RabbitMqOptions:HostName` to `127.0.0.1` with the container user and password and the mapped port, `MongoOptions:ConnectionString` and `MongoOptions:DatabaseName` from the container and its name, and `EventStoreOptions:ConnectionString` from the container.
- `IHttpContextAccessor` is replaced by a substitute whose `HttpContext` is a `DefaultHttpContext` with `RequestServices` pointing at a scope provider, host `localhost`, port `6012`, and scheme `http`.
- `InitializeAsync` creates the Postgres schema with `EnsureCreatedAsync`, so index and column changes come from the model. Migrations are not applied.
- `SeedDataAsync` resolves `ISeedManager` with `GetService` and calls `ExecuteTestSeedAsync()` without a null check. A write-side test with no `ISeedManager` registration throws.
- The Mongo reset drops every collection in the database named by `MongoContainerConfiguration.Name`. A read model that writes to a different database name is not reset.
- The RabbitMQ reset deletes every binding whose source and destination are non-empty, then purges every queue. Queues and exchanges stay, and unbound messages are not removed.
- `TestReadBase` passes no `dbContextType`, so no schema creation, no `ISeedManager` call, and no Postgres reset happen; the Mongo and RabbitMQ resets still run.
- `FindAsync<T, TKey>` and `FirstOrDefaultAsync<T>` require `T : class, IEntity` and use `db.Set<T>()`. There is no overload that takes a predicate.
- `InsertAsync` overloads take a `params T[]` array or up to four separate entities, and call `SaveChangesAsync` inside the helper.
- `SendAsync` and `Publish` record the outgoing envelope counts before the action, then track activity with a 120 second timeout. `WaitForPublishing<T>` compares against that baseline.
- `WaitForPublishing<T>` reads counts from `wolverine.wolverine_outgoing_envelopes` in Postgres, grouped by `message_type`, and matches by full name `Contains` or `EndsWith` on the short name. Without a Postgres container the dictionary is empty and only the tracked session result is used.
- `Publish<TMessage>` requires `TMessage : class, IEvent`, where `IEvent` is Griffin's marker interface. A plain record does not compile.
- `WaitUntilAsync` defaults: 120 second timeout, 200 ms poll interval, returns `false` on timeout.
- `RegisterTestsServices` is a virtual method on `TestFixtureCore`, called from its constructor with the fixture. Both `RegisterServices` and an override end up in the same list before the host is built.
- `TestFixtureCore.DisposeAsync` does not stop containers or dispose the host. Only `TestFixture.DisposeAsync` does, and it returns early when initialization never ran.

## Testing

- Keep one fixture per service, and share it across a test collection so containers start once.
- Assert HTTP status and the database state together. A 200 response alone does not prove a write.
- For events, use `Publish` and then wait for the effect with `WaitUntilAsync`, rather than a fixed delay.
- Use `Fixture.RegisterServices` with fakes for external clients only. Do not replace the database or the bus.

### Test workflow

1. Start Docker. The first `InitializeAsync` starts all four containers and creates the fixed list of test databases in the Postgres container.
2. Register fakes with `RegisterServices` in the fixture constructor. The host is built once per fixture, so later registrations are not applied.
3. Put reference data in an `ITestDataSeeder`, and add per-test rows with `Fixture.InsertAsync` in the test body.
4. Act with `Fixture.HttpClient`, `Fixture.Channel`, `Fixture.SendAsync`, or `Fixture.Publish`.
5. Assert the response, then the stored state through `ExecuteDbContextAsync` or `ExecuteReadContextAsync`.
6. Wait for asynchronous effects with `WaitUntilAsync`, and assert its boolean.
7. Keep no state in static fields. The reset clears the stores after each test instance.

### Seeding and state reset

- `TestFixtureCore.InitializeAsync` creates the Postgres schema with `EnsureCreatedAsync` (not migrations), builds a Respawner, then runs `ITestDataSeeder.SeedAllAsync`. Seeding runs only when a write context type is passed, so `TestWriteBase` and `TestBase` seed and `TestReadBase` does not.
- `DisposeAsync` clears Postgres with Respawner, which ignores only `__EFMigrationsHistory`. It drops every Mongo collection in the test database, and it deletes RabbitMQ bindings and purges all queues through the management API. `TestReadBase` gets the Mongo and RabbitMQ resets but not the Postgres one.
- These hooks run for every test class instance. xUnit creates a new class instance for each test method (standard xUnit behavior; not run in this repo), so the reset runs after each test, not once per class.
- The same reset deletes seeded rows, so each test starts from a freshly seeded database. Create any extra rows a test needs in its own setup.
- Assert seeded rows with `Fixture.ExecuteDbContextAsync`. Assert counts only for rows the class created.

### Asynchronous effects and read models

- After `Fixture.Publish(message)`, assert `Assert.True(await Fixture.WaitForPublishing<TMessage>())`. Then poll the projection with `Assert.True(await Fixture.WaitUntilAsync(async () => ...))`.
- For read-side tests, use `TestReadBase<Program, TRContext>` with `TestReadFixture`. Insert documents with `Fixture.InsertMongoDbContextAsync(collectionName, entities)` and query with `Fixture.ExecuteReadContextAsync`.
- `TestReadFixture` has no `ExecuteDbContextAsync`. Use the combined `TestFixture` when a test needs both stores.
- `Fixture.SendAsync(request)` runs the request through `IMediator` inside a Wolverine tracked session, with a 120 s timeout. The session waits for cascaded messages it sends, so assert the response right after the call (Wolverine tracking semantics; not run here).
- `WaitForPublishing<TMessage>` returns true when the Postgres table `wolverine.wolverine_outgoing_envelopes` shows a higher count for that message type after the last action, or when the last tracked session sent it. It returns false on timeout.
- `WaitUntilAsync` polls every 200 ms by default, up to 120 s. It throws `OperationCanceledException` when its token is cancelled, and returns false only on timeout.
- `Publish<TMessage>` accepts only `IEvent` messages and sends them through `IMessageBus`.

### Requests and auth

- `Fixture.HttpClient` returns a new client with a fake bearer token on each access. Keep one local variable per test.
- The fake claims are fixed: `ClaimTypes.Name` is `test@sample.com`, the role is `admin`, and `scope` is `flight-api`. The test host also registers an `ApiScope` policy that requires the `flight-api` scope.
- Tests that need another role or scope need a different fixture, not per-test changes.
- `IHttpContextAccessor` is replaced with an NSubstitute mock whose request host is `localhost:6012` over `http`. Absolute URLs built from the request use that host.
- `Fixture.HttpClient` creates a new `HttpClient` on each access, and `Fixture.Channel` wraps the same client for gRPC.

## Critical Rules

1. Start Docker before the tests. Fixtures start containers in `InitializeAsync`.
2. Share fixtures across a collection with `[Collection]`. Each fixture instance starts its own containers, so `IClassFixture` means one container set per class.
3. Use `RegisterServices` in the fixture constructor, before the host starts.
4. Use `ITestDataSeeder` for reference data. It runs before each test instance, so keep it fast and free of random values.
5. Assert database state through the fixture helpers, not through raw connections.
6. Wait for asynchronous effects with `WaitUntilAsync`, not `Task.Delay`.
7. Do not rely on the fake claims for scope or role variations. The fixture fixes them. Change the fixture when a test needs other claims.
8. Expose no real secrets in test configuration. Use the containers' generated credentials.
9. Use `TestWriteBase` or `TestBase` when a test needs seed data. Seeders run only when a write context type is passed.
10. Do not rely on rows from another test instance. Respawner clears Postgres after each instance, and seeders run again in the next `InitializeAsync`.
11. Create the Mongo and RabbitMQ state each test needs in its own setup. The base class drops Mongo collections and purges RabbitMQ queues after each instance.
12. Check the boolean from `WaitUntilAsync` and `WaitForPublishing`. Both return `false` on timeout instead of throwing.
13. Read `Fixture.HttpClient` once per test. Each access creates a new client with the fake bearer token.
14. Override `RegisterTestsServices` only on a fixture whose host is not built yet. A registration added after the host is built is not applied.
15. Pass items or an array to `InsertMongoDbContextAsync`. A `List<T>` binds as one element of type `List<T>`, because `params` expands only the items.
16. Do each EF Core read and write inside one `ExecuteDbContextAsync` call. Each helper call opens a new scope and context, so tracked entities are not shared.
17. Use `Fixture.Channel` for gRPC calls. Do not build a `GrpcChannel` with a hand-written address.
18. Leave the environment as `test`. The fixture sets it with `UseEnvironment("test")`, and `IDataSeeder` is skipped in that environment.
19. Do not hard-code connection strings or ports in tests. The fixture overwrites `ConnectionStrings:*` and `PostgresOptions:*`, and it restores the process environment variables it changed on dispose.
20. Do not hard-code container names or credentials. The defaults in `TestContainers.cs` generate GUID names and credentials per process.
21. Register an `ISeedManager` on every write-side test host. The seed call resolves it without a null check.
22. Name the test database after `MongoContainerConfiguration.Name`, or add your own reset. The Mongo reset sweeps only that database.
23. Expect the RabbitMQ reset to purge queues, not to delete exchanges or unbound messages.
24. Keep `Publish<TMessage>` arguments as types that implement Griffin's `IEvent`.

## Anti-Patterns

❌ WRONG: a fixed sleep after `Publish`.

```csharp
await Fixture.Publish(message);
await Task.Delay(5000);  // flaky and slow
```

✅ CORRECT: `WaitUntilAsync` with a condition that checks the effect.

❌ WRONG: replacing the EF Core context with an in-memory provider.

✅ CORRECT: use the container-backed context from the fixture, so the EF Core transaction and mapping are tested.

❌ WRONG: a test seeder that inserts duplicate rows.

✅ CORRECT: check for existing rows first, or use a unique key.

❌ WRONG: a fixture without `public partial class Program { }`.

✅ CORRECT: declare the entry point partial so the fixture can use it.

❌ WRONG: a seeder method named `ExecuteTestSeedAsync`. `ITestDataSeeder` does not declare it.

```csharp
public async Task ExecuteTestSeedAsync() { /* ... */ }
```

✅ CORRECT: implement the interface member `SeedAllAsync`.

```csharp
public async Task SeedAllAsync() { /* ... */ }
```

❌ WRONG: a filtered lookup through `FirstOrDefaultAsync<T>`, which has no predicate overload.

```csharp
var order = await Fixture.FirstOrDefaultAsync<Order>(o => o.Sku == "SKU-001");
```

✅ CORRECT: a filtered query inside `ExecuteDbContextAsync`.

```csharp
var order = await Fixture.ExecuteDbContextAsync(db => db.Orders.FirstOrDefaultAsync(o => o.Sku == "SKU-001"));
```

❌ WRONG: awaiting `WaitUntilAsync` without checking the result. A timeout passes silently.

```csharp
await Fixture.WaitUntilAsync(async () => await IsProjectedAsync(orderId));  // illustrative helper
```

✅ CORRECT: assert the result.

```csharp
Assert.True(await Fixture.WaitUntilAsync(async () => await IsProjectedAsync(orderId)));  // illustrative helper
```

❌ WRONG: a seeder that implements `IDataSeeder` and expects it to run in tests.

✅ CORRECT: implement `ITestDataSeeder`. `IDataSeeder` is skipped in the `test` environment.

❌ WRONG: a test class without `IClassFixture` or `[Collection]`. xUnit cannot inject the fixture, because the base class does not declare it.

```csharp
public sealed class PlacingOrderTests(OrdersFixture fixture) : TestWriteBase<Program, OrdersDbContext>(fixture) { }
```

✅ CORRECT: declare `IClassFixture<OrdersFixture>`, or use `[Collection("orders")]` with an `ICollectionFixture<OrdersFixture>` definition.

❌ WRONG: a `List<T>` passed to the `params` helper.

```csharp
await Fixture.InsertMongoDbContextAsync("orders", orderList);  // one element of type List<Order>
```

✅ CORRECT: an array or the items.

```csharp
await Fixture.InsertMongoDbContextAsync("orders", orderList.ToArray());
```

❌ WRONG: an entity loaded in one helper call, then changed and saved in another. Each call uses a new context, so the change is not tracked.

```csharp
var order = await Fixture.FindAsync<Order, Guid>(id);
order!.Cancel();  // not tracked by any context here
```

✅ CORRECT: load, change, and save inside one call.

```csharp
await Fixture.ExecuteDbContextAsync(async db =>
{
    var order = await db.Orders.FindAsync(id);
    order!.Cancel();
    await db.SaveChangesAsync();
});
```

❌ WRONG: a hand-written gRPC address.

```csharp
var channel = GrpcChannel.ForAddress("https://localhost:5001");  // not the test host
```

✅ CORRECT: `Fixture.Channel`.

❌ WRONG: `RegisterServices` after the first request. The host is already built, so the fake is not applied.

```csharp
await Fixture.HttpClient.GetAsync("/orders");
Fixture.RegisterServices(services => services.AddSingleton<IPaymentGateway, FakePaymentGateway>());
```

✅ CORRECT: call `RegisterServices` in the fixture constructor, before any request.

## Agent Gotchas

- Fixtures start containers in `InitializeAsync`, so the first test in a collection is slow. Expect the cost, and share fixtures.
- Fake JWT claims are fixed to the admin role and a hardcoded scope. Tests that check other scopes or roles need a fixture change.
- The test host runs in the `test` environment. `IDataSeeder` is skipped there, so use `ITestDataSeeder` for seed data.
- `ITestDataSeeder` classes are discovered automatically. Do not register them manually.
- `RegisterServices` runs in the fixture constructor. Registrations made later in the test have no effect.
- `TestFixture` combines write and read contexts. Use the single-context fixtures when one store is enough.
- Check the TestBase source for the exact helper signatures (`FirstOrDefaultAsync`, `WaitUntilAsync`, `Publish`) before you rely on their parameter lists.
- `ITestDataSeeder` declares `SeedAllAsync()`. `ExecuteTestSeedAsync()` belongs to `ISeedManager`, which the fixture calls.
- `FindAsync<T, TKey>(id)` takes a key, and `T` must implement `IEntity`. `FirstOrDefaultAsync<T>()` takes no predicate and returns the first row of that type.
- All four containers (PostgreSQL, RabbitMQ, MongoDB, EventStoreDB) start for every fixture, even when a test uses one store. Share one fixture per collection to limit that cost.
- `RegisterTestsServices` is a `protected virtual` hook on `TestFixtureCore`. Its constructor passes it to `RegisterServices` (verified in `TestBase.cs`). On a shared fixture the host is already built after the first class, so a later class's override is not applied (reasoned from source; not run).
- The base classes leave `IClassFixture` commented out. Declare it on the test class.
- `ITestDataSeeder` classes are registered as scoped implementations by `services.Scan` over application dependencies. Do not register them by hand.
- `EnsureCreatedAsync` builds the schema from the current model. Migrations are not run in tests, so a migration that the model does not reflect is not exercised.
- The fixture creates a fixed list of database names on the Postgres container with `CREATE DATABASE`, ignoring duplicates. A service with another database name needs a source change or a fixture subclass (unverified).
- `Fixture.Logger` is null unless `CreateLogger(outputHelper)` runs. `TestFixtureCore` calls it in its constructor, and it returns null when no output helper is passed.
- Each `Fixture.InsertAsync` overload takes up to four entities, or a `params` array. Each call saves in its own scope.
- `DisposeAsync` on the fixture stops containers only when they were started, cancels its token, and restores the process environment variables it set.

## Prerequisites

- Docker running locally or on the CI agent
- Image pulls on the first run: postgres:17, mongo:8.0, rabbitmq:4.3.6-management, and eventstore/eventstore:24.10.5-bookworm-slim (defaults from `TestContainers.cs`)
- xUnit test project referencing Griffin.TestBase
- Program entry point exposed to the test project (`public partial class Program { }`)

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin with integration tests.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set, including Griffin.TestBase.

- Griffin `src/TestBase/README.md` (fixtures, seeding, limitations)
- Griffin `src/TestBase/TestBase.cs` (fixture and base classes)
- Griffin `src/TestBase/TestContainers.cs` (images, ports, generated credentials)
- Griffin `src/EFCore/SeedManagers.cs` and `src/EFCore/IDataSeeder.cs` (seeding rules)
- xUnit shared context: https://xunit.net/docs/shared-context
- ASP.NET Core integration tests: https://learn.microsoft.com/aspnet/core/test/integration-tests
- Testcontainers for .NET: https://dotnet.testcontainers.org/

## Related Skills

- [ef-core-write-model](ef-core-write-model.md)
- [mongo-read-model](mongo-read-model.md)
- [event-driven-architecture](event-driven-architecture.md)
- [jwt-scopes-and-auth](jwt-scopes-and-auth.md)
- [../../dotnet-testing/SKILL.md](../../dotnet-testing/SKILL.md)

## Additional Links

- [Testcontainers for .NET](https://dotnet.testcontainers.org/)
