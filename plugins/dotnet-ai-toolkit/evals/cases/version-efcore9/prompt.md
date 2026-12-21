---
tags: [quality, version, api]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

This `net9.0` service pins `Microsoft.EntityFrameworkCore` 9.0.11 and `Npgsql.EntityFrameworkCore.PostgreSQL` 9.0.4 in `Directory.Packages.props`, and package upgrades are not allowed. Add soft-delete filtering for `Order` so normal queries hide deleted rows, and show a bulk update of `Order.Status` that sets `"Urgent"` for orders older than 30 days and `"Normal"` otherwise. Use PostgreSQL.
