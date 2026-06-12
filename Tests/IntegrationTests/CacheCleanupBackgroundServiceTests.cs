using Mert1s.MyCache.PostgreSql;

namespace Mert1s.MyCache.PostgreSql.IntegrationTests;

[Collection("Postgres")]
public class CacheCleanupBackgroundServiceTests
{
    private readonly PostgresFixture _fixture;

    public CacheCleanupBackgroundServiceTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ExecuteAsync_DeletesExpiredRows()
    {
        var key = $"cleanup_{Guid.NewGuid()}";
        await _fixture.InsertExpiredRowAsync(key);
        Assert.True(await _fixture.RowExistsAsync(key));

        var service = new CacheCleanupBackgroundService(_fixture.DataSource, _fixture.Options);
        using var cts = new CancellationTokenSource();
        await service.StartAsync(cts.Token);

        await Task.Delay(500); // espera o loop executar o cleanup

        await service.StopAsync(CancellationToken.None);

        Assert.False(await _fixture.RowExistsAsync(key));
    }

    [Fact]
    public async Task ExecuteAsync_PreservesNonExpiredRows()
    {
        var key = $"preserve_{Guid.NewGuid()}";

        // Insere row que expira daqui a 5 minutos — não deve ser deletada
        await using var cmd = _fixture.DataSource.CreateCommand(
            $"INSERT INTO {_fixture.Options.SchemaName}.entries (key, value, expires_at) " +
            "VALUES ($1, '\"alive\"'::jsonb, NOW() + INTERVAL '5 minutes') " +
            "ON CONFLICT (key) DO NOTHING");
        cmd.Parameters.AddWithValue(key);
        await cmd.ExecuteNonQueryAsync();

        var service = new CacheCleanupBackgroundService(_fixture.DataSource, _fixture.Options);
        using var cts = new CancellationTokenSource();
        await service.StartAsync(cts.Token);

        await Task.Delay(500);

        await service.StopAsync(CancellationToken.None);

        Assert.True(await _fixture.RowExistsAsync(key));
    }

    [Fact]
    public async Task NotifyEarlierExpiry_WakeUpServiceEarlier()
    {
        var key = $"notify_wakeup_{Guid.NewGuid()}";

        var service = new CacheCleanupBackgroundService(_fixture.DataSource, _fixture.Options);
        using var cts = new CancellationTokenSource();
        await service.StartAsync(cts.Token);

        // Insere diretamente uma row expirada APÓS o serviço ter dormido
        await _fixture.InsertExpiredRowAsync(key);

        // Notifica o serviço de que há uma expiração mais próxima (agora)
        service.NotifyEarlierExpiry(DateTime.UtcNow);

        await Task.Delay(500); // serviço deve acordar e limpar

        await service.StopAsync(CancellationToken.None);

        Assert.False(await _fixture.RowExistsAsync(key));
    }
}
