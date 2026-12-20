---
tags: [quality, api]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Rate limit the login endpoint in my .NET 10 API to 5 requests per minute per client IP. The API runs behind nginx and should return 429 with Retry-After.
