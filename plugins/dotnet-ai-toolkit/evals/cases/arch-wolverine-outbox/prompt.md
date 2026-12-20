---
tags: [quality, architecture]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Publish an OrderPlaced integration event from my EF Core handler with Wolverine over RabbitMQ, and consume it idempotently. A crash must not lose the message on either side. Where do I register the outbox and inbox?
