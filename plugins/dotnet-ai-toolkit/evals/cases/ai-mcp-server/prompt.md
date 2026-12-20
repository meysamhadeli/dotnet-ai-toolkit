---
tags: [quality, ai]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Expose the order lookup and refund operations of my .NET 10 API as MCP tools so Claude Desktop can call them.
