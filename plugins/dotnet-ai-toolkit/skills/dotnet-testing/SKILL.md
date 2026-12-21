---
name: dotnet-testing
description: Test strategy and implementation for modern .NET (10+) services with xUnit, unit tests, WebApplicationFactory integration tests against PostgreSQL containers, and end-to-end tests. Use when writing or changing tests.
user-invocable: true
---

# dotnet-testing

Routes test requests to the matching reference file. Load only the file that fits the task.

## Routing

| Topic | Reference | Use when |
| --- | --- | --- |
| Unit testing | [references/unit-testing.md](references/unit-testing.md) | Isolated logic tests with no infrastructure |
| Integration testing | [references/integration-testing.md](references/integration-testing.md) | HTTP tests with real PostgreSQL containers |
| End-to-end testing | [references/end-to-end-testing.md](references/end-to-end-testing.md) | Full-stack tests across services |

## Version-Aware Workflow

For version-sensitive work, follow the shared [version-aware workflow](../../version-awareness.md). It covers project version detection, API verification, reference metadata, and the version notes for this skill.

## Scope

In scope: test design, fixtures, and test infrastructure.
Out of scope: production code patterns (see dotnet-csharp and dotnet-api) and load or performance testing.
