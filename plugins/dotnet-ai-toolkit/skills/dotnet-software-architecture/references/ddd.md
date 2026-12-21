| Field | Value |
| --- | --- |
| name | ddd |
| description | Domain-driven design in .NET 10+ and C# 14+, strategic and tactical: bounded contexts, context mapping, ubiquitous language, anti-corruption layers, aggregates, entities, value objects, domain events, domain services, factories, specifications, invariants, Result and Error handling, EF Core aggregate mapping (complex types, backing fields, strongly-typed IDs, xmin concurrency), and aggregate unit tests. Use when a model has business rules that must always hold. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.EntityFrameworkCore 10+, Npgsql.EntityFrameworkCore.PostgreSQL 10+, xunit |
| source | Microsoft Learn (DDD-oriented microservice, domain model, value objects, domain events, EF Core complex types); Eric Evans; Martin Fowler; Vladimir Khorikov; meysamhadeli (booking-modular-monolith); Jimmy Bogard; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Domain-Driven Design

## Overview

Domain-driven design (DDD) keeps software aligned with a business that is hard to model. It has two halves.

- **Strategic design** decides where models live: split the business into subdomains, give each model a **bounded context** and one **ubiquitous language**, and describe how contexts relate in a **context map**.
- **Tactical design** shapes one model: **aggregates** guard invariants, **entities** carry identity, **value objects** carry meaning, **domain events** record facts, **domain services** hold rules that fit no single object, **factories** build valid objects, **specifications** name reusable conditions.

The goal is an *always-valid* model: after any public call returns, the aggregate satisfies its rules, because state changes only through methods that check them.

### Benefits

✅ Invariants live in one class, not scattered across handlers and endpoints
✅ Code names match business names, so experts can read and challenge the model
✅ Aggregate boundaries define transaction and concurrency scope
✅ Value objects remove primitive obsession (`decimal` plus `string` becomes `Money`)
✅ Domain events decouple a change from its side effects
✅ The domain assembly has no framework dependency, so tests run in milliseconds

### What DDD is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Reference data, lookups, plain CRUD | No rules to protect; ceremony only | [data-entity](data-entity.md) |
| Reports and read models | Reads need no invariants | Projections in [cqrs](cqrs.md) |
| Generic subdomains (auth, email, PDF) | Buy or reuse | Library or managed service |
| Folder or deployment layout | DDD is about the model | [clean-architecture](clean-architecture.md), [vertical-slice-architecture](vertical-slice-architecture.md) |
| Messaging mechanics | Tactical DDD stops at the event record | [event-driven-architecture](event-driven-architecture.md) |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Core subdomain with rules, states, money | Full tactical DDD | Where the business differentiates |
| Supporting subdomain, light rules | Entities with a few guard methods | Full aggregates are more than needed |
| Admin CRUD, lookup tables | [data-entity](data-entity.md) | Cheapest correct model |
| Same word, different meaning per team | Separate bounded contexts | One model cannot serve both |
| Upstream model is legacy or foreign | Anti-corruption layer | Keeps foreign language out |
| Rule uses one object's own state | Method on the aggregate | Data and behavior together |
| Rule spans aggregates, no I/O | Domain service | No single owner |
| Rule needs a lookup (uniqueness, price) | Application check plus database constraint | Domain stays free of I/O |
| Primitive with rules (money, email) | Value object | Valid by construction |
| Expected business failure | `Result` with `Error` | Normal flow, not an exception |
| Broken precondition (bug) | Throw | Fail fast |
| Two aggregates must change together | One command each, linked by events | One aggregate per transaction |
| Another service must react | Domain event, then integration event via outbox | See [event-driven-architecture](event-driven-architecture.md) |

## Quick Reference

| Concept | Pattern |
| --- | --- |
| Aggregate root | Private setters, static factory, `Result`-returning methods, private child list |
| Entity | Identity equality via `Entity<TId>` |
| Value object | `sealed record`, get-only properties, private constructor, `Create` returning `Result<T>` |
| Strongly-typed ID | `readonly record struct OrderId(Guid Value)` with `Guid.CreateVersion7()` |
| Domain event | Immutable record, past tense, raised inside the aggregate |
| Domain service | Stateless, pure, no I/O |
| Specification | Object exposing `Expression<Func<T, bool>>` |
| Expected failure | `Result` and `Error(Code, Description, Type)` |
| Cross-aggregate reference | By ID only |
| Concurrency | `uint` `xmin` row version on the root |
| Time | Passed in as `DateTimeOffset`; `TimeProvider` lives in the application layer |

## Structure

```
src/Ordering/
├── Ordering.Domain/                  # no EF Core, no ASP.NET Core references
│   ├── Abstractions/                 # Entity, AggregateRoot, DomainEvent, Error, Result
│   ├── Orders/                       # Order, OrderLine, OrderId, OrderErrors, OrderEvents, Specifications
│   └── Shared/                       # Money, Address
├── Ordering.Application/             # handlers, ICustomerDirectory, event handlers
├── Ordering.Infrastructure/
│   ├── Persistence/                  # DbContext, configurations, converters, event interceptor
│   └── AntiCorruption/               # adapters for foreign systems
├── Ordering.Api/                     # endpoints
└── Ordering.Domain.Tests/
```

## Strategic Design

### Ubiquitous language

Choose words with domain experts and use them in code, tests, and tickets. If experts say a customer *submits* an order, the method is `Submit()`, not `UpdateStatus(2)`. When the language changes, rename the code. A short glossary next to the context prevents drift.

### Subdomains

| Kind | Meaning | Treatment |
| --- | --- | --- |
| Core | What the business wins on | Full tactical DDD, rich tests |
| Supporting | Needed, not differentiating | Simple model, maybe [data-entity](data-entity.md) |
| Generic | Solved elsewhere | Buy or wrap a library |

### Bounded contexts and context mapping

A bounded context is a boundary where one model and one language apply. "Product" is a catalog entry in **Catalog**, a parcel contents line in **Shipping**, and a price line in **Billing**. One shared `Product` class becomes a god object; give each context its own model and let them exchange small messages carrying IDs and needed facts.

In a [modular-monolith](modular-monolith.md) a context is a module with its own schema. In a [microservice](microservice.md) it is usually a service with its own database. Start with modules; split when scaling or ownership demands it.

| Context map pattern | Meaning | Use when |
| --- | --- | --- |
| Partnership | Teams coordinate changes together | Shared goals, tight coupling |
| Shared kernel | Small model both own (for example `Money`) | Tiny, stable, jointly governed |
| Customer-supplier | Upstream plans for downstream needs | Downstream has influence |
| Conformist | Downstream accepts upstream model | Upstream will not change |
| Anti-corruption layer | Downstream translates upstream | Legacy or poor foreign language |
| Open host service | Stable protocol for many consumers | Many consumers |
| Published language | Documented, versioned exchange format | Events and DTOs across teams |
| Separate ways | No integration | Integration costs more than it returns |

### Anti-corruption layer

An anti-corruption layer (ACL) is an adapter that speaks the foreign system's language and returns yours. The interface belongs to your context; the implementation, and the only knowledge of the foreign shape, lives in infrastructure.

```csharp
// Application: your language
public interface ICustomerDirectory
{
    Task<Result<CustomerSnapshot>> FindAsync(CustomerId id, CancellationToken ct);
}

public sealed record CustomerSnapshot(CustomerId Id, string Name, CustomerTier Tier, bool IsActive);
public enum CustomerTier { Standard, Silver, Gold }

// Infrastructure/AntiCorruption: foreign shape stays private to this file
internal sealed class LegacyCrmCustomerDirectory(HttpClient http) : ICustomerDirectory
{
    private sealed record CrmCustomer(
        [property: JsonPropertyName("full_nm")] string? FullName,
        [property: JsonPropertyName("tier_cd")] string? TierCode,
        [property: JsonPropertyName("stat")] string? Status);

    public async Task<Result<CustomerSnapshot>> FindAsync(CustomerId id, CancellationToken ct)
    {
        using var response = await http.GetAsync($"customers/{id.Value:N}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return Result.Failure<CustomerSnapshot>(CustomerErrors.NotFound);

        response.EnsureSuccessStatusCode();
        var crm = await response.Content.ReadFromJsonAsync<CrmCustomer>(ct);
        if (crm is null)
            return Result.Failure<CustomerSnapshot>(CustomerErrors.NotFound);

        return new CustomerSnapshot(
            id,
            crm.FullName?.Trim() ?? "Unknown",
            crm.TierCode switch { "G" => CustomerTier.Gold, "S" => CustomerTier.Silver, _ => CustomerTier.Standard },
            string.Equals(crm.Status, "A", StringComparison.OrdinalIgnoreCase));
    }
}
```

Rules: one translator per foreign concept, unknown codes map to a safe default or an explicit failure, the foreign DTO never leaves the class, and the translator is tested with real sample payloads.

### Domain events versus integration events

A domain event is internal and uses domain types (`OrderId`, `Money`); it may change with the model. An integration event is a published contract: primitives, versioned, stable. Translate one into the other in an application handler and publish through an outbox so the message and the state change commit together. See [event-driven-architecture](event-driven-architecture.md).

## Tactical Building Blocks

### Base types

```csharp
public interface IDomainEvent { Guid EventId { get; } DateTimeOffset OccurredAt { get; } }

public abstract record DomainEvent(DateTimeOffset OccurredAt) : IDomainEvent
{
    public Guid EventId { get; } = Guid.CreateVersion7();
}

public abstract class Entity<TId> : IEquatable<Entity<TId>> where TId : notnull
{
    protected Entity() => Id = default!;               // EF Core
    protected Entity(TId id) => Id = id;

    public TId Id { get; protected init; }

    public bool Equals(Entity<TId>? other) =>
        other is not null && GetType() == other.GetType() && EqualityComparer<TId>.Default.Equals(Id, other.Id);

    public override bool Equals(object? obj) => obj is Entity<TId> other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(GetType(), Id);
}

public interface IHasDomainEvents
{
    IReadOnlyCollection<IDomainEvent> DomainEvents { get; }
    void ClearDomainEvents();
}

public abstract class AggregateRoot<TId> : Entity<TId>, IHasDomainEvents where TId : notnull
{
    private readonly List<IDomainEvent> _domainEvents = [];

    protected AggregateRoot() { }
    protected AggregateRoot(TId id) : base(id) { }

    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();
    protected void Raise(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);
    public void ClearDomainEvents() => _domainEvents.Clear();
}
```

Entity equality is by type and ID. Do not use lazy-loading proxies with this base: a proxy's `GetType()` differs from the real type.

### Strongly-typed IDs

Passing a customer `Guid` where an order `Guid` is expected compiles and fails at runtime. A `readonly record struct` per ID makes it a compile error with no allocation.

```csharp
public readonly record struct OrderId(Guid Value)
{
    public static OrderId New() => new(Guid.CreateVersion7());    // time-ordered, index friendly
}

public readonly record struct CustomerId(Guid Value) { public static CustomerId New() => new(Guid.CreateVersion7()); }
public readonly record struct ProductId(Guid Value) { public static ProductId New() => new(Guid.CreateVersion7()); }
```

Parse at the edge (`new OrderId(guid)`) and pass typed IDs inward. See [data-entity](data-entity.md) for JSON and route-binding support.

### Result and Error

Business failures are expected outcomes, not exceptions. Exceptions hide in signatures and tempt callers into `catch` blocks that swallow bugs.

```csharp
public enum ErrorType { None, Validation, NotFound, Conflict, Failure }

public sealed record Error(string Code, string Description, ErrorType Type)
{
    public static readonly Error None = new(string.Empty, string.Empty, ErrorType.None);

    public static Error Validation(string code, string description) => new(code, description, ErrorType.Validation);
    public static Error NotFound(string code, string description) => new(code, description, ErrorType.NotFound);
    public static Error Conflict(string code, string description) => new(code, description, ErrorType.Conflict);
}

public class Result
{
    protected Result(bool isSuccess, Error error)
    {
        if (isSuccess == (error != Error.None))
            throw new ArgumentException("A success has no error; a failure has one.", nameof(error));

        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }
    public bool IsFailure => !IsSuccess;
    public Error Error { get; }

    public static Result Success() => new(true, Error.None);
    public static Result Failure(Error error) => new(false, error);
    public static Result<T> Failure<T>(Error error) => new(default, false, error);
}

public sealed class Result<T> : Result
{
    private readonly T? _value;

    internal Result(T? value, bool isSuccess, Error error) : base(isSuccess, error) => _value = value;

    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("A failed result has no value.");

    public static implicit operator Result<T>(T value) => new(value, true, Error.None);
}
```

Keep it small; a plain `if (result.IsFailure) return result;` is readable and debuggable.

| Failure kind | Mechanism |
| --- | --- |
| Expected, caller can react (wrong state, limit reached) | `Result` with `Error` |
| Request shape at the edge | Validator, see [fluent-validation](../../dotnet-api/references/fluent-validation.md) |
| Programmer error (null, impossible enum) | `ArgumentException`, `InvalidOperationException` |
| Infrastructure (database down) | Exception, handled by middleware |

### Value objects

A value object has no identity; equal values are interchangeable, and it is immutable. Use `record` for structural equality, with two details: **get-only properties** (the `with` expression needs `init` setters, so it cannot create an invalid copy) and a **private constructor plus `Create`** that returns `Result<T>`.

```csharp
public sealed record Money
{
    public decimal Amount { get; }
    public string Currency { get; }

    private Money() => Currency = string.Empty;           // EF Core materialization only
    private Money(decimal amount, string currency) => (Amount, Currency) = (amount, currency);

    public static Result<Money> Create(decimal amount, string currency)
    {
        if (amount < 0)
            return Result.Failure<Money>(Error.Validation("Money.Negative", "Amount cannot be negative."));

        if (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetter))
            return Result.Failure<Money>(Error.Validation("Money.Currency", "Currency must be a three-letter ISO 4217 code."));

        return new Money(decimal.Round(amount, 2, MidpointRounding.ToEven), currency.ToUpperInvariant());
    }

    public static Money Zero(string currency) => new(0m, currency.ToUpperInvariant());

    public Money Add(Money other)
    {
        if (Currency != other.Currency)
            throw new InvalidOperationException($"Cannot combine {Currency} and {other.Currency}.");

        return new Money(Amount + other.Amount, Currency);
    }

    // Rounding is a business decision; confirm it with the domain expert.
    public Money Multiply(int quantity) => new(decimal.Round(Amount * quantity, 2, MidpointRounding.ToEven), Currency);

    public static Money operator +(Money left, Money right) => left.Add(right);
}
```

`Address` follows the same pattern (street, city, postal code, country; `Create` returns `Result<Address>`). A single-value object such as `Email` is mapped with a value converter and needs an explicit `FromStorage` rehydration method, so reading old rows never re-runs new validation rules.

### Aggregates

An aggregate is a cluster treated as one unit for change, with one entry point (the root). Design it around the invariants it protects, not the object graph.

1. **Small.** Include a child only if an invariant needs it. "An order has at most 50 lines" spans `Order` and `OrderLine`, so they are one aggregate; `Customer` is another.
2. **Reference other aggregates by ID**, never by object.
3. **One aggregate per transaction.** If a use case changes two, one changes now and the other reacts to an event (eventual consistency).
4. **Children change only through the root.** Child constructors and mutators are `internal`; collections are exposed read-only.
5. **Intention-revealing methods** in the ubiquitous language.
6. **The root raises events.** Handlers do not.

```csharp
public enum OrderStatus { Draft, Submitted, Paid, Cancelled }

public static class OrderErrors
{
    public static readonly Error NotFound = Error.NotFound("Orders.NotFound", "The order was not found.");
    public static readonly Error Empty = Error.Validation("Orders.Empty", "An order needs at least one line.");
    public static readonly Error TooManyLines = Error.Validation("Orders.TooManyLines", $"At most {Order.MaxLines} lines.");
    public static readonly Error InvalidQuantity = Error.Validation("Orders.InvalidQuantity", $"Quantity must be 1 to {Order.MaxQuantityPerLine}.");
    public static readonly Error CurrencyMismatch = Error.Validation("Orders.CurrencyMismatch", "All lines must use the order currency.");

    public static Error InvalidStatus(OrderStatus actual) =>
        Error.Conflict("Orders.InvalidStatus", $"Not allowed while the order is {actual}.");
}

public sealed record OrderDrafted(OrderId OrderId, CustomerId CustomerId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
public sealed record OrderSubmitted(OrderId OrderId, CustomerId CustomerId, Money Total, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
public sealed record OrderCancelled(OrderId OrderId, string Reason, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed class Order : AggregateRoot<OrderId>
{
    public const int MaxLines = 50;
    public const int MaxQuantityPerLine = 100;

    private readonly List<OrderLine> _lines = [];

    private Order() { }                                   // EF Core

    private Order(OrderId id, CustomerId customerId, Address shipping, string currency, DateTimeOffset now) : base(id)
    {
        (CustomerId, ShippingAddress, Currency, CreatedAt, Status) = (customerId, shipping, currency, now, OrderStatus.Draft);
    }

    public CustomerId CustomerId { get; private set; }
    public Address ShippingAddress { get; private set; } = null!;
    public string Currency { get; private set; } = string.Empty;
    public OrderStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? SubmittedAt { get; private set; }
    public uint Version { get; private set; }             // PostgreSQL xmin

    public IReadOnlyCollection<OrderLine> Lines => _lines.AsReadOnly();
    public Money Total => _lines.Aggregate(Money.Zero(Currency), (sum, line) => sum + line.LineTotal);

    // Factory: the only way to create a valid order, and the only place that raises the creation event.
    public static Result<Order> Draft(CustomerId customerId, Address shipping, string currency, DateTimeOffset now)
    {
        var zero = Money.Create(0m, currency);
        if (zero.IsFailure)
            return Result.Failure<Order>(zero.Error);

        var order = new Order(OrderId.New(), customerId, shipping, zero.Value.Currency, now);
        order.Raise(new OrderDrafted(order.Id, customerId, now));
        return order;
    }

    public Result AddLine(ProductId productId, string productName, Money unitPrice, int quantity)
    {
        if (Status != OrderStatus.Draft) return Result.Failure(OrderErrors.InvalidStatus(Status));
        if (quantity is < 1 or > MaxQuantityPerLine) return Result.Failure(OrderErrors.InvalidQuantity);
        if (unitPrice.Currency != Currency) return Result.Failure(OrderErrors.CurrencyMismatch);

        var existing = _lines.Find(l => l.ProductId == productId);
        if (existing is not null)
        {
            if (existing.Quantity + quantity > MaxQuantityPerLine) return Result.Failure(OrderErrors.InvalidQuantity);

            existing.IncreaseQuantity(quantity);
            return Result.Success();
        }

        if (_lines.Count >= MaxLines) return Result.Failure(OrderErrors.TooManyLines);

        // The line snapshots the price so later catalog changes do not alter a draft silently.
        _lines.Add(new OrderLine(productId, productName, unitPrice, quantity));
        return Result.Success();
    }

    public Result Submit(DateTimeOffset now)
    {
        if (Status != OrderStatus.Draft) return Result.Failure(OrderErrors.InvalidStatus(Status));
        if (_lines.Count == 0) return Result.Failure(OrderErrors.Empty);

        Status = OrderStatus.Submitted;
        SubmittedAt = now;
        Raise(new OrderSubmitted(Id, CustomerId, Total, now));
        return Result.Success();
    }

    public Result Cancel(string reason, DateTimeOffset now)
    {
        if (Status is OrderStatus.Paid or OrderStatus.Cancelled) return Result.Failure(OrderErrors.InvalidStatus(Status));

        Status = OrderStatus.Cancelled;
        Raise(new OrderCancelled(Id, reason, now));
        return Result.Success();
    }
}

public sealed class OrderLine : Entity<Guid>
{
    private OrderLine() { }                               // EF Core

    internal OrderLine(ProductId productId, string productName, Money unitPrice, int quantity) : base(Guid.CreateVersion7())
        => (ProductId, ProductName, UnitPrice, Quantity) = (productId, productName, unitPrice, quantity);

    public ProductId ProductId { get; private set; }
    public string ProductName { get; private set; } = string.Empty;
    public Money UnitPrice { get; private set; } = null!;
    public int Quantity { get; private set; }
    public Money LineTotal => UnitPrice.Multiply(Quantity);

    internal void IncreaseQuantity(int by) => Quantity += by;
}
```

Every method checks first and mutates last, so a failed call leaves the aggregate unchanged. A `MarkPaid` method follows the same pattern (`Submitted` to `Paid`).

### Domain events

An event states a past-tense fact in domain types, raised by the aggregate where the state changes. Two dispatch strategies exist:

| Strategy | Handlers run | Use for | Risk |
| --- | --- | --- | --- |
| Before commit, same transaction | During `SaveChanges` | Same-context consistency (update another aggregate, write a read model) | A failing handler fails the command |
| After commit, via an outbox | Later, from a stored message | Anything leaving the process | Eventual consistency; idempotent handlers |

Never publish a cross-service message directly after `SaveChanges`: a crash in between loses the event. Write an outbox row in the same transaction and relay it. See [event-driven-architecture](event-driven-architecture.md).

```csharp
public interface IDomainEventHandler<in TEvent> where TEvent : IDomainEvent
{
    Task HandleAsync(TEvent domainEvent, CancellationToken ct);
}

public interface IDomainEventDispatcher { Task DispatchAsync(IDomainEvent domainEvent, CancellationToken ct); }

internal sealed class DomainEventDispatcher(IServiceProvider services) : IDomainEventDispatcher
{
    private static readonly ConcurrentDictionary<Type, Invoker> Invokers = new();

    public Task DispatchAsync(IDomainEvent domainEvent, CancellationToken ct) =>
        Invokers.GetOrAdd(domainEvent.GetType(), static t => (Invoker)Activator.CreateInstance(typeof(Invoker<>).MakeGenericType(t))!)
            .InvokeAsync(services, domainEvent, ct);

    private abstract class Invoker { public abstract Task InvokeAsync(IServiceProvider sp, IDomainEvent e, CancellationToken ct); }

    private sealed class Invoker<TEvent> : Invoker where TEvent : IDomainEvent
    {
        public override async Task InvokeAsync(IServiceProvider sp, IDomainEvent e, CancellationToken ct)
        {
            foreach (var handler in sp.GetServices<IDomainEventHandler<TEvent>>())
                await handler.HandleAsync((TEvent)e, ct);
        }
    }
}

// Dispatch before commit. Handlers may raise more events, so loop with a cap against cycles.
internal sealed class DispatchDomainEventsInterceptor(IDomainEventDispatcher dispatcher) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        if (eventData.Context is { } context)
        {
            for (var round = 0; round < 10; round++)
            {
                var aggregates = context.ChangeTracker.Entries<IHasDomainEvents>()
                    .Select(e => e.Entity).Where(a => a.DomainEvents.Count > 0).ToList();
                if (aggregates.Count == 0) break;

                var events = aggregates.SelectMany(a => a.DomainEvents).ToList();
                aggregates.ForEach(a => a.ClearDomainEvents());

                foreach (var domainEvent in events)
                    await dispatcher.DispatchAsync(domainEvent, ct);
            }
        }

        return await base.SavingChangesAsync(eventData, result, ct);
    }
}

// Translate to a stable integration event and store it in the outbox, in the same SaveChanges.
internal sealed class OrderSubmittedHandler(OrderingDbContext db) : IDomainEventHandler<OrderSubmitted>
{
    public Task HandleAsync(OrderSubmitted e, CancellationToken ct)
    {
        db.OutboxMessages.Add(OutboxMessage.From(
            new OrderSubmittedV1(e.OrderId.Value, e.CustomerId.Value, e.Total.Amount, e.Total.Currency, e.OccurredAt)));
        return Task.CompletedTask;
    }
}

public sealed record OrderSubmittedV1(Guid OrderId, Guid CustomerId, decimal Total, string Currency, DateTimeOffset OccurredAt);
```

A mediator notification works as well; see [mediatr](../../dotnet-api/references/mediatr.md). Wrap the domain event in an application-layer notification so the domain does not reference the mediator package.

### Domain services

A domain service holds a rule that fits no single aggregate. It is stateless, named in the language, and does no I/O.

```csharp
public sealed class TieredDiscountPolicy
{
    public Money DiscountFor(Order order, CustomerTier tier)
    {
        var rate = tier switch { CustomerTier.Gold => 0.10m, CustomerTier.Silver => 0.05m, _ => 0m };
        return Money.Create(order.Total.Amount * rate, order.Currency).Value;
    }
}
```

Do not move every rule into a service and leave the aggregate empty; that is the anemic model Fowler warns about. If a rule uses one aggregate's state, it is a method on that aggregate. Rules needing outside data (is the email unique) are checked in the application layer and backed by a database constraint, because only the database enforces uniqueness under concurrency:

```csharp
if (await db.Customers.AnyAsync(c => c.Email == email, ct))      // friendly early answer
    return Result.Failure<CustomerId>(CustomerErrors.EmailTaken);

db.Customers.Add(customer);
try { await db.SaveChangesAsync(ct); }
catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
{
    return Result.Failure<CustomerId>(CustomerErrors.EmailTaken);   // the unique index is the real guarantee
}
```

### Factories and specifications

Use a static factory on the aggregate for creation from values (`Order.Draft` above). Use a separate factory class only when assembly needs collaborators, and return `Result<T>`. Do not expose the constructor publicly: a `new Order()` would skip rules and the creation event.

A specification gives a reusable condition a name from the language. Keep it an expression tree so EF Core translates it to SQL.

```csharp
public abstract class Specification<T>
{
    public abstract Expression<Func<T, bool>> ToExpression();
    public bool IsSatisfiedBy(T candidate) => ToExpression().Compile()(candidate);
    public static implicit operator Expression<Func<T, bool>>(Specification<T> spec) => spec.ToExpression();
}

public sealed class OverdueOrders(DateTimeOffset now, TimeSpan grace) : Specification<Order>
{
    public override Expression<Func<Order, bool>> ToExpression()
    {
        var cutoff = now - grace;                          // captured as a parameter, not re-read per row
        return o => o.Status == OrderStatus.Submitted && o.SubmittedAt < cutoff;
    }
}

var overdue = await db.Orders.Where(new OverdueOrders(clock.GetUtcNow(), TimeSpan.FromDays(3))).ToListAsync(ct);
```

Combining specifications needs an expression visitor that rewrites parameters; compose with plain `.Where().Where()` until that earns its keep. For read lists, project to DTOs instead of loading aggregates; see [cqrs](cqrs.md) and [repository](repository.md).

## Persistence with EF Core

Mapping lives in infrastructure; the domain has no EF types. For PostgreSQL specifics (naming, `NpgsqlDataSource`, retries, migrations) see [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md).

| Domain concept | EF Core mapping | Note |
| --- | --- | --- |
| Aggregate root | Entity with `ToTable` | One table per root |
| Child entity | `HasMany` plus `AutoInclude` | Aggregate loads whole; children never queried alone |
| Multi-field value object | `ComplexProperty` | Columns in the owner's table, value semantics, no hidden key |
| Single-field value object | `HasConversion` | One column of the underlying type |
| Strongly-typed ID | Value converter registered as a convention | One line per ID type |
| Read-only collection | Backing field, `PropertyAccessMode.Field` | EF fills the private list |
| Enum | `HasConversion<string>()` | Readable data, safe to reorder |
| Concurrency | `uint` `xmin`, `IsRowVersion()` | Detects lost updates |
| Domain events | `Ignore` | Not persisted |

Owned entity types are entity types with a hidden key and identity semantics. Complex types have value semantics and fit value objects better; EF Core 10 adds optional and JSON-mapped complex types.

```csharp
public sealed class OrderIdConverter() : ValueConverter<OrderId, Guid>(id => id.Value, v => new OrderId(v));
public sealed class CustomerIdConverter() : ValueConverter<CustomerId, Guid>(id => id.Value, v => new CustomerId(v));
public sealed class ProductIdConverter() : ValueConverter<ProductId, Guid>(id => id.Value, v => new ProductId(v));

public sealed class OrderingDbContext(DbContextOptions<OrderingDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrderingDbContext).Assembly);

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<OrderId>().HaveConversion<OrderIdConverter>();
        configurationBuilder.Properties<CustomerId>().HaveConversion<CustomerIdConverter>();
        configurationBuilder.Properties<ProductId>().HaveConversion<ProductIdConverter>();
    }
}

public sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("orders");
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();               // IDs are created in the domain
        builder.Property(o => o.Currency).HasMaxLength(3).IsFixedLength();
        builder.Property(o => o.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(o => o.Version).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();

        builder.ComplexProperty(o => o.ShippingAddress, a =>
        {
            a.Property(x => x.Street).HasColumnName("ship_street").HasMaxLength(200);
            a.Property(x => x.City).HasColumnName("ship_city").HasMaxLength(100);
            a.Property(x => x.PostalCode).HasColumnName("ship_postal_code").HasMaxLength(20);
            a.Property(x => x.Country).HasColumnName("ship_country").HasMaxLength(2).IsFixedLength();
        });

        builder.HasMany(o => o.Lines).WithOne().HasForeignKey("order_id").OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(o => o.Lines).UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();

        builder.Ignore(o => o.DomainEvents);
        builder.Ignore(o => o.Total);                                     // computed
        builder.HasIndex(o => new { o.CustomerId, o.CreatedAt });
    }
}

public sealed class OrderLineConfiguration : IEntityTypeConfiguration<OrderLine>
{
    public void Configure(EntityTypeBuilder<OrderLine> builder)
    {
        builder.ToTable("order_lines");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.ProductName).HasMaxLength(200).IsRequired();
        builder.ComplexProperty(l => l.UnitPrice, m =>
        {
            m.Property(x => x.Amount).HasColumnName("unit_price").HasPrecision(18, 2);
            m.Property(x => x.Currency).HasColumnName("unit_currency").HasMaxLength(3).IsFixedLength();
        });
        builder.Ignore(l => l.LineTotal);
    }
}
```

Register the interceptor from DI, because it takes scoped dependencies. Do not combine it with `AddDbContextPool`: pooled contexts outlive the scope.

```csharp
services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
services.AddScoped<IDomainEventHandler<OrderSubmitted>, OrderSubmittedHandler>();
services.AddScoped<DispatchDomainEventsInterceptor>();
services.AddDbContext<OrderingDbContext>((sp, options) => options
    .UseNpgsql(configuration.GetConnectionString("Database"))
    .AddInterceptors(sp.GetRequiredService<DispatchDomainEventsInterceptor>()));
```

### Use case and HTTP mapping

Load the whole aggregate, call one method, save once, and map `Error.Type` to HTTP once at the edge. See [problem-details](../../dotnet-api/references/problem-details.md).

```csharp
public sealed class SubmitOrderHandler(OrderingDbContext db, TimeProvider clock)
{
    public async Task<Result> HandleAsync(OrderId id, CancellationToken ct)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return Result.Failure(OrderErrors.NotFound);

        var submitted = order.Submit(clock.GetUtcNow());
        if (submitted.IsFailure) return submitted;

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(Error.Conflict("Orders.Concurrency", "The order changed. Reload and retry."));
        }

        return Result.Success();
    }
}

public static class ResultExtensions
{
    public static IResult ToProblem(this Error error) => TypedResults.Problem(
        statusCode: error.Type switch
        {
            ErrorType.Validation => StatusCodes.Status400BadRequest,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        },
        title: error.Code,
        detail: error.Description);
}

app.MapPost("/orders/{id:guid}/submit", async Task<IResult> (Guid id, SubmitOrderHandler handler, CancellationToken ct) =>
{
    var result = await handler.HandleAsync(new OrderId(id), ct);
    return result.IsFailure ? result.Error.ToProblem() : TypedResults.NoContent();
});
```

## Testing

Aggregates are plain classes: no database, mocks, or framework. Assert on state, `Result`, and `DomainEvents`. See [unit-testing](../../dotnet-testing/references/unit-testing.md).

```csharp
public sealed class OrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly Address Home = Address.Create("1 Main St", "Lisbon", "1000-001", "PT").Value;

    private static Order NewDraft() => Order.Draft(CustomerId.New(), Home, "EUR", Now).Value;
    private static Money Eur(decimal amount) => Money.Create(amount, "EUR").Value;

    [Fact]
    public void Draft_raises_OrderDrafted()
    {
        var order = NewDraft();

        Assert.Equal(OrderStatus.Draft, order.Status);
        Assert.Single(order.DomainEvents.OfType<OrderDrafted>());
    }

    [Fact]
    public void AddLine_merges_the_same_product()
    {
        var order = NewDraft();
        var product = ProductId.New();

        order.AddLine(product, "Pen", Eur(2m), 2);
        order.AddLine(product, "Pen", Eur(2m), 3);

        Assert.Equal(5, Assert.Single(order.Lines).Quantity);
        Assert.Equal(Eur(10m), order.Total);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(Order.MaxQuantityPerLine + 1)]
    public void AddLine_rejects_quantity_out_of_range(int quantity)
    {
        var order = NewDraft();

        var result = order.AddLine(ProductId.New(), "Pen", Eur(2m), quantity);

        Assert.Equal(OrderErrors.InvalidQuantity, result.Error);
        Assert.Empty(order.Lines);
    }

    [Fact]
    public void Submit_requires_a_line()
    {
        Assert.Equal(OrderErrors.Empty, NewDraft().Submit(Now).Error);
    }

    [Fact]
    public void Submit_changes_state_and_raises_one_event_with_the_total()
    {
        var order = NewDraft();
        order.AddLine(ProductId.New(), "Pen", Eur(2.50m), 4);

        var result = order.Submit(Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(OrderStatus.Submitted, order.Status);
        Assert.Equal(Eur(10m), Assert.Single(order.DomainEvents.OfType<OrderSubmitted>()).Total);
    }

    [Fact]
    public void A_failed_call_leaves_the_aggregate_unchanged()
    {
        var order = NewDraft();
        order.AddLine(ProductId.New(), "Pen", Eur(2m), 1);
        order.Submit(Now);
        order.ClearDomainEvents();

        var result = order.AddLine(ProductId.New(), "Ink", Eur(5m), 1);

        Assert.True(result.IsFailure);
        Assert.Single(order.Lines);
        Assert.Empty(order.DomainEvents);
    }
}

public sealed class MoneyTests
{
    [Fact]
    public void Equal_values_are_equal() =>
        Assert.Equal(Money.Create(10m, "eur").Value, Money.Create(10m, "EUR").Value);

    [Theory]
    [InlineData(-0.01, "EUR")]
    [InlineData(1, "EU")]
    [InlineData(1, "E1R")]
    public void Create_rejects_invalid_input(decimal amount, string currency) =>
        Assert.True(Money.Create(amount, currency).IsFailure);
}

public sealed class DomainArchitectureTests
{
    [Fact]
    public void Domain_assembly_has_no_infrastructure_references()
    {
        var referenced = typeof(Order).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();

        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", referenced);
        Assert.DoesNotContain("Microsoft.AspNetCore.Http.Abstractions", referenced);
    }
}
```

Mapping bugs (missing converter, wrong column, no concurrency token) appear only against a real database. Run PostgreSQL in a container; see [integration-testing](../../dotnet-testing/references/integration-testing.md). `PostgresFixture` and `CreateContext` below are helpers you write around Testcontainers.

```csharp
public sealed class OrderPersistenceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Order_round_trips_with_lines_value_objects_and_typed_ids()
    {
        var order = Order.Draft(CustomerId.New(), Address.Create("1 Main St", "Lisbon", "1000-001", "PT").Value, "EUR", DateTimeOffset.UtcNow).Value;
        order.AddLine(ProductId.New(), "Pen", Money.Create(2.5m, "EUR").Value, 4);

        await using (var write = fixture.CreateContext())
        {
            write.Orders.Add(order);
            await write.SaveChangesAsync();
        }

        await using var read = fixture.CreateContext();
        var loaded = await read.Orders.SingleAsync(o => o.Id == order.Id);

        Assert.Equal("Lisbon", loaded.ShippingAddress.City);
        Assert.Equal(Money.Create(10m, "EUR").Value, loaded.Total);
    }

    [Fact]
    public async Task Concurrent_updates_are_detected()
    {
        var id = await fixture.SeedSubmittableOrderAsync();
        await using var first = fixture.CreateContext();
        await using var second = fixture.CreateContext();
        var a = await first.Orders.SingleAsync(o => o.Id == id);
        var b = await second.Orders.SingleAsync(o => o.Id == id);

        a.Submit(DateTimeOffset.UtcNow);
        await first.SaveChangesAsync();

        b.Cancel("late", DateTimeOffset.UtcNow);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }
}
```

## Critical Rules

1. **Expose state with `private set`; change it only through aggregate methods.** Otherwise any caller skips the rules.
2. **Create aggregates through a static factory.** One place validates, assigns the ID, and raises the creation event.
3. **Check first, then mutate.** A failed call must leave the aggregate unchanged.
4. **One aggregate per transaction.** Cross-aggregate work flows through events; large transactions cause contention and unclear ownership.
5. **Reference other aggregates by ID.** Object references drag a second aggregate into the boundary.
6. **Keep aggregates small.** Large ones load slowly and conflict under concurrency.
7. **Wrap primitives that have rules in value objects** with get-only properties, a private constructor, and `Create` returning `Result<T>`.
8. **`Result` for expected business failures, exceptions for bugs.** Mixing them hides failures or turns normal flow into exception handling.
9. **Raise domain events inside the aggregate, in the past tense.**
10. **Cross a process boundary only through an outbox.** A direct publish after `SaveChanges` can lose the event; before it, can announce a rolled-back change.
11. **No wall clock in the domain.** Pass `DateTimeOffset` in so tests control time.
12. **Domain code references no framework.** Enforce it with an architecture test.
13. **Add a concurrency token to each root** and handle `DbUpdateConcurrencyException` as a conflict.
14. **Back every uniqueness rule with a database constraint.** An application check races.
15. **Spend DDD on the core subdomain only.** Keep the rest simple.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: public setter lets callers skip every rule
public OrderStatus Status { get; set; }
order.Status = OrderStatus.Paid;

// ✅ CORRECT: state changes only through an intention-revealing method
public Result MarkPaid(DateTimeOffset now)
{
    if (Status != OrderStatus.Submitted) return Result.Failure(OrderErrors.InvalidStatus(Status));
    Status = OrderStatus.Paid;
    return Result.Success();
}

// ❌ WRONG: anemic model, the rule sits in a service and any other caller bypasses it
public void Submit(Order order) { if (order.Lines.Count == 0) throw new InvalidOperationException(); order.Status = OrderStatus.Submitted; }

// ✅ CORRECT: the rule lives with the data it protects
public Result Submit(DateTimeOffset now) { if (_lines.Count == 0) return Result.Failure(OrderErrors.Empty); Status = OrderStatus.Submitted; return Result.Success(); }

// ❌ WRONG: aggregate holds another aggregate by object, one transaction spans both
public Customer Customer { get; private set; } = null!;

// ✅ CORRECT: reference by ID
public CustomerId CustomerId { get; private set; }

// ❌ WRONG: mutable list exposed, callers add lines and skip the line limit
public List<OrderLine> Lines { get; } = [];

// ✅ CORRECT: private list, read-only view, mutation through the root
private readonly List<OrderLine> _lines = [];
public IReadOnlyCollection<OrderLine> Lines => _lines.AsReadOnly();

// ❌ WRONG: wall clock in the domain, tests cannot control it
SubmittedAt = DateTimeOffset.UtcNow;

// ✅ CORRECT: the caller supplies the time from TimeProvider
public Result Submit(DateTimeOffset now) { /* ... */ SubmittedAt = now; /* ... */ }

// ❌ WRONG: exception for an expected business outcome, every caller needs try/catch
if (quantity > stock) throw new OutOfStockException(productId);

// ✅ CORRECT: failure in the signature, mapped to 409 once at the edge
if (quantity > stock) return Result.Failure(CatalogErrors.OutOfStock(productId));

// ❌ WRONG: positional record exposes a public constructor, anyone can build an invalid value
public sealed record Money(decimal Amount, string Currency);
var broken = new Money(-5, "");

// ✅ CORRECT: private constructor, get-only properties, validating factory
public static Result<Money> Create(decimal amount, string currency) { /* validate */ return new Money(amount, currency); }

// ❌ WRONG: publish after SaveChanges, a crash between the two loses the event
await db.SaveChangesAsync(ct);
await bus.PublishAsync(new OrderSubmittedV1(/* ... */), ct);

// ✅ CORRECT: store the integration event in an outbox in the same transaction, relay later
db.OutboxMessages.Add(OutboxMessage.From(new OrderSubmittedV1(/* ... */)));
await db.SaveChangesAsync(ct);

// ❌ WRONG: domain entity returned from the API, couples clients to the model
app.MapGet("/orders/{id:guid}", async (Guid id, OrderingDbContext db) => await db.Orders.FindAsync(new OrderId(id)));

// ✅ CORRECT: project to a response record at the edge
app.MapGet("/orders/{id:guid}", async (Guid id, OrderingDbContext db, CancellationToken ct) =>
    await db.Orders.AsNoTracking().Where(o => o.Id == new OrderId(id))
        .Select(o => new OrderResponse(o.Id.Value, o.Status.ToString(), o.Lines.Count)).FirstOrDefaultAsync(ct));

// ❌ WRONG: one model for every context, a "Product" with catalog, shipping, and billing fields
public sealed class Product { /* 80 fields */ }

// ✅ CORRECT: a model per bounded context, linked by ID
namespace Catalog { public sealed class Product { /* descriptions, images */ } }
namespace Shipping { public sealed class Parcel { /* weight, dimensions */ } }

// ❌ WRONG: uniqueness checked only in code, two parallel requests both pass
if (!await db.Customers.AnyAsync(c => c.Email == email, ct)) db.Customers.Add(customer);

// ✅ CORRECT: early check for a friendly error, unique index as the guarantee, violation handled
builder.HasIndex(c => c.Email).IsUnique();
```

## Agent Gotchas

1. Agents create classes with public getters and setters plus a `Service`, and call it DDD. That is an anemic model; put behavior on the aggregate.
2. Agents add `IRepository<T>` per entity, including children. Repositories exist per aggregate root, and `DbContext` already acts as unit of work; see [repository](repository.md).
3. Agents omit the private parameterless constructor and field access, so EF fails to materialize the aggregate or the read-only collection stays empty.
4. Agents expose `DbSet<OrderLine>` and query children alone. Reach children through the root.
5. Agents use `DateTime.UtcNow` in domain code, which blocks deterministic tests.
6. Agents make domain events MediatR `INotification`, which couples the domain to the mediator package.
7. Agents publish integration events from handlers after `SaveChanges`; that is not atomic. Use an outbox.
8. Agents give value objects `init` properties, so `with` bypasses validation. Use get-only properties.
9. Agents put FluentValidation or data annotations in the domain. Edge validation belongs at the boundary; see [fluent-validation](../../dotnet-api/references/fluent-validation.md).
10. Agents write `UseXminAsConcurrencyToken()`, which was removed. Use a `uint` property with `IsRowVersion()` and an explicit `xmin` column name.
11. Agents use `OwnsMany`/`OwnsOne` for every value object. Prefer `ComplexProperty` for value semantics.
12. Agents build one big aggregate to avoid boundary decisions. Ask which invariant needs two objects in one transaction; if none, split.
13. Agents throw for expected failures and return 500. Map `Result` and `Error` to `ProblemDetails`.
14. Agents name methods `Update`, `Set`, `Process`. Use the business verbs.
15. Agents apply DDD to CRUD tables. Check the subdomain first; see [data-entity](data-entity.md).

## Prerequisites

| Item | Version |
| --- | --- |
| .NET SDK | 10.0 (C# 14) |
| Microsoft.EntityFrameworkCore | 10.0.x |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.x |
| xunit or xunit.v3 | 2.9.x or 3.x |
| Testcontainers.PostgreSql | 4.x (persistence tests) |

`Guid.CreateVersion7()` needs .NET 9 or later. Complex types are stable since EF Core 8; optional and JSON-mapped complex types arrive in EF Core 10.

## Knowledge Sources

- Microsoft Learn, ".NET Microservices: Architecture for containerized .NET applications": DDD-oriented microservice layers, domain model, aggregates, value objects, domain events (before or after commit), and domain-layer validations. Used for aggregate boundaries, child encapsulation, and dispatch strategies.
- Microsoft Learn, "Use tactical DDD to design microservices" and the EF Core "Complex types" and "Owned entity types" pages: definitions, identity semantics, and EF Core 10 additions.
- Eric Evans, *Domain-Driven Design*: ubiquitous language, bounded context, context map, anti-corruption layer, aggregates, factories.
- Martin Fowler: bounded context, aggregate, and anemic domain model articles.
- Vladimir Khorikov (Enterprise Craftsmanship): always-valid model, value objects versus entities, deliberate domain event dispatch.
- meysamhadeli/booking-modular-monolith: DDD modelling inside modules (specific patterns unverified).
- Jimmy Bogard: intention-revealing aggregate methods and event dispatch around `SaveChanges`.

Not independently verified: Vaughn Vernon's aggregate rules (applied from memory); constructor binding of get-only complex types in EF Core 10 (examples add a private parameterless constructor, which works across versions); the `PostgresErrorCodes.UniqueViolation` constant name for your Npgsql version; the `HasColumnName("xmin")` plus snake-case interaction (see [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md)); `AutoInclude` with field access on an `IReadOnlyCollection<T>` navigation.

## Related Skills

- [data-entity](data-entity.md) - Simple entities for CRUD and reference data
- [clean-architecture](clean-architecture.md) - Layering that keeps the domain free of infrastructure
- [vertical-slice-architecture](vertical-slice-architecture.md) - Feature folders that call aggregates
- [cqrs](cqrs.md) - Commands go through aggregates, queries bypass them
- [repository](repository.md) - Loading and saving aggregates
- [event-driven-architecture](event-driven-architecture.md) - Integration events, outbox, idempotent consumers
- [modular-monolith](modular-monolith.md) - Bounded contexts as modules
- [microservice](microservice.md) - Bounded contexts as services
- [mediatr](../../dotnet-api/references/mediatr.md) - Commands and notifications
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - PostgreSQL mapping, xmin, interceptors
- [fluent-validation](../../dotnet-api/references/fluent-validation.md) - Edge validation
- [problem-details](../../dotnet-api/references/problem-details.md) - Mapping `Error` to HTTP
- [unit-testing](../../dotnet-testing/references/unit-testing.md) - Testing aggregates
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Persistence tests with real PostgreSQL

## References

- [Microsoft Learn: DDD and CQRS patterns for microservices](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/)
- [Microsoft Learn: Domain events, design and implementation](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/domain-events-design-implementation)
- [Microsoft Learn: Design validations in the domain model layer](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/domain-model-layer-validations)
- [Microsoft Learn: Use tactical DDD to design microservices](https://learn.microsoft.com/en-us/azure/architecture/microservices/model/tactical-domain-driven-design)
- [EF Core: Complex types](https://learn.microsoft.com/en-us/ef/core/modeling/complex-types)
- [EF Core: Owned entity types](https://learn.microsoft.com/en-us/ef/core/modeling/owned-entities)
- [Martin Fowler: Anemic Domain Model](https://martinfowler.com/bliki/AnemicDomainModel.html)
- [Martin Fowler: Bounded Context](https://martinfowler.com/bliki/BoundedContext.html)
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith)
- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices)
