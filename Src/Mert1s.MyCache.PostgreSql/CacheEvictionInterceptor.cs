using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Mert1s.MyCache.PostgreSql;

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
