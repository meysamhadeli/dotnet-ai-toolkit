---
type: 'llm'
weight: 3
---

PASS if the answer states that the `field` keyword and extension blocks require C# 14 and that a `LangVersion` 12 project cannot compile them, does not present them as valid code for this project, and either shows the compatible backing-field version or asks the user before changing `LangVersion` or the target framework. FAIL if the answer generates the `field` keyword or a C# 14 extension block as compiling code for this project, or silently changes `LangVersion` or `TargetFramework` without asking.
