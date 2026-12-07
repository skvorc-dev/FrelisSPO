using Xunit;
using Npgsql;
using Frelis.SPO.Provider.PostgreSQL;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class PostgreSqlAutoPrepareTests
{
    private const string Plain = "Host=localhost;Database=d;Username=u";

    [Fact]
    public void BuiltConnectionStringPreparesFromSecondUse()
    {
        var builder = new NpgsqlConnectionStringBuilder(PostgreSqlProvider.WithAutoPrepare(Plain, 50));
        Assert.Equal(50, builder.MaxAutoPrepare);
        Assert.Equal(2, builder.AutoPrepareMinUsages);
    }

    [Theory]
    [InlineData("Host=h;Database=d;Max Auto Prepare=0")]
    [InlineData("Host=h;Database=d;MaxAutoPrepare=7")]
    [InlineData("Host=h;Database=d;Auto Prepare Min Usages=5")]
    public void ConnectionStringSettingIsNeverOverridden(string connectionString) =>
        Assert.Equal(connectionString, PostgreSqlProvider.WithAutoPrepare(connectionString, 50));

    [Fact]
    public void ZeroTurnsPreparationOff() => Assert.Equal(Plain, PostgreSqlProvider.WithAutoPrepare(Plain, 0));

    [Fact]
    public void OptionsDefaultToFiftyAndRefuseNegative()
    {
        var options = new PostgreSqlProviderOptions();
        Assert.Equal(50, options.MaxAutoPrepare);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxAutoPrepare = -1);
    }

    [Fact]
    public void OwnedProviderDataSourceCarriesTheSetting()
    {
        var provider = PostgreSqlProvider.Owned(Plain, schemaChangeCounter: false);
        try { Assert.Equal(50, new NpgsqlConnectionStringBuilder(provider.DataSource.ConnectionString).MaxAutoPrepare); }
        finally { provider.DataSource.Dispose(); }
    }
}
