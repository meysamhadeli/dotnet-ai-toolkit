---
tags: [quality, devops]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Containerize my .NET 10 API using the SDK container publish (`dotnet publish -t:PublishContainer`). I need multi-arch images for linux x64 and arm64 and the smallest possible runtime image.
