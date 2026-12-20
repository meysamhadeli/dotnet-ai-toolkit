---
tags: [quality, api]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

My .NET 10 minimal API returns empty 500 responses for unhandled exceptions. Standardize error responses as RFC 7807 problem details and handle domain exceptions.
