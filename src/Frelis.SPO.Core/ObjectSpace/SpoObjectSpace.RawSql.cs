using System.Collections;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// Raw SQL reads (D-136, card P1.F21.1). The text is the application's and is trusted; every value is a parameter; an identifier only gets in as
// a SpoSqlIdentifier. Raw SQL is a trust boundary (SECURITY.md): nothing here parses or rewrites the application's SQL except the
// replacement of @name markers outside of literals and comments for the string-with-parameters form.
internal sealed partial class SpoObjectSpace
{
    public ISpoSqlQuery<T> SqlQuery<T>(ref SpoSqlInterpolatedStringHandler sql) => SqlQueryCore<T>(ref sql, null);

    public ISpoSqlQuery<T> SqlQuery<T>(ref SpoSqlInterpolatedStringHandler sql, SpoSqlOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SqlQueryCore<T>(ref sql, options);
    }

    private RawQuery<T> SqlQueryCore<T>(ref SpoSqlInterpolatedStringHandler sql, SpoSqlOptions? options)
    {
        RefuseRemote("SqlQuery");
        var parts = new List<RawPart>(sql.Parts.Count);
        foreach (var (text, value, isHole) in sql.Parts)
        {
            if (!isHole)
                parts.Add(new RawText(text!)); // Safe: a literal part always has its text
            else
                parts.Add(RawHole(value));
        }
        return new RawQuery<T>(this, ResultOf<T>(), parts, options);
    }

    public ISpoSqlQuery<T> SqlQuery<T>(string sql, SpoSqlParameters parameters) => SqlQuery<T>(sql, parameters, null!, allowNull: true);

    public ISpoSqlQuery<T> SqlQuery<T>(string sql, SpoSqlParameters parameters, SpoSqlOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SqlQuery<T>(sql, parameters, options, allowNull: false);
    }

    private RawQuery<T> SqlQuery<T>(string sql, SpoSqlParameters parameters, SpoSqlOptions? options, bool allowNull)
    {
        RefuseRemote("SqlQuery");
        _ = allowNull;
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        return new RawQuery<T>(this, ResultOf<T>(), NamedParts(sql, parameters), options);
    }

    // Splits the text at @name markers that are outside of '…' and "…" literals and of comments; a marker without a value, or a value no
    // marker uses, is an error before the statement runs. Two @ in a row (@@rowcount) are the database's own variable and stay text.
    private List<RawPart> NamedParts(string sql, SpoSqlParameters parameters)
    {
        var values = parameters.Values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var parts = new RuntimeRawParts();
        var text = new System.Text.StringBuilder();
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (c is '\'' or '"')
            {
                var end = i + 1;
                while (end < sql.Length && !(sql[end] == c && (end + 1 >= sql.Length || sql[end + 1] != c)))
                    end += sql[end] == c ? 2 : 1;
                end = Math.Min(end + 1, sql.Length);
                text.Append(sql, i, end - i);
                i = end;
            }
            else if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                var end = sql.IndexOf('\n', i);
                end = end < 0 ? sql.Length : end;
                text.Append(sql, i, end - i);
                i = end;
            }
            else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? sql.Length : end + 2;
                text.Append(sql, i, end - i);
                i = end;
            }
            else if (c == '@' && i + 1 < sql.Length && sql[i + 1] == '@')
            {
                text.Append("@@");
                i += 2;
            }
            else if (c == '@' && i + 1 < sql.Length && (char.IsAsciiLetter(sql[i + 1]) || sql[i + 1] == '_'))
            {
                var end = i + 1;
                while (end < sql.Length && (char.IsAsciiLetterOrDigit(sql[end]) || sql[end] == '_'))
                    end++;
                var name = sql[(i + 1)..end];
                if (!values.TryGetValue(name, out var value))
                    throw Invalid("a parameter used in the text has no value: " + name);
                used.Add(name);
                if (text.Length > 0)
                    parts.Add(new RawText(text.ToString()));
                text.Clear();
                parts.Add(RawHole(value));
                i = end;
            }
            else
            {
                text.Append(c);
                i++;
            }
        }
        if (text.Length > 0)
            parts.Add(new RawText(text.ToString()));
        var unused = values.Keys.FirstOrDefault(name => !used.Contains(name));
        if (unused is not null)
            throw Invalid("a value is not used by the text: " + unused);
        return parts;
    }

    // Card P1.F23.1: the text of a string statement may hold values, so the trace is given its hash and length, not the text.
    private void TraceRaw(IReadOnlyList<RawPart> parts)
    {
        if (trace is not { } scope)
            return;
        if (parts is RuntimeRawParts && scope.NeedsRuntimeSqlHash) // a span shows the same line as an event: the text of a string statement may hold values
        {
            var (hash, length) = RawSqlGuard.Describe(parts);
            scope.SetRuntimeSql(hash, length);
        }
        else
            scope.Set(SpoTraceOperation.Raw, "raw");
    }

    /// <summary>The parts of a raw statement given as a <c>string</c>; the type is the mark.</summary>
    private sealed class RuntimeRawParts : List<RawPart>;

    private static SpoObjectSpaceException Invalid(string detail) =>
        new(SpoObjectSpaceException.RawSqlInvalid, CoreMessages.ObjectSpaceRawSqlInvalid(detail));

    // A hole: an identifier, a list, a value; never text.
    private RawPart RawHole(object? value)
    {
        var loggable = false;
        while (value is SpoLoggableValue wrapped)
            (value, loggable) = (wrapped.Value, true);
        switch (value)
        {
            case SpoSqlIdentifier identifier:
                return RawIdentifierOf(identifier);
            case null:
                return new RawValue(null, RawColumn(SpoStorageType.String));
            case string or byte[]:
                break;
            case IEnumerable list:
            {
                var items = new List<object?>();
                SchemaColumn? column = null;
                foreach (var item in list)
                {
                    var (stored, type) = RawValueOf(item ?? throw Invalid("a list holds a null"));
                    column ??= RawColumn(type);
                    if (column.StorageType != type)
                        throw Invalid("a list holds values of different types");
                    items.Add(stored);
                }
                if (items.Count > model.Provider.MaxParameters)
                    throw Invalid("a list is longer than the provider's parameter limit");
                return new RawList(items, column ?? RawColumn(SpoStorageType.String)) { Loggable = loggable };
            }
        }

        var (normalized, storage) = RawValueOf(value);
        return new RawValue(normalized, RawColumn(storage)) { Loggable = loggable };
    }

    private RawIdentifier RawIdentifierOf(SpoSqlIdentifier identifier)
    {
        if (identifier.Kind == SpoSqlIdentifierKind.Name)
            return new RawIdentifier(identifier.Name!, IsTable: false);
        var info = model.FindEntity(identifier.Entity!) ?? throw Invalid("a class used by SpoSql is not in the model");
        var table = info.Table.StoredTable ?? info.Table;
        if (identifier.Kind == SpoSqlIdentifierKind.Table)
            return new RawIdentifier(table.Name, IsTable: true);
        var column = info.FindColumn(identifier.Property!);
        return column < 0 ? throw Invalid("a property used by SpoSql is not a column") : new RawIdentifier(info.Table.Columns[column].Name, IsTable: false);
    }

    // The value in the CLR type its storage type is stored from.
    private static (object Value, SpoStorageType Type) RawValueOf(object value) => value switch
    {
        bool b => (b, SpoStorageType.Boolean),
        int i => (i, SpoStorageType.Int32),
        short s => ((int)s, SpoStorageType.Int32),
        sbyte s => ((int)s, SpoStorageType.Int32),
        byte b => ((int)b, SpoStorageType.Int32),
        ushort s => ((int)s, SpoStorageType.Int32),
        long l => (l, SpoStorageType.Int64),
        uint u => ((long)u, SpoStorageType.Int64),
        double d => (d, SpoStorageType.Double),
        float f => ((double)f, SpoStorageType.Double),
        decimal m => (m, SpoStorageType.Decimal),
        string s => (s, SpoStorageType.String),
        char c => (c.ToString(), SpoStorageType.String),
        Guid g => (g, SpoStorageType.Guid),
        DateTime t => (t, SpoStorageType.DateTime),
        DateTimeOffset o => (o, SpoStorageType.DateTimeOffset),
        DateOnly d => (d, SpoStorageType.DateOnly),
        TimeOnly t => (t, SpoStorageType.TimeOnly),
        byte[] bytes => (bytes, SpoStorageType.Binary),
        Enum e => Enum.GetUnderlyingType(e.GetType()) == typeof(long) || Enum.GetUnderlyingType(e.GetType()) == typeof(uint)
            ? (Convert.ToInt64(e, System.Globalization.CultureInfo.InvariantCulture), SpoStorageType.Int64)
            : (Convert.ToInt32(e, System.Globalization.CultureInfo.InvariantCulture), SpoStorageType.Int32),
        _ => throw Invalid("a value has a type without a stored form: " + value.GetType().Name),
    };

    // A column that describes a value or a result in the storage formats of the model, found in its schema.
    private SchemaColumn RawColumn(SpoStorageType type)
    {
        var columns = model.Schema.Tables.SelectMany(static t => t.Columns);
        var like = columns.FirstOrDefault(c => c.StorageType == type);
        return like is null
            ? new SchemaColumn("value", type, true)
            : new SchemaColumn("value", type, true, like.GuidFormat, like.DateTimeOffsetFormat, like.DateTimeFormat, SpoEnumFormat.Integer);
    }

    // What the result is read as: a generated reader of a [SpoSqlResult] type, or one scalar column (card P1.F21.2).
    private sealed record RawResultKind(SchemaColumn? Scalar, SpoSqlResultShape? Shape);

    private RawResultKind ResultOf<T>()
    {
        if (SpoSqlResults.Find(typeof(T)) is { } shape)
            return new RawResultKind(null, shape);
        if (model.FindEntity(typeof(T)) is not null)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.RawSqlResult,
                CoreMessages.ObjectSpaceRawSqlResult("an entity is not a raw SQL result: use LINQ, a view or GetObjectByKey, or a [SpoSqlResult] type for a projection"));
        var type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return StorageTypeOfScalar(type) is { } storage
            ? new RawResultKind(RawColumn(storage), null)
            : throw new SpoObjectSpaceException(SpoObjectSpaceException.RawSqlResult,
                CoreMessages.ObjectSpaceRawSqlResult("the type is neither a supported scalar nor a [SpoSqlResult] type: " + typeof(T).Name));
    }

    private static SpoStorageType? StorageTypeOfScalar(Type type) =>
        type == typeof(bool) ? SpoStorageType.Boolean
        : type == typeof(int) ? SpoStorageType.Int32
        : type == typeof(long) ? SpoStorageType.Int64
        : type == typeof(double) ? SpoStorageType.Double
        : type == typeof(decimal) ? SpoStorageType.Decimal
        : type == typeof(string) ? SpoStorageType.String
        : type == typeof(Guid) ? SpoStorageType.Guid
        : type == typeof(DateTime) ? SpoStorageType.DateTime
        : type == typeof(DateTimeOffset) ? SpoStorageType.DateTimeOffset
        : type == typeof(DateOnly) ? SpoStorageType.DateOnly
        : type == typeof(TimeOnly) ? SpoStorageType.TimeOnly
        : type == typeof(byte[]) ? SpoStorageType.Binary
        : null;

    // Strict matching by column name, case-insensitive: a column without a member and a member without a column are typed errors naming
    // the column or member; the values of a row are put back into the order of the members.
    private (Func<IReadOnlyList<string>, IReadOnlyList<SchemaColumn>> Resolve, Func<object?[], object?> Build) ShapeReader(SpoSqlResultShape shape)
    {
        var members = shape.Members;
        var memberColumns = members.Select(m => RawColumn(StorageTypeOfScalar(m.ClrType)!.Value) with { Name = m.Name }).ToArray(); // Safe: the generator allows scalars only
        int[] memberOfOrdinal = [];
        IReadOnlyList<SchemaColumn> Resolve(IReadOnlyList<string> names)
        {
            memberOfOrdinal = new int[names.Count];
            var seen = new bool[members.Count];
            var columns = new SchemaColumn[names.Count];
            for (var i = 0; i < names.Count; i++)
            {
                var at = -1;
                for (var m = 0; m < members.Count; m++)
                    if (string.Equals(members[m].Name, names[i], StringComparison.OrdinalIgnoreCase))
                        at = m;
                if (at < 0)
                    throw RawResultError($"the column '{names[i]}' has no member");
                if (seen[at])
                    throw RawResultError($"two columns match the member '{members[at].Name}'");
                seen[at] = true;
                memberOfOrdinal[i] = at;
                columns[i] = memberColumns[at];
            }
            for (var m = 0; m < members.Count; m++)
                if (!seen[m])
                    throw RawResultError($"the member '{members[m].Name}' has no column");
            return columns;
        }

        object? Build(object?[] row)
        {
            var values = new object?[members.Count];
            for (var i = 0; i < row.Length; i++)
            {
                var m = memberOfOrdinal[i];
                if (row[i] is null && !members[m].IsNullable)
                    throw RawResultError($"NULL in the required member '{members[m].Name}'");
                values[m] = row[i];
            }
            return shape.Create(values);
        }

        return (Resolve, Build);
    }

    private static SpoObjectSpaceException RawResultError(string detail) => new(SpoObjectSpaceException.RawSqlResult, CoreMessages.ObjectSpaceRawSqlResult(detail));

    // Raw SQL goes around what the model enforces on rows (tenant, company, query filters, global filters, field access), so it is refused
    // where that is in force unless the call accepts it with a reason; in tenant or company mode only a system ObjectSpace bound to a
    // tenant may. The built-in soft delete is no such filter: a raw read sees soft-deleted rows. Returns whether the read was an accepted
    // unfiltered one (card P1.F21.3a).
    private bool RefuseRawRead(SpoSqlOptions? options) => RefuseRaw(options?.AcceptUnfiltered == true, options?.Reason, write: false);

    // The matrix for reads and writes (cards P1.F21.3a and P1.F22.4); a write is also refused where a write gate is registered, because a
    // gate decides on objects and a raw statement has none.
    private bool RefuseRaw(bool accept, string? reason, bool write)
    {
        var what = write ? "write" : "read";
        var inForce = model.TenantMode ? "tenant mode"
            : model.CompanyMode ? "company mode"
            : model.QueryFilters.Count > 0 ? "the registered query filters"
            : model.HasGlobalFilters ? "a named global filter"
            : model.FieldAccess.Count > 0 ? "field access"
            : write && !IsSystem && model.WriteGates.Count > 0 ? "a write gate"
            : null;
        if (inForce is null)
            return false;
        var modes = model.TenantMode || model.CompanyMode;
        if (modes && !(IsSystem && (!model.TenantMode || rowScope.Tenant is not null)))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.RawSqlRefused, CoreMessages.ObjectSpaceRawSqlRefused($"{inForce} (only a system ObjectSpace bound to a tenant may {what} with raw SQL)"));
        if (!accept)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.RawSqlRefused, CoreMessages.ObjectSpaceRawSqlRefused($"{inForce} (the call must accept an unfiltered {what})"));
        if (string.IsNullOrWhiteSpace(reason))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.RawSqlRefused, CoreMessages.ObjectSpaceRawSqlRefused($"an accepted unfiltered {what} needs a reason"));
        return true;
    }

    // Every raw read reports to the observers; an accepted unfiltered one is also a trace warning with the reason and the hash of the text.
    private void ReportRawRead(SpoSqlOptions? options, bool unfiltered, IReadOnlyList<RawPart> parts, int rows)
    {
        var hash = RawSqlGuard.Hash(parts);
        var tables = options?.Tables?.Select(static t => t.Name).ToArray();
        foreach (var observer in model.RawReadObservers)
            observer.RawRead(new RawReadReport(tables, unfiltered, unfiltered ? options!.Reason : null, hash, rows));
        if (unfiltered && (openedTrace?.Sink ?? model.Trace) is { IsActive: true } sink)
            sink.Message(SpoTraceEvent.RawUnfiltered, CoreMessages.TraceRawUnfiltered(options!.Reason!, hash));
    }

    private async Task<List<T>> RunRawAsync<T>(bool async, RawResultKind kind, IReadOnlyList<RawPart> parts, SpoSqlOptions? options, int? maxRows, CancellationToken ct)
    {
        var nested = Enter(CallKind.Read, "SqlQuery");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "SqlQueryAsync").ConfigureAwait(false);
            // D-92, card P1.F15.9: on a model with any Reads-level class, a raw read without Tables is refused before any SQL.
            if (model.AuditReadTable is not null && (options?.Tables is null || options.Tables.Count == 0))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.RawReadTablesRequired, CoreMessages.RawReadTablesRequired());
            var unfiltered = RefuseRawRead(options);
            RawSqlGuard.Check(parts);
            await EnsureOpenAsync(async, ct);
            if (connection is not IRawReadConnection raw)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.RawSqlRefused, CoreMessages.ObjectSpaceRawSqlRefused("a provider that runs no raw reads"));
            // A provider that cannot make the database refuse writes during the read leaves only the keyword guard: the call must say it accepts that.
            if (!raw.EnforcesReadOnly && options is not { AcceptNotEnforcedReadOnly: true })
                throw new SpoObjectSpaceException(SpoObjectSpaceException.RawSqlRefused,
                    CoreMessages.ObjectSpaceRawSqlRefused("a provider that cannot enforce read-only in the database (the call must accept it with AcceptNotEnforcedReadOnly)"));
            TraceRaw(parts);
            Func<IReadOnlyList<string>, IReadOnlyList<SchemaColumn>> resolve;
            Func<object?[], object?> build;
            if (kind.Shape is { } shape)
                (resolve, build) = ShapeReader(shape);
            else
            {
                var scalar = kind.Scalar!; // Safe: a result is a shape or a scalar
                resolve = names => names.Count == 1 ? [scalar] : throw RawResultError("the statement must return exactly one column");
                build = static row => row[0];
            }
            var rows = await raw.QueryRawAsync(async, parts, resolve, maxRows, ct);
            var result = new List<T>(rows.Count);
            foreach (var row in rows)
            {
                var value = build(row);
                if (value is null)
                {
                    if (default(T) is not null)
                        throw RawResultError("a NULL meets a type that cannot hold it");
                    result.Add(default!);
                }
                else
                    result.Add((T)value);
            }
            ReportRawRead(options, unfiltered, parts, result.Count);
            if (model.AuditReadTable is not null)
                await RecordRawReadAuditAsync(async, options, parts, result.Count, ct);
            return result;
        }
        catch (Exception failure) when (LockError(failure) is { } typed)
        {
            throw typed;
        }
        finally
        {
            Leave(nested);
        }
    }

    private sealed class RawQuery<T>(SpoObjectSpace space, RawResultKind column, List<RawPart> parts, SpoSqlOptions? options) : ISpoSqlQuery<T>
    {
        public List<T> ToList() => space.RunRawAsync<T>(false, column, parts, options, null, default).GetAwaiter().GetResult();

        public Task<List<T>> ToListAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return space.RunRawAsync<T>(true, column, parts, options, null, cancellationToken);
        }

        public T? FirstOrDefault()
        {
            var rows = space.RunRawAsync<T>(false, column, parts, options, 1, default).GetAwaiter().GetResult();
            return rows.Count == 0 ? default : rows[0];
        }

        public async Task<T?> FirstOrDefaultAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await space.RunRawAsync<T>(true, column, parts, options, 1, cancellationToken);
            return rows.Count == 0 ? default : rows[0];
        }

        public async IAsyncEnumerable<T> AsAsyncEnumerable([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var item in await space.RunRawAsync<T>(true, column, parts, options, null, cancellationToken))
                yield return item;
        }
    }
}
