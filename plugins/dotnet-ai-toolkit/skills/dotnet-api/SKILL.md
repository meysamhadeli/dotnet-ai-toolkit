---
name: dotnet-api
description: ASP.NET Core API design for modern .NET (10+) covering controllers and minimal APIs, middleware, background services, OpenAPI, RFC 9457 problem details, versioning, gRPC, HTTP clients, rate limiting, caching, authentication, authorization, request validation with FluentValidation, configuration, EF Core on PostgreSQL and MongoDB, logging, OpenTelemetry, and audit records. Use when adding or changing endpoints, securing an API, wiring settings, or persisting data.
user-invocable: true
---

# dotnet-api

Routes ASP.NET Core API requests to the matching reference file. Load only the file that fits the task.

## Routing

| Topic | Reference | Use when |
| --- | --- | --- |
| Controllers | [references/api-controller.md](references/api-controller.md) | MVC controller endpoints |
| Minimal APIs | [references/minimal-api-endpoint.md](references/minimal-api-endpoint.md) | Endpoint mapping with minimal APIs |
| Middleware | [references/middleware.md](references/middleware.md) | Request pipeline order, custom middleware, and `IMiddleware` |
| Background services | [references/background-services.md](references/background-services.md) | Long-running work with `BackgroundService`, graceful shutdown, and scoped dependencies |
| OpenAPI | [references/openapi.md](references/openapi.md) | Document generation and metadata |
| Problem details | [references/problem-details.md](references/problem-details.md) | Consistent error responses |
| Versioning | [references/versioning.md](references/versioning.md) | Breaking change management |
| gRPC | [references/grpc.md](references/grpc.md) | Service-to-service RPC |
| HTTP client | [references/rest-http-client.md](references/rest-http-client.md) | Calling external REST APIs |
| Rate limiting | [references/rate-limiting.md](references/rate-limiting.md) | Throttling requests |
| Caching | [references/caching.md](references/caching.md) | Response and data caching |
| Authentication | [references/authentication.md](references/authentication.md) | Identity and token validation |
| Authorization | [references/authorization.md](references/authorization.md) | Policies and permission checks |
| Validation | [references/fluent-validation.md](references/fluent-validation.md) | Request input rules with FluentValidation |
| Configuration | [references/configuration.md](references/configuration.md) | Options pattern, secrets, environments |
| MediatR | [references/mediatr.md](references/mediatr.md) | In-process request dispatch |
| EF Core on PostgreSQL | [references/ef-core-postgres.md](references/ef-core-postgres.md) | Relational persistence with Npgsql and EF Core |
| EF Core on MongoDB | [references/ef-core-mongo.md](references/ef-core-mongo.md) | Document persistence with the MongoDB EF Core provider |
| Logging | [references/logging.md](references/logging.md) | Structured logs with `ILogger` and message templates |
| OpenTelemetry | [references/open-telemetry.md](references/open-telemetry.md) | Traces, metrics, and OTLP export from the application |
| Audit | [references/audit.md](references/audit.md) | Who changed what, and when, for regulated or traceable data |

## Version-Aware Workflow

For version-sensitive work, follow the shared [version-aware workflow](../../version-awareness.md). It covers project version detection, API verification, reference metadata, and the version notes for this skill.

## Scope

In scope: the HTTP surface of an ASP.NET Core service, the request pipeline, hosted background work inside the app, plus EF Core data access, logging, OpenTelemetry instrumentation in the app, and audit records.
Out of scope: C# language practice (see dotnet-csharp), domain modeling and repository design (see dotnet-software-architecture), test harnesses (see dotnet-testing), and observability backends and deployment (see dotnet-devops).
