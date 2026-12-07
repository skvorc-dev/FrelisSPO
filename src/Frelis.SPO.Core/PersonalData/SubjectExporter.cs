using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>Internal immutable model of a subject export ready for JSON serialization (D-94, card P1.F17.3b).</summary>
internal sealed record SubjectExportContent(
    string SubjectType,
    string SubjectKey,
    DateTimeOffset ExportedAt,
    SubjectStateInfo State,
    IReadOnlyList<ExportRow> Rows,
    IReadOnlyList<ExportLink> Links,
    IReadOnlyList<ExportReference> References)
{
    public ExportReadHistory? ReadHistory { get; init; }
    public IReadOnlyList<ExportFile> Files { get; init; } = [];
}

internal sealed record ExportRow(
    string Type,
    string Key,
    string Role,
    IReadOnlyList<string> Paths,
    IReadOnlyList<ExportField> Fields);

internal sealed record ExportField(
    int Number,
    string Name,
    string Kind,
    object? Value,
    bool IsErased,
    ExportEntityRef? Ref,
    string? Purpose,
    string? LegalBasis,
    RetentionInfo? Retention);

internal sealed record ExportEntityRef(string Type, string Key);

internal sealed record ExportLink(string Association, ExportEntityRef First, ExportEntityRef Second);

internal sealed record ExportReference(string Type, string Key, string Via);

internal sealed record ExportFile(
    Guid Id,
    string Type,
    ExportEntityRef Owner,
    string Member,
    string Name,
    string MimeType,
    long Size,
    byte[] Sha256,
    int? Width,
    int? Height,
    bool Withheld,
    Func<bool, CancellationToken, ValueTask<Stream>>? OpenContent);

/// <summary>Transforms a snapshot <see cref="SubjectSet"/> into a deterministically ordered <see cref="SubjectExportContent"/> (card P1.F17.3b).</summary>
internal static class SubjectExporter
{
    public static SubjectExportContent Build(
        SubjectSet set,
        DateTimeOffset exportedAt,
        IRetentionSource retentionSource,
        ISubjectStateSource stateSource)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(retentionSource);
        ArgumentNullException.ThrowIfNull(stateSource);

        var state = stateSource.Resolve(set);
        var isErased = string.Equals(state.Value, "erased", StringComparison.Ordinal);

        var rows = new List<ExportRow>(1 + set.RelatedRows.Count);
        rows.Add(BuildRow(set.OwnRow, isErased, retentionSource));

        // Sort related rows by type CLR name ordinal, then key text ordinal.
        var sortedRelated = set.RelatedRows
            .OrderBy(static r => r.Entity.Metadata.ClrName, StringComparer.Ordinal)
            .ThenBy(static r => BoundData.RowKeyText(r.Key.ValueAt(0)!), StringComparer.Ordinal);

        foreach (var related in sortedRelated)
        {
            var exportRow = BuildRow(related, isErased, retentionSource);
            // For an erased subject, include a related row only when it still carries retained fields.
            if (isErased && exportRow.Fields.Count == 0)
                continue;
            rows.Add(exportRow);
        }

        var links = set.Links
            .Select(static l => new ExportLink(
                l.AssociationName,
                new ExportEntityRef(l.FirstEntity.Metadata.ClrName, BoundData.RowKeyText(l.FirstKey.ValueAt(0)!)),
                new ExportEntityRef(l.SecondEntity.Metadata.ClrName, BoundData.RowKeyText(l.SecondKey.ValueAt(0)!))))
            .OrderBy(static l => l.Association, StringComparer.Ordinal)
            .ThenBy(static l => l.First.Key, StringComparer.Ordinal)
            .ThenBy(static l => l.Second.Key, StringComparer.Ordinal)
            .ToArray();

        var references = set.References
            .Select(static r => new ExportReference(
                r.Entity.Metadata.ClrName,
                BoundData.RowKeyText(r.Key.ValueAt(0)!),
                r.Via))
            .OrderBy(static r => r.Type, StringComparer.Ordinal)
            .ThenBy(static r => r.Via, StringComparer.Ordinal)
            .ThenBy(static r => r.Key, StringComparer.Ordinal)
            .ToArray();

        return new SubjectExportContent(
            set.Subject.Metadata.ClrName,
            BoundData.RowKeyText(set.Key.ValueAt(0)!),
            exportedAt.ToUniversalTime(),
            state,
            rows,
            links,
            references);
    }

    public static SpoSubjectExport CreateHandle(SpoKeyValue key, SubjectExportContent content) =>
        new(
            content.SubjectType,
            key,
            content.ExportedAt,
            string.Equals(content.State.Value, "erased", StringComparison.Ordinal),
            content.Rows.Count,
            content.Links.Count,
            content.References.Count,
            (stream, ct) => SubjectExportJsonWriter.WriteAsync(stream, content, ct),
            stream => SubjectExportJsonWriter.Write(stream, content));

    private static ExportRow BuildRow(SetRow row, bool subjectIsErased, IRetentionSource retentionSource)
    {
        var fields = new List<ExportField>(row.Cells.Count);
        foreach (var cell in row.Cells.OrderBy(static c => c.Property.Number))
        {
            if (subjectIsErased)
            {
                // Erased subject exports state, retained fields, keys, and references only.
                var isKey = row.Entity.IsKeyColumn(row.Entity.FindColumnByNumber(cell.Property.Number));
                if (row.IsSubject)
                {
                    if (!isKey && cell.Kind is not (SetCellKind.Retained or SetCellKind.Reference))
                        continue;
                }
                else
                {
                    if (cell.Kind != SetCellKind.Retained)
                        continue;
                }
            }

            var kindText = cell.Kind switch
            {
                SetCellKind.Plain => "plain",
                SetCellKind.Personal => "personal",
                SetCellKind.Retained => "retained",
                SetCellKind.Reference => "reference",
                _ => throw new ArgumentOutOfRangeException(nameof(cell.Kind)),
            };

            ExportEntityRef? entityRef = null;
            object? value = cell.Value;
            if (cell.Kind == SetCellKind.Reference)
            {
                if (cell.Value is not null && cell.ReferenceTarget is not null)
                    entityRef = new ExportEntityRef(cell.ReferenceTarget.Metadata.ClrName, BoundData.RowKeyText(cell.Value));
                value = null;
            }

            string? purpose = null;
            string? legalBasis = null;
            RetentionInfo? retention = null;
            if (cell.Kind is SetCellKind.Personal or SetCellKind.Retained && cell.Property.Protection is { } prot)
            {
                purpose = prot.Purpose;
                legalBasis = prot.LegalBasis != SpoLegalBasis.Unspecified ? prot.LegalBasis.ToString() : null;
                retention = retentionSource.Resolve(cell.Property);
            }

            fields.Add(new ExportField(
                cell.Property.Number,
                cell.Property.ClrName,
                kindText,
                value,
                cell.IsErased,
                entityRef,
                purpose,
                legalBasis,
                retention));
        }

        return new ExportRow(
            row.Entity.Metadata.ClrName,
            BoundData.RowKeyText(row.Key.ValueAt(0)!),
            row.IsSubject ? "subject" : "related",
            row.Paths,
            fields);
    }
}
