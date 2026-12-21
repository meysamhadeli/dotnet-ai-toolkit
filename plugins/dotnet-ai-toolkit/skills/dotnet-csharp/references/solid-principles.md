| Field | Value |
| --- | --- |
| name | solid-principles |
| description | SOLID principles applied in C# 14+ and .NET 10+: single responsibility, open-closed, Liskov substitution, interface segregation, and dependency inversion, with concrete C# examples, smells that signal violations, and guidance on when to stop applying them. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.DependencyInjection, xunit |
| source | Robert C. Martin SOLID principles (paraphrased), Microsoft Learn - dependency injection guidelines; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# SOLID Principles

## Overview

SOLID is a set of five design principles for keeping classes easy to change. Each principle names a pressure: too many reasons to change, closed extension points, broken subtype contracts, bloated interfaces, and hard-wired dependencies. Use them to diagnose code that is hard to change. Do not apply them to code that never changes.

## Decision Guide

| Symptom | Principle | Typical fix |
| --- | --- | --- |
| Class changes for unrelated reasons (billing and email both) | Single responsibility (SRP) | Split by reason to change |
| Adding a new case means editing a central `switch` | Open-closed (OCP) | Add an implementation behind an interface |
| Subclass throws `NotSupportedException` or breaks callers | Liskov substitution (LSP) | Change the hierarchy or the contract |
| Implementers leave methods empty | Interface segregation (ISP) | Split the interface by client need |
| `new SqlOrderStore()` inside a service | Dependency inversion (DIP) | Inject an abstraction |

## Quick Reference

| Principle | One-line rule |
| --- | --- |
| S | A class has one reason to change |
| O | Extend behavior by adding code, not by editing working code |
| L | A subtype must honor every promise of its base type |
| I | Clients should not depend on methods they do not use |
| D | High-level policy depends on abstractions, not on details |

## Single Responsibility

Responsibility means a reason to change, not a single method.

```csharp
// ❌ WRONG: pricing rules, persistence, and email in one class
public sealed class OrderProcessor
{
    public void Process(Order order)
    {
        order.Total = order.Lines.Sum(l => l.Price * l.Quantity);
        using var db = new SqlConnection(_connectionString);
        db.Execute("UPDATE Orders ...");
        new SmtpClient().Send("ops@example.com", "Order processed");
    }
}

// ✅ CORRECT: each class changes for one reason
public sealed class PricingService
{
    public decimal CalculateTotal(Order order) => order.Lines.Sum(l => l.Price * l.Quantity);
}

public sealed class OrderProcessor(PricingService pricing, IOrderStore store, INotifier notifier)
{
    public async Task ProcessAsync(Order order, CancellationToken ct)
    {
        order.Total = pricing.CalculateTotal(order);
        await store.SaveAsync(order, ct);
        await notifier.NotifyAsync($"Order {order.Number} processed", ct);
    }
}
```

## Open-Closed

Add a new variant by adding a type, not by editing a shared method.

```csharp
// ❌ WRONG: every new discount edits this method
public decimal Discount(Customer c, decimal amount) => c.Tier switch
{
    "gold" => amount * 0.9m,
    "silver" => amount * 0.95m,
    _ => amount
};

// ✅ CORRECT: new strategies are new classes registered in DI
public interface IDiscountPolicy
{
    bool Applies(Customer customer);
    decimal Apply(decimal amount);
}

public sealed class GoldDiscount : IDiscountPolicy
{
    public bool Applies(Customer customer) => customer.Tier == "gold";
    public decimal Apply(decimal amount) => amount * 0.9m;
}

public sealed class DiscountCalculator(IEnumerable<IDiscountPolicy> policies)
{
    public decimal Calculate(Customer customer, decimal amount)
    {
        var policy = policies.FirstOrDefault(p => p.Applies(customer));
        return policy?.Apply(amount) ?? amount;
    }
}

// Program.cs
services.AddSingleton<IDiscountPolicy, GoldDiscount>();
services.AddSingleton<IDiscountPolicy, SilverDiscount>();
services.AddSingleton<DiscountCalculator>();
```

A `switch` on a closed set (such as an enum) is not a violation. Prefer a pattern match when the set is fixed by the domain.

## Liskov Substitution

A subtype must accept every input its base accepts and must not weaken its guarantees.

```csharp
// ❌ WRONG: Square breaks the Rectangle contract (width and height independent)
public class Rectangle
{
    public virtual int Width { get; set; }
    public virtual int Height { get; set; }
}

public sealed class Square : Rectangle
{
    public override int Width { set { base.Width = value; base.Height = value; } }
    public override int Height { set { base.Width = value; base.Height = value; } }
}

// ✅ CORRECT: model shapes as separate immutable types with a shared contract
public interface IShape { double Area { get; } }
public sealed record Rectangle(double Width, double Height) : IShape { public double Area => Width * Height; }
public sealed record Square(double Side) : IShape { public double Area => Side * Side; }
```

Warning signs: a `throw new NotSupportedException()` override, an override that returns early without doing what the base promises, or type checks in callers (`if (x is Square)`).

## Interface Segregation

Split an interface when some implementers cannot honor all of it.

```csharp
// ❌ WRONG: a read-only report client is forced to implement writes
public interface IOrderRepository
{
    Task<Order?> FindAsync(long id, CancellationToken ct);
    Task SaveAsync(Order order, CancellationToken ct);
    Task DeleteAsync(long id, CancellationToken ct);
}

// ✅ CORRECT: clients depend only on what they use
public interface IOrderReader
{
    Task<Order?> FindAsync(long id, CancellationToken ct);
}

public interface IOrderWriter
{
    Task SaveAsync(Order order, CancellationToken ct);
}
```

A class can implement both interfaces. ISP applies to the consumer's view, not to the implementation.

## Dependency Inversion

Depend on an abstraction owned by the consumer. Keep construction in the composition root.

```csharp
// ❌ WRONG: high-level policy creates a low-level detail
public sealed class CheckoutService
{
    private readonly SqlOrderStore _store = new(connectionString);
}

// ✅ CORRECT: abstraction injected
public sealed class CheckoutService(IOrderWriter orders, IPaymentGateway payments)
{
    public Task CheckoutAsync(Order order, CancellationToken ct) => orders.SaveAsync(order, ct);
}

// Composition root
services.AddScoped<IOrderWriter, SqlOrderWriter>();
services.AddScoped<IPaymentGateway, StripeGateway>();
services.AddScoped<CheckoutService>();
```

DIP does not mean "interface for every class." Introduce an abstraction where a second implementation, a test seam, or a boundary to infrastructure exists. See [dependency-injection](dependency-injection.md).

## When Not to Apply SOLID

- A single-use script or small internal tool gains nothing from five interfaces.
- An interface with one implementation and no test seam adds indirection and nothing else.
- Premature abstraction is harder to change than a plain class. Extract when the second case arrives.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: interface created for every class by default
public interface IUserNameFormatter { string Format(User u); }
public sealed class UserNameFormatter : IUserNameFormatter { }

// ✅ CORRECT: plain class until a second implementation or a seam is needed
public static class UserNameFormatter { public static string Format(User u) => $"{u.Last}, {u.First}"; }

// ❌ WRONG: abstract base with one subclass for future flexibility
public abstract class BaseReport { }
public sealed class SalesReport : BaseReport { }

// ✅ CORRECT: concrete class; introduce a base when the second report exists
```

## Agent Gotchas

1. Agents create an interface for every class and call it SOLID.
2. Agents split a class by method count instead of by reason to change.
3. Agents preserve an LSP-breaking inheritance and add type checks in callers.
4. Agents declare broad repository interfaces that include unused methods, then implement them with throws.
5. Agents introduce abstractions without a second implementation or test need.
6. Agents call `new` for infrastructure inside domain services and call it DIP.

## Prerequisites

- .NET 10+ SDK with C# 14++
- DI container for dependency inversion examples

## Knowledge Sources

Paraphrased from Robert C. Martin's SOLID principles and Microsoft Learn dependency injection guidance. Principles are heuristics; the examples here are illustrative and not verified against a specific project.

## Related Skills

- [dependency-injection](dependency-injection.md) - Composition root and lifetimes
- [coding-smells](coding-smells.md) - Smells that signal SOLID violations
- [generics](generics.md) - Generic contracts for reusable abstractions
- [dotnet-software-architecture](../../dotnet-software-architecture/SKILL.md) - Architecture-level boundaries

## References

- [Microsoft Learn: Dependency injection guidelines](https://learn.microsoft.com/dotnet/core/extensions/dependency-injection-guidelines)
- [Microsoft Learn: Design principles (SOLID)](https://learn.microsoft.com/dotnet/architecture/modern-web-apps-azure/architectural-principles)
