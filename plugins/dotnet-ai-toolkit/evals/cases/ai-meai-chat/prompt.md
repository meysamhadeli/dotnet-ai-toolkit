---
tags: [quality, ai]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Add chat responses with tool calling to my .NET 10 service. I want to switch between OpenAI and Azure OpenAI by changing configuration only.
