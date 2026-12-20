---
type: 'llm'
weight: 2
---

PASS if the final class uses a primary constructor (`public class Customer(ILogger<Customer> logger)`), uses the C# 14 `field` keyword inside the `Name` property accessors so no `_name` backing field remains, and initializes `Tags` with a collection expression `[]`. FAIL if it keeps the `_name` field, writes a manual property body without `field`, or still uses `new List<string>()`.
