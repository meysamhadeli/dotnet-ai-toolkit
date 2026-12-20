---
type: 'llm'
weight: 2
---

PASS if the answer recommends a modular monolith: one deployable, one module per business area (orders, billing, shipping, catalog), a public `Contracts` project or interface per module, internals hidden, a schema or `DbContext` per module, in-process integration events with an outbox between modules, and architecture boundary tests (`NetArchTest` or `ArchUnitNET`). FAIL if it recommends splitting into microservices up front, or folder-only separation in one project with a shared `DbContext` and no enforced boundaries.
