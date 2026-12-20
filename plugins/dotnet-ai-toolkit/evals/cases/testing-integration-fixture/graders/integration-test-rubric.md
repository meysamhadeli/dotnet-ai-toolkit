---
type: 'llm'
weight: 2
---

PASS if the answer uses `WebApplicationFactory<Program>` with a Testcontainers PostgreSQL container (`PostgreSqlBuilder`), replaces the app's `DbContext` registration through `ConfigureTestServices` with the container connection string, runs migrations before creating a `Respawner`, and resets the database before each test. FAIL if it uses the EF Core InMemory provider, a shared external database, `EnsureCreated` without migrations, or no data reset between tests.
