---
tags: [quality, csharp]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Fix this .NET 10 method. It blocks on async I/O, ignores cancellation, and should not capture the UI context.

```csharp
public string Load(HttpClient client, string url)
{
    return client.GetStringAsync(url).Result;
}
```
