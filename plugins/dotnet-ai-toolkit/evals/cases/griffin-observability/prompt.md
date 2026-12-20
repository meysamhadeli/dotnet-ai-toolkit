---
tags: [quality, griffin]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Add OpenTelemetry traces, metrics, and logs to our Griffin service. Set the instrumentation name to Orders.Api.
