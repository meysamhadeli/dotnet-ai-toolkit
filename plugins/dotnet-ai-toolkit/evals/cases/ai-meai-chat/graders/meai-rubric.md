---
type: 'llm'
weight: 2
---

PASS if the answer uses `IChatClient` from Microsoft.Extensions.AI, registers the provider through `AddChatClient`/DI so OpenAI and Azure OpenAI are selected by configuration, wraps it with `AsBuilder()` and `UseFunctionInvocation()`, defines tools with `AIFunctionFactory.Create`, and keeps provider SDK types out of the service code. FAIL if it hard-codes `OpenAIClient`/`AzureOpenAIClient` chat calls in business code, skips the middleware pipeline, or recommends Semantic Kernel or Agent Framework for a single chat call.
