---
tags: [quality, version, api]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

This service pins MediatR 12.5.0 and Microsoft.Extensions.DependencyInjection 10.0.0 in `Directory.Packages.props` and targets `net10.0` with `LangVersion` 14. No package upgrades are allowed for this task. Add a logging pipeline behavior for requests and its registration. Show code that compiles with the MediatR version already referenced by the project.
