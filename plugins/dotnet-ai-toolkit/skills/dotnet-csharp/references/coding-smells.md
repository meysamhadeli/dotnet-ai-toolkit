| Field | Value |
| --- | --- |
| name | coding-smells |
| description | Code smells in C# 14+ and .NET 10+ codebases: long method, god class, primitive obsession, feature envy, long parameter list, data clumps, shotgun surgery, speculative generality, and magic values, with detection signals, refactoring fixes, and guidance on when a smell is acceptable. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Roslyn analyzers (optional), xunit |
| source | Martin Fowler and Kent Beck, Refactoring catalog (paraphrased); Microsoft Learn code quality guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Coding Smells

## Overview

A code smell is a symptom in code that usually signals a deeper design problem. Smells are not bugs; code can work and still smell. Use the smell name as a shared vocabulary in reviews, then apply a named refactoring. Refactor behind tests and keep behavior unchanged.

## Decision Guide

| Smell | Signal | Refactoring |
| --- | --- | --- |
| Long method | Scrolling needed; several levels of nesting | Extract method |
| God class | Many unrelated fields and methods | Extract class |
| Primitive obsession | `string` or `int` carrying domain rules | Value object or record |
| Feature envy | Method uses another class's data more than its own | Move method |
| Long parameter list | Five or more parameters | Parameter object |
| Data clumps | Same three values travel together | Extract class |
| Shotgun surgery | One change touches many files | Move or inline to one owner |
| Speculative generality | Abstraction with one caller | Inline |
| Magic values | Literals with unclear meaning | Named constant or enum |
| Switch on type | `switch` over a type field | Polymorphism or pattern match |
| Resource leak | `IDisposable` created without `using` or never disposed | `using` declaration or owner disposes |
| Swallowed exception | Empty `catch`, `throw ex;`, or catching `Exception` | Log and rethrow with `throw;`, or catch specific types |
| Event leak | Subscribe without unsubscribe | Unsubscribe in `Dispose()` |
| Multiple enumeration | Same query enumerated twice | Materialize once |
| Warning suppression | Null event invoke or dummy variable to silence a warning | Fix the cause; narrow suppression or discard |
| Deep nesting | More than 3 levels of indentation | Guard clauses with early return |
| Unsafe event raise | `Event(...)` without `?.`, or raised from a constructor | Raise with `?.Invoke` from a fully initialized instance |

## Quick Reference

| Metric signal | Typical threshold (team tunes) |
| --- | --- |
| Method length | More than 40 lines or more than one screen |
| Nesting depth | More than 3 levels |
| Parameter count | More than 4 |
| Class size | Several unrelated responsibilities |
| Cyclomatic complexity | Analyzer `CA1502` or team limit |

Thresholds are heuristics. Use them to find candidates, then read the code.

## Long Method

```csharp
// ❌ WRONG: validation, pricing, and persistence in one method
public async Task<Receipt> CheckoutAsync(Cart cart, CancellationToken ct)
{
    if (cart.Lines.Count == 0) throw new InvalidOperationException("Empty");
    if (cart.Customer is null) throw new InvalidOperationException("No customer");
    decimal total = 0;
    foreach (var line in cart.Lines)
    {
        var price = line.Product.Price;
        if (line.Quantity > 10) price *= 0.9m;
        total += price * line.Quantity;
    }
    // ... 40 more lines of tax, persistence, and email
}

// ✅ CORRECT: one level of abstraction per method
public async Task<Receipt> CheckoutAsync(Cart cart, CancellationToken ct)
{
    EnsureCheckoutable(cart);
    var total = PriceCart(cart);
    return await SaveReceiptAsync(cart, total, ct);
}
```

Extract by intent, not by line count. Name the extracted method after what it does.

## God Class

A class that holds many responsibilities changes for every requirement. Split it by reason to change (see [solid-principles](solid-principles.md)).

```csharp
// ❌ WRONG: UserManager owns auth, profile, email, and reporting
public sealed class UserManager
{
    public bool Login(string user, string pwd) { /* ... */ }
    public void UpdateAddress(User u, Address a) { /* ... */ }
    public void SendWelcomeEmail(User u) { /* ... */ }
    public Report MonthlyActivity() { /* ... */ }
}

// ✅ CORRECT: one class per responsibility
public sealed class Authenticator { public bool Login(string user, string pwd) => /* ... */ false; }
public sealed class ProfileService { public void UpdateAddress(User u, Address a) { /* ... */ } }
public sealed class WelcomeMailer { public Task SendAsync(User u, CancellationToken ct) => Task.CompletedTask; }
```

## Primitive Obsession

Strings and integers hide rules. Wrap them so the compiler enforces validity.

```csharp
// ❌ WRONG: nothing stops a card number from being passed as an email
public void Send(string email, string body) { }

// ✅ CORRECT: a value type that validates on construction
public readonly record struct EmailAddress
{
    public string Value { get; }
    public EmailAddress(string value)
    {
        if (!value.Contains('@')) throw new ArgumentException("Invalid email", nameof(value));
        Value = value;
    }
    public override string ToString() => Value;
}

public void Send(EmailAddress email, string body) { }
```

See [records](records.md) for value objects.

## Feature Envy

A method that reads another object's fields repeatedly usually belongs on that object.

```csharp
// ❌ WRONG: Invoice reaches into Customer to compute a discount
public decimal Discount(Invoice invoice) =>
    invoice.Customer.Tier == CustomerTier.Gold && invoice.Customer.YearsActive > 5 ? 0.1m : 0m;

// ✅ CORRECT: the customer answers the question about itself
public sealed class Customer
{
    public CustomerTier Tier { get; init; }
    public int YearsActive { get; init; }
    public decimal DiscountRate => Tier == CustomerTier.Gold && YearsActive > 5 ? 0.1m : 0m;
}
```

## Long Parameter List and Data Clumps

```csharp
// ❌ WRONG: the same three values appear in many signatures
public void Ship(string street, string city, string postalCode, string country) { }
public void Bill(string street, string city, string postalCode, string country) { }

// ✅ CORRECT: one parameter object
public sealed record PostalAddress(string Street, string City, string PostalCode, string Country);

public void Ship(PostalAddress address) { }
public void Bill(PostalAddress address) { }
```

## Shotgun Surgery

When one business rule change touches many classes, the rule is scattered. Consolidate it in one owner, for example a single `TaxCalculator`, and have callers use it. The inverse, divergent change (one class changes for many reasons), is fixed by splitting the class.

## Speculative Generality

```csharp
// ❌ WRONG: interface and base class for a single implementation no one extends
public interface IGreeter { string Greet(string name); }
public abstract class GreeterBase : IGreeter { public abstract string Greet(string name); }
public sealed class Greeter : GreeterBase { public override string Greet(string name) => $"Hi {name}"; }

// ✅ CORRECT: the concrete class until variation exists
public sealed class Greeter
{
    public string Greet(string name) => $"Hi {name}";
}
```

## Magic Values

```csharp
// ❌ WRONG
if (order.Total > 500 && order.Status == 3) ApplyBonus();

// ✅ CORRECT
public enum OrderStatus { Pending, Paid, Shipped, Delivered }
private const decimal BonusThreshold = 500m;

if (order.Total > BonusThreshold && order.Status == OrderStatus.Shipped) ApplyBonus();
```

## Switch on Type

```csharp
// ❌ WRONG: type switch repeated across the codebase
public decimal Fee(Payment p) => p switch
{
    CardPayment => 0.02m,
    BankTransfer => 0.0m,
    _ => throw new InvalidOperationException()
};

// ✅ CORRECT: the payment type owns its fee, or use one exhaustive match in one place
public abstract record Payment { public abstract decimal Fee { get; } }
public sealed record CardPayment : Payment { public override decimal Fee => 0.02m; }
public sealed record BankTransfer : Payment { public override decimal Fee => 0m; }
```

A single exhaustive `switch` expression in one place is fine. The smell is the same switch repeated in several places.

## Resource, Exception, Event, and LINQ Smells

| Smell | Why harmful | Fix | Rule | See |
| --- | --- | --- | --- | --- |
| Missing `using` on a disposable local | Leaks sockets, files, or connections | `using` declaration | CA2000 | [resources-and-disposal](resources-and-disposal.md) |
| Undisposed `IDisposable` field | Holder never releases the resource | Implement `IDisposable`; dispose the field | CA2213 | [resources-and-disposal](resources-and-disposal.md) |
| Disposing an injected service | Shared instance disposed prematurely | Dispose only what the class creates | - | [dependency-injection](dependency-injection.md) |
| Event subscription never removed | Publisher keeps the subscriber alive | Unsubscribe in `Dispose()` | - | [coding-standards](coding-standards.md) |
| Empty `catch` | Caller believes the operation succeeded | Log and rethrow, or return a result | CA1031 | [exceptions](exceptions.md) |
| `throw ex;` | Resets the stack trace | Bare `throw;` | CA2200 | [exceptions](exceptions.md) |
| Exception thrown in `finally` | Masks the original exception | Guard cleanup inside `finally` | - | [exceptions](exceptions.md) |
| `Count() > 0` for existence | Enumerates the whole sequence | `Any()` | CA1827 | [linq-syntax](linq-syntax.md) |
| Multiple enumeration of `IEnumerable<T>` | Re-runs the query or database call | Materialize once | CA1851 | [linq-syntax](linq-syntax.md) |
| Premature `ToList()` mid-chain | Materializes before filtering | Keep lazy; materialize last | - | [linq-syntax](linq-syntax.md) |

Check EF Core queries with the generated SQL, because a projection that runs on the client can pull a whole table.

## When a Smell Is Acceptable

- A long method that is a flat, linear sequence of steps with no nesting can stay.
- A small class with two related responsibilities is not a god class.
- A two-parameter method is not a long parameter list.
- Test code often repeats setup on purpose for clarity.

## Deep Nesting

```csharp
// ❌ WRONG: four levels of nesting hide the rule
public decimal Discount(Order order)
{
    if (order is not null)
    {
        if (order.Customer is not null)
        {
            if (order.Customer.IsPremium && order.Total > 100)
            {
                return order.Total * 0.1m;
            }
        }
    }

    return 0m;
}

// ✅ CORRECT: guard clauses exit early
public decimal Discount(Order order)
{
    if (order.Customer is not { IsPremium: true } || order.Total <= 100)
    {
        return 0m;
    }

    return order.Total * 0.1m;
}
```

## Unsafe Event Raise

```csharp
// ❌ WRONG: throws NullReferenceException when nobody subscribed
OrderPlaced(this, order);

// ✅ CORRECT: null-conditional invoke
OrderPlaced?.Invoke(this, order);
```

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: refactoring and changing behavior in one commit
// ✅ CORRECT: refactor with tests passing before and after, behavior unchanged

// ❌ WRONG: smell-chasing with metrics alone
// ✅ CORRECT: read the code, name the smell, then decide

// ❌ WRONG: extracting a method used once with a generic name
private void Process1() { }

// ✅ CORRECT: name by intent
private void ApplyLoyaltyDiscount() { }
```

## Agent Gotchas

1. Agents fix a smell and change behavior at the same time, then claim it is "just a refactor".
2. Agents split a long method into many tiny methods named `Step1`, `Helper2`.
3. Agents create interfaces and base classes to remove a smell that was really a missing value object.
4. Agents remove every literal, including obvious ones like `0` and `1`.
5. Agents chase line counts and ignore the actual responsibility problem.
6. Agents report smells in generated code.
7. Agents suppress a warning to silence a build instead of fixing the cause.

## Prerequisites

- Tests that cover the behavior before a refactoring
- Optional: analyzers for complexity metrics (CA1502 and related)

## Knowledge Sources

Paraphrased from Martin Fowler and Kent Beck, "Refactoring: Improving the Design of Existing Code" (smell and refactoring catalog). Thresholds are team choices, not Microsoft rules. Microsoft Learn code quality guidance supplies the analyzer rule references.

## Related Skills

- [solid-principles](solid-principles.md) - Responsibility and dependency fixes
- [records](records.md) - Value objects for primitive obsession
- [pattern-matching](pattern-matching.md) - Replacing type switches
- [roslyn-analyzers](roslyn-analyzers.md) - Automated detection
- [coding-standards](coding-standards.md) - Team conventions
- [resources-and-disposal](resources-and-disposal.md) - Disposal and `using` rules
- [exceptions](exceptions.md) - Exception design and rethrow rules
- [linq-syntax](linq-syntax.md) - Enumeration and query rules

## References

- [Refactoring catalog (Fowler)](https://refactoring.com/catalog/)
- [Microsoft Learn: Code analysis metrics](https://learn.microsoft.com/visualstudio/code-quality/code-metrics-values)
