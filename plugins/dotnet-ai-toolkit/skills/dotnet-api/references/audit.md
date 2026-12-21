| Field | Value |
| --- | --- |
| name | audit |
| description | Durable audit trails for .NET 10+ with EF Core and PostgreSQL: audit record model with actor, tenant, trace correlation and jsonb old/new values, SaveChangesInterceptor capture in the same transaction, soft delete interplay, opt-in attributes, business versus data-change audit, append-only enforcement with roles and triggers, hash-chained seals for tamper evidence, PII redaction, partitioned retention, authorized query API, outbox shipping, the ExecuteUpdate/ExecuteDelete gap, and Testcontainers tests. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.EntityFrameworkCore, Npgsql.EntityFrameworkCore.PostgreSQL, Microsoft.Extensions.Time.Testing, Testcontainers.PostgreSql, Microsoft.AspNetCore.Authorization |
| source | Microsoft Learn - EF Core interceptors, change tracking, ExecuteUpdate/ExecuteDelete; PostgreSQL documentation - privileges, triggers, declarative partitioning; Audit.NET and temporal-table documentation; community write-ups on audit trails and bulk-operation gaps; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Audit

## Overview

An **audit trail** is a durable, queryable record of *who did what, to which thing, and when*, kept so that questions from security, compliance, support, or customers can be answered months later. It is a business fact stored in your own database, written in the **same transaction** as the change it describes.

Two kinds of audit exist and most systems need both:

| Kind | Captures | Example | Source of truth |
| --- | --- | --- | --- |
| **Data-change audit** | Row-level before/after values | `Customer 42: Email changed` | EF Core `ChangeTracker` |
| **Business audit** | A meaningful decision and its reason | `order.cancelled by support, reason: fraud` | Application or domain event |

Data-change audit is automatic and exhaustive but says nothing about intent. Business audit has intent but only exists where code writes it. Use the interceptor for the first and explicit calls (or domain events) for the second.

### Benefits

✅ Answers "who changed this and from what to what" without a developer reading old logs
✅ Written atomically with the change; no audit row without a change, no change without an audit row
✅ Append-only tables plus sealed hashes make tampering difficult and detectable
✅ jsonb values keep the trail flexible across schema changes
✅ Partitioning keeps retention cheap (drop a month, not delete millions of rows)
✅ Trace and correlation IDs link an audit row to its request in your telemetry

### What audit is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Debug output and operational events | Logs are sampled and dropped | [logging](logging.md) |
| Latency and throughput dashboards | Aggregated, not per-row | [open-telemetry](open-telemetry.md) |
| Rebuilding aggregate state | Audit rows are a record, not the source of truth | Event sourcing (see [eventstore](../../dotnet-software-architecture/references/eventstore.md)) |
| Undo and versioned history of every row | Needs full snapshots and restore logic | Temporal tables or a versioning table |
| Authorization decisions | Audit records outcomes, it does not decide them | [authorization](authorization.md) |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Need before/after values for chosen entities | `SaveChangesInterceptor` + `[Audited]` | Same transaction, full control, small code |
| Need to record intent ("cancelled because of fraud") | Explicit `IAuditTrail.Record(...)` or a domain-event handler | The change tracker cannot know the reason |
| Many entity types, little desire to maintain code | Audit.NET (`Audit.EntityFramework.Core`) | Mature configuration and data providers |
| SQL Server and need point-in-time queries | System-versioned temporal tables (`IsTemporal()`) | Built-in history and `AsOf` queries; SQL Server only |
| PostgreSQL and must catch every write, including raw SQL | Database triggers writing to an audit table | Catches writes that bypass EF; needs session variables for the actor |
| Bulk `ExecuteUpdate` / `ExecuteDelete` on audited data | Write a summary audit entry yourself, or avoid bulk | Bulk operations skip the interceptor |
| Multi-tenant system | Stamp `TenantId` on every entry from the resolved tenant | Tenant isolation on reads; Finbuckle.MultiTenant is one way to resolve the tenant |
| Entity uses soft delete | Register the soft-delete interceptor before the audit interceptor | Audit then sees the flag flip, not a physical delete |
| Must prove records were not altered | Append-only role grants + sealed hash chain + external anchor | Prevention plus detection |
| Audit rows must reach a SIEM or another store | Outbox in the same transaction | At-least-once delivery without dual writes |
| Personal data in changed values | Redact, ignore, or encrypt per subject | Erasure and minimisation obligations |

## Quick Reference

| Concern | Type or tool | Notes |
| --- | --- | --- |
| Capture point | `SaveChangesInterceptor.SavingChangesAsync` | Runs before the SQL; added rows join the same unit of work |
| Source of changes | `DbContext.ChangeTracker.Entries()` | Filter on `Added`, `Modified`, `Deleted` |
| Changed properties | `entry.Properties.Where(p => p.IsModified)` | Use `OriginalValue` and `CurrentValue` |
| Time | `TimeProvider.GetUtcNow()` | Never `DateTime.UtcNow`; tests use `FakeTimeProvider` |
| Actor, tenant, correlation | `IAuditContext` | Reads claims and `Activity.Current`; background work sets an ambient actor |
| Opt-in | `[Audited]` on the entity | Opt-out of fields with `[AuditIgnore]`, mask with `[AuditRedact]` |
| Storage | PostgreSQL table with `jsonb` | Range-partitioned by `occurred_at` |
| Append-only | `REVOKE UPDATE, DELETE, TRUNCATE` + triggers | Runtime role is not the table owner |
| Tamper evidence | `audit.seals` hash chain | Sealed in batches by a background sealer |
| Shipping | Outbox row in the same transaction | See [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md) or [masstransit-outbox-messaging](../../dotnet-software-architecture/references/masstransit-outbox-messaging.md) |
| Read access | Minimal API + policies | Keyset pagination, tenant from claims |
| Bulk gap | `ExecuteUpdateAsync`, `ExecuteDeleteAsync` | Bypass the change tracker and interceptors |
| Tests | Testcontainers PostgreSQL, `FakeTimeProvider` | Test privileges with the runtime role, not the owner |

## Structure

```
src/{Service}/
├── Audit/
│   ├── AuditEntry.cs                    # Row model
│   ├── AuditEntryConfiguration.cs       # jsonb columns, schema, indexes
│   ├── Attributes.cs                    # [Audited], [AuditIgnore], [AuditRedact]
│   ├── AuditContext.cs                  # IAuditContext, HttpAuditContext, AuditScope
│   ├── AuditSaveChangesInterceptor.cs   # Capture from the ChangeTracker
│   ├── AuditTrail.cs                    # Explicit business audit
│   ├── Sealing/
│   │   ├── AuditSeal.cs                 # Seal row model
│   │   ├── AuditSealer.cs               # Hash-chain background step
│   │   └── AuditVerifier.cs             # Recompute and compare
│   ├── AuditEndpoints.cs                # Authorized read API
│   └── AuditPolicies.cs                 # Policy names
├── Persistence/
│   └── Migrations/
│       └── 2026xxxx_AuditSchema.cs      # Raw SQL: partitions, roles, triggers
└── appsettings.json
```

## Templates

### Audit record model

Keep the record flat and immutable. Store values as `jsonb` text; everything you filter on is a typed column.

```csharp
namespace Shop.Audit;

public sealed class AuditEntry
{
    public long Id { get; private set; }                       // database sequence, orders the trail
    public Guid EventId { get; init; } = Guid.CreateVersion7(); // client generated, safe for outbox and idempotency
    public DateTimeOffset OccurredAt { get; init; }

    public required string Action { get; init; }               // Created, Updated, Deleted, SoftDeleted, Restored, or a business action
    public required string EntityType { get; init; }
    public required string EntityId { get; init; }

    public string? ActorId { get; init; }                       // subject claim, or "system:{worker}"
    public string? TenantId { get; init; }
    public string? CorrelationId { get; init; }
    public string? TraceId { get; init; }                       // W3C trace ID for pivoting to traces

    public string? OldValues { get; init; }                     // jsonb
    public string? NewValues { get; init; }                     // jsonb
    public string[] ChangedProperties { get; init; } = [];
}
```

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Shop.Audit;

public sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("entries", "audit");
        builder.HasKey(e => e.Id);

        builder.Property(e => e.Id).HasColumnName("id")
            .HasDefaultValueSql("nextval('audit.entries_id_seq')").ValueGeneratedOnAdd();
        builder.Property(e => e.EventId).HasColumnName("event_id");
        builder.Property(e => e.OccurredAt).HasColumnName("occurred_at");
        builder.Property(e => e.Action).HasColumnName("action");
        builder.Property(e => e.EntityType).HasColumnName("entity_type");
        builder.Property(e => e.EntityId).HasColumnName("entity_id");
        builder.Property(e => e.ActorId).HasColumnName("actor_id");
        builder.Property(e => e.TenantId).HasColumnName("tenant_id");
        builder.Property(e => e.CorrelationId).HasColumnName("correlation_id");
        builder.Property(e => e.TraceId).HasColumnName("trace_id");
        builder.Property(e => e.OldValues).HasColumnName("old_values").HasColumnType("jsonb");
        builder.Property(e => e.NewValues).HasColumnName("new_values").HasColumnType("jsonb");
        builder.Property(e => e.ChangedProperties).HasColumnName("changed_properties");
    }
}
```

The table is created with raw SQL (partitioning is not modelled by EF). The database primary key is `(id, occurred_at)` because a partitioned table's key must contain the partition column; EF only needs `Id`. A `jsonb` string property needs no extra Npgsql configuration. See [ef-core-postgres](ef-core-postgres.md) for context setup and migrations.

### Opt-in attributes

Opt-in is the safer default: an entity is audited only when you decided it should be. Opt-out (audit everything unless ignored) records tables you forgot about, including join tables and tokens.

```csharp
namespace Shop.Audit;

[AttributeUsage(AttributeTargets.Class)]
public sealed class AuditedAttribute : Attribute;

// Not recorded at all (password hashes, tokens, large blobs, noisy timestamps).
[AttributeUsage(AttributeTargets.Property)]
public sealed class AuditIgnoreAttribute : Attribute;

// Recorded as "changed" but the value is replaced with a marker.
[AttributeUsage(AttributeTargets.Property)]
public sealed class AuditRedactAttribute : Attribute;
```

```csharp
[Audited]
public sealed class Customer : ISoftDeletable
{
    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public required string Name { get; set; }

    [AuditRedact] public required string Email { get; set; }
    [AuditRedact] public string? PhoneNumber { get; set; }
    [AuditIgnore] public string PasswordHash { get; set; } = "";

    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}
```

Reflection results are cached per CLR type so the interceptor does no reflection per row:

```csharp
using System.Collections.Concurrent;
using System.Reflection;

namespace Shop.Audit;

internal sealed record AuditTypeInfo(bool Audited, HashSet<string> Ignored, HashSet<string> Redacted);

internal static class AuditMetadata
{
    private static readonly ConcurrentDictionary<Type, AuditTypeInfo> Cache = new();

    // Concurrency tokens and bookkeeping columns carry no business meaning.
    private static readonly string[] AlwaysIgnored = ["xmin", "RowVersion"];

    public static AuditTypeInfo For(Type type) => Cache.GetOrAdd(type, static t =>
    {
        var audited = t.IsDefined(typeof(AuditedAttribute), inherit: true);
        var props = t.GetProperties(BindingFlags.Instance | BindingFlags.Public);

        return new AuditTypeInfo(
            audited,
            [.. props.Where(p => p.IsDefined(typeof(AuditIgnoreAttribute))).Select(p => p.Name), .. AlwaysIgnored],
            [.. props.Where(p => p.IsDefined(typeof(AuditRedactAttribute))).Select(p => p.Name)]);
    });
}
```

### Audit context: actor, tenant, correlation

The interceptor needs *who* and *which request*. Read them from ambient sources so a **singleton** interceptor stays safe (a scoped interceptor captured by a pooled `DbContext` would reuse the first request's user).

```csharp
using System.Diagnostics;
using System.Security.Claims;

namespace Shop.Audit;

public sealed record AuditActor(string? ActorId, string? TenantId, string? CorrelationId, string? TraceId);

public interface IAuditContext
{
    AuditActor Current { get; }
}

// Background services and consumers set the actor explicitly.
public static class AuditScope
{
    private static readonly AsyncLocal<AuditActor?> Ambient = new();

    public static AuditActor? Current => Ambient.Value;

    public static IDisposable Begin(string actorId, string? tenantId = null)
    {
        var previous = Ambient.Value;
        Ambient.Value = new AuditActor(actorId, tenantId, Activity.Current?.TraceId.ToString(), Activity.Current?.TraceId.ToString());
        return new Restore(previous);
    }

    private sealed class Restore(AuditActor? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }
}

public sealed class HttpAuditContext(IHttpContextAccessor accessor) : IAuditContext
{
    public AuditActor Current
    {
        get
        {
            if (AuditScope.Current is { } ambient) return ambient;

            var http = accessor.HttpContext;
            var user = http?.User;
            var traceId = Activity.Current?.TraceId.ToString();

            return new AuditActor(
                ActorId: user?.FindFirstValue("sub") ?? user?.FindFirstValue(ClaimTypes.NameIdentifier),
                TenantId: user?.FindFirstValue("tenant_id"),
                CorrelationId: http?.Request.Headers["X-Correlation-Id"].FirstOrDefault() ?? traceId,
                TraceId: traceId);
        }
    }
}
```

Decide what happens when no actor is known. For user-facing write paths, an unknown actor is a bug: fail closed (throw) or record `"anonymous"` and alert on it. For migrations and seeds, wrap the work in `AuditScope.Begin("system:migration")`. See [authentication](authentication.md) for claims and [authorization](authorization.md) for permission design.

### The `SaveChangesInterceptor`

The interceptor runs inside `SaveChanges`, snapshots the tracked changes, and **adds audit rows to the same context**. EF then writes business rows and audit rows in one transaction.

```csharp
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Shop.Audit;

public sealed class AuditSaveChangesInterceptor(IAuditContext auditContext, TimeProvider timeProvider)
    : SaveChangesInterceptor
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } context) AddAuditEntries(context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context) AddAuditEntries(context);
        return ValueTask.FromResult(result);
    }

    private void AddAuditEntries(DbContext context)
    {
        var now = timeProvider.GetUtcNow();
        var actor = auditContext.Current;

        // Materialize first: adding AuditEntry rows changes the tracker while we enumerate it.
        var candidates = context.ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(e => e.Entity is not AuditEntry && AuditMetadata.For(e.Metadata.ClrType).Audited)
            .ToList();

        foreach (var entry in candidates)
        {
            var info = AuditMetadata.For(entry.Metadata.ClrType);
            if (Describe(entry, info) is not { } change) continue;

            context.Set<AuditEntry>().Add(new AuditEntry
            {
                OccurredAt = now,
                Action = change.Action,
                EntityType = entry.Metadata.ClrType.Name,
                EntityId = KeyOf(entry),
                ActorId = actor.ActorId,
                TenantId = actor.TenantId,
                CorrelationId = actor.CorrelationId,
                TraceId = actor.TraceId,
                OldValues = change.Old is null ? null : JsonSerializer.Serialize(change.Old, Json),
                NewValues = change.New is null ? null : JsonSerializer.Serialize(change.New, Json),
                ChangedProperties = [.. change.Changed]
            });
        }
    }

    private sealed record Change(
        string Action, Dictionary<string, object?>? Old, Dictionary<string, object?>? New, List<string> Changed);

    private static Change? Describe(EntityEntry entry, AuditTypeInfo info)
    {
        static object? Mask(AuditTypeInfo info, string name, object? value) =>
            info.Redacted.Contains(name) ? "[redacted]" : value;

        switch (entry.State)
        {
            case EntityState.Added:
            {
                var values = entry.Properties
                    .Where(p => !info.Ignored.Contains(p.Metadata.Name) && !p.Metadata.IsShadowProperty())
                    .ToDictionary(p => p.Metadata.Name, p => Mask(info, p.Metadata.Name, p.CurrentValue));
                return new Change("Created", null, values, [.. values.Keys]);
            }

            case EntityState.Deleted:
            {
                var values = entry.Properties
                    .Where(p => !info.Ignored.Contains(p.Metadata.Name) && !p.Metadata.IsShadowProperty())
                    .ToDictionary(p => p.Metadata.Name, p => Mask(info, p.Metadata.Name, p.OriginalValue));
                return new Change("Deleted", values, null, [.. values.Keys]);
            }

            default: // Modified
            {
                var changed = entry.Properties
                    .Where(p => p.IsModified
                        && !info.Ignored.Contains(p.Metadata.Name)
                        && !p.Metadata.IsShadowProperty()
                        && !Equals(p.OriginalValue, p.CurrentValue))
                    .ToList();

                if (changed.Count == 0) return null;   // only ignored columns changed

                var action = "Updated";
                if (entry.Entity is ISoftDeletable && changed.Any(p => p.Metadata.Name == nameof(ISoftDeletable.IsDeleted)))
                    action = (bool)entry.Property(nameof(ISoftDeletable.IsDeleted)).CurrentValue! ? "SoftDeleted" : "Restored";

                return new Change(
                    action,
                    changed.ToDictionary(p => p.Metadata.Name, p => Mask(info, p.Metadata.Name, p.OriginalValue)),
                    changed.ToDictionary(p => p.Metadata.Name, p => Mask(info, p.Metadata.Name, p.CurrentValue)),
                    [.. changed.Select(p => p.Metadata.Name)]);
            }
        }
    }

    private static string KeyOf(EntityEntry entry) =>
        string.Join(',', entry.Metadata.FindPrimaryKey()!.Properties
            .Select(p => Convert.ToString(entry.Property(p.Name).CurrentValue, System.Globalization.CultureInfo.InvariantCulture)));
}
```

Registration (singleton interceptor, order matters):

```csharp
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IAuditContext, HttpAuditContext>();
builder.Services.AddSingleton<SoftDeleteInterceptor>();
builder.Services.AddSingleton<AuditSaveChangesInterceptor>();

builder.Services.AddDbContext<ShopDbContext>((sp, options) => options
    .UseNpgsql(builder.Configuration.GetConnectionString("Shop"))
    .AddInterceptors(
        sp.GetRequiredService<SoftDeleteInterceptor>(),         // converts Delete into an update first
        sp.GetRequiredService<AuditSaveChangesInterceptor>())); // then audit sees the final state
```

```csharp
// ShopDbContext.OnModelCreating
modelBuilder.ApplyConfiguration(new AuditEntryConfiguration());
```

Details that cause bugs:

- **Same transaction**: because the audit rows are added to the same `DbContext`, one `SaveChanges` call writes everything atomically. Do not save audit rows with a second context or after commit.
- **Generated keys**: a database-generated key of an `Added` entity does not exist yet inside `SavingChanges`. Use client-generated keys (`Guid.CreateVersion7()`), as the model above does. If you must use an identity column, open an explicit transaction and write the "Created" entry in a second `SaveChanges` after the first, inside that transaction.
- **Order of interceptors**: they run in registration order (verify on upgrade). Register the soft-delete interceptor first so the audit interceptor sees `Modified` with `IsDeleted` flipped instead of `Deleted`.
- **Owned types and join entities** appear as separate entries. Either mark only the owner `[Audited]` and read owned properties through the owner, or audit the owned type explicitly.
- **Pooled contexts**: with `AddDbContextPool`, options (and interceptors) are shared across scopes. That is why the interceptor above is a singleton that reads ambient context.
- **Nothing to audit**: return no row when only ignored or unchanged properties differ; otherwise every no-op save writes noise.

### Soft delete interplay

```csharp
public interface ISoftDeletable
{
    bool IsDeleted { get; set; }
    DateTimeOffset? DeletedAt { get; set; }
}

public sealed class SoftDeleteInterceptor(TimeProvider timeProvider) : SaveChangesInterceptor
{
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is null) return ValueTask.FromResult(result);

        foreach (var entry in eventData.Context.ChangeTracker.Entries<ISoftDeletable>()
                     .Where(e => e.State == EntityState.Deleted).ToList())
        {
            entry.State = EntityState.Modified;
            entry.Entity.IsDeleted = true;
            entry.Entity.DeletedAt = timeProvider.GetUtcNow();
        }

        return ValueTask.FromResult(result);
    }
}
```

With this order the audit row says `SoftDeleted`, lists `IsDeleted` and `DeletedAt` as changed, and still carries the actor. A global query filter hides deleted rows from normal reads; the audit trail is how you see them afterwards. Hard deletes (retention, erasure) are audited as `Deleted` and should be rare and privileged.

### Business audit

Data-change audit tells you *what*. Record *why* where the decision is made.

```csharp
public interface IAuditTrail
{
    void Record(string action, string entityType, string entityId, object? details = null);
}

public sealed class AuditTrail(ShopDbContext db, IAuditContext auditContext, TimeProvider timeProvider) : IAuditTrail
{
    public void Record(string action, string entityType, string entityId, object? details = null)
    {
        var actor = auditContext.Current;
        db.Set<AuditEntry>().Add(new AuditEntry
        {
            OccurredAt = timeProvider.GetUtcNow(),
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            ActorId = actor.ActorId,
            TenantId = actor.TenantId,
            CorrelationId = actor.CorrelationId,
            TraceId = actor.TraceId,
            NewValues = details is null ? null : System.Text.Json.JsonSerializer.Serialize(details)
        });
    }
}
```

`Record` only adds a row to the tracker; the caller's single `SaveChanges` commits it with the business change:

```csharp
public async Task<Result> Handle(CancelOrder command, CancellationToken ct)
{
    var order = await db.Orders.FindAsync([command.OrderId], ct);
    if (order is null) return Result.NotFound();

    order.Cancel(command.Reason);
    audit.Record("order.cancelled", nameof(Order), order.Id.ToString(), new { command.Reason, command.RequestedBy });

    await db.SaveChangesAsync(ct);   // order update, data-change audit, and business audit commit together
    return Result.Ok();
}
```

**Domain-event variant**: aggregates raise `OrderCancelled`; a handler that runs *before* commit (in the same unit of work) calls `Record`. This keeps audit calls out of every handler and ties the audit action to the domain language. See [ddd](../../dotnet-software-architecture/references/ddd.md) for event dispatch and [repository](../../dotnet-software-architecture/references/repository.md) for where `SaveChanges` belongs. Events dispatched *after* commit cannot join the transaction; do not audit there.

Name business actions as `{entity}.{past-tense-verb}` (`order.cancelled`, `refund.approved`, `role.granted`) so queries stay predictable.

### The `ExecuteUpdate` and `ExecuteDelete` gap

`ExecuteUpdateAsync` and `ExecuteDeleteAsync` translate straight to a single SQL statement. They never touch the change tracker, so **no interceptor runs and no audit row is written**. They also ignore soft-delete interceptors and in-memory tracked instances become stale.

```csharp
// No audit entry is created for any of these rows.
await db.Customers.Where(c => c.Region == "EU").ExecuteUpdateAsync(
    s => s.SetProperty(c => c.Segment, "legacy"), ct);
```

Choose one rule and enforce it in review:

1. **Do not use bulk operations on `[Audited]` entities.** Load, mutate, `SaveChanges`. Slower but audited.
2. **Use bulk operations plus an explicit summary audit entry in the same transaction:**

```csharp
public async Task<int> ReassignSegmentAsync(string region, string segment, CancellationToken ct)
{
    await using var tx = await db.Database.BeginTransactionAsync(ct);

    var affected = await db.Customers
        .Where(c => c.Region == region)
        .ExecuteUpdateAsync(s => s.SetProperty(c => c.Segment, segment), ct);

    audit.Record("customer.segment.bulk_reassigned", nameof(Customer), $"region:{region}",
        new { region, segment, affected });
    await db.SaveChangesAsync(ct);   // writes the summary row

    await tx.CommitAsync(ct);
    return affected;
}
```

3. **Database triggers** for tables where nothing may escape (see the comparison below).

Also remember: raw SQL (`ExecuteSql`), migrations, and manual database edits bypass the interceptor too. The summary entry above records the criteria and count, not every row; that is a deliberate trade-off.

### Append-only enforcement in PostgreSQL

Application code should be unable to alter history, even through a bug or a compromised credential. Enforce this in the database.

```sql
CREATE SCHEMA IF NOT EXISTS audit;
CREATE SEQUENCE IF NOT EXISTS audit.entries_id_seq;

CREATE TABLE audit.entries (
    id                 bigint      NOT NULL DEFAULT nextval('audit.entries_id_seq'),
    event_id           uuid        NOT NULL,
    occurred_at        timestamptz NOT NULL,
    action             text        NOT NULL,
    entity_type        text        NOT NULL,
    entity_id          text        NOT NULL,
    actor_id           text,
    tenant_id          text,
    correlation_id     text,
    trace_id           text,
    old_values         jsonb,
    new_values         jsonb,
    changed_properties text[]      NOT NULL DEFAULT '{}',
    PRIMARY KEY (id, occurred_at)
) PARTITION BY RANGE (occurred_at);

CREATE INDEX ix_entries_entity   ON audit.entries (entity_type, entity_id, occurred_at DESC);
CREATE INDEX ix_entries_actor    ON audit.entries (actor_id, occurred_at DESC);
CREATE INDEX ix_entries_tenant   ON audit.entries (tenant_id, occurred_at DESC);
CREATE INDEX ix_entries_occurred ON audit.entries USING brin (occurred_at);

CREATE TABLE audit.entries_default PARTITION OF audit.entries DEFAULT;

-- Reject mutation even from a role that somehow holds the privilege.
CREATE OR REPLACE FUNCTION audit.forbid_mutation() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'audit tables are append-only (% on %.%)', TG_OP, TG_TABLE_SCHEMA, TG_TABLE_NAME
        USING ERRCODE = 'insufficient_privilege';
END $$;

CREATE TRIGGER entries_no_update_delete
    BEFORE UPDATE OR DELETE ON audit.entries
    FOR EACH ROW EXECUTE FUNCTION audit.forbid_mutation();

CREATE TRIGGER entries_no_truncate
    BEFORE TRUNCATE ON audit.entries
    FOR EACH STATEMENT EXECUTE FUNCTION audit.forbid_mutation();
```

Privileges: the **runtime role** is not the owner of the tables (a table owner can grant itself anything). Migrations run as a separate owner role.

```sql
-- Run as the migration/owner role.
REVOKE ALL ON SCHEMA audit FROM PUBLIC;
GRANT USAGE ON SCHEMA audit TO app_runtime;

GRANT INSERT, SELECT ON audit.entries TO app_runtime;   -- SELECT is needed for INSERT ... RETURNING
GRANT USAGE ON SEQUENCE audit.entries_id_seq TO app_runtime;
REVOKE UPDATE, DELETE, TRUNCATE ON audit.entries FROM app_runtime;

-- Separate low-privilege role for the read API.
GRANT USAGE ON SCHEMA audit TO audit_reader;
GRANT SELECT ON audit.entries TO audit_reader;
```

Notes:

- Row triggers on partitioned tables require PostgreSQL 13 or later; they apply to partitions. Verify on your version.
- Triggers do not stop `DROP TABLE` or `DETACH PARTITION`; those need ownership. That is how retention removes old months, from a different role (see retention).
- A superuser or table owner can still change data. Treat prevention as one layer and add detection (sealing) with an external anchor.

### Tamper evidence with sealed hash chains

Hashing every row at insert time creates a write bottleneck (each hash depends on the previous row) and breaks with `jsonb`, because PostgreSQL normalizes key order and whitespace. Instead, a **sealer** hashes batches of already stored rows and appends the result to an append-only `audit.seals` table, chaining each seal to the previous one.

```sql
CREATE TABLE audit.seals (
    id            bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    from_id       bigint      NOT NULL,
    to_id         bigint      NOT NULL,
    row_count     integer     NOT NULL,
    previous_hash bytea       NOT NULL,
    hash          bytea       NOT NULL,
    sealed_at     timestamptz NOT NULL
);

CREATE TRIGGER seals_no_update_delete
    BEFORE UPDATE OR DELETE ON audit.seals
    FOR EACH ROW EXECUTE FUNCTION audit.forbid_mutation();

GRANT INSERT, SELECT ON audit.seals TO audit_sealer;
GRANT SELECT ON audit.entries TO audit_sealer;
```

The sealer reads rows back from the database as text so the hash covers the *stored* representation:

```csharp
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Shop.Audit.Sealing;

public sealed class AuditSeal
{
    public long Id { get; private set; }
    public long FromId { get; init; }
    public long ToId { get; init; }
    public int RowCount { get; init; }
    public required byte[] PreviousHash { get; init; }
    public required byte[] Hash { get; init; }
    public DateTimeOffset SealedAt { get; init; }
}

public sealed record SealRow(
    long Id, Guid EventId, DateTimeOffset OccurredAt, string Action, string EntityType, string EntityId,
    string? ActorId, string? TenantId, string? OldValues, string? NewValues)
{
    public string Canonical() => string.Join('\u001f', new[]
    {
        Id.ToString(CultureInfo.InvariantCulture), EventId.ToString("N"),
        OccurredAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        Action, EntityType, EntityId, ActorId ?? "", TenantId ?? "", OldValues ?? "", NewValues ?? ""
    }) + '\u001e';
}

public static class SealHasher
{
    public static byte[] Compute(byte[] previousHash, IReadOnlyList<SealRow> rows)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(previousHash);
        foreach (var row in rows) sha.AppendData(Encoding.UTF8.GetBytes(row.Canonical()));
        return sha.GetHashAndReset();
    }
}

public sealed class AuditSealer(AuditSealDbContext db, TimeProvider timeProvider)
{
    private const long AdvisoryLockKey = 7_042_001;
    private static readonly byte[] Genesis = new byte[32];

    public async Task<int> SealAsync(TimeSpan grace, int batchSize, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdvisoryLockKey})", ct);   // one sealer at a time

        var last = await db.Seals.OrderByDescending(s => s.Id).FirstOrDefaultAsync(ct);
        var after = last?.ToId ?? 0;

        var fetched = await db.Database.SqlQuery<SealRow>($"""
            SELECT id AS "Id", event_id AS "EventId", occurred_at AS "OccurredAt", action AS "Action",
                   entity_type AS "EntityType", entity_id AS "EntityId", actor_id AS "ActorId",
                   tenant_id AS "TenantId", old_values::text AS "OldValues", new_values::text AS "NewValues"
            FROM audit.entries
            WHERE id > {after}
            ORDER BY id
            LIMIT {batchSize}
            """).ToListAsync(ct);

        // Stop at the first row inside the grace window: a lower id may still be committing.
        var cutoff = timeProvider.GetUtcNow() - grace;
        var rows = fetched.TakeWhile(r => r.OccurredAt <= cutoff).ToList();
        if (rows.Count == 0) return 0;

        var previous = last?.Hash ?? Genesis;
        db.Seals.Add(new AuditSeal
        {
            FromId = rows[0].Id,
            ToId = rows[^1].Id,
            RowCount = rows.Count,
            PreviousHash = previous,
            Hash = SealHasher.Compute(previous, rows),
            SealedAt = timeProvider.GetUtcNow()
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return rows.Count;
    }
}
```

The verifier recomputes every seal in order, checking the link to the previous hash, the row count, and the hash:

```csharp
public sealed class AuditVerifier(AuditSealDbContext db)
{
    public async Task<(bool Valid, long? FailedSealId)> VerifyAsync(CancellationToken ct)
    {
        var previous = new byte[32];

        await foreach (var seal in db.Seals.AsNoTracking().OrderBy(s => s.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (!seal.PreviousHash.AsSpan().SequenceEqual(previous)) return (false, seal.Id);

            var rows = await db.Database.SqlQuery<SealRow>($"""
                SELECT id AS "Id", event_id AS "EventId", occurred_at AS "OccurredAt", action AS "Action",
                       entity_type AS "EntityType", entity_id AS "EntityId", actor_id AS "ActorId",
                       tenant_id AS "TenantId", old_values::text AS "OldValues", new_values::text AS "NewValues"
                FROM audit.entries
                WHERE id BETWEEN {seal.FromId} AND {seal.ToId}
                ORDER BY id
                """).ToListAsync(ct);

            if (rows.Count != seal.RowCount) return (false, seal.Id);   // deleted or inserted rows
            if (!SealHasher.Compute(seal.PreviousHash, rows).AsSpan().SequenceEqual(seal.Hash)) return (false, seal.Id);

            previous = seal.Hash;
        }

        return (true, null);
    }
}
```

Run the sealer from a `BackgroundService` on a timer (for example every minute with a grace window longer than your longest transaction). A hash chain proves *internal consistency* only. An attacker with full database control can rebuild the chain, so **anchor** each new seal hash outside the database (object storage with retention lock, a ledger service, or a separate log shipped through the outbox). Retention that drops old partitions must archive the sealed range first, otherwise verification of old seals fails by design; record the retention boundary in a seal of its own.

### PII minimisation and redaction

Audit data lives for years, so it must not become a second copy of your personal data.

| Rule | How |
| --- | --- |
| Do not record secrets | `[AuditIgnore]` on password hashes, tokens, keys, card data |
| Record that a sensitive field changed, not its value | `[AuditRedact]` stores a marker; `ChangedProperties` still lists the name |
| Record only changed properties on update | The interceptor already does this; avoid full-row snapshots |
| Prefer IDs to descriptions | `CustomerId` instead of name and address |
| Keep free text out | Business `details` should be structured, not pasted request bodies |
| Support erasure without breaking immutability | Store personal values encrypted with a per-subject key and delete the key (crypto-shredding), or store only references |
| Separate access | `audit:read-values` permission decides who sees old/new values (see the API below) |

Retention limits belong to policy, not code defaults: record what law or contract requires, and write the number down next to the partition job.

### Outbox: ship audit events to external stores

To forward audit records to a SIEM, a data lake, or another service, write an outbox row in the same transaction. Delivery is at least once and consumers deduplicate on `EventId`.

```csharp
public sealed record AuditRecorded(
    Guid EventId, DateTimeOffset OccurredAt, string Action, string EntityType, string EntityId,
    string? ActorId, string? TenantId, string? TraceId);

// Inside AddAuditEntries, after adding the AuditEntry:
context.Set<OutboxMessage>().Add(OutboxMessage.Create(
    type: "audit.recorded",
    payload: JsonSerializer.Serialize(new AuditRecorded(
        auditEntry.EventId, auditEntry.OccurredAt, auditEntry.Action, auditEntry.EntityType,
        auditEntry.EntityId, auditEntry.ActorId, auditEntry.TenantId, auditEntry.TraceId))));
```

Ship identifiers and metadata, not full old/new values, unless the destination has equal protection. Outbox patterns, relay, and idempotent consumers are covered in [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md) and [masstransit-outbox-messaging](../../dotnet-software-architecture/references/masstransit-outbox-messaging.md); broader messaging context is in [event-driven-architecture](../../dotnet-software-architecture/references/event-driven-architecture.md).

### Retention and partitioning

Range partitioning by month turns retention into a metadata operation and keeps indexes small.

```sql
-- Create partitions ahead of time (scheduled job or pg_partman).
CREATE TABLE audit.entries_2026_07 PARTITION OF audit.entries
    FOR VALUES FROM ('2026-07-01') TO ('2026-08-01');

-- Retention, run by a privileged retention role, outside a transaction block:
ALTER TABLE audit.entries DETACH PARTITION audit.entries_2019_07 CONCURRENTLY;
-- Export or archive the detached table (compressed, encrypted, retention-locked), then:
DROP TABLE audit.entries_2019_07;
```

- The runtime role never owns partitions and cannot drop them; a scheduled job with a separate credential does.
- A default partition catches rows outside the created ranges. Alert when it receives rows, because it means the creation job is behind.
- Index for how the trail is read: `(entity_type, entity_id, occurred_at DESC)` for "history of this entity", `(actor_id, occurred_at DESC)` for "what did this person do". A BRIN index on `occurred_at` is tiny and helps time-range scans.
- Avoid a GIN index on `old_values`/`new_values` unless you really query inside them; it makes every insert slower and bigger.
- Index changes on a partitioned parent propagate to partitions; create them in a migration, not by hand.

### Reading the trail through an API

The audit API is read-only, authorized, tenant-scoped from claims, and paginated by key.

```csharp
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Shop.Audit;

public static class AuditPolicies
{
    public const string Read = "audit:read";
    public const string ReadValues = "audit:read-values";
}

public static class AuditEndpoints
{
    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/v1/audit")
            .RequireAuthorization(AuditPolicies.Read)
            .WithTags("Audit")
            .MapGet("/", SearchAsync);

        return app;
    }

    public sealed record AuditQuery(
        string? EntityType, string? EntityId, string? ActorId,
        DateTimeOffset? From, DateTimeOffset? To, long? Before, int? Limit);

    public sealed record AuditItem(
        long Id, DateTimeOffset OccurredAt, string Action, string EntityType, string EntityId,
        string? ActorId, string? TraceId, string[] ChangedProperties, string? OldValues, string? NewValues);

    public sealed record AuditPage(IReadOnlyList<AuditItem> Items, long? NextBefore);

    private static async Task<Results<Ok<AuditPage>, ValidationProblem>> SearchAsync(
        [AsParameters] AuditQuery q,
        ClaimsPrincipal user,
        IAuthorizationService authorization,
        AuditReadDbContext db,
        CancellationToken ct)
    {
        if (q.From is { } from && q.To is { } to && from > to)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["from"] = ["From must not be after To."] });

        var limit = Math.Clamp(q.Limit ?? 50, 1, 200);
        var tenantId = user.FindFirstValue("tenant_id");   // never from the query string
        var includeValues = (await authorization.AuthorizeAsync(user, AuditPolicies.ReadValues)).Succeeded;

        var query = db.Entries.AsNoTracking().Where(e => e.TenantId == tenantId);
        if (q.EntityType is not null) query = query.Where(e => e.EntityType == q.EntityType);
        if (q.EntityId is not null)   query = query.Where(e => e.EntityId == q.EntityId);
        if (q.ActorId is not null)    query = query.Where(e => e.ActorId == q.ActorId);
        if (q.From is { } f)          query = query.Where(e => e.OccurredAt >= f);
        if (q.To is { } t)            query = query.Where(e => e.OccurredAt <= t);
        if (q.Before is { } before)   query = query.Where(e => e.Id < before);   // keyset pagination

        var rows = await query.OrderByDescending(e => e.Id).Take(limit + 1).ToListAsync(ct);

        var items = rows.Take(limit).Select(e => new AuditItem(
            e.Id, e.OccurredAt, e.Action, e.EntityType, e.EntityId, e.ActorId, e.TraceId, e.ChangedProperties,
            includeValues ? e.OldValues : null, includeValues ? e.NewValues : null)).ToList();

        return TypedResults.Ok(new AuditPage(items, rows.Count > limit ? items[^1].Id : null));
    }
}
```

```csharp
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AuditPolicies.Read, p => p.RequireAuthenticatedUser().RequireClaim("permission", "audit:read"))
    .AddPolicy(AuditPolicies.ReadValues, p => p.RequireAuthenticatedUser().RequireClaim("permission", "audit:read-values"));

// Separate context on the read-only role; entries mapped without change tracking.
builder.Services.AddDbContext<AuditReadDbContext>(o => o
    .UseNpgsql(builder.Configuration.GetConnectionString("AuditReader"))
    .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));
```

- Offer no `PUT`, `PATCH`, or `DELETE` for audit resources.
- Always filter by the caller's tenant from claims, not from parameters.
- Never return a wider scope than the policy allows: values are an extra permission above existence.
- Reading the audit trail is sensitive. Log or audit who queried which subject (write it with a different mechanism than the trail they are reading, or accept a second-level "audit of audit").
- Return `ProblemDetails` for errors; see [problem-details](problem-details.md).

### Options compared

| Option | Strengths | Limits | Fit |
| --- | --- | --- | --- |
| Custom `SaveChangesInterceptor` (this file) | Same transaction, small, you control the shape and redaction | Misses bulk and raw SQL; you maintain it | Default for most .NET services |
| **Audit.NET** (`Audit.EntityFramework.Core`) | Mature, many data providers, configurable, supports other targets (HTTP, MVC) | More configuration surface; still bound by EF bypass cases | Many entity types, broader audit scope |
| **Temporal tables** (`IsTemporal()`) | Engine-managed history, `AsOf` queries | SQL Server only; stores snapshots, not actor or intent | SQL Server with time-travel needs |
| **PostgreSQL triggers** (`to_jsonb(OLD/NEW)`) | Catches everything including bulk and manual SQL | Actor must be passed via session variables (`set_config('app.actor', ..., true)`) inside each transaction; logic lives in SQL | Compliance-critical tables |
| **Event sourcing** | The log *is* the state | A different architecture, not an add-on | Systems already event-sourced |
| **Finbuckle.MultiTenant** | Resolves the current tenant and isolates data per tenant | Not an audit tool; supplies `TenantId` to stamp on entries | Multi-tenant services |

Trigger-based capture and the interceptor can coexist: the interceptor records actor and reason, triggers act as the catch-all safety net for sensitive tables.

## Testing

Test with a real PostgreSQL via Testcontainers. In-memory providers do not enforce privileges, triggers, jsonb, or partitions, so they would pass tests that fail in production. Run migrations as the owner role and the tests as the **runtime** role.

```csharp
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

public sealed class AuditPostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();
    private readonly string _runtimePassword = Guid.NewGuid().ToString("N");   // test-only credential

    public string OwnerConnectionString => _container.GetConnectionString();
    public string RuntimeConnectionString => new NpgsqlConnectionStringBuilder(OwnerConnectionString)
        { Username = "app_runtime", Password = _runtimePassword }.ConnectionString;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using var owner = new ShopDbContext(Options(OwnerConnectionString));
        await owner.Database.MigrateAsync();   // applies the audit schema SQL too

        await using var conn = new NpgsqlConnection(OwnerConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"""
            CREATE ROLE app_runtime LOGIN PASSWORD '{_runtimePassword}';
            GRANT USAGE ON SCHEMA public, audit TO app_runtime;
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO app_runtime;
            GRANT USAGE ON ALL SEQUENCES IN SCHEMA public, audit TO app_runtime;
            GRANT INSERT, SELECT ON audit.entries TO app_runtime;
            """, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public static DbContextOptions<ShopDbContext> Options(string connectionString, TimeProvider? time = null) =>
        new DbContextOptionsBuilder<ShopDbContext>()
            .UseNpgsql(connectionString)
            .AddInterceptors(
                new SoftDeleteInterceptor(time ?? TimeProvider.System),
                new AuditSaveChangesInterceptor(new TestAuditContext("user-1", "tenant-a"), time ?? TimeProvider.System))
            .Options;
}

public sealed class TestAuditContext(string actorId, string tenantId) : IAuditContext
{
    public AuditActor Current { get; } = new(actorId, tenantId, "corr-1", "trace-1");
}
```

### Data-change capture

```csharp
public sealed class AuditInterceptorTests(AuditPostgresFixture fixture) : IClassFixture<AuditPostgresFixture>
{
    [Fact]
    public async Task Create_writes_a_redacted_audit_entry_in_the_same_transaction()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));
        await using var db = new ShopDbContext(AuditPostgresFixture.Options(fixture.RuntimeConnectionString, time));

        var customer = new Customer { Name = "Ada", Email = "ada@example.com" };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();

        var entry = await db.Set<AuditEntry>().SingleAsync(e => e.EntityId == customer.Id.ToString());
        Assert.Equal("Created", entry.Action);
        Assert.Equal("user-1", entry.ActorId);
        Assert.Equal(time.GetUtcNow(), entry.OccurredAt);
        Assert.DoesNotContain("ada@example.com", entry.NewValues);
        Assert.DoesNotContain("PasswordHash", entry.NewValues);
        Assert.Contains("[redacted]", entry.NewValues);
    }

    [Fact]
    public async Task Update_records_only_changed_properties_with_old_and_new_values()
    {
        await using var db = new ShopDbContext(AuditPostgresFixture.Options(fixture.RuntimeConnectionString));
        var customer = new Customer { Name = "Ada", Email = "ada@example.com" };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();

        customer.Name = "Ada Lovelace";
        await db.SaveChangesAsync();

        var entry = await db.Set<AuditEntry>()
            .Where(e => e.EntityId == customer.Id.ToString() && e.Action == "Updated").SingleAsync();
        Assert.Equal(["Name"], entry.ChangedProperties);
        Assert.Contains("\"Ada\"", entry.OldValues);
        Assert.Contains("\"Ada Lovelace\"", entry.NewValues);
    }

    [Fact]
    public async Task Rolled_back_changes_leave_no_audit_entry()
    {
        var id = Guid.Empty;
        await using (var db = new ShopDbContext(AuditPostgresFixture.Options(fixture.RuntimeConnectionString)))
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var customer = new Customer { Name = "Temp", Email = "temp@example.com" };
            db.Customers.Add(customer);
            await db.SaveChangesAsync();
            id = customer.Id;
            await tx.RollbackAsync();
        }

        await using var verify = new ShopDbContext(AuditPostgresFixture.Options(fixture.RuntimeConnectionString));
        Assert.False(await verify.Set<AuditEntry>().AnyAsync(e => e.EntityId == id.ToString()));
    }

    [Fact]
    public async Task Soft_delete_is_recorded_as_SoftDeleted()
    {
        await using var db = new ShopDbContext(AuditPostgresFixture.Options(fixture.RuntimeConnectionString));
        var customer = new Customer { Name = "Grace", Email = "grace@example.com" };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();

        db.Customers.Remove(customer);
        await db.SaveChangesAsync();

        Assert.True(await db.Set<AuditEntry>().AnyAsync(e => e.EntityId == customer.Id.ToString() && e.Action == "SoftDeleted"));
    }

    [Fact]
    public async Task ExecuteUpdate_bypasses_the_interceptor()
    {
        await using var db = new ShopDbContext(AuditPostgresFixture.Options(fixture.RuntimeConnectionString));
        var customer = new Customer { Name = "Linus", Email = "linus@example.com" };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        var before = await db.Set<AuditEntry>().CountAsync();

        await db.Customers.Where(c => c.Id == customer.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, "Changed"));

        Assert.Equal(before, await db.Set<AuditEntry>().CountAsync());   // documents the gap
    }
}
```

### Append-only and tamper evidence

```csharp
[Fact]
public async Task Runtime_role_cannot_update_or_delete_audit_entries()
{
    await using var conn = new NpgsqlConnection(fixture.RuntimeConnectionString);
    await conn.OpenAsync();

    var update = new NpgsqlCommand("UPDATE audit.entries SET actor_id = 'attacker'", conn);
    var ex = await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync());
    Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);   // 42501

    var delete = new NpgsqlCommand("DELETE FROM audit.entries", conn);
    await Assert.ThrowsAsync<PostgresException>(() => delete.ExecuteNonQueryAsync());
}

[Fact]
public async Task Verifier_detects_a_modified_row()
{
    await SeedAuditEntriesAsync(count: 5);
    var time = new FakeTimeProvider(DateTimeOffset.UtcNow.AddHours(1));   // move past the grace window
    await using var sealDb = new AuditSealDbContext(SealerOptions());
    await new AuditSealer(sealDb, time).SealAsync(TimeSpan.FromMinutes(1), batchSize: 100, CancellationToken.None);

    Assert.True((await new AuditVerifier(sealDb).VerifyAsync(CancellationToken.None)).Valid);

    // Simulate an owner or superuser tampering outside the application.
    await using var owner = new NpgsqlConnection(fixture.OwnerConnectionString);
    await owner.OpenAsync();
    await new NpgsqlCommand("ALTER TABLE audit.entries DISABLE TRIGGER ALL; UPDATE audit.entries SET action = 'Forged' WHERE id = (SELECT min(id) FROM audit.entries);", owner)
        .ExecuteNonQueryAsync();

    Assert.False((await new AuditVerifier(sealDb).VerifyAsync(CancellationToken.None)).Valid);
}
```

Also test: privilege assertions run as the runtime role (a test as the owner proves nothing), `Idempotency` of the sealer (running twice seals nothing new), and that the default partition stays empty after the partition job runs.

## Critical Rules

1. Write audit rows in the **same transaction** as the change; never in a second save, a second context, or a post-commit handler.
2. Use `TimeProvider` for timestamps and store UTC; never `DateTime.Now` or `DateTime.UtcNow`.
3. Prefer opt-in auditing (`[Audited]`) and make secrets unrecordable (`[AuditIgnore]`).
4. Record only changed properties on update; never full-row snapshots by default.
5. Redact or encrypt personal data and never store secrets, tokens, or card data in old/new values.
6. Make the table append-only in the database: separate owner and runtime roles, `REVOKE UPDATE, DELETE, TRUNCATE`, and mutation-rejecting triggers.
7. Treat `ExecuteUpdate`, `ExecuteDelete`, and raw SQL as audit bypasses; avoid them on audited data or write explicit summary entries.
8. Register interceptors as singletons that read ambient context; do not capture scoped services in pooled contexts.
9. Register the soft-delete interceptor before the audit interceptor so the trail shows `SoftDeleted`, not a ghost delete.
10. Use client-generated keys (such as `Guid.CreateVersion7()`) for audited entities so `EntityId` is known before the insert.
11. Record business intent explicitly (`order.cancelled` with a reason); do not expect the change tracker to infer it.
12. Seal in batches with a grace window and anchor seal hashes outside the database; hash chains prove consistency, not authenticity.
13. Partition by time and retire data by detaching partitions from a separate privileged role.
14. The read API is read-only, tenant-scoped from claims, paginated by key, and gives old/new values only to a stronger permission.
15. Test privileges and triggers with the runtime role against real PostgreSQL.

---

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: audit written after commit; a crash between the two loses the audit row
await db.SaveChangesAsync(ct);
await auditDb.AuditEntries.AddAsync(entry, ct);
await auditDb.SaveChangesAsync(ct);

// ✅ CORRECT: audit row added to the same context so one SaveChanges commits both
context.Set<AuditEntry>().Add(entry);   // inside SavingChangesAsync
await db.SaveChangesAsync(ct);

// ❌ WRONG: local time and no abstraction, so tests are non-deterministic and time zones leak in
var entry = new AuditEntry { OccurredAt = DateTime.Now, Action = "Updated", EntityType = "Order", EntityId = id };

// ✅ CORRECT: UTC from TimeProvider
var entry = new AuditEntry { OccurredAt = timeProvider.GetUtcNow(), Action = "Updated", EntityType = "Order", EntityId = id };

// ❌ WRONG: every entity audited, including password hashes and tokens
foreach (var entry in context.ChangeTracker.Entries()) Record(entry);

// ✅ CORRECT: opt-in types with ignored and redacted properties
.Where(e => AuditMetadata.For(e.Metadata.ClrType).Audited)   // [Audited], [AuditIgnore], [AuditRedact]

// ❌ WRONG: bulk update on an audited entity silently skips the interceptor
await db.Customers.Where(c => c.Region == "EU").ExecuteUpdateAsync(s => s.SetProperty(c => c.Segment, "legacy"));

// ✅ CORRECT: transaction with the bulk statement plus an explicit summary audit entry
await using var tx = await db.Database.BeginTransactionAsync(ct);
var affected = await db.Customers.Where(c => c.Region == "EU").ExecuteUpdateAsync(s => s.SetProperty(c => c.Segment, "legacy"), ct);
audit.Record("customer.segment.bulk_reassigned", nameof(Customer), "region:EU", new { affected });
await db.SaveChangesAsync(ct);
await tx.CommitAsync(ct);

// ❌ WRONG: scoped interceptor with a pooled context captures the first request's user for every request
services.AddDbContextPool<ShopDbContext>(o => o.AddInterceptors(scopedInterceptor));

// ✅ CORRECT: singleton interceptor reading ambient context (HttpContext accessor, AsyncLocal scope)
services.AddSingleton<AuditSaveChangesInterceptor>();
services.AddDbContext<ShopDbContext>((sp, o) => o.AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>()));

// ❌ WRONG: audit interceptor first, so a soft delete is recorded as a hard Delete that never happened
options.AddInterceptors(auditInterceptor, softDeleteInterceptor);

// ✅ CORRECT: soft-delete converts the state first; the audit interceptor sees the final change
options.AddInterceptors(softDeleteInterceptor, auditInterceptor);

// ❌ WRONG: audit entry key read from a database-generated identity before insert, so EntityId is "0"
EntityId = entry.Property("Id").CurrentValue!.ToString()!;   // identity column, temporary value

// ✅ CORRECT: client-generated key available before SaveChanges
public Guid Id { get; private set; } = Guid.CreateVersion7();

// ❌ WRONG: PII written into the trail in clear text
NewValues = JsonSerializer.Serialize(new { customer.Email, customer.PhoneNumber, customer.PasswordHash });

// ✅ CORRECT: redacted or ignored properties
[AuditRedact] public required string Email { get; set; }
[AuditIgnore] public string PasswordHash { get; set; } = "";

// ❌ WRONG: tenant taken from the query string, so a caller reads another tenant's trail
var tenantId = httpContext.Request.Query["tenantId"];

// ✅ CORRECT: tenant from the authenticated principal
var tenantId = user.FindFirstValue("tenant_id");

// ❌ WRONG: offset pagination over a growing table, slow and unstable as rows arrive
query.OrderByDescending(e => e.Id).Skip(page * size).Take(size);

// ✅ CORRECT: keyset pagination on the id
query.Where(e => e.Id < before).OrderByDescending(e => e.Id).Take(limit + 1);
```

```sql
-- ❌ WRONG: runtime role owns the table or holds full DML, so any bug or SQL injection can rewrite history
GRANT ALL ON audit.entries TO app_runtime;

-- ✅ CORRECT: insert and select only, owner role is separate, triggers reject mutation anyway
GRANT INSERT, SELECT ON audit.entries TO app_runtime;
REVOKE UPDATE, DELETE, TRUNCATE ON audit.entries FROM app_runtime;

-- ❌ WRONG: retention by deleting rows; slow, bloats the table, and triggers reject it
DELETE FROM audit.entries WHERE occurred_at < now() - interval '7 years';

-- ✅ CORRECT: monthly partitions detached and archived by a privileged retention role
ALTER TABLE audit.entries DETACH PARTITION audit.entries_2019_07 CONCURRENTLY;
```

---

## Agent Gotchas

1. Agents add audit columns (`CreatedBy`, `UpdatedAt`) to entities and call that "audit". These record only the last change, not the history.
2. Agents build the audit entry after `SaveChangesAsync` (in `SavedChanges`), which is outside the transaction and loses rows on failure.
3. Agents enumerate `ChangeTracker.Entries()` while adding `AuditEntry` rows to the same tracker, causing "collection modified" errors; materialize with `ToList()` first.
4. Agents forget to exclude `AuditEntry` itself from the capture, which produces infinite recursion or an audit of audit rows.
5. Agents use `DateTime.UtcNow` or `DateTime.Now` instead of `TimeProvider`.
6. Agents serialize entire entities (with navigation properties) to JSON and hit cycles or leak data; serialize chosen scalar properties only.
7. Agents use `ExecuteUpdate` or `ExecuteDelete` for convenience on audited entities and never mention that the audit trail now has gaps.
8. Agents register the interceptor as scoped while using `AddDbContextPool`, so the actor is wrong or stale.
9. Agents grant the application role `ALL` on the audit schema and then claim the log is immutable.
10. Agents compute a per-row hash chain at insert time (a write bottleneck) and hash JSON text that PostgreSQL later normalizes, so verification fails on valid data.
11. Agents partition by a column that is not in the primary key; PostgreSQL requires the partition key in every unique constraint of a partitioned table.
12. Agents put `GENERATED ... AS IDENTITY` on a partitioned parent; support depends on the PostgreSQL version, so a sequence default is safer.
13. Agents log audit events to the application logger and call it done; logs are not durable or tamper-resistant (see [logging](logging.md)).
14. Agents return audit rows to any authenticated user, or accept `tenantId` as a parameter.
15. Agents test with the in-memory provider or as the table owner, so privilege and trigger bugs never surface.
16. Agents delete partitions during "cleanup" without archiving the sealed range or documenting the retention boundary.

## Prerequisites

- .NET 10+ SDK and EF Core 10+ with `Npgsql.EntityFrameworkCore.PostgreSQL`
- PostgreSQL 13 or later (row triggers on partitioned tables); 15 or later recommended
- Separate database roles for migrations (owner), runtime, audit reader, sealer, and retention
- Test projects: `Testcontainers.PostgreSql`, `Microsoft.Extensions.Time.Testing`, xUnit (v2 shown; xUnit v3 `IAsyncLifetime` members return `ValueTask`)
- An authentication scheme that supplies a stable subject and tenant claim; see [authentication](authentication.md)
- An external store with write-once retention for seal anchors (object storage with lock, ledger, or separate log)

## Knowledge Sources

This skill paraphrases the following sources:

- Microsoft Learn, EF Core "Interceptors": `SaveChangesInterceptor`, `SavingChanges`, and registration with `AddInterceptors`.
- Microsoft Learn, EF Core "Change tracking" and "Entity entries": `ChangeTracker.Entries()`, `PropertyEntry.IsModified`, `OriginalValue` and `CurrentValue`.
- Microsoft Learn, EF Core "ExecuteUpdate and ExecuteDelete": set-based operations that bypass tracking.
- Community articles on EF Core bulk operations (2026): confirmation that interceptors do not fire for bulk statements and that audit trails gain gaps; mixing bulk statements with `SaveChanges` needs an explicit transaction.
- PostgreSQL documentation: privileges (`GRANT`, `REVOKE`), triggers on tables and partitions, declarative range partitioning, `DETACH PARTITION ... CONCURRENTLY`, `pg_advisory_xact_lock`.
- Audit.NET project documentation: `Audit.EntityFramework.Core` as a configurable alternative.
- Microsoft Learn, SQL Server temporal tables and EF Core `IsTemporal()`: engine-managed history on SQL Server only.

Not independently verified here: interceptor invocation order when several are registered (documented as registration order; confirm on upgrade); behavior of BEFORE row triggers on partitioned tables across PostgreSQL minor versions; identity-column support on partitioned tables in specific PostgreSQL versions; `SqlQuery<T>` column alias mapping for positional records on your EF Core version; owned-type and many-to-many entries in `ChangeTracker.Entries()` for your model; and the exact `OutboxMessage` API of your messaging library (the type shown is a placeholder). Confirm against the versions you install.

## Related Skills

- [ef-core-postgres](ef-core-postgres.md) - DbContext setup, migrations, and PostgreSQL mapping
- [logging](logging.md) - Operational logs; not a substitute for audit
- [open-telemetry](open-telemetry.md) - Trace IDs that link audit rows to requests
- [authentication](authentication.md) - Subject and tenant claims used as the actor
- [authorization](authorization.md) - Policies protecting the audit API
- [problem-details](problem-details.md) - Error responses for the audit API
- [ddd](../../dotnet-software-architecture/references/ddd.md) - Domain events that drive business audit
- [repository](../../dotnet-software-architecture/references/repository.md) - Where the unit of work and `SaveChanges` live
- [wolverine-outbox-messaging](../../dotnet-software-architecture/references/wolverine-outbox-messaging.md) - Transactional outbox for shipping audit events
- [masstransit-outbox-messaging](../../dotnet-software-architecture/references/masstransit-outbox-messaging.md) - Outbox alternative

## References

- [Microsoft Learn: EF Core interceptors](https://learn.microsoft.com/ef/core/logging-events-diagnostics/interceptors)
- [Microsoft Learn: ExecuteUpdate and ExecuteDelete](https://learn.microsoft.com/ef/core/saving/execute-insert-update-delete)
- [Microsoft Learn: Change tracking in EF Core](https://learn.microsoft.com/ef/core/change-tracking/)
- [Microsoft Learn: EF Core temporal tables (SQL Server)](https://learn.microsoft.com/ef/core/providers/sql-server/temporal-tables)
- [Npgsql EF Core provider](https://www.npgsql.org/efcore/)
- [PostgreSQL: Table partitioning](https://www.postgresql.org/docs/current/ddl-partitioning.html)
- [PostgreSQL: Privileges](https://www.postgresql.org/docs/current/ddl-priv.html)
- [PostgreSQL: Trigger functions](https://www.postgresql.org/docs/current/plpgsql-trigger.html)
- [Audit.NET](https://github.com/thepirat000/Audit.NET)
- [Testcontainers for .NET: PostgreSQL](https://dotnet.testcontainers.org/modules/postgres/)
