| Field | Value |
| --- | --- |
| name | serialization |
| description | JSON serialization in .NET 10+ with System.Text.Json: source generation with JsonSerializerContext, JsonSourceGenerationOptions, reflection-free and AOT-safe setup, JsonSerializerIsReflectionEnabledByDefault, polymorphism, custom converters, and the unsupported legacy serializers. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | System.Text.Json (shared framework), Microsoft.AspNetCore.Http.Json (ASP.NET Core), xunit |
| source | Microsoft Learn - System.Text.Json source generation, serialization migration guide; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Serialization

## Overview

System.Text.Json is the default serializer for .NET. Source generation moves type metadata from runtime reflection to compile time. That gives faster startup, lower allocations, and trimming and Native AOT compatibility. Use it by default for APIs, messaging, and configuration blobs.

## Decision Guide

| Situation | Use |
| --- | --- |
| Public API JSON in ASP.NET Core | Configure `ConfigureHttpJsonOptions` with a source-generated context |
| Message bus or background worker JSON | `JsonSerializerContext` passed as `TypeInfoResolver` |
| Native AOT or trimmed app | Source generation only; disable reflection |
| Polymorphic payloads | `[JsonPolymorphic]` and `[JsonDerivedType]` |
| Custom wire format for one type | `JsonConverter<T>` |
| Binary or protocol buffer payloads | Not JSON; use a dedicated serializer |

## Quick Reference

| Concern | Syntax | Notes |
| --- | --- | --- |
| Mark type for generation | `[JsonSerializable(typeof(T))]` | On a `partial class : JsonSerializerContext` |
| Options | `[JsonSourceGenerationOptions(...)]` | `PropertyNamingPolicy`, `WriteIndented`, `UseStringEnumConverter` |
| Use context | `JsonSerializer.Serialize(value, AppJson.Default.T)` | Or `TypeInfoResolver = AppJson.Default` |
| Disable reflection | `<JsonSerializerIsReflectionEnabledByDefault>false</...>` | Fails at runtime on unknown types |
| Check state | `JsonSerializer.IsReflectionEnabledByDefault` | Boolean |

## Source-Generated Context

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(OrderDto))]
[JsonSerializable(typeof(IReadOnlyList<OrderDto>))]
[JsonSerializable(typeof(ProblemDetailsDto))]
public partial class AppJsonContext : JsonSerializerContext
{
}

public sealed record OrderDto(long Id, string Number, OrderStatus Status);
public enum OrderStatus { Pending, Paid, Shipped }
public sealed record ProblemDetailsDto(string Title, int Status);
```

Use the context:

```csharp
var json = JsonSerializer.Serialize(order, AppJsonContext.Default.OrderDto);
var back = JsonSerializer.Deserialize(json, AppJsonContext.Default.OrderDto);
```

Rules:

- The context class must be `partial` and derive from `JsonSerializerContext`.
- Every type you serialize needs a `[JsonSerializable]` attribute, including generic collections you use directly.
- Nested types are discovered automatically when they are reachable from a listed type.
- Options on the context apply to all types it generates.

## Two Modes: Metadata and Serialization

The generator emits two kinds of code. Serialization-only mode is a fast path for writing JSON. It does not support deserialization or the async APIs for that type. Use metadata-based mode (the default) for round trips.

```csharp
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(AuditEvent))]
public partial class AuditJsonContext : JsonSerializerContext { }
```

Only choose serialization mode for write-only paths such as log or audit output.

## ASP.NET Core Integration

```csharp
using Microsoft.AspNetCore.Http.Json;
using System.Text.Json;

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default);
});

app.MapGet("/orders/{id:long}", (long id) => TypedResults.Ok(new OrderDto(id, "SO-1", OrderStatus.Paid)));
```

`TypeInfoResolverChain.Insert(0, ...)` puts the generated metadata first and keeps reflection as a fallback for types you did not list. Remove the fallback for AOT builds (see below).

## Disabling Reflection Fallback

Reflection is no longer implicit in every configuration. To prove that a publish only uses generated code:

```xml
<PropertyGroup>
  <JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
</PropertyGroup>
```

With reflection disabled, any type missing from a context throws at runtime. Pair this with `IsTrimmable` and `PublishAot` and test the publish output.

To re-enable reflection for a specific resolver:

```csharp
var options = new JsonSerializerOptions
{
    TypeInfoResolver = JsonTypeInfoResolver.Combine(AppJsonContext.Default, new DefaultJsonTypeInfoResolver())
};
```

Check the current state in code when you need to:

```csharp
if (!JsonSerializer.IsReflectionEnabledByDefault)
{
    // Only source-generated metadata is available
}
```

## Polymorphism

```csharp
using System.Text.Json.Serialization;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(CardPayment), "card")]
[JsonDerivedType(typeof(BankTransfer), "transfer")]
public abstract record PaymentMethod;

public sealed record CardPayment(string Last4) : PaymentMethod;
public sealed record BankTransfer(string Iban) : PaymentMethod;
```

Register each derived type in the context too, or generation fails when it is reached.

## Custom Converters

Write a converter for a value that does not map to JSON naturally, such as a strongly typed ID:

```csharp
public readonly record struct OrderId(long Value);

public sealed class OrderIdConverter : JsonConverter<OrderId>
{
    public override OrderId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetInt64());

    public override void Write(Utf8JsonWriter writer, OrderId value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value.Value);
}
```

Apply the converter on the property you own:

```csharp
public sealed record OrderPlaced(
    [property: JsonConverter(typeof(OrderIdConverter))] OrderId Id);
```

Register it through `JsonSerializerOptions.Converters` when you cannot annotate the type.

## Unsupported in Source Generation

| Feature | Status |
| --- | --- |
| `[Serializable]`, `ISerializable`, `System.Runtime.Serialization` attributes | Not supported; use JSON attributes |
| `[JsonInclude]` on non-public members | Behavior depends on the serializer path; test against the generated context, or use public members |
| Reflection-only dynamic types | Require the reflection resolver |

Binary formatter and `BinaryFormatter` are removed and must not be used.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: reflection-based serialization in an AOT publish
var json = JsonSerializer.Serialize(order);

// ✅ CORRECT: explicit context
var json = JsonSerializer.Serialize(order, AppJsonContext.Default.OrderDto);

// ❌ WRONG: new options instance per call; defeats metadata caching
JsonSerializer.Serialize(order, new JsonSerializerOptions { WriteIndented = true });

// ✅ CORRECT: one shared options or context instance
static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

// ❌ WRONG: [Serializable] expecting JSON output
[Serializable] public class Invoice { public string Number { get; set; } = ""; }

// ✅ CORRECT: plain type with JSON-friendly members
public sealed class Invoice { public required string Number { get; init; } }

// ❌ WRONG: serialization-only mode, then deserialize
// ✅ CORRECT: default metadata mode for round trips
```

## Agent Gotchas

1. Agents call `JsonSerializer.Serialize(x)` without a context and then ask why AOT publish fails.
2. Agents add `[JsonSerializable]` for the outer type but forget a derived polymorphic type.
3. Agents create new `JsonSerializerOptions` per request.
4. Agents assume private members serialize without testing the generated context.
5. Agents use `[Serializable]` attributes and expect System.Text.Json to honor them.
6. Agents enable serialization-only generation and then call `Deserialize`.
7. Agents forget that `TypeInfoResolverChain.Insert(0, ...)` keeps reflection as the fallback unless it is disabled.

## Prerequisites

- .NET 10+ SDK with C# 14++
- Native AOT or trimming needs `PublishAot` or `IsTrimmable` in the project

## Knowledge Sources

Paraphrased from Microsoft Learn: "How to use source generation in System.Text.Json", "Serialization migration guide", "Polymorphic serialization", and "Reflection-free mode". Confirm the `JsonSerializerIsReflectionEnabledByDefault` property name against the SDK you use.

## Related Skills

- [dependency-injection](dependency-injection.md) - Registering shared options and contexts
- [minimal-api-endpoint](../../dotnet-api/references/minimal-api-endpoint.md) - Typed JSON in endpoints
- [configuration](../../dotnet-api/references/configuration.md) - Binding JSON configuration

## References

- [Microsoft Learn: System.Text.Json source generation](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/source-generation)
- [Microsoft Learn: Serialization migration guide](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/migrate-from-newtonsoft)
