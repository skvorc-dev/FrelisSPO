using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Choosing SQL Server for a data layer by key or with <c>UseSqlServer</c> (card P1.F9.2, D-146). No server needed: nothing here opens a connection.</summary>
public sealed class SqlServerDataLayerChoiceTests
{
    private const string Unused = "Server=tcp:127.0.0.1,1;Database=spo;User Id=spo;Password=MARKER7C4A;Encrypt=false";

    private static SpoModelDefinition Definition() => new SpoModelBuilder().AddModule<IncludeModule>().Define();

    private static SpoProviderSettings Settings(params (string Key, string? Value)[] values) =>
        new(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)));

    [Fact]
    public void TheKeyAndTheExtensionBothMakeAnOwnedProviderWithoutAConnectionStringOnTheLayer()
    {
        using var byKey = SpoDataLayers.Create(d => d.Default(Definition(), o => o.UseProvider("sqlserver", SpoProviderSettings.FromConnectionString(Unused))));
        using var byExtension = SpoDataLayers.Create(d => d.Default(Definition(), o => o.UseSqlServer(Unused, p => p.OnConnectionOpened(_ => { }))));

        foreach (var factory in new[] { byKey, byExtension })
        {
            var layer = ((SpoObjectSpaceFactory)factory).Layer(null);
            Assert.IsType<SqlServerProvider>(layer.Provider);
            Assert.True(layer.OwnsProvider);
            Assert.Null(layer.ConnectionString);
        }
        Assert.Contains(SqlServerProviderFactory.ProviderKey, SpoProviderRegistry.Keys);
    }

    [Fact]
    public void AnUnknownSettingIsATypedErrorThatNamesTheKey()
    {
        var error = Assert.Throws<SpoModelException>(() => new SqlServerProviderFactory().Create(Settings(("ConnectionString", Unused), ("Mars", "MARKER1D2F"))));

        Assert.Equal(SpoModelException.ProviderSettingInvalid, error.Code);
        Assert.Contains("'Mars'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("MARKER", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MultipleActiveResultSetsThroughTheKeyIsStillRefused()
    {
        var error = Assert.Throws<SpoSqlServerActivationException>(() =>
            SpoDataLayers.Create(d => d.Default(Definition(), o => o.UseProvider("sqlserver", SpoProviderSettings.FromConnectionString(Unused + ";MultipleActiveResultSets=true")))));

        Assert.Equal(SpoSqlServerActivationKind.MultipleActiveResultSets, error.Kind);
        Assert.DoesNotContain("MARKER", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMalformedConnectionStringIsATypedErrorThatNeverShowsIt()
    {
        var error = Assert.Throws<SpoModelException>(() => SpoDataLayers.Create(d => d.Default(Definition(), o => o.UseSqlServer("Server=x;MARKER9E1B=1"))));

        Assert.Equal(SpoModelException.DataLayerOpenFailed, error.Code);
        Assert.DoesNotContain("MARKER", error.Message, StringComparison.Ordinal);
    }
}
