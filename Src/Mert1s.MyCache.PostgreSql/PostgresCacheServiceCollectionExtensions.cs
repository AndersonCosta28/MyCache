using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Mert1s.MyCache.PostgreSql;

public static class PostgresCacheServiceCollectionExtensions
{
    public static IServiceCollection AddPostgresCache(
        this IServiceCollection services,
        string connectionString,
        string schemaName = "cache")
    {
        services.AddSingleton(new PostgresCacheOptions { SchemaName = schemaName });
        services.AddSingleton(_ => new NpgsqlDataSourceBuilder(connectionString).Build());
        services.AddSingleton<ICacheService, PostgresCacheService>();
        services.AddSingleton<CacheCleanupBackgroundService>();
        services.AddSingleton<ICacheExpiryNotifier>(sp =>
            sp.GetRequiredService<CacheCleanupBackgroundService>());
        services.AddHostedService(sp =>
            sp.GetRequiredService<CacheCleanupBackgroundService>());
        services.AddSingleton<CacheEvictionInterceptor>();
        return services;
    }

    public static async Task EnsurePostgresCacheSchemaAsync(
        this IServiceProvider services,
        CancellationToken ct = default)
    {
        var db = services.GetRequiredService<NpgsqlDataSource>();
        var schema = services.GetRequiredService<PostgresCacheOptions>().SchemaName;
        await using var cmd = db.CreateCommand($"""
            CREATE SCHEMA IF NOT EXISTS {schema};

            CREATE UNLOGGED TABLE IF NOT EXISTS {schema}.entries (
                key        TEXT        PRIMARY KEY,
                value      JSONB       NOT NULL,
                expires_at TIMESTAMPTZ NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_cache_expires_at
                ON {schema}.entries (expires_at);
            """);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
