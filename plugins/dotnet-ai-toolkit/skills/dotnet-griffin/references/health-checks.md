| Field | Value |
| --- | --- |
| name | health-checks |
| description | Griffin.HealthCheck: AddCustomHealthCheck and UseCustomHealthCheck, the /health, /alive, and /health-ui endpoints, the checks added for PostgreSQL, MongoDB, EventStoreDB, and RabbitMQ, and known limits such as the unescaped RabbitMQ URI and in-memory UI history. Use when a service needs liveness, readiness, or a health dashboard. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Griffin.HealthCheck, Griffin.EFCore, Griffin.Mongo, Griffin.EventStoreDB, Griffin.Wolverine, Griffin.Web |
| source | Griffin src/HealthCheck/README.md, Extensions.cs |
| verified_with | Griffin source (local checkout); .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Health Checks

## Overview

Griffin.HealthCheck registers ASP.NET Core health checks for the infrastructure that Griffin modules use, and maps endpoints for probes and a browsable dashboard. It is one of the building blocks of the service shape in [module-map-and-registration](module-map-and-registration.md). Deployment probes are configured in [kubernetes](../../dotnet-devops/references/kubernetes.md).

## Quick Reference

| Item | Use |
| --- | --- |
| Registration | `builder.Services.AddCustomHealthCheck()` |
| Pipeline | `app.UseCustomHealthCheck()` |
| Option | `HealthOptions:Enabled` turns on the UI and the RabbitMQ check |
| `/health` | All checks. Development only. |
| `/alive` | Self check only. Development only. |
| `/health-ui` | Dashboard, when `HealthOptions:Enabled` is `true`. It reads `/health`. |
| Checks | Self (always), RabbitMQ (when enabled), PostgreSQL, MongoDB, EventStoreDB (when a connection string exists) |
| UI refresh | Every 60 seconds |
| `self` check | Name `self`, tag `live`, always returns `Healthy` |
| MongoDB check name | `MongoDB-Health`, timeout 10 seconds, failure status `Unhealthy` |
| PostgreSQL check | `AddNpgSql` with the configured connection string, default name |
| EventStoreDB check | `AddEventStore` with the configured connection string, default name |
| UI storage | In memory, cleared on restart |

## Decision Guide

| Need | Use |
| --- | --- |
| Restart a stuck process | Liveness on `/alive` |
| Stop routing traffic when a dependency is down | Readiness on `/health` |
| Operator dashboard | `/health-ui`, behind authorization |
| Service that does not use RabbitMQ | `HealthOptions:Enabled` set to `false` |

## Structure

```
Orders/
  Program.cs                          // AddCustomHealthCheck, UseCustomHealthCheck
  appsettings.json                    // HealthOptions
  appsettings.Development.json        // HealthOptions:Enabled true locally
  Extensions/ProbeEndpoints.cs        // probe routes mapped in every environment (recommended)
```

## Templates

Illustrative template, not sample code.

Registration:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCustomHealthCheck();

var app = builder.Build();

app.UseCustomHealthCheck();
app.Run();
```

Options:

```json
{
  "HealthOptions": {
    "Enabled": true
  }
}
```

Probe configuration. Use the self check for liveness, since it does not depend on external systems:

```yaml
livenessProbe:
  httpGet:
    path: /alive
    port: 8080
readinessProbe:
  httpGet:
    path: /health
    port: 8080
```

`/health` and `/alive` are mapped only when `app.Environment.IsDevelopment()` is true (verified in `Extensions.cs`). Outside Development these probes get 404, which Kubernetes treats as a failure (unverified). Map separate probe endpoints in those environments.

Probe endpoints for every environment:

```csharp
var app = builder.Build();

app.UseCustomHealthCheck();

// Griffin maps /health and /alive only in Development, so probes elsewhere use these routes
app.MapHealthChecks("/ops/ready", new HealthCheckOptions
{
    Predicate = r => !r.Tags.Contains("live"),
});

app.MapHealthChecks("/ops/live", new HealthCheckOptions
{
    Predicate = r => r.Tags.Contains("live"),
});
```

Point the Kubernetes probes at `/ops/live` and `/ops/ready` when the cluster does not run the Development environment. Restrict `/ops` with an authorization policy or a network policy so only the kubelet can call it.

Service that does not use RabbitMQ:

```json
{
  "HealthOptions": {
    "Enabled": false
  }
}
```

With `Enabled` set to `false`, `AddCustomHealthCheck` registers only the `self` check. The PostgreSQL, MongoDB, EventStoreDB, and RabbitMQ checks are all inside the enabled branch (verified in `Extensions.cs`), so turning the option off removes them. Register any check you still need yourself.

Application-specific check:

```csharp
public sealed class InventoryApiHealthCheck(HttpClient http) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync("/ping", cancellationToken);

        return response.IsSuccessStatusCode
            ? HealthCheckResult.Healthy("Inventory API responded.")
            : HealthCheckResult.Unhealthy("Inventory API did not respond.");
    }
}

builder.Services.AddHttpClient<InventoryApiHealthCheck>(
    c => c.BaseAddress = new Uri("http://inventory"));

builder.Services
    .AddHealthChecks()
    .AddCheck<InventoryApiHealthCheck>("inventory-api", tags: ["ready"]);
```

Route availability by configuration (verified in `Extensions.cs`):

| Environment | `HealthOptions:Enabled` | `/health` | `/alive` | `/health-ui` |
| --- | --- | --- | --- | --- |
| Development | `true` | Mapped | Mapped | Mapped |
| Development | `false` | Mapped | Mapped | Not mapped |
| Any other | `true` | 404 | 404 | Mapped |
| Any other | `false` | 404 | 404 | Not mapped |

Note the last row: in a non-Development environment the UI is mapped but `/health`, which it reads, is not. Enable the UI only where `/health` exists, or map your own `/health` route.

## Edge Cases

- `HealthOptions:Enabled` defaults to `true`. A service that omits the section gets the RabbitMQ check and the UI.
- With `Enabled` false, only `self` is registered. The PostgreSQL, MongoDB, and EventStoreDB checks are skipped too, because they share the enabled branch.
- The MongoDB check is named `MongoDB-Health` with a 10 second timeout. The PostgreSQL check keeps the default name from its package.
- The UI reads `/health`. Outside Development `/health` is not mapped, so the dashboard opens but shows no results.
- `UseCustomHealthCheck` maps the UI whenever `Enabled` is `true`, in every environment. It is not limited to Development (verified in `Extensions.cs`).
- `AppOptions:Name` appears in the dashboard label (`Self Check - <Name>`). An empty name gives a label that ends in a dash.
- The RabbitMQ check uses `RabbitMqOptions:HostName` alone, so a host with a port in `HostName` produces a URI that is not the one you expect.
- A bad connection string surfaces on the first evaluation of the check, not at registration.
- `AddCustomHealthCheck` calls `GetOptions` for `AppOptions`, `PostgresOptions`, `RabbitMqOptions`, `EventStoreOptions`, and `MongoOptions` inside the enabled branch. Missing sections give default values, not startup errors.
- The RabbitMQ check is registered without a connection-string guard. A host with no RabbitMQ configured still registers it and fails evaluation with an unhealthy entry.
- The RabbitMQ URI is built as `amqp://<user>:<password>@<HostName>` with no port, no vhost, and no escaping. Special characters in the password break the URI.
- `AddHealthChecksUI` sets an evaluation time of 60 seconds and in-memory storage. The dashboard state is lost on restart.
- PostgreSQL, MongoDB, and EventStoreDB checks are registered only when their connection string is non-empty, so an empty `PostgresOptions:ConnectionString` skips the check silently.
- `self` is registered twice when `Enabled` is true: once inside the branch and once after it. The duplicate check runs under the same name.
- `GetOptions` is called on `IServiceCollection`, which builds a temporary provider. Configuration read this way is a snapshot taken at registration time.
- `UseCustomHealthCheck` reads `HealthOptions` from `app.Configuration` while `AddCustomHealthCheck` reads it from services. When the two differ, registration and mapping disagree.

## Testing

- `TestFixture<TEntryPoint>` hard-codes the `test` environment, so `/alive` and `/health` return 404 there. Do not assert 200 on them with that fixture.
- Assert liveness with `HealthCheckService` from DI: `CheckHealthAsync(r => r.Tags.Contains("live"))` should be `Healthy`. Resolve it with `fixture.ServiceProvider.GetRequiredService<HealthCheckService>()`.
- Assert that `/health-ui` returns 404 when `HealthOptions:Enabled` is `false`, because the UI mapping is conditional in `Extensions.cs`.
- Do not assert overall `Healthy` under `TestFixture`. The RabbitMQ check ignores the mapped container port (source-derived; runtime unverified).
- Inspect the registered checks through `IOptions<HealthCheckServiceOptions>`: with `Enabled` false, the only registration is `self`. With `Enabled` true, the dependency checks appear when their connection strings are non-empty.

```csharp
var options = fixture.ServiceProvider
    .GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;

Assert.Single(options.Registrations, r => r.Name == "self");
```

- Assert the UI route in a host that runs the Development environment, because `/health-ui` is mapped only when `Enabled` is `true` and the route is not environment-gated. The `test` environment used by `TestFixture` still maps `/health-ui`, but `/health` behind it returns 404, so requests to the UI path return 404.
- For a custom check, register it in the test host through `RegisterTestsServices` and assert its result through `HealthCheckService`. Do not depend on a live dependency in a unit test.
- Test the RabbitMQ URI construction with an empty `RabbitMqOptions` section and assert the failure, since the check has no connection-string guard (runtime effect unverified).
- Add a test that fails when someone adds a dependency check tagged `live`, so `/alive` stays process-only:

```csharp
var options = fixture.ServiceProvider
    .GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;

Assert.All(options.Registrations.Where(r => r.Name != "self"),
    r => Assert.DoesNotContain("live", r.Tags));
```

- Register a test check through the `RegisterTestsServices` hook and assert that it runs. See [testbase-integration-tests](testbase-integration-tests.md):

```csharp
protected override void RegisterTestsServices(IServiceCollection services)
{
    services.AddHealthChecks().AddCheck<AlwaysHealthyCheck>("inventory-api", tags: ["ready"]);
}

private sealed class AlwaysHealthyCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
        => Task.FromResult(HealthCheckResult.Healthy());
}
```

- Assert the status of the Development routes in a host that runs Development. `TestFixture` hard-codes `test`, so use a dedicated `WebApplicationFactory` with `UseEnvironment("Development")` if you need the route, and mark the test for the RabbitMQ dependency.
- Unit test a custom check directly by constructing it with a fake `HttpMessageHandler` and calling `CheckHealthAsync`:

```csharp
var check = new InventoryApiHealthCheck(new HttpClient(new StubHandler(HttpStatusCode.OK)));
var result = await check.CheckHealthAsync(new HealthCheckContext());
Assert.Equal(HealthStatus.Healthy, result.Status);
```

## Critical Rules

1. Set `HealthOptions:Enabled` to `false` for a service that does not use RabbitMQ, because the RabbitMQ check is added whenever the option is on.
2. Use `/alive` (self check) for liveness, and do not make liveness depend on external systems.
3. Keep `/health-ui` out of production unless it is access-controlled.
4. Verify that `/health` and `/alive` are mapped in the environment that the probes use.
5. Escape credentials for RabbitMQ before you rely on the check, or remove the check.
6. Expect the UI history to reset on restart.
7. Set `HealthOptions:Enabled` explicitly in each environment. The default is `true`, which adds the RabbitMQ check and the UI.
8. Do not register another check named `self`. Griffin already registers it, and a duplicate name may fail at startup (unverified).
9. Tag only the self check `live`. A dependency check tagged `live` restarts the pod when that dependency is down.
10. Map probe endpoints that exist outside Development, because `/alive` and `/health` are Development-only.
11. Set `RabbitMqOptions:HostName`, `UserName`, and `Password` whenever the RabbitMQ check is on. The check builds its URI from these values without a port.
12. Remember that `Enabled` false removes every dependency check, not only RabbitMQ. Add your own checks when the service still needs them.
13. Map probe endpoints in a protected route group when the cluster runs Production. The Development-only routes are not probes in that environment.
14. Pass `AppOptions:Name` when the UI is on, so the dashboard endpoint has a readable label.
15. Use `HealthCheckService` for assertions in tests. The HTTP routes depend on the environment and on the UI option.

## Anti-Patterns

❌ WRONG: a liveness probe that calls `/health` with a database check.

```yaml
livenessProbe:
  httpGet: { path: /health }  # a database outage restarts every pod
```

✅ CORRECT: liveness on `/alive`, and readiness on checks that reflect dependencies.

❌ WRONG: an open health dashboard on a public endpoint.

✅ CORRECT: restrict `/health-ui` with authorization or keep it internal.

❌ WRONG: a RabbitMQ user name with special characters and no escaping.

✅ CORRECT: use plain credentials for the health check, or remove the RabbitMQ check from services that do not use it.

❌ WRONG: a second `self` check.

```csharp
builder.Services.AddHealthChecks().AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);  // duplicates Griffin's self check
```

✅ CORRECT: rely on Griffin's self check, or give the new check a unique name.

❌ WRONG: a dependency check tagged `live`.

```csharp
builder.Services.AddHealthChecks().AddNpgSql(connectionString, tags: ["live"]);  // third-party signature unverified
```

✅ CORRECT: leave dependency checks untagged, so `/alive` reflects only the process.

❌ WRONG: a Kubernetes liveness probe on `/alive` in Production.

```yaml
livenessProbe:
  httpGet: { path: /alive, port: 8080 }  # 404 outside Development
```

✅ CORRECT: map a liveness endpoint in every environment that runs probes, using `Predicate = r => r.Tags.Contains("live")`.

❌ WRONG: leaving `HealthOptions:Enabled` unset in a service that does not use RabbitMQ.

```json
{ "HealthOptions": { } }  // Enabled defaults to true, so the RabbitMQ check is added
```

✅ CORRECT: `"HealthOptions": { "Enabled": false }`.

❌ WRONG: assuming `Enabled` false keeps the PostgreSQL and MongoDB checks.

```json
{ "HealthOptions": { "Enabled": false } }  // every dependency check is inside the enabled branch
```

✅ CORRECT: register the checks you still need yourself when the option is off.

```csharp
if (!healthOptions.Enabled)
    builder.Services.AddHealthChecks().AddNpgSql(postgresOptions.ConnectionString);
```

❌ WRONG: a development-only route in a production probe manifest.

```yaml
readinessProbe:
  httpGet: { path: /health, port: 8080 }  # 404 outside Development
```

✅ CORRECT: point probes at an endpoint mapped in every environment, such as `/ops/ready`.

❌ WRONG: relying on the UI to prove that dependencies are healthy.

✅ CORRECT: call the checks directly through `HealthCheckService`, or map `/health` outside Development. The UI depends on `/health`, which is Development-only.

## Agent Gotchas

- The RabbitMQ check is always added when health checks are enabled. Set `HealthOptions:Enabled` to `false` for services that do not use RabbitMQ.
- The RabbitMQ check builds its URI from `UserName`, `Password`, and `HostName` without escaping and without a port. Passwords with special characters fail the check.
- `/health` and `/alive` are mapped in Development only. A probe in Production gets 404 unless you map them separately.
- The UI stores results in memory. History resets on restart.
- The UI reads `/health`, so the dashboard shows nothing where `/health` is not mapped.
- `AddCustomHealthCheck` registers `self` inside the `if` and again after it. The second call runs even when `Enabled` is `false`, so `self` is registered twice when enabled (verified in source; runtime effect unverified).
- The Mongo, PostgreSQL, and EventStoreDB checks are added only when their connection strings are non-empty. The RabbitMQ check has no such guard, so empty `RabbitMqOptions` gives an `amqp://:@` URI (verified in `HealthCheck/Extensions.cs`; failure time is unverified).
- Under `TestFixture`, RabbitMQ listens on a random host port, but the check builds its URI without a port and targets the default port (verified in source; runtime effect unverified).
- Use `HealthCheckService` in tests instead of the HTTP probe routes, since the routes depend on the environment.
- The MongoDB check is named `MongoDB-Health`, not `mongo`. Look it up by that name or by its assembly.
- `Enabled` false also removes the UI registration, so `/health-ui` is not mapped in that case.
- The UI stores results in memory through `AddInMemoryStorage`, so two instances of a service show different history.
- `UseCustomHealthCheck` reads `HealthOptions` from configuration when the app is built, so a change to the option needs a restart.

## Prerequisites

- The Griffin modules that the service uses, so their connection strings exist
- Griffin.HealthCheck referenced
- An options section for each module that has a connection string in use: `PostgresOptions`, `MongoOptions`, `EventStoreOptions`, `RabbitMqOptions`, `AppOptions`
- A probe endpoint reachable from the kubelet in every environment that runs probes

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin.
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): Griffin NuGet module set.

- Griffin `src/HealthCheck/README.md` (endpoints, checks, options, limitations)
- Griffin `src/HealthCheck/Extensions.cs` (registration and mapping)
- Microsoft health checks documentation: https://learn.microsoft.com/aspnet/core/host-and-deploy/health-checks

## Related Skills

- [observability-opentelemetry](observability-opentelemetry.md)
- [module-map-and-registration](module-map-and-registration.md)
- [wolverine-integration-events](wolverine-integration-events.md)
- [../../dotnet-devops/references/kubernetes.md](../../dotnet-devops/references/kubernetes.md)

## Additional Links

- [ASP.NET Core health checks](https://learn.microsoft.com/aspnet/core/host-and-deploy/health-checks)
