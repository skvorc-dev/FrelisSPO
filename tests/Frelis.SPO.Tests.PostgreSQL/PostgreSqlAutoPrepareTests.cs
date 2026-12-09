using Xunit;
using Npgsql;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Tests.Conformance;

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

    [Theory]
    [InlineData(false, 50)]
    [InlineData(true, 50)]
    [InlineData(true, 0)]
    public void TheDataLayerPreparesThroughBothOwnedEntryPoints(bool byKey, int maximum)
    {
        var definition = new SpoModelBuilder().AddModule<ShipmentModule>().Define();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, options =>
        {
            if (byKey)
            {
                options.UseProvider("postgresql", new SpoProviderSettings(new Dictionary<string, string?>
                {
                    ["ConnectionString"] = Plain,
                    ["MaxAutoPrepare"] = maximum.ToString(System.Globalization.CultureInfo.InvariantCulture),
                }));
            }
            else
            {
                options.UsePostgreSql(Plain);
            }
        }));
        var provider = (PostgreSqlProvider)((SpoObjectSpaceFactory)factory).Layer(null).Provider;
        Assert.Equal(maximum, new NpgsqlConnectionStringBuilder(provider.DataSource.ConnectionString).MaxAutoPrepare);
    }

    [Fact]
    public void AModelRefusesTheConnectionStringOverloadAndKeepsTheSuppliedPool()
    {
        using var dataSource = NpgsqlDataSource.Create(Plain);
        var provider = new PostgreSqlProvider(dataSource, options => options.MaxAutoPrepare = 50);
        using var model = new SpoModelBuilder().AddModule<ShipmentModule>().Build(provider);

        var error = Assert.Throws<SpoModelException>(() => model.OpenObjectSpace(Plain));

        Assert.Equal(SpoModelException.ConnectionStringMismatch, error.Code);
        Assert.Same(dataSource, provider.DataSource);
        Assert.Equal(0, new NpgsqlConnectionStringBuilder(provider.DataSource.ConnectionString).MaxAutoPrepare);
    }
}
