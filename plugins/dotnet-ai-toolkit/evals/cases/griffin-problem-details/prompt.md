---
tags: [quality, griffin]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

We use Griffin for our .NET 10 API. Our endpoints throw Griffin exceptions and return inconsistent error payloads. Standardize RFC 7807 responses.
