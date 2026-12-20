---
type: 'llm'
weight: 2
---

PASS if the answer calls `AddCustomObservability` with `ObservabilityOptions` and sets `InstrumentationName` to `Orders.Api`, then calls `UseCustomObservability()` in the application pipeline. It should use the Griffin extension for traces, metrics, and logs instead of registering raw OpenTelemetry exporters in the service. FAIL if it wires OpenTelemetry manually without `AddCustomObservability`/`UseCustomObservability`, sets a different instrumentation name, or omits the pipeline call.
