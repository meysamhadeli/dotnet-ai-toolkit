---
type: 'llm'
weight: 2
---

PASS if the answer registers the `DbContext` with `AddDbContextWithWolverineIntegration`, enables `UseEntityFrameworkCoreTransactions`, publishes by returning messages from the handler or via `IMessageBus`/`IDbContextOutbox` (never a broker client directly and never before `SaveChanges`), and enables durable outbox/inbox policies (`UseDurableOutbox`, `UseDurableInbox` or the `OnAll...` policy variants). FAIL if it uses MassTransit `IPublishEndpoint` or `IBus` in Wolverine code, uses a raw `AddDbContext`, or publishes directly to the broker inside the handler.
