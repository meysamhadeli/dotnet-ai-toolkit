| Field | Value |
| --- | --- |
| name | data-entity |
| description | Simple (non-DDD) data entities for CRUD and reference data in .NET 10+ and C# 14+: when to use them instead of aggregates, an Entity base class, audit fields through a SaveChanges interceptor, soft delete with EF Core 10+ named query filters, strongly-typed IDs, Guid version 7 keys, EF Core mapping and constraints, DTO and projection mapping, validation at the edge, optimistic concurrency, and tests. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.EntityFrameworkCore 10+, Npgsql.EntityFrameworkCore.PostgreSQL 10+, FluentValidation, xunit |
| source | Microsoft Learn (EF Core entity types, indexes, value conversions, query filters, interceptors, Guid.CreateVersion7); meysamhadeli (booking-microservices); Andrew Lock; Vladimir Khorikov; Martin Fowler; paraphrased guidance |
| verified_with | .NET SDK 10.0.103 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# Data Entity

## Overview

A data entity is a class that maps one table and holds data with little behavior. It is the right model for reference data, catalogs, settings, admin screens, and any feature whose real rules are "the field is present, the length fits, the value is unique". Rules live at the boundary (validators, database constraints), the entity stays a data holder, and the response goes out as a DTO.

This is not a lesser style. Fowler's *anemic domain model* complaint targets systems that *have* rich rules and still scatter them across services. When a feature has few rules, a plain entity is the cheapest correct model. Choose it on purpose and move to [ddd](ddd.md) when invariants appear.

### Benefits

✅ Least code and least ceremony for CRUD features
✅ Easy for EF Core, tooling, and new team members
✅ Cross-cutting concerns (audit, soft delete, concurrency) apply uniformly through base types and interceptors
✅ Strongly-typed IDs and Guid v7 keys give type safety and index-friendly inserts at no cost
✅ A clear promotion path: tighten setters and add methods when rules show up

### What a data entity is not for

| Not here | Why | Use instead |
| --- | --- | --- |
| Rules that must hold across changes (state machines, limits, money) | Public setters let any caller break them | [ddd](ddd.md) |
| Cross-aggregate consistency and domain events | Entities do not raise events | [ddd](ddd.md), [event-driven-architecture](event-driven-architecture.md) |
| Read-heavy lists and reports | Loading entities is wasteful | Projections, see [cqrs](cqrs.md) |
| The API contract | Entities change with the schema | Request and response records |
| Authorization data in the response | Entity columns leak internals | Explicit DTOs |

## Decision Guide

| Situation | Use | Why |
| --- | --- | --- |
| Lookup or reference table (categories, countries) | Data entity | No rules beyond shape |
| Admin CRUD with a few validations | Data entity plus validator | Cheap and clear |
| Entity has a status with allowed transitions | [ddd](ddd.md) aggregate | Transition rules need one owner |
| Money, quantities, or limits with invariants | [ddd](ddd.md) aggregate | Invariants must always hold |
| Mixed: mostly data, one rule | Data entity with one method for the rule | Do not build a full aggregate for one rule |
| Needs `CreatedAt`, `UpdatedAt`, `CreatedBy` | `IAuditable` plus interceptor | Set in one place, not per handler |
| Rows must be recoverable | Soft delete with a named filter | Reads hide deleted rows by default |
| Rows must be erased (privacy request) | Hard delete or anonymize | Soft delete keeps the data |
| Many ID types passed around | Strongly-typed IDs | Wrong-ID bugs become compile errors |
| Large insert volume, `Guid` keys | `Guid.CreateVersion7()` | Time-ordered keys fragment indexes less than random v4 |
| Two users edit the same row | `xmin` row version | Detects lost updates |
| Expose to clients | Response record, `Select` projection | Hides columns, avoids over-fetching |

## Quick Reference

| Concern | Pattern |
| --- | --- |
| Identity | `TId Id` assigned at construction with `Guid.CreateVersion7()` |
| Base class | `Entity<TId>`; `AuditableEntity<TId>` adds timestamps and user |
| Properties | `required` plus `set` for pure data; `private set` plus a method once a rule appears |
| Audit | `IAuditable` stamped by a `SaveChangesInterceptor` using `TimeProvider` |
| Soft delete | `ISoftDeletable`, EF Core 10 named query filter, interceptor turns `DELETE` into `UPDATE` |
| Concurrency | `uint Version` mapped to `xmin` with `IsRowVersion()` |
| Mapping | `IEntityTypeConfiguration<T>`: table, max lengths, precision, indexes, check constraints |
| Reads | `AsNoTracking()` plus `Select` into a response record |
| Writes | Request record, then validator, then entity, then `SaveChangesAsync` |
| Validation | FluentValidation or DataAnnotations at the edge; constraints in the database |
| Never | Bind a request straight to an entity, or return an entity |

## Structure

```
src/Catalog/
├── Entities/
│   ├── Abstractions/
│   │   ├── Entity.cs
│   │   ├── IAuditable.cs
│   │   └── ISoftDeletable.cs
│   ├── CategoryId.cs
│   ├── ProductId.cs
│   ├── Category.cs
│   └── Product.cs
├── Persistence/
│   ├── CatalogDbContext.cs
│   ├── Configurations/
│   │   ├── CategoryConfiguration.cs
│   │   └── ProductConfiguration.cs
│   ├── Converters/EntityIdConverters.cs
│   ├── AuditInterceptor.cs
│   └── SoftDeleteExtensions.cs
├── Features/
│   └── Products/
│       ├── CreateProduct.cs               # request, validator, endpoint
│       ├── GetProduct.cs
│       ├── ListProducts.cs
│       └── ProductResponse.cs
└── Catalog.Tests/
```

In a vertical slice layout the request, validator, and endpoint sit together per feature; see [vertical-slice-architecture](vertical-slice-architecture.md).

## Templates

### Strongly-typed IDs and the base class

A raw `Guid` for every ID lets `GetProduct(categoryId)` compile. A `readonly record struct` per ID turns that into a compile error with no allocation. A static abstract interface member lets the base class create an ID without reflection.

```csharp
// Entities/Abstractions/Entity.cs
public interface IEntityId<TSelf> where TSelf : struct, IEntityId<TSelf>
{
    Guid Value { get; }
    static abstract TSelf New();
}

public abstract class Entity<TId> where TId : struct, IEntityId<TId>
{
    // Time-ordered Guid assigned on construction. EF Core overwrites it when it materializes a row.
    public TId Id { get; init; } = TId.New();
}

// Entities/CategoryId.cs
[JsonConverter(typeof(CategoryIdJsonConverter))]
public readonly record struct CategoryId(Guid Value) : IEntityId<CategoryId>, IParsable<CategoryId>
{
    public static CategoryId New() => new(Guid.CreateVersion7());

    // Minimal API route and query binding.
    public static CategoryId Parse(string s, IFormatProvider? provider) => new(Guid.Parse(s, provider));

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out CategoryId result)
    {
        var ok = Guid.TryParse(s, provider, out var guid);
        result = new CategoryId(guid);
        return ok;
    }

    public override string ToString() => Value.ToString();
}

public sealed class CategoryIdJsonConverter : JsonConverter<CategoryId>
{
    public override CategoryId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetGuid());

    public override void Write(Utf8JsonWriter writer, CategoryId value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
```

`ProductId` is identical with its own name. A source generator removes the repetition if you have many (the StronglyTypedId and Vogen packages exist for this); the hand-written version is short and has no dependency.

### Why Guid v7

| Key | Sortable by time | Index locality | Notes |
| --- | --- | --- | --- |
| `Guid.NewGuid()` (v4) | No | Random inserts spread across the B-tree | Page splits and cache misses at scale |
| `Guid.CreateVersion7()` | Yes (millisecond prefix) | Inserts land near the end | Available since .NET 9 |
| `bigint` identity | Yes | Best | Needs the database to assign, harder across services |

Points to remember:

- Time-ordered keys leak the creation time. Never use an ID as a secret or a capability token.
- PostgreSQL compares `uuid` bytewise, so v7 stays ordered. SQL Server orders `uniqueidentifier` differently, so v7 is not sequential there; use its sequential generator instead.
- Generate the key in the application (`ValueGeneratedNever`). The row has its ID before `SaveChanges`, which simplifies relationships, events, and idempotent retries.
- For tests, `Guid.CreateVersion7(DateTimeOffset)` makes a v7 value for a chosen timestamp.

### Auditing and soft delete contracts

```csharp
// Entities/Abstractions/IAuditable.cs
public interface IAuditable
{
    DateTimeOffset CreatedAt { get; set; }
    DateTimeOffset UpdatedAt { get; set; }
    string? CreatedBy { get; set; }
    string? UpdatedBy { get; set; }
}

public abstract class AuditableEntity<TId> : Entity<TId>, IAuditable where TId : struct, IEntityId<TId>
{
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string? CreatedBy { get; set; }
    public string? UpdatedBy { get; set; }
}

// Entities/Abstractions/ISoftDeletable.cs
public interface ISoftDeletable
{
    bool IsDeleted { get; set; }
    DateTimeOffset? DeletedAt { get; set; }
    string? DeletedBy { get; set; }
}
```

Public setters on these cross-cutting fields are deliberate: an interceptor writes them, and handlers never do.

### Entities

```csharp
// Entities/Category.cs
public sealed class Category : AuditableEntity<CategoryId>, ISoftDeletable
{
    public required string Name { get; set; }
    public required string Slug { get; set; }

    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public string? DeletedBy { get; set; }
}

// Entities/Product.cs
public sealed class Product : AuditableEntity<ProductId>, ISoftDeletable
{
    public required string Name { get; set; }
    public required string Sku { get; set; }
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public string Currency { get; set; } = "EUR";
    public CategoryId CategoryId { get; set; }
    public Category? Category { get; set; }

    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public string? DeletedBy { get; set; }

    public uint Version { get; set; }          // PostgreSQL xmin
}
```

`required` makes object initializers supply the columns that cannot be null. EF Core materializes rows without running `required` checks, so this affects only your own construction code.

### DbContext, converters, and conventions

```csharp
public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options)
{
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogDbContext).Assembly);

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Applies to keys, foreign keys, and plain properties of these types.
        configurationBuilder.Properties<CategoryId>().HaveConversion<CategoryIdConverter>();
        configurationBuilder.Properties<ProductId>().HaveConversion<ProductIdConverter>();
    }
}

// Persistence/Converters/EntityIdConverters.cs
public sealed class CategoryIdConverter() : ValueConverter<CategoryId, Guid>(id => id.Value, value => new CategoryId(value));
public sealed class ProductIdConverter() : ValueConverter<ProductId, Guid>(id => id.Value, value => new ProductId(value));
```

The converters are written out because a generic converter that calls a static abstract member inside the conversion lambda cannot be compiled into an expression tree.

### Mapping with constraints

Declare lengths, precision, indexes, and check constraints explicitly. Conventions give `text` columns without limits and no uniqueness. For PostgreSQL naming and configuration details see [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md).

```csharp
public sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.ToTable("categories");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();

        builder.Property(c => c.Name).HasMaxLength(120).IsRequired();
        builder.Property(c => c.Slug).HasMaxLength(120).IsRequired();
        builder.Property(c => c.CreatedBy).HasMaxLength(64);
        builder.Property(c => c.UpdatedBy).HasMaxLength(64);
        builder.Property(c => c.DeletedBy).HasMaxLength(64);
        builder.Property(c => c.IsDeleted).HasColumnName("is_deleted");

        // Unique among live rows only, so a soft-deleted slug can be reused.
        builder.HasIndex(c => c.Slug).IsUnique().HasFilter("\"is_deleted\" = false");

        builder.HasSoftDeleteFilter();
    }
}

public sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable("products", t => t.HasCheckConstraint("ck_products_price_non_negative", "price >= 0"));
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();

        builder.Property(p => p.Name).HasMaxLength(200).IsRequired();
        builder.Property(p => p.Sku).HasMaxLength(40).IsRequired();
        builder.Property(p => p.Description).HasMaxLength(4000);
        builder.Property(p => p.Price).HasPrecision(18, 2);
        builder.Property(p => p.Currency).HasMaxLength(3).IsFixedLength();
        builder.Property(p => p.IsDeleted).HasColumnName("is_deleted");

        // Explicit column name: a naming convention otherwise creates a dead "version" column.
        builder.Property(p => p.Version).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();

        builder.HasOne(p => p.Category).WithMany().HasForeignKey(p => p.CategoryId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => p.Sku).IsUnique().HasFilter("\"is_deleted\" = false");
        builder.HasIndex(p => new { p.CategoryId, p.Name });

        builder.HasSoftDeleteFilter();
    }
}
```

Why these choices:

- `Restrict` on the category foreign key: deleting a category that still has products should fail loudly. With soft delete, rows are not removed, so cascades never fire; handle dependents in the use case.
- The filtered unique index lets a deleted SKU be reused. Without the filter, a soft-deleted row blocks the SKU forever.
- The check constraint is the last line of defense if someone writes to the table by another path.

### Soft delete with a named query filter

EF Core 10 supports named query filters, so soft delete can be ignored without disabling other filters (tenant, for instance).

```csharp
// Persistence/SoftDeleteExtensions.cs
public static class SoftDeleteExtensions
{
    public const string FilterName = "SoftDelete";

    public static EntityTypeBuilder<T> HasSoftDeleteFilter<T>(this EntityTypeBuilder<T> builder)
        where T : class, ISoftDeletable =>
        builder.HasQueryFilter(FilterName, e => !e.IsDeleted);

    // Admin queries: show soft-deleted rows, keep every other filter active.
    public static IQueryable<T> IncludingDeleted<T>(this IQueryable<T> query) where T : class, ISoftDeletable =>
        query.IgnoreQueryFilters([FilterName]);
}
```

Behavior to know:

- `Find`, `FirstOrDefault`, and `Include` all respect the filter. Raw SQL and `ExecuteUpdate`/`ExecuteDelete` do not go through the change tracker, so the interceptor below does not run for them; ExecuteUpdate still applies the filter to the rows it selects.
- A filter on the principal of a required relationship can hide the principal and leave orphans in results. Mark such relationships optional or filter both sides.
- Soft delete is not erasure. If a person asks for removal, anonymize or hard delete the personal data.

### The SaveChanges interceptor

One interceptor stamps audit fields and converts deletes into updates for every entity that opts in.

```csharp
public interface ICurrentUser
{
    string? Id { get; }
}

public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public string? Id => accessor.HttpContext?.User.FindFirst("sub")?.Value;
}

public sealed class AuditInterceptor(TimeProvider clock, ICurrentUser currentUser) : SaveChangesInterceptor
{
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        if (eventData.Context is { } context)
            Apply(context);

        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } context)
            Apply(context);

        return result;
    }

    private void Apply(DbContext context)
    {
        var now = clock.GetUtcNow();
        var user = currentUser.Id;

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry is { State: EntityState.Deleted, Entity: ISoftDeletable softDeletable })
            {
                softDeletable.IsDeleted = true;
                softDeletable.DeletedAt = now;
                softDeletable.DeletedBy = user;
                entry.State = EntityState.Modified;              // UPDATE instead of DELETE
            }

            if (entry.Entity is not IAuditable auditable)
                continue;

            switch (entry.State)
            {
                case EntityState.Added:
                    auditable.CreatedAt = auditable.UpdatedAt = now;
                    auditable.CreatedBy = auditable.UpdatedBy = user;
                    break;

                case EntityState.Modified:
                    entry.Property(nameof(IAuditable.CreatedAt)).IsModified = false;   // never overwrite creation data
                    entry.Property(nameof(IAuditable.CreatedBy)).IsModified = false;
                    auditable.UpdatedAt = now;
                    auditable.UpdatedBy = user;
                    break;
            }
        }
    }
}
```

Registration (one interceptor per scope, resolved from DI so it can take `TimeProvider` and `ICurrentUser`):

```csharp
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddScoped<AuditInterceptor>();

builder.Services.AddDbContext<CatalogDbContext>((sp, options) => options
    .UseNpgsql(builder.Configuration.GetConnectionString("Database"))
    .UseSnakeCaseNamingConvention()
    .AddInterceptors(sp.GetRequiredService<AuditInterceptor>()));
```

If you pool contexts (`AddDbContextPool`), the context cannot hold per-request state and a scoped interceptor creates a lifetime mismatch. Use plain `AddDbContext` with scoped interceptors, or resolve the user at call time from an ambient accessor.

### Request and response records, and projection

Never bind a request directly to an entity. A client could set `IsDeleted`, `CreatedBy`, or `Id` (mass assignment, an OWASP access-control risk). A request record lists exactly what the client may send.

```csharp
public sealed record CreateProductRequest(string Name, string Sku, string? Description, decimal Price, string Currency, Guid CategoryId);
public sealed record UpdateProductRequest(string Name, string? Description, decimal Price, uint Version);
public sealed record ProductResponse(Guid Id, string Name, string Sku, string? Description, decimal Price, string Currency, string Category, uint Version);

public static class ProductProjections
{
    // One expression tree used by every read: EF translates it to a narrow SELECT.
    public static readonly Expression<Func<Product, ProductResponse>> ToResponse = p => new ProductResponse(
        p.Id.Value, p.Name, p.Sku, p.Description, p.Price, p.Currency, p.Category!.Name, p.Version);
}
```

Projection keeps the SQL to the needed columns, skips change tracking, and avoids loading navigations. A reflection mapper (AutoMapper) hides mapping errors until runtime and moved to a commercial license in 2025; a hand-written projection or a compile-time generator such as Mapperly keeps mapping visible and checked by the compiler.

### Validation at the edge

Validate the request before touching the database. Shape rules (required, length, range) go in a validator; uniqueness and referential rules are checked in the handler and backed by constraints. See [fluent-validation](../../dotnet-api/references/fluent-validation.md).

```csharp
public sealed class CreateProductValidator : AbstractValidator<CreateProductRequest>
{
    public CreateProductValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Sku).NotEmpty().MaximumLength(40).Matches("^[A-Z0-9-]+$");
        RuleFor(x => x.Description).MaximumLength(4000);
        RuleFor(x => x.Price).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, ignoreTrailingZeros: true);
        RuleFor(x => x.Currency).Length(3).Matches("^[A-Z]{3}$");
        RuleFor(x => x.CategoryId).NotEmpty();
    }
}
```

The validator and the database constraint should agree. If they drift, the validator hides the database error in tests but production writes from other paths still fail.

### CRUD endpoints

```csharp
public static class ProductEndpoints
{
    public static IEndpointRouteBuilder MapProductEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/products").WithTags("Products");

        group.MapPost("/", Create);
        group.MapGet("/{id}", Get);
        group.MapGet("/", List);
        group.MapPut("/{id}", Update);
        group.MapDelete("/{id}", Delete);

        return app;
    }

    private static async Task<Results<Created<ProductResponse>, ValidationProblem, Conflict<ProblemDetails>, NotFound>> Create(
        CreateProductRequest request,
        IValidator<CreateProductRequest> validator,
        CatalogDbContext db,
        CancellationToken ct)
    {
        var validation = await validator.ValidateAsync(request, ct);
        if (!validation.IsValid)
            return TypedResults.ValidationProblem(validation.ToDictionary());

        var categoryId = new CategoryId(request.CategoryId);
        if (!await db.Categories.AnyAsync(c => c.Id == categoryId, ct))
            return TypedResults.NotFound();

        var product = new Product
        {
            Name = request.Name.Trim(),
            Sku = request.Sku,
            Description = request.Description,
            Price = request.Price,
            Currency = request.Currency,
            CategoryId = categoryId
        };

        db.Products.Add(product);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return TypedResults.Conflict(new ProblemDetails { Title = "SKU already exists", Status = StatusCodes.Status409Conflict });
        }

        var response = await db.Products.AsNoTracking()
            .Where(p => p.Id == product.Id)
            .Select(ProductProjections.ToResponse)
            .SingleAsync(ct);

        return TypedResults.Created($"/products/{response.Id}", response);
    }

    private static async Task<Results<Ok<ProductResponse>, NotFound>> Get(ProductId id, CatalogDbContext db, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking()
            .Where(p => p.Id == id)
            .Select(ProductProjections.ToResponse)
            .FirstOrDefaultAsync(ct);

        return product is null ? TypedResults.NotFound() : TypedResults.Ok(product);
    }

    private static async Task<Ok<PagedResponse<ProductResponse>>> List(
        CatalogDbContext db, CancellationToken ct, int page = 1, int pageSize = 20)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);                         // never trust the client for page size

        var query = db.Products.AsNoTracking();
        var total = await query.CountAsync(ct);

        var items = await query
            .OrderBy(p => p.Name).ThenBy(p => p.Id)                       // stable order, ID breaks ties
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(ProductProjections.ToResponse)
            .ToListAsync(ct);

        return TypedResults.Ok(new PagedResponse<ProductResponse>(items, page, pageSize, total));
    }

    private static async Task<Results<NoContent, NotFound, Conflict<ProblemDetails>>> Update(
        ProductId id, UpdateProductRequest request, CatalogDbContext db, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (product is null)
            return TypedResults.NotFound();

        // Tell EF which version the client saw; a mismatch throws instead of overwriting.
        db.Entry(product).Property(p => p.Version).OriginalValue = request.Version;

        product.Name = request.Name.Trim();
        product.Description = request.Description;
        product.Price = request.Price;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return TypedResults.Conflict(new ProblemDetails { Title = "The product was changed by someone else", Status = StatusCodes.Status409Conflict });
        }

        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, NotFound>> Delete(ProductId id, CatalogDbContext db, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (product is null)
            return TypedResults.NotFound();

        db.Products.Remove(product);                                      // interceptor turns this into a soft delete
        await db.SaveChangesAsync(ct);

        return TypedResults.NoContent();
    }
}

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);
```

Notes:

- `ProductId id` in a route parameter works because the type implements `IParsable<T>`; an unparsable route returns 400 automatically.
- Update validation (a validator for `UpdateProductRequest`) is the same shape as create and is omitted for length. Register validators with `AddValidatorsFromAssemblyContaining<T>()`.
- For large tables, offset paging gets slower as `page` grows. Switch to keyset paging (`WHERE (name, id) > (@lastName, @lastId)`) when needed.
- Return `ProblemDetails` consistently; see [problem-details](../../dotnet-api/references/problem-details.md).

### Optimistic concurrency

Without a row version, last writer wins and the first edit is lost silently. Send the row version in the response, require it in the update request, and set it as the `OriginalValue` before saving, as in `Update` above. PostgreSQL's `xmin` needs no extra column. See [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md).

### Promoting an entity to an aggregate

When a field gains a rule, tighten that part of the model and leave the rest alone. A typical first step:

```csharp
// Before: the rule is only in a validator, any code path can set a bad price.
public decimal Price { get; set; }

// After: the rule moves into the entity. The setter closes, a method opens.
public decimal Price { get; private set; }

public Result ChangePrice(decimal newPrice)
{
    if (newPrice < 0)
        return Result.Failure(ProductErrors.NegativePrice);

    Price = newPrice;
    return Result.Success();
}
```

Next steps as pressure grows: a factory for creation, value objects (`Money`), then domain events. EF Core can map private setters and backing fields, so the schema usually does not change. See [ddd](ddd.md).

## Testing

Entities with no behavior need few unit tests. Put effort where the risk is: validators, the interceptor, the mapping, and constraints against a real PostgreSQL. See [unit-testing](../../dotnet-testing/references/unit-testing.md) and [integration-testing](../../dotnet-testing/references/integration-testing.md).

### Validator tests

```csharp
public sealed class CreateProductValidatorTests
{
    private static readonly CreateProductValidator Validator = new();

    private static CreateProductRequest Valid() => new("Pen", "PEN-001", null, 2.50m, "EUR", Guid.CreateVersion7());

    [Fact]
    public void Valid_request_passes() => Assert.True(Validator.Validate(Valid()).IsValid);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Name_is_required(string name) =>
        Assert.False(Validator.Validate(Valid() with { Name = name }).IsValid);

    [Theory]
    [InlineData("pen 001")]
    [InlineData("<script>")]
    public void Sku_rejects_unexpected_characters(string sku) =>
        Assert.False(Validator.Validate(Valid() with { Sku = sku }).IsValid);

    [Fact]
    public void Price_cannot_be_negative() =>
        Assert.False(Validator.Validate(Valid() with { Price = -0.01m }).IsValid);
}
```

### ID tests

```csharp
public sealed class CategoryIdTests
{
    [Fact]
    public void New_creates_time_ordered_ids()
    {
        var earlier = CategoryId.New();
        Thread.Sleep(2);
        var later = CategoryId.New();

        Assert.True(earlier.Value.CompareTo(later.Value) < 0);
    }

    [Fact]
    public void Json_round_trips_as_a_plain_guid_string()
    {
        var id = CategoryId.New();

        var json = JsonSerializer.Serialize(id);

        Assert.Equal($"\"{id.Value}\"", json);
        Assert.Equal(id, JsonSerializer.Deserialize<CategoryId>(json));
    }

    [Fact]
    public void TryParse_rejects_garbage() =>
        Assert.False(CategoryId.TryParse("not-a-guid", null, out _));
}
```

`Guid.CompareTo` follows .NET's byte ordering, not PostgreSQL's, so use it only to check ordering of v7 values in a single process, and use a fake clock where you need exact time control.

### Interceptor, soft delete, and constraint tests

These run against a real database in a container. `PostgresFixture` and `CreateContext` are helpers you write around Testcontainers; they apply migrations and wire the interceptor with a `FakeTimeProvider`.

```csharp
public sealed class CatalogPersistenceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Save_stamps_audit_fields_from_the_clock()
    {
        fixture.Clock.SetUtcNow(new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero));
        await using var db = fixture.CreateContext(user: "alice");

        var category = new Category { Name = "Books", Slug = "books" };
        db.Categories.Add(category);
        await db.SaveChangesAsync();

        Assert.Equal(fixture.Clock.GetUtcNow(), category.CreatedAt);
        Assert.Equal("alice", category.CreatedBy);

        fixture.Clock.Advance(TimeSpan.FromHours(1));
        category.Name = "Books and Media";
        await db.SaveChangesAsync();

        Assert.Equal(new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero), category.CreatedAt);
        Assert.Equal(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero), category.UpdatedAt);
    }

    [Fact]
    public async Task Remove_soft_deletes_and_hides_the_row()
    {
        await using var db = fixture.CreateContext();
        var category = new Category { Name = "Toys", Slug = "toys" };
        db.Categories.Add(category);
        await db.SaveChangesAsync();

        db.Categories.Remove(category);
        await db.SaveChangesAsync();

        Assert.False(await db.Categories.AnyAsync(c => c.Id == category.Id));

        var hidden = await db.Categories.IncludingDeleted().SingleAsync(c => c.Id == category.Id);
        Assert.True(hidden.IsDeleted);
        Assert.NotNull(hidden.DeletedAt);
    }

    [Fact]
    public async Task Slug_can_be_reused_after_soft_delete_but_not_while_live()
    {
        await using var db = fixture.CreateContext();
        var first = new Category { Name = "Games", Slug = "games" };
        db.Categories.Add(first);
        await db.SaveChangesAsync();

        db.Categories.Add(new Category { Name = "Games 2", Slug = "games" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.Categories.Remove(await db.Categories.SingleAsync(c => c.Id == first.Id));
        await db.SaveChangesAsync();

        db.Categories.Add(new Category { Name = "Games 3", Slug = "games" });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Negative_price_is_rejected_by_the_database()
    {
        await using var db = fixture.CreateContext();
        var category = new Category { Name = "Food", Slug = "food" };
        db.Categories.Add(category);
        db.Products.Add(new Product { Name = "Bad", Sku = "BAD-1", Price = -1m, CategoryId = category.Id });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Model_matches_the_migrations()
    {
        await using var db = fixture.CreateContext();

        Assert.False(db.Database.HasPendingModelChanges());
    }
}
```

### Endpoint tests

A `WebApplicationFactory` test proves the whole slice: binding, validation, persistence, and the response shape.

```csharp
public sealed class ProductEndpointTests(CatalogApiFactory factory) : IClassFixture<CatalogApiFactory>
{
    [Fact]
    public async Task Create_then_get_returns_the_projection_without_internal_columns()
    {
        var client = factory.CreateClient();
        var categoryId = await factory.SeedCategoryAsync("Pens", "pens");

        var created = await client.PostAsJsonAsync("/products",
            new CreateProductRequest("Ballpoint", "BALL-1", null, 1.20m, "EUR", categoryId.Value));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var body = await created.Content.ReadAsStringAsync();
        Assert.DoesNotContain("isDeleted", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("createdBy", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Invalid_request_returns_a_validation_problem()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/products",
            new CreateProductRequest("", "bad sku", null, -1m, "EU", Guid.Empty));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("Name", problem!.Errors.Keys);
    }

    [Fact]
    public async Task Stale_version_returns_conflict()
    {
        var client = factory.CreateClient();
        var product = await factory.SeedProductAsync();

        var first = await client.PutAsJsonAsync($"/products/{product.Id}", new UpdateProductRequest("New name", null, 3m, product.Version));
        var second = await client.PutAsJsonAsync($"/products/{product.Id}", new UpdateProductRequest("Other name", null, 4m, product.Version));

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }
}
```

## Critical Rules

1. **Use a data entity only where rules are shape-level.** If a field has a rule that must hold across changes, tighten that part (private setter plus method) or use [ddd](ddd.md); a public setter cannot defend an invariant.
2. **Never bind a request to an entity, and never return one.** Request and response records define the contract and prevent mass assignment and over-posting.
3. **Declare lengths, precision, indexes, and check constraints in `IEntityTypeConfiguration<T>`.** Conventions create unbounded text and no uniqueness.
4. **Back every uniqueness rule with a unique index** and handle the violation as a conflict. A pre-check alone races under concurrency.
5. **Stamp audit fields in an interceptor from `TimeProvider`.** Per-handler stamping is forgotten; a wall clock makes tests brittle.
6. **Never overwrite `CreatedAt` and `CreatedBy` on update.** Mark them unmodified in the interceptor so a client-supplied value cannot slip through.
7. **Soft delete is a filter plus an interceptor, not a convention.** Use a named query filter so admin reads ignore only that filter, and make unique indexes partial on `is_deleted = false`.
8. **Soft delete is not erasure.** Personal data subject to a removal request needs hard delete or anonymization.
9. **Generate IDs in the application with `Guid.CreateVersion7()`** and set `ValueGeneratedNever()`. Never treat an ID as a secret; v7 contains a timestamp.
10. **Use strongly-typed IDs** with a converter registered as a convention. One mix-up compiles otherwise.
11. **Project with `Select` and `AsNoTracking()` for reads.** Loading and mapping whole entities wastes memory and exposes columns.
12. **Cap page size and give pages a stable order** that ends in the ID. Unordered paging duplicates and drops rows.
13. **Use an optimistic concurrency token on rows users edit**, and require the client's version in update requests.
14. **Validate at the edge and constrain in the database.** Each catches what the other cannot (shape versus races and other write paths).
15. **Do not add methods just to hide setters.** A class with private setters and one `SetX` method per field is a data entity with extra steps; either keep the data holder or model real behavior.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: request bound directly to the entity, client can set IsDeleted, CreatedBy, even Id
app.MapPost("/products", async (Product product, CatalogDbContext db) =>
{
    db.Products.Add(product);
    await db.SaveChangesAsync();
});

// ✅ CORRECT: request record lists exactly what the client may send, server sets the rest
app.MapPost("/products", async (CreateProductRequest request, CatalogDbContext db, CancellationToken ct) =>
{
    var product = new Product { Name = request.Name, Sku = request.Sku, CategoryId = new CategoryId(request.CategoryId) };
    db.Products.Add(product);
    await db.SaveChangesAsync(ct);
});

// ❌ WRONG: entity returned, leaks audit and internal columns and ties clients to the schema
app.MapGet("/products/{id}", async (ProductId id, CatalogDbContext db) => await db.Products.FindAsync(id));

// ✅ CORRECT: projection to a response record, one narrow SELECT
app.MapGet("/products/{id}", async (ProductId id, CatalogDbContext db, CancellationToken ct) =>
    await db.Products.AsNoTracking().Where(p => p.Id == id).Select(ProductProjections.ToResponse).FirstOrDefaultAsync(ct));

// ❌ WRONG: no mapping config, text columns without limits, slug not unique
modelBuilder.Entity<Category>();

// ✅ CORRECT: explicit lengths and a unique index among live rows
builder.Property(c => c.Slug).HasMaxLength(120).IsRequired();
builder.HasIndex(c => c.Slug).IsUnique().HasFilter("\"is_deleted\" = false");

// ❌ WRONG: audit timestamps set in every handler, forgotten in some, uses the wall clock
product.UpdatedAt = DateTime.UtcNow;

// ✅ CORRECT: one interceptor stamps from TimeProvider for every IAuditable
auditable.UpdatedAt = clock.GetUtcNow();

// ❌ WRONG: random Guid v4 keys on a large table, inserts scatter across the index
public Guid Id { get; init; } = Guid.NewGuid();

// ✅ CORRECT: time-ordered v7 key created in the application
public TId Id { get; init; } = TId.New();     // New() => new(Guid.CreateVersion7())

// ❌ WRONG: soft-deleted row still blocks the unique slug forever
builder.HasIndex(c => c.Slug).IsUnique();

// ✅ CORRECT: unique only among live rows
builder.HasIndex(c => c.Slug).IsUnique().HasFilter("\"is_deleted\" = false");

// ❌ WRONG: deleting through IgnoreQueryFilters() for every admin query turns off tenant filters too
var all = await db.Products.IgnoreQueryFilters().ToListAsync(ct);

// ✅ CORRECT: EF Core 10 named filter, ignore only soft delete
var all = await db.Products.IgnoreQueryFilters([SoftDeleteExtensions.FilterName]).ToListAsync(ct);

// ❌ WRONG: throwing from a property setter, EF Core runs it while materializing rows
public decimal Price { get; set => field = value < 0 ? throw new ArgumentOutOfRangeException(nameof(value)) : value; }

// ✅ CORRECT: the entity holds data, the boundary validator enforces the rule, a check constraint backs it
RuleFor(x => x.Price).GreaterThanOrEqualTo(0);
builder.ToTable("products", t => t.HasCheckConstraint("ck_products_price_non_negative", "price >= 0"));

// ❌ WRONG: raw Guid IDs, a category ID is accepted where a product ID is expected
Product? Find(Guid id);
Find(category.Id);

// ✅ CORRECT: typed IDs, the mix-up does not compile
Product? Find(ProductId id);
Find(category.Id);   // compile error

// ❌ WRONG: unbounded page size and no stable order, a client asks for a million rows
db.Products.Skip((page - 1) * pageSize).Take(pageSize);

// ✅ CORRECT: clamp the size, order by a stable key ending in the ID
pageSize = Math.Clamp(pageSize, 1, 100);
db.Products.OrderBy(p => p.Name).ThenBy(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize);

// ❌ WRONG: last write wins, the first editor's change is lost without notice
product.Name = request.Name;
await db.SaveChangesAsync(ct);

// ✅ CORRECT: client sends the version it read, a mismatch becomes a 409
db.Entry(product).Property(p => p.Version).OriginalValue = request.Version;
product.Name = request.Name;
await db.SaveChangesAsync(ct);   // catch DbUpdateConcurrencyException
```

## Agent Gotchas

1. Agents bind requests directly to entities and return entities from endpoints. Always use request and response records.
2. Agents add repository and unit-of-work wrappers around `DbContext` for simple CRUD. Use the context directly unless there is a reason; see [repository](repository.md).
3. Agents map with AutoMapper by default. It is no longer free for commercial use in recent versions; write projections by hand or use a compile-time generator.
4. Agents generate `Guid.NewGuid()` for keys. Use `Guid.CreateVersion7()` (.NET 9 and later).
5. Agents write `HasQueryFilter(e => !e.IsDeleted)` and later `IgnoreQueryFilters()` with no arguments. In EF Core 10 name the filter and ignore it by name.
6. Agents forget that `ExecuteUpdate`, `ExecuteDelete`, and raw SQL bypass the change tracker and the interceptor, so audit fields and soft delete are not applied to them.
7. Agents forget the unique index on soft-deleted tables must be partial.
8. Agents configure `UseXminAsConcurrencyToken()`, which was removed from the provider. Use a `uint` property with `IsRowVersion()` and an explicit `xmin` column name.
9. Agents use `DateTime.UtcNow` in audit code. Inject `TimeProvider` and use `FakeTimeProvider` in tests.
10. Agents add `required` and expect EF to enforce it on materialization. It only affects C# object initializers; add `IsRequired()` for the column.
11. Agents put business rules in setters or entity constructors for CRUD entities and break materialization. Either move the rule to the validator or model it with [ddd](ddd.md).
12. Agents use `AddDbContextPool` with a scoped interceptor and capture per-request state. Use `AddDbContext`.
13. Agents use `Include` chains to build responses. Use `Select`; EF generates the joins.
14. Agents skip `AsNoTracking()` on read endpoints, so the change tracker holds every row it returns.
15. Agents treat `IsDeleted` as satisfying a privacy erasure request. It does not.

## Prerequisites

| Item | Version |
| --- | --- |
| .NET SDK | 10.0 (C# 14) |
| Microsoft.EntityFrameworkCore | 10.0.x |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.x |
| EFCore.NamingConventions | 10.0.x (optional, `UseSnakeCaseNamingConvention`) |
| FluentValidation, FluentValidation.DependencyInjectionExtensions | 11.x or 12.x |
| xunit (or xunit.v3) | 2.9.x or 3.x |
| Testcontainers.PostgreSql | 4.x |
| Microsoft.Extensions.TimeProvider.Testing | 10.x |
| Microsoft.AspNetCore.Mvc.Testing | 10.0.x |

`Guid.CreateVersion7()` and `Guid.CreateVersion7(DateTimeOffset)` need .NET 9 or later. Named query filters (`HasQueryFilter(name, ...)`, `IgnoreQueryFilters(names)`) need EF Core 10.

## Knowledge Sources

- Microsoft Learn: EF Core entity types, indexes, value conversions, global query filters (including named filters in EF Core 10), SaveChanges interceptors, check constraints, and `Guid.CreateVersion7`.
- meysamhadeli/booking-microservices: EF Core entity mapping in a microservice setup (specific patterns unverified).
- Andrew Lock: strongly-typed entity IDs with EF Core, including the converter-per-type approach and JSON and model-binding concerns.
- Vladimir Khorikov (Enterprise Craftsmanship): when entities need behavior and where validation belongs.
- Martin Fowler: the anemic domain model discussion, used to frame when plain data entities are acceptable.
- Search results on soft deletes in EF Core 10 (interceptors, named filters, cascades) were used to confirm the named-filter and interceptor approach.

Not independently verified: AutoMapper's 2025 commercial license change (recalled from public announcements, check current terms); SQL Server's `uniqueidentifier` ordering versus v7 and Npgsql's default Guid generation for EF Core 10 (ID generation is done in the application here, so neither matters to the examples); `HasFilter` raw SQL column names with the snake-case convention (the examples set `is_deleted` explicitly); the exact set of Minimal API binding rules for custom `IParsable<T>` types in .NET 10; `HasPendingModelChanges()` availability in the EF Core 10 `DatabaseFacade`.

## Related Skills

- [ddd](ddd.md) - Aggregates and value objects when rules must hold
- [repository](repository.md) - When a data-access abstraction is worth it
- [cqrs](cqrs.md) - Read-side projections and write-side commands
- [clean-architecture](clean-architecture.md) - Where entities sit in a layered solution
- [vertical-slice-architecture](vertical-slice-architecture.md) - Slice-per-feature layout for CRUD
- [modular-monolith](modular-monolith.md) - Module-owned tables and schemas
- [microservice](microservice.md) - Service-owned data
- [ef-core-postgres](../../dotnet-api/references/ef-core-postgres.md) - PostgreSQL mapping, xmin, naming, migrations
- [fluent-validation](../../dotnet-api/references/fluent-validation.md) - Edge validation rules
- [problem-details](../../dotnet-api/references/problem-details.md) - Error responses for conflicts and validation
- [unit-testing](../../dotnet-testing/references/unit-testing.md) - Validator and ID tests
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Real PostgreSQL tests

## References

- [EF Core: Entity types](https://learn.microsoft.com/en-us/ef/core/modeling/entity-types)
- [EF Core: Indexes](https://learn.microsoft.com/en-us/ef/core/modeling/indexes)
- [EF Core: Value conversions](https://learn.microsoft.com/en-us/ef/core/modeling/value-conversions)
- [EF Core: Global query filters](https://learn.microsoft.com/en-us/ef/core/querying/filters)
- [EF Core: Interceptors](https://learn.microsoft.com/en-us/ef/core/logging-events-diagnostics/interceptors)
- [EF Core: Generated values](https://learn.microsoft.com/en-us/ef/core/modeling/generated-properties)
- [What's new in EF Core 10](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-10.0/whatsnew)
- [Guid.CreateVersion7](https://learn.microsoft.com/en-us/dotnet/api/system.guid.createversion7)
- [Minimal APIs: parameter binding](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/parameter-binding)
- [meysamhadeli/booking-microservices](https://github.com/meysamhadeli/booking-microservices)
- [meysamhadeli/booking-modular-monolith](https://github.com/meysamhadeli/booking-modular-monolith)
- [Andrew Lock: Strongly-typed IDs in EF Core](https://andrewlock.net/using-strongly-typed-entity-ids-to-avoid-primitive-obsession-part-3)
- [Martin Fowler: Anemic Domain Model](https://martinfowler.com/bliki/AnemicDomainModel.html)
