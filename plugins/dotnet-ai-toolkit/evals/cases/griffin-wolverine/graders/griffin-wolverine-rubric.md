---
type: 'llm'
weight: 2
---

PASS if the answer calls `AddCustomWolverine` on the builder with the environment, `TransportType.RabbitMq`, a persistence connection name backed by a `ConnectionStrings:wolverine` or `ConnectionStrings:postgres` config key, and every handler assembly (for example `typeof(Program).Assembly` or `typeof(<Root>).Assembly`). It should publish integration events through the Wolverine message bus (or by having the handler return messages / let Griffin's EventDispatcher route domain events to integration events) and rely on the EF transactions and outbox that `AddCustomWolverine` configures. FAIL if it configures Wolverine by hand without `AddCustomWolverine`, omits the handler assembly or connection string, sets only `RabbitMqOptions.ExchangeName` and expects routing changes, or publishes directly to RabbitMQ before saving.
