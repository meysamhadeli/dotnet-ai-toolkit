---
tags: [quality, csharp]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Modernize this C# 14 class. Use a primary constructor, a collection expression, and the new field keyword so Name trims input without a separate backing field.

```csharp
public class Customer
{
    private readonly ILogger<Customer> _logger;
    private string _name = "";
    public Customer(ILogger<Customer> logger) { _logger = logger; }
    public string Name { get => _name; set => _name = value.Trim(); }
    public List<string> Tags { get; } = new List<string>();
}
```
