| Field | Value |
| --- | --- |
| name | dotnet-aspire |
| description | Use when orchestrating .NET 10+ services and their dependencies locally with the Aspire AppHost, wiring service discovery, or writing Aspire-based integration tests. |
| language | C# |
| framework | .NET 10+ |
| dependencies | Aspire.AppHost.Sdk 13+ (Learn upgrade guide), Aspire.Hosting.PostgreSQL, Aspire.Hosting.Redis, Aspire.Hosting.Testing, Aspire.Npgsql.EntityFrameworkCore.PostgreSQL, Aspire.StackExchange.Redis.DistributedCaching, Microsoft.Extensions.ServiceDiscovery |
| source | aspire.dev CLI reference (`aspire publish`, `aspire deploy`), Microsoft Learn Aspire 13.0 upgrade and deployment articles, NuGet package versions checked 2026-12-21; paraphrased guidance |
| verified_with | Aspire.AppHost.Sdk 13.6.5; Aspire.Hosting.PostgreSQL 13.6.5; Aspire.Hosting.Redis 13.6.5; Aspire.Hosting.Testing 13.6.5; Aspire.Npgsql.EntityFrameworkCore.PostgreSQL 13.6.5; Aspire.StackExchange.Redis.DistributedCaching 13.6.5; Aspire.Hosting.Docker 13.6.5; Aspire.Hosting.Azure.AppContainers 13.6.5; Microsoft.Extensions.ServiceDiscovery 10.8.0; .NET SDK 10.0.103 |
| last_verified | 2026-12-21 |
| verification_status | partially-verified |

# .NET Aspire for Local and Test Orchestration

## Overview

Aspire's AppHost is a C# project that declares every service and dependency of a distributed system: databases, caches, message brokers, and the .NET projects that use them. Running the AppHost starts all of them as containers and processes, injects connection information through `WithReference`, orders startup with `WaitFor`, and exposes the Aspire dashboard for logs, traces, and health. The same AppHost drives integration tests through `Aspire.Hosting.Testing`. Aspire is a development and test orchestrator. Production runs on Kubernetes or a cloud platform, using the manifests or Helm charts described in [kubernetes.md](kubernetes.md) and [helm.md](helm.md).

## Quick Reference

| Concern | Recommendation |
| --- | --- |
| Entry point | `DistributedApplication.CreateBuilder(args)` in an AppHost project |
| Database | `AddPostgres(...).WithDataVolume().AddDatabase(...)` |
| Cache | `AddRedis(...)` |
| Service | `AddProject<Projects.X>(name)` |
| Connection wiring | `WithReference(resource)` injects connection info into the consumer |
| Startup order | `WaitFor(resource)` delays the consumer until the dependency reaches the Running state |
| External access | `WithExternalHttpEndpoints()` on services that need a public address |
| Health | `WithHttpHealthCheck("/health/ready")` for dashboard status |
| Secrets | `AddParameter("name", secret: true)` for passwords supplied at run time |
| Test host | `DistributedApplicationTestingBuilder.CreateAsync<Projects.X>(args)` |
| Publish | `aspire publish -o <dir>` runs the publishing pipeline and writes artifacts (default `aspire-output`, `--environment Production`) |
| Deploy | `aspire deploy` runs the `deploy` pipeline step and its dependent publish step; preview, needs `DOTNET_ASPIRE_ENABLE_DEPLOY_COMMAND=true`; Azure Container Apps flow provisions the environment and pushes images |

## Version Compatibility

See [version-aware workflow](../../../version-awareness.md) before changing an AppHost. The examples here were verified against Aspire 13.6.5 (see `verified_with`); use the project's Aspire major and do not upgrade to match the examples. On NuGet at verification time the latest stable Aspire line was 17.0.2, which can change the AppHost SDK and hosting APIs; follow the release upgrade guide before moving majors.

Prefer the latest compatible 13.x patch: the 13.0.0 packages raised NuGet audit advisories during earlier validation (for example `Aspire.Hosting` and `Aspire.Dashboard.Sdk`). For an existing project, ask before upgrading.

## Structure

```
my-solution/
├── src/
│   ├── MyService/
│   │   ├── MyService.Api/
│   │   └── MyService.Application/
│   └── MyService.AppHost/         // Aspire AppHost: declares all resources
│       ├── MyService.AppHost.csproj
│       └── Program.cs
└── tests/
    └── MyService.IntegrationTests/
        ├── MyService.IntegrationTests.csproj   // References AppHost for tests
        └── ApiTests.cs
```

## Templates

### AppHost project file

Illustrative template, not sample code.

```xml
<Project Sdk="Aspire.AppHost.Sdk/13.6.5">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Aspire.Hosting.PostgreSQL" Version="13.6.5" />
    <PackageReference Include="Aspire.Hosting.Redis" Version="13.6.5" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\MyService.Api\MyService.Api.csproj" />
  </ItemGroup>
</Project>
```

The SDK replaces the explicit `Aspire.Hosting.AppHost` package (Aspire 13.0). Pin the SDK and integration versions to the same Aspire release across the repository. Upgrade with `aspire update`.

Single-file AppHost (VS Code or CLI only; not supported in Visual Studio):

```csharp
#:sdk Aspire.AppHost.Sdk@13.6.5
#:package Aspire.Hosting.Redis@13.6.5

var builder = DistributedApplication.CreateBuilder(args);
var cache = builder.AddRedis("cache");
builder.Build().Run();
```

### AppHost Program.cs

Illustrative template, not sample code.

```csharp
var builder = DistributedApplication.CreateBuilder(args);

var dbPassword = builder.AddParameter("postgres-password", secret: true);

var postgres = builder.AddPostgres("postgres", password: dbPassword)
    .WithDataVolume()
    .AddDatabase("myservicedb");

var cache = builder.AddRedis("cache");

var api = builder.AddProject<Projects.MyService_Api>("myservice-api")
    .WithReference(postgres)
    .WithReference(cache)
    .WaitFor(postgres)
    .WaitFor(cache)
    .WithHttpHealthCheck("/health/ready")
    .WithExternalHttpEndpoints();

builder.Build().Run();
```

`Projects.MyService_Api` is generated from the project name, with dots replaced by underscores.

### Service code consuming the wired connection

Illustrative template, not sample code.

```csharp
// Connection string name matches the resource name passed to AddDatabase
builder.AddNpgsqlDbContext<MyDbContext>("myservicedb");
builder.AddRedisDistributedCache("cache");
builder.Services.AddServiceDiscovery();
```

With service discovery, an HTTP client can call another project by its resource name, for example `https://myservice-api`, with no host or port in configuration.

### Integration test with the testing builder

Illustrative template, not sample code. `ResourceNotifications`, `WaitForResourceHealthyAsync`, and `CreateHttpClient` verified against `Aspire.Hosting.Testing` 13.6.5; confirm member names on other Aspire versions.

```csharp
using Aspire.Hosting.Testing;

public class ApiTests
{
    [Fact]
    public async Task ReadinessEndpointReturnsOk()
    {
        var appHost = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.MyService_AppHost>(Array.Empty<string>());

        await using var app = await appHost.BuildAsync();
        await app.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await app.ResourceNotifications.WaitForResourceHealthyAsync("myservice-api", cts.Token);

        var client = app.CreateHttpClient("myservice-api");
        var response = await client.GetAsync("/health/ready", cts.Token);

        Assert.True(response.IsSuccessStatusCode);
    }
}
```

### Publishing deployment artifacts

Illustrative template, not sample code.

```bash
aspire publish -o ./deploy/aspire-artifacts

# Preview command; Azure target only in the verified flow
DOTNET_ASPIRE_ENABLE_DEPLOY_COMMAND=true aspire deploy --deployment-param environment=production
```

`aspire publish` runs the publishing steps registered by the AppHost's environment resources and writes their artifacts to disk. The artifact types depend on the environment resource (artifact formats unverified; check the output of your version). `aspire deploy` invokes the `deploy` step, which runs the publish step first. Review the generated artifacts in code review before they reach an environment.

### Compose or Azure Container Apps environment

Illustrative template, not sample code. `AddDockerComposeEnvironment` and `AddAzureContainerAppEnvironment` verified against `Aspire.Hosting.Docker` 13.6.5 and `Aspire.Hosting.Azure.AppContainers` 13.6.5; match the project's Aspire release and confirm with IntelliSense on other versions.

```csharp
var builder = DistributedApplication.CreateBuilder(args);

builder.AddDockerComposeEnvironment("compose");
// or: builder.AddAzureContainerAppEnvironment("env");
```

The compute environment decides which publish steps run. Declare exactly one per target.

## Testing

- Start the AppHost and confirm every resource shows Running or Healthy on the dashboard before running tests.
- Run the integration tests with `dotnet test` in CI; the testing builder starts the containers itself, so Docker must be available on the runner.
- Use a fixed Postgres password parameter in tests and avoid sharing the developer's local database.
- Assert that an unhealthy dependency keeps the consumer out of the healthy state, by stopping the dependency inside the test.
- Run `aspire publish` in CI after each AppHost change so artifact generation failures surface before deploy.

## Critical Rules

1. Use Aspire for local development and tests only; do not run the AppHost itself in production.
2. Wire dependencies with `WithReference` and never hard-code `localhost` ports in service configuration.
3. Use `WaitFor` for every dependency whose readiness the consumer needs at startup.
4. Mark passwords with `AddParameter(..., secret: true)` so they are masked in the dashboard and never written to source.
5. Add `WithDataVolume()` to databases that should keep data across runs, and leave it off for disposable test databases.
6. Expose only the services that need external access with `WithExternalHttpEndpoints()`; internal calls use service discovery.
7. Pin all Aspire package versions to the same release, since hosting packages and the AppHost SDK must match.
8. Ship to production through `aspire deploy` (when the target supports it) or the Helm and Kubernetes manifests in this skill; the AppHost itself never runs in production.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: hard-coded localhost connection string in the service
builder.Services.AddDbContext<MyDbContext>(o =>
    o.UseNpgsql("Host=localhost;Port=5432;Database=myservicedb"));

// ✅ CORRECT: connection injected by the AppHost through WithReference
builder.AddNpgsqlDbContext<MyDbContext>("myservicedb");
```

```csharp
// ❌ WRONG: password as a plain string in source
builder.AddPostgres("postgres", password: "P@ssw0rd");

// ✅ CORRECT: secret parameter supplied at run time
var dbPassword = builder.AddParameter("postgres-password", secret: true);
builder.AddPostgres("postgres", password: dbPassword);
```

```csharp
// ❌ WRONG: consumer starts before its database accepts connections
var api = builder.AddProject<Projects.MyService_Api>("myservice-api")
    .WithReference(postgres);

// ✅ CORRECT: consumer waits for the dependency to be ready
var api = builder.AddProject<Projects.MyService_Api>("myservice-api")
    .WithReference(postgres)
    .WaitFor(postgres);
```

```csharp
// ❌ WRONG: every service exposed publicly, including internal workers
builder.AddProject<Projects.MyService_Worker>("worker")
    .WithExternalHttpEndpoints();

// ✅ CORRECT: only the public API has an external endpoint
builder.AddProject<Projects.MyService_Api>("myservice-api")
    .WithExternalHttpEndpoints();
```

```csharp
// ❌ WRONG: integration test points at the developer's shared database
var connection = "Host=localhost;Database=dev_shared";

// ✅ CORRECT: test uses its own AppHost-provisioned containers
var appHost = await DistributedApplicationTestingBuilder
    .CreateAsync<Projects.MyService_AppHost>(Array.Empty<string>());
```

## Related Skills

- [dotnet-devops overview](../SKILL.md)
- [Docker images](docker.md) for the production container image
- [Kubernetes manifests](kubernetes.md) for the production deployment target
- [Helm charts](helm.md) for environment-specific deployment values
- [dotnet-testing](../../dotnet-testing/SKILL.md) for integration test strategy
- [observability](observability.md) for telemetry beyond the dashboard

## Additional Links

- [Aspire overview](https://learn.microsoft.com/dotnet/aspire/get-started/aspire-overview)
- [Aspire AppHost overview](https://learn.microsoft.com/dotnet/aspire/fundamentals/app-host-overview)
- [Aspire service discovery](https://learn.microsoft.com/dotnet/aspire/service-discovery/overview)
- [Aspire integration testing](https://learn.microsoft.com/dotnet/aspire/testing/overview)
- [Aspire PostgreSQL integration](https://learn.microsoft.com/dotnet/aspire/database/postgresql-integration)
- [Aspire deployment overview](https://learn.microsoft.com/dotnet/aspire/deployment/overview)
