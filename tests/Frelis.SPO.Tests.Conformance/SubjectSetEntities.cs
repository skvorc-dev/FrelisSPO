using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001701"), SpoDataSubject]
public partial class SsCustomer : SPOBaseObject
{
    [SpoField(1)] public partial string Name { get; set; } = "";
    [SpoField(2), SpoGdpr(Purpose = "contact")] public partial string Email { get; set; } = "";
    [SpoField(3), SpoPrivacy] public partial string InternalScore { get; set; } = "";
    [SpoField(4), SpoGdpr(ExportExclude = true)] public partial string HiddenNote { get; set; } = "";
    [SpoField(5), SpoGdpr(Purpose = "tax", Retain = true)] public partial string TaxId { get; set; } = "";
    [SpoField(6)] public partial string DeniedField { get; set; } = "";
    [SpoAssociation("SsCustomer-Tags")] public SpoCollection<SsTag> Tags => GetCollection<SsTag>(nameof(Tags));
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001702")]
public partial class SsInvoice : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsCustomer-Invoices")] public partial SsCustomer? Customer { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "billing", Retain = true)] public partial string CustomerName { get; set; } = "";
    [SpoField(3), SpoGdpr(Purpose = "shipping")] public partial string? DeliveryNote { get; set; }
    [SpoField(4)] public partial string Number { get; set; } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001703")]
public partial class SsInvoiceLine : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsInvoice-Lines")] public partial SsInvoice? Invoice { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "shipping")] public partial string? RecipientNote { get; set; }
    [SpoField(3), SpoPrecision(18, 2)] public partial decimal Amount { get; set; }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001704")]
public partial class SsLineNote : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsInvoiceLine-Notes")] public partial SsInvoiceLine? Line { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "shipping")] public partial string Comment { get; set; } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001705")]
public partial class SsTag : SPOBaseObject
{
    [SpoField(1)] public partial string Label { get; set; } = "";
    [SpoAssociation("SsCustomer-Tags")] public SpoCollection<SsCustomer> Customers => GetCollection<SsCustomer>(nameof(Customers));
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001706")]
public partial class SsApproval : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsCustomer-Approvals")] public partial SsCustomer? Approver { get; set; }
    [SpoField(2)] public partial string Summary { get; set; } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001707"), SpoDataSubject]
public partial class SsPerson : SPOBaseObject
{
    [SpoField(1)] public partial string Name { get; set; } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001708"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class SsVipPerson : SsPerson
{
    [SpoField(2)] public partial string Tier { get; set; } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001709")]
public partial class SsPersonNote : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsPerson-Notes")] public partial SsPerson? Person { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "contact")] public partial string Detail { get; set; } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-00000000170a"), SpoDataSubject]
public partial class SsCompanyCustomer : SPOBaseObject
{
    [SpoField(1)] public partial string Name { get; set; } = "";
    [SpoField(2), SpoGdpr(Purpose = "contact")] public partial string Email { get; set; } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-00000000170b"), SpoCompanyOwned]
public partial class SsCompanyOrder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsCompanyCustomer-Orders")] public partial SsCompanyCustomer? Customer { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "shipping")] public partial string ShippingAddress { get; set; } = "";
}

#pragma warning disable SPO0130 // Deliberate string-key data subject test fixture.
[SpoEntity("019ab5e2-7c00-7d1e-9f00-00000000170c"), SpoDataSubject]
public partial class SsCodeSubject : SPOLiteObject<string>
#pragma warning restore SPO0130
{
    [SpoField(1)] public partial string Name { get; set; } = "";
    [SpoField(2), SpoGdpr] public partial string Email { get; set; } = "";
}
#pragma warning restore SPO0130

[SpoEntity("019ab5e2-7c00-7d1e-9f00-00000000170d")]
public partial class SsCodeNote : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsCodeSubject-Notes")] public partial SsCodeSubject? Subject { get; set; }
    [SpoField(2), SpoGdpr] public partial string Note { get; set; } = "";
}

public sealed class SsMainModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        SsCustomer.SpoMetadata,
        SsInvoice.SpoMetadata,
        SsInvoiceLine.SpoMetadata,
        SsLineNote.SpoMetadata,
        SsTag.SpoMetadata,
        SsApproval.SpoMetadata,
    ];
}

public sealed class SsHierarchyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        SsPerson.SpoMetadata,
        SsVipPerson.SpoMetadata,
        SsPersonNote.SpoMetadata,
    ];
}

public sealed class SsCompanyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        SsCompanyCustomer.SpoMetadata,
        SsCompanyOrder.SpoMetadata,
    ];
}

public sealed class SsStringKeyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        SsCodeSubject.SpoMetadata,
        SsCodeNote.SpoMetadata,
    ];
}
