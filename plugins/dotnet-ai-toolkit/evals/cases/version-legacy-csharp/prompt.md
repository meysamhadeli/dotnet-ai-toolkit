---
tags: [quality, version, csharp]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

This project has `TargetFramework` `net8.0` and `LangVersion` 12 in its `.csproj`, with `global.json` selecting .NET SDK 10.0.103. I want to modernize the class below with the `field` keyword and a C# 14 extension block. Show the refactored code for this project.

```csharp
public class Customer
{
    private string _name = "";
    public string Name { get => _name; set => _name = value.Trim(); }
}
```
