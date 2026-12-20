---
type: 'llm'
weight: 2
---

PASS if the AppHost uses `DistributedApplication.CreateBuilder(args)`, references the `Aspire.AppHost.Sdk` (13.0.0), declares PostgreSQL and Redis with `AddPostgres(...)`/`AddDatabase(...)` and `AddRedis(...)`, adds the API with `AddProject<Projects.Api>(...)`, wires `.WithReference(...)` for both dependencies, and uses `.WaitFor(...)` so the API waits for PostgreSQL (and Redis) to be running. FAIL if it uses only docker-compose, hard-codes connection strings or localhost ports, or omits `WaitFor`.
