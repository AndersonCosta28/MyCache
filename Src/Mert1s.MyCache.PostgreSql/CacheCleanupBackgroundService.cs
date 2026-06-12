using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Mert1s.MyCache.PostgreSql;

public sealed class CacheCleanupBackgroundService : BackgroundService, ICacheExpiryNotifier
{
    private readonly NpgsqlDataSource _db;
    private readonly string _schema;
    private DateTime _nextExpiry = DateTime.MaxValue;
    private CancellationTokenSource _wakeUpCts = new();

    public CacheCleanupBackgroundService(NpgsqlDataSource db, PostgresCacheOptions options)
    {
        _db = db;
        _schema = options.SchemaName;
    }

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
                    // acordou por NotifyEarlierExpiry — recalcula delay
                    continue;
                }
            }

            await RunCleanupAsync(stoppingToken);
            _nextExpiry = await QueryNextExpiryAsync(stoppingToken);
        }
    }

    private async Task RunCleanupAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);

        await using var lockCmd = conn.CreateCommand();
        lockCmd.CommandText = "SELECT pg_try_advisory_lock(42424242)";
        var acquired = (bool)(await lockCmd.ExecuteScalarAsync(ct))!;
        if (!acquired) return;

        try
        {
            await using var deleteCmd = conn.CreateCommand();
            deleteCmd.CommandText = $"DELETE FROM {_schema}.entries WHERE expires_at < NOW()";
            await deleteCmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            await using var unlockCmd = conn.CreateCommand();
            unlockCmd.CommandText = "SELECT pg_advisory_unlock(42424242)";
            await unlockCmd.ExecuteNonQueryAsync(ct);
        }
    }

    private async Task<DateTime> QueryNextExpiryAsync(CancellationToken ct)
    {
        await using var cmd = _db.CreateCommand(
            $"SELECT MIN(expires_at) FROM {_schema}.entries");
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is null or DBNull ? DateTime.MaxValue : DateTime.SpecifyKind((DateTime)result, DateTimeKind.Utc);
    }
}
