using Microsoft.Extensions.DependencyInjection;
using Mert1s.MyCache.PostgreSql;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Mert1s.MyCache.PostgreSql.IntegrationTests;

public class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .Build();

    public NpgsqlDataSource DataSource { get; private set; } = null!;
    public PostgresCacheOptions Options { get; } = new();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        DataSource = new NpgsqlDataSourceBuilder(_container.GetConnectionString()).Build();

        var services = new ServiceCollection()
            .AddSingleton(DataSource)
            .AddSingleton(Options)
            .BuildServiceProvider();

        await services.EnsurePostgresCacheSchemaAsync();
    }

    public async Task DisposeAsync()
    {
        await DataSource.DisposeAsync();
        await _container.DisposeAsync();
    }

    public async Task InsertExpiredRowAsync(string key)
    {
        await using var cmd = DataSource.CreateCommand(
            $"INSERT INTO {Options.SchemaName}.entries (key, value, expires_at) " +
            "VALUES ($1, '\"expired\"'::jsonb, NOW() - INTERVAL '1 minute') " +
            "ON CONFLICT (key) DO UPDATE SET expires_at = NOW() - INTERVAL '1 minute'");
        cmd.Parameters.AddWithValue(key);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<bool> RowExistsAsync(string key)
    {
        await using var cmd = DataSource.CreateCommand(
            $"SELECT COUNT(1) FROM {Options.SchemaName}.entries WHERE key = $1");
        cmd.Parameters.AddWithValue(key);
        return (long)(await cmd.ExecuteScalarAsync())! > 0;
    }
}

[CollectionDefinition("Postgres")]
public class PostgresCollection : ICollectionFixture<PostgresFixture> { }
