using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Remote;

/// <summary>
/// Rebuilds, on the middle-tier client, the exception a local ObjectSpace throws for the code of a server's <see cref="SpoWireError"/>
/// (D-164, card P1.F26.10): the inverse of the server's error mapping.
/// </summary>
/// <remarks>
/// The envelope never carries a message, a value, a table, a column or a constraint name, so an exception built here names only what the client's
/// model names for the entity id and field numbers (the property, and for a constraint violation the table, the columns and the model's index or
/// foreign key, card P1.F26.24b) and otherwise carries neutral values: no inner exception, except the unique violation inside SPO1071. An entity id or field number the client's model does not have never throws; the name
/// becomes <see cref="UnknownName"/> (or null where the exception allows null). Codes without a local exception type, and the cases listed on
/// <see cref="ToException"/> that cannot be built honestly, return null: the caller throws its own client exception then.
/// </remarks>
internal static class SpoWireErrorReader
{
    /// <summary>The name used for an entity or property the client's model does not have, or the envelope does not name.</summary>
    internal const string UnknownName = "(unknown)";

    /// <summary>
    /// The reason code of a rebuilt <see cref="SpoAccessDeniedException"/> when the server sends none (card P1.F26.24b sends it), and the code of a
    /// rebuilt <see cref="SpoRejection"/> whose hook code the server does not send (<see cref="IsSentRejectionCode"/>).
    /// </summary>
    internal const string NotReported = "spo.not-reported";

    /// <summary>The operator named by a rebuilt <see cref="SpoQueryNotSupportedException"/> when the server sends no refused column: it does not send which part was refused.</summary>
    internal const string OperatorNotReported = "(not reported by the server)";

    /// <summary>The operation of a rebuilt <see cref="SpoAccessDeniedException"/> or restriction when the server does not send which write was refused.</summary>
    internal const SpoWriteOperation DeniedOperation = SpoWriteOperation.Update;

    /// <summary>The exception a local ObjectSpace throws for <paramref name="error"/>, or null when its code has no local exception type.</summary>
    /// <remarks>
    /// Null also for the base constraint code <see cref="SpoConstraintViolationException.ErrorCode"/> (its constructor is not reachable from Core),
    /// for <see cref="SpoFieldRefusedException.ErrorCode"/> without an index, entity id or field number, and for
    /// <see cref="SpoCommitRejectedException.ErrorCode"/> whose entity the client's model does not have or cannot create: a
    /// <see cref="SpoRejection"/> needs an object, and the rebuilt one is a fresh, untracked instance of the entity's class, because the client
    /// does not know which tracked object the hook rejected.
    /// </remarks>
    internal static Exception? ToException(SpoWireError error, SpoModel model)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(model);
        var info = error.Entity is { } id ? model.FindEntity(id) : null;
        var entityName = info?.Metadata.ClrName;
        switch (error.Code)
        {
            case SpoFieldNotGrantedException.ErrorCode:
                return new SpoFieldNotGrantedException(entityName ?? UnknownName, PropertyName(info, error.Field) ?? UnknownName);
            // Card P1.F26.17: a refused keyset cursor, by its code (the server sends no text).
            case SpoCursorException.InvalidCode:
                return SpoCursorException.Invalid();
            case SpoCursorException.ExpiredCode:
                return SpoCursorException.Expired();
            case SpoCursorException.NotThisQueryCode:
                return SpoCursorException.NotThisQuery();
            case SpoCursorException.NotIssuableCode:
                return SpoCursorException.NotIssuable(entityName ?? UnknownName);
            case SpoQueryNotSupportedException.ErrorCode:
                // Card P1.F26.23: a refused column, named by its field number, is the local translator's message from the client's own model.
                return info is not null && error.Field is { } refused && info.FindColumnByNumber(refused) is var refusedColumn and >= 0
                    ? SpoQueryNotSupportedException.ForColumn(info.Table.Columns[refusedColumn].Name, QueryTranslator.TypeName(info.Table.Columns[refusedColumn]))
                    : SpoQueryNotSupportedException.ForOperator(OperatorNotReported);
            case SpoAccessDeniedException.ErrorCode:
                // Card P1.F26.24b: the write and the reason code the server sent; a reason that is no stable code is not reported.
                return new SpoAccessDeniedException(entityName ?? UnknownName,
                    Operation(error),
                    IsReasonCode(error.Reason) ? error.Reason! : NotReported); // Safe: IsReasonCode is false for null
            // D-94: a write on a restricted or erased person's row, with the client's own names for the classes and the field the server named.
            case SpoSubjectRestrictedException.ErrorCode:
                return new SpoSubjectRestrictedException(entityName ?? UnknownName, Operation(error), SubjectName(model, error));
            case SpoSubjectErasedException.ErrorCode:
                return new SpoSubjectErasedException(entityName ?? UnknownName,
                    PropertyName(info, error.Field) ?? AssociationName(info, error.Association) ?? UnknownName, SubjectName(model, error));
            case SpoConcurrencyException.ErrorCode:
                return new SpoConcurrencyException(entityName ?? UnknownName, Key(info, error.Key));
            // Card P1.F26.47: a client of this version checks the texts itself, so the server refuses only what skipped that check.
            case SpoObjectSpaceException.AuditTextInvalid:
                return new SpoObjectSpaceException(SpoObjectSpaceException.AuditTextInvalid, CoreMessages.AuditTextRefusedByServer);
            // Card P1.F5d.10: why a file's content could not be given; the server names no store.
            case SpoFileStoreException.ContentNotStored or SpoFileStoreException.ContentMismatch or SpoFileStoreException.UnknownStore or SpoFileStoreException.NoStore:
                return Files.FileErrors.Store(error.Code, string.Empty);
            // Card P1.F5d.10: why content was refused, by its reason; the detail of the message stays on the server.
            case "SPO1603" or "SPO1604" or "SPO1605" or "SPO1606" or "SPO1607" or "SPO1608" or "SPO1627" or "SPO1628"
                when Enum.TryParse<SpoFileRejection>(error.Reason, out var refusal) && Enum.IsDefined(refusal):
                return Files.FileErrors.Rejected(refusal, string.Empty);
            // Erased content: the file is the one the client asked for, whose id it put on the error itself; the server sends none.
            case SpoContentErasedException.ErrorCode:
                return new SpoContentErasedException(Key(info, error.Key).Values[0] is Guid erasedFile ? erasedFile : Guid.Empty);
            // The commit's file guards and the personal-data check: the server sends the code only, so the message names no class or property.
            case SpoObjectSpaceException.FileAlreadyOwned:
                return new SpoObjectSpaceException(error.Code, CoreMessages.ObjectSpaceFileAlreadyOwned(UnknownName));
            case SpoObjectSpaceException.FileWithoutOwner:
                return new SpoObjectSpaceException(error.Code, CoreMessages.ObjectSpaceFileWithoutOwner(UnknownName));
            case SpoObjectSpaceException.FileWithoutContent:
                return new SpoObjectSpaceException(error.Code, CoreMessages.ObjectSpaceFileWithoutContent(UnknownName));
            case SpoObjectSpaceException.SubjectMissing:
                return new SpoObjectSpaceException(error.Code, CoreMessages.ObjectSpaceSubjectMissing(UnknownName, UnknownName));
            case SpoObjectSpaceException.RowMissing:
                return new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(entityName ?? UnknownName),
                    error.Key is null ? null : Key(info, error.Key));
            case SpoObjectSpaceException.ReferenceTypeMismatch:
                // Card P1.F26.28: the server sends the code only, so the message names no class.
                return new SpoObjectSpaceException(SpoObjectSpaceException.ReferenceTypeMismatch,
                    CoreMessages.ObjectSpaceReferenceTypeMismatch(UnknownName, UnknownName, UnknownName, UnknownName), error.Key is null ? null : Key(info, error.Key));
            case SpoCommitRejectedException.ErrorCode:
                if (info?.Metadata.CreateInstance?.Invoke() is not SPOLiteObject instance)
                    return null;
                // The hook's message is not sent; the rejection's text is empty rather than invented.
                var rejection = new SpoRejection(instance, info.Metadata.ClrName, Key(info, error.Key),
                    IsSentRejectionCode(error.Reason) ? error.Reason! : NotReported, string.Empty, PropertyName(info, error.Field)); // Safe: the check is false for null
                return new SpoCommitRejectedException([rejection]);
            case SpoFieldRefusedException.ErrorCode:
                return error is { Index: { } index, Entity: { } entity, Field: { } field }
                    ? new SpoFieldRefusedException(index, entity, entityName ?? UnknownName, field)
                    : null;
            case SpoLockTimeoutException.ErrorCode:
                return new SpoLockTimeoutException();
            case SpoDeadlockException.ErrorCode:
                return new SpoDeadlockException();
            case SpoSerializationException.ErrorCode:
                return new SpoSerializationException();
            case SpoLockConflictException.ErrorCode:
                return new SpoLockConflictException();
            case SpoReferencedObjectException.ErrorCode:
                // The server names the exposed referring classes only (card P1.F26.24b), with no key and no count; with none, the list is empty.
                var referrers = new List<SpoReferringClass>();
                foreach (var referrer in error.Referrers ?? [])
                    if (model.FindEntity(referrer.Entity) is { } referring)
                        referrers.Add(new SpoReferringClass(referring.Metadata.ClrName, [.. referrer.Keys.Select(k => Key(referring, k))]));
                return referrers.Count == 0
                    ? new SpoReferencedObjectException(entityName ?? UnknownName, Key(info, error.Key), UnknownName)
                    : new SpoReferencedObjectException(entityName ?? UnknownName, Key(info, error.Key), null, referrers);
            // Card P1.F26.24b: the key of a pending insert that a soft-deleted row holds, which the server names only to a caller who may read that row.
            case SpoObjectSpaceException.IdHeldByDeletedRow when info is not null && error.Key is not null:
                return new SpoObjectSpaceException(SpoObjectSpaceException.IdHeldByDeletedRow, CoreMessages.ObjectSpaceIdHeldByDeletedRow(info.Metadata.ClrName),
                    Key(info, error.Key), new SpoUniqueViolationException(entity: entityName));
            case SpoUniqueViolationException.ErrorCode:
            {
                var (table, constraint, columns) = Constraint(model, info, error.Fields, unique: true);
                return new SpoUniqueViolationException(table: table, constraint: constraint, columns: columns, entity: entityName);
            }
            case SpoForeignKeyViolationException.ErrorCode:
            {
                var (table, constraint, columns) = Constraint(model, info, error.Fields, unique: false);
                return new SpoForeignKeyViolationException(table: table, constraint: constraint, columns: columns, entity: entityName);
            }
            case SpoNotNullViolationException.ErrorCode:
                return new SpoNotNullViolationException(entity: entityName);
            case SpoCheckViolationException.ErrorCode:
                return new SpoCheckViolationException(entity: entityName);
            // Card P1.F26.22: a scalar past its type is OverflowException, as a local Count or Sum throws it.
            case ScalarOverflowCode:
                return new OverflowException();
            // Card P1.F26.22: the model errors the server maps, with the client's own names for the entity and field the server named.
            case SpoObjectSpaceException.FieldAccessRequired:
                return new SpoObjectSpaceException(SpoObjectSpaceException.FieldAccessRequired,
                    CoreMessages.FieldAccessRequired(entityName ?? UnknownName, PropertyName(info, error.Field) ?? UnknownName));
            case SpoObjectSpaceException.UnknownStoredType:
                // The message names the root table of the class as the client's model has it; the server sends no key of that row.
                return new SpoObjectSpaceException(SpoObjectSpaceException.UnknownStoredType,
                    CoreMessages.ObjectSpaceUnknownStoredType(info is null ? UnknownName : info.Levels is { } levels ? levels[0].Table.Name : info.Table.Name));
            case SpoObjectSpaceException.QueryFilterEntityMismatch:
                // The server names neither the filter nor the class it was built for: both are server rules.
                return new SpoObjectSpaceException(SpoObjectSpaceException.QueryFilterEntityMismatch,
                    CoreMessages.QueryFilterEntityMismatch(UnknownName, UnknownName, entityName ?? UnknownName));
            default:
                if (Data.SpoValueException.IsCode(error.Code))
                {
                    var (table, column) = StoredName(info, error.Field);
                    return Data.SpoValueException.FromServer(error.Code, table, column);
                }
                return null;
        }
    }

    /// <summary>
    /// The rejection codes of the security package that the server sends, as the reason of a rejected commit: each says only that the caller's own change
    /// is not valid or not allowed. Every other code stays on the server: an application's may carry a value, and SPO1301, SPO1302, SPO1303 and
    /// SPO1310 tell about stored roles, and a server's system ObjectSpace answers them without asking for the right to manage them.
    /// </summary>
    internal static bool IsSentRejectionCode(string? code) => code is "SPO1304" or "SPO1305" or "SPO1306" or "SPO1307" or "SPO1308" or "SPO1309";

    /// <summary>
    /// The code of the client's own exception for an error <see cref="ToException"/> cannot build. A rejected commit that names no class the client has (a
    /// security class is never exposed) has no object to reject, so the rejection's sent code is the exception's code.
    /// </summary>
    internal static string UntypedCode(SpoWireError error) =>
        error.Code == SpoCommitRejectedException.ErrorCode && IsSentRejectionCode(error.Reason) ? error.Reason! : error.Code; // Safe: the check is false for null

    /// <summary>The code of a <c>scalar</c> answer that does not fit its type (the server's <c>OverflowException</c>).</summary>
    internal const string ScalarOverflowCode = "SPO1226";

    private static SpoWriteOperation Operation(SpoWireError error) =>
        error.Operation is { } operation && Enum.IsDefined((SpoWriteOperation)operation) ? (SpoWriteOperation)operation : DeniedOperation;

    private static string SubjectName(SpoModel model, SpoWireError error) =>
        (error.SubjectEntity is { } id ? model.FindEntity(id)?.Metadata.ClrName : null) ?? UnknownName;

    private static string? AssociationName(EntityInfo? info, string? name) =>
        name is not null && info?.Metadata.Associations.Any(a => string.Equals(a.Name, name, StringComparison.Ordinal)) == true ? name : null;

    // A gate's reason code as SpoGateResult defines it: a short stable text, never a value; a longer or control-character text is not one.
    private static bool IsReasonCode(string? reason) =>
        reason is { Length: > 0 and <= 128 } && !reason.Any(char.IsControl) && !string.IsNullOrWhiteSpace(reason);

    // The table, the model's index or foreign key and the columns of a constraint violation, from the client's own model by the field numbers the
    // server sent (card P1.F26.24b): what a local commit names from the same model. Nulls and no columns when a field is unknown.
    private static (string? Table, string? Constraint, IReadOnlyList<string>? Columns) Constraint(SpoModel model, EntityInfo? info, IReadOnlyList<int>? fields, bool unique)
    {
        if (info is null || fields is not { Count: > 0 })
            return (null, null, null);
        string? table = null;
        var columns = new List<string>(fields.Count);
        foreach (var field in fields)
        {
            if (StoredName(info, field) is not ({ } t, { } c) || (table is not null && !string.Equals(table, t, StringComparison.Ordinal)))
                return (null, null, null);
            table = t;
            columns.Add(c);
        }
        var schema = model.Schema.Tables.FirstOrDefault(s => string.Equals(s.Name, table, StringComparison.Ordinal));
        var constraint = unique
            ? schema?.Indexes.FirstOrDefault(i => i.IsUnique && i.Columns.SequenceEqual(columns, StringComparer.OrdinalIgnoreCase))?.Name
            : schema?.ForeignKeys.FirstOrDefault(f => f.Columns.SequenceEqual(columns, StringComparer.OrdinalIgnoreCase))?.Name;
        return (table, constraint, columns);
    }

    // The client's own table and column names of a field (a value error, card P1.F26.22): the wire carries no names. Null when unknown.
    private static (string? Table, string? Column) StoredName(EntityInfo? info, int? field) =>
        info is not null && field is { } number && info.FindColumnByNumber(number) is var column and >= 0 ? info.StoredName(column) : (null, null);

    // A stored property by its number, or a member of a complex value type by its packed number ("ShipTo.City", card P1.F26.21).
    private static string? PropertyName(EntityInfo? info, int? field) =>
        info is null || field is not { } number ? null
            : info.Metadata.Properties.FirstOrDefault(p => p.Number == number)?.ClrName
              ?? (info.FindColumnByNumber(number) is var column and >= 0 ? info.ColumnProperties[column].ClrName : null);

    // The key the envelope carries, decoded with the entity's single key property; Guid.Empty when there is none, the entity is unknown or
    // composite, or the value does not decode. A commit failure's key is the one of the client's own change-set entry (card P1.F26.24b).
    private static SpoKeyValue Key(EntityInfo? info, SpoWireValue? wire)
    {
        if (info is { KeyColumns: [>= 0] } && wire is { IsNull: false } value && info.ColumnProperties[info.KeyColumns[0]] is { } property)
        {
            try
            {
                if (value.ToClr(property) is { } clr and not Array)
                    return new SpoKeyValue(clr);
            }
            catch (SpoWireException)
            {
                // A value that does not decode is not a key; fall back below.
            }
        }

        return SpoKeyValue.FromGuid(Guid.Empty);
    }
}
