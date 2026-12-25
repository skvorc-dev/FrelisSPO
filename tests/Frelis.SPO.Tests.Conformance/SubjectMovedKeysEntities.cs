using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000002001"), SpoDataSubject]
public partial class SmPerson : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A row of a person: values of theirs (one a user may not read, one delayed), a retained and a confidential one, and files of each kind.</summary>
[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000002002")]
public partial class SmCase : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SmPerson-Cases")] public partial SmPerson? Person { get; set; }

    [SpoField(2), SpoGdpr] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }

    [SpoField(3), SpoGdpr] public string? Hidden { get => GetPropertyValue(nameof(Hidden), ref field); set => SetPropertyValue(nameof(Hidden), ref field, value); }

    [SpoField(4), SpoDelayed, SpoGdpr] public partial string? Memo { get; set; }

    [SpoField(5), SpoGdpr(Retain = true)] public string? Kept { get => field; set => SetPropertyValue(nameof(Kept), ref field, value); }

    [SpoField(6), SpoPrivacy] public string? Internal { get => field; set => SetPropertyValue(nameof(Internal), ref field, value); }

    [SpoField(7), SpoAssociation("SmCase-Scan"), SpoGdpr] public partial SpoFile? Scan { get; set; }

    [SpoField(8), SpoAssociation("SmCase-Contract"), SpoPrivacy] public partial SpoFile? Contract { get; set; }
}

/// <summary>A row whose person is found through its case.</summary>
[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000002003")]
public partial class SmDetail : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SmCase-Details")] public partial SmCase? Case { get; set; }

    [SpoField(2), SpoGdpr] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }

    [SpoField(3), SpoAssociation("SmDetail-Photo"), SpoGdpr] public partial SpoFile? Photo { get; set; }
}

public sealed class SmModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SmPerson.SpoMetadata, SmCase.SpoMetadata, SmDetail.SpoMetadata];
}
