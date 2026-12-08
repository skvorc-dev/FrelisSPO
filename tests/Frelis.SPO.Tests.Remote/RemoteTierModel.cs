using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Remote;

/// <summary>The row of the barrier test (card P1.F26.12b): a commit inserts one, and <c>outcome</c> must agree with the database about it.</summary>
[SpoEntity("01ab0c12-5e30-7a41-9b62-3c4d5e6f7a01")]
public partial class RbItem : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(60)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>The class of the barrier model.</summary>
public sealed class RemoteBarrierModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RbItem.SpoMetadata];
}

/// <summary>
/// The owner of the allowlist cascades (card P1.F26.12b): soft delete, owned pages and files (<c>[SpoAggregated]</c>, files the base of a hierarchy with
/// images below), tags many-to-many, and a reference to a class a test may leave unexposed.
/// </summary>
[SpoEntity("01ab0c12-5e30-7a41-9b62-3c4d5e6f7a10")]
public partial class RcFolder : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(60)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("RcFolder-Secret")] public partial RcSecret? Secret { get; set; }

    [SpoAssociation("RcFolder-Pages"), SpoAggregated] public partial SpoCollection<RcPage> Pages { get; }

    [SpoAssociation("RcFolder-Files"), SpoAggregated] public partial SpoCollection<RcFile> Files { get; }

    [SpoAssociation("RcFolder-Tags")] public partial SpoCollection<RcTag> Tags { get; }
}

[SpoEntity("01ab0c12-5e30-7a41-9b62-3c4d5e6f7a11")]
public partial class RcPage : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(60)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2), SpoAssociation("RcFolder-Pages")] public partial RcFolder? Folder { get; set; }
}

[SpoEntity("01ab0c12-5e30-7a41-9b62-3c4d5e6f7a12")]
public partial class RcFile : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(60)] public string Path { get => field; set => SetPropertyValue(nameof(Path), ref field, value); } = "";
    [SpoField(2), SpoAssociation("RcFolder-Files")] public partial RcFolder? Folder { get; set; }
}

[SpoEntity("01ab0c12-5e30-7a41-9b62-3c4d5e6f7a13"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class RcImage : RcFile
{
    [SpoField(3)] public int Width { get => field; set => SetPropertyValue(nameof(Width), ref field, value); }
}

[SpoEntity("01ab0c12-5e30-7a41-9b62-3c4d5e6f7a14")]
public partial class RcTag : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(60)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("RcFolder-Tags")] public partial SpoCollection<RcFolder> Folders { get; }
}

[SpoEntity("01ab0c12-5e30-7a41-9b62-3c4d5e6f7a15")]
public partial class RcSecret : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(60)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";

    [SpoAssociation("RcFolder-Secret")] public partial SpoCollection<RcFolder> Folders { get; }
}

/// <summary>The classes of the cascade model.</summary>
public sealed class RemoteCascadeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [RcFolder.SpoMetadata, RcPage.SpoMetadata, RcFile.SpoMetadata, RcImage.SpoMetadata, RcTag.SpoMetadata, RcSecret.SpoMetadata];
}
