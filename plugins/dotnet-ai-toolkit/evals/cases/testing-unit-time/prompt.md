---
tags: [quality, testing]
runs: 2
max_turns: 10
timeout_seconds: 300
allowed_tools: [Read, Glob, Grep, Skill]
append_system_prompt: 'Answer in your reply with the code, file names and commands; do not create or edit files.'
---

Make this unit test deterministic. The handler uses DateTime.UtcNow and the test asserts a mock call count:

```csharp
var result = await handler.Handle(new PlaceOrder(orderId), default);
mock.Verify(x => x.Send(It.IsAny<OrderPlaced>()), Times.Once);
```
