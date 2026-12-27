using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Security;

namespace Frelis.SPO.Tests.UpgradeFixtures;

[SpoEntity("2e9caf87-c10b-41fd-a265-d84942024981"), SpoCompanyOwned]
public partial class UpgradeRecord : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(80)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2), SpoPrivacy]
    public string Reference { get => field; set => SetPropertyValue(nameof(Reference), ref field, value); } = "";

    [SpoField(3), SpoSequential]
    public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(4), SpoAssociation("UpgradeRecord-Document")]
    public partial SpoFile? Document { get; set; }

    [SpoAssociation("UpgradeRecord-Labels")]
    public partial SpoCollection<UpgradeLabel> Labels { get; }
}

[SpoEntity("2e9caf87-c10b-41fd-a265-d84942024982"), SpoCompanyOwned]
public partial class UpgradeLabel : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(80)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("UpgradeRecord-Labels")]
    public partial SpoCollection<UpgradeRecord> Records { get; }
}

public sealed class ReleaseUpgradeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [UpgradeRecord.SpoMetadata, UpgradeLabel.SpoMetadata];
}

public enum UpgradeStore { Database }

public static class UpgradeFixture
{
    public static readonly Guid Tenant = new("2e9caf87-c10b-41fd-a265-d84942024983");
    public static readonly Guid Company = new("2e9caf87-c10b-41fd-a265-d84942024984");
    public static readonly Guid LiveRecord = new("2e9caf87-c10b-41fd-a265-d84942024985");
    public static readonly Guid DeletedRecord = new("2e9caf87-c10b-41fd-a265-d84942024986");
    public static readonly Guid Label = new("2e9caf87-c10b-41fd-a265-d84942024987");
    public const string SeedRole = "Fixture.Reader";
    public const string WriterRole = "Fixture.Writer";
    public const string ProtectedReference = "fixture reference";
    public const string DocumentText = "historic document\n";

    public static SpoModelDefinition Definition(TimeProvider? clock = null) => new SpoModelBuilder()
        .AddModule<ReleaseUpgradeModule>()
        .UseTimeProvider(clock ?? TimeProvider.System)
        .UseTenantMode()
        .UseCompanyMode()
        .UseAudit(SpoAuditLevel.Values)
        .UseFileStorage<UpgradeStore>(files => files.AddDatabase(UpgradeStore.Database).Default(UpgradeStore.Database))
        .UseSecurity(configure =>
        {
            configure.ExternalIdentity();
            configure.Roles(roles =>
            {
                roles.Add(SeedRole).Allow<UpgradeRecord>(SpoOperations.Read);
                roles.Add(WriterRole).Allow<UpgradeRecord>(SpoOperations.All)
                    .Allow<UpgradeLabel>(SpoOperations.All).Allow<SpoFile>(SpoOperations.All);
            });
        })
        .Define();

    public static void Configure(SpoDataLayerOptions layer)
    {
        layer.AllowSystemObjectSpace = true;
        layer.UseTenantKeys(new FixtureKeyProvider());
    }

    private sealed class FixtureKeyProvider : ISpoTenantKeyProvider
    {
        // This deterministic test key is only for the published fixture.
        public byte[]? GetRootKey(Guid tenantId) => tenantId == Tenant ? [.. Enumerable.Repeat((byte)0x46, 32)] : null;

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(GetRootKey(tenantId));
        }
    }
}
