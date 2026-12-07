using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>Kind of a cell captured in a <see cref="SubjectSet"/> (card P1.F17.3a).</summary>
internal enum SetCellKind
{
    Plain = 0,
    Personal = 1,
    Retained = 2,
    Reference = 3,
}

/// <summary>One stored cell of a row in a <see cref="SubjectSet"/>.</summary>
/// <param name="Property">The property metadata.</param>
/// <param name="Kind">Whether the cell is plain, personal, retained, or a reference.</param>
/// <param name="Value">The plain or decrypted value, or null when stored as NULL or erased.</param>
/// <param name="IsErased">True when the value was protected under a destroyed key.</param>
/// <param name="ReferenceTarget">For <see cref="SetCellKind.Reference"/>, the target entity of the reference.</param>
internal sealed record SetCell(
    PropertyMetadata Property,
    SetCellKind Kind,
    object? Value,
    bool IsErased,
    EntityInfo? ReferenceTarget = null);

/// <summary>One row belonging to a data subject's set: either the subject's own row or a related row holding personal fields.</summary>
internal sealed record SetRow(
    EntityInfo Entity,
    EntityInfo Root,
    SpoKeyValue Key,
    bool IsSubject,
    IReadOnlyList<string> Paths,
    IReadOnlyList<SetCell> Cells);

/// <summary>One many-to-many link row connecting a row in the subject's set to another row (represented as a reference only).</summary>
internal sealed record SetLink(
    string AssociationName,
    EntityInfo FirstEntity,
    SpoKeyValue FirstKey,
    EntityInfo SecondEntity,
    SpoKeyValue SecondKey);

/// <summary>One incoming reference row pointing at the data subject outside any personal-data path (key, type, and reference name only).</summary>
internal sealed record SetReference(
    EntityInfo Entity,
    SpoKeyValue Key,
    string Via);

/// <summary>Placeholder reference for a file owned by a data subject (populated once file storage F5d lands).</summary>
internal sealed record OwnedFileReference(string Id, string? Name, long? Length);

/// <summary>
/// The complete snapshot-consistent set of rows, links, references, and owner-key records for one data subject (card P1.F17.3a).
/// </summary>
internal sealed record SubjectSet(
    EntityInfo Subject,
    EntityInfo SubjectRoot,
    SpoKeyValue Key,
    SetRow OwnRow,
    IReadOnlyList<SetRow> RelatedRows,
    IReadOnlyList<SetLink> Links,
    IReadOnlyList<SetReference> References,
    IReadOnlyList<OwnedFileReference> Files,
    IReadOnlyList<KeyRecord> OwnerKeys);
