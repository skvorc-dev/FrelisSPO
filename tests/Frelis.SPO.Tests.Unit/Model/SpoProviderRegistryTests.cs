using System.ComponentModel;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Model;

/// <summary>Choosing a provider by key or factory, and the settings that carry the connection string (card P1.F9.2).</summary>
public sealed class SpoProviderRegistryTests
{
    [Theory]
    [InlineData(nameof(SpoProviderRegistry.Register))]
    [InlineData(nameof(SpoProviderRegistry.Keys))]
    public void RegistryMembersArePublicInfrastructureHiddenFromCompletion(string memberName)
    {
        var member = Assert.Single(typeof(SpoProviderRegistry).GetMember(memberName));
        var marker = Assert.Single(member.GetCustomAttributes(typeof(EditorBrowsableAttribute), inherit: false));
        Assert.Equal(EditorBrowsableState.Never, Assert.IsType<EditorBrowsableAttribute>(marker).State);
    }

    // The registry is process-wide: every test uses keys of its own so tests never meet.
    private static string NewKey(string name) => name + "-" + Guid.CreateVersion7().ToString("N");

    private sealed class StubProvider(bool hasConnectionSource) : ISpoProvider
    {
        public string Name => "Stub";
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
        public bool HasConnectionSource => hasConnectionSource;
        public bool Released { get; set; }
        public ISpoConnection Open() => throw new InvalidOperationException("opened");
        public ISpoConnection Open(string connectionString) => throw new InvalidOperationException("opened");
    }

    private sealed class DisposableStubProvider : ISpoProvider, IDisposable
    {
        public string Name => "Stub";
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
        public bool HasConnectionSource => false;
        public int Disposals { get; private set; }
        public void Dispose() => Disposals++;
        public ISpoConnection Open() => throw new InvalidOperationException("opened");
        public ISpoConnection Open(string connectionString) => throw new InvalidOperationException("opened");
    }

    private class StubFactory(string key, Func<SpoProviderSettings, ISpoProvider>? create = null) : ISpoProviderFactory
    {
        public string Key => key;
        public List<SpoProviderSettings> Seen { get; } = [];

        public ISpoProvider Create(SpoProviderSettings settings)
        {
            Seen.Add(settings);
            return create?.Invoke(settings) ?? new StubProvider(hasConnectionSource: false);
        }
    }

    private sealed class OtherFactory(string key) : StubFactory(key);

    private static SpoModelDefinition Notes() => new SpoModelBuilder().AddModule<DfNoteModule>().Define();

    private static SpoProviderSettings Settings(params (string Key, string? Value)[] values) =>
        new(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)));

    [Fact]
    public void RegisteringTheSameKeyWithTheSameTypeTwiceIsHarmless()
    {
        var key = NewKey("same");
        var first = new StubFactory(key);

        SpoProviderRegistry.Register(first);
        SpoProviderRegistry.Register(new StubFactory(key.ToUpperInvariant()));

        Assert.Single(SpoProviderRegistry.Keys, k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        using var factory = SpoDataLayers.Create(d => d.Default(Notes(), o => o.UseProvider(key, SpoProviderSettings.FromConnectionString("Data Source=x"))));
        Assert.Single(first.Seen);
    }

    [Fact]
    public void AnotherTypeUnderARegisteredKeyIsATypedError()
    {
        var key = NewKey("taken");
        SpoProviderRegistry.Register(new StubFactory(key));

        var error = Assert.Throws<SpoModelException>(() => SpoProviderRegistry.Register(new OtherFactory(key)));

        Assert.Equal(SpoModelException.ProviderKeyConflict, error.Code);
        Assert.Contains(key, error.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(OtherFactory), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownKeyIsATypedErrorThatListsTheRegisteredKeysSorted()
    {
        var later = NewKey("zz-later");
        var earlier = NewKey("aa-earlier");
        SpoProviderRegistry.Register(new StubFactory(later));
        SpoProviderRegistry.Register(new StubFactory(earlier));
        var unknown = NewKey("unknown");

        var error = Assert.Throws<SpoModelException>(() =>
            SpoDataLayers.Create(d => d.Default(Notes(), o => o.UseProvider(unknown, SpoProviderSettings.FromConnectionString("Data Source=x")))));

        Assert.Equal(SpoModelException.UnknownProviderKey, error.Code);
        Assert.Contains(unknown, error.Message, StringComparison.Ordinal);
        var at = error.Message.IndexOf(earlier, StringComparison.Ordinal);
        Assert.True(at >= 0 && at < error.Message.IndexOf(later, StringComparison.Ordinal));
        Assert.Equal([.. SpoProviderRegistry.Keys.Order(StringComparer.Ordinal)], SpoProviderRegistry.Keys);
    }

    [Fact]
    public void AFactoryWorksWithoutBeingRegistered()
    {
        var made = new DisposableStubProvider();
        var stub = new StubFactory(NewKey("never-registered"), _ => made);
        var settings = SpoProviderSettings.FromConnectionString("Data Source=x");

        var factory = SpoDataLayers.Create(d => d.Default(Notes(), o => o.UseProvider(stub, settings)));
        var layer = ((SpoObjectSpaceFactory)factory).Layer(null);

        Assert.Same(settings, Assert.Single(stub.Seen));
        Assert.True(layer.OwnsProvider);
        Assert.Equal("Data Source=x", layer.ConnectionString);
        Assert.DoesNotContain(stub.Key, SpoProviderRegistry.Keys);
        factory.Dispose();
        Assert.Equal(1, made.Disposals);
    }

    [Fact]
    public void AnAppOwnedProviderIsNeverReleasedByTheFactory()
    {
        var provider = new DisposableStubProvider();

        var factory = SpoDataLayers.Create(d => d.Default(Notes(), provider, "Data Source=x"));
        factory.Dispose();

        Assert.Equal(0, provider.Disposals);
    }

    [Fact]
    public void AProviderWithItsOwnConnectionSourceFromAFactoryTakesNoConnectionString()
    {
        var stub = new StubFactory(NewKey("source"), _ => new StubProvider(hasConnectionSource: true));

        using var factory = SpoDataLayers.Create(d => d.Default(Notes(), o => o.UseProvider(stub, SpoProviderSettings.FromConnectionString("Host=x"))));

        Assert.Null(((SpoObjectSpaceFactory)factory).Layer(null).ConnectionString);
    }

    [Fact]
    public void AProviderMadeForARejectedFactoryIsReleased()
    {
        var made = new DisposableStubProvider();
        var stub = new StubFactory(NewKey("rejected"), _ => made);

        // The second layer has no provider, so Create fails after the first layer made its provider.
        Assert.Throws<ArgumentException>(() => SpoDataLayers.Create(d => d
            .Default(Notes(), o => o.UseProvider(stub, SpoProviderSettings.FromConnectionString("Data Source=x")))
            .Add("archive", Notes(), _ => { })));

        Assert.Equal(1, made.Disposals);
    }

    [Fact]
    public void ALayerWithNoProviderOrTwoIsAnErrorThatNamesTheLayer()
    {
        var stub = new StubFactory(NewKey("twice"));
        var cs = SpoProviderSettings.FromConnectionString("Data Source=x");
        var provider = new StubProvider(hasConnectionSource: false);

        var none = Assert.Throws<ArgumentException>(() => SpoDataLayers.Create(d => d.Default(Notes(), provider, "Data Source=x").Add("reports", Notes(), _ => { })));
        var twice = Assert.Throws<ArgumentException>(() => SpoDataLayers.Create(d => d.Default(Notes(), provider, "Data Source=x")
            .Add("archive", Notes(), o => o.UseProvider(stub, cs).UseProvider(provider, "Data Source=y"))));

        Assert.Contains("'reports'", none.Message, StringComparison.Ordinal);
        Assert.Contains("'archive'", twice.Message, StringComparison.Ordinal);
        Assert.Empty(stub.Seen);
    }

    [Fact]
    public void SettingsAreReadOnlyIgnoreCaseAndNeverShowTheirValues()
    {
        const string secret = "Password=MARKER4D1B";
        var settings = Settings(("ConnectionString", secret), ("SchemaChangeCounter", "true"));

        Assert.Equal(secret, settings.ConnectionString);
        Assert.Equal("true", settings["schemachangecounter"]);
        Assert.DoesNotContain("MARKER4D1B", settings.ToString(), StringComparison.Ordinal);
        Assert.Contains("ConnectionString", settings.ToString(), StringComparison.Ordinal);
        Assert.IsNotAssignableFrom<IDictionary<string, string?>>(settings);
        Assert.IsNotAssignableFrom<ICollection<KeyValuePair<string, string?>>>(settings);
        Assert.Throws<NotSupportedException>(() => ((ICollection<string>)settings.Keys).Add("Other"));
        Assert.Throws<ArgumentException>(() => Settings(("Key", "a"), ("KEY", "b")));
        Assert.Throws<ArgumentException>(() => Settings((" ", "a")));
        Assert.Null(Settings(("Other", "x")).ConnectionString);
    }

    [Fact]
    public void SettingsCopyTheirSource()
    {
        var source = new Dictionary<string, string?> { ["ConnectionString"] = "Data Source=a" };

        var settings = new SpoProviderSettings(source);
        source["ConnectionString"] = "Data Source=b";
        source["Other"] = "x";

        Assert.Equal("Data Source=a", settings.ConnectionString);
        Assert.Single(settings);
    }
}
