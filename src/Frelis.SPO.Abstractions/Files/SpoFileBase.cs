using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Files;

/// <summary>The fields every file and image row has (D-90, card P1.F5d.1a). It has no table of its own; <see cref="SpoFile"/> and <see cref="SpoImage"/> are the two tables.</summary>
/// <remarks>
/// <para>Experimental (D-64). The classes join a model only through <c>SpoModelBuilder.UseFileStorage</c>.</para>
/// <para>
/// <see cref="FileName"/> and <see cref="MimeType"/> belong to the application. Every other field is set by FrankenSPO: its setter is
/// protected, and a commit refuses a value the application gave it (<c>SPO1083</c>). A reference to a file is owned: one owner per file,
/// replaced, deleted, restored and purged with it (card P1.F5d.1b). A file is created from a stream with
/// <see cref="CreateFromStreamAsync{TFile}(Abstractions.ObjectSpace.ISpoObjectSpace, Stream, string, CancellationToken)"/>; the commit stores the content.
/// </para>
/// </remarks>
[SpoBaseClass]
public abstract partial class SpoFileBase : SPOBaseObject
{
    /// <summary>The name the file is shown and downloaded with; never part of SQL text or of a path.</summary>
    [SpoField(1), SpoMaxLength(255)] public partial string FileName { get; set; }

    /// <summary>The media type of the content.</summary>
    [SpoField(2), SpoMaxLength(127)] public partial string MimeType { get; set; }

    /// <summary>The length of the content in bytes; set by FrankenSPO.</summary>
    [SpoField(3)] public partial long Size { get; protected set; }

    /// <summary>The SHA-256 of the content, 32 bytes; set by FrankenSPO.</summary>
    [SpoField(4)] public partial byte[] Sha256 { get; protected set; }

    /// <summary>The name of the store that held the content when it was written; set by FrankenSPO.</summary>
    [SpoField(5), SpoMaxLength(64)] public partial string Store { get; protected set; }

    /// <summary>The entity id of the root class of the owner; set by FrankenSPO.</summary>
    [SpoField(6)] public partial Guid OwnerType { get; protected set; }

    /// <summary>The owner's key as stored text; set by FrankenSPO.</summary>
    [SpoField(7), SpoMaxLength(450)] public partial string OwnerId { get; protected set; }

    /// <summary>The field number of the owning property; set by FrankenSPO.</summary>
    [SpoField(8)] public partial int OwnerField { get; protected set; }

    // What FrankenSPO itself put on a row that is not saved yet: a commit accepts these values and no other (card P1.F5d.1b).
    internal (Guid Type, string Id, int Field)? SpoOwnerStamp { get; private set; }

    internal (long Size, byte[] Sha256, string Store)? SpoContentStamp { get; private set; }

    // The system write of the owner columns.
    internal void SpoSetOwner(Guid type, string id, int field)
    {
        SpoOwnerStamp = (type, id, field);
        (OwnerType, OwnerId, OwnerField) = (type, id, field);
    }

    // The system write of what describes the content; content itself comes with card P1.F5d.2.
    internal void SpoSetContent(long size, byte[] sha256, string store)
    {
        SpoContentStamp = (size, sha256, store);
        (Size, Sha256, Store) = (size, sha256, store);
    }
}
