using System.ComponentModel;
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
    [SpoField(1), SpoMaxLength(255)] public string FileName { get => field; set => SetPropertyValue(nameof(FileName), ref field, value); } = null!;

    /// <summary>The media type of the content.</summary>
    [SpoField(2), SpoMaxLength(127)] public string MimeType { get => field; set => SetPropertyValue(nameof(MimeType), ref field, value); } = null!;

    /// <summary>The length of the content in bytes; set by FrankenSPO.</summary>
    [SpoField(3)] public long Size { get => field; protected set => SetPropertyValue(nameof(Size), ref field, value); }

    /// <summary>The SHA-256 of the content, 32 bytes; set by FrankenSPO.</summary>
    [SpoField(4)] public byte[] Sha256 { get => field; protected set => SetPropertyValue(nameof(Sha256), ref field, value); } = null!;

    /// <summary>The name of the store that held the content when it was written; set by FrankenSPO.</summary>
    [SpoField(5), SpoMaxLength(64)] public string Store { get => field; protected set => SetPropertyValue(nameof(Store), ref field, value); } = null!;

    /// <summary>The entity id of the root class of the owner; set by FrankenSPO.</summary>
    [SpoField(6)] public Guid OwnerType { get => field; protected set => SetPropertyValue(nameof(OwnerType), ref field, value); }

    /// <summary>The owner's key as stored text; set by FrankenSPO.</summary>
    [SpoField(7), SpoMaxLength(450)] public string OwnerId { get => field; protected set => SetPropertyValue(nameof(OwnerId), ref field, value); } = null!;

    /// <summary>The field number of the owning property; set by FrankenSPO.</summary>
    [SpoField(8)] public int OwnerField { get => field; protected set => SetPropertyValue(nameof(OwnerField), ref field, value); }

    /// <summary>The authenticated name stored by the framework. This property is reserved for generated persistence code.</summary>
    [SpoField(12), SpoColumn("spo_protected_name"), SpoAuditExclude, SpoExportExclude, EditorBrowsable(EditorBrowsableState.Never)]
    protected byte[]? ProtectedName { get => field; set => SetPropertyValue(nameof(ProtectedName), ref field, value); }

    /// <summary>The opaque content locator stored by the framework. This property is reserved for generated persistence code.</summary>
    [SpoField(13), SpoColumn("spo_content_id"), SpoAuditExclude, SpoExportExclude, EditorBrowsable(EditorBrowsableState.Never)]
    protected Guid? ContentId { get => field; set => SetPropertyValue(nameof(ContentId), ref field, value); }

    /// <summary>The type the content's bytes were detected as at intake; set by FrankenSPO. This property is reserved for generated persistence code.</summary>
    /// <remarks>
    /// <see cref="MimeType"/> may later be edited only within this type's family (card P1.AUD.F10b). A row from before the column has none,
    /// and then <see cref="MimeType"/> may only be set to <c>application/octet-stream</c>.
    /// </remarks>
    [SpoField(14), SpoMaxLength(127), SpoColumn("spo_detected_type"), SpoAuditExclude, SpoExportExclude, EditorBrowsable(EditorBrowsableState.Never)]
    protected string? DetectedType { get => field; set => SetPropertyValue(nameof(DetectedType), ref field, value); }

    internal string? StoredDetectedType => DetectedType;

    internal Guid StoredContentId => ContentId ?? Id;

    internal string? SuppliedFileProtectionField =>
        ContentId != SpoLocatorStamp ? nameof(ContentId) : ProtectedName is not null ? nameof(ProtectedName) : null;

    // The locator FrankenSPO gave this attempt's copy of the content in a store outside the database (card P1.CR.13); a commit accepts it and no other.
    internal Guid? SpoLocatorStamp { get; private set; }

    // The stamp is set first so a notification raised by the setter already sees an accepted value. A failure before the locator is stored (a
    // PropertyChanging handler) gives the previous stamp back, so the attempt can be repeated; one after it keeps the new stamp (card P1.CR.19).
    internal void SpoSetLocator(Guid locator)
    {
        var previous = SpoLocatorStamp;
        SpoLocatorStamp = locator;
        try
        {
            ContentId = locator;
        }
        catch when (ContentId != locator)
        {
            SpoLocatorStamp = previous;
            throw;
        }
    }

    // A retry that places the content in the database: the locator an earlier attempt gave is dropped, for the content is read under the file's id.
    internal void SpoClearLocator()
    {
        if (SpoLocatorStamp is null)
            return;
        var previous = SpoLocatorStamp;
        SpoLocatorStamp = null;
        try
        {
            ContentId = null;
        }
        catch when (ContentId is not null)
        {
            SpoLocatorStamp = previous;
            throw;
        }
    }

    // What FrankenSPO itself put on a row that is not saved yet: a commit accepts these values and no other (card P1.F5d.1b).
    internal (Guid Type, string Id, int Field)? SpoOwnerStamp { get; private set; }

    internal (long Size, byte[] Sha256, string Store, string? Detected)? SpoContentStamp { get; private set; }

    // The system write of the owner columns.
    internal void SpoSetOwner(Guid type, string id, int field)
    {
        SpoOwnerStamp = (type, id, field);
        (OwnerType, OwnerId, OwnerField) = (type, id, field);
    }

    // The system write of what describes the content; content itself comes with card P1.F5d.2.
    internal void SpoSetContent(long size, byte[] sha256, string store, string? detected = null)
    {
        // The stamp is set first so a notification raised by a setter already sees an accepted value. When a setter fails (a PropertyChanging
        // handler), the stamp follows what was really assigned, so the attempt can be repeated instead of failing as a changed system field.
        SpoContentStamp = (size, sha256, store, detected);
        try
        {
            (Size, Sha256, Store, DetectedType) = (size, sha256, store, detected);
        }
        catch
        {
            SpoContentStamp = (Size, Sha256, Store, DetectedType);
            throw;
        }
    }
}
