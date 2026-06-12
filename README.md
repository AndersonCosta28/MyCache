# Mert1s.MyCache

Domain-agnostic cache library for .NET 9, with a PostgreSQL implementation that uses a dynamic cleanup timer and automatic EF Core eviction.

## Packages

| Package | Description |
|---|---|
| `Mert1s.MyCache` | Abstractions only — reference from domain/application layers |
| `Mert1s.MyCache.PostgreSql` | PostgreSQL implementation — reference from infrastructure/host |

---

## Installation

```bash
dotnet add package Mert1s.MyCache
dotnet add package Mert1s.MyCache.PostgreSql
```

---

## Quick start

### 1. Register services

```csharp
// Program.cs
builder.Services.AddPostgresCache(
    connectionString: builder.Configuration.GetConnectionString("Postgres")!,
    schemaName: "cache"); // optional, defaults to "cache"
```

### 2. Create the schema (once on startup)

```csharp
var app = builder.Build();
await app.Services.EnsurePostgresCacheSchemaAsync();
await app.RunAsync();
```

This creates `cache.entries` (UNLOGGED table) and its index idempotently.

### 3. Inject and use

```csharp
public class ProductService(ICacheService cache)
{
    public async Task<Product?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var key = $"products:{id}";
        var cached = await cache.GetAsync<Product>(key, ct);
        if (cached is not null) return cached;

        var product = await _db.Products.FindAsync(id, ct);
        if (product is not null)
            await cache.SetAsync(key, product, TimeSpan.FromMinutes(10), ct);

        return product;
    }
}
```

---

## Contracts (`Mert1s.MyCache`)

### `ICacheService`

```csharp
Task<T?> GetAsync<T>(string key, CancellationToken ct = default);
Task SetAsync<T>(string key, T value, TimeSpan expiry, CancellationToken ct = default);
Task RemoveAsync(string key, CancellationToken ct = default);
```

`GetAsync` returns `null` for missing or expired keys. Serialization uses `System.Text.Json` — values must be JSON-serializable (flat read models, no private setters, no circular references).

### `ICacheEvictable`

Implement on EF Core entities to enable automatic eviction on save:

```csharp
public class Product : ICacheEvictable
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";

    // Key must be stable and known before SaveChanges
    public string CacheKey => $"products:{Id}";
}
```

---

## Automatic eviction with EF Core (`CacheEvictionInterceptor`)

Register the interceptor on your `DbContext`:

```csharp
// In your DbContext configuration
optionsBuilder.AddInterceptors(serviceProvider.GetRequiredService<CacheEvictionInterceptor>());
```

Or via `DbContextOptionsBuilder` extension in your DI setup:

```csharp
builder.Services.AddDbContext<AppDbContext>((sp, options) =>
{
    options.UseNpgsql(connectionString)
           .AddInterceptors(sp.GetRequiredService<CacheEvictionInterceptor>());
});
```

**Behavior:**
- Keys are collected in `SavingChangesAsync` (before save) for `Added`, `Modified`, and `Deleted` entities.
- `RemoveAsync` is called in `SavedChangesAsync` (after successful save only).
- A failed save does not touch the cache.
- The interceptor is singleton and domain-agnostic — it only knows `ICacheEvictable` and `ICacheService`.

> **Note:** `CacheKey` must return a stable value before `SaveChanges` is called. For entities with database-generated integer PKs, prefer a separate stable identifier (e.g. a client-generated `Guid`) as the basis for the key.

---

## Background cleanup (`CacheCleanupBackgroundService`)

Runs as an `IHostedService`. Uses a **dynamic timer** that wakes up exactly when the next entry expires, rather than polling on a fixed interval.

```
09:00 — startup: MIN(expires_at) = 10:00 → sleeps 60 min
09:15 — SetAsync with expires_at=09:20 → NotifyEarlierExpiry → CTS cancelled → delay recalc = 5 min
09:20 — wakes up, DELETE expired, MIN = 10:00 → sleeps 40 min
10:00 — wakes up, DELETE expired, MIN = ∞ → sleeps indefinitely
```

Uses `pg_try_advisory_lock(42424242)` to prevent concurrent cleanups across multiple replicas.

---

## Database schema

```sql
CREATE SCHEMA IF NOT EXISTS cache;

CREATE UNLOGGED TABLE IF NOT EXISTS cache.entries (
    key        TEXT        PRIMARY KEY,
    value      JSONB       NOT NULL,
    expires_at TIMESTAMPTZ NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_cache_expires_at
    ON cache.entries (expires_at);
```

`UNLOGGED` trades crash recovery for write performance — appropriate for cache data.

---

## Configuration reference

### `PostgresCacheOptions`

| Property | Type | Default | Description |
|---|---|---|---|
| `SchemaName` | `string` | `"cache"` | PostgreSQL schema for the entries table |

---

## Requirements

- .NET 9
- PostgreSQL 13+

### Running tests

Integration tests use [Testcontainers](https://dotnet.testcontainers.org/) and require **Docker Desktop** running locally.

```bash
dotnet test Tests/UnitTests/Mert1s.MyCache.UnitTests.csproj
dotnet test Tests/IntegrationTests/Mert1s.MyCache.PostgreSql.IntegrationTests.csproj
```

---

## License

MIT
