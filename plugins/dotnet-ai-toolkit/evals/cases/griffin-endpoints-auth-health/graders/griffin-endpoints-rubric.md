---
type: 'llm'
weight: 2
---

PASS if the answer defines an endpoint class implementing `IMinimalEndpoint` with `MapEndpoint`, registers endpoints with `AddMinimalEndpoints(...)` (passing the feature or service assembly) and calls `MapMinimalEndpoints()`, versions the route with `AddCustomVersioning()` plus `NewApiVersionSet`/`WithApiVersionSet`/`HasApiVersion`, protects it with `AddJwt()` and `.RequireAuthorization(nameof(ApiScope))`, and registers `AddCustomHealthCheck()` with `UseCustomHealthCheck()` in the pipeline. FAIL if it maps endpoints inline in `Program.cs`, omits `IMinimalEndpoint` discovery, or skips auth, versioning, or health registration.
