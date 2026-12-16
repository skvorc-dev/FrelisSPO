using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Model;

/// <summary>A company-owned item with a named global filter.</summary>
[SpoCompanyOwned]
[SpoEntity("4d7e9f1a-2b3c-4d5e-8f60-7a8b9c0d1e01")]
public partial class AsItem : SPOLiteObject<int>
{
    [SpoField(1)] public bool Active { get => field; set => SetPropertyValue(nameof(Active), ref field, value); }

    [SpoGlobalFilter("active")]
    public static SpoFilter OnlyActive { get; } = SpoFilter.FromLambda<AsItem>(x => x.Active);
}

/// <summary>A plain entity with no filter.</summary>
[SpoEntity("4d7e9f1a-2b3c-4d5e-8f60-7a8b9c0d1e02")]
public partial class AsPlain : SPOLiteObject<int>
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

public sealed class AsItemModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AsItem.SpoMetadata];
}

public sealed class AsPlainModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AsPlain.SpoMetadata];
}

/// <summary>
/// The fail-closed checks at activation (card P1.F10.10, D-33 rule 10, D-88): tenant mode, company mode and every seam the provider
/// renders need the provider's policy capability; a provider that lacks it fails when the model is bound, before anything is opened.
/// </summary>
public sealed class ActivationSecurityTests
{
    // A capability stub, not a database mock: Core only reads the declared set.
    private sealed class StubProvider(params SpoCapability[] capabilities) : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>(capabilities);
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
    }

    private sealed class NoFilter : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) => null;
    }

    private sealed class GrantAll : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) => SpoFieldGrant.Granted;
    }

    private static readonly SpoCapability[] All =
        [SpoCapability.AtomicSaveChanges, SpoCapability.TenantPolicy, SpoCapability.RowPolicy, SpoCapability.FieldPolicy];

    private static StubProvider Without(SpoCapability missing) => new([.. All.Where(c => c != missing)]);

    public static TheoryData<string, SpoCapability> Cases => new()
    {
        { "tenant mode", SpoCapability.TenantPolicy },
        { "company mode", SpoCapability.TenantPolicy },
        { "query filter", SpoCapability.RowPolicy },
        { "global filter", SpoCapability.RowPolicy },
        { "field access", SpoCapability.FieldPolicy },
    };

    private static SpoModelBuilder Builder(string name) => name switch
    {
        "tenant mode" => new SpoModelBuilder().AddModule<AsPlainModule>().UseTenantMode(),
        "company mode" => new SpoModelBuilder().AddModule<AsPlainModule>().UseCompanyMode(),
        "query filter" => new SpoModelBuilder().AddModule<AsPlainModule>().UseQueryFilter(new NoFilter()),
        "global filter" => new SpoModelBuilder().AddModule<AsItemModule>().UseCompanyMode(),
        "field access" => new SpoModelBuilder().AddModule<AsPlainModule>().UseFieldAccess(new GrantAll()),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void AModeOrSeamTheProviderCannotEnforceFailsAtActivation(string name, SpoCapability needed)
    {
        var error = Assert.Throws<SpoCapabilityMissingException>(() => Builder(name).Build(Without(needed)));

        Assert.Equal(needed, error.Capability);
        Assert.Equal(SpoCapabilityMissingException.ErrorCode, error.Code);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AProviderWithTheCapabilityActivates(string name, SpoCapability needed)
    {
        _ = needed;
        Assert.NotNull(Builder(name).Build(new StubProvider(All)));
    }

    [Fact]
    public void AProviderWithoutSavepointsCannotActivateAKeyTable()
    {
        var definition = new SpoModelBuilder().AddModule<AsPlainModule>().UseKeyTable().Define();

        var failure = Assert.Throws<SpoCapabilityMissingException>(() => definition.Bind(new StubProvider(All)));

        Assert.Equal(SpoCapabilityMissingException.ErrorCode, failure.Code);
        Assert.Equal(SpoCapability.Savepoints, failure.Capability);
    }

    [Fact]
    public void AProviderWithoutTenantMigrationsCannotActivateInRequireCurrentMode()
    {
        var definition = new SpoModelBuilder().AddModule<AsPlainModule>().UseTenantMode().UseSchemaMode(SpoSchemaMode.RequireCurrent).Define();

        var failure = Assert.Throws<SpoModelException>(() => definition.Bind(new StubProvider(All)));

        Assert.Equal(SpoModelException.TenantModeWithMigrations, failure.Code);
    }

    [Fact]
    public void ATablePrefixMustLeaveRoomForTheMigrationHistoryName()
    {
        var prefix = new string('a', 52);
        var definition = new SpoModelBuilder().AddModule<AsPlainModule>().UseTablePrefix(prefix).Define();

        var failure = Assert.Throws<SpoModelException>(() => definition.Bind(new StubProvider(All)));

        Assert.Equal(SpoModelException.InvalidName, failure.Code);
        Assert.Contains(prefix + "spo_migrations", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AModelWithoutModesAndSeamsNeedsNoPolicyCapability() =>
        Assert.NotNull(new SpoModelBuilder().AddModule<AsPlainModule>().Build(new StubProvider(SpoCapability.AtomicSaveChanges)));
}
