using System.Globalization;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Model;

/// <summary>The rules of the ObjectSpace factory that need no database (card P1.F9.1b, D-85, D-113).</summary>
public sealed class SpoDataLayersTests
{
    // A provider that must never be opened by these tests: every open fails the test.
    private sealed class NeverOpenedProvider(bool hasConnectionSource = false) : ISpoProvider
    {
        public int Opens { get; private set; }
        public string Name => "Stub";
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
        public bool HasConnectionSource => hasConnectionSource;

        public ISpoConnection Open()
        {
            Opens++;
            throw new InvalidOperationException("opened");
        }

        public ISpoConnection Open(string connectionString)
        {
            Opens++;
            throw new InvalidOperationException("opened");
        }
    }

    private const string Cs = "Data Source=unused";

    private static SpoModelDefinition Customers() => new SpoModelBuilder().AddModule<DfCustomerModule>().AddModule<DfOrderModule>().Define();

    private static SpoModelDefinition Notes() => new SpoModelBuilder().AddModule<DfNoteModule>().Define();

    [Fact]
    public void CreatingObjectSpacesOpensNothing()
    {
        var provider = new NeverOpenedProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(Customers(), provider, Cs, o => o.AllowSystemObjectSpace = true).Add("notes", Notes(), provider, Cs));

        using var one = factory.CreateObjectSpace();
        using var two = factory.CreateObjectSpace(new SpoObjectSpaceOptions(), "notes");
        using var system = factory.CreateSystemObjectSpace("nightly cleanup");

        Assert.Equal(0, provider.Opens);
        Assert.False(((SpoObjectSpace)one).IsOpened);
    }

    [Fact]
    public void TheFactoryListsItsNamedLayersInRegistrationOrder()
    {
        var provider = new NeverOpenedProvider();
        using var factory = SpoDataLayers.Create(d => d
            .Add("reports", Notes(), provider, Cs)
            .Default(Customers(), provider, Cs)
            .Add("Archive", Notes(), provider, Cs));

        Assert.Equal(["reports", "Archive"], factory.DataLayers);
    }

    [Fact]
    public void AnUnknownLayerIsATypedErrorThatNamesTheKnownLayers()
    {
        var provider = new NeverOpenedProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(Customers(), provider, Cs).Add("archive", Notes(), provider, Cs));

        var error = Assert.Throws<SpoModelException>(() => factory.CreateObjectSpace("reports"));
        Assert.Equal(SpoModelException.UnknownDataLayer, error.Code);
        Assert.Contains("reports", error.Message, StringComparison.Ordinal);
        Assert.Contains("archive", error.Message, StringComparison.Ordinal);
        Assert.Equal(SpoModelException.UnknownDataLayer, Assert.Throws<SpoModelException>(() => factory.Migrate("reports")).Code);
        Assert.Equal(SpoModelException.UnknownDataLayer, Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("job", "reports")).Code);
        using var byOtherCase = factory.CreateObjectSpace("ARCHIVE");
    }

    [Fact]
    public void AFactoryNeedsExactlyOneDefaultLayerAndUniqueNames()
    {
        var provider = new NeverOpenedProvider();

        Assert.Throws<ArgumentException>(() => SpoDataLayers.Create(d => d.Add("archive", Notes(), provider, Cs)));
        Assert.Throws<ArgumentException>(() => SpoDataLayers.Create(d => d.Default(Customers(), provider, Cs).Default(Notes(), provider, Cs)));
        Assert.Throws<ArgumentException>(() => SpoDataLayers.Create(d => d.Default(Customers(), provider, Cs).Add("archive", Notes(), provider, Cs).Add("ARCHIVE", Notes(), provider, Cs)));
        Assert.ThrowsAny<ArgumentException>(() => SpoDataLayers.Create(d => d.Default(Customers(), provider, Cs).Add(" ", Notes(), provider, Cs)));
        Assert.Throws<ArgumentNullException>(() => SpoDataLayers.Create(null!));
    }

    [Fact]
    public void AConnectionStringMustFitTheProvider()
    {
        var needsString = new NeverOpenedProvider();
        var ownsSource = new NeverOpenedProvider(hasConnectionSource: true);

        Assert.Equal(SpoModelException.ConnectionStringMismatch, Assert.Throws<SpoModelException>(() => SpoDataLayers.Create(d => d.Default(Customers(), needsString))).Code);
        Assert.Equal(SpoModelException.ConnectionStringMismatch, Assert.Throws<SpoModelException>(() => SpoDataLayers.Create(d => d.Default(Customers(), ownsSource, Cs))).Code);
        using var factory = SpoDataLayers.Create(d => d.Default(Customers(), ownsSource));
    }

    private sealed class FailingProviderFactory(Exception failure) : ISpoProviderFactory
    {
        public string Key => "fixture";
        public ISpoProvider Create(SpoProviderSettings settings) => throw failure;
    }

    [Fact]
    public void ADriverFailureWhileCreatingAProviderDoesNotExposeTheConnectionValue()
    {
        var driverError = new InvalidOperationException(Cs);
        var settings = SpoProviderSettings.FromConnectionString(Cs);

        var failure = Assert.Throws<SpoModelException>(() => SpoDataLayers.Create(layers => layers.Default(
            Customers(), options => options.UseProvider(new FailingProviderFactory(driverError), settings))));

        Assert.Equal(SpoModelException.DataLayerOpenFailed, failure.Code);
        Assert.DoesNotContain(Cs, failure.Message, StringComparison.Ordinal);
        Assert.Same(driverError, failure.InnerException);
    }

    [Fact]
    public void ASystemObjectSpaceCarriesItsCleanedReason()
    {
        using var factory = SpoDataLayers.Create(d => d.Default(Customers(), new NeverOpenedProvider(), Cs, o => o.AllowSystemObjectSpace = true));

        using var system = (SpoObjectSpace)factory.CreateSystemObjectSpace("  nightly\r\n cleanup\t ");
        using var ordinary = (SpoObjectSpace)factory.CreateObjectSpace();

        Assert.True(system.IsSystem);
        Assert.Equal("nightly cleanup", system.SystemReason);
        Assert.False(ordinary.IsSystem);
        Assert.Null(ordinary.SystemReason);
        using var longest = (SpoObjectSpace)factory.CreateSystemObjectSpace(new string('r', SpoObjectSpaceFactory.MaxSystemReasonLength));
        Assert.Equal(SpoObjectSpaceFactory.MaxSystemReasonLength, longest.SystemReason!.Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    public void ASystemObjectSpaceNeedsAReason(string reason)
    {
        using var factory = SpoDataLayers.Create(d => d.Default(Customers(), new NeverOpenedProvider(), Cs, o => o.AllowSystemObjectSpace = true));

        Assert.Equal(SpoModelException.SystemReasonInvalid, Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace(reason)).Code);
        Assert.Throws<ArgumentNullException>(() => factory.CreateSystemObjectSpace(null!));
    }

    [Fact]
    public void ASystemReasonLongerThanTheLimitIsRefused()
    {
        using var factory = SpoDataLayers.Create(d => d.Default(Customers(), new NeverOpenedProvider(), Cs, o => o.AllowSystemObjectSpace = true));

        var error = Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace(new string('r', SpoObjectSpaceFactory.MaxSystemReasonLength + 1)));
        Assert.Equal(SpoModelException.SystemReasonInvalid, error.Code);
    }

    [Fact]
    public void ALayerMayForbidSystemObjectSpaces()
    {
        var provider = new NeverOpenedProvider();
        using var factory = SpoDataLayers.Create(d => d
            .Default(Customers(), provider, Cs, o => o.AllowSystemObjectSpace = true)
            .Add("reports", Notes(), provider, Cs, o => o.AllowSystemObjectSpace = false)
            .Add("plain", Notes(), provider, Cs));

        Assert.Equal(SpoModelException.SystemObjectSpaceNotAllowed, Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("export", "reports")).Code);
        Assert.Equal(SpoModelException.SystemObjectSpaceNotAllowed, Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("export", "plain")).Code);
        using var allowed = factory.CreateSystemObjectSpace("export");
    }

    private sealed class RecordingSink(Action<SpoSystemObjectSpaceCreation>? also = null) : ISpoSystemObjectSpaceSink
    {
        public List<SpoSystemObjectSpaceCreation> Seen { get; } = [];

        public void SystemObjectSpaceCreated(SpoSystemObjectSpaceCreation creation)
        {
            Seen.Add(creation);
            also?.Invoke(creation);
        }
    }

    [Fact]
    public void ASystemObjectSpaceIsRefusedByDefault()
    {
        using var factory = SpoDataLayers.Create(d => d.Default(Customers(), new NeverOpenedProvider(), Cs));

        Assert.Equal(SpoModelException.SystemObjectSpaceNotAllowed, Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("nightly")).Code);
        Assert.Equal(SpoModelException.SystemObjectSpaceNotAllowed, Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("nightly", default(SpoTenantScope))).Code);
    }

    [Fact]
    public void TheCreationSinkReadsTheSameDefaultLayerNameInEveryLanguage()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("hr");
            var sink = new RecordingSink();
            using var factory = SpoDataLayers.Create(d => d
                .Default(Customers(), new NeverOpenedProvider(), Cs, o => o.UseSystemObjectSpaceSink(sink).AllowSystemObjectSpace = true));
            using (factory.CreateSystemObjectSpace("export"))
            {
            }

            Assert.Equal("(default)", Assert.Single(sink.Seen).DataLayer);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void TheCreationSinkIsToldOncePerCreationWithoutIds()
    {
        var sink = new RecordingSink();
        var provider = new NeverOpenedProvider();
        using var factory = SpoDataLayers.Create(d => d
            .Default(Customers(), provider, Cs, o => o.UseSystemObjectSpaceSink(sink).AllowSystemObjectSpace = true)
            .Add("reports", Notes(), provider, Cs, o => o.UseSystemObjectSpaceSink(sink).AllowSystemObjectSpace = true));

        using (factory.CreateSystemObjectSpace("  nightly\r\n cleanup\t "))
            Assert.Single(sink.Seen);
        using (factory.CreateSystemObjectSpace("export", "reports"))
        {
        }

        Assert.Equal([("(default)", SpoSystemScopeKind.Unscoped, "nightly cleanup"), ("reports", SpoSystemScopeKind.Unscoped, "export")],
            sink.Seen.Select(c => (c.DataLayer, c.ScopeKind, c.Reason)));
    }

    [Fact]
    public void TheCreationSinkIsNotToldOfARefusal()
    {
        var sink = new RecordingSink();
        var provider = new NeverOpenedProvider();
        using var factory = SpoDataLayers.Create(d => d
            .Default(Customers(), provider, Cs, o => o.UseSystemObjectSpaceSink(sink))
            .Add("allowed", Notes(), provider, Cs, o => o.UseSystemObjectSpaceSink(sink).AllowSystemObjectSpace = true));

        Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("off by default"));
        Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("  ", "allowed"));
        Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("no tenant mode", SpoTenantScope.AllTenants, "allowed"));
        Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("no tenant mode", SpoTenantScope.ForTenant(Guid.CreateVersion7()), "allowed"));

        Assert.Empty(sink.Seen);
    }

    [Fact]
    public void ASinkThatThrowsFailsTheCreationAndTheLaterSinksAreNotCalled()
    {
        var failing = new RecordingSink(_ => throw new InvalidOperationException("sink failed"));
        var later = new RecordingSink();
        using var factory = SpoDataLayers.Create(d => d.Default(Customers(), new NeverOpenedProvider(), Cs, o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseSystemObjectSpaceSink(failing).UseSystemObjectSpaceSink(later);
        }));

        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateSystemObjectSpace("nightly"));

        Assert.Equal("sink failed", error.Message);
        Assert.Single(failing.Seen);
        Assert.Empty(later.Seen);
    }

    [Fact]
    public void LayerOptionsAreValidatedWhenTheyAreSet()
    {
        var options = new SpoDataLayerOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.SchemaMode = (SpoSchemaMode)99);
        Assert.Throws<ArgumentException>(() => options.LockWait = TimeSpan.FromSeconds(-1));
        Assert.Throws<ArgumentException>(() => options.LockWait = TimeSpan.FromDays(30));
        options.LockWait = TimeSpan.FromSeconds(5);
        options.SchemaMode = SpoSchemaMode.RequireCurrent;
        Assert.False(options.AllowSystemObjectSpace);
    }

    [Fact]
    public void ALayersOptionsOverrideTheDefinitionForThatLayerOnly()
    {
        var provider = new NeverOpenedProvider();
        var definition = new SpoModelBuilder().AddModule<DfCustomerModule>().AddModule<DfOrderModule>().UseExplicitLoading().Define();
        using var factory = SpoDataLayers.Create(d => d
            .Default(definition, provider, Cs)
            .Add("lazy", definition, provider, Cs, o => o.ExplicitLoading = false));

        using var strict = (SpoObjectSpace)factory.CreateObjectSpace();
        using var lazy = (SpoObjectSpace)factory.CreateObjectSpace("lazy");
        using var overridden = (SpoObjectSpace)factory.CreateObjectSpace(new SpoObjectSpaceOptions { ExplicitLoading = false });

        Assert.True(strict.ExplicitLoading);
        Assert.False(lazy.ExplicitLoading);
        Assert.False(overridden.ExplicitLoading);
    }

    [Fact]
    public async Task ADisposedFactoryCreatesNoObjectSpace()
    {
        var factory = SpoDataLayers.Create(d => d.Default(Customers(), new NeverOpenedProvider(), Cs));
        factory.Dispose();
        factory.Dispose();

        Assert.Throws<ObjectDisposedException>(() => factory.CreateObjectSpace());
        await factory.DisposeAsync();
    }
}
