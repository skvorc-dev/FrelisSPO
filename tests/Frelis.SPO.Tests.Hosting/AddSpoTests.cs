using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.Hosting;

/// <summary><c>AddSpo</c>: configuration and code give the same data layers, and the factory is a container singleton (card P1.F9.3a).</summary>
public sealed class AddSpoTests
{
    private const string Marker = "MARKER9A4C";

    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static SpoDataLayer Layer(ISpoObjectSpaceFactory factory, string? name = null) => ((SpoObjectSpaceFactory)factory).Layer(name);

    [Fact]
    public void ConfigurationAndCodeGiveEqualDataLayers()
    {
        var configuration = Config(("Spo:Database", "sqlite"), ("Spo:ConnectionString", "Data Source=:memory:"), ("Spo:SchemaMode", "CheckOnly"),
            ("Spo:LockWait", "00:00:07"), ("Spo:ExplicitLoading", "true"));
        using var fromConfiguration = new ServiceCollection().AddSpo(HostingModel.Definition(), configuration).BuildServiceProvider();
        using var fromCode = new ServiceCollection().AddSpo(HostingModel.Definition(), o =>
        {
            (o.Database, o.ConnectionString) = ("sqlite", "Data Source=:memory:");
            (o.SchemaMode, o.LockWait, o.ExplicitLoading) = (SpoSchemaMode.CheckOnly, TimeSpan.FromSeconds(7), true);
        }).BuildServiceProvider();

        var left = Layer(fromConfiguration.GetRequiredService<ISpoObjectSpaceFactory>());
        var right = Layer(fromCode.GetRequiredService<ISpoObjectSpaceFactory>());

        foreach (var layer in new[] { left, right })
        {
            Assert.IsType<SqliteProvider>(layer.Provider);
            Assert.True(layer.OwnsProvider);
            Assert.Equal(SpoSchemaMode.CheckOnly, layer.Options.SchemaMode);
            Assert.Equal(TimeSpan.FromSeconds(7), layer.Options.LockWait);
            Assert.True(layer.Options.ExplicitLoading);
        }
    }

    [Fact]
    public void TheFactoryIsOneSingletonThatTheContainerDisposes()
    {
        var provider = new ServiceCollection().AddSpo(HostingModel.Definition(), o => (o.Database, o.ConnectionString) = ("sqlite", "Data Source=:memory:")).BuildServiceProvider();
        var factory = provider.GetRequiredService<ISpoObjectSpaceFactory>();

        Assert.Same(factory, provider.GetRequiredService<ISpoObjectSpaceFactory>());
        using (var space = factory.CreateObjectSpace())
        {
            space.CreateObject<HsNote>().Text = "hosted";
            space.CommitChanges();
        }
        provider.Dispose();

        Assert.Throws<ObjectDisposedException>(() => factory.CreateObjectSpace());
    }

    [Fact]
    public void ConfigureRunsAfterTheSectionAndMayAddWhatConfigurationCannotHold()
    {
        var hooked = 0;
        var configuration = Config(("Spo:SchemaMode", "CheckOnly"), ("Spo:LockWait", "00:00:03"));
        using var provider = new ServiceCollection().AddSpo(HostingModel.Definition(), configuration, configure: o =>
        {
            Assert.Equal(SpoSchemaMode.CheckOnly, o.SchemaMode); // the section was read first
            o.SchemaMode = SpoSchemaMode.CreateOrCheck;
            o.DataLayer.UseSqlite("Data Source=:memory:", p => p.OnConnectionOpened(_ => hooked++));
        }).BuildServiceProvider();

        var factory = provider.GetRequiredService<ISpoObjectSpaceFactory>();
        using (var space = factory.CreateObjectSpace())
        {
            space.CreateObject<HsNote>().Text = "hooked";
            space.CommitChanges();
        }

        Assert.Equal(SpoSchemaMode.CreateOrCheck, Layer(factory).Options.SchemaMode);
        Assert.Equal(TimeSpan.FromSeconds(3), Layer(factory).Options.LockWait);
        Assert.NotEqual(0, hooked);
    }

    [Fact]
    public void ADatabaseInConfigurationAndAProviderInCodeIsAnErrorThatSaysHowToFixIt()
    {
        var configuration = Config(("Spo:Database", "sqlite"), ("Spo:ConnectionString", "Data Source=:memory:"));
        using var provider = new ServiceCollection()
            .AddSpo(HostingModel.Definition(), configuration, configure: o => o.DataLayer.UseSqlite("Data Source=:memory:"))
            .BuildServiceProvider();

        var error = Assert.Throws<ArgumentException>(() => provider.GetRequiredService<ISpoObjectSpaceFactory>());

        Assert.Contains("o.Database = null", error.Message, StringComparison.Ordinal);

        using var fixedUp = new ServiceCollection()
            .AddSpo(HostingModel.Definition(), configuration, configure: o =>
            {
                o.Database = null;
                o.DataLayer.UseSqlite("Data Source=:memory:");
            })
            .BuildServiceProvider();
        Assert.NotNull(fixedUp.GetRequiredService<ISpoObjectSpaceFactory>());
    }

    [Fact]
    public void ANamedLayerReadsItsOwnSection()
    {
        var configuration = Config(("Spo:Database", "sqlite"), ("Spo:ConnectionString", "Data Source=:memory:"),
            ("Spo:Archive:Database", "sqlite"), ("Spo:Archive:ConnectionString", "Data Source=:memory:"), ("Spo:Archive:SchemaMode", "CheckOnly"),
            ("Elsewhere:Database", "sqlite"), ("Elsewhere:ConnectionString", "Data Source=:memory:"), ("Elsewhere:LockWait", "00:00:02"));
        using var provider = new ServiceCollection()
            .AddSpo(HostingModel.Definition(), configuration)
            .AddSpo("archive", HostingModel.Definition(), configuration)
            .AddSpo("reports", HostingModel.Definition(), configuration, "Elsewhere")
            .AddSpo("code", HostingModel.Definition(), o => o.DataLayer.UseSqlite("Data Source=:memory:"))
            .BuildServiceProvider();

        var factory = provider.GetRequiredService<ISpoObjectSpaceFactory>();

        Assert.Equal(["archive", "reports", "code"], factory.DataLayers);
        Assert.Equal(SpoSchemaMode.CheckOnly, Layer(factory, "archive").Options.SchemaMode);
        Assert.Null(Layer(factory).Options.SchemaMode);
        Assert.Equal(TimeSpan.FromSeconds(2), Layer(factory, "reports").Options.LockWait);
    }

    [Fact]
    public void ALayerIsRegisteredOnce()
    {
        var services = new ServiceCollection()
            .AddSpo(HostingModel.Definition(), o => o.DataLayer.UseSqlite("Data Source=:memory:"))
            .AddSpo("archive", HostingModel.Definition(), o => o.DataLayer.UseSqlite("Data Source=:memory:"));

        Assert.Throws<ArgumentException>(() => services.AddSpo(HostingModel.Definition(), o => o.DataLayer.UseSqlite("Data Source=:memory:")));
        Assert.Throws<ArgumentException>(() => services.AddSpo("ARCHIVE", HostingModel.Definition(), o => o.DataLayer.UseSqlite("Data Source=:memory:")));
        Assert.Single(services, d => d.ServiceType == typeof(ISpoObjectSpaceFactory));
    }

    [Fact]
    public void TheConnectionStringNeverAppearsInAnError()
    {
        // A malformed connection string from a named connection string: the driver's error is SPO1132, which names the setting only.
        var configuration = Config(("Spo:Database", "sqlite"), ("Spo:ConnectionStringName", "Main"), ("ConnectionStrings:Main", $"Data Source=:memory:;{Marker}=1"));
        using var provider = new ServiceCollection().AddSpo(HostingModel.Definition(), configuration).BuildServiceProvider();

        var error = Assert.Throws<SpoModelException>(() => provider.GetRequiredService<ISpoObjectSpaceFactory>());

        Assert.Equal(SpoModelException.DataLayerOpenFailed, error.Code);
        Assert.DoesNotContain(Marker, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigurationIsReadOnceAtRegistration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Spo:LockWait", "00:00:04"), new("Spo:Database", "sqlite"), new("Spo:ConnectionString", "Data Source=:memory:")]).Build();
        var services = new ServiceCollection().AddSpo(HostingModel.Definition(), configuration);
        configuration["Spo:LockWait"] = "00:00:09";

        using var provider = services.BuildServiceProvider();

        Assert.Equal(TimeSpan.FromSeconds(4), Layer(provider.GetRequiredService<ISpoObjectSpaceFactory>()).Options.LockWait);
    }
}
