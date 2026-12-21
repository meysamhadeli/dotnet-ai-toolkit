| Field | Value |
| --- | --- |
| name | model-context-protocol |
| description | Model Context Protocol (MCP) in .NET: build MCP servers with the official C# SDK (tools, prompts, resources, stdio and HTTP transports), consume MCP servers from a client, and govern tool exposure for security. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | ModelContextProtocol (client and server), ModelContextProtocol.AspNetCore (HTTP server), Microsoft.Extensions.AI |
| source | Microsoft Learn: Get started with .NET AI and MCP; Integrate an App Service app as an MCP server; MCP C# SDK repository; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14; ModelContextProtocol SDK (check project version) |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Model Context Protocol (MCP) in .NET

## Overview

MCP is an open protocol that standardizes how AI applications discover and call tools, read resources, and use prompt templates from external servers. A host (an app or agent) runs an MCP client. The client connects to an MCP server over a transport: stdio for local processes, or Streamable HTTP for remote services. The official MCP C# SDK, maintained by Microsoft, Anthropic, and the MCP organization, provides both sides.

Use MCP when a capability should be reusable by several hosts (a Copilot-style assistant, an agent, another service) without each host hand-coding the integration. Use a plain `AIFunction` inside one service when only that service needs the tool.

### Benefits

✅ One tool definition serves many MCP-capable hosts
✅ Tool schemas are generated from C# attributes and parameter types
✅ Client tools convert to `AIFunction`, so they plug into `ChatOptions.Tools`
✅ Stdio for local development, HTTP for deployed servers, same tool code

### Risks

⚠️ A connected server can run code and read data on your behalf. Connect only servers you trust.
⚠️ Tool descriptions are read by the model. A malicious description can steer behavior (tool poisoning).
⚠️ Remote servers need authentication and authorization on every request.

## Decision Guide

| Situation | Choice |
| --- | --- |
| Local tool for a CLI or desktop host | MCP server over stdio |
| Shared tool for many hosts, deployed | MCP server over Streamable HTTP on ASP.NET Core |
| Your agent calls a third-party MCP server | MCP client, convert tools to `AIFunction` |
| Tool used only inside one service | Plain `AIFunction` (see [microsoft-extensions-ai](microsoft-extensions-ai.md)) |
| Expose a read-only data catalog | MCP resources |
| Reusable instruction templates | MCP prompts |

## Quick Reference

| Concern | Type or API | Notes |
| --- | --- | --- |
| Tool type marker | `[McpServerToolType]` | Class containing tools |
| Tool method marker | `[McpServerTool]` | Method becomes a tool |
| Tool description | `[Description]` | Read by the model |
| Server registration | `AddMcpServer()` | Builder for the server |
| Stdio transport | `.WithStdioServerTransport()` | Console host |
| HTTP transport | `.WithHttpTransport()` and `app.MapMcp()` | ASP.NET Core host |
| Session mode | `HttpServerSessionMode.Stateless` | Default and recommended unless the server needs sampling or elicitation |
| Tool discovery | `.WithToolsFromAssembly()` | Scans for attributed types |
| Client | `McpClient.CreateAsync(transport)` | Connects and initializes |
| Client transport | `StdioClientTransport`, `HttpClientTransport` | Choose per deployment |
| List tools | `client.ListToolsAsync()` | Returns `McpClientTool` values, which are `AIFunction` |

## Structure

```
src/
└── Mcp/
    ├── BookingMcpServer/           # ASP.NET Core host, HTTP transport
    │   ├── Program.cs
    │   └── Tools/
    │       └── BookingTools.cs     # [McpServerToolType]
    ├── BookingMcpStdio/            # console host, stdio transport
    └── Host/
        └── AgentToolLoader.cs      # MCP client that feeds ChatOptions.Tools
```

## Templates

### Illustrative template, not sample code

Define a tool type. The attributes tell the SDK what to expose:

```csharp
// Illustrative template
using System.ComponentModel;
using ModelContextProtocol.Server;

[McpServerToolType]
public sealed class BookingTools
{
    [McpServerTool(Name = "get_booking_status"), Description("Returns the status of a booking by reference code.")]
    public static async Task<string> GetBookingStatus(
        IBookingReadStore store,
        [Description("Six-character booking reference.")] string reference,
        CancellationToken ct)
        => await store.GetStatusTextAsync(reference, ct);
}
```

The SDK injects the `IBookingReadStore` parameter from DI when the tool is invoked. Parameters that the model should fill are the ones with a description and a primitive or record type. Keep service parameters out of the model-visible schema by resolving them from DI, as the SDK does for server-side services.

Host it over stdio (console app):

```csharp
// Illustrative template
var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddSingleton<IBookingReadStore, BookingReadStore>();
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();
```

Host it over Streamable HTTP (ASP.NET Core):

```csharp
// Illustrative template
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddScoped<IBookingReadStore, BookingReadStore>();
builder.Services
    .AddMcpServer()
    .WithHttpTransport()
    .WithToolsFromAssembly();

var app = builder.Build();
app.MapMcp("/mcp").RequireAuthorization();
app.Run();
```

Consume a server from a host and pass its tools to a chat client:

```csharp
// Illustrative template
// Inheriting the parent environment leaks secrets to the server; pass only what it needs.
await using var transport = new StdioClientTransport(new StdioClientTransportOptions
{
    Name = "booking",
    Command = "dotnet",
    Arguments = ["run", "--project", "../BookingMcpStdio"],
    InheritEnvironmentVariables = false,
    EnvironmentVariables = new Dictionary<string, string?>
    {
        ["PATH"] = Environment.GetEnvironmentVariable("PATH"),   // add only what the server needs
    },
});

await using McpClient mcp = await McpClient.CreateAsync(transport);
IList<McpClientTool> tools = await mcp.ListToolsAsync();

var options = new ChatOptions { Tools = [.. tools] };
ChatResponse reply = await chat.GetResponseAsync("What is the status of booking ABC123?", options);
```

`McpClientTool` derives from `AIFunction`, so the chat pipeline's `UseFunctionInvocation()` runs it like any other tool.

## Security Controls

Apply these to every MCP server, especially HTTP servers:

- Require authentication on `MapMcp` and authorize each tool. Check the caller's identity inside the tool, not only at the endpoint.
- Scope tools narrowly. Prefer `get_booking_status` over a generic `run_query` tool.
- Validate every argument. Treat model-supplied values as untrusted input.
- Return the minimum data needed. Redact personal data in tool output.
- Require human approval for destructive tools (cancel, refund, delete).
- Pin and review third-party servers. Do not auto-trust a server because its description looks reasonable.
- Log tool name, caller, and outcome with OpenTelemetry, not raw arguments that may contain personal data.

## Testing

- Unit-test tool methods directly. They are ordinary C# methods with injected dependencies.
- Integration-test the server over an in-memory or local transport with a real `McpClient`. Assert the listed tool names and schemas, since the model depends on them.
- Snapshot the tool list (names and descriptions) in a test. Any change should be a reviewed change.

## Critical Rules

- Keep tool names stable. Hosts and prompts refer to them.
- Write `[Description]` text for the model: what the tool does, when to use it, and what it returns.
- Never expose a tool that performs a write without an explicit authorization check.
- Use stdio only for local, single-user hosts. Use authenticated HTTP for shared servers.
- Do not log full tool arguments or results by default.
- Dispose `McpClient` and its transport; wrap them in `await using`.
- Do not inherit the parent environment for third-party stdio servers (`InheritEnvironmentVariables = false`).

## Anti-Patterns to Avoid

❌ WRONG: One generic tool that executes arbitrary SQL
```csharp
// Illustrative template
[McpServerTool] public static Task<string> RunSql(string sql) => db.QueryAsync(sql);
```

✅ CORRECT: Narrow, named operations with validated inputs
```csharp
// Illustrative template
[McpServerTool(Name = "get_booking_status")] public static Task<string> GetStatus(string reference, ...) { }
```

❌ WRONG: Mapping the endpoint without authentication
```csharp
// Illustrative template
app.MapMcp();
```

✅ CORRECT: Require authorization and check ownership in the tool
```csharp
// Illustrative template
app.MapMcp("/mcp").RequireAuthorization("McpAccess");
```

❌ WRONG: Connecting to an unknown server and trusting its tools
```csharp
// Illustrative template
var mcp = await McpClient.CreateAsync(new HttpClientTransport(new() { Endpoint = userSuppliedUrl }));
```

✅ CORRECT: Allowlist endpoints and review the tool list
```csharp
// Illustrative template
if (!allowlist.Contains(endpoint)) throw new InvalidOperationException("Server not approved.");
```

❌ WRONG: Forgetting to dispose the client
```csharp
// Illustrative template
var mcp = await McpClient.CreateAsync(transport);
```

✅ CORRECT: Scope the client lifetime
```csharp
// Illustrative template
await using var mcp = await McpClient.CreateAsync(transport);
```

## Agent Gotchas

- Stdio servers write protocol messages on stdout. Any `Console.WriteLine` or console logging to stdout corrupts the stream; route logs to stderr.
- `WithToolsFromAssembly()` finds only types marked with `[McpServerToolType]`. A tool in an unmarked class is silently not exposed.
- Tool names default from the method name. Set `Name` explicitly so renames do not change the public contract.
- Tool discovery happens at connect time. If a server adds tools while a client is connected, the client sees them only after it re-lists.
- MCP tool results are text or structured content. Return concise strings; large payloads waste context.
- Some MCP-capable hosts (Copilot Studio, IDE assistants) let users toggle tools. Keep descriptions accurate so users can make an informed choice.

## Prerequisites

- .NET 10+ SDK.
- Packages: `ModelContextProtocol` (client and stdio server), `ModelContextProtocol.AspNetCore` (HTTP server). Use one release for both packages. Context7 lists SDK releases through v2.4.0; the pinned version and its preview status are unverified, so check NuGet.
- For deployed servers: ASP.NET Core authentication (see [authentication](../../dotnet-api/references/authentication.md)) and authorization (see [authorization](../../dotnet-api/references/authorization.md)).

## Knowledge Sources

- Microsoft Learn, "Get started with .NET AI and the Model Context Protocol": client and server basics with the MCP C# SDK. https://learn.microsoft.com/dotnet/ai/get-started-mcp
- Microsoft Learn, "Integrate an App Service app as an MCP server for GitHub Copilot Chat (.NET)": HTTP server hosting and tool attributes. https://learn.microsoft.com/azure/app-service/tutorial-ai-model-context-protocol-server-dotnet
- MCP C# SDK repository (Microsoft, Anthropic, MCP organization). https://github.com/modelcontextprotocol/csharp-sdk
- Model Context Protocol specification. https://modelcontextprotocol.io
- MCP C# SDK transport docs (`StdioClientTransportOptions`, environment inheritance; checked): https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/transports/transports.md
- MCP C# SDK getting started (`AddMcpServer`, `WithStdioServerTransport`, `WithToolsFromAssembly`; checked): https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/getting-started.md
- Paraphrased guidance from these sources; code is illustrative.

## Related Skills

- [microsoft-extensions-ai](microsoft-extensions-ai.md): tool calling and the chat pipeline that consumes MCP tools.
- [microsoft-agent-framework](microsoft-agent-framework.md): agents that use MCP tools.
- [semantic-kernel](semantic-kernel.md): plugins that can wrap MCP tools.
- [ai-evaluation-safety](ai-evaluation-safety.md): testing tool selection and prompt-injection resistance.
- [authorization](../../dotnet-api/references/authorization.md): securing HTTP endpoints.

## References

- [Get started with .NET AI and MCP](https://learn.microsoft.com/dotnet/ai/get-started-mcp)
- [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk)
- [Model Context Protocol](https://modelcontextprotocol.io)
