| Field | Value |
| --- | --- |
| name | microsoft-extensions-ai |
| description | Microsoft.Extensions.AI for .NET 10+: provider-neutral IChatClient and IEmbeddingGenerator, ChatClientBuilder middleware (function invocation, OpenTelemetry, logging, distributed cache), DI registration, tool calling with AIFunctionFactory, streaming, and testing with fake clients. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.AI, Microsoft.Extensions.AI.Abstractions, Microsoft.Extensions.AI.OpenAI or a provider adapter, Microsoft.Extensions.Http.Resilience (optional), OpenTelemetry.Extensions.Hosting |
| source | Microsoft Learn: Microsoft.Extensions.AI libraries and Use the IChatClient interface; NuGet package pages (checked 2026-12-21); paraphrased guidance |
| verified_with | Microsoft.Extensions.AI 10.11.1; Microsoft.Extensions.AI.Abstractions 10.11.1; Microsoft.Extensions.DependencyInjection 10.0.16; .NET SDK 10.0.103 |
| last_verified | 2026-12-21 |
| verification_status | verified |

# Microsoft.Extensions.AI

## Overview

`Microsoft.Extensions.AI` is the .NET abstraction layer for generative AI. It defines `IChatClient` for chat and streaming, and `IEmbeddingGenerator<TInput, TEmbedding>` for embeddings, so application code does not depend on one vendor SDK. Provider libraries (OpenAI, Azure OpenAI, Ollama, and others) implement these interfaces. Your code composes behavior around them with a middleware pipeline: function invocation, telemetry, logging, caching, and rate limiting each wrap the inner client and delegate to it.

The abstraction is the right default for a new .NET service that calls a model. Reach for a higher-level framework (Semantic Kernel or Microsoft Agent Framework) only when you need its orchestration features. Those frameworks build on these same interfaces, so code written against `IChatClient` moves with you.

### Version Compatibility

See [version-aware workflow](../../../version-awareness.md) before changing packages. The templates here were verified against `Microsoft.Extensions.AI` 10.11.1 on .NET SDK 10.0.103; NuGet listed 11.1.0 as the latest stable on 2026-12-21. A newer major can change target frameworks, dependencies, or signatures; follow its release notes for the installed version.

### Benefits

✅ One `IChatClient` type across providers; swapping vendors is a registration change
✅ Middleware via `ChatClientBuilder` keeps retries, telemetry, and caching out of business code
✅ Tool calling works through `AIFunctionFactory` on ordinary C# methods
✅ Standard DI registration with `AddChatClient` and `AddEmbeddingGenerator`
✅ Test code against a fake `IChatClient` with no network access

### When not to use it

| Need | Why not alone | Use instead |
| --- | --- | --- |
| Multi-step agents with handoffs, approvals, durable state | Abstraction has no orchestration model | [microsoft-agent-framework](microsoft-agent-framework.md) |
| Plugin collections, prompt templates, Process Framework | Kernel features are outside scope | [semantic-kernel](semantic-kernel.md) |
| Exposing tools to other hosts over a protocol | Not a tool server | [model-context-protocol](model-context-protocol.md) |
| Document retrieval and ranking | No index or search semantics | [rag-vector-search](rag-vector-search.md) |

## Decision Guide

| Situation | Choice | Why |
| --- | --- | --- |
| One chat completion, no tools | `IChatClient.GetResponseAsync` | Smallest surface |
| Token-by-token UI | `GetStreamingResponseAsync` | Yields `ChatResponseUpdate` values |
| Model calls a C# method | `AIFunctionFactory.Create` + `UseFunctionInvocation()` | Library runs the tool loop |
| Same model, several vendors | Register by configuration, not by code path | Abstraction hides the vendor |
| Cost or latency reduction for repeated prompts | `UseDistributedCache()` | Cache at the client boundary |
| Traces with token counts | `UseOpenTelemetry()` | Follows GenAI semantic conventions |
| Vectors for search | `IEmbeddingGenerator<string, Embedding<float>>` | Same middleware model as chat |

## Quick Reference

| Concern | Type or API | Notes |
| --- | --- | --- |
| Chat contract | `IChatClient` | `GetResponseAsync`, `GetStreamingResponseAsync` |
| Messages | `ChatMessage`, `ChatRole` | Carry text and content parts |
| Options | `ChatOptions` | `ModelId`, `Temperature`, `MaxOutputTokens`, `Tools` |
| Result | `ChatResponse.Text` | Use `Messages` for full content |
| Stream | `ChatResponseUpdate` | Append `Text` in order |
| Pipeline | `ChatClientBuilder`, `AsBuilder()` | `Use*` extensions add middleware |
| Tools | `AIFunction`, `AIFunctionFactory.Create` | Description comes from `[Description]` |
| Embeddings | `IEmbeddingGenerator<string, Embedding<float>>` | `GenerateAsync` returns vectors |
| DI | `AddChatClient`, `AddEmbeddingGenerator` | Scoped or singleton per registration |
| Custom middleware | `DelegatingChatClient` | Override only the methods you need |

## Structure

```
src/
└── MyService/
    ├── MyService.Api/
    │   └── Program.cs                 # AddChatClient, options binding
    └── MyService.Ai/
        ├── ChatClientRegistration.cs  # pipeline composition
        ├── Tools/                     # static methods exposed as tools
        ├── Middleware/                # DelegatingChatClient subclasses
        └── Embeddings/
tests/
└── MyService.Ai.Tests/
    └── FakeChatClient.cs              # IChatClient test double
```

## Templates

### Illustrative template, not sample code

Register a provider-neutral pipeline in DI. The provider adapter is the only vendor-specific line.

```csharp
// Illustrative template
builder.Services.AddChatClient(services =>
    CreateProviderChatClient(services)      // your provider adapter, returns IChatClient
        .AsBuilder()
        .UseLogging()
        .UseFunctionInvocation()
        .UseOpenTelemetry(sourceName: "MyService.Ai")
        .Build(services));
```

Make a single request, then stream a second one with the same client:

```csharp
// Illustrative template
public sealed class SupportAnswerService(IChatClient chat)
{
    public async Task<string> AnswerAsync(string question, CancellationToken ct)
    {
        ChatResponse response = await chat.GetResponseAsync(
            [
                new ChatMessage(ChatRole.System, "Answer using only the supplied policy text."),
                new ChatMessage(ChatRole.User, question),
            ],
            new ChatOptions { Temperature = 0.2f, MaxOutputTokens = 400 },
            ct);

        return response.Text;
    }

    public async IAsyncEnumerable<string> StreamAsync(
        string question,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (ChatResponseUpdate update in chat.GetStreamingResponseAsync(question, cancellationToken: ct))
        {
            if (!string.IsNullOrEmpty(update.Text))
            {
                yield return update.Text;
            }
        }
    }
}
```

Expose a method as a tool. The description is what the model reads, so write it for the model:

```csharp
// Illustrative template
using System.ComponentModel;
using Microsoft.Extensions.AI;

// The store is captured in a closure; the model fills only the delegate parameters.
public static class BookingTools
{
    public static AIFunction CreateStatusTool(IBookingReadStore store) =>
        AIFunctionFactory.Create(
            async ([Description("The six-character booking reference.")] string reference,
                   CancellationToken ct) =>
                await store.GetStatusTextAsync(reference, ct),
            name: "get_booking_status",
            description: "Returns the status of a booking by its reference code.");
}

var options = new ChatOptions { Tools = [BookingTools.CreateStatusTool(scopedStore)] };
```

Note: parameters of the delegate become the tool schema the model fills in. Service dependencies must be captured by closure, not declared as parameters. Create tool instances per request when they capture scoped services.

Custom middleware. Override only the call you need:

```csharp
// Illustrative template
public sealed class PromptBudgetChatClient(IChatClient inner, int maxInputChars)
    : DelegatingChatClient(inner)
{
    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        int total = messages.Sum(m => m.Text?.Length ?? 0);
        if (total > maxInputChars)
        {
            throw new InvalidOperationException("Prompt exceeds the configured input budget.");
        }

        return base.GetResponseAsync(messages, options, cancellationToken);
    }
}
```

Embeddings with the same pipeline style:

```csharp
// Illustrative template
IEmbeddingGenerator<string, Embedding<float>> embeddings = services
    .GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();

GeneratedEmbeddings<Embedding<float>> result =
    await embeddings.GenerateAsync(["refund policy", "baggage allowance"], cancellationToken: ct);
ReadOnlyMemory<float> firstVector = result[0].Vector;
```

## Testing

Test business logic against a fake `IChatClient`. It records the prompt and returns a canned reply, so tests stay deterministic and offline:

```csharp
// Illustrative template
public sealed class FakeChatClient(string reply) : IChatClient
{
    public List<IEnumerable<ChatMessage>> Calls { get; } = [];

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        Calls.Add(messages.ToList());
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}
```

Assert on what was sent, not on the model's wording. Add one opt-in test against a real provider, gated by an environment variable, and keep it out of CI.

## Critical Rules

- Depend on `IChatClient` and `IEmbeddingGenerator` in application code, never on a vendor SDK type.
- Compose cross-cutting behavior as middleware, not inside business methods.
- Set `Temperature`, `MaxOutputTokens`, and `ModelId` explicitly for every call path; do not rely on provider defaults.
- Pass `CancellationToken` through every `await`, including streaming.
- Keep secrets (API keys, endpoints) in configuration and user secrets, bound with the options pattern.
- Treat model output as untrusted input. Validate it before it drives a write, a query, or a redirect.
- Enable `UseOpenTelemetry` with an explicit `sourceName`, and keep sensitive content off by default.

## Anti-Patterns to Avoid

❌ WRONG: Calling a vendor SDK directly from a handler
```csharp
// Illustrative template
var client = new OpenAIClient(apiKey);
```

✅ CORRECT: Depend on the abstraction and inject it
```csharp
// Illustrative template
public sealed class Handler(IChatClient chat) { }
```

❌ WRONG: Building a new client per request
```csharp
// Illustrative template
var chat = new ChatClientBuilder(new OpenAIClient(key).GetChatClient("gpt-5").AsIChatClient()).Build();
```

✅ CORRECT: Register once and let DI manage lifetime
```csharp
// Illustrative template
builder.Services.AddChatClient(/* pipeline */);
```

❌ WRONG: Logging full prompts and responses by default
```csharp
// Illustrative template
.UseOpenTelemetry(configure: c => c.EnableSensitiveData = true)
```

✅ CORRECT: Keep sensitive data off in production, opt in for debugging
```csharp
// Illustrative template
.UseOpenTelemetry(sourceName: "MyService.Ai")
```

❌ WRONG: Trusting tool arguments from the model without checks
```csharp
// Illustrative template
[Description("Cancels a booking.")]
public static Task CancelAsync(string reference) => store.CancelAsync(reference);
```

✅ CORRECT: Validate and authorize inside the tool
```csharp
// Illustrative template
[Description("Cancels a booking owned by the current user.")]
public static Task CancelAsync(ICurrentUser user, string reference, CancellationToken ct)
    => user.IsOwnerOf(reference)
        ? store.CancelAsync(reference, ct)
        : throw new UnauthorizedAccessException("Booking is not owned by the current user.");
```

❌ WRONG: Ignoring the cancellation token during streaming
```csharp
// Illustrative template
await foreach (var u in chat.GetStreamingResponseAsync(prompt)) { }
```

✅ CORRECT: Thread the token through
```csharp
// Illustrative template
await foreach (var u in chat.GetStreamingResponseAsync(prompt, cancellationToken: ct)) { }
```

## Agent Gotchas

- `ChatResponse.Text` concatenates text parts; it does not include tool-call content. Read `Messages` when you need the full structure.
- `UseFunctionInvocation` must be in the pipeline for tool calls to run automatically. Without it, the response contains a `FunctionCallContent` and nothing executes.
- Middleware order matters. Put `UseDistributedCache` before expensive layers so cache hits skip the model; put telemetry outermost so it sees every attempt.
- `AIFunctionFactory.Create` reads parameter names and `[Description]` attributes at creation time. Renaming a parameter changes what the model sees.
- Streaming updates may arrive with empty `Text` for tool or metadata updates. Filter before writing to the UI.
- Provider-specific options live in `AdditionalProperties` on `ChatOptions`. Relying on them ties code to one provider.
- Do not share a mutable `ChatOptions` instance across concurrent requests.
- A `DelegatingChatClient` override guards only the methods it overrides. The budget example above does not guard `GetStreamingResponseAsync`; override it too.

## Prerequisites

- .NET 10+ SDK and C# 14+.
- `Microsoft.Extensions.AI` plus one provider adapter package.
- Model endpoint and credentials in configuration; API keys in user secrets or a secret store.
- Optional: `OpenTelemetry.Extensions.Hosting` and an OTLP exporter, as described in [open-telemetry](../../dotnet-api/references/open-telemetry.md).

## Knowledge Sources

- Microsoft Learn, "Microsoft.Extensions.AI libraries": package layout, DI and middleware overview. https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai
- Microsoft Learn, "Use the IChatClient interface": pipelines, `DelegatingChatClient`, telemetry, and tool calling. https://learn.microsoft.com/dotnet/ai/ichatclient
- Microsoft Learn, "Use function calling" quickstart and "Handle invalid tool input". https://learn.microsoft.com/dotnet/ai/quickstarts/use-function-calling
- OpenTelemetry Semantic Conventions for Generative AI. https://opentelemetry.io/docs/specs/semconv/gen-ai/
- Checked on Learn: `AsIChatClient()` on the Azure OpenAI chat client and `ChatResponse.Text` (evaluation tutorial).
- Verified against `Microsoft.Extensions.AI` 10.11.1: `AddChatClient`, `AddEmbeddingGenerator`, `AsBuilder`, `UseLogging`, `UseFunctionInvocation`, `UseDistributedCache`, `UseOpenTelemetry`, `AIFunctionFactory.Create`, and the `DelegatingChatClient` override signatures.
- Package versions and the 11.1.0 latest stable were checked on NuGet on 2026-12-21. Confirm signatures against the version installed in the project.
- Paraphrased guidance from these sources; code is illustrative.

## Related Skills

- [semantic-kernel](semantic-kernel.md): Kernel, plugins, and filters built on the same abstractions.
- [microsoft-agent-framework](microsoft-agent-framework.md): agent orchestration with tools, sessions, and workflows.
- [model-context-protocol](model-context-protocol.md): expose or consume tools over MCP.
- [rag-vector-search](rag-vector-search.md): embeddings and retrieval.
- [ai-evaluation-safety](ai-evaluation-safety.md): measuring quality and safety.
- [logging](../../dotnet-api/references/logging.md) and [open-telemetry](../../dotnet-api/references/open-telemetry.md): logs and traces for model calls.
- [unit-testing](../../dotnet-testing/references/unit-testing.md): testing with fakes.

## References

- [Microsoft.Extensions.AI libraries](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai)
- [Use the IChatClient interface](https://learn.microsoft.com/dotnet/ai/ichatclient)
- [OpenTelemetryChatClient](https://learn.microsoft.com/dotnet/api/microsoft.extensions.ai.opentelemetrychatclient)
