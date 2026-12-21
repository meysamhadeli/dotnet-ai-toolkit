| Field | Value |
| --- | --- |
| name | records |
| description | Records in C# 14+ and .NET 10+: choosing class, record, record struct, readonly record struct, or struct; positional and nominal records; value equality and with-expressions; record inheritance; shallow immutability and collection equality; DTOs, entities, and value objects with enforced invariants. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | System.Diagnostics.CodeAnalysis (shared framework), xunit |
| source | Microsoft Learn - records, record structs, struct design; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Records

## Overview

A record is a type whose identity is its data. The compiler generates value equality, `GetHashCode`, `ToString`, a copy constructor for `with`, and (for positional records) a constructor and `Deconstruct`. Records are the right default for messages, DTOs, and value objects. Entities with identity and behavior stay classes.

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| HTTP request or response DTO, integration event | `sealed record` | Immutable, value equality |
| Entity with identity and behavior (Order, Customer) | `sealed class` | Identity equality, controlled mutation |
| Value object with validation (Email, Money) | Sealed `record` with private constructor, or `readonly record struct` | Value semantics and enforced invariants |
| Small immutable value on a hot path | `readonly record struct` | No heap allocation |
| Type needs inheritance with shared state | `class` | Records inherit only from records |
| Dictionary key or set item | `record` or `record struct` | Correct equality |

## Quick Reference

| Concern | Syntax | Notes |
| --- | --- | --- |
| Positional | `record Dto(long Id, string Name);` | Constructor, properties, `Deconstruct` |
| Nominal | `record Dto { public required string Name { get; init; } }` | Object initializer, many members |
| Copy with change | `dto with { Name = "x" }` | Shallow copy |
| Value struct | `readonly record struct Point(int X, int Y);` | Immutable value type |
| Seal | `sealed record` | Avoids subtype equality surprises |

## Positional and Nominal Records

```csharp
// Positional: small, stable shapes
public sealed record CustomerDto(long Id, string Name, string Country);

// Nominal with required members: many fields or optional fields
public sealed record PlaceOrderRequest
{
    public required string Number { get; init; }
    public required IReadOnlyList<OrderLineRequest> Lines { get; init; }
    public string? Note { get; init; }
}

public sealed record OrderLineRequest(string Sku, int Quantity);
```

Use positional for up to about four members. Use nominal with `required` for larger shapes or when JSON property names matter at the call site. Positional parameters accept attributes: `[property: JsonPropertyName("customer_id")] long CustomerId`.

## Value Equality and `with`

```csharp
var a = new CustomerDto(1, "Ada", "UK");
var b = new CustomerDto(1, "Ada", "UK");

Console.WriteLine(a == b);                 // True
Console.WriteLine(ReferenceEquals(a, b));  // False

var moved = a with { Country = "US" };     // a is unchanged
```

`with` calls the generated copy constructor and then sets the listed `init` properties.

## Inheritance

Records inherit only from records. Equality includes the runtime type through an `EqualityContract`, so a base and derived instance with identical members are not equal.

```csharp
public record Notification(string Recipient);
public sealed record EmailNotification(string Recipient, string Subject) : Notification(Recipient);

Notification plain = new("ada@example.com");
Notification email = new EmailNotification("ada@example.com", "Hi");
Console.WriteLine(plain == email);         // False
```

Seal leaf records. Keep hierarchies shallow.

## Shallow Immutability and Collections

`init` stops reassignment of a property, not mutation of the object it refers to. Equality compares collection references.

```csharp
public sealed record ListBasket(string Id, List<string> Items);

var a = new ListBasket("1", ["apple"]);
var b = a with { Id = "2" };
b.Items.Add("pear");
Console.WriteLine(a.Items.Count);          // 2: the list is shared
```

Expose read-only collections and define content equality when value semantics are intended:

```csharp
public sealed record Basket
{
    public required string Id { get; init; }
    public IReadOnlyList<string> Items { get; init; } = [];

    public bool Equals(Basket? other) =>
        other is not null && Id == other.Id && Items.SequenceEqual(other.Items);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id);
        foreach (var item in Items) hash.Add(item);
        return hash.ToHashCode();
    }
}
```

When you define `Equals(T?)`, override `GetHashCode` to match. To change contents, build a new list: `basket with { Items = [.. basket.Items, "pear"] }`.

## Record Structs

```csharp
public readonly record struct Point(int X, int Y);
public record struct Counter(int Value);   // mutable: avoid unless needed
```

Prefer `readonly record struct`. A mutable `record struct` copies on assignment and hides bugs. A struct always has a `default` value, so enforce invariants where values are created.

## DTOs, Entities, and Value Objects

| Kind | Identity | Mutability | Type | Equality |
| --- | --- | --- | --- | --- |
| DTO, message, event | None | Immutable | `sealed record` | By value |
| Entity | `Id` | Through methods | `sealed class` | By identity |
| Value object | None | Immutable | `sealed record` or `readonly record struct` | By value |

### Value object with enforced invariants

A positional record exposes a public constructor, which bypasses validation. Use a private constructor and a factory:

```csharp
using System.Diagnostics.CodeAnalysis;

public sealed record Email
{
    public string Value { get; }

    private Email(string value) => Value = value;

    public static bool TryCreate(string? input, [NotNullWhen(true)] out Email? email)
    {
        email = null;
        if (string.IsNullOrWhiteSpace(input) || !input.Contains('@') || input.Length > 254)
            return false;

        email = new Email(input.Trim().ToLowerInvariant());
        return true;
    }

    public override string ToString() => Value;
}

public readonly record struct Money(decimal Amount, string Currency)
{
    public Money Add(Money other) =>
        Currency == other.Currency
            ? this with { Amount = Amount + other.Amount }
            : throw new InvalidOperationException($"Cannot add {other.Currency} to {Currency}");
}
```

`with` uses the copy constructor and can bypass the factory. For value objects, keep validation in the factory and avoid `with` on them.

### Entity as a class

```csharp
public sealed class Order
{
    private readonly List<OrderLine> _lines = [];

    private Order(string number) => Number = number;

    public long Id { get; private set; }
    public string Number { get; private set; }
    public OrderStatus Status { get; private set; } = OrderStatus.Pending;
    public IReadOnlyList<OrderLine> Lines => _lines;

    public static Order Create(string number) => new(number);

    public void AddLine(string sku, int quantity)
    {
        if (Status != OrderStatus.Pending) throw new InvalidOperationException("Order is closed");
        _lines.Add(new OrderLine(sku, quantity));
    }
}

public enum OrderStatus { Pending, Paid, Shipped, Cancelled }
public sealed record OrderLine(string Sku, int Quantity);
```

Records with `{ get; init; }` on entities invite `with` copies that share an `Id` and break change tracking.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: record as EF entity; with-copies share Id and bypass tracking
public record OrderEntity(long Id, string Number);

// ✅ CORRECT: class with identity and methods
public sealed class OrderEntity { public long Id { get; private set; } public string Number { get; private set; } = ""; }

// ❌ WRONG: public positional constructor bypasses validation
public sealed record Email(string Value);
var bad = new Email("not-an-email");

// ✅ CORRECT: private constructor and validating factory (see Email above)

// ❌ WRONG: list in a record compares by reference
var same = new ListBasket("1", ["a"]) == new ListBasket("1", ["a"]);   // False

// ✅ CORRECT: custom equality over contents (see Basket above)

// ❌ WRONG: mutable struct inside a foreach does not change the list element
public struct Counter { public int Value; }
foreach (var c in counters) c.Value++;

// ✅ CORRECT: immutable struct with with-expressions
public readonly record struct Counter(int Value);
counters[i] = counters[i] with { Value = counters[i].Value + 1 };

// ❌ WRONG: mutable DTO for convenience
public record OrderDto { public string Number { get; set; } = ""; }

// ✅ CORRECT: init-only and required
public sealed record OrderDto { public required string Number { get; init; } }
```

## Agent Gotchas

1. Agents declare EF entities as `record` types because records look modern. Keep entities as classes.
2. Agents assume record equality compares list contents; it compares references.
3. Agents use plain `record struct` (mutable) when they mean `readonly record struct`.
4. Agents leave records unsealed, which makes subtype equality subtle.
5. Agents expect `with` to deep copy; it copies shallowly.
6. Agents add validation in a positional record body and leave the public constructor open.
7. Agents override `Equals` on a record and forget `GetHashCode`, breaking dictionaries and sets.

## Prerequisites

- .NET 10+ SDK with C# 14++

## Knowledge Sources

Paraphrased from Microsoft Learn: "Records", "Record structs", and "Choosing between class and struct". Not independently verified here: exact compiler-generated members for every record shape; confirm with the SDK you install.

## Related Skills

- [pattern-matching](pattern-matching.md) - Switch expressions over record hierarchies
- [collections](collections.md) - Records as dictionary and set keys
- [nullable-reference-types](nullable-reference-types.md) - `required` members and null patterns
- [data-entity](../../dotnet-software-architecture/references/data-entity.md) - Entities versus value objects
- [ddd](../../dotnet-software-architecture/references/ddd.md) - Value objects and aggregates
- [minimal-api-endpoint](../../dotnet-api/references/minimal-api-endpoint.md) - Request and response records

## References

- [Microsoft Learn: Records](https://learn.microsoft.com/dotnet/csharp/language-reference/builtin-types/record)
- [Microsoft Learn: Choosing between class and struct](https://learn.microsoft.com/dotnet/standard/design-guidelines/choosing-between-class-and-struct)
