using Mert1s.MyCache.PostgreSql.IntegrationTests.Helpers;
using Microsoft.EntityFrameworkCore;

namespace Mert1s.MyCache.PostgreSql.IntegrationTests;

[Collection("Postgres")]
public class CacheEvictionInterceptorTests(PostgresFixture fixture) : IAsyncLifetime
{
    private TestDbContext _ctx = null!;

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseNpgsql(fixture.DataSource)
            .Options;

        _ctx = new TestDbContext(options);

        // EnsureCreated é no-op quando o banco já existe (criado pelo PostgresFixture).
        // Criamos schema e tabela explicitamente para não depender de banco vazio.
        await _ctx.Database.ExecuteSqlRawAsync("CREATE SCHEMA IF NOT EXISTS cache_test");
        await _ctx.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS cache_test.test_entities (
                "Id"   UUID PRIMARY KEY,
                "Name" TEXT NOT NULL DEFAULT ''
            )
            """);
    }

    public async Task DisposeAsync() => await _ctx.DisposeAsync();

    [Fact]
    public async Task AddedEntity_IsEvictedAfterSave()
    {
        var spy = new SpyCacheService();
        var ctx = BuildContextWithInterceptor(spy);

        var entity = new TestEntity { Name = "a" };
        ctx.Entities.Add(entity);
        await ctx.SaveChangesAsync();

        Assert.Contains($"test:{entity.Id}", spy.RemovedKeys);
    }

    [Fact]
    public async Task ModifiedEntity_IsEvictedAfterSave()
    {
        var spy = new SpyCacheService();
        var ctx = BuildContextWithInterceptor(spy);

        var entity = new TestEntity { Name = "b" };
        ctx.Entities.Add(entity);
        await ctx.SaveChangesAsync();
        spy.RemovedKeys.Clear();

        entity.Name = "b_updated";
        await ctx.SaveChangesAsync();

        Assert.Contains($"test:{entity.Id}", spy.RemovedKeys);
    }

    [Fact]
    public async Task DeletedEntity_IsEvictedAfterSave()
    {
        var spy = new SpyCacheService();
        var ctx = BuildContextWithInterceptor(spy);

        var entity = new TestEntity { Name = "c" };
        ctx.Entities.Add(entity);
        await ctx.SaveChangesAsync();
        spy.RemovedKeys.Clear();

        ctx.Entities.Remove(entity);
        await ctx.SaveChangesAsync();

        Assert.Contains($"test:{entity.Id}", spy.RemovedKeys);
    }

    [Fact]
    public async Task UnchangedEntity_IsNotEvicted()
    {
        var spy = new SpyCacheService();
        var ctx = BuildContextWithInterceptor(spy);

        ctx.Entities.Add(new TestEntity { Name = "d" });
        await ctx.SaveChangesAsync();
        spy.RemovedKeys.Clear();

        await ctx.SaveChangesAsync(); // nenhuma mudança

        Assert.Empty(spy.RemovedKeys);
    }

    private TestDbContext BuildContextWithInterceptor(ICacheService cache)
    {
        var interceptor = new CacheEvictionInterceptor(cache);
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseNpgsql(fixture.DataSource)
            .AddInterceptors(interceptor)
            .Options;
        return new TestDbContext(options);
    }

    private sealed class SpyCacheService : ICacheService
    {
        public List<string> RemovedKeys { get; } = [];

        public Task<T?> GetAsync<T>(string key, CancellationToken ct = default) =>
            Task.FromResult(default(T));

        public Task SetAsync<T>(string key, T value, TimeSpan expiry, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RemoveAsync(string key, CancellationToken ct = default)
        {
            RemovedKeys.Add(key);
            return Task.CompletedTask;
        }
    }
}
