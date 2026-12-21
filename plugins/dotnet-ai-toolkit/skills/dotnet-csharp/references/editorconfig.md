| Field | Value |
| --- | --- |
| name | editorconfig |
| description | .editorconfig for C# 14+ and .NET 10+: file structure and root setting, scope sections, language and naming rules, csharp_style options, dotnet_diagnostic severities, formatting enforcement with dotnet format, and sharing settings across a repository. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | .NET SDK (dotnet format), Roslyn analyzers |
| source | Microsoft Learn - EditorConfig settings for .NET code style, code-style rules; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# EditorConfig

## Overview

`.editorconfig` is a plain text file that sets formatting, style, and analyzer severity for every editor and for the build. Commit it at the repository root so the IDE, `dotnet format`, and CI all read the same rules. Keep it short: enable rules the team chose, and leave the rest at defaults.

## Decision Guide

| Need | Setting |
| --- | --- |
| Stop search from walking to parent folders | `root = true` at the top |
| Indentation and encoding for all files | `[*]` section |
| C# naming and language style | `[*.cs]` section |
| Severity of one analyzer rule | `dotnet_diagnostic.<ID>.severity` |
| Enforce style during build | `EnforceCodeStyleInBuild` in project file |
| Fix formatting in CI | `dotnet format --verify-no-changes` |
| Different rules for tests | Nested section such as `[tests/**.cs]` |

## Quick Reference

| Key | Example value | Applies to |
| --- | --- | --- |
| `indent_style` | `space` | All files |
| `indent_size` | `4` | All files |
| `end_of_line` | `crlf` or `lf` | All files |
| `insert_final_newline` | `true` | All files |
| `csharp_new_line_before_open_brace` | `all` | C# |
| `csharp_style_namespace_declarations` | `file_scoped:warning` | C# |
| `csharp_prefer_simple_using_statement` | `true:suggestion` | C# |
| `dotnet_sort_system_directives_first` | `true` | C# |
| `dotnet_style_qualification_for_field` | `false:warning` | C# |
| `dotnet_diagnostic.CA1822.severity` | `suggestion` | Analyzers |

## Complete Starter File

```ini
# Top-most EditorConfig file
root = true

[*]
indent_style = space
indent_size = 4
end_of_line = lf
charset = utf-8
trim_trailing_whitespace = true
insert_final_newline = true

[*.{json,yml,yaml,props,targets,csproj}]
indent_size = 2

[*.cs]
# Namespace and braces
csharp_style_namespace_declarations = file_scoped:warning
csharp_new_line_before_open_brace = all
csharp_prefer_braces = when_multiline:suggestion

# Using directives
dotnet_sort_system_directives_first = true
csharp_using_directive_placement = outside_namespace:warning

# this. and qualification
dotnet_style_qualification_for_field = false:warning
dotnet_style_qualification_for_property = false:warning
dotnet_style_qualification_for_method = false:warning

# var and language features
csharp_style_var_for_built_in_types = false:suggestion
csharp_style_var_when_type_is_apparent = true:suggestion
csharp_style_prefer_primary_constructors = true:suggestion
csharp_prefer_simple_using_statement = true:suggestion
dotnet_style_prefer_collection_expression = true:suggestion

# Null checks
csharp_style_throw_expression = true:suggestion
dotnet_style_coalesce_expression = true:warning

# Naming
dotnet_naming_rule.interface_should_be_prefixed_with_i.severity = warning
dotnet_naming_rule.interface_should_be_prefixed_with_i.symbols = interface
dotnet_naming_rule.interface_should_be_prefixed_with_i.style = prefix_i

dotnet_naming_symbols.interface.applicable_kinds = interface
dotnet_naming_symbols.interface.applicable_accessibilities = public, internal, private, protected

dotnet_naming_style.prefix_i.required_prefix = I
dotnet_naming_style.prefix_i.capitalization = pascal_case

dotnet_naming_rule.private_fields_underscore.severity = suggestion
dotnet_naming_rule.private_fields_underscore.symbols = private_fields
dotnet_naming_rule.private_fields_underscore.style = underscore_camel

dotnet_naming_symbols.private_fields.applicable_kinds = field
dotnet_naming_symbols.private_fields.applicable_accessibilities = private

dotnet_naming_style.underscore_camel.required_prefix = _
dotnet_naming_style.underscore_camel.capitalization = camel_case

# Analyzer severities
dotnet_diagnostic.CA1822.severity = suggestion
dotnet_diagnostic.CA2007.severity = none
dotnet_diagnostic.CA1062.severity = none
dotnet_diagnostic.CA2000.severity = warning
dotnet_diagnostic.CA2200.severity = error
dotnet_diagnostic.IDE0072.severity = warning

# underscores in test names are allowed
[tests/**.cs]
dotnet_diagnostic.CA1707.severity = none
```

## Sections and Precedence

A section header is a glob. Later sections override earlier ones when both match. Put broad rules first, then narrower ones.

| Glob | Matches |
| --- | --- |
| `[*]` | Every file |
| `[*.cs]` | C# files |
| `[*.{cs,vb}]` | C# or VB |
| `[src/**.cs]` | C# under `src` |
| `[tests/**.cs]` | C# under `tests` |

`root = true` in the top-level file stops the editor from merging parent `.editorconfig` files. Set it once at the repository root.

## Severity Values

| Value | Effect |
| --- | --- |
| `error` | Build fails |
| `warning` | Reported; fails only with warnings as errors |
| `suggestion` | IDE hint only |
| `silent` | Applied but not shown |
| `none` | Disabled |

Use `warning` for rules the team wants enforced and `suggestion` for preferences. Avoid turning many style rules to `error`, because that blocks work on minor formatting.

## Enforcing in Build and CI

```xml
<PropertyGroup>
  <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
  <AnalysisLevel>latest-recommended</AnalysisLevel>
</PropertyGroup>
```

```bash
dotnet format --verify-no-changes
dotnet format style --verify-no-changes --severity warn
```

The first command checks whitespace and formatting. The second checks code-style rules at warning severity or above. Run both in CI so a pull request fails on drift instead of waiting for review.

## Anti-Patterns to Avoid

```ini
# ❌ WRONG: no root, so parent configs leak in
[*.cs]
csharp_style_namespace_declarations = file_scoped:error

# ✅ CORRECT: root declared, rules explicit
root = true

[*.cs]
csharp_style_namespace_declarations = file_scoped:warning

# ❌ WRONG: every style rule as error
csharp_prefer_braces = true:error

# ✅ CORRECT: enforce the important ones; suggest the rest
csharp_prefer_braces = when_multiline:suggestion

# ❌ WRONG: duplicate severity for the same diagnostic in two sections
[*.cs]
dotnet_diagnostic.CA1822.severity = warning
[*.cs]
dotnet_diagnostic.CA1822.severity = none

# ✅ CORRECT: one definition, narrowest glob last
[*.cs]
dotnet_diagnostic.CA1822.severity = suggestion
[tests/**.cs]
dotnet_diagnostic.CA1822.severity = none
```

## Agent Gotchas

1. Agents omit `root = true`, so settings from a parent folder change behavior unexpectedly.
2. Agents write `error` for every rule and block builds on formatting.
3. Agents set `indent_style` in one place and `tabs` elsewhere, then wonder why files disagree.
4. Agents add rules that do not exist in the SDK version; the IDE then ignores them silently.
5. Agents forget that the IDE reads `.editorconfig` but the build reads it only with `EnforceCodeStyleInBuild`.
6. Agents change `end_of_line` on an existing repo and produce a whole-file diff.

## Prerequisites

- .NET 10+ SDK (includes `dotnet format`)
- Editor with EditorConfig support (Visual Studio, VS Code C# Dev Kit, Rider)

## Knowledge Sources

Paraphrased from Microsoft Learn: "EditorConfig settings for .NET code style" and "Code-style rule options". Rule names change between SDK versions; check the rule list for the SDK you install before adding one.

## Related Skills

- [roslyn-analyzers](roslyn-analyzers.md) - Analyzer severity and enforcement
- [coding-standards](coding-standards.md) - What the team decides to enforce
- [coding-smells](coding-smells.md) - Problems style rules do not catch

## References

- [Microsoft Learn: EditorConfig settings for .NET](https://learn.microsoft.com/dotnet/fundamentals/code-analysis/code-style-rule-options)
- [Microsoft Learn: dotnet format](https://learn.microsoft.com/dotnet/core/tools/dotnet-format)
