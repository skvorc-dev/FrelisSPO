using System.Text;
using System.Net.Sockets;
using Npgsql;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Sql;

/// <summary>The PostgreSQL dialect: every fragment of PostgreSQL-specific SQL text lives here.</summary>
/// <remarks>
/// Identifiers are validated with <see cref="SqlIdentifier"/> and always quoted, so PostgreSQL keeps their case; parameters are <c>@p0</c>, <c>@p1</c>, ...
/// String matching uses <c>strpos</c>, <c>left</c> and <c>right</c> with a parameter and never LIKE, so it is ordinal and wildcard-free (D-45).
/// It renders text only. Tables are created in, and read from, the connection's current schema.
/// </remarks>
internal sealed class PostgreSqlDialect : ISqlDialect
{
    /// <summary>PostgreSQL's NAMEDATALEN is 64, so 63 characters; the same as the portable limit of D-32.</summary>
    public const int IdentifierLimit = 63;

    /// <summary>The protocol carries the parameter count in 16 bits.</summary>
    public const int ParameterLimit = 65535;

    public static PostgreSqlDialect Instance { get; } = new();

    public bool SupportsWiderScalarAliases => true;

    public string ScalarFunction(SpoScalarFunction function, string operand, SchemaColumn column, string? trimCharacters) => function switch
    {
        SpoScalarFunction.ToUpper => $"""(upper({operand} COLLATE "default") COLLATE "C")""",
        SpoScalarFunction.ToLower => $"""(lower({operand} COLLATE "default") COLLATE "C")""",
        // Supplementary code points count once in char_length and twice in UTF-16.
        SpoScalarFunction.Length => $"""(char_length({operand}) + char_length(regexp_replace({operand} COLLATE "C", U&'[^\+010000-\+10FFFF]', '', 'g')))""",
        SpoScalarFunction.Trim => $"""(btrim({operand}, {trimCharacters}) COLLATE "C")""",
        SpoScalarFunction.Date when column.ExistingStorage?.Kind == ExistingColumnKind.Timestamp => $"(date_trunc('day', {Finite(operand, column)}) AT TIME ZONE 'UTC')",
        SpoScalarFunction.Date => $"(date_trunc('day', {Finite(operand, column)} AT TIME ZONE 'UTC') AT TIME ZONE 'UTC')",
        SpoScalarFunction.Year => DatePart("YEAR", operand, column),
        SpoScalarFunction.Month => DatePart("MONTH", operand, column),
        SpoScalarFunction.Day => DatePart("DAY", operand, column),
        SpoScalarFunction.Hour => DatePart("HOUR", operand, column),
        SpoScalarFunction.Minute => DatePart("MINUTE", operand, column),
        SpoScalarFunction.Second => DatePart("SECOND", operand, column),
        _ => throw Core.Query.SpoQueryNotSupportedException.ForOperator(function.ToString()),
    };

    // MinValue and MaxValue of DateTime and DateOnly are stored as -infinity and infinity, which have no parts (#557): a part reads the
    // value .NET has. CASE, unlike LEAST and GREATEST, keeps a NULL.
    private static string Finite(string operand, SchemaColumn column)
    {
        var (type, min, max) = column.StorageType switch
        {
            SpoStorageType.DateOnly => ("DATE", "0001-01-01", "9999-12-31"),
            SpoStorageType.DateTime when column.ExistingStorage?.Kind == ExistingColumnKind.Timestamp =>
                ("TIMESTAMP", "0001-01-01 00:00:00", "9999-12-31 23:59:59.999999"),
            SpoStorageType.DateTime => ("TIMESTAMPTZ", "0001-01-01 00:00:00+00", "9999-12-31 23:59:59.999999+00"),
            _ => (null, null, null),
        };
        return type is null ? operand : $"(CASE {operand} WHEN 'infinity' THEN {type} '{max}' WHEN '-infinity' THEN {type} '{min}' ELSE {operand} END)";
    }

    private static string DatePart(string part, string operand, SchemaColumn column)
    {
        var finite = Finite(operand, column);
        var value = column.StorageType == SpoStorageType.DateTime && column.ExistingStorage?.Kind != ExistingColumnKind.Timestamp
            ? $"({finite} AT TIME ZONE 'UTC')" : finite;
        // EXTRACT(SECOND) contains the fractional seconds; a cast alone would round it.
        return $"CAST(trunc(EXTRACT({part} FROM {value})) AS integer)";
    }

    public int MaxIdentifierLength => IdentifierLimit;

    public int MaxParameters => ParameterLimit;

    // Every identifier is quoted, so names keep their case and compare ordinally.
    public StringComparer NameComparer => StringComparer.Ordinal;

    public string FoldName(string name) => name;

    public string QuoteIdentifier(string identifier) => "\"" + new SqlIdentifier(identifier, MaxIdentifierLength).Value + "\"";

    // D-135: a table in a named schema is keyed schema.table; each part is an identifier of its own, checked and quoted.
    public string QuoteTable(string table) => QualifiedName.SchemaOf(table) is { } schema
        ? QuoteIdentifier(schema) + "." + QuoteIdentifier(QualifiedName.Bare(table))
        : QuoteIdentifier(table);

    public string QualifiedColumn(string alias, string column) => QuoteIdentifier(alias) + "." + QuoteIdentifier(column);

    public string AliasedTable(string table, string alias) => QuoteTable(table) + " AS " + QuoteIdentifier(alias);

    // PostgreSQL compares a row value with a list of row values.
    public string KeyInList(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> markerRows) =>
        columns.Count == 1
            ? $"{columns[0]} IN ({string.Join(", ", markerRows.Select(r => r[0]))})"
            : $"({string.Join(", ", columns)}) IN ({string.Join(", ", markerRows.Select(r => "(" + string.Join(", ", r) + ")"))})";

    // A key list over one column is one array parameter (uuid[], text[], integer[], bigint[]): any number of keys, one statement text.
    // D-86: FOR NO KEY UPDATE is the lock an UPDATE of non-key columns takes: an Id never changes (D-110), so the foreign-key
    // checks of other writers, which take FOR KEY SHARE, are not blocked. FOR SHARE lets other readers lock the row too.
    public string LockClause(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, bool noWait) => mode switch
    {
        Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive => noWait ? " FOR NO KEY UPDATE NOWAIT" : " FOR NO KEY UPDATE",
        Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Shared => noWait ? " FOR SHARE NOWAIT" : " FOR SHARE",
        _ => string.Empty,
    };

    // FOR UPDATE cannot lock the nullable side of an outer join: a read joined across a hierarchy's tables locks the named table's rows only.
    public string LockClauseOf(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, bool noWait, string alias) => mode switch
    {
        Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive => $" FOR NO KEY UPDATE OF {QuoteIdentifier(alias)}{(noWait ? " NOWAIT" : "")}",
        Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Shared => $" FOR SHARE OF {QuoteIdentifier(alias)}{(noWait ? " NOWAIT" : "")}",
        _ => string.Empty,
    };

    // For the rest of the transaction. Never 0, which would mean "wait for ever": no wait at all is the NOWAIT clause.
    public string? LockWaitStatement(long milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(milliseconds, 1L);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(milliseconds, int.MaxValue);
        return "SET LOCAL lock_timeout = " + milliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public bool KeyListsAreArrays => true;

    public string KeyInArray(string column, string marker, SchemaColumn schema) => $"{column} = ANY({marker})";

    /// <remarks>
    /// Every existing PostgreSQL storage type has an array type. Integers go as <c>bigint[]</c>, whatever the column's width: <c>smallint = bigint</c>
    /// and <c>integer = bigint</c> are operators of the integer index family, so an out-of-range value matches no row and nothing is cast or fails.
    /// Text keeps the column's type (<c>text</c>, <c>varchar</c>, <c>bpchar</c>) so its comparison and collation are those of one parameter per value.
    /// </remarks>
    public bool KeyListIsArray(SchemaColumn column) => true;

    public object KeyArrayOfExisting(SchemaColumn column, IReadOnlyList<object> stored)
    {
        var storage = column.ExistingStorage!.Value; // Safe: only called for a mapped column.
        var values = new object[stored.Count];
        for (var i = 0; i < values.Length; i++)
            values[i] = stored[i] is PostgreSqlExistingParameter parameter ? parameter.Value : throw new ArgumentException(nameof(stored), nameof(stored));
        switch (storage.Kind)
        {
            case ExistingColumnKind.Int16 or ExistingColumnKind.Int32 or ExistingColumnKind.Int64:
                var numbers = new long[values.Length];
                for (var i = 0; i < numbers.Length; i++)
                    numbers[i] = Convert.ToInt64(values[i], System.Globalization.CultureInfo.InvariantCulture);
                return new PostgreSqlExistingParameter(storage with { Kind = ExistingColumnKind.Int64 }, numbers, IsList: true);
            case ExistingColumnKind.Text or ExistingColumnKind.BoundedText or ExistingColumnKind.FixedText:
                // A text too long for the column was widened to an unbounded one for the query; the elements are still strings, never cut.
                return new PostgreSqlExistingParameter(storage, Array.ConvertAll(values, static v => (string)v), IsList: true);
            case ExistingColumnKind.Decimal:
                return new PostgreSqlExistingParameter(storage, Array.ConvertAll(values, static v => (decimal)v), IsList: true);
            case ExistingColumnKind.Timestamp:
                return new PostgreSqlExistingParameter(storage, Array.ConvertAll(values, static v => (DateTime)v), IsList: true);
            default:
                throw new InvalidOperationException("The existing PostgreSQL column has no array type.");
        }
    }

    // A table for the first 128 markers: one string per parameter per command otherwise.
    private static readonly string[] Markers = [.. Enumerable.Range(0, 128).Select(static i => "@p" + i)];

    public string ParameterMarker(int index) => (uint)index < (uint)Markers.Length ? Markers[index] : "@p" + index;

    public string BooleanLiteral(bool value) => value ? "TRUE" : "FALSE";

    /// <inheritdoc />
    /// <remarks>
    /// A text with a backslash is written as an <c>E</c> string with the backslash doubled, so it is the same text whatever
    /// <c>standard_conforming_strings</c> says. Every other literal carries its type, so the server never guesses it from the context.
    /// </remarks>
    public string Literal(SchemaColumn column, object? stored) => stored switch
    {
        null or DBNull => "NULL",
        bool flag => BooleanLiteral(flag),
        long or int or short or byte => SqlLiteralText.Integer(column, stored),
        double number => SqlLiteralText.Float(column, number) + "::double precision",
        decimal number => SqlLiteralText.Decimal(number),
        string text => text.Contains('\\') ? SqlLiteralText.Text(column, text, "E", escapeBackslash: true) : SqlLiteralText.Text(column, text),
        Guid guid => "'" + guid.ToString("D", System.Globalization.CultureInfo.InvariantCulture) + "'::uuid",
        DateTime time => "'" + SqlLiteralText.Timestamp(column, time) + "Z'::timestamptz",
        DateOnly date => "'" + SqlLiteralText.Date(date) + "'::date",
        TimeOnly time => "'" + SqlLiteralText.Time(column, time) + "'::time",
        byte[] bytes => "decode('" + SqlLiteralText.Hex(bytes) + "', 'hex')", // no backslash form: it would depend on standard_conforming_strings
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
            SpoStorageType.Guid or SpoStorageType.Int32 or SpoStorageType.Int64 when !part.Column.EnumFormat.IsText() => $"CAST({part.Expression} AS text)",
            _ => throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForColumn(part.Column.Name, part.Column.StorageType.ToString()),
        };
        // E strings, so the backslash means the same under every standard_conforming_strings setting.
        return $"COALESCE(replace(replace({text}, E'\\\\', E'\\\\\\\\'), '|', E'\\\\|'), E'\\\\N')";
    }));

    public string NullSafeEquals(string left, string right) => $"{left} IS NOT DISTINCT FROM {right}";

    public string NullSafeNotEquals(string left, string right) => $"{left} IS DISTINCT FROM {right}";

    // PostgreSQL uses no index for IS NOT DISTINCT FROM. The parameter is never NULL, so = with a NULL test means the same.
    public string IndexableEquals(string column, string parameter, SchemaColumn schema) => $"{column} IS NOT NULL AND {column} = {parameter}";

    // "C" keeps the header and its names ordinal.
    public string ListHeaderHas(string column, string prefix, string end, string items)
    {
        var text = $"{column} COLLATE \"C\"";
        var endAt = $"strpos({text}, {end})";
        var header = $"substr({text}, length({prefix}) + 1, greatest(0, {endAt} - length({prefix}) - 1))";
        var has = $"EXISTS (SELECT 1 FROM jsonb_array_elements_text(CAST({items} AS jsonb)) AS denied(name) WHERE strpos(',' || {header} || ',', ',' || denied.name || ',') > 0)";
        return $"(CASE WHEN {column} IS NULL OR left({text}, length({prefix})) <> {prefix} THEN 0 WHEN {endAt} = 0 THEN 1 WHEN {has} THEN 1 ELSE 0 END = 1)";
    }

    public string StringMatch(SpoStringMatchKind kind, string column, string text)
    {
        // String matching uses strpos, left and right with COLLATE "C", so it is ordinal and wildcard-free (D-45, D-61).
        var test = kind switch
        {
            SpoStringMatchKind.StartsWith => $"left({column}, length({text})) COLLATE \"C\" = ({text}) COLLATE \"C\"",
            SpoStringMatchKind.EndsWith => $"right({column}, length({text})) COLLATE \"C\" = ({text}) COLLATE \"C\"",
            _ => $"strpos({column} COLLATE \"C\", {text} COLLATE \"C\") > 0",
        };
        return $"({column} IS NOT NULL AND {test})";
    }

    // As text (a citext column compares without case whatever its collation) under "C", which is deterministic and bytewise, whatever
    // collation (a nondeterministic case-insensitive one included) the column declares. format('%s') writes the stored value through
    // its output function: a cast to text drops the padding of a fixed-width character column, which the name read at activation keeps.
    // A NULL column would give an empty text, which an empty name matches: its own guard keeps those rows out, as the activation does.
    public string OrdinalTextIn(string column, IReadOnlyList<string> literals) =>
        $"""({column} IS NOT NULL AND format('%s', {column}) COLLATE "C" IN ({string.Join(", ", literals)}))""";

    public string DerivedTable(string select) => $"({select}) AS t";

    // PostgreSQL sorts NULL as the largest value, the opposite of the contract, so both ends are stated (D-61).
    // Collatable text columns use COLLATE "C" in the ORDER BY expression so ordinal sorting does not depend on database or table DDL collation (D-61).
    // A column with a FrankenSPO collation orders by it (card P1.F18.20, D-154).
    // A key that cannot be NULL gets plain ASC/DESC: the same rows in the same order, and the planner can use an index (indexes are ASC NULLS LAST,
    // and a sort with NULLS FIRST does not match them). The caller marks a column read through a LEFT JOIN or an optional level as nullable.
    public string OrderingKey(string column, SchemaColumn schema, bool descending) =>
        (IsCollatable(schema) ? $"{column} COLLATE {PostgreSqlCollations.Of(schema)}" : column) + Direction(schema, descending);

    private static string Direction(SchemaColumn schema, bool descending) =>
        schema.IsNullable ? (descending ? " DESC NULLS LAST" : " ASC NULLS FIRST") : (descending ? " DESC" : " ASC");

    // D-154, card P1.F18.20: an order by a culture names the ICU collation the schema has for it (the translator refused any the model does
    // not declare, so it exists). Only a FrankenSPO collation name of a text column is taken; any other is refused, never quoted into SQL.
    public string OrderingKey(string column, SchemaColumn schema, bool descending, string collation) =>
        OrderingOperand(column, schema, collation) + Direction(schema, descending);

    // Card P1.F18.4: what ORDER BY sorts by, without the direction; a keyset comparison uses the same operand, so it agrees with the order.
    public string OrderingOperand(string column, SchemaColumn schema, string? collation)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (collation is null)
            return IsCollatable(schema) ? $"{column} COLLATE {PostgreSqlCollations.Of(schema)}" : column;
        ArgumentException.ThrowIfNullOrEmpty(collation);
        if (schema.StorageType != SpoStorageType.String || Frelis.SPO.Core.Text.TextCollation.TryResolveSqlName(collation, invariantGlobalization: false) is not { } known
            || !string.Equals(known.SqlName, collation, StringComparison.Ordinal))
            throw new ArgumentException("The collation is not a Frelis SPO collation of a text column.", nameof(collation));
        return $"{column} COLLATE {QuoteIdentifier(known.SqlName)}";
    }

    public bool SupportsRowValueComparison => true;

    public string OrderingKey(string column, bool descending) =>
        column + (descending ? " DESC NULLS LAST" : " ASC NULLS FIRST");

    public string AverageArgument(string column, SchemaColumn schema) =>
        schema.StorageType is SpoStorageType.Int32 or SpoStorageType.Int64
            ? $"{column}::double precision"
            : column;

    // SUM(bigint) is numeric in PostgreSQL; casting back reads as a 64-bit integer and fails with an out-of-range error where LINQ throws OverflowException.
    public string SumExpression(string column, SchemaColumn schema) =>
        schema.StorageType == SpoStorageType.Int64 ? $"SUM({column})::bigint" : $"SUM({column})";

    public bool IsComparable(SchemaColumn column) => column.StorageType != SpoStorageType.Binary;

    public string Paging(int? skip, int? take, Func<object, string> addParameter)
    {
        var sql = take is { } limit ? " LIMIT " + addParameter(limit) : string.Empty;
        return skip is { } offset ? sql + " OFFSET " + addParameter(offset) : sql;
    }

    /// <summary>The largest length PostgreSQL takes for <c>varchar(n)</c>; a longer declared length stays <c>text</c> and relies on the value check.</summary>
    internal const int MaxVarcharLength = 10_485_760;

    /// <summary>The type as <c>information_schema.columns.data_type</c> reports it; the same text is valid in DDL.</summary>
    public string ColumnType(SchemaColumn column) => column.EnumFormat.IsText() ? "text" : column.StorageType switch
    {
        SpoStorageType.Boolean => "boolean",
        SpoStorageType.Int32 => "integer",
        SpoStorageType.Int64 => "bigint",
        SpoStorageType.Double => "double precision",
        SpoStorageType.Decimal => column is { Precision: { } precision, Scale: { } scale } ? FormattableString.Invariant($"numeric({precision},{scale})") : "numeric",
        // D-130: a declared length is varchar(n). It counts characters, never more than the UTF-16 units the value check counts.
        SpoStorageType.String => column.MaxLength is { } length && length <= MaxVarcharLength ? FormattableString.Invariant($"character varying({length})") : "text",
        SpoStorageType.DateTime or SpoStorageType.DateTimeOffset => "timestamp with time zone",
        // D-153: a storage format applies only where the provider has no native type; a Guid is always uuid here.
        SpoStorageType.Guid => "uuid",
        SpoStorageType.Binary => "bytea",
        SpoStorageType.DateOnly => "date",
        SpoStorageType.TimeOnly => "time without time zone",
        _ => throw new ArgumentOutOfRangeException(nameof(column)),
    };

    public string RenderCreateTable(SchemaTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return RenderCreateTable(table, null, null);
    }

    /// <summary>
    /// Renders the CREATE TABLE statement. PostgreSQL needs a referenced table to exist, so with <paramref name="created"/> a foreign key to a table not created yet
    /// is not inlined but added to <paramref name="deferred"/> as an ALTER TABLE statement to run once every table exists. Without it every key is inlined.
    /// The table's plain indexes (reference columns, D-83) are separate statements and go to <paramref name="deferred"/> too; a caller
    /// that passes none (the history table, a migration's CREATE TABLE) has a table without them.
    /// </summary>
    internal string RenderCreateTable(SchemaTable table, ISet<string>? created, List<string>? deferred)
    {
        var sql = new StringBuilder("CREATE TABLE ").Append(QuoteTable(table.Name)).Append(" (");
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];
            if (i > 0) sql.Append(", ");
            sql.Append(QuoteIdentifier(column.Name)).Append(' ').Append(ColumnType(column));
            if (IsCollatable(column)) sql.Append(" COLLATE ").Append(PostgreSqlCollations.Of(column));
            // D-135: BY DEFAULT, so rows an administrator or an import writes may still name their key.
            if (column.IsGenerated) sql.Append(" GENERATED BY DEFAULT AS IDENTITY");
            if (!column.IsNullable) sql.Append(" NOT NULL");
            if (column.DefaultExpression is { } expression) sql.Append(" DEFAULT ").Append(ColumnDefaultSql.Parenthesized(expression));
        }
        if (table.PrimaryKey.Count > 0)
            sql.Append(", PRIMARY KEY (").Append(string.Join(", ", table.PrimaryKey.Select(QuoteIdentifier))).Append(')');
        // D-135: beside a tenant column the key is two columns; the generated one stays unique on its own.
        foreach (var column in table.Columns)
            if (column.IsGenerated && (table.PrimaryKey.Count != 1 || table.PrimaryKey[0] != column.Name))
                sql.Append(", UNIQUE (").Append(QuoteIdentifier(column.Name)).Append(')');
        foreach (var unique in table.UniqueKeys)
            sql.Append(", UNIQUE (").Append(string.Join(", ", unique.Select(QuoteIdentifier))).Append(')');
        foreach (var key in table.ForeignKeys)
        {
            var constraint = $"CONSTRAINT {QuoteIdentifier(key.Name ?? SchemaNames.ForeignKey(table.Name, key.Columns, IdentifierLimit))} FOREIGN KEY ({string.Join(", ", key.Columns.Select(QuoteIdentifier))}) REFERENCES {QuoteTable(key.ReferencedTable)} ({string.Join(", ", key.ReferencedColumns.Select(QuoteIdentifier))})";
            if (created is null || deferred is null || string.Equals(key.ReferencedTable, table.Name, StringComparison.OrdinalIgnoreCase) || created.Contains(key.ReferencedTable))
                sql.Append(", ").Append(constraint);
            else
                deferred.Add($"ALTER TABLE {QuoteTable(table.Name)} ADD {constraint}");
        }
        deferred?.AddRange(RenderCreateIndexes(table));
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
        var sql = $"CREATE {(unique ? "UNIQUE " : string.Empty)}INDEX {QuoteIdentifier(name)} ON {QuoteTable(table)} ({string.Join(", ", columns.Select(QuoteIdentifier))})";
        return condition is null ? sql : sql + " WHERE " + RenderIndexCondition(condition);
    }

    /// <summary>The condition of an index as PostgreSQL takes it.</summary>
    internal string RenderIndexCondition(SchemaIndexCondition condition) => SchemaIndexCheck.Render(condition, QuoteIdentifier, "true", "false");

    /// <summary>
    /// The indexes of every named table of the current schema that are not primary keys, in one catalog query: table, index, unique,
    /// the condition as the catalog prints it (null for none), and the ordered key columns and their collations.
    /// <paramref name="namesMarker"/> is one <c>text[]</c> parameter, so the statement never holds a name.
    /// </summary>
    /// <remarks>An expression key has an empty column name. Included columns are outside the index keys.</remarks>
    public string DescribeIndexes(string namesMarker) => DescribeIndexes(namesMarker, qualified: false);

    // D-135: with a table in a named schema among the names, a table is matched and named by its key schema.table; otherwise the
    // statement is the one a model without schemas always sent.
    internal string DescribeIndexes(string namesMarker, bool qualified) =>
        $"SELECT {CatalogKey("t", namesMarker, qualified)}, i.relname::text, CASE WHEN x.indisunique THEN 1 ELSE 0 END, pg_get_expr(x.indpred, x.indrelid), " +
        "keys.column_names, keys.expected_collations, keys.index_collations " +
        "FROM pg_index x JOIN pg_class t ON t.oid = x.indrelid JOIN pg_class i ON i.oid = x.indexrelid " +
        "CROSS JOIN LATERAL (SELECT " +
        "array_agg(COALESCE(a.attname::text, '') ORDER BY k.ord) AS column_names, " +
        "array_agg(COALESCE(en.nspname::text || '.' || ec.collname::text, '') ORDER BY k.ord) AS expected_collations, " +
        "array_agg(COALESCE(n.nspname::text || '.' || c.collname::text, '') ORDER BY k.ord) AS index_collations " +
        "FROM unnest(x.indkey::int2[], x.indcollation::oid[]) WITH ORDINALITY AS k(attnum, collation_oid, ord) " +
        "LEFT JOIN pg_attribute a ON a.attrelid = x.indrelid AND a.attnum = k.attnum " +
        "LEFT JOIN pg_collation ec ON ec.oid = a.attcollation AND a.attcollation <> k.collation_oid " +
        "LEFT JOIN pg_namespace en ON en.oid = ec.collnamespace " +
        "LEFT JOIN pg_collation c ON ec.oid IS NOT NULL AND c.oid = k.collation_oid " +
        "LEFT JOIN pg_namespace n ON n.oid = c.collnamespace " +
        "WHERE k.ord <= x.indnkeyatts) AS keys " +
        $"WHERE {CatalogMatch("t", $"{namesMarker}::text[]", qualified)} AND NOT x.indisprimary";

    /// <summary>
    /// The foreign keys of every named table of the current schema in one catalog statement (card P1.F10.3a): table, referred table,
    /// and the columns and referred columns in key order, each joined by commas (an identifier holds no comma). The names are one
    /// <c>text[]</c> parameter.
    /// </summary>
    public string DescribeForeignKeys(string namesMarker) => DescribeForeignKeys(namesMarker, qualified: false);

    // referredMarker names every table of the model: a referred table need not have a foreign key of its own, so it is not among the names.
    internal string DescribeForeignKeys(string namesMarker, bool qualified, string? referredMarker = null) =>
        $"SELECT {CatalogKey("t", namesMarker, qualified)}, {CatalogKey("r", referredMarker ?? namesMarker, qualified)}, " +
        "array_to_string(ARRAY(SELECT a.attname::text FROM unnest(c.conkey) WITH ORDINALITY AS k(attnum, ord) " +
        "JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum ORDER BY k.ord), ','), " +
        "array_to_string(ARRAY(SELECT a.attname::text FROM unnest(c.confkey) WITH ORDINALITY AS k(attnum, ord) " +
        "JOIN pg_attribute a ON a.attrelid = c.confrelid AND a.attnum = k.attnum ORDER BY k.ord), ',') " +
        "FROM pg_constraint c JOIN pg_class t ON t.oid = c.conrelid JOIN pg_class r ON r.oid = c.confrelid " +
        $"WHERE c.contype = 'f' AND {CatalogMatch("t", $"{namesMarker}::text[]", qualified)}";

    // The schema-qualified key of the catalog row of pg_class under the alias. Names only ever reach these texts as parameters.
    private static string CatalogQualified(string alias) =>
        $"((SELECT s.nspname::text FROM pg_namespace s WHERE s.oid = {alias}.relnamespace) || '.' || {alias}.relname::text)";

    private static string CatalogKey(string alias, string namesMarker, bool qualified) => qualified
        ? $"CASE WHEN {CatalogQualified(alias)} = ANY({namesMarker}::text[]) THEN {CatalogQualified(alias)} ELSE {alias}.relname::text END"
        : $"{alias}.relname::text";

    private static string CatalogMatch(string alias, string names, bool qualified)
    {
        var own = $"{alias}.relnamespace = to_regnamespace(current_schema()) AND {alias}.relname::text = ANY({names})";
        return qualified ? $"(({own}) OR {CatalogQualified(alias)} = ANY({names}))" : own;
    }

    /// <summary>The tables of the named schemas, each as its key <c>schema.table</c>; the schema names are one <c>text[]</c> parameter.</summary>
    internal static string ListSchemaTables(string schemasMarker) =>
        $"SELECT table_schema::text || '.' || table_name::text FROM information_schema.tables WHERE table_schema = ANY({schemasMarker}::text[]) AND table_type = 'BASE TABLE'";

    internal string RenderCreateSchema(string schema) => "CREATE SCHEMA IF NOT EXISTS " + QuoteIdentifier(schema);

    private static bool IsCollatable(SchemaColumn column) =>
        column.StorageType == SpoStorageType.String
        || column.EnumFormat.IsText();

    public string ListTables() =>
        "SELECT table_name::text FROM information_schema.tables WHERE table_schema = current_schema() AND table_type = 'BASE TABLE'";

    /// <summary>Describes one table of the current schema; the name is a parameter.</summary>
    public string DescribeTable(string tableMarker) => DescribeTablesCore($"ARRAY[{tableMarker}]::text[]");

    /// <summary>
    /// Describes every named table of the current schema in one catalog query (PERF-02). <paramref name="namesMarker"/> is one
    /// parameter holding a <c>text[]</c> of table names, so the statement is the same for any number of tables and never holds a name.
    /// </summary>
    /// <remarks>
    /// One row per column: table, column, type, not-null, has-default and the position in the primary key (0 if none). The type is
    /// <c>information_schema.columns.data_type</c> (the base type of a domain, <c>numeric(p,s)</c> with a precision, and
    /// <c>character varying(n)</c> with a length), so the
    /// comparison with the model is unchanged. A default is counted only for a column that is neither identity nor generated, as
    /// <c>information_schema</c> reports it.
    /// </remarks>
    public string DescribeTables(string namesMarker) => DescribeTablesCore($"{namesMarker}::text[]");

    /// <summary>
    /// The columns of the named tables of the current schema whose value the database generates (D-135): identity columns, and columns
    /// with a sequence default, which is what <c>serial</c> is. One row per column: table and column. <paramref name="namesMarker"/> is one
    /// <c>text[]</c> parameter, so the statement never holds a name.
    /// </summary>
    public string DescribeGeneratedColumns(string namesMarker) => DescribeGeneratedColumns(namesMarker, qualified: false);

    // D-135: as DescribeTables, a table in a named schema is matched and named by its key.
    internal string DescribeGeneratedColumns(string namesMarker, bool qualified) =>
        $"SELECT {CatalogKey("c", namesMarker, qualified)}, a.attname::text FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid " +
        $"WHERE {CatalogMatch("c", $"{namesMarker}::text[]", qualified)} AND c.relkind IN ('r', 'p') AND a.attnum > 0 AND NOT a.attisdropped " +
        "AND (a.attidentity <> '' OR EXISTS (SELECT 1 FROM pg_attrdef d " +
        "WHERE d.adrelid = a.attrelid AND d.adnum = a.attnum AND pg_get_expr(d.adbin, d.adrelid) LIKE 'nextval(%'))";

    internal static string DescribeTables(string namesMarker, bool qualified, bool readDefaults = false) =>
        DescribeTablesCore($"{namesMarker}::text[]", qualified, readDefaults);

    // Catalog columns use the same ordinal for a primary key in both CheckOnly and tooling; INCLUDE columns are not key positions.
    internal const string CatalogPrimaryKeyPosition =
        "COALESCE((SELECT k.position FROM pg_index i, unnest(i.indkey::int2[]) WITH ORDINALITY AS k(attnum, position) " +
        "WHERE i.indrelid = c.oid AND i.indisprimary AND k.position <= i.indnkeyatts AND k.attnum = a.attnum), 0) ";

    private static string DescribeTablesCore(string namesExpression, bool qualified = false, bool readDefaults = false) =>
        (qualified
            ? $"SELECT CASE WHEN {CatalogQualified("c")} = ANY({namesExpression}) THEN {CatalogQualified("c")} ELSE c.relname::text END AS spo_table, a.attname::text, "
            : "SELECT c.relname::text, a.attname::text, ") +
        "CASE WHEN bt.typname = 'numeric' AND a.atttypmod > 4 " +
        "THEN 'numeric(' || ((a.atttypmod - 4) >> 16) || ',' || ((a.atttypmod - 4) & 65535) || ')' " +
        "WHEN bt.typname = 'varchar' AND a.atttypmod > 4 THEN 'character varying(' || (a.atttypmod - 4) || ')' " +
        "WHEN bt.typname = 'bpchar' AND a.atttypmod > 4 THEN 'character(' || (a.atttypmod - 4) || ')' " +
        "WHEN bt.typname = 'timestamp' AND a.atttypmod >= 0 THEN format_type(bt.oid, a.atttypmod) " +
        "ELSE format_type(bt.oid, NULL) END " +
        // D-154 (card P1.F18.20): a FrankenSPO collation is part of the type text, as the model's expected type writes it.
        "|| COALESCE((SELECT ' COLLATE \"' || co.collname || '\"' FROM pg_collation co WHERE co.oid = a.attcollation AND co.collname LIKE 'spo\\_%'), ''), " +
        "CASE WHEN a.attnotnull THEN 1 ELSE 0 END, " +
        "CASE WHEN a.attidentity = '' AND a.attgenerated = '' AND EXISTS (SELECT 1 FROM pg_attrdef d WHERE d.adrelid = a.attrelid AND d.adnum = a.attnum) " +
        "THEN 1 ELSE 0 END, " +
        CatalogPrimaryKeyPosition +
        (readDefaults ? ", (SELECT pg_get_expr(d.adbin, d.adrelid) FROM pg_attrdef d WHERE d.adrelid = a.attrelid AND d.adnum = a.attnum) " : "") +
        "FROM pg_attribute a " +
        "JOIN pg_class c ON c.oid = a.attrelid " +
        "JOIN pg_namespace n ON n.oid = c.relnamespace " +
        "JOIN pg_type t ON t.oid = a.atttypid " +
        "JOIN pg_type bt ON bt.oid = COALESCE(NULLIF(t.typbasetype, 0), t.oid) " +
        "WHERE c.relkind IN ('r', 'p') AND a.attnum > 0 AND NOT a.attisdropped " +
        (qualified
            ? $"AND ((n.nspname = current_schema() AND c.relname::text = ANY({namesExpression})) OR {CatalogQualified("c")} = ANY({namesExpression})) " +
                "ORDER BY 1, a.attnum"
            : $"AND n.nspname = current_schema() AND c.relname::text = ANY({namesExpression}) " +
                "ORDER BY c.relname::text, a.attnum");

    // D-86: 55P03 lock_not_available (a lock_timeout that ran out, NOWAIT on a locked row), 40P01 deadlock_detected,
    // 40001 serialization_failure.
    public Exception? MapLockError(Exception exception) => (exception as PostgresException)?.SqlState switch
    {
        PostgresErrorCodes.LockNotAvailable => new SpoLockTimeoutException(exception),
        PostgresErrorCodes.DeadlockDetected => new SpoDeadlockException(exception),
        PostgresErrorCodes.SerializationFailure => new SpoSerializationException(exception),
        _ => null,
    };

    // Card P1.F23.5: connection errors that go away by themselves, from the SQLSTATE list of PostgreSQL. Refused before anything was sent (BeforeSend): 57P03
    // cannot_connect_now (the server is starting or recovering), 53300 too_many_connections, 08001 sqlclient_unable_to_establish_sqlconnection and 08004
    // sqlserver_rejected_establishment_of_sqlconnection. Possibly in the middle of a statement (AfterSend): the other class 08 states, 57P01 admin_shutdown and 57P02
    // crash_shutdown. A driver exception without a server answer is a lost connection when its cause is an I/O error (AfterSend) or a socket that could not reach the
    // server (BeforeSend: nothing was sent). A timeout is not mapped: a command that ran too long is not a connection error. Lock, deadlock and serialization errors
    // keep their own types (MapLockError, which is asked first).
    public Exception? MapTransientError(Exception exception)
    {
        if (exception is PostgresException { SqlState: { } state })
        {
            return state switch
            {
                PostgresErrorCodes.CannotConnectNow or PostgresErrorCodes.TooManyConnections or PostgresErrorCodes.SqlClientUnableToEstablishSqlConnection
                    or PostgresErrorCodes.SqlServerRejectedEstablishmentOfSqlConnection => new SpoTransientException(exception, SpoTransientPhase.BeforeSend),
                PostgresErrorCodes.ConnectionException or PostgresErrorCodes.ConnectionDoesNotExist or PostgresErrorCodes.ConnectionFailure
                    or PostgresErrorCodes.TransactionResolutionUnknown or PostgresErrorCodes.AdminShutdown or PostgresErrorCodes.CrashShutdown
                    => new SpoTransientException(exception, SpoTransientPhase.AfterSend),
                _ => null,
            };
        }
        if (exception is not NpgsqlException { InnerException: { } cause })
            return null;
        return cause switch
        {
            SocketException => new SpoTransientException(exception, SpoTransientPhase.BeforeSend),
            IOException => new SpoTransientException(exception, SpoTransientPhase.AfterSend),
            _ => null,
        };
    }

    // Card P1.F23.5c: a connection that could not be opened. Nothing of a request was sent, so the phase is BeforeSend: the server states of
    // MapTransientError, and a driver error caused by the socket, the stream or a time-out (the connect time-out is no command time-out).
    // A wrong password, a missing database or right and a failed TLS handshake stay the driver's error.
    internal static SpoTransientException? MapOpenError(Exception exception)
    {
        var unreachable = exception switch
        {
            PostgresException => Instance.MapTransientError(exception) is not null,
            NpgsqlException { InnerException: SocketException or IOException or TimeoutException } => true,
            _ => false,
        };
        return unreachable ? new SpoTransientException(exception, SpoTransientPhase.BeforeSend) : null;
    }

    // Class 22 of the SQLSTATE list: data exceptions (numeric value out of range, invalid text representation, string data right truncation).
    public bool IsRowDataError(Exception exception) => exception is PostgresException { SqlState: { } state } && state.StartsWith("22", StringComparison.Ordinal);

    public Exception? MapValueError(Exception exception, string? defaultTable = null) => ValueError(exception, defaultTable);

    // As on SQL Server, only the SQLSTATE selects the error. The message never includes the provider's text or values.
    internal static SpoValueException? ValueError(Exception exception, string? table) => exception switch
    {
        PostgresException { SqlState: PostgresErrorCodes.StringDataRightTruncation } => SpoValueException.ValueTooLong(table, innerException: exception),
        PostgresException { SqlState: PostgresErrorCodes.NumericValueOutOfRange or PostgresErrorCodes.InvalidDatetimeFormat or PostgresErrorCodes.DatetimeFieldOverflow }
            => SpoValueException.ProviderValueOutOfRange(table, exception),
        _ => null,
    };

    // An out-of-range value in a read. With a SUM in the statement it is what LINQ's Sum throws, otherwise the value error of a write.
    // A null table means the statement is not a read of a query, and nothing is mapped.
    internal static Exception? QueryError(PostgresException exception, string statement, string? table) =>
        table is null || exception.SqlState != PostgresErrorCodes.NumericValueOutOfRange ? null
        : SqlRenderer.AddsUp(statement) ? new OverflowException(exception.Message, exception)
        : ValueError(exception, table);

    public SpoConstraintViolationException? MapConstraintViolation(Exception exception, string? defaultTable = null, string? entity = null, IReadOnlyList<string>? primaryKey = null)
    {
        if (exception is not PostgresException postgresEx)
            return null;

        var sqlState = postgresEx.SqlState;
        if (sqlState is null || !sqlState.StartsWith("23", StringComparison.Ordinal))
            return null;

        var table = postgresEx.TableName ?? defaultTable;
        // D-135: the server names a table and its schema apart; a table of the model in a named schema is reported by its key.
        if (postgresEx.TableName is { } named && postgresEx.SchemaName is { } schema && string.Equals(defaultTable, schema + "." + named, StringComparison.Ordinal))
            table = defaultTable;
        var constraint = postgresEx.ConstraintName;
        IReadOnlyList<string>? columns = postgresEx.ColumnName is not null ? [postgresEx.ColumnName] : null;
        // A unique violation names only the constraint; the table's own primary key gets PostgreSQL's default name (D-110). Under any other
        // name (a table renamed by a migration keeps its old constraint name) the columns stay unknown.
        if (columns is null && sqlState == "23505" && primaryKey is { Count: > 0 } && constraint is not null && postgresEx.TableName is { } violated
            && string.Equals(constraint, DefaultPrimaryKeyName(violated), StringComparison.Ordinal))
            columns = primaryKey;

        return sqlState switch
        {
            "23505" => new SpoUniqueViolationException(
                innerException: postgresEx,
                table: table,
                constraint: constraint,
                columns: columns,
                entity: entity),
            "23503" => new SpoForeignKeyViolationException(
                innerException: postgresEx,
                table: table,
                constraint: constraint,
                columns: columns,
                entity: entity),
            "23502" => new SpoNotNullViolationException(
                innerException: postgresEx,
                table: table,
                constraint: constraint,
                columns: columns,
                entity: entity),
            "23514" => new SpoCheckViolationException(
                innerException: postgresEx,
                table: table,
                constraint: constraint,
                columns: columns,
                entity: entity),
            _ => null,
        };
    }

    /// <summary>
    /// Maps PostgreSQL's refusal of an index entry that is too long (SQLSTATE 54000, about 2700 bytes for a btree entry) on the table's
    /// own primary key to the typed "key too long" error (SPO1084); null for anything else.
    /// </summary>
    /// <remarks>Only the primary key under PostgreSQL's default name is mapped: an application's own index stays the application's error.</remarks>
    internal static SpoValueException? MapKeyTooLong(PostgresException exception, SchemaTable table)
    {
        if (exception.SqlState != PostgresErrorCodes.ProgramLimitExceeded || table.PrimaryKey.Count == 0)
            return null;
        return string.Equals(exception.ConstraintName, DefaultPrimaryKeyName(exception.TableName ?? QualifiedName.Bare(table.Name)), StringComparison.Ordinal)
            ? SpoValueException.KeyTooLong(table.Name, table.PrimaryKey[0])
            : null;
    }

    // PostgreSQL's name for an unnamed primary key: "<table>_pkey", the table name cut on a character boundary so that the whole name fits
    // in 63 bytes (NAMEDATALEN - 1).
    internal static string DefaultPrimaryKeyName(string table)
    {
        const string suffix = "_pkey";
        var (bytes, length) = (0, 0);
        foreach (var rune in table.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > IdentifierLimit - suffix.Length)
                break;
            bytes += rune.Utf8SequenceLength;
            length += rune.Utf16SequenceLength;
        }
        return table[..length] + suffix;
    }
}
