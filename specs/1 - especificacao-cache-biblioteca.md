# Especificação: Biblioteca Compartilhada de Cache PostgreSQL

> Componentes domain-agnostic.
> Empacotável como NuGet independente.

---

## Dependências de pacote

| Pacote | Status |
|---|---|
| `Npgsql` | Transitivo via EF Core Npgsql |
| `System.Text.Json` | Built-in .NET 9 |
| `Microsoft.EntityFrameworkCore` | Para `SaveChangesInterceptor` |

---

## 1. Contratos

### `ICacheService` — `Src/Application/Cache/ICacheService.cs`

```csharp
public interface ICacheService
{
    Task<T?> GetAsync<T>(string key, CancellationToken ct = default);
    Task SetAsync<T>(string key, T value, TimeSpan expiry, CancellationToken ct = default);
    Task RemoveAsync(string key, CancellationToken ct = default);
}
```

### `ICacheEvictable` — `Src/Core/Cache/ICacheEvictable.cs`

Fica em `Core` — entidades de domínio referenciam `Core` sem criar dependência para cima.

```csharp
public interface ICacheEvictable
{
    string CacheKey { get; }
}
```

### `ICacheExpiryNotifier` — `Src/Infrastructure/Cache/ICacheExpiryNotifier.cs`

```csharp
public interface ICacheExpiryNotifier
{
    void NotifyEarlierExpiry(DateTime expiresAt);
}
```

---

## 2. Implementações

### `PostgresCacheService` — `Src/Infrastructure/Cache/PostgresCacheService.cs`

- `NpgsqlDataSource` (singleton)
- `System.Text.Json` para serialização (read models planos — sem setters privados, sem referências circulares)
- Tabela: `cache.entries (key TEXT PK, value JSONB, expires_at TIMESTAMPTZ)`
- Após `SetAsync`: notifica `ICacheExpiryNotifier` se nova expiração for anterior ao próximo wakeup

### `CacheCleanupBackgroundService` — `Src/Infrastructure/Cache/CacheCleanupBackgroundService.cs`

Implementa `BackgroundService` + `ICacheExpiryNotifier`.

**Timer dinâmico**: acorda no momento exato da próxima expiração conhecida. Quando `SetAsync` insere entrada com expiração mais próxima, o token atual é cancelado via `Interlocked.Exchange` e o loop recalcula o delay.

```csharp
public class CacheCleanupBackgroundService : BackgroundService, ICacheExpiryNotifier
{
    private readonly NpgsqlDataSource _db;
    private DateTime _nextExpiry = DateTime.MaxValue;
    private CancellationTokenSource _wakeUpCts = new();

    public void NotifyEarlierExpiry(DateTime expiresAt)
    {
        if (expiresAt >= _nextExpiry) return;

        _nextExpiry = expiresAt;
        var old = Interlocked.Exchange(ref _wakeUpCts, new CancellationTokenSource());
        old.Cancel();
        old.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _nextExpiry = await QueryNextExpiryAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = _nextExpiry == DateTime.MaxValue
                ? Timeout.InfiniteTimeSpan
                : _nextExpiry - DateTime.UtcNow;

            if (delay > TimeSpan.Zero)
            {
                using var linked = CancellationTokenSource
                    .CreateLinkedTokenSource(stoppingToken, _wakeUpCts.Token);
                try
                {
                    await Task.Delay(delay, linked.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    continue; // acordou por NotifyEarlierExpiry — recalcula delay
                }
            }

            await RunCleanupAsync(stoppingToken);
            _nextExpiry = await QueryNextExpiryAsync(stoppingToken);
        }
    }

    private async Task RunCleanupAsync(CancellationToken ct)
    {
        // pg_try_advisory_lock(42424242) → DELETE WHERE expires_at < NOW() → pg_advisory_unlock
    }

    private async Task<DateTime> QueryNextExpiryAsync(CancellationToken ct)
    {
        // SELECT MIN(expires_at) FROM cache.entries
        // retorna DateTime.MaxValue se tabela vazia
    }
}
```

**Exemplo do timer dinâmico:**
```
09:00 — startup: MIN = 10:00 → dorme 60 min
09:15 — SetAsync expires_at=09:20 → NotifyEarlierExpiry → CTS cancelado → delay recalc = 5 min
09:20 — acorda, DELETE, QueryNext = 10:00 → dorme 40 min
10:00 — acorda, DELETE, QueryNext = MaxValue → dorme indefinidamente
```

### `CacheEvictionInterceptor` — `Src/Infrastructure/Cache/CacheEvictionInterceptor.cs`

Herda `SaveChangesInterceptor`. Singleton. Domínio-agnóstico — conhece apenas `ICacheEvictable` e `ICacheService`.

**Problema de estado em singleton**: usa `ConditionalWeakTable<DbContext, List<string>>` — chaveada pelo `DbContext` (scoped). Quando o contexto é coletado pelo GC, a entrada desaparece automaticamente.

```csharp
public sealed class CacheEvictionInterceptor : SaveChangesInterceptor
{
    private readonly ICacheService _cache;
    private readonly ConditionalWeakTable<DbContext, List<string>> _pendingEvictions = new();

    public CacheEvictionInterceptor(ICacheService cache) => _cache = cache;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context)
        {
            var keys = context.ChangeTracker
                .Entries<ICacheEvictable>()
                .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                .Select(e => e.Entity.CacheKey)
                .ToList();

            if (keys.Count > 0)
                _pendingEvictions.AddOrUpdate(context, keys);
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context
            && _pendingEvictions.TryGetValue(context, out var keys))
        {
            _pendingEvictions.Remove(context);

            foreach (var key in keys)
            {
                try { await _cache.RemoveAsync(key, cancellationToken); }
                catch { /* evicção não pode derrubar o fluxo */ }
            }
        }

        return await base.SavedChangesAsync(eventData, result, cancellationToken);
    }
}
```

**Por que `SavingChangesAsync` + `SavedChangesAsync`:**
- `SavingChangesAsync`: coleta chaves antes do save (ChangeTracker ainda expõe `Added/Modified/Deleted`)
- `SavedChangesAsync`: evicção só após save bem-sucedido — save falho não toca o cache

---

## 3. SQL de inicialização (startup)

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

---

## 4. Registro de DI

### `CacheServiceCollection` — `Src/Infrastructure/Cache/CacheServiceCollection.cs`

```csharp
services.AddSingleton<NpgsqlDataSource>(...);
services.AddSingleton<ICacheService, PostgresCacheService>();
services.AddSingleton<CacheCleanupBackgroundService>();
services.AddSingleton<ICacheExpiryNotifier>(sp =>
    sp.GetRequiredService<CacheCleanupBackgroundService>());
services.AddHostedService(sp =>
    sp.GetRequiredService<CacheCleanupBackgroundService>());
services.AddSingleton<CacheEvictionInterceptor>();
```

---

## 5. Contrato de extração como NuGet

Empacotar:
```
ICacheEvictable           (contrato — Core ou namespace próprio da lib)
ICacheService             (contrato — Application ou namespace próprio da lib)
ICacheExpiryNotifier      (contrato interno)
PostgresCacheService      (implementação)
CacheCleanupBackgroundService
CacheEvictionInterceptor
CacheServiceCollection    (extensão de IServiceCollection)
```

Sem referências a domínio, sem EF entities específicas, sem namespace de projeto consumidor.
Qualquer entidade que implemente `ICacheEvictable` é coberta automaticamente.
