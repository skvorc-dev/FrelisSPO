using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.Security;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>Card P1.F26.7: a middle-tier server that would not be safe does not start.</summary>
public sealed class MiddleTierStartupTests
{
    [Fact]
    public async Task NoAuthenticationSchemeIsAStartupError()
    {
        var (app, _) = TestServerHost.Build(authentication: false);
        await using var _app = app;

        var error = Assert.Throws<SpoMiddleTierException>(() => app.MapSpoMiddleTier());
        Assert.Equal("SPO1201", error.Code);
    }

    [Fact]
    public void NoIdentityMappingIsAnError()
    {
        var error = Assert.Throws<SpoMiddleTierException>(() => new ServiceCollection().AddSpoMiddleTier(o => o.Expose<MtInvoice>()));

        Assert.Equal("SPO1202", error.Code);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task AnonymousAccessOutsideDevelopmentIsAStartupError(string environment)
    {
        var (app, _) = TestServerHost.Build(o => o.AllowAnonymousInDevelopment(), environment, authentication: false);
        await using var _app = app;

        var error = Assert.Throws<SpoMiddleTierException>(() => app.MapSpoMiddleTier());
        Assert.Equal("SPO1203", error.Code);
        Assert.Contains(environment, error.Message, StringComparison.Ordinal);
    }

    // Card P1.F26.17: a per-process random cursor key behind a load balancer would make every second page fail.
    [Fact]
    public async Task NoCursorKeysOutsideDevelopmentIsAStartupErrorButDevelopmentMayRunWithoutThem()
    {
        var (production, _) = TestServerHost.Build(cursorKeys: false);
        await using (production)
        {
            var error = Assert.Throws<SpoMiddleTierException>(() => production.MapSpoMiddleTier());
            Assert.Equal("SPO1229", error.Code);
            Assert.Contains("Production", error.Message, StringComparison.Ordinal);
        }

        var (development, _) = TestServerHost.Build(environment: "Development", cursorKeys: false);
        await using (development)
            development.MapSpoMiddleTier();

        // Keys set on the model builder count as well as keys set on the data layer.
        var withKeys = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<MiddleTierModule>().UseMiddleTierRequestLog().UseCursorKeys([TestServerHost.CursorKey]).Define();
        var (modelKeys, _) = TestServerHost.Build(definition: withKeys, cursorKeys: false, configure: o => o.Expose<MtInvoice>());
        await using (modelKeys)
            modelKeys.MapSpoMiddleTier();
    }

    [Fact]
    public async Task AnExposedClassOutsideTheModelIsAStartupError()
    {
        var (app, _) = TestServerHost.Build(o => o.Expose<MtStranger>());
        await using var _app = app;

        var error = Assert.Throws<SpoMiddleTierException>(() => app.MapSpoMiddleTier());
        Assert.Equal("SPO1204", error.Code);
        Assert.Contains(nameof(MtStranger), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MappingWithoutAddSpoMiddleTierOrWithoutADataLayerIsAStartupError()
    {
        var (withoutMiddleTier, _) = TestServerHost.Build(addMiddleTier: false);
        await using (withoutMiddleTier)
            Assert.Equal("SPO1205", Assert.Throws<SpoMiddleTierException>(() => withoutMiddleTier.MapSpoMiddleTier()).Code);

        var (withoutLayer, _) = TestServerHost.Build(addSpo: false);
        await using (withoutLayer)
            Assert.Equal("SPO1205", Assert.Throws<SpoMiddleTierException>(() => withoutLayer.MapSpoMiddleTier()).Code);
    }

    // Card P1.F14.21: the allowlist used to accept any entity by CLR name, so a security table (and a class derived from one) could be exposed.
    [Fact]
    public async Task ASecurityTableCannotBeExposed()
    {
        // The derived class is not itself marked: the attribute is not inherited, so the refusal has to walk to the hierarchy root.
        Assert.False(MtAppUser.SpoMetadata.SecurityRelevant);
        Assert.Equal(SpoUser.SpoMetadata.Id, MtAppUser.SpoMetadata.Hierarchy!.RootId);
        Assert.True(SpoUser.SpoMetadata.SecurityRelevant);

        var definition = new SpoModelBuilder().UseSecurity(_ => { }).AddModule<MtAppUserModule>().AddModule<MiddleTierModule>().UseMiddleTierRequestLog().Define();

        var (user, _) = TestServerHost.Build(o => o.Expose<SpoUser>(), definition: definition);
        await using (user)
        {
            var error = Assert.Throws<SpoMiddleTierException>(() => user.MapSpoMiddleTier());
            Assert.Equal(SpoMiddleTierException.ExposedSecurityTable, error.Code);
            Assert.Contains(nameof(SpoUser), error.Message, StringComparison.Ordinal);
        }

        var (derived, _) = TestServerHost.Build(o => o.Expose<MtAppUser>(), definition: definition);
        await using (derived)
        {
            var error = Assert.Throws<SpoMiddleTierException>(() => derived.MapSpoMiddleTier());
            Assert.Equal("SPO1490", error.Code);
            Assert.Contains(nameof(MtAppUser), error.Message, StringComparison.Ordinal);
        }

        var (ordinary, _) = TestServerHost.Build(o => o.Expose<MtInvoice>(), definition: definition);
        await using (ordinary)
            ordinary.MapSpoMiddleTier();
    }

    [Fact]
    public async Task AModelWithoutTheRequestLogIsAStartupError()
    {
        var (app, _) = TestServerHost.Build(requestLog: false);
        await using var _app = app;

        var error = Assert.Throws<SpoMiddleTierException>(() => app.MapSpoMiddleTier());
        Assert.Equal("SPO1224", error.Code);
        Assert.Contains("UseMiddleTierRequestLog", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidOptionsAreRefused()
    {
        var options = new SpoMiddleTierOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.Expose<MtInvoice>(SpoRemoteAccess.None));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Expose<MtInvoice>((SpoRemoteAccess)16));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxPageSize = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxBodyBytes = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Timeout = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.RequestLogRetention = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.RequestLogPurgeInterval = TimeSpan.FromSeconds(-1));
        Assert.Equal((TimeSpan.FromHours(24), TimeSpan.FromMinutes(15)), (options.RequestLogRetention, options.RequestLogPurgeInterval));
        // MaxPageSize + 1 is the look-ahead row a query may ask for, so the largest page leaves room for it (card P1.F26.19).
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxPageSize = int.MaxValue);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxChangeSetFields = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxFilterLiteralLength = -1);
        Assert.Equal((512, 1024), (options.MaxChangeSetFields, options.MaxFilterLiteralLength));
    }

    [Fact]
    public void ASecondRegistrationIsRefusedWithALocalizedMessageAndKeepsTheFirstOptions()
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            var messages = new HashSet<string>();
            foreach (var culture in new[] { "en", "de", "hr", "es" })
            {
                System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
                var services = new ServiceCollection().AddSpoMiddleTier(o => o.MapIdentity(TestServerHost.Identity));
                var count = services.Count;
                var error = Assert.Throws<ArgumentException>(() => services.AddSpoMiddleTier(o => o.MapIdentity(TestServerHost.Identity)));
                Assert.Equal("services", error.ParamName);
                Assert.Contains("AddSpoMiddleTier", error.Message, StringComparison.Ordinal);
                Assert.Equal(count, services.Count);
                messages.Add(error.Message);
            }
            Assert.Equal(4, messages.Count);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public async Task StartupMessagesAreLocalized()
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            var messages = new HashSet<string>();
            foreach (var culture in new[] { "en", "de", "hr", "es" })
            {
                System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
                var (app, _) = TestServerHost.Build(authentication: false);
                await using (app)
                    messages.Add(Assert.Throws<SpoMiddleTierException>(() => app.MapSpoMiddleTier()).Message);
                var (withoutLog, _) = TestServerHost.Build(requestLog: false);
                await using (withoutLog)
                    messages.Add(Assert.Throws<SpoMiddleTierException>(() => withoutLog.MapSpoMiddleTier()).Message);
            }
            Assert.Equal(8, messages.Count);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }
}

/// <summary>An application's user class, so the startup check is proved on a class derived from the security table, not only on the table itself.</summary>
[SpoEntity("7c2e9b14-5a31-4d68-9f10-8b4c1d2e6a40"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class MtAppUser : SpoUser
{
    [SpoField(1000)] public int Badge { get => field; set => SetPropertyValue(nameof(Badge), ref field, value); }
}

/// <summary>Lists the derived user class; the security tables come from <c>UseSecurity</c>.</summary>
public sealed class MtAppUserModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MtAppUser.SpoMetadata];
}
