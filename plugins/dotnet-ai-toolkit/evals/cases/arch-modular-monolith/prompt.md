---
tags: [quality, architecture]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

My .NET 10 API handles orders, billing, shipping, and catalog in one project. Should I split it into microservices or keep it deployable together? How do I stop modules from coupling?
