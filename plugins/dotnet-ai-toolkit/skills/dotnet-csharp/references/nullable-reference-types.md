| Field | Value |
| --- | --- |
| name | nullable-reference-types |
| description | Nullable reference types in C# 14+ and .NET 10+: enabling the feature and warnings as errors, annotations, flow analysis, nullability attributes (NotNull, MaybeNull, NotNullWhen, MemberNotNull, DisallowNull, AllowNull), required members and init, null-conditional operators including null-conditional assignment, ArgumentNullException.ThrowIfNull, avoiding the ! operator, generic constraints, EF Core and System.Text.Json interplay, API boundary validation, and incremental migration. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.EntityFrameworkCore, System.Text.Json (shared framework), xunit |
| source | Microsoft Learn - nullable reference types, nullable attributes, required members, what's new in C# 14, System.Text.Json nullable annotation support, EF Core nullable reference types; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Nullable Reference Types

## Overview

Nullable reference types (NRT) make the compiler track whether each reference may be `null`. A type written `string` promises a non-null value; `string?` says null is possible. The compiler uses flow analysis to warn when you dereference a maybe-null value or assign null to a non-nullable one. NRT is a compile-time contract only: it adds no runtime checks, so values from reflection, JSON, serializers, and older libraries can still violate it. That is why boundaries (HTTP input, deserialization, database, public APIs) still need validation.

### Benefits

✅ `NullReferenceException` becomes a build-time warning at the site of the mistake
✅ Signatures document intent: `Customer? Find(long id)` versus `Customer Get(long id)`
✅ `required` members and constructors make partially built objects impossible to compile
✅ Attributes let helper methods teach the compiler what they guarantee
✅ Combined with `TreatWarningsAsErrors`, the guarantee holds across the codebase

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| New project | `<Nullable>enable</Nullable>` and warnings as errors | Cheapest time to adopt |
| Existing project | Enable per project, then per file with `#nullable enable` | Incremental migration |
| Property must always be set at construction | `required` member or constructor parameter | Compiler rejects incomplete initialization |
| Property legitimately absent | `string?` | Callers must handle null |
| Method may not find a value | Return `T?` | `Find`/`TryGet` style honesty |
| Try-pattern | `bool TryGet(key, [NotNullWhen(true)] out T? value)` | Value is non-null when the method returns true |
| Check null, then throw | `ArgumentNullException.ThrowIfNull(arg)` | One line, correct exception, `[CallerArgumentExpression]` |
| Safe navigation | `a?.B?.C`, `a?[i]`, `a?.B = x` (C# 14) | No explicit branching |
| Default when null | `value ?? fallback`, `value ??= fallback` | Short, intention-revealing |
| EF navigation populated by the framework | `required` or `= null!` on the navigation, documented | Constructed by EF, not by callers |
| Generic that must not accept null | `where T : notnull` | Compiler rejects nullable type arguments |
| Public API receives untrusted data | Validate, do not just annotate | Annotation is not a runtime guarantee |

## Enabling and Enforcing

### Project settings

```xml
<!-- Directory.Build.props -->
<Project>
  <PropertyGroup>
    <Nullable>enable</Nullable>
    <WarningsAsErrors>$(WarningsAsErrors);nullable</WarningsAsErrors>
    <TreatWarningsAsErrors Condition="'$(Configuration)' == 'Release'">true</TreatWarningsAsErrors>
  </PropertyGroup>
</Project>
```

`<WarningsAsErrors>nullable</WarningsAsErrors>` promotes every nullable-category warning to an error without enabling `TreatWarningsAsErrors` for unrelated diagnostics. New code never adds a warning; old code is brought to zero before the switch is flipped.

### Reading annotations

```csharp
string name = "Ada";        // non-null contract
string? nickname = null;    // may be null
int? age = null;            // Nullable<int>, a different mechanism

int length = name.Length;                // OK
int risky = nickname.Length;             // warning CS8602: dereference of a possibly null reference
int safe = nickname?.Length ?? 0;        // OK
string trimmed = nickname ?? name;       // OK, ?? yields non-null when the right side is non-null
```

Flow analysis learns from checks:

```csharp
void Print(string? text)
{
    if (text is null) return;
    Console.WriteLine(text.Length);       // text is non-null here

    if (text is { Length: > 0 } nonEmpty) // pattern also narrows
        Console.WriteLine(nonEmpty);
}
```

Prefer `is null` and `is not null` to `== null`; they cannot be affected by an overloaded `==`.

## Null Operators

### Null-conditional, coalescing, and coalescing assignment

```csharp
string? city = order?.Customer?.Address?.City;       // null if any link is null
decimal? firstPrice = order?.Lines?[0].UnitPrice;    // also works with indexers

string display = customer.Nickname ?? customer.Name; // fallback
cache ??= new Dictionary<string, Product>();         // initialize once
options.Retries ??= 3;                               // property needs a setter
```

### Null-conditional assignment (C# 14)

C# 14 allows the null-conditional operator on the **left** of an assignment. The right side is evaluated only when the receiver is not null.

```csharp
public sealed class Customer
{
    public required string Name { get; set; }
    public string? Nickname { get; set; }
    public int LoyaltyPoints { get; set; }
}

Customer? customer = await repository.FindAsync(id, ct);

customer?.Nickname = "Ace";              // no-op if customer is null
customer?.LoyaltyPoints += 10;           // compound assignment is allowed
customer?.Nickname = BuildNickname();    // BuildNickname() is NOT called when customer is null

// Before C# 14
if (customer is not null) customer.Nickname = "Ace";
```

Increment and decrement (`++`, `--`) are not supported on a null-conditional target. The expression yields no value, so do not use it where a result is needed. Use the older `if` form when you must know whether the assignment happened.

### The `field` keyword (C# 14)

`field` references the compiler-generated backing field, so you can add validation to an auto property without declaring a field.

```csharp
public sealed class Product
{
    public required string Sku
    {
        get;
        set => field = !string.IsNullOrWhiteSpace(value)
            ? value.Trim().ToUpperInvariant()
            : throw new ArgumentException("SKU is required", nameof(value));
    }

    public string? Description
    {
        get;
        set => field = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
```

Check any existing member named `field` before upgrading; the contextual keyword changes meaning inside accessors.

## Guard Clauses

Validate arguments at the top of public members. The BCL provides throw helpers that capture the argument name automatically.

```csharp
public sealed class OrderService(IOrderStore store, TimeProvider time)
{
    public async Task<Order> PlaceAsync(PlaceOrderRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Number);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Lines.Count);

        var order = Order.Create(request.Number, request.Lines, time.GetUtcNow());
        await store.AddAsync(order, ct);
        return order;
    }
}
```

Constructors with primary constructors do not validate parameters on their own. Add checks in a field initializer or take the dependency at face value because DI never passes null:

```csharp
public sealed class PriceCalculator(IDiscountPolicy policy)
{
    private readonly IDiscountPolicy _policy = policy ?? throw new ArgumentNullException(nameof(policy));
}
```

Use this only for types constructed outside DI; with DI the container already guarantees non-null services.

## Attributes

The `System.Diagnostics.CodeAnalysis` attributes describe what a member guarantees beyond its signature.

### Try pattern

```csharp
public bool TryGet(string sku, [NotNullWhen(true)] out Product? product)
{
    return _products.TryGetValue(sku, out product);
}

if (catalog.TryGet("W-1", out var product))
    Console.WriteLine(product.Sku);      // not null: guaranteed by NotNullWhen(true)
```

`[MaybeNullWhen(false)]` is the equivalent when `T` is an unconstrained generic, as on `Dictionary<TKey, TValue>.TryGetValue`.

### Linking inputs and outputs

```csharp
[return: NotNullIfNotNull(nameof(input))]
public static string? Normalize(string? input) => input?.Trim().ToLowerInvariant();

string a = Normalize("  ADA ");     // non-null because the argument is non-null
string? b = Normalize(null);        // null in, null out
```

### Settable properties and generics

```csharp
public sealed class Settings
{
    // Callers may assign null; the getter never returns null.
    [AllowNull]
    public string Name
    {
        get => field ?? "default";
        set;
    }
}

public sealed class Cache<T> where T : notnull
{
    // Callers must not pass null to the setter, even though the getter can return null.
    [DisallowNull]
    public T? Last { get; set; }
}

[return: MaybeNull]
public static T FirstOrDefaultValue<T>(IEnumerable<T> source) => source.FirstOrDefault()!;
```

## Required Members and Construction

`required` forces every caller to set a property in an object initializer, and the compiler enforces it. It removes the need for `= null!` or `= default!` placeholders.

```csharp
public sealed record PlaceOrderRequest
{
    public required string Number { get; init; }
    public required IReadOnlyList<OrderLineRequest> Lines { get; init; }
    public string? Note { get; init; }
}

public sealed record OrderLineRequest(string Sku, int Quantity);

var request = new PlaceOrderRequest
{
    Number = "ORD-1",
    Lines = [new("W-1", 2)],
    // Note omitted: optional
};

// var bad = new PlaceOrderRequest { Number = "x" };   // error CS9035: Lines is required
```

For domain entities prefer constructors or factories that enforce invariants:

```csharp
public sealed record OrderLine(string Sku, int Quantity);

public sealed class Order
{
    private readonly List<OrderLine> _lines = [];

    private Order(string number, DateTimeOffset placedAt)
    {
        Number = number;
        PlacedAt = placedAt;
    }

    public long Id { get; private set; }
    public string Number { get; }
    public DateTimeOffset PlacedAt { get; }
    public IReadOnlyList<OrderLine> Lines => _lines;

    public static Order Create(string number, IEnumerable<OrderLineRequest> lines, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        var order = new Order(number, now);
        foreach (var l in lines) order._lines.Add(new OrderLine(l.Sku, l.Quantity));
        return order;
    }
}
```

A constructor marked `[SetsRequiredMembers]` tells the compiler it initializes all required members; use it sparingly because it disables the check for that constructor.

## Generics

```csharp
// notnull: the compiler rejects Repository<string?>
public interface IRepository<TKey, TValue> where TKey : notnull
{
    ValueTask<TValue?> FindAsync(TKey key, CancellationToken ct);
}

// class?: allows nullable reference type arguments but excludes value types
public static void LogIfPresent<T>(ILogger logger, T? value) where T : class? { }

// Unconstrained T?: means default(T), which is null for reference types and zero for value types
public static T? FirstOrDefaultSafe<T>(IEnumerable<T> items) => items.FirstOrDefault();
```

`T?` on an unconstrained generic does not become `Nullable<T>` for structs; constrain with `where T : struct` or `where T : class` when you need that distinction.

## EF Core and JSON

### EF Core

EF Core reads nullability to decide whether a column is required: `string Name` is `NOT NULL`, `string? Nickname` is nullable. A navigation property is required or optional through the foreign key and nullability.

```csharp
public sealed class OrderEntity
{
    public long Id { get; set; }
    public required string Number { get; set; }          // NOT NULL
    public string? Note { get; set; }                    // NULL allowed

    public long CustomerId { get; set; }
    public CustomerEntity Customer { get; set; } = null!;   // required navigation: EF populates it

    public long? CouponId { get; set; }
    public CouponEntity? Coupon { get; set; }               // optional navigation
}
```

`= null!` on a required navigation is the accepted exception to the "avoid `!`" rule, because EF sets the property after construction. Always load it (`Include` or projection) before use, or a runtime null follows. Query results use the real nullable type: `FirstOrDefaultAsync` returns `T?`.

### System.Text.Json

By default, `System.Text.Json` ignores nullable annotations: a JSON `null` for a non-nullable property is accepted and leaves a runtime null in a "non-null" slot. Since .NET 9 you can opt in to enforcement.

```csharp
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    RespectNullableAnnotations = true,             // null for a non-nullable property throws
    RespectRequiredConstructorParameters = true    // missing constructor parameter throws
};

// ASP.NET Core minimal APIs and MVC
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.RespectNullableAnnotations = true;
    o.SerializerOptions.RespectRequiredConstructorParameters = true;
});
```

`required` properties are enforced by default: a missing `required` property throws `JsonException` during deserialization.

## API Boundaries

Annotations tell callers what to send; they do not prove what arrived.

- **Minimal APIs:** a non-nullable reference parameter that is absent from the route or query returns 400. A body that is `null` also fails.
- **MVC controllers:** non-nullable reference properties are implicitly `[Required]` for model validation; this is controlled by `SuppressImplicitRequiredAttributeForNonNullableReferenceTypes`.
- **Domain rules** (non-empty, length, format) still need validation. See [fluent-validation](../../dotnet-api/references/fluent-validation.md).

```csharp
app.MapPost("/orders", async (PlaceOrderRequest request, OrderService service, CancellationToken ct) =>
{
    var order = await service.PlaceAsync(request, ct);
    return TypedResults.Created($"/orders/{order.Id}", order);
});
```

Here `PlaceOrderRequest` has `required` members and JSON options respect them, so null and missing values are rejected before the handler runs. Handlers still validate business rules.

## Migrating Incrementally

1. Turn on `<Nullable>enable</Nullable>` for one project (leaf libraries first) and fix warnings.
2. In a large project use `<Nullable>disable</Nullable>` with `#nullable enable` in each migrated file, one folder at a time.
3. Fix signatures first (parameters and returns), then bodies. A correct public surface removes most downstream warnings.
4. Replace `null` returns for collections with empty collections.
5. Convert "must be set" properties to `required` or constructor parameters; leave `= null!` only for EF navigations and deserialization targets that cannot use `required`.
6. Add nullability attributes to `Try...` and helper methods.
7. Enable `WarningsAsErrors=nullable`, then expand to the whole solution.
8. Search for `!` and `#pragma warning disable CS86` in review; each needs a comment justifying it.

## Testing

Test guard clauses and the shapes the compiler cannot check at runtime.

```csharp
using System.Reflection;
using System.Text.Json;
using Xunit;

public sealed class NullabilityTests
{
    [Fact]
    public async Task Guard_clause_names_the_offending_parameter()
    {
        var service = new OrderService(new FakeStore(), TimeProvider.System);

        // PlaceAsync is async, so the exception surfaces on the returned task
        var ex = await Assert.ThrowsAsync<ArgumentNullException>(() =>
            service.PlaceAsync(null!, CancellationToken.None));

        Assert.Equal("request", ex.ParamName);
    }

    [Fact]
    public void Null_conditional_assignment_skips_the_right_side_when_the_receiver_is_null()
    {
        Customer? customer = null;
        var calls = 0;
        string Next() { calls++; return "x"; }

        customer?.Nickname = Next();

        Assert.Equal(0, calls);
        Assert.Null(customer);
    }

    [Fact]
    public void Null_conditional_assignment_assigns_when_the_receiver_exists()
    {
        Customer? customer = new() { Name = "Ada" };

        customer?.Nickname = "Ace";
        customer?.LoyaltyPoints += 5;

        Assert.Equal("Ace", customer!.Nickname);
        Assert.Equal(5, customer.LoyaltyPoints);
    }

    [Fact]
    public void Json_rejects_null_for_non_nullable_property_when_annotations_are_respected()
    {
        var strict = new JsonSerializerOptions(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true };

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<PlaceOrderRequest>("""{"number":null,"lines":[]}""", strict));
    }

    [Fact]
    public void Json_rejects_a_missing_required_member()
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<PlaceOrderRequest>("""{"number":"ORD-1"}""", web));
    }

    [Fact]
    public void Annotations_are_readable_through_reflection()
    {
        var context = new NullabilityInfoContext();

        var nickname = context.Create(typeof(Customer).GetProperty(nameof(Customer.Nickname))!);
        var name = context.Create(typeof(Customer).GetProperty(nameof(Customer.Name))!);

        Assert.Equal(NullabilityState.Nullable, nickname.WriteState);
        Assert.Equal(NullabilityState.NotNull, name.WriteState);
    }

    [Fact]
    public void TryGet_returns_a_non_null_value_when_true()
    {
        var catalog = new Catalog { ["W-1"] = new Product { Sku = "W-1" } };

        Assert.True(catalog.TryGet("W-1", out var product));
        Assert.Equal("W-1", product.Sku);
        Assert.False(catalog.TryGet("missing", out _));
    }
}
```

`Catalog` and `FakeStore` are small test doubles; `Catalog` wraps a `Dictionary<string, Product>` and exposes the `TryGet` shown above.

## Critical Rules

1. Enable nullable for every project and treat nullable warnings as errors, so the contract holds.
2. Do not use `!` to silence a warning; fix the flow, return type, or contract. Allowed exceptions: EF navigations and test code, each with a reason.
3. Use `required` members or constructor parameters for values that must exist; never `= default!` placeholders.
4. Return empty collections, not null; return `T?` only when absence is a normal outcome.
5. Mark `Try...` methods with `[NotNullWhen(true)]` and helpers that initialize fields with `[MemberNotNull]`.
6. Test for null with `is null` / `is not null`, not `==`.
7. Validate at every untrusted boundary (HTTP, JSON, message consumers, configuration); annotations are not runtime checks.
8. Enable `RespectNullableAnnotations` and `RespectRequiredConstructorParameters` for JSON that you deserialize from outside.
9. Use throw helpers (`ArgumentNullException.ThrowIfNull`) instead of hand-written null checks.
10. Do not suppress nullable warnings with `#pragma warning disable` or `#nullable disable` as a permanent fix.
11. Treat `default` and `new T[n]` of reference types as null-filled; initialize arrays before use.
12. In generic code state `notnull` or `class?` explicitly rather than leaving the contract implicit.

---

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: the null-forgiving operator hides a real possible null
var order = (await store.FindAsync(id, ct))!;
Console.WriteLine(order.Number);

// ✅ CORRECT: handle absence explicitly
var order = await store.FindAsync(id, ct) ?? throw new KeyNotFoundException($"Order {id} not found");
Console.WriteLine(order.Number);

// ❌ WRONG: default! placeholder lets a half-built object exist
public sealed class CreateOrderRequest { public string Number { get; set; } = default!; }

// ✅ CORRECT: the compiler forces callers to supply it
public sealed class CreateOrderRequest { public required string Number { get; init; } }

// ❌ WRONG: manual check with a hard-coded parameter name that drifts when renamed
if (request == null) throw new ArgumentNullException("request");

// ✅ CORRECT: throw helper captures the argument expression
ArgumentNullException.ThrowIfNull(request);

// ❌ WRONG: == can be overloaded and hides intent
if (customer != null && customer.Nickname != null) { }

// ✅ CORRECT: pattern matching cannot be overloaded
if (customer is { Nickname: not null } c) { Use(c.Nickname); }

// ❌ WRONG: null for "no items" forces every caller to branch
public IReadOnlyList<OrderLine>? GetLines(long orderId) => lines.Count == 0 ? null : lines;

// ✅ CORRECT: empty collection is a valid answer
public IReadOnlyList<OrderLine> GetLines(long orderId) => lines;

// ❌ WRONG: Value on a nullable struct throws when it has no value
int quantity = line.Quantity.Value;

// ✅ CORRECT: choose the outcome for the empty case
int quantity = line.Quantity ?? 1;

// ❌ WRONG: Try method without an attribute forces ! at every call site
public bool TryGet(string sku, out Product? product) { /* ... */ }
if (catalog.TryGet(sku, out var p)) Console.WriteLine(p!.Sku);

// ✅ CORRECT: the attribute carries the contract to the caller
public bool TryGet(string sku, [NotNullWhen(true)] out Product? product) { /* ... */ }
if (catalog.TryGet(sku, out var p)) Console.WriteLine(p.Sku);

// ❌ WRONG: pragma suppresses a whole warning class for the file
#pragma warning disable CS8600, CS8602, CS8604
public void Process(Order? order) => order.Lines.Clear();

// ✅ CORRECT: make the contract and the code agree
public void Process(Order order) => order.Lines.Clear();

// ❌ WRONG: trusting the annotation on external JSON; null reaches non-null properties at runtime
var request = JsonSerializer.Deserialize<PlaceOrderRequest>(body);
Process(request!);

// ✅ CORRECT: respect annotations at deserialization and validate the result
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true };
var request = JsonSerializer.Deserialize<PlaceOrderRequest>(body, options)
    ?? throw new BadHttpRequestException("Body is required");

// ❌ WRONG: wrapping a possibly-null value in a try/catch for NullReferenceException
try { return customer.Address.City; } catch (NullReferenceException) { return null; }

// ✅ CORRECT: null-conditional chain
return customer?.Address?.City;

// ❌ WRONG: pre-C# 14 verbose guard repeated for each assignment
if (customer != null) { customer.Nickname = nick; customer.LoyaltyPoints += 1; }

// ✅ CORRECT: null-conditional assignment for a single property update
customer?.Nickname = nick;
```

---

## Agent Gotchas

1. Agents silence CS8602 and CS8618 with `!` or `= null!` everywhere; ask whether `required`, a constructor parameter, or `T?` is the correct contract.
2. Agents change `string` to `string?` on a parameter to make a warning vanish, which pushes null checks to every caller and body. Decide the contract first.
3. Agents forget that annotations are not runtime checks and skip validation of deserialized or model-bound input.
4. Agents write `Task<T>?` or `ValueTask?` when they mean `Task<T?>`; nullability belongs on the result, not the task.
5. Agents return `null` collections or `null` strings where empty is the natural value.
6. Agents compare with `== null` or `!= null` rather than `is null` / `is not null`.
7. Agents write `order?.Customer.Name` believing it is fully null-safe; `?.` short-circuits the whole chain only when `order` is null, so a null `Customer` still throws. Use `order?.Customer?.Name`.
8. Agents assign `customer?.Name++`; increment and decrement are not allowed with null-conditional assignment.
9. Agents add `[MaybeNull]`, `[NotNull]`, or `[AllowNull]` without understanding which direction (getter versus setter) they describe; check the attribute docs.
10. Agents assume `FirstOrDefault()` on a non-nullable `T` returns non-null; it returns `T?`.
11. Agents declare EF navigations as optional (`Customer?`) when the foreign key is non-null, producing misleading model warnings, or the reverse.
12. Agents enable `#nullable enable` in a generated file or use `#nullable disable` to move on; scope it to hand-written code and track the debt.
13. Agents put `?` on unconstrained generic `T` expecting `Nullable<T>`; for structs that is only `default(T)`.

## Knowledge Sources

Paraphrased from Microsoft Learn (C# language reference, .NET API docs, what's new in C# 14 and .NET 9/10) and well-known community guidance (Stephen Toub, Jon Skeet, Mads Torgersen design notes).

Not independently verified here: the exact set of compound operators supported with null-conditional assignment beyond `+=` and the unsupported `++`/`--` forms, the behavior of `RespectRequiredConstructorParameters` with every constructor shape, and the model-binding suppression flag names for the latest ASP.NET Core release; confirm against the version you install.

## Related Skills

- [pattern-matching](pattern-matching.md) - `is null`, property patterns, and `required` on records
- [exceptions](exceptions.md) - Guard clauses, `ThrowHelper`, and exception design
- [linq-syntax](linq-syntax.md) - `FirstOrDefault`, `SingleOrDefault`, and nullable results
- [async-programming](async-programming.md) - `Task<T?>` and `ValueTask<T?>` returns
- [fluent-validation](../../dotnet-api/references/fluent-validation.md) - Request validation at the boundary
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - Nullable columns and navigations
- [minimal-api-endpoint](../../dotnet-api/references/minimal-api-endpoint.md) - Parameter binding and request records
- [data-entity](../../dotnet-software-architecture/references/data-entity.md) - Entity construction and invariants

## References

- [Microsoft Learn: Nullable reference types](https://learn.microsoft.com/dotnet/csharp/nullable-references)
- [Microsoft Learn: Nullable static analysis attributes](https://learn.microsoft.com/dotnet/csharp/language-reference/attributes/nullable-analysis)
- [Microsoft Learn: What's new in C# 14](https://learn.microsoft.com/dotnet/csharp/whats-new/csharp-14)
