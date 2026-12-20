---
type: 'llm'
weight: 2
---

PASS if the answer defines an `[McpServerToolType]` class with `[McpServerTool]` methods for order lookup and refund, registers the server with `AddMcpServer().WithToolsFromAssembly()` using the `ModelContextProtocol` packages, and for a remote host adds `.WithHttpTransport()` and `app.MapMcp()` (ideally with authentication). It should mention testing through a real `McpClient`. FAIL if it exposes plain HTTP JSON endpoints without MCP attributes, hand-writes JSON-RPC, or omits `[McpServerToolType]`.
