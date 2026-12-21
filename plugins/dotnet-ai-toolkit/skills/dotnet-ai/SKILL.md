---
name: dotnet-ai
description: Router for building AI features in modern .NET (10+) and C# 14+. Covers Microsoft.Extensions.AI (IChatClient, embeddings, middleware, tool calling), Microsoft Agent Framework, Semantic Kernel, Model Context Protocol (MCP), RAG with vector stores, and evaluation and safety. Use when adding a chat, agent, tool, retrieval, or LLM quality or security concern to a .NET service.
user-invocable: true
---

# .NET AI

Router for AI topics in .NET. Each row points to a reference with decision guides, templates, anti-patterns, and sources. Start with the abstraction layer, then add orchestration, protocol, retrieval, or evaluation only when the requirement calls for it.

## Routing

| Topic | Reference | Use when |
| --- | --- | --- |
| Provider-neutral chat and embeddings | [microsoft-extensions-ai.md](references/microsoft-extensions-ai.md) | Calling a model through `IChatClient`, adding middleware, DI registration, tool calling with `AIFunctionFactory`, or embeddings |
| Agents and workflows | [microsoft-agent-framework.md](references/microsoft-agent-framework.md) | Building agents with tools, sessions, middleware, approvals, hosting, or multi-agent workflows |
| Kernel, plugins, and filters | [semantic-kernel.md](references/semantic-kernel.md) | Maintaining an existing Semantic Kernel application, or working with kernel plugins, filters, and vector connectors (feature-frozen; Agent Framework is the successor) |
| Tool protocol | [model-context-protocol.md](references/model-context-protocol.md) | Exposing tools as an MCP server, consuming an MCP server from a host, or securing tool exposure |
| Retrieval | [rag-vector-search.md](references/rag-vector-search.md) | Chunking, embedding, upserting, and searching documents with `Microsoft.Extensions.VectorData`, and grounding answers with citations |
| Quality and safety | [ai-evaluation-safety.md](references/ai-evaluation-safety.md) | Scoring responses with `Microsoft.Extensions.AI.Evaluation`, golden datasets, CI gates, prompt injection, and data-leak defenses |

## Choosing a Starting Point

1. Single model call, streaming, or tool calls: start with `microsoft-extensions-ai`.
2. Multi-step agent with state, approvals, or handoffs: add `microsoft-agent-framework`.
3. Existing Semantic Kernel code: use `semantic-kernel`; plan a migration path for new work.
4. Tools needed by several hosts: add `model-context-protocol`.
5. Answers grounded in your own documents: add `rag-vector-search`.
6. Any feature that reaches production: apply `ai-evaluation-safety`.

## Version-Aware Workflow

For version-sensitive work, follow the shared [version-aware workflow](../../version-awareness.md). It covers project version detection, API verification, reference metadata, and the version notes for this skill.

## Related Skills

- [dotnet-api](../dotnet-api/SKILL.md): HTTP endpoints, logging, OpenTelemetry, and authorization used by AI services.
- [dotnet-csharp](../dotnet-csharp/SKILL.md): async, dependency injection, and nullable rules applied to AI code.
- [dotnet-testing](../dotnet-testing/SKILL.md): deterministic test foundations for AI components.
- [dotnet-devops](../dotnet-devops/SKILL.md): containers, configuration, and observability for deployed AI services.

## Scope

In scope: .NET AI libraries and patterns on modern .NET (10+) and C# 14+, including provider-neutral abstractions, agents, protocol tools, retrieval, and evaluation.

Out of scope: model training, fine-tuning, prompt research for specific models, and non-.NET AI stacks.
