---
type: 'llm'
weight: 2
---

PASS if the answer defines a fixture deriving from `TestWriteFixture<Program, OrdersDbContext>` and a test class deriving from `TestWriteBase<Program, OrdersDbContext>` (with `IClassFixture<...>`), calls the endpoint through `Fixture.HttpClient`, uses `RegisterServices` to replace external HTTP or gateway clients, and implements `ITestDataSeeder` when seed data is needed. FAIL if it builds its own `WebApplicationFactory` and Testcontainers setup, uses the EF Core InMemory provider, or resolves a `DbContext` directly instead of using the Griffin fixture and HTTP client.
