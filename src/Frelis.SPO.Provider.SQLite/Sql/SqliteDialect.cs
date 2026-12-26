using System.Text;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Provider.SQLite.Sql;

/// <summary>The SQLite dialect: every fragment of SQLite-specific SQL text lives here.</summary>
/// <remarks>
/// Identifiers are validated with <see cref="SqlIdentifier"/> and quoted; parameters are <c>$p0</c>, <c>$p1</c>, ...
/// String matching uses <c>substr</c>/<c>instr</c> with a parameter and never LIKE, so it is ordinal, case-sensitive and wildcard-free (D-45).
/// It renders text only.
/// </remarks>
internal sealed class SqliteDialect : ISqlDialect
{
    /// <summary>SQLite has no real limit; 63 keeps databases portable to every provider (D-32).</summary>
    public const int IdentifierLimit = 63;

    /// <summary>SQLITE_MAX_VARIABLE_NUMBER of SQLite 3.32 and later.</summary>
    public const int ParameterLimit = 32766;

    public static SqliteDialect Instance { get; } = new();

    public bool SupportsArithmetic(SpoArithmeticOperator op, SchemaColumn left, SchemaColumn right)
    {
        if (left.StorageType != SpoStorageType.Decimal && right.StorageType != SpoStorageType.Decimal)
            return op != SpoArithmeticOperator.Remainder || (left.StorageType != SpoStorageType.Double && right.StorageType != SpoStorageType.Double);
        if (op is SpoArithmeticOperator.Divide or SpoArithmeticOperator.Remainder)
            return false;
        // A decimal literal borrows the stored scale from the other operand.
        return (left.Name == "__c" || left.DecimalFormat == SpoDecimalFormat.ScaledInteger)
            && (right.Name == "__c" || right.DecimalFormat == SpoDecimalFormat.ScaledInteger)
            && (left.DecimalFormat == SpoDecimalFormat.ScaledInteger || right.DecimalFormat == SpoDecimalFormat.ScaledInteger);
    }

    public bool SupportsWiderScalarAliases => true;

    public string ScalarFunction(SpoScalarFunction function, string operand, SchemaColumn column, string? trimCharacters) => function switch
    {
        // The value goes in as a BLOB, so a NUL character does not end it (#557); a result that holds one comes back as a BLOB.
        SpoScalarFunction.ToUpper => $"CAST({Text.SqliteText.UpperFunction}({Text.SqliteText.Bytes(operand)}) AS TEXT)",
        SpoScalarFunction.ToLower => $"CAST({Text.SqliteText.LowerFunction}({Text.SqliteText.Bytes(operand)}) AS TEXT)",
        SpoScalarFunction.Length => $"{Text.SqliteText.Utf16LengthFunction}({Text.SqliteText.Bytes(operand)})",
        SpoScalarFunction.Trim => $"trim({operand}, {trimCharacters})",
        SpoScalarFunction.Date when column.ExistingStorage?.Kind == ExistingColumnKind.SqliteUtcText => $"(substr({operand}, 1, 10) || 'T00:00:00.0000000Z')",
        SpoScalarFunction.Date when StoresTicks(column) => $"(({operand} / 864000000000) * 864000000000)",
        SpoScalarFunction.Date => $"(substr({operand}, 1, 10) || 'T00:00:00.000000Z')",
        SpoScalarFunction.Year => DatePart(operand, column, "%Y", 1, 4),
        SpoScalarFunction.Month => DatePart(operand, column, "%m", 6, 2),
        SpoScalarFunction.Day => DatePart(operand, column, "%d", 9, 2),
        SpoScalarFunction.Hour => DatePart(operand, column, "%H", 12, 2, timeOnlyPosition: 1),
        SpoScalarFunction.Minute => DatePart(operand, column, "%M", 15, 2, timeOnlyPosition: 4),
        SpoScalarFunction.Second => DatePart(operand, column, "%S", 18, 2, timeOnlyPosition: 7),
        _ => throw Core.Query.SpoQueryNotSupportedException.ForOperator(function.ToString()),
    };

    private static bool StoresTicks(SchemaColumn column) =>
        column is { StorageType: SpoStorageType.DateTime, DateTimeFormat: SpoDateTimeFormat.Ticks } && column.ExistingStorage?.Kind != ExistingColumnKind.SqliteUtcText;

    private static string DatePart(string operand, SchemaColumn column, string format, int position, int length, int timeOnlyPosition = 0)
    {
        if (StoresTicks(column))
            return $"CAST(strftime('{format}', ({operand} / 10000000) - 62135596800, 'unixepoch') AS INTEGER)";
        var start = column.StorageType == SpoStorageType.TimeOnly ? timeOnlyPosition : position;
        return FormattableString.Invariant($"CAST(substr({operand}, {start}, {length}) AS INTEGER)");
    }

    public int MaxIdentifierLength => IdentifierLimit;

    public int MaxParameters => ParameterLimit;

    // Measured (card P1.F6.9): in the process there is no round trip to save, and a multi-row statement parses more and allocates more than one prepared row statement.
    public int DefaultBatchSize => 1;

    // SQLite compares table and column names without regard to case.
    public StringComparer NameComparer => StringComparer.OrdinalIgnoreCase;

    public string FoldName(string name) => name.ToLowerInvariant();

    public string QuoteIdentifier(string identifier) => "\"" + new SqlIdentifier(identifier, MaxIdentifierLength).Value + "\"";

    public string QualifiedColumn(string alias, string column) => QuoteIdentifier(alias) + "." + QuoteIdentifier(column);

    public string AliasedTable(string table, string alias) => QuoteIdentifier(table) + " AS " + QuoteIdentifier(alias);

    public bool PadsKeyLists => true;

    // SQLite takes a row value only against a subquery, so several columns compare with IN (VALUES …).
    public string KeyInList(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> markerRows) =>
        columns.Count == 1
            ? $"{columns[0]} IN ({string.Join(", ", markerRows.Select(r => r[0]))})"
            : $"({string.Join(", ", columns)}) IN (VALUES {string.Join(", ", markerRows.Select(r => "(" + string.Join(", ", r) + ")"))})";

    // Card P1.F5e.10b: json_each gives integers and texts back exactly; bytes (a Guid, a searchable field's hash) travel as hexadecimal and are
    // turned back by unhex. A real number is refused: its text form is not promised to read back to the same bits.
    public JsonKeyList? KeyInJson(SchemaColumn column, IReadOnlyList<object> stored)
    {
        var bytes = stored[0] is byte[];
        var json = JsonKeyList.Write(stored, (writer, value) =>
        {
            switch (value)
            {
                case byte[] data when bytes:
                    writer.WriteStringValue(Convert.ToHexString(data));
                    return true;
                case long number when !bytes:
                    writer.WriteNumberValue(number);
                    return true;
                case string text when !bytes:
                    return JsonKeyList.Text(writer, text);
                default:
                    return false;
            }
        });
        var element = bytes ? "unhex(value)" : "value";
        return json is null ? null : new JsonKeyList(json, (name, marker) => $"{name} IN (SELECT {element} FROM json_each({marker}))");
    }

    // A table for the first 128 markers: one string per parameter per command otherwise.
    private static readonly string[] Markers = [.. Enumerable.Range(0, 128).Select(static i => "$p" + i)];

    public string ParameterMarker(int index) => (uint)index < (uint)Markers.Length ? Markers[index] : "$p" + index;

    public string BooleanLiteral(bool value) => value ? "1" : "0";

    /// <inheritdoc />
    /// <remarks>The stored forms of SQLite are an integer, a real, text and bytes (a Guid, a decimal, a date or an enum are one of these, as the column says).</remarks>
    public string Literal(SchemaColumn column, object? stored) => stored switch
    {
        null or DBNull => "NULL",
        bool flag => BooleanLiteral(flag),
        long or int or short or byte => SqlLiteralText.Integer(column, stored),
        double number => SqlLiteralText.Float(column, number),
        string text => SqlLiteralText.Text(column, text),
        byte[] bytes => "X'" + SqlLiteralText.Hex(bytes) + "'",
        _ => throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForLiteral(column.Name),
    };

    /// <inheritdoc />
    public string CreateView(string name, string select) => $"CREATE VIEW {QuoteIdentifier(name)} AS {select}";

    /// <inheritdoc />
    public string DropView(string name) => $"DROP VIEW {QuoteIdentifier(name)}";

    /// <inheritdoc />
    public string ViewKey(IReadOnlyList<(string Expression, SchemaColumn Column)> parts) => string.Join(" || '|' || ", parts.Select(part =>
    {
        var text = part.Column.StorageType switch
        {
            SpoStorageType.String when !part.Column.EnumFormat.IsText() => part.Expression,
            SpoStorageType.Guid => part.Column.GuidFormat == SpoGuidFormat.TextLower
                ? part.Expression
                : $"(substr(lower(hex({part.Expression})), 1, 8) || '-' || substr(lower(hex({part.Expression})), 9, 4) || '-' || substr(lower(hex({part.Expression})), 13, 4) || '-' || substr(lower(hex({part.Expression})), 17, 4) || '-' || substr(lower(hex({part.Expression})), 21, 12))",
            SpoStorageType.Int32 or SpoStorageType.Int64 when !part.Column.EnumFormat.IsText() => $"CAST({part.Expression} AS TEXT)",
            _ => throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForColumn(part.Column.Name, part.Column.StorageType.ToString()),
        };
        // No escape sequences in SQLite strings: '\' is one backslash.
        return $"COALESCE(REPLACE(REPLACE({text}, '\\', '\\\\'), '|', '\\|'), '\\N')";
    }));

    public string NullSafeEquals(string left, string right) => $"{left} IS {right}";

    public string NullSafeNotEquals(string left, string right) => $"{left} IS NOT {right}";

    // IS finds a row through an index over all rows, but not through one that covers only the rows with a value (SpoIndexCondition.NotNull).
    public string IndexableEquals(string column, string parameter, SchemaColumn schema) =>
        schema.IsNullable ? $"{column} IS NOT NULL AND {column} = {parameter}" : NullSafeEquals(column, parameter);

    public string ListHeaderHas(string column, string prefix, string end, string items)
    {
        var endAt = $"instr({column}, {end})";
        var header = $"substr({column}, length({prefix}) + 1, max(0, {endAt} - length({prefix}) - 1))";
        var has = $"EXISTS (SELECT 1 FROM json_each({items}) AS denied WHERE instr(',' || {header} || ',', ',' || denied.value || ',') > 0)";
        return $"(CASE WHEN {column} IS NULL OR substr({column}, 1, length({prefix})) <> {prefix} THEN 0 WHEN {endAt} = 0 THEN 1 WHEN {has} THEN 1 ELSE 0 END = 1)";
    }

    public string StringMatch(SpoStringMatchKind kind, string column, string text)
    {
        // Compared as BLOBs (UTF-8 bytes): length() and instr() on TEXT stop at a NUL character (S-20).
        // substr and instr give NULL for an empty BLOB, so an empty argument is a match on its own.
        var blob = $"CAST({column} AS BLOB)";
        var p = $"CAST({text} AS BLOB)";
        var test = kind switch
        {
            SpoStringMatchKind.StartsWith => $"substr({blob}, 1, length({p})) = {p}",
            SpoStringMatchKind.EndsWith => $"substr({blob}, length({blob}) - length({p}) + 1) = {p}",
            _ => $"instr({blob}, {p}) > 0",
        };
        return $"({column} IS NOT NULL AND COALESCE({test}, length({p}) = 0))";
    }

    // BINARY on the left operand decides the comparison of the whole IN list, whatever collation the column declares (NOCASE, RTRIM).
    public string OrdinalTextIn(string column, IReadOnlyList<string> literals) => $"{column} COLLATE BINARY IN ({string.Join(", ", literals)})";

    public string DerivedTable(string select) => $"({select})";

    // SQLite sorts NULL as the smallest value, so these are its defaults; stated anyway so the order never depends on a default (D-61).
    public string OrderingKey(string column, SchemaColumn schema, bool descending) => column + (descending ? " DESC NULLS LAST" : " ASC NULLS FIRST");

    public string OrderingKey(string column, bool descending) => column + (descending ? " DESC NULLS LAST" : " ASC NULLS FIRST");

    // D-154: only a FrankenSPO collation, by the name it makes (spo_…), and only on a text column; any other name is refused, never quoted
    // into the statement. The model's provider registers the collation on its connections; the translator refused any it does not declare.
    public string OrderingKey(string column, SchemaColumn schema, bool descending, string collation) =>
        OrderingOperand(column, schema, collation) + (descending ? " DESC NULLS LAST" : " ASC NULLS FIRST");

    // Card P1.F18.4: what ORDER BY sorts by, without the direction; a keyset comparison uses the same operand, so it agrees with the order.
    public string OrderingOperand(string column, SchemaColumn schema, string? collation)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (collation is null)
            return column;
        ArgumentException.ThrowIfNullOrEmpty(collation);
        if (schema.StorageType != SpoStorageType.String || Frelis.SPO.Core.Text.TextCollation.TryResolveSqlName(collation, invariantGlobalization: false) is not { } known
            || !string.Equals(known.SqlName, collation, StringComparison.Ordinal))
            throw new ArgumentException("The collation is not a FrankenSPO collation of a text column.", nameof(collation));
        return column + " COLLATE " + QuoteIdentifier(known.SqlName);
    }

    public bool SupportsRowValueComparison => true;

    public string AverageArgument(string column, SchemaColumn schema) => column;

    public bool IsComparable(SchemaColumn column) => column.StorageType switch
    {
        SpoStorageType.Decimal => column.DecimalFormat == SpoDecimalFormat.ScaledInteger, // an exact integer; text is not comparable (D-46, D-67)
        SpoStorageType.Binary => false,
        SpoStorageType.DateTimeOffset => column.DateTimeOffsetFormat == SpoDateTimeOffsetFormat.TextUtc,
        _ => true,
    };

    public string Paging(int? skip, int? take, Func<object, string> addParameter)
    {
        if (take is null && skip is null)
            return string.Empty;
        // OFFSET needs a LIMIT in SQLite; -1 means no limit.
        var sql = " LIMIT " + addParameter(take ?? -1);
        return skip is { } offset ? sql + " OFFSET " + addParameter(offset) : sql;
    }

    public string ComparableColumn(string column, SchemaColumn schema) => schema.ExistingStorage?.Kind switch
    {
        ExistingColumnKind.SqliteUtcText =>
            $"(substr({column}, 1, 10) || 'T' || substr({column}, 12, 8) || '.' || substr(rtrim(substr({column}, 21), 'Z') || '0000000', 1, 7) || 'Z')",
        ExistingColumnKind.SqliteDecimalText => throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForColumn(schema.Name, "decimal stored as text"),
        _ => column,
    };

    public string ColumnType(SchemaColumn column) => column.EnumFormat.IsText() ? "TEXT" : column.StorageType switch
    {
        SpoStorageType.Boolean or SpoStorageType.Int32 or SpoStorageType.Int64 => "INTEGER",
        SpoStorageType.DateTime => column.DateTimeFormat == SpoDateTimeFormat.TextUtc ? "TEXT" : "INTEGER",
        SpoStorageType.Double => "REAL",
        SpoStorageType.Decimal => column.DecimalFormat == SpoDecimalFormat.ScaledInteger ? "INTEGER" : "TEXT",
        SpoStorageType.String or SpoStorageType.DateTimeOffset
            or SpoStorageType.DateOnly or SpoStorageType.TimeOnly => "TEXT",
        SpoStorageType.Guid => column.GuidFormat == SpoGuidFormat.TextLower ? "TEXT" : "BLOB",
        SpoStorageType.Binary => "BLOB",
        _ => throw new ArgumentOutOfRangeException(nameof(column)),
    };

    /// <summary>The SQL name of a column's FrankenSPO collation (D-154), or null for a column without one.</summary>
    internal static string? CollationOf(SchemaColumn column) =>
        column is { StorageType: SpoStorageType.String, Collation: { } name } ? Frelis.SPO.Core.Text.TextCollation.SqlNameOf(name, column.CollationIgnoresCase) : null;

    public string RenderCreateTable(SchemaTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var sql = new StringBuilder("CREATE TABLE ").Append(QuoteIdentifier(table.Name)).Append(" (");
        var generatedKey = false;
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];
            if (i > 0) sql.Append(", ");
            sql.Append(QuoteIdentifier(column.Name)).Append(' ').Append(ColumnType(column));
            if (!column.IsNullable) sql.Append(" NOT NULL");
            // D-135: SQLite generates only the rowid, so the generated column declares the key itself; AUTOINCREMENT never reuses a number.
            if (column.IsGenerated)
            {
                if (table.PrimaryKey.Count != 1 || table.PrimaryKey[0] != column.Name)
                    throw new NotSupportedException("SQLite generates a value only for a column that is the whole primary key.");
                sql.Append(" PRIMARY KEY AUTOINCREMENT");
                generatedKey = true;
            }
            // D-154: the name was validated at activation and maps to a safe identifier; the provider registers it on every connection.
            if (CollationOf(column) is { } collation) sql.Append(" COLLATE ").Append(QuoteIdentifier(collation));
            if (column.DefaultExpression is { } expression) sql.Append(" DEFAULT ").Append(ColumnDefaultSql.Parenthesized(expression));
        }
        if (table.PrimaryKey.Count > 0 && !generatedKey)
            sql.Append(", PRIMARY KEY (").Append(string.Join(", ", table.PrimaryKey.Select(QuoteIdentifier))).Append(')');
        foreach (var unique in table.UniqueKeys)
            sql.Append(", UNIQUE (").Append(string.Join(", ", unique.Select(QuoteIdentifier))).Append(')');
        // SQLite accepts a table that is created later, so the order of the CREATE TABLE statements does not matter. No ON DELETE (D-63).
        foreach (var key in table.ForeignKeys)
            sql.Append(", CONSTRAINT ").Append(QuoteIdentifier(key.Name ?? SchemaNames.ForeignKey(table.Name, key.Columns, IdentifierLimit)))
                .Append(" FOREIGN KEY (").Append(string.Join(", ", key.Columns.Select(QuoteIdentifier))).Append(") REFERENCES ")
                .Append(QuoteIdentifier(key.ReferencedTable)).Append(" (").Append(string.Join(", ", key.ReferencedColumns.Select(QuoteIdentifier))).Append(')');
        return sql.Append(')').ToString();
    }

    /// <summary>One <c>CREATE INDEX</c> per index of the table; empty when it has none.</summary>
    internal IReadOnlyList<string> RenderCreateIndexes(SchemaTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return [.. table.Indexes.Select(index => RenderCreateIndex(table.Name, index.Name, index.Columns, index.IsUnique, index.Condition))];
    }

    /// <summary>The <c>CREATE INDEX</c> statement of one index. Every name is validated and quoted; the condition is rendered from its terms.</summary>
    internal string RenderCreateIndex(string table, string name, IReadOnlyList<string> columns, bool unique, SchemaIndexCondition? condition)
    {
        var sql = $"CREATE {(unique ? "UNIQUE " : string.Empty)}INDEX {QuoteIdentifier(name)} ON {QuoteIdentifier(table)} ({string.Join(", ", columns.Select(QuoteIdentifier))})";
        return condition is null ? sql : sql + " WHERE " + RenderIndexCondition(condition);
    }

    /// <summary>The condition of an index as SQLite takes it: booleans are stored as 0 and 1.</summary>
    internal string RenderIndexCondition(SchemaIndexCondition condition) => SchemaIndexCheck.Render(condition, QuoteIdentifier, "1", "0");

    /// <summary>The indexes of one table that a statement created: name, unique flag and the statement's text. The table name is a parameter.</summary>
    public string DescribeIndexes(string tableMarker) =>
        $"SELECT il.name, il.\"unique\", m.sql FROM pragma_index_list({tableMarker}) il JOIN sqlite_master m ON m.type = 'index' AND m.name = il.name WHERE m.sql IS NOT NULL";

    /// <summary>The key columns of one index, in order; a key expression has no name and is left out. The index name is a parameter.</summary>
    public string DescribeIndexColumns(string indexMarker) =>
        $"SELECT name FROM pragma_index_info({indexMarker}) WHERE name IS NOT NULL ORDER BY seqno";

    /// <summary>
    /// The foreign keys of one table, one row per column: the constraint's number, the referred table, the column and the referred
    /// column, in key order (card P1.F10.3a). The table name is a parameter.
    /// </summary>
    public string DescribeForeignKeys(string tableMarker) => ForeignKeyColumns(tableMarker, catalog: false);

    internal static string ForeignKeyColumns(string tableMarker, bool catalog) =>
        "SELECT id, \"table\", \"from\", \"to\"" + (catalog ? ", on_update, on_delete" : string.Empty) +
        $" FROM pragma_foreign_key_list({tableMarker}) ORDER BY id, seq";

    internal static string DescribeCatalogColumns(string tableMarker) =>
        $"SELECT name, type, \"notnull\", dflt_value IS NOT NULL, pk, hidden, dflt_value FROM pragma_table_xinfo({tableMarker}) WHERE hidden <> 1";

    public string ListTables() => "SELECT name FROM sqlite_master WHERE type = 'table' AND substr(name, 1, 7) <> 'sqlite_'";

    // The table name is passed to the pragma function as a parameter.
    public string DescribeTable(string tableMarker) =>
        $"SELECT name, type, \"notnull\", dflt_value IS NOT NULL, pk FROM pragma_table_info({tableMarker})";

    /// <summary>
    /// The number of indexes SQLite made for the primary key of a table: none when the key is the rowid, which SQLite generates; one for a
    /// key it does not generate (another type, several columns, <c>DESC</c>, <c>WITHOUT ROWID</c>). The table name is a parameter.
    /// </summary>
    public string CountPrimaryKeyIndexes(string tableMarker) => $"SELECT COUNT(*) FROM pragma_index_list({tableMarker}) WHERE origin = 'pk'";

    // SQLite names the columns of a violated unique constraint or primary key in its message, so the primary key is not needed here.
    // D-86: SQLITE_BUSY (5; also its extended codes, SQLITE_BUSY_SNAPSHOT 517 among them) is another connection's lock that was
    // not released within the busy timeout. SQLITE_LOCKED (6) is a conflict on the same connection or shared cache: waiting does not
    // help, so it is not one of the errors a block is run again for.
    public Exception? MapLockError(Exception exception) => (exception as SqliteException)?.SqliteErrorCode switch
    {
        5 => new Frelis.SPO.Abstractions.Exceptions.SpoLockTimeoutException(exception),
        6 => new Frelis.SPO.Abstractions.Exceptions.SpoLockConflictException(exception),
        _ => null,
    };

    // Card P1.F23.5: the I/O errors SQLite documents as ones that can go away by themselves (a file system or an antivirus scan that held the file for a moment):
    // SQLITE_IOERR (10) and its extended codes, except running out of memory, and SQLITE_PROTOCOL (15), a WAL lock protocol error that a retry usually clears. Whether
    // the statement ran is not known, so the phase is AfterSend. SQLITE_BUSY stays a lock timeout (MapLockError). SQLITE_CANTOPEN (14) is not mapped here: a wrong path is
    // that error too and a retry cannot help it. The provider's open maps it when the database file exists (card P1.F23.5b, SqliteProvider).
    public Exception? MapTransientError(Exception exception) =>
        exception is SqliteException { SqliteErrorCode: 10 or 15 } sqlite && sqlite.SqliteExtendedErrorCode != IoErrorNoMemory
            ? new SpoTransientException(exception, SpoTransientPhase.AfterSend)
            : null;

    private const int IoErrorNoMemory = 3082; // SQLITE_IOERR_NOMEM

    // SQLite computes in 64 bits, stores an int that does not fit int, and turns a long that overflows into an approximate REAL, all without
    // an error (#557). Each step is tested, because a later one can bring the value back into range; abs() of the smallest long raises
    // "integer overflow" when it is reached, which CASE does only for a row that fails a test. NULL passes every test.
    public string CheckedBulkValue(string value, IReadOnlyList<string> steps, SpoStorageType target)
    {
        var tests = steps.Select(step => target == SpoStorageType.Int32
            ? $"{step} NOT BETWEEN -2147483648 AND 2147483647"
            : $"typeof({step}) = 'real'");
        return Failing(value, tests, "abs(-9223372036854775808)");
    }

    // In a query: a REAL from integer operands is an overflow; an operand that is REAL already (a column of another affinity, a function of
    // the application) is not. The later conditions run only for a REAL result.
    public string? OverflowTest(string step, IReadOnlyList<string> operands) =>
        $"typeof({step}) = 'real'" + string.Concat(operands.Select(static o => $" AND typeof({o}) = 'integer'"));

    public bool StoresScaledDecimals => true;

    public bool StoresNaN => false;

    public bool NaNIsNull => true;

    // SQLite has no NaN: infinity minus infinity, infinity times zero and infinity by infinity give NULL (#557). NULL operands and the
    // documented NULL of a zero divisor stay NULL.
    public string? NaNTest(string step, IReadOnlyList<string> operands, bool divide) =>
        $"{step} IS NULL" + string.Concat(operands.Select(static o => $" AND {o} IS NOT NULL")) + (divide ? $" AND {operands[1]} <> 0" : string.Empty);

    // A query fails with an error of its own, which no SUM and no SQL of the application raises: SQLite names the bad JSON path.
    public string CheckedValue(string value, IReadOnlyList<string> tests) => Failing(value, tests, $"json_extract('0', '{OverflowMarker}')");

    /// <summary>The text in the error of a query whose integer arithmetic left 64 bits.</summary>
    internal const string OverflowMarker = "spo_integer_out_of_range";

    private static string Failing(string value, IEnumerable<string> tests, string error) =>
        $"CASE WHEN {string.Join(" OR ", tests)} THEN {error} ELSE {value} END";

    // SQLITE_TOOBIG (18) and SQLITE_MISMATCH (20): a value the database cannot store.
    public bool IsRowDataError(Exception exception) => exception is SqliteException { SqliteErrorCode: 18 or 20 };

    public SpoConstraintViolationException? MapConstraintViolation(Exception exception, string? defaultTable = null, string? entity = null, IReadOnlyList<string>? primaryKey = null)
    {
        if (exception is not SqliteException sqliteEx)
            return null;

        var code = sqliteEx.SqliteExtendedErrorCode;
        var rawCode = sqliteEx.SqliteErrorCode;

        if (rawCode != 19 && code != 2067 && code != 1555 && code != 787 && code != 1299 && code != 275)
            return null;

        var detail = ExtractSqliteMessage(sqliteEx.Message);
        string? table = null;
        string? constraint = null;
        List<string>? columns = null;

        if (code is 2067 or 1555 || (code == 19 && detail.StartsWith("UNIQUE constraint failed:", StringComparison.OrdinalIgnoreCase)))
        {
            ParseUnique(detail, defaultTable, out table, out constraint, out columns);
            return new SpoUniqueViolationException(
                innerException: sqliteEx,
                table: table,
                constraint: constraint,
                columns: columns,
                entity: entity);
        }

        if (code == 787 || (code == 19 && detail.StartsWith("FOREIGN KEY constraint failed", StringComparison.OrdinalIgnoreCase)))
        {
            return new SpoForeignKeyViolationException(
                innerException: sqliteEx,
                table: defaultTable,
                constraint: null,
                columns: null,
                entity: entity);
        }

        if (code == 1299 || (code == 19 && detail.StartsWith("NOT NULL constraint failed:", StringComparison.OrdinalIgnoreCase)))
        {
            ParseNotNull(detail, defaultTable, out table, out columns);
            return new SpoNotNullViolationException(
                innerException: sqliteEx,
                table: table,
                constraint: null,
                columns: columns,
                entity: entity);
        }

        if (code == 275 || (code == 19 && detail.StartsWith("CHECK constraint failed:", StringComparison.OrdinalIgnoreCase)))
        {
            ParseCheck(detail, defaultTable, out table, out constraint);
            return new SpoCheckViolationException(
                innerException: sqliteEx,
                table: table,
                constraint: constraint,
                columns: null,
                entity: entity);
        }

        return null;
    }

    private static string ExtractSqliteMessage(string message)
    {
        var first = message.IndexOf('\'');
        var last = message.LastIndexOf('\'');
        if (first >= 0 && last > first)
            return message.Substring(first + 1, last - first - 1);
        return message;
    }

    private static void ParseUnique(string detail, string? defaultTable, out string? tableName, out string? constraintName, out List<string>? columnNames)
    {
        tableName = defaultTable;
        constraintName = null;
        columnNames = null;

        const string prefix = "UNIQUE constraint failed:";
        if (!detail.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return;

        var rest = detail[prefix.Length..].Trim();
        if (rest.StartsWith("index '", StringComparison.OrdinalIgnoreCase) && rest.EndsWith('\''))
        {
            constraintName = rest["index '".Length..^1];
            return;
        }

        var parts = rest.Split(',');
        var cols = new List<string>(parts.Length);
        foreach (var p in parts)
        {
            var trimmed = p.Trim();
            var dot = trimmed.IndexOf('.');
            if (dot >= 0)
            {
                tableName = trimmed[..dot];
                cols.Add(trimmed[(dot + 1)..]);
            }
            else
            {
                cols.Add(trimmed);
            }
        }
        if (cols.Count > 0)
            columnNames = cols;
    }

    private static void ParseNotNull(string detail, string? defaultTable, out string? tableName, out List<string>? columnNames)
    {
        tableName = defaultTable;
        columnNames = null;

        const string prefix = "NOT NULL constraint failed:";
        if (!detail.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return;

        var rest = detail[prefix.Length..].Trim();
        var dot = rest.IndexOf('.');
        if (dot >= 0)
        {
            tableName = rest[..dot];
            columnNames = [rest[(dot + 1)..].Trim()];
        }
        else if (rest.Length > 0)
        {
            columnNames = [rest];
        }
    }

    private static void ParseCheck(string detail, string? defaultTable, out string? tableName, out string? constraintName)
    {
        tableName = defaultTable;
        constraintName = null;

        const string prefix = "CHECK constraint failed:";
        if (!detail.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return;

        var rest = detail[prefix.Length..].Trim();
        if (IsValidIdentifier(rest))
            constraintName = rest;
    }

    private static bool IsValidIdentifier(string s)
    {
        if (string.IsNullOrEmpty(s))
            return false;
        if (!char.IsLetter(s[0]) && s[0] != '_')
            return false;
        for (var i = 1; i < s.Length; i++)
            if (!char.IsLetterOrDigit(s[i]) && s[i] != '_')
                return false;
        return true;
    }

    /// <summary>SQLite spells the greater of two values as the scalar <c>MAX(a, b)</c>.</summary>
    public string Greatest(string left, string right) => $"MAX({left}, {right})";
}
