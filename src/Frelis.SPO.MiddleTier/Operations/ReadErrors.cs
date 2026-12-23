using Microsoft.AspNetCore.Http;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.MiddleTier.Pipeline;

namespace Frelis.SPO.MiddleTier.Operations;

/// <summary>
/// The errors an operation's ObjectSpace raises that travel to the client by their code (D-164, cards P1.F26.8 and 9): the field-access error with the
/// entity id and field number, an unsupported query, a refused change-set field with its index, a denied write, and the commit's failures: the
/// concurrency conflict and the lost row, a hook's rejection (the first rejection's entity id and field number), a lock timeout, deadlock or lock
/// conflict, and a constraint violation (its code and entity id). A rejection also carries, as its reason, the hook's code when it is one of the
/// security package's listed codes (<see cref="SpoWireErrorReader.IsSentRejectionCode"/>). Card P1.F26.19 adds, by their code only: a value the database cannot take
/// (<see cref="SpoValueException"/>, 400), an inconsistent hierarchy reference (SPO1191, code only, and only for a class the caller may read, else the reference loads empty), a transient database failure
/// (503), a company that is not owned or not active (403), a context the ObjectSpace refuses (SPO1144 to SPO1147, 403) and an answer past its row
/// budget (SPO1210 for <c>MaxPageSize</c>). Card P1.F26.24b adds the server's uncertain commit (SPO1014, 500), which the client settles with outcome. Card P1.F26.20 adds a delete blocked by referrers (SPO1110) and
/// answers a key held by a soft-deleted row (SPO1071) as the plain unique violation (SPO1028) it wraps, unless the commit route finds the caller may read that row. The envelope never carries a message, a value, a table or a column name; the client rebuilds the same
/// exception type from the code. Card P1.F26.17 adds a refused keyset cursor (SPO1282 to SPO1285, 400, code only; SPO1285 with the entity id of an exposed class, card P1.F26.24b). Card P1.F26.22 adds to a value error
/// the entity id and field number of its column, found in the served model by the names the exception carries, and maps three model errors by their
/// code: a field access that denies a field the ORM needs (SPO1170, 403, entity id and field number), a stored type the model does not know (SPO1188,
/// 500, entity id) and a query filter built for another class (SPO1164, 500, entity id). Card P1.F26.23 adds to an unsupported query (SPO1013) the
/// entity id and field number of a column the server refuses by the local translator's rule (an aggregate over a column that does not compare in
/// SQL). Card P1.F26.24b adds a denial's class, write and reason code, the field numbers of a constraint violation's columns, the exposed referring
/// classes of SPO1110 (with the keys of a class exposed for read), the column of a refused filter comparison, and the change-set entry of a commit
/// failure that names a row the caller sent (<see cref="RemoteEntryFailure"/>). A write on a restricted or erased data subject's row (SPO1482,
/// SPO1481, 403) adds the written and data-subject classes, the write or the field. By their code only: erased file content (SPO1422, 404), the commit's
/// file and personal-subject refusals (SPO1335, SPO1601, SPO1602, SPO1616, 422), an expired sealed context (SPO1311, 401) and a refused change of
/// security data (SPO1306, SPO1307, 403). An entity id travels only for an exposed class. Any other
/// exception is the pipeline's generic failure (SPO1225).
/// </summary>
internal static class ReadErrors
{
    public const string FieldNotGranted = SpoFieldNotGrantedException.ErrorCode;

    public const string QueryNotSupported = "SPO1013";

    public const string AccessDenied = "SPO1168";

    public static RemoteError? Map(Exception failure, SpoModelDefinition definition) => Map(failure, definition, null, null);

    /// <param name="failure">The exception an operation raised.</param>
    /// <param name="definition">The served model's definition.</param>
    /// <param name="allowlist">The exposed classes: an entity id of a value or model error travels only for one of them; null sends none.</param>
    /// <param name="model">The served model, asked only for a value error, to find the class and field of its column; null sends the code only.</param>
    public static RemoteError? Map(Exception failure, SpoModelDefinition definition, RemoteAllowlist? allowlist, Func<SpoModel?>? model)
    {
        switch (failure)
        {
            case SpoFieldNotGrantedException denied:
                var entity = Exposed(definition, denied.Entity, allowlist);
                var number = FieldNumber(entity, denied.Property);
                return new RemoteError(StatusCodes.Status403Forbidden, new SpoWireError { Code = FieldNotGranted, Entity = entity?.Id.Value, Field = number });
            case SpoFieldRefusedException refused:
                return new RemoteError(StatusCodes.Status403Forbidden, new SpoWireError { Code = SpoFieldRefusedException.ErrorCode, Index = refused.Index, Entity = allowlist?.Exposes(refused.Entity) == true ? refused.Entity : null, Field = allowlist?.Exposes(refused.Entity) == true ? refused.Field : null });
            // Card P1.F26.17: a refused cursor travels as its code only (invalid, expired, another query or user's), never its text. A cursor that
            // cannot be issued adds the entity id of an exposed class, so the client names the class as locally (card P1.F26.24b).
            case SpoCursorException { Entity: { } issued } cursor when allowlist?.Exposes(issued) == true:
                return new RemoteError(StatusCodes.Status400BadRequest, new SpoWireError { Code = cursor.Code, Entity = issued });
            case SpoCursorException cursor:
                return RemoteError.Of(StatusCodes.Status400BadRequest, cursor.Code);
            // Card P1.F26.23: a refused column of an exposed class travels as its entity id and field number, never its name or the operator's text.
            case SpoQueryNotSupportedException { Entity: { } column, Field: { } field } when allowlist?.Exposes(column) == true:
                return new RemoteError(StatusCodes.Status400BadRequest, new SpoWireError { Code = QueryNotSupported, Entity = column, Field = field });
            case SpoQueryNotSupportedException:
                return RemoteError.Of(StatusCodes.Status400BadRequest, QueryNotSupported);
            // A protected file whose key was destroyed: the code only, for the file is the one the caller asked for.
            case SpoContentErasedException erasedContent:
                return RemoteError.Of(StatusCodes.Status404NotFound, erasedContent.Code);
            // Card P1.F5d.10: why content could not be given, by its code; the store's name stays on the server.
            case SpoFileStoreException { Code: SpoFileStoreException.ContentNotStored } absent:
                return RemoteError.Of(StatusCodes.Status404NotFound, absent.Code);
            case SpoFileStoreException { Code: SpoFileStoreException.ContentMismatch or SpoFileStoreException.UnknownStore or SpoFileStoreException.NoStore } broken:
                return RemoteError.Of(StatusCodes.Status500InternalServerError, broken.Code);
            // Card P1.F5d.10: an upload past a bound names the option; content the checks refuse travels by its code and reason, nothing of it.
            case SpoServerUploadLimitException { Bound: ServerUploadBound.Bytes }:
                return RemoteError.Limit(StatusCodes.Status413PayloadTooLarge, nameof(SpoMiddleTierOptions.MaxUploadBytes));
            case SpoServerUploadLimitException over:
                return RemoteError.Limit(StatusCodes.Status429TooManyRequests, over.Bound == ServerUploadBound.PendingCount
                    ? nameof(SpoMiddleTierOptions.MaxPendingUploadsPerUser) : nameof(SpoMiddleTierOptions.MaxPendingUploadBytesPerUser));
            case SpoFileRejectedException rejected:
                return new RemoteError(StatusCodes.Status422UnprocessableEntity, new SpoWireError { Code = rejected.Code, Reason = rejected.Reason.ToString() });
            case SpoFilterSyntaxException:
                return RemoteError.Of(StatusCodes.Status400BadRequest, RemoteErrorCodes.Malformed);
            // The security package's codes by number (SpoSecurityException, SpoSecurityContextExpiredException), and these only: the sealed context expired
            // during the request (401, as the built-in authentication answers it: sign in again), and a change of security data the caller may not make.
            // Every other code of the package stays the generic failure.
            case ISpoWireSecurityFailure { Code: "SPO1311" }:
                return RemoteError.Of(StatusCodes.Status401Unauthorized, "SPO1311");
            case ISpoWireSecurityFailure { Code: "SPO1306" or "SPO1307" } security:
                return RemoteError.Of(StatusCodes.Status403Forbidden, security.Code);
            // Card P1.F26.24b: a denial names the class (an exposed one), the write and the reason code, as locally. A reason code is a stable
            // code by contract (SpoGateResult), never a value; a reference to a hidden row and to a missing one share theirs.
            case SpoAccessDeniedException denial:
                return new RemoteError(StatusCodes.Status403Forbidden, new SpoWireError
                {
                    Code = AccessDenied,
                    Entity = Exposed(definition, denial.Entity, allowlist)?.Id.Value,
                    Operation = (int)denial.Operation,
                    Reason = denial.ReasonCode,
                });
            // A write on a restricted or erased person's row (D-94) is a refusal, as a denial: the class written and the data-subject class (each only
            // when exposed), the write or the personal field. Never the subject's key or the message.
            case SpoSubjectRestrictedException restricted:
                return new RemoteError(StatusCodes.Status403Forbidden, new SpoWireError
                {
                    Code = SpoSubjectRestrictedException.ErrorCode,
                    Entity = Exposed(definition, restricted.Entity, allowlist)?.Id.Value,
                    SubjectEntity = Exposed(definition, restricted.SubjectEntity, allowlist)?.Id.Value,
                    Operation = (int)restricted.Operation,
                });
            case SpoSubjectErasedException erased:
                var erasedEntity = Exposed(definition, erased.Entity, allowlist);
                var erasedField = FieldNumber(erasedEntity, erased.Field);
                return new RemoteError(StatusCodes.Status403Forbidden, new SpoWireError
                {
                    Code = SpoSubjectErasedException.ErrorCode,
                    Entity = erasedEntity?.Id.Value,
                    SubjectEntity = Exposed(definition, erased.SubjectEntity, allowlist)?.Id.Value,
                    Field = erasedField,
                    // A protected file is named by its association, which has no field number.
                    Association = erasedField is null && erasedEntity?.Associations.Any(a => string.Equals(a.Name, erased.Field, StringComparison.Ordinal)) == true
                        ? erased.Field : null,
                });
            // Card P1.F26.9: the commit's failures. Each rolled the transaction back, so no marker is left; only the code and the entity id travel.
            case SpoConcurrencyException conflict:
                return new RemoteError(StatusCodes.Status409Conflict, new SpoWireError { Code = SpoConcurrencyException.ErrorCode, Entity = Exposed(definition, conflict.Entity, allowlist)?.Id.Value });
            // What a commit's file guards and the personal-data check refuse of the caller's own change set, found on the server only: the code alone,
            // never a class, field or key.
            case SpoObjectSpaceException
            {
                Code: SpoObjectSpaceException.FileAlreadyOwned or SpoObjectSpaceException.FileWithoutOwner or SpoObjectSpaceException.FileWithoutContent
                    or SpoObjectSpaceException.SubjectMissing,
            } refusedContent:
                return RemoteError.Of(StatusCodes.Status422UnprocessableEntity, refusedContent.Code);
            // Card P1.F26.47: an audit reason or correlation id the server's ObjectSpace refused, by its code only, never the text.
            case SpoObjectSpaceException { Code: SpoObjectSpaceException.AuditTextInvalid }:
                return RemoteError.Of(StatusCodes.Status400BadRequest, SpoObjectSpaceException.AuditTextInvalid);
            case SpoObjectSpaceException { Code: SpoObjectSpaceException.RowMissing }:
                return RemoteError.Of(StatusCodes.Status409Conflict, SpoObjectSpaceException.RowMissing);
            // A reference to a row of another class of a hierarchy travels by its code only (card P1.F26.28), no class name or key. The server's
            // ObjectSpace raises it only when the caller may read that class (the read route's RevealsRowsOf); otherwise the reference loads empty.
            case SpoObjectSpaceException { Code: SpoObjectSpaceException.ReferenceTypeMismatch }:
                return RemoteError.Of(StatusCodes.Status409Conflict, SpoObjectSpaceException.ReferenceTypeMismatch);
            case SpoObjectSpaceException { Code: SpoObjectSpaceException.NotCompanyOwned or SpoObjectSpaceException.CompanyNotActive } company:
                return RemoteError.Of(StatusCodes.Status403Forbidden, company.Code);
            case SpoExecutionContextException context:
                return RemoteError.Of(StatusCodes.Status403Forbidden, context.Code);
            case SpoValueException value:
                var (valueEntity, valueField) = Located(value, allowlist, model);
                return new RemoteError(StatusCodes.Status400BadRequest, new SpoWireError { Code = value.Code, Entity = valueEntity, Field = valueField });
            // Card P1.F26.22: model errors of the server's own configuration or data, by their code; the names come from the client's model.
            case SpoObjectSpaceException { Code: SpoObjectSpaceException.FieldAccessRequired } required:
                var requiredEntity = Exposed(definition, required.EntityName, allowlist);
                return new RemoteError(StatusCodes.Status403Forbidden, new SpoWireError
                {
                    Code = required.Code,
                    Entity = requiredEntity?.Id.Value,
                    Field = FieldNumber(requiredEntity, required.PropertyName),
                });
            case SpoObjectSpaceException { Code: SpoObjectSpaceException.UnknownStoredType or SpoObjectSpaceException.QueryFilterEntityMismatch } inconsistent:
                return new RemoteError(StatusCodes.Status500InternalServerError, new SpoWireError
                {
                    Code = inconsistent.Code,
                    Entity = Exposed(definition, inconsistent.EntityName, allowlist)?.Id.Value,
                });
            case SpoTransientException:
                return RemoteError.Of(StatusCodes.Status503ServiceUnavailable, SpoTransientException.ErrorCode);
            // Card P1.F26.24b: the server's own commit is uncertain (the database's COMMIT failed or its acknowledgement was lost). The marker was in
            // that transaction, so the client settles it with outcome as for a lost answer, never as a definite failure.
            case SpoCommitUncertainException:
                return RemoteError.Of(StatusCodes.Status500InternalServerError, SpoCommitUncertainException.ErrorCode);
            case SpoServerRowLimitException:
                return RemoteError.Limit(StatusCodes.Status400BadRequest, nameof(SpoMiddleTierOptions.MaxPageSize));
            case SpoCommitRejectedException rejected:
                var first = rejected.Rejections[0];
                var rejectedEntity = Exposed(definition, first.EntityName, allowlist);
                var rejectedField = FieldNumber(rejectedEntity, first.PropertyName);
                // Of the hook's code only a listed one travels, and never its message: an application may have put a value into either.
                return new RemoteError(StatusCodes.Status422UnprocessableEntity, new SpoWireError
                {
                    Code = SpoCommitRejectedException.ErrorCode,
                    Entity = rejectedEntity?.Id.Value,
                    Field = rejectedField,
                    Reason = SpoWireErrorReader.IsSentRejectionCode(first.Code) ? first.Code : null,
                });
            case SpoTransientLockException locked:
                return RemoteError.Of(StatusCodes.Status409Conflict, locked.Code);
            case SpoLockConflictException:
                return RemoteError.Of(StatusCodes.Status409Conflict, SpoLockConflictException.ErrorCode);
            // Card P1.F26.24b: the columns of the violated index or foreign key travel as the field numbers of an exposed class, so the client names
            // the table, the columns and the model's constraint from its own model, as a value error's column.
            case SpoConstraintViolationException violation:
                return new RemoteError(StatusCodes.Status409Conflict, new SpoWireError
                {
                    Code = violation.Code,
                    Entity = Exposed(definition, violation.Entity, allowlist)?.Id.Value,
                    Fields = ConstraintFields(violation, allowlist, model),
                });
            // Card P1.F26.20: a key held by a soft-deleted row answers exactly as the database's unique violation it wraps, so a caller learns nothing
            // of a deleted row it may not see; locally SPO1071 names the row. The commit route answers SPO1071 itself to a caller who may read it.
            case SpoObjectSpaceException { Code: SpoObjectSpaceException.IdHeldByDeletedRow, InnerException: SpoConstraintViolationException unique }:
                return Map(unique, definition, allowlist, model);
            // Card P1.F26.24b: the referring classes that are exposed, by entity id, with the keys the local guard names (rows the caller's read
            // filters let through) of a class exposed for read; never the count of hidden rows.
            case SpoReferencedObjectException referenced:
                return new RemoteError(StatusCodes.Status409Conflict, new SpoWireError
                {
                    Code = SpoReferencedObjectException.ErrorCode,
                    Entity = Exposed(definition, referenced.Entity, allowlist)?.Id.Value,
                    Referrers = Referrers(referenced, definition, allowlist),
                });
            case RemoteEntryFailure entry when Map(entry.InnerException!, definition, allowlist, model) is { } inner: // Safe: the failure always has one
                return new RemoteError(inner.Status, inner.Envelope with { Index = entry.Index });
            default:
                return null;
        }
    }

    // The field number of a property named by its CLR name, as Core's exceptions name it; a member of a complex value type ("ShipTo.City") by its
    // packed number, as the wire carries it (card P1.F26.21). Null for a name the class does not have.
    internal static int? FieldNumber(Abstractions.Metadata.EntityMetadata? entity, string? name)
    {
        if (entity is null || name is null)
            return null;
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        var owner = entity.Properties.FirstOrDefault(p => string.Equals(p.ClrName, dot < 0 ? name : name[..dot], StringComparison.Ordinal));
        if (dot < 0 || owner is null)
            return owner?.Number;
        var member = owner.ValueType?.Members.FirstOrDefault(m => string.Equals(m.ClrName, name[(dot + 1)..], StringComparison.Ordinal));
        return member is null ? null : ValueMemberNumbers.Of(owner.Number, member.Number);
    }

    // The class named by its CLR name, when the allowlist exposes it for any operation; null otherwise.
    private static Abstractions.Metadata.EntityMetadata? Exposed(SpoModelDefinition definition, string? clrName, RemoteAllowlist? allowlist) =>
        clrName is null || allowlist is null ? null
            : definition.Entities.FirstOrDefault(e => string.Equals(e.ClrName, clrName, StringComparison.Ordinal)) is { } entity && allowlist.Exposes(entity.Id.Value) ? entity : null;

    private static List<SpoWireReferrer>? Referrers(SpoReferencedObjectException referenced, SpoModelDefinition definition, RemoteAllowlist? allowlist)
    {
        if (allowlist is null)
            return null;
        var referrers = new List<SpoWireReferrer>();
        foreach (var referrer in referenced.Referrers)
            if (Exposed(definition, referrer.Entity, allowlist) is { } entity)
                referrers.Add(new SpoWireReferrer
                {
                    Entity = entity.Id.Value,
                    Keys = allowlist.Allows(entity.Id.Value, SpoRemoteAccess.Read) ? [.. referrer.Keys.Select(k => SpoWireValue.From(k.Values[0]))] : [],
                });
        return referrers.Count > 0 ? referrers : null;
    }

    // The field numbers of a violated constraint's columns in its entity (an exposed class): the columns the database reported, or those of the
    // model's index or foreign key it named. Null when a column is no field of the entity or nothing names the columns.
    private static IReadOnlyList<int>? ConstraintFields(SpoConstraintViolationException violation, RemoteAllowlist? allowlist, Func<SpoModel?>? model)
    {
        if (allowlist is null || violation.Entity is null || violation.Table is not { } table || model?.Invoke() is not { } served
            || served.FindEntity(violation.Entity) is not { } info || !allowlist.Exposes(info.Metadata.Id.Value))
            return null;
        IReadOnlyList<string> columns = violation.Columns;
        if (columns.Count == 0 && violation.Constraint is { } name && served.Schema.Tables.FirstOrDefault(t => string.Equals(t.Name, table, StringComparison.Ordinal)) is { } schema)
            columns = schema.ForeignKeys.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))?.Columns
                ?? schema.Indexes.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))?.Columns ?? [];
        if (columns.Count == 0)
            return null;
        var fields = new List<int>(columns.Count);
        foreach (var column in columns)
        {
            var at = -1;
            for (var c = 0; c < info.ColumnProperties.Count && at < 0; c++)
                if (info.ColumnProperties[c] is not null && info.StoredName(c) is var (t, n) && string.Equals(t, table, StringComparison.Ordinal)
                    && string.Equals(n, column, StringComparison.OrdinalIgnoreCase))
                    at = c;
            if (at < 0)
                return null;
            fields.Add(info.PropertyAt(at).Number);
        }
        return fields;
    }

    // The class and field number of a value error's column: the class the error is about, where it names one the caller may read (card
    // P1.F26.42: classes of a hierarchy share a table), else the first exposed class that stores a value in it (the class that owns the table
    // first). Never the names, never the value; nothing when the column is no field of an exposed class (a system table, a counter, a link table).
    private static (Guid? Entity, int? Field) Located(SpoValueException value, RemoteAllowlist? allowlist, Func<SpoModel?>? model)
    {
        if (allowlist is null || value.Table.Length == 0 || value.Column.Length == 0 || model?.Invoke() is not { } served)
            return (null, null);
        if (value.Entity is { } named)
            foreach (var (info, field) in served.StoredColumnOwners(value.Table, value.Column))
                if (string.Equals(info.Metadata.ClrName, named, StringComparison.Ordinal) && allowlist.Allows(info.Metadata.Id.Value, SpoRemoteAccess.Read))
                    return (info.Metadata.Id.Value, field);
        foreach (var (info, field) in served.StoredColumnOwners(value.Table, value.Column))
            if (allowlist.Exposes(info.Metadata.Id.Value))
                return (info.Metadata.Id.Value, field);
        return (null, null);
    }
}
