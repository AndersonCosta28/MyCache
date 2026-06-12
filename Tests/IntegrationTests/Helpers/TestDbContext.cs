using Mert1s.MyCache;
using Microsoft.EntityFrameworkCore;

namespace Mert1s.MyCache.PostgreSql.IntegrationTests.Helpers;

public class TestEntity : ICacheEvictable
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string CacheKey => $"test:{Id}";
}

public class TestDbContext : DbContext
{
    public DbSet<TestEntity> Entities => Set<TestEntity>();

    public TestDbContext(DbContextOptions options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TestEntity>().ToTable("test_entities", "cache_test");
    }
}
