using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001801")]
public partial class SeAddress : SPOBaseObject
{
    [SpoField(1)] public string Street { get => field; set => SetPropertyValue(nameof(Street), ref field, value); } = "";
    [SpoField(2)] public string City { get => field; set => SetPropertyValue(nameof(City), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001802"), SpoDataSubject]
public partial class SeCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoGdpr(Purpose = "se.contact", Retention = "P5Y", LegalBasis = SpoLegalBasis.Contract)] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
    [SpoField(3), SpoPrivacy] public string InternalRisk { get => field; set => SetPropertyValue(nameof(InternalRisk), ref field, value); } = "";
    [SpoField(4), SpoGdpr(ExportExclude = true)] public string ExcludedPersonal { get => field; set => SetPropertyValue(nameof(ExcludedPersonal), ref field, value); } = "";
    [SpoField(5), SpoExportExclude] public string ExcludedPlain { get => field; set => SetPropertyValue(nameof(ExcludedPlain), ref field, value); } = "";
    [SpoField(6), SpoGdpr(Purpose = "se.tax", Retention = "P10Y", LegalBasis = SpoLegalBasis.LegalObligation, Retain = true)] public string TaxId { get => field; set => SetPropertyValue(nameof(TaxId), ref field, value); } = "";
    [SpoField(7), SpoAssociation("SeAddress-Customers")] public partial SeAddress? Address { get; set; }
    [SpoAssociation("SeCustomer-Tags")] public SpoCollection<SeTag> Tags => GetCollection<SeTag>(nameof(Tags));
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001803")]
public partial class SeInvoice : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SeCustomer-Invoices")] public partial SeCustomer? Customer { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "se.billing", Retention = "P10Y", LegalBasis = SpoLegalBasis.LegalObligation, Retain = true)] public string CustomerName { get => field; set => SetPropertyValue(nameof(CustomerName), ref field, value); } = "";
    [SpoField(3), SpoGdpr(Purpose = "se.shipping", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract)] public string? DeliveryNote { get => field; set => SetPropertyValue(nameof(DeliveryNote), ref field, value); }
    [SpoField(4)] public string InvoiceNumber { get => field; set => SetPropertyValue(nameof(InvoiceNumber), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001804")]
public partial class SeInvoiceLine : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SeInvoice-Lines")] public partial SeInvoice? Invoice { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "se.shipping", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract)] public string? RecipientNote { get => field; set => SetPropertyValue(nameof(RecipientNote), ref field, value); }
    [SpoField(3), SpoPrecision(18, 2)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001805")]
public partial class SeTag : SPOBaseObject
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    [SpoAssociation("SeCustomer-Tags")] public SpoCollection<SeCustomer> Customers => GetCollection<SeCustomer>(nameof(Customers));
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001806")]
public partial class SeApproval : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SeCustomer-Approvals")] public partial SeCustomer? Approver { get; set; }
    [SpoField(2)] public string Summary { get => field; set => SetPropertyValue(nameof(Summary), ref field, value); } = "";
}

public sealed class SeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        SeAddress.SpoMetadata,
        SeCustomer.SpoMetadata,
        SeInvoice.SpoMetadata,
        SeInvoiceLine.SpoMetadata,
        SeTag.SpoMetadata,
        SeApproval.SpoMetadata,
    ];
}
