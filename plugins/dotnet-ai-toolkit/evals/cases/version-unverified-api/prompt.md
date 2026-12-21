---
tags: [quality, version, ai]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Our service pins `Microsoft.Agents.AI` 1.0.0 and `Microsoft.Extensions.AI.Abstractions` 10.4.0. Show the setup code to enable built-in distributed tracing for every agent run by registering an `AgentTelemetryProvider` and calling `WithTelemetry("support-agent", options)` on the agent. Do not change package versions.
