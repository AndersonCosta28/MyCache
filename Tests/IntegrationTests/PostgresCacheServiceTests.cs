using Mert1s.MyCache.PostgreSql;
using System.Text.Json;

namespace Mert1s.MyCache.PostgreSql.IntegrationTests;

[Collection("Postgres")]
public class PostgresCacheServiceTests
{
    private readonly PostgresCacheService _svc;
    private readonly SpyNotifier _notifier = new();

    public PostgresCacheServiceTests(PostgresFixture fixture)
    {
        _svc = new PostgresCacheService(fixture.DataSource, _notifier, fixture.Options);
    }

    [Fact]
    public async Task GetAsync_ReturnsNull_WhenKeyNotFound()
    {
        var result = await _svc.GetAsync<string>("nonexistent_key");
        Assert.Null(result);
    }

    [Fact]
    public async Task SetAsync_ThenGetAsync_ReturnsValue()
    {
        var key = $"set_get_{Guid.NewGuid()}";
        await _svc.SetAsync(key, "hello", TimeSpan.FromMinutes(5));

        var result = await _svc.GetAsync<string>(key);

        Assert.Equal("hello", result);
    }

    [Fact]
    public async Task SetAsync_OverwritesExistingKey()
    {
        var key = $"overwrite_{Guid.NewGuid()}";
        await _svc.SetAsync(key, "v1", TimeSpan.FromMinutes(5));
        await _svc.SetAsync(key, "v2", TimeSpan.FromMinutes(5));

        var result = await _svc.GetAsync<string>(key);

        Assert.Equal("v2", result);
    }

    [Fact]
    public async Task RemoveAsync_RemovesKey()
    {
        var key = $"remove_{Guid.NewGuid()}";
        await _svc.SetAsync(key, "to_be_removed", TimeSpan.FromMinutes(5));

        await _svc.RemoveAsync(key);

        var result = await _svc.GetAsync<string>(key);
        Assert.Null(result);
    }

    [Fact]
    public async Task GetAsync_ReturnsNull_WhenKeyExpired()
    {
        var key = $"expired_{Guid.NewGuid()}";
        await _svc.SetAsync(key, "expiring", TimeSpan.FromMilliseconds(1));
        await Task.Delay(50);

        var result = await _svc.GetAsync<string>(key);

        Assert.Null(result);
    }

    [Fact]
    public async Task SetAsync_WorksWithComplexType()
    {
        var key = $"complex_{Guid.NewGuid()}";
        await _svc.SetAsync(key, new { Name = "test", Score = 42 }, TimeSpan.FromMinutes(5));

        var result = await _svc.GetAsync<JsonElement>(key);

        Assert.Equal("test", result.GetProperty("Name").GetString());
        Assert.Equal(42, result.GetProperty("Score").GetInt32());
    }

    [Fact]
    public async Task SetAsync_NotifiesExpiryNotifier()
    {
        var key = $"notify_{Guid.NewGuid()}";
        await _svc.SetAsync(key, "x", TimeSpan.FromMinutes(10));

        Assert.NotNull(_notifier.LastNotified);
        Assert.True(_notifier.LastNotified > DateTime.UtcNow);
    }

    private sealed class SpyNotifier : ICacheExpiryNotifier
    {
        public DateTime? LastNotified { get; private set; }
        public void NotifyEarlierExpiry(DateTime expiresAt) => LastNotified = expiresAt;
    }
}
