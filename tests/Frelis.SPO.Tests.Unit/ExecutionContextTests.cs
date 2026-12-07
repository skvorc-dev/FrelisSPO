using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Tests.Unit.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit;

/// <summary>The execution context: built once, immutable, checked when an ObjectSpace is created (P1.F10.1).</summary>
public sealed class ExecutionContextTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid CompanyA = Guid.CreateVersion7();
    private static readonly Guid CompanyB = Guid.CreateVersion7();

    // ---- builder and immutability ----

    [Fact]
    public void TheEmptyContextHasNothingSet()
    {
        var empty = SpoExecutionContext.Empty;
        Assert.Equal((null, null, null, false, 0L), (empty.TenantId, empty.CurrentCompanyId, empty.UserId, empty.IsSystem, empty.SecurityVersion));
        Assert.Empty(empty.ActiveCompanyIds);
        Assert.Empty(empty.Roles);
        Assert.False(empty.TryGetItem<string>("x", out _));
        Assert.Same(SpoExecutionContext.Empty, SpoExecutionContext.Empty);
    }

    [Fact]
    public void TheBuilderSetsEveryValue()
    {
        var context = SpoExecutionContext.Create(b =>
        {
            b.TenantId = Tenant;
            b.CurrentCompanyId = CompanyA;
            b.ActiveCompanyIds.Add(CompanyB);
            b.UserId = "u-7";
            b.Roles.Add("admin");
            b.SecurityVersion = 42;
            b.SetItem("region", "eu").SetItem("limit", 5);
        });

        Assert.Equal((Tenant, CompanyA, "u-7", 42L, false), (context.TenantId, context.CurrentCompanyId, context.UserId, context.SecurityVersion, context.IsSystem));
        Assert.Equal(new HashSet<Guid> { CompanyA, CompanyB }, context.ActiveCompanyIds.ToHashSet());
        Assert.Equal("admin", Assert.Single(context.Roles));
        Assert.True(context.TryGetItem<string>("region", out var region));
        Assert.True(context.TryGetItem<int>("limit", out var limit));
        Assert.Equal(("eu", 5), (region, limit));
    }

    [Fact]
    public void TheCurrentCompanyIsAlwaysActive()
    {
        var context = SpoExecutionContext.Create(b => b.CurrentCompanyId = CompanyA);
        Assert.Equal(CompanyA, Assert.Single(context.ActiveCompanyIds));
    }

    [Fact]
    public void ALaterChangeOfTheBuilderOrOfItsSourceSetsDoesNotShow()
    {
        SpoExecutionContextBuilder? kept = null;
        var roles = new List<string> { "reader" };
        var context = SpoExecutionContext.Create(b =>
        {
            kept = b;
            foreach (var role in roles)
                b.Roles.Add(role);
            b.ActiveCompanyIds.Add(CompanyA);
            b.SetItem("k", 1);
        });

        roles.Add("admin");
        kept!.Roles.Add("admin");
        kept.ActiveCompanyIds.Add(CompanyB);
        kept.SetItem("k", 2);
        kept.UserId = "late";
        kept.TenantId = Tenant;

        Assert.Equal("reader", Assert.Single(context.Roles));
        Assert.Equal(CompanyA, Assert.Single(context.ActiveCompanyIds));
        Assert.True(context.TryGetItem<int>("k", out var k));
        Assert.Equal(1, k);
        Assert.Null(context.UserId);
        Assert.Null(context.TenantId);
    }

    [Fact]
    public void TheSetsOfABuiltContextCannotBeChangedThroughACast()
    {
        var context = SpoExecutionContext.Create(b => { b.Roles.Add("r"); b.ActiveCompanyIds.Add(CompanyA); });
        Assert.ThrowsAny<NotSupportedException>(() => ((ICollection<string>)context.Roles).Add("x"));
        Assert.ThrowsAny<NotSupportedException>(() => ((ICollection<Guid>)context.ActiveCompanyIds).Add(CompanyB));
    }

    [Fact]
    public void RolesAreComparedOrdinally()
    {
        var context = SpoExecutionContext.Create(b => b.Roles.Add("Admin"));
        Assert.Contains("Admin", context.Roles);
        Assert.DoesNotContain("admin", context.Roles);
    }

    [Fact]
    public void AnItemOfAnotherTypeIsNotFoundAndNeverThrows()
    {
        var context = SpoExecutionContext.Create(b => b.SetItem("n", 5));
        Assert.True(context.TryGetItem<int>("n", out var n));
        Assert.Equal(5, n);
        Assert.False(context.TryGetItem<string>("n", out var text));
        Assert.Null(text);
        Assert.False(context.TryGetItem<long>("n", out _));
    }

    [Fact]
    public void KeysAreCaseSensitiveAndASecondSetReplaces()
    {
        var context = SpoExecutionContext.Create(b => b.SetItem("k", "a").SetItem("K", "b").SetItem("k", "c"));
        Assert.True(context.TryGetItem<string>("k", out var lower));
        Assert.True(context.TryGetItem<string>("K", out var upper));
        Assert.Equal(("c", "b"), (lower, upper));
    }

    [Fact]
    public void ABlankKeyAnEmptyIdAndABlankRoleAreRefused()
    {
        Assert.Throws<ArgumentException>(() => SpoExecutionContext.Create(b => b.SetItem(" ", 1)));
        Assert.Equal("TenantId", Assert.Throws<ArgumentException>(() => SpoExecutionContext.Create(b => b.TenantId = Guid.Empty)).ParamName);
        Assert.Equal("CurrentCompanyId", Assert.Throws<ArgumentException>(() => SpoExecutionContext.Create(b => b.CurrentCompanyId = Guid.Empty)).ParamName);
        Assert.Equal("ActiveCompanyIds", Assert.Throws<ArgumentException>(() => SpoExecutionContext.Create(b => b.ActiveCompanyIds.Add(Guid.Empty))).ParamName);
        Assert.Throws<ArgumentException>(() => SpoExecutionContext.Create(b => b.Roles.Add(" ")));
        Assert.Throws<ArgumentNullException>(() => SpoExecutionContext.Create(null!));
    }

    [Fact]
    public void AContextAnApplicationBuildsIsNeverSystem()
    {
        Assert.False(SpoExecutionContext.Create(_ => { }).IsSystem);
        Assert.False(SpoExecutionContext.Empty.IsSystem);
        Assert.DoesNotContain(typeof(SpoExecutionContextBuilder).GetProperties(), p => p.Name == nameof(ISpoExecutionContext.IsSystem));
    }

    // ---- checks when an ObjectSpace is created ----

    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        // Tenant and company mode need the tenant policy (card P1.F10.10).
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges, SpoCapability.TenantPolicy };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
        public ISpoConnection Open() => throw new InvalidOperationException("opened");
        public ISpoConnection Open(string connectionString) => throw new InvalidOperationException("opened");
    }

    private sealed class NeverOpener : ISpoConnectionOpener
    {
        public ISpoConnection Open() => throw new InvalidOperationException("opened");
        public ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("opened");
    }

    // An application's own context: its IsSystem is whatever it says.
    private sealed class OwnContext(bool isSystem = false, Guid? tenant = null, Guid? current = null, params Guid[] active) : ISpoExecutionContext
    {
        public Guid? TenantId => tenant;
        public Guid? CurrentCompanyId => current;
        public IReadOnlySet<Guid> ActiveCompanyIds { get; } = active.ToHashSet();
        public string? UserId => null;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();
        public bool IsSystem => isSystem;
        public long SecurityVersion => 0;
        public bool TryGetItem<T>(string key, out T? value)
        {
            value = default;
            return false;
        }
    }

    private static SpoModel Model(bool tenantMode = false, bool companyMode = false)
    {
        var definition = new SpoModelBuilder().AddModule<DfNoteModule>().Define();
        return definition.Bind(new StubProvider(), definition.Options with { TenantMode = tenantMode, CompanyMode = companyMode });
    }

    private static ISpoObjectSpace Create(SpoModel model, ISpoExecutionContext? context, bool isSystem = false) =>
        model.CreateLazy(new NeverOpener(), context is null ? null : new SpoObjectSpaceOptions { Context = context }, isSystem, isSystem ? "test" : null);

    private static SpoExecutionContextException Refused(SpoModel model, ISpoExecutionContext? context) =>
        Assert.Throws<SpoExecutionContextException>(() => Create(model, context));

    [Fact]
    public void WithoutTheModesAnyContextIsAccepted()
    {
        using var none = Create(Model(), null);
        using var some = Create(Model(), SpoExecutionContext.Create(b => b.UserId = "u"));
        Assert.Same(SpoExecutionContext.Empty, none.Context);
    }

    [Fact]
    public void TenantModeNeedsATenant()
    {
        var model = Model(tenantMode: true);
        var error = Refused(model, null);
        Assert.Equal((SpoExecutionContextException.TenantMissingCode, SpoExecutionContextKind.TenantMissing, "TenantId"), (error.Code, error.Kind, error.Member));
        Assert.Contains("TenantId", error.Message, StringComparison.Ordinal);
        Refused(model, SpoExecutionContext.Create(b => b.UserId = "u"));

        using var space = Create(model, SpoExecutionContext.Create(b => b.TenantId = Tenant));
        Assert.Equal(Tenant, space.Context.TenantId);
    }

    [Fact]
    public void CompanyModeNeedsACurrentCompanyAmongTheActiveOnes()
    {
        var model = Model(companyMode: true);
        var missing = Refused(model, SpoExecutionContext.Create(b => b.ActiveCompanyIds.Add(CompanyA)));
        Assert.Equal((SpoExecutionContextException.CurrentCompanyMissingCode, "CurrentCompanyId"), (missing.Code, missing.Member));

        var inactive = Refused(model, new OwnContext(current: CompanyA, active: CompanyB));
        Assert.Equal((SpoExecutionContextException.CurrentCompanyNotActiveCode, SpoExecutionContextKind.CurrentCompanyNotActive, "ActiveCompanyIds"),
            (inactive.Code, inactive.Kind, inactive.Member));
        Assert.DoesNotContain(CompanyA.ToString(), inactive.Message, StringComparison.OrdinalIgnoreCase);

        // A valid context passes the check, the application's own implementation too (card P1.F10.5a-2).
        using var space = Create(model, SpoExecutionContext.Create(b => b.CurrentCompanyId = CompanyA));
        Assert.Equal(CompanyA, space.Context.CurrentCompanyId);
        using var own = Create(model, new OwnContext(current: CompanyA, active: CompanyA));
        Assert.Equal([CompanyA], own.Context.ActiveCompanyIds);
    }

    [Fact]
    public void AnApplicationsOwnContextThatClaimsSystemIsRefused()
    {
        var error = Refused(Model(), new OwnContext(isSystem: true));
        Assert.Equal((SpoExecutionContextException.SystemNotAllowedCode, SpoExecutionContextKind.SystemNotAllowed, "IsSystem"), (error.Code, error.Kind, error.Member));
    }

    [Fact]
    public void ASystemContextIsRefusedInAnOrdinaryObjectSpace()
    {
        var model = Model();
        using var system = Create(model, null, isSystem: true);
        Assert.True(system.Context.IsSystem);

        Assert.Equal(SpoExecutionContextKind.SystemNotAllowed, Refused(model, system.Context).Kind);
    }

    [Fact]
    public void OnlyTheFactorysSystemObjectSpaceHasASystemContext()
    {
        using var factory = SpoDataLayers.Create(d => d.Default(new SpoModelBuilder().AddModule<DfNoteModule>().Define(), new StubProvider(), "Data Source=unused", o => o.AllowSystemObjectSpace = true));

        using var system = (SpoObjectSpace)factory.CreateSystemObjectSpace("nightly cleanup");
        using var ordinary = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = "u") });

        Assert.True(system.IsSystem);
        Assert.True(system.Context.IsSystem);
        Assert.False(ordinary.Context.IsSystem);
        Assert.Throws<SpoExecutionContextException>(() => factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = system.Context }));
    }
}
