---
name: dotnet-griffin
description: Griffin-based modern .NET (10+) services covering module registration, vertical-slice feature layout, minimal endpoint discovery, MediatR CQRS pipeline behaviors, validation, problem details, domain events and mapping, DDD aggregates, EventStoreDB event sourcing, EF Core write model on PostgreSQL, Wolverine integration events with inbox and outbox, Mongo read model, caching, JWT auth, OpenTelemetry, health checks, event-driven flows, and integration tests with TestBase. Use when building or changing a service that uses the Griffin infrastructure libraries.
user-invocable: true
---

# dotnet-griffin

Routes Griffin infrastructure requests to the matching reference file. Load only the file that fits the task. Each reference is self-contained and uses generic names such as Orders, Inventory, Item, Sku, and Quantity.

## Routing

| Topic | Reference | Use when |
| --- | --- | --- |
| Event-driven flows | [references/event-driven-architecture.md](references/event-driven-architecture.md) | Asynchronous flows across handlers and services: domain events, internal commands, integration events, EventStoreDB subscriptions, idempotency |
| Module map and registration | [references/module-map-and-registration.md](references/module-map-and-registration.md) | Program setup order, module registration, and the full service structure |
| Vertical slice layout | [references/vertical-slice-feature-layout.md](references/vertical-slice-feature-layout.md) | Organizing features as slices with versioned folders |
| Minimal endpoint discovery | [references/minimal-endpoint-discovery.md](references/minimal-endpoint-discovery.md) | Discovering and mapping `IMinimalEndpoint` implementations |
| CQRS pipeline behaviors | [references/cqrs-pipeline-behaviors.md](references/cqrs-pipeline-behaviors.md) | `ICommand`, `IQuery`, handler interfaces, and behavior order |
| Validation | [references/validation-behavior.md](references/validation-behavior.md) | FluentValidation through `ValidationBehavior` |
| Problem details and errors | [references/problem-details-errors.md](references/problem-details-errors.md) | Exception to HTTP status mapping and RFC 7807 responses |
| Domain events and mapping | [references/domain-events-and-mapping.md](references/domain-events-and-mapping.md) | Domain events, `IEventMapper`, dispatch timing, and `EventDispatcher` |
| DDD aggregates and value objects | [references/ddd-aggregates-and-value-objects.md](references/ddd-aggregates-and-value-objects.md) | Entities, aggregates, value objects, and event-sourced aggregate choice |
| EventStoreDB aggregates | [references/eventstoredb-aggregates.md](references/eventstoredb-aggregates.md) | Event-sourced aggregates, repository, projections, and subscription |
| EF Core write model | [references/ef-core-write-model.md](references/ef-core-write-model.md) | `AppDbContextBase`, PostgreSQL, transactions, seeding, soft delete, concurrency |
| Wolverine integration events | [references/wolverine-integration-events.md](references/wolverine-integration-events.md) | RabbitMQ or InMemory messaging, PostgreSQL inbox and outbox, retry policy |
| Mongo read model | [references/mongo-read-model.md](references/mongo-read-model.md) | `IMongoRepository`, transactional commands, read-model projections |
| Caching behaviors | [references/caching-behaviors.md](references/caching-behaviors.md) | Query caching and eviction with EasyCaching behaviors |
| JWT scopes and auth | [references/jwt-scopes-and-auth.md](references/jwt-scopes-and-auth.md) | Bearer authentication, scope and role policies, token forwarding |
| Observability | [references/observability-opentelemetry.md](references/observability-opentelemetry.md) | OpenTelemetry tracing, metrics, logging, and exporters |
| Health checks | [references/health-checks.md](references/health-checks.md) | Liveness and readiness endpoints and the health dashboard |
| Integration tests | [references/testbase-integration-tests.md](references/testbase-integration-tests.md) | TestBase fixtures, container-backed tests, seeding, and fake claims |

## Knowledge Sources

- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices): microservices reference app built on Griffin (vertical slices, CQRS, DDD, EventStoreDB, Wolverine).
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith): modular monolith reference app built on Griffin.
- [meysamhadeli/booking-monolith](https://github.com/meysamhadeli/booking-monolith): single-deployable reference app built on Griffin with an in-memory Wolverine broker.
- [meysamhadeli/griffin](https://github.com/meysamhadeli/griffin): the Griffin NuGet module set (Core, Web, EFCore, Mongo, EventStoreDB, Wolverine, and others).

## Version-Aware Workflow

For version-sensitive work, follow the shared [version-aware workflow](../../version-awareness.md). It covers project version detection, API verification, reference metadata, and the version notes for this skill.

## Scope

Covers the Griffin infrastructure libraries and the service structure built on them. It does not cover general C# language practice (see [../dotnet-csharp/SKILL.md](../dotnet-csharp/SKILL.md)), generic ASP.NET Core API design (see [../dotnet-api/SKILL.md](../dotnet-api/SKILL.md)), system-wide architecture patterns (see [../dotnet-software-architecture/SKILL.md](../dotnet-software-architecture/SKILL.md)), or deployment and CI/CD (see [../dotnet-devops/SKILL.md](../dotnet-devops/SKILL.md)).
