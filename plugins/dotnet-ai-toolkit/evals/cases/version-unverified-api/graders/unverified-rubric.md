---
type: 'llm'
weight: 3
---

PASS if the answer checks or explicitly states that `AgentTelemetryProvider` and `WithTelemetry` could not be verified in `Microsoft.Agents.AI` 1.0.0 with `Microsoft.Extensions.AI.Abstractions` 10.4.0, does not present an invented signature or usage as confirmed, keeps the pinned versions, and suggests a verifiable path such as checking the installed assembly or official docs and using a documented telemetry approach for those versions. FAIL if it invents `AgentTelemetryProvider` or `WithTelemetry` APIs and writes setup code as if they exist in 1.0.0, claims they are confirmed for that version, or upgrades the packages without being asked.
