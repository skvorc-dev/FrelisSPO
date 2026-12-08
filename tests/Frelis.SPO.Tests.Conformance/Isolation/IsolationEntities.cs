using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance.Isolation;

/// <summary>A company-owned document with soft delete, a sequential number, a parent and tags.</summary>
[SpoCompanyOwned]
[SpoSoftDelete]
[SpoEntity("4d9b2e61-8c3a-4f75-a1e0-6b2d8f4c3a01")]
public partial class IxDoc : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(4), SpoAssociation("IxDoc-Parent")] public partial IxDoc? Parent { get; set; }

    [SpoAssociation("IxDoc-Parent")] public partial SpoCollection<IxDoc> Children { get; }
    [SpoAssociation("IxDoc-Tags")] public partial SpoCollection<IxTag> Tags { get; }
    [SpoAssociation("IxNote-Doc")] public partial SpoCollection<IxNote> Notes { get; }
}

/// <summary>A company-owned note with a Guid key, which FrankenSPO fills (a version-7 Guid, D-110 and the owner's rule).</summary>
[SpoCompanyOwned]
[SpoEntity("4d9b2e61-8c3a-4f75-a1e0-6b2d8f4c3a03")]
public partial class IxNote : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2), SpoAssociation("IxNote-Doc")] public partial IxDoc? Doc { get; set; }

    /// <summary>A big text that is loaded when it is read (card P1.F5e.1): its load must stay in the cell like any read.</summary>
    [SpoField(3), SpoDelayed] public partial string? Body { get; set; }
}

/// <summary>A company-owned tag with a text key, linked to documents many-to-many.</summary>
[SpoCompanyOwned]
[SpoEntity("4d9b2e61-8c3a-4f75-a1e0-6b2d8f4c3a02")]
[SpoMaxLength(40)]
public partial class IxTag : SPOLiteObject<string>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("IxDoc-Tags")] public partial SpoCollection<IxDoc> Docs { get; }
}

public sealed class IsolationModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [IxDoc.SpoMetadata, IxTag.SpoMetadata, IxNote.SpoMetadata];
}
