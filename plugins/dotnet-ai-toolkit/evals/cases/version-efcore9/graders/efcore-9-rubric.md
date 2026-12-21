---
type: 'llm'
weight: 3
---

PASS if the answer targets EF Core 9.0.11 and Npgsql 9.0.4, uses an unnamed `HasQueryFilter(e => !e.IsDeleted)` (or equivalent single filter), avoids the EF Core 10 named-filter overload such as `HasQueryFilter("SoftDelete", ...)`, and implements the conditional bulk update with EF Core 9 compatible code (for example separate `ExecuteUpdateAsync` calls, a loaded update, or documented raw SQL) without using the EF Core 10 conditional `ExecuteUpdate` lambda body. It may mention EF Core 10 features only as unavailable on this version. FAIL if it uses the named filter overload or the conditional `ExecuteUpdate` lambda for this project, or upgrades the project to EF Core 10 or 11.
