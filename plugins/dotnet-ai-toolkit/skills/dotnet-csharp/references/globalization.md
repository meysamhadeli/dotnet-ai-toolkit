| Field | Value |
| --- | --- |
| name | globalization |
| description | Globalization and localization in .NET 10+: CultureInfo and InvariantGlobalization, culture-sensitive versus ordinal comparisons, string formatting with IFormatProvider, date, time, and time zones with TimeZoneInfo and TimeProvider, resource files with IStringLocalizer, and ICU behavior. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.Localization, xunit |
| source | Microsoft Learn - globalization overview, CultureInfo, TimeZoneInfo, ASP.NET Core localization; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Globalization

## Overview

Globalization makes code correct across cultures. Three things vary by culture: how text is compared and sorted, how numbers and dates are formatted and parsed, and how time zones and calendars work. Bugs usually appear when a server with one culture processes data written under another. The rule is to choose the culture explicitly at each boundary.

## Decision Guide

| Need | Use |
| --- | --- |
| Compare identifiers, keys, file names, protocol values | `StringComparison.Ordinal` or `OrdinalIgnoreCase` |
| Sort text for a user to read | `StringComparer.Create(culture, ignoreCase)` with the user's culture |
| Format a number, date, or currency for users | Pass the user's `CultureInfo` explicitly |
| Parse machine input (JSON, CSV, config) | `CultureInfo.InvariantCulture` |
| Store and compute timestamps | `DateTimeOffset` in UTC |
| Show time in the user's zone | `TimeZoneInfo.ConvertTime` with the user's zone |
| Translate UI strings | `IStringLocalizer<T>` with resource files |
| Reduce container size, no ICU needed | `InvariantGlobalization` |

## Quick Reference

| Concern | Syntax | Notes |
| --- | --- | --- |
| Ordinal compare | `string.Equals(a, b, StringComparison.OrdinalIgnoreCase)` | Culture-free |
| Invariant format | `value.ToString(CultureInfo.InvariantCulture)` | Machine data |
| Current culture | `CultureInfo.CurrentCulture` | Thread-based; avoid on servers |
| Invariant mode | `<InvariantGlobalization>true</InvariantGlobalization>` | Disables ICU |
| UTC now | `TimeProvider.System.GetUtcNow()` | Injectable |
| Zone lookup | `TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")` | IANA ids work on Linux |

## Comparisons

Culture-sensitive comparison treats some characters as equal and sorts them by locale rules. Ordinal compares code units. Use ordinal for identity and culture only for display.

```csharp
// Under tr-TR, culture-sensitive comparison does not match "i" with "I"; ordinal does not depend on culture.
Console.WriteLine(string.Equals("title", "TITLE", StringComparison.CurrentCultureIgnoreCase));  // False under tr-TR, True under en-US
Console.WriteLine(string.Equals("title", "TITLE", StringComparison.OrdinalIgnoreCase));         // True in every culture

var users = users.OrderBy(u => u.DisplayName, StringComparer.Create(userCulture, ignoreCase: true));
```

Use `StringComparer.Ordinal` for dictionary keys, `Path` and `Uri` segments, HTTP header names, and enum-like strings.

## Formatting and Parsing

```csharp
using System.Globalization;

var price = 1234.5m;

string forGerman = price.ToString("C", new CultureInfo("de-DE"));   // 1.234,50 €
string forJson   = price.ToString(CultureInfo.InvariantCulture);     // 1234.5

if (decimal.TryParse(input, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
{
    // machine input is always invariant
}
```

Rules:

- Pass `IFormatProvider` to every `ToString`, `Parse`, `string.Format`, and interpolation that targets users or files. CA1305 and CA1307 flag the common omissions.
- Use `CultureInfo.InvariantCulture` for protocol and storage formats. Use the user's culture for display only.
- Interpolated strings with `IFormatProvider`: `FormattableString.Invariant($"{price}")` for machine text.

## Dates, Times, and Time Zones

```csharp
// Store UTC
var placedAt = TimeProvider.System.GetUtcNow();   // DateTimeOffset

// Display in the user's zone
var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");   // IANA on Linux; Windows ids also work
var local = TimeZoneInfo.ConvertTime(placedAt, zone);
string display = local.ToString("f", new CultureInfo("de-DE"));
```

| Type | Use |
| --- | --- |
| `DateTimeOffset` | Instant with offset; default for stored timestamps |
| `DateTime` with `Kind=Utc` | Only when an API requires it |
| `DateOnly`, `TimeOnly` | Calendar date or time of day without zone |
| `TimeZoneInfo` | Zone rules, including daylight saving |
| `TimeProvider` | Injectable clock for tests |

Never store local `DateTime` values. Never compute zone offsets by hand; use `TimeZoneInfo`. Time zone identifiers differ between Windows and IANA; `FindSystemTimeZoneById` accepts both on .NET 6+ with ICU, but check the target platform.

## Invariant Globalization Mode

```xml
<PropertyGroup>
  <InvariantGlobalization>true</InvariantGlobalization>
</PropertyGroup>
```

Invariant mode removes ICU data, shrinks the image, and makes every culture behave like invariant. It breaks culture-specific casing, sorting, and time zone display names. Use it only for services that never render culture-specific text.

## Localization in ASP.NET Core

```csharp
using Microsoft.Extensions.Localization;

builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    var cultures = new[] { "en-US", "de-DE", "fr-FR" };
    options.SetDefaultCulture("en-US")
        .AddSupportedCultures(cultures)
        .AddSupportedUICultures(cultures);
});

app.UseRequestLocalization();

public sealed class GreetingService(IStringLocalizer<GreetingService> localizer)
{
    public string Hello(string name) => localizer["Hello {0}", name];
}
```

Resource files live alongside the type: `Resources/GreetingService.de-DE.resx`. Keep the key in the default culture text (`"Hello {0}"`) so missing translations fall back correctly.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: culture-sensitive comparison for an identifier
if (code.Equals(expected, StringComparison.CurrentCultureIgnoreCase)) { }

// ✅ CORRECT: ordinal
if (code.Equals(expected, StringComparison.OrdinalIgnoreCase)) { }

// ❌ WRONG: current culture in a stored or sent number
var csv = $"{price},{quantity}";

// ✅ CORRECT: invariant
var csv = FormattableString.Invariant($"{price},{quantity}");

// ❌ WRONG: parsing user-entered CSV with the server culture
var value = double.Parse(field);

// ✅ CORRECT: explicit culture for the file format
var value = double.Parse(field, CultureInfo.InvariantCulture);

// ❌ WRONG: local DateTime stored in the database
var now = DateTime.Now;

// ✅ CORRECT: UTC offset
var now = TimeProvider.System.GetUtcNow();

// ❌ WRONG: hand-computed offset
var local = utc.AddHours(2);

// ✅ CORRECT: zone rules
var local = TimeZoneInfo.ConvertTime(utc, zone);
```

## Agent Gotchas

1. Agents call `ToUpper()` or `ToLower()` on identifiers; use `ToUpperInvariant()` for machine values.
2. Agents use `DateTime.Now` in services; inject `TimeProvider` and use UTC.
3. Agents omit `IFormatProvider` and then ship a German-formatted CSV to a US system.
4. Agents enable `InvariantGlobalization` and then wonder why sorting or display names changed.
5. Agents use Windows time zone ids on Linux without checking the platform.
6. Agents set `CultureInfo.CurrentCulture` globally on a shared server, which leaks between requests.

## Prerequisites

- .NET 10+ SDK; ICU libraries on Linux containers unless `InvariantGlobalization` is set
- `Microsoft.Extensions.Localization` for `IStringLocalizer`

## Knowledge Sources

Paraphrased from Microsoft Learn: "Globalization in .NET", "Best practices for using strings", "TimeZoneInfo", and "Localization in ASP.NET Core". Behavior of `FindSystemTimeZoneById` across platforms should be verified in the target container.

## Related Skills

- [file-io](file-io.md) - Culture-neutral file formats
- [serialization](serialization.md) - Invariant JSON numbers and dates
- [coding-standards](coding-standards.md) - Team rules for culture usage
- [logging](../../dotnet-api/references/logging.md) - Structured log formatting

## References

- [Microsoft Learn: Globalization in .NET](https://learn.microsoft.com/dotnet/standard/globalization-localization/)
- [Microsoft Learn: Best practices for strings](https://learn.microsoft.com/dotnet/standard/base-types/best-practices-strings)
- [Microsoft Learn: Localization in ASP.NET Core](https://learn.microsoft.com/aspnet/core/fundamentals/localization)
