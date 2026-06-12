using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Mert1s.MyCache.PostgreSql;

public sealed class PostgresCacheService : ICacheService
{
    private readonly NpgsqlDataSource _db;
    private readonly ICacheExpiryNotifier _notifier;
    private readonly string _schema;

    public PostgresCacheService(NpgsqlDataSource db, ICacheExpiryNotifier notifier, PostgresCacheOptions options)
    {
        _db = db;
        _notifier = notifier;
        _schema = options.SchemaName;
    }

    public async Task<T?> GetAsync<T>(string key, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(
            $"SELECT value FROM {_schema}.entries WHERE key = $1 AND expires_at > NOW()");
        cmd.Parameters.AddWithValue(key);
        var result = await cmd.ExecuteScalarAsync(ct);
        if (result is null or DBNull) return default;
        return JsonSerializer.Deserialize<T>(result.ToString()!);
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan expiry, CancellationToken ct = default)
    {
        var expiresAt = DateTime.UtcNow.Add(expiry);
        var json = JsonSerializer.Serialize(value);

        await using var cmd = _db.CreateCommand(
            $"INSERT INTO {_schema}.entries (key, value, expires_at) VALUES ($1, $2, $3) " +
            $"ON CONFLICT (key) DO UPDATE SET value = $2, expires_at = $3");
        cmd.Parameters.AddWithValue(key);
        cmd.Parameters.Add(new NpgsqlParameter { Value = json, NpgsqlDbType = NpgsqlDbType.Jsonb });
        cmd.Parameters.AddWithValue(expiresAt);
        await cmd.ExecuteNonQueryAsync(ct);

        _notifier.NotifyEarlierExpiry(expiresAt);
    }

    public async Task RemoveAsync(string key, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(
            $"DELETE FROM {_schema}.entries WHERE key = $1");
        cmd.Parameters.AddWithValue(key);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
