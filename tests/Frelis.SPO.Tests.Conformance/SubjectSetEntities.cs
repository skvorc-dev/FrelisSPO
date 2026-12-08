using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001701"), SpoDataSubject]
public partial class SsCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoGdpr(Purpose = "contact")] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
    [SpoField(3), SpoPrivacy] public string InternalScore { get => field; set => SetPropertyValue(nameof(InternalScore), ref field, value); } = "";
    [SpoField(4), SpoGdpr(ExportExclude = true)] public string HiddenNote { get => field; set => SetPropertyValue(nameof(HiddenNote), ref field, value); } = "";
    [SpoField(5), SpoGdpr(Purpose = "tax", Retain = true)] public string TaxId { get => field; set => SetPropertyValue(nameof(TaxId), ref field, value); } = "";
    [SpoField(6)] public string DeniedField { get => GetPropertyValue(nameof(DeniedField), ref field); set => SetPropertyValue(nameof(DeniedField), ref field, value); } = "";
    [SpoAssociation("SsCustomer-Tags")] public SpoCollection<SsTag> Tags => GetCollection<SsTag>(nameof(Tags));
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001702")]
public partial class SsInvoice : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsCustomer-Invoices")] public partial SsCustomer? Customer { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "billing", Retain = true)] public string CustomerName { get => field; set => SetPropertyValue(nameof(CustomerName), ref field, value); } = "";
    [SpoField(3), SpoGdpr(Purpose = "shipping")] public string? DeliveryNote { get => field; set => SetPropertyValue(nameof(DeliveryNote), ref field, value); }
    [SpoField(4)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001703")]
public partial class SsInvoiceLine : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsInvoice-Lines")] public partial SsInvoice? Invoice { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "shipping")] public string? RecipientNote { get => field; set => SetPropertyValue(nameof(RecipientNote), ref field, value); }
    [SpoField(3), SpoPrecision(18, 2)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001704")]
public partial class SsLineNote : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsInvoiceLine-Notes")] public partial SsInvoiceLine? Line { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "shipping")] public string Comment { get => field; set => SetPropertyValue(nameof(Comment), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001705")]
public partial class SsTag : SPOBaseObject
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    [SpoAssociation("SsCustomer-Tags")] public SpoCollection<SsCustomer> Customers => GetCollection<SsCustomer>(nameof(Customers));
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001706")]
public partial class SsApproval : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsCustomer-Approvals")] public partial SsCustomer? Approver { get; set; }
    [SpoField(2)] public string Summary { get => field; set => SetPropertyValue(nameof(Summary), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001707"), SpoDataSubject]
public partial class SsPerson : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001708"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class SsVipPerson : SsPerson
{
    [SpoField(2)] public string Tier { get => field; set => SetPropertyValue(nameof(Tier), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001709")]
public partial class SsPersonNote : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsPerson-Notes")] public partial SsPerson? Person { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "contact")] public string Detail { get => field; set => SetPropertyValue(nameof(Detail), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-00000000170a"), SpoDataSubject]
public partial class SsCompanyCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoGdpr(Purpose = "contact")] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-00000000170b"), SpoCompanyOwned]
public partial class SsCompanyOrder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsCompanyCustomer-Orders")] public partial SsCompanyCustomer? Customer { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "shipping")] public string ShippingAddress { get => field; set => SetPropertyValue(nameof(ShippingAddress), ref field, value); } = "";
}

#pragma warning disable SPO0130 // Deliberate string-key data subject test fixture.
[SpoEntity("019ab5e2-7c00-7d1e-9f00-00000000170c"), SpoDataSubject]
public partial class SsCodeSubject : SPOLiteObject<string>
#pragma warning restore SPO0130
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoGdpr] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
}
#pragma warning restore SPO0130

[SpoEntity("019ab5e2-7c00-7d1e-9f00-00000000170d")]
public partial class SsCodeNote : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SsCodeSubject-Notes")] public partial SsCodeSubject? Subject { get; set; }
    [SpoField(2), SpoGdpr] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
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
