using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001901"), SpoDataSubject]
public partial class MhCustomer : SPOBaseObject
{
    [SpoField(1)] public partial string Name { get; set; } = "";
    [SpoField(2), SpoGdpr(Purpose = "mh.contact", Retention = "P5Y", LegalBasis = SpoLegalBasis.Contract)] public partial string Email { get; set; } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001902")]
public partial class MhOrder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("MhCustomer-Orders")] public partial MhCustomer? Customer { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "mh.order", Retention = "P5Y", LegalBasis = SpoLegalBasis.Contract)] public partial string? OrderNote { get; set; }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001903")]
public partial class MhShipment : SPOBaseObject
{
    [SpoField(1), SpoAssociation("MhOrder-Shipments")] public partial MhOrder? Order { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "mh.shipping", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract)] public partial string? DeliveryAddress { get; set; }
    [SpoField(3), SpoGdpr(Purpose = "mh.billing", Retention = "P10Y", LegalBasis = SpoLegalBasis.LegalObligation, Retain = true)] public partial string? RetainedRef { get; set; }
    [SpoField(4), SpoGdpr(ExportExclude = true)] public partial string? HiddenSecret { get; set; }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001904")]
public partial class MhPackage : SPOBaseObject
{
    [SpoField(1), SpoAssociation("MhShipment-Packages")] public partial MhShipment? Shipment { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "mh.shipping", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract)] public partial string? RecipientLabel { get; set; }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001905")]
public partial class MhCycleA : SPOBaseObject
{
    [SpoField(1), SpoAssociation("MhCycleB-As")] public partial MhCycleB? Next { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "mh.cycle", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract)] public partial string? Secret { get; set; }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001906")]
public partial class MhCycleB : SPOBaseObject
{
    [SpoField(1), SpoAssociation("MhCycleA-Bs")] public partial MhCycleA? Back { get; set; }
    [SpoField(2), SpoAssociation("MhCustomer-CycleBs")] public partial MhCustomer? Customer { get; set; }
}

public sealed class MhModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        MhCustomer.SpoMetadata,
        MhOrder.SpoMetadata,
        MhShipment.SpoMetadata,
        MhPackage.SpoMetadata,
        MhCycleA.SpoMetadata,
        MhCycleB.SpoMetadata,
    ];
}
