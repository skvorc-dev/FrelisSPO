using Npgsql;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>
/// Who disposes the data source of a PostgreSQL data layer, and the settings of the <c>postgresql</c> key (card P1.F9.2). No server
/// needed: an open goes to a closed loopback port.
/// </summary>
public sealed class PostgreSqlDataLayerOwnershipTests
{
    // Port 1 on the loopback refuses at once; nothing listens there. An open fails with ObjectDisposedException only when the data
    // source was disposed, otherwise with the refused connection, so the open tells who disposed what.
    private const string Unused = "Host=127.0.0.1;Port=1;Username=spo;Password=MARKER2E7C;Timeout=3";

    private static SpoModelDefinition Definition() => new SpoModelBuilder().AddModule<IncludeModule>().Define();

    private static PostgreSqlProvider Provider(Abstractions.ObjectSpace.ISpoObjectSpaceFactory factory) =>
        (PostgreSqlProvider)((SpoObjectSpaceFactory)factory).Layer(null).Provider;

    private static SpoProviderSettings Settings(params (string Key, string? Value)[] values) =>
        new(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)));

    [Fact]
    public async Task ADataSourceTheLayerBuiltFromAConnectionStringIsDisposedWithTheFactory()
    {
        var factory = SpoDataLayers.Create(d => d.Default(Definition(), o => o.UsePostgreSql(Unused)));
        var dataSource = Provider(factory).DataSource;
        using (dataSource.CreateConnection())
        {
        }

        await factory.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => dataSource.OpenConnection());
    }

    [Fact]
    public void ADataSourceTheLayerBuiltThroughTheFactoryIsDisposedWithTheFactory()
    {
        var factory = SpoDataLayers.Create(d => d.Default(Definition(),
            o => o.UseProvider(new PostgreSqlProviderFactory(), Settings(("ConnectionString", Unused), ("SchemaChangeCounter", "true")))));
        var provider = Provider(factory);

        Assert.Equal(PostgreSqlSchemaCheck.Counter, provider.SchemaCheck);
        factory.Dispose();
        Assert.Throws<ObjectDisposedException>(() => provider.DataSource.OpenConnection());
    }

    [Fact]
    public void TheKeyFindsThePostgreSqlFactory()
    {
        using var factory = SpoDataLayers.Create(d => d.Default(Definition(), o => o.UseProvider("PostgreSQL", SpoProviderSettings.FromConnectionString(Unused))));

        Assert.Equal(PostgreSqlSchemaCheck.Fingerprint, Provider(factory).SchemaCheck);
        Assert.Contains("postgresql", SpoProviderRegistry.Keys);
    }

    [Fact]
    public async Task TheApplicationsDataSourceIsNeverDisposed()
    {
        await using var dataSource = NpgsqlDataSource.Create(Unused);

        var factory = SpoDataLayers.Create(d => d.Default(Definition(), o => o.UsePostgreSql(dataSource)));
        await factory.DisposeAsync();
        using (var direct = SpoDataLayers.Create(d => d.Default(Definition(), new PostgreSqlProvider(dataSource))))
        {
        }

        var error = Record.Exception(() => dataSource.OpenConnection());
        Assert.NotNull(error);
        Assert.IsNotType<ObjectDisposedException>(error);
    }

    [Fact]
    public void AnUnknownSettingIsATypedErrorThatNamesTheKey()
    {
        var error = Assert.Throws<SpoModelException>(() => new PostgreSqlProviderFactory().Create(Settings(("ConnectionString", Unused), ("Pooling", "MARKER5A0F"))));

        Assert.Equal(SpoModelException.ProviderSettingInvalid, error.Code);
        Assert.Contains("'Pooling'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("MARKER", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData("")]
    public void AnInvalidSchemaChangeCounterIsATypedErrorThatNeverRepeatsTheValue(string value)
    {
        var error = Assert.Throws<SpoModelException>(() =>
            SpoDataLayers.Create(d => d.Default(Definition(), o => o.UseProvider("postgresql", Settings(("ConnectionString", Unused), ("SchemaChangeCounter", value + "MARKER6B1D"))))));

        Assert.Equal(SpoModelException.ProviderSettingInvalid, error.Code);
        Assert.Contains("'SchemaChangeCounter'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("MARKER", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingConnectionStringIsATypedError()
    {
        var error = Assert.Throws<SpoModelException>(() => new PostgreSqlProviderFactory().Create(Settings(("SchemaChangeCounter", "false"))));

        Assert.Equal(SpoModelException.ProviderSettingInvalid, error.Code);
        Assert.Contains("'ConnectionString'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMalformedConnectionStringIsATypedErrorThatNeverShowsIt()
    {
        var error = Assert.Throws<SpoModelException>(() =>
            SpoDataLayers.Create(d => d.Default(Definition(), o => o.UsePostgreSql("Host=x;MARKER8F3E=1"))));

        Assert.Equal(SpoModelException.DataLayerOpenFailed, error.Code);
        Assert.DoesNotContain("MARKER", error.Message, StringComparison.Ordinal);
        Assert.Contains("ConnectionString", error.Message, StringComparison.Ordinal);
    }
}
