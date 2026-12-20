---
tags: [quality, devops]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Write a hardened Kubernetes Deployment for my .NET 10 API that passes the restricted Pod Security Standard.
