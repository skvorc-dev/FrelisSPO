using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001901"), SpoDataSubject]
public partial class MhCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoGdpr(Purpose = "mh.contact", Retention = "P5Y", LegalBasis = SpoLegalBasis.Contract)] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001902")]
public partial class MhOrder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("MhCustomer-Orders")] public partial MhCustomer? Customer { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "mh.order", Retention = "P5Y", LegalBasis = SpoLegalBasis.Contract)] public string? OrderNote { get => field; set => SetPropertyValue(nameof(OrderNote), ref field, value); }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001903")]
public partial class MhShipment : SPOBaseObject
{
    [SpoField(1), SpoAssociation("MhOrder-Shipments")] public partial MhOrder? Order { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "mh.shipping", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract)] public string? DeliveryAddress { get => field; set => SetPropertyValue(nameof(DeliveryAddress), ref field, value); }
    [SpoField(3), SpoGdpr(Purpose = "mh.billing", Retention = "P10Y", LegalBasis = SpoLegalBasis.LegalObligation, Retain = true)] public string? RetainedRef { get => field; set => SetPropertyValue(nameof(RetainedRef), ref field, value); }
    [SpoField(4), SpoGdpr(ExportExclude = true)] public string? HiddenSecret { get => field; set => SetPropertyValue(nameof(HiddenSecret), ref field, value); }
    [SpoField(5)] public string? TrackingNote { get => field; set => SetPropertyValue(nameof(TrackingNote), ref field, value); }
    [SpoField(6), SpoAssociation("MhShipment-Label"), SpoGdpr(SubjectVia = nameof(Order))]
    public partial SpoFile? Label { get; set; }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001904")]
public partial class MhPackage : SPOBaseObject
{
    [SpoField(1), SpoAssociation("MhShipment-Packages")] public partial MhShipment? Shipment { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "mh.shipping", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract)] public string? RecipientLabel { get => field; set => SetPropertyValue(nameof(RecipientLabel), ref field, value); }
    [SpoField(3), SpoAssociation("MhPackage-Document"), SpoGdpr(SubjectVia = nameof(Shipment))]
    public partial SpoFile? Document { get; set; }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001905")]
public partial class MhCycleA : SPOBaseObject
{
    [SpoField(1), SpoAssociation("MhCycleB-As")] public partial MhCycleB? Next { get; set; }
    [SpoField(2), SpoGdpr(Purpose = "mh.cycle", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract)] public string? Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001906")]
public partial class MhCycleB : SPOBaseObject
{
    [SpoField(1), SpoAssociation("MhCycleA-Bs")] public partial MhCycleA? Back { get; set; }
    [SpoField(2), SpoAssociation("MhCustomer-CycleBs")] public partial MhCustomer? Customer { get; set; }
}

[SpoEntity("132264f0-846b-4d09-8f98-018b2a1ab172")]
public partial class MhLiteShipment : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("MhLiteShipment-Person")] public partial MhCustomer? Person { get; set; }
    [SpoField(2), SpoAssociation("MhLiteShipment-Order")] public partial MhOrder? Order { get; set; }

    [SpoField(3), SpoGdpr(SubjectVia = nameof(Person))]
    public string? DirectNote { get => field; set => SetPropertyValue(nameof(DirectNote), ref field, value); }

    [SpoField(4), SpoGdpr(SubjectVia = nameof(Order))]
    public string? IndirectNote { get => field; set => SetPropertyValue(nameof(IndirectNote), ref field, value); }
}

public enum MhFileStore { Database }

public sealed class MhModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        MhCustomer.SpoMetadata,
        MhOrder.SpoMetadata,
        MhShipment.SpoMetadata,
        MhLiteShipment.SpoMetadata,
        MhPackage.SpoMetadata,
        MhCycleA.SpoMetadata,
        MhCycleB.SpoMetadata,
    ];
}
