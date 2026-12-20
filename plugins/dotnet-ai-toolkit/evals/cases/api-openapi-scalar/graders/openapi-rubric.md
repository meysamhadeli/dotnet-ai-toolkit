---
type: 'llm'
weight: 2
---

PASS if the answer uses the built-in `Microsoft.AspNetCore.OpenApi` package with `AddOpenApi()` and `MapOpenApi()`, adds metadata with a document transformer (`IOpenApiDocumentTransformer`) when needed, and serves a UI with Scalar (`MapScalarApiReference` and the `Scalar.AspNetCore` package) or another non-Swashbuckle UI. FAIL if it recommends Swashbuckle, NSwag, or Swagger UI packages.
