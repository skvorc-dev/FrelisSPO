using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.Files;

/// <summary>The two built-in file classes of a model that uses file storage (D-90, card P1.F5d.1a), with the model's switches applied.</summary>
internal sealed class FilesModule : ISpoModule
{
    /// <summary>The module's migration stream. The application scaffolds its migrations, as for the security module (owner 2026-12-04, amends D-90 and D-68).</summary>
    internal const string StreamName = "frankenspo.files";

    private readonly EntityMetadata[] entities;

    /// <param name="settings">The switches of <c>UseFileStorage</c>.</param>
    /// <param name="softDelete">The model-wide soft-delete switch.</param>
    /// <param name="uploads">Whether the model serves remote clients, whose uploads wait in two tables (card P1.F5d.10).</param>
    /// <param name="companyOwned">Whether the file and content tables are company-owned: a company-owned class owns files in a model with company mode (card P1.F5d.12).</param>
    public FilesModule(SpoFileStorageBuilder settings, bool softDelete, bool uploads = false, bool companyOwned = false)
    {
        Storage = settings.Build();
        CompanyOwned = companyOwned;
        entities =
        [
            Configured(SpoFile.SpoMetadata, settings.FileSoftDelete, settings.FileVersioning, softDelete, companyOwned),
            Configured(SpoImage.SpoMetadata, settings.ImageSoftDelete, settings.ImageVersioning, softDelete, companyOwned),
        ];
        // Card P1.F5d.4: the content tables only where a store keeps content in the database.
        if (Storage.Stores?.HasDatabase == true)
            entities = [.. entities, Pieces(SpoFileContent.SpoMetadata, companyOwned), Pieces(SpoImageContent.SpoMetadata, companyOwned)];
        if (uploads && Storage.Stores is not null)
            entities = [.. entities, SpoFileUpload.SpoMetadata.Configured(SpoFileUpload.SpoMetadata.BaseObject,
                [.. SpoFileUpload.SpoMetadata.Indexes, new IndexMetadata([UploadUserNumber])], typeColumn: false), Pieces(SpoFileUploadPiece.SpoMetadata)];
    }

    /// <summary>Whether the file and content tables are company-owned (card P1.F5d.12); so then is every class an application derives from a file class.</summary>
    public bool CompanyOwned { get; }

    /// <summary>What the model does with content.</summary>
    public FileStorage Storage { get; }

    public string Stream => StreamName;

    public IEnumerable<EntityMetadata> Entities => entities;

    /// <summary>The content class of each file root, in the order of the content classes.</summary>
    public static (EntityId File, EntityId Content)[] ContentClasses =>
        [(SpoFile.SpoMetadata.Id, SpoFileContent.SpoMetadata.Id), (SpoImage.SpoMetadata.Id, SpoImageContent.SpoMetadata.Id)];

    /// <summary>Whether the rows of the class are written and read by the ORM itself: content in the database and uploads that are not saved yet.</summary>
    public static bool IsInternal(EntityId entity) =>
        entity == SpoFileContent.SpoMetadata.Id || entity == SpoImageContent.SpoMetadata.Id
        || entity == SpoFileUpload.SpoMetadata.Id || entity == SpoFileUploadPiece.SpoMetadata.Id;

    // A piece is found by its file and its place, and there is one of each.
    private static EntityMetadata Pieces(EntityMetadata content, bool companyOwned = false) =>
        content.Configured(content.BaseObject, [.. content.Indexes, new IndexMetadata([ContentFileNumber, ContentSeqNumber], isUnique: true)], typeColumn: false, companyOwned);

    private const int UploadUserNumber = 1;

    internal const int ContentFileNumber = 1;
    internal const int ContentSeqNumber = 2;
    internal const int ContentDataNumber = 3;

    // A switch that was not set stays null, so the class takes the model's, and the default is on.
    private static EntityMetadata Configured(EntityMetadata root, bool? softDelete, bool? versioning, bool modelSoftDelete, bool companyOwned)
    {
        // One owner per file (D-90): among live rows where deleted rows stay in the table, among all rows where they do not.
        var live = softDelete ?? modelSoftDelete;
        var owner = new IndexMetadata([OwnerTypeNumber, OwnerIdNumber, OwnerFieldNumber], isUnique: true,
            condition: live ? SpoIndexCondition.NotDeleted : SpoIndexCondition.None);
        var locator = new IndexMetadata([ContentIdNumber]);
        return root.Configured(new SpoBaseObjectSettings(softDelete, versioning), [.. root.Indexes, owner, locator], typeColumn: true, companyOwned);
    }

    internal const string ProtectedNameColumn = "spo_protected_name";
    internal const string ContentIdColumn = "spo_content_id";
    internal const string DetectedTypeColumn = "spo_detected_type";

    internal const int FileNameNumber = 1;
    internal const int OwnerTypeNumber = 6;
    internal const int OwnerIdNumber = 7;
    internal const int OwnerFieldNumber = 8;
    internal const int ProtectedNameNumber = 12;
    internal const int ContentIdNumber = 13;
    internal const int DetectedTypeNumber = 14;
}
