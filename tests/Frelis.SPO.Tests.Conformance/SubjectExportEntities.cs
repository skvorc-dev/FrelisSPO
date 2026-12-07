using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001801")]
public partial class SeAddress : SPOBaseObject
{
    [SpoField(1)] public partial string Street { get; set; } = "";
    [SpoField(2)] public partial string City { get; set; } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001802"), SpoDataSubject]
public partial class SeCustomer : SPOBaseObject
{
    [SpoField(1)] public partial string Name { get; set; } = "";
    [SpoField(2), SpoGdpr(Purpose = "se.contact", Retention = "P5Y", LegalBasis = SpoLegalBasis.Contract)] public partial string Email { get; set; } = "";
    [SpoField(3), SpoPrivacy] public partial string InternalRisk { get; set; } = "";
    [SpoField(4), SpoGdpr(ExportExclude = true)] public partial string ExcludedPersonal { get; set; } = "";
    [SpoField(5), SpoExportExclude] public partial string ExcludedPlain { get; set; } = "";
    [SpoField(6), SpoGdpr(Purpose = "se.tax", Retention = "P10Y", LegalBasis = SpoLegalBasis.LegalObligation, Retain = true)] public partial string TaxId { get; set; } = "";
    [SpoField(7), SpoAssociation("SeAddress-Customers")] public partial SeAddress? Address { get; set; }
    [SpoAssociation("SeCustomer-Tags")] public SpoCollection<SeTag> Tags => GetCollection<SeTag>(nameof(Tags));
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001803")]
public partial class SeInvoice : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SeCustomer-Invoices")] public partial SeCustomer? Customer { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "se.billing", Retention = "P10Y", LegalBasis = SpoLegalBasis.LegalObligation, Retain = true)] public partial string CustomerName { get; set; } = "";
    [SpoField(3), SpoGdpr(Purpose = "se.shipping", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract)] public partial string? DeliveryNote { get; set; }
    [SpoField(4)] public partial string InvoiceNumber { get; set; } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001804")]
public partial class SeInvoiceLine : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SeInvoice-Lines")] public partial SeInvoice? Invoice { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "se.shipping", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract)] public partial string? RecipientNote { get; set; }
    [SpoField(3), SpoPrecision(18, 2)] public partial decimal Amount { get; set; }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001805")]
public partial class SeTag : SPOBaseObject
{
    [SpoField(1)] public partial string Label { get; set; } = "";
    [SpoAssociation("SeCustomer-Tags")] public SpoCollection<SeCustomer> Customers => GetCollection<SeCustomer>(nameof(Customers));
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001806")]
public partial class SeApproval : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SeCustomer-Approvals")] public partial SeCustomer? Approver { get; set; }
    [SpoField(2)] public partial string Summary { get; set; } = "";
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
