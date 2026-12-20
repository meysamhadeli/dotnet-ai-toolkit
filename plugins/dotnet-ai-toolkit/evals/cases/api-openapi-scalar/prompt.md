---
tags: [quality, api]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Document my .NET 10 API with OpenAPI and add a browser UI. Do not use Swashbuckle.
