using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

[SpoEntity("7a1c5e17-0000-4000-8000-000000000001"), SpoDataSubject]
public partial class InventoryCustomer : SPOBaseObject
{
    [SpoField(1), SpoGdpr(Purpose = "Account", Retention = "P3Y", LegalBasis = SpoLegalBasis.Contract, Searchable = true)]
    public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";

    [SpoField(2), SpoExportExclude] public string? InternalMemo { get => field; set => SetPropertyValue(nameof(InternalMemo), ref field, value); }

    [SpoField(3)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

[SpoEntity("7a1c5e17-0000-4000-8000-000000000002")]
public partial class InventoryInvoice : SPOBaseObject
{
    [SpoField(1), SpoAssociation("InventoryCustomer-Invoices")] public partial InventoryCustomer? Customer { get; set; }
    [SpoField(2)] public DateOnly InvoiceDate { get => field; set => SetPropertyValue(nameof(InvoiceDate), ref field, value); }

    [SpoField(3), SpoGdpr(Purpose = "Billing", Retention = "P10Y", RetentionFrom = nameof(InvoiceDate), LegalBasis = SpoLegalBasis.LegalObligation, Retain = true)]
    public string CustomerName { get => field; set => SetPropertyValue(nameof(CustomerName), ref field, value); } = "";

    [SpoField(4), SpoGdpr(ExportExclude = true)] public string? DeliveryNote { get => field; set => SetPropertyValue(nameof(DeliveryNote), ref field, value); }
}

[SpoEntity("7a1c5e17-0000-4000-8000-000000000003")]
public partial class InventoryLine : SPOBaseObject
{
    [SpoField(1), SpoAssociation("InventoryInvoice-Lines")] public partial InventoryInvoice? Invoice { get; set; }
    [SpoField(2), SpoGdpr] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
}

[SpoEntity("7a1c5e17-0000-4000-8000-000000000004")]
public partial class InventorySalary : SPOBaseObject
{
    [SpoField(1), SpoPrivacy(Purpose = "Payroll", Retention = "P7Y", Searchable = true)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

/// <summary>The inventory of the protected fields of a model (card P1.F17.1, D-94).</summary>
public sealed class InventoryTests
{
    private sealed class InventoryModule : ISpoModule
    {
        public string Stream => "inventory";

        public IEnumerable<EntityMetadata> Entities =>
            [InventoryCustomer.SpoMetadata, InventoryInvoice.SpoMetadata, InventoryLine.SpoMetadata, InventorySalary.SpoMetadata];
    }

    private static SpoPersonalDataInventory Inventory(bool subjectRequired = true) =>
        new SpoModelBuilder().AddModule<InventoryModule>().UsePersonalData(o => o.SubjectRequired(subjectRequired)).Define().PersonalDataInventory();

    private static SpoPersonalDataField Field(SpoPersonalDataInventory inventory, string entity, string field) =>
        Assert.Single(inventory, f => f.Entity.EndsWith(entity, StringComparison.Ordinal) && f.Field == field);

    [Fact]
    public void TheInventoryListsEveryProtectedFieldAndNoPlainField()
    {
        var inventory = Inventory();

        Assert.Equal(5, inventory.Count);
        Assert.Equal(["Email", "CustomerName", "DeliveryNote", "Text", "Amount"], inventory.Select(f => f.Field));
        Assert.Single(inventory.Of(typeof(InventoryCustomer).FullName!));
    }

    [Fact]
    public void AFieldOfTheSubjectItselfHasAnEmptyPathAndEveryColumnFilled()
    {
        var email = Field(Inventory(), nameof(InventoryCustomer), "Email");

        Assert.Equal(SpoPersonalDataKind.Personal, email.Kind);
        Assert.Equal(1, email.FieldNumber);
        Assert.Equal(new EntityId(Guid.Parse("7a1c5e17-0000-4000-8000-000000000001")), email.EntityId);
        Assert.Equal("Account", email.Purpose);
        Assert.Equal(SpoLegalBasis.Contract, email.LegalBasis);
        Assert.Equal(SpoRetentionPeriod.Parse("P3Y"), email.DefaultRetention);
        Assert.Equal("CreatedAt", email.RetentionFrom);
        Assert.False(email.Retained);
        Assert.True(email.Searchable);
        Assert.Empty(email.SubjectPath);
        Assert.True(email.SubjectRequired);
        Assert.False(email.ExportExcluded);
    }

    [Fact]
    public void ARetainedFieldNamesItsRetentionSourceAndItsPath()
    {
        var name = Field(Inventory(), nameof(InventoryInvoice), "CustomerName");

        Assert.Equal("Billing", name.Purpose);
        Assert.Equal(SpoLegalBasis.LegalObligation, name.LegalBasis);
        Assert.Equal(SpoRetentionPeriod.Parse("P10Y"), name.DefaultRetention);
        Assert.Equal("InvoiceDate", name.RetentionFrom);
        Assert.True(name.Retained);
        Assert.False(name.Searchable);
        Assert.Equal(["Customer"], name.SubjectPath);
    }

    [Fact]
    public void AFieldWithoutADescriptionHasNoPurposeAndTheExportExclusionShows()
    {
        var note = Field(Inventory(), nameof(InventoryInvoice), "DeliveryNote");

        Assert.Null(note.Purpose);
        Assert.Equal(SpoLegalBasis.Unspecified, note.LegalBasis);
        Assert.Null(note.DefaultRetention);
        Assert.Null(note.RetentionFrom);
        Assert.True(note.ExportExcluded);
    }

    [Fact]
    public void APathOfTwoReferencesNamesBoth() =>
        Assert.Equal(["Invoice", "Customer"], Field(Inventory(), nameof(InventoryLine), "Text").SubjectPath);

    [Fact]
    public void ConfidentialFieldsAreListedWithoutAPersonOrAnExport()
    {
        var salary = Field(Inventory(), nameof(InventorySalary), "Amount");

        Assert.Equal(SpoPersonalDataKind.Confidential, salary.Kind);
        Assert.Equal("Payroll", salary.Purpose);
        Assert.Equal(SpoRetentionPeriod.Parse("P7Y"), salary.DefaultRetention);
        Assert.Equal("CreatedAt", salary.RetentionFrom);
        Assert.Equal(SpoLegalBasis.Unspecified, salary.LegalBasis);
        Assert.True(salary.Searchable);
        Assert.False(salary.Retained);
        Assert.Empty(salary.SubjectPath);
        Assert.False(salary.SubjectRequired);
        Assert.False(salary.ExportExcluded);
    }

    [Fact]
    public void TheModelSettingSubjectRequiredShowsOnPersonalFieldsOnly()
    {
        var inventory = Inventory(subjectRequired: false);

        Assert.All(inventory.Where(f => f.Kind == SpoPersonalDataKind.Personal), f => Assert.False(f.SubjectRequired));
    }

    [Fact]
    public void TheGeneratorRecordsTheDescriptionsAndTheSourceNumberInTheMetadata()
    {
        var name = InventoryInvoice.SpoMetadata.Properties.Single(p => p.ClrName == "CustomerName").Protection!;
        var memo = InventoryCustomer.SpoMetadata.Properties.Single(p => p.ClrName == "InternalMemo");

        Assert.Equal("Billing", name.Purpose);
        Assert.Equal("InvoiceDate", name.RetentionFrom);
        Assert.Equal(2, name.RetentionFromField);
        Assert.True(memo.ExportExclude);
        Assert.Null(memo.Protection);
        Assert.False(InventoryCustomer.SpoMetadata.Properties.Single(p => p.ClrName == "Number").ExportExclude);
    }
}
