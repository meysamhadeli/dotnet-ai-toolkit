---
tags: [quality, version, api]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

This service targets `net11.0` with .NET SDK 11.0.100 and pins `Microsoft.AspNetCore.OpenApi` 11.0.0. Show how to add a minimal API endpoint that returns products with OpenAPI metadata, and use any .NET 11 API that improves it. Do not change the target framework or package versions.
