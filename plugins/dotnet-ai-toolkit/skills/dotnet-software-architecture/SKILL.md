---
name: dotnet-software-architecture
description: Architecture styles and messaging patterns for modern .NET (10+) systems, including clean architecture, vertical slices, monoliths, modular monoliths, microservices, CQRS, MediatR, event-driven design, outbox messaging with Wolverine or MassTransit, and event sourcing with EventStoreDB. Use when choosing or changing system structure.
user-invocable: true
---

# dotnet-software-architecture

Routes architecture requests to the matching reference file. Load only the file that fits the task.

## Routing

| Topic | Reference | Use when |
| --- | --- | --- |
| Clean architecture | [references/clean-architecture.md](references/clean-architecture.md) | Layered dependency rules |
| Vertical slices | [references/vertical-slice-architecture.md](references/vertical-slice-architecture.md) | Feature-organized code |
| Modular monolith | [references/modular-monolith.md](references/modular-monolith.md) | Modules inside one deployable |
| Monolith | [references/monolith.md](references/monolith.md) | Single deployable application |
| Microservices | [references/microservice.md](references/microservice.md) | Independently deployed services |
| CQRS | [references/cqrs.md](references/cqrs.md) | Separate read and write models |
| Event-driven | [references/event-driven-architecture.md](references/event-driven-architecture.md) | Integration through events |
| Outbox with Wolverine | [references/wolverine-outbox-messaging.md](references/wolverine-outbox-messaging.md) | Reliable messaging with Wolverine |
| Outbox with MassTransit | [references/masstransit-outbox-messaging.md](references/masstransit-outbox-messaging.md) | Reliable messaging with MassTransit |
| Event sourcing | [references/eventstore.md](references/eventstore.md) | Event streams with EventStoreDB |
| DDD | [references/ddd.md](references/ddd.md) | Aggregates, value objects, and invariants |
| Data entities | [references/data-entity.md](references/data-entity.md) | CRUD entities without DDD |
| Repository | [references/repository.md](references/repository.md) | Persistence abstraction over aggregates and queries |

## Version-Aware Workflow

For version-sensitive work, follow the shared [version-aware workflow](../../version-awareness.md). It covers project version detection, API verification, reference metadata, and the version notes for this skill.

## Scope

In scope: system structure, boundaries, and messaging.
Out of scope: language-level patterns (see dotnet-csharp) and deployment (see dotnet-devops).
