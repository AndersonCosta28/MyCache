using Mert1s.MyCache.PostgreSql;

namespace Mert1s.MyCache.UnitTests;

public class PostgresCacheOptionsTests
{
    [Fact]
    public void DefaultSchemaName_Is_Cache()
    {
        var options = new PostgresCacheOptions();
        Assert.Equal("cache", options.SchemaName);
    }

    [Fact]
    public void SchemaName_CanBeOverridden()
    {
        var options = new PostgresCacheOptions { SchemaName = "my_schema" };
        Assert.Equal("my_schema", options.SchemaName);
    }
}
