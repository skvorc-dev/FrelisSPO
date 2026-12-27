using System.Text.Json.Nodes;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("27b5bc71-9094-4f97-a78f-cc4ce82c43ea")]
public partial class FkCustomer : SPOLiteObject<int>;

[SpoEntity("d09b86bc-91c3-4f5b-8909-1b3a68c81eb7"), SpoCompanyOwned]
public partial class FkReceipt : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("FkReceipt-ArchivedCustomer", ForeignKey = false)]
    public partial FkCustomer? ArchivedCustomer { get; set; }
    [SpoKeyOf(nameof(ArchivedCustomer))]
    public partial int? ArchivedCustomerId { get; }

    [SpoField(2), SpoAssociation("FkReceipt-BillingCustomer")]
    public partial FkCustomer? BillingCustomer { get; set; }
}

[SpoEntity("e4b8ff88-5382-4c0d-a203-6b69b0d7b402", Table = "FkReceipt"), SpoCompanyOwned]
public partial class FkReceiptStrict : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("FkReceiptStrict-ArchivedCustomer")]
    public partial FkCustomer? ArchivedCustomer { get; set; }

    [SpoField(2), SpoAssociation("FkReceiptStrict-BillingCustomer")]
    public partial FkCustomer? BillingCustomer { get; set; }
}

public sealed class AssociationForeignKeyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FkCustomer.SpoMetadata, FkReceipt.SpoMetadata];
}

public sealed class RequiredForeignKeyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FkCustomer.SpoMetadata, FkReceiptStrict.SpoMetadata];
}

[SpoEntity("5f0b6f0e-2f55-4a7b-9a3e-0d2f6f8b1c41"), SpoCompanyOwned]
public partial class FkOwnedCustomer : SPOLiteObject<int>;

[SpoEntity("5f0b6f0e-2f55-4a7b-9a3e-0d2f6f8b1c42"), SpoCompanyOwned]
public partial class FkOwnedReceipt : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("FkOwnedReceipt-Customer", ForeignKey = false)]
    public partial FkOwnedCustomer? Customer { get; set; }
}

public sealed class OwnedOptOutModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FkOwnedCustomer.SpoMetadata, FkOwnedReceipt.SpoMetadata];
}

[SpoEntity("5f0b6f0e-2f55-4a7b-9a3e-0d2f6f8b1c43"), SpoMaxLength(32)]
public partial class FkCodeTarget : SPOLiteObject<string>;

[SpoEntity("5f0b6f0e-2f55-4a7b-9a3e-0d2f6f8b1c44")]
public partial class FkBareHolder : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("FkBareHolder-Target", ForeignKey = false, Index = false)]
    public partial FkCodeTarget? Target { get; set; }
}

public sealed class BareReferenceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FkCodeTarget.SpoMetadata, FkBareHolder.SpoMetadata];
}

/// <summary>Database constraint suppression leaves the logical association and its index in place.</summary>
public abstract class AssociationForeignKeyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder migration)
        {
            foreach (var operation in operations)
                _ = operation.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => migration.CreateTable(operation.Table, operation.Columns, operation.KeyColumns,
                        operation.ForeignKeys, operation.UniqueKeys),
                    SpoMigrationOperationKind.CreateIndex => migration.CreateIndex(operation.Table, operation.Name!, operation.KeyColumns),
                    SpoMigrationOperationKind.EnableTenantMode => migration.EnableTenantMode(Tenant, operation.Name!, operation.Tables),
                    _ => throw new InvalidOperationException(operation.Kind.ToString()),
                };
        }
    }

    private static readonly Guid Tenant = new("cf6e52be-19e4-4bb1-a04d-57ed2db08e08");
    private static readonly Guid Company = new("8a8961a1-7f6a-45b0-a65c-aaabc6a3a934");

    private static SpoModelBuilder Builder<T>(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) where T : ISpoModule, new() =>
        new SpoModelBuilder().AddModule<T>().UseTenantMode().UseCompanyMode().UseSchemaMode(mode);

    private ISpoObjectSpace Open(SpoModel model, Guid? tenant = null) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(context =>
        {
            context.TenantId = tenant ?? Tenant;
            context.CurrentCompanyId = Company;
        }));

    [ConformanceFact]
    public void TheFreshSchemaOmitsOnlyTheDeclaredConstraintAndKeepsBothIndexes()
    {
        var model = Builder<AssociationForeignKeyModule>().Build(NewProvider());
        var table = model.Schema.Tables.Single(table => table.Name.EndsWith("FkReceipt", StringComparison.Ordinal));
        var key = Assert.Single(table.ForeignKeys);
        Assert.Equal(["TenantId", "BillingCustomer"], key.Columns);
        Assert.Contains(table.Indexes, index => index.Columns.SequenceEqual(new[] { "TenantId", "ArchivedCustomer" }));
        Assert.Contains(table.Indexes, index => index.Columns.SequenceEqual(new[] { "TenantId", "BillingCustomer" }));
        using var created = Open(model);
        Assert.Empty(created.Query<FkReceipt>());
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsAnExistingOrphanWithoutBindingItToAnotherTenantsCustomer()
    {
        var model = Builder<AssociationForeignKeyModule>().Build(NewProvider());
        using (var seed = Open(model))
        {
            var owner = seed.CreateObject<FkCustomer>(1);
            seed.CreateObject<FkReceipt>(2).BillingCustomer = owner;
            seed.CommitChanges();
        }
        using (var other = Open(model, Guid.CreateVersion7()))
        {
            other.CreateObject<FkCustomer>(7);
            other.CommitChanges();
        }
        Db.Execute("""UPDATE "FkReceipt" SET "ArchivedCustomer" = 7 WHERE "Id" = 2""");

        using (var check = Open(Builder<AssociationForeignKeyModule>(SpoSchemaMode.CheckOnly).Build(NewProvider())))
        {
            var receipt = check.Query<FkReceipt>().Single();
            Assert.Equal(7, receipt.ArchivedCustomerId);
            check.Load(receipt, row => row.ArchivedCustomer);
            Assert.Null(receipt.ArchivedCustomer);
        }
        var error = Assert.Throws<SpoSchemaMismatchException>(() =>
        {
            using var refused = Open(Builder<RequiredForeignKeyModule>(SpoSchemaMode.CheckOnly).Build(NewProvider()));
            _ = refused.Query<FkReceiptStrict>().Count();
        });
        Assert.Contains(error.Differences, difference => difference.Kind == SpoSchemaMismatchKind.ForeignKeyMissing
            && difference.Table.EndsWith("FkReceipt", StringComparison.Ordinal)
            && difference.Column!.Contains("ArchivedCustomer", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void AStoredReferenceWithoutTheConstraintStillGuardsRealDeletes()
    {
        var model = Builder<AssociationForeignKeyModule>().Build(NewProvider());
        using (var seed = Open(model))
        {
            var customer = seed.CreateObject<FkCustomer>(1);
            seed.CreateObject<FkReceipt>(2).ArchivedCustomer = customer;
            seed.CommitChanges();
        }

        using var removing = Open(model);
        var referenced = removing.Query<FkCustomer>().Single();
        removing.Delete(referenced);
        Assert.Throws<SpoReferencedObjectException>(() => removing.CommitChanges());
    }

    [ConformanceFact]
    public void MigrationReplayKeepsTheReferenceIndexAndExistingConstraintChangeRefusal()
    {
        var definition = Builder<AssociationForeignKeyModule>().Define();
        var provider = NewProvider();
        var create = SpoMigrationScaffolder.Scaffold(definition, provider, null, new SpoMigrationScaffoldOptions { Version = 1, Name = "Initial" });
        Assert.Empty(create.Refused);
        var receipt = Assert.Single(create.Operations, operation => operation.Kind == SpoMigrationOperationKind.CreateTable
            && operation.Table.EndsWith("FkReceipt", StringComparison.Ordinal));
        Assert.Equal(["BillingCustomer"], Assert.Single(receipt.ForeignKeys).Columns);
        Assert.Contains(create.Operations, operation => operation.Kind == SpoMigrationOperationKind.CreateIndex
            && operation.KeyColumns.SequenceEqual(new[] { "ArchivedCustomer" }));
        var replay = Builder<AssociationForeignKeyModule>(SpoSchemaMode.Migrate)
            .UseMigrations([new SpoMigrationRegistration("app", 1, "Initial", new Replay(create.Operations))]).Build(provider);
        SpoMigrationVerifier.ReplayMatchesModel(replay, provider.HasConnectionSource ? null : Db.ConnectionString);
        var unchanged = SpoMigrationScaffolder.Scaffold(definition, provider, create.Snapshot, new SpoMigrationScaffoldOptions { Version = 2, Name = "Unchanged" });
        Assert.Empty(unchanged.Refused);
        Assert.False(unchanged.HasChanges);

        var previous = JsonNode.Parse(create.Snapshot)!.AsObject();
        var oldReceipt = previous["entities"]!.AsArray().Single(entity => entity!["table"]!.GetValue<string>().EndsWith("FkReceipt", StringComparison.Ordinal));
        var oldKey = oldReceipt!["foreignKeys"]!.AsArray().Single(key => key!["fields"]![0]!.GetValue<int>() == 1)!.AsObject();
        Assert.False(oldKey["generateConstraint"]!.GetValue<bool>());
        oldKey.Remove("generateConstraint");
        var transition = SpoMigrationScaffolder.Scaffold(definition, provider, previous.ToJsonString(), new SpoMigrationScaffoldOptions { Version = 2, Name = "OptOut" });
        Assert.Equal(SpoScaffoldRefusalKind.ForeignKeyChange, Assert.Single(transition.Refused).Kind);
        Assert.Empty(transition.Operations);
    }

    [ConformanceFact]
    public void AReferenceWithoutConstraintAndIndexKeepsTheLengthOfTheTargetsKey()
    {
        var model = new SpoModelBuilder().AddModule<BareReferenceModule>().Build(NewProvider());
        var table = model.Schema.Tables.Single(table => table.Name.EndsWith(nameof(FkBareHolder), StringComparison.Ordinal));
        Assert.Empty(table.ForeignKeys);
        Assert.Empty(table.Indexes);
        Assert.Equal(32, table.Columns.Single(column => column.Name == "Target").MaxLength);
    }

    [ConformanceFact]
    public void TwoCompanyOwnedClassesCannotLeaveOutTheForeignKeyThatKeepsThemInOneCompany()
    {
        var provider = NewProvider();
        var error = Assert.Throws<SpoModelException>(() => Builder<OwnedOptOutModule>().Build(provider));
        Assert.Equal(SpoModelException.CompanyReferenceWithoutForeignKey, error.Code);
        Assert.Contains(nameof(FkOwnedReceipt), error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void CompanyOwnershipSwitchRefusesAnIndexItCannotInferFromAConstraint()
    {
        var provider = NewProvider();
        var company = Builder<AssociationForeignKeyModule>().Define();
        var initial = SpoMigrationScaffolder.Scaffold(company, provider, null, new SpoMigrationScaffoldOptions { Version = 1, Name = "Initial" });
        Assert.Empty(initial.Refused);
        var previous = JsonNode.Parse(initial.Snapshot)!.AsObject();
        previous.Remove("companyMode");
        var oldReceipt = previous["entities"]!.AsArray().Single(entity =>
            entity!["table"]!.GetValue<string>().EndsWith("FkReceipt", StringComparison.Ordinal))!.AsObject();
        Assert.True(oldReceipt.Remove("companyOwned"));

        var next = SpoMigrationScaffolder.Scaffold(company, provider, previous.ToJsonString(), new SpoMigrationScaffoldOptions { Version = 2, Name = "Company" });
        Assert.Contains(next.Refused, refusal => refusal.Kind == SpoScaffoldRefusalKind.ForeignKeyChange && refusal.Column == "ArchivedCustomer");
        Assert.Empty(next.Operations);
    }
}
