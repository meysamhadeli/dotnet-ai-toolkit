---
tags: [quality, devops]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

I want local dev orchestration with Aspire 13 for my .NET 10 API, PostgreSQL, and Redis. The API should wait for the database to be ready.
