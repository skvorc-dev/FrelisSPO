using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Resources;
using Frelis.SPO.Provider.SqlServer.Schema;

namespace Frelis.SPO.Provider.SqlServer.Sql;

/// <summary>The SQL Server (Transact-SQL) dialect: identifier quoting, markers, paging and comparison forms (card P1.F12.4).</summary>
/// <remarks>
/// <para>Identifiers are validated by <see cref="SqlIdentifier"/> and quoted with brackets; tables are qualified with the provider's
/// schema. Every value is a parameter.</para>
/// <para>SQL Server has no boolean expressions outside predicates and no row values, so every predicate is written two-valued without
/// wrapping it in a function, a constant predicate is a comparison of constants, and a list of composite keys is expanded.</para>
/// <para>Text is compared ordinally through the binary collation of the columns. SQL Server's <c>=</c> ignores trailing spaces, so a
/// text equality also compares the length in bytes; a text match uses <c>LIKE</c> with every special character escaped.</para>
/// <para>NULL sorts lowest on SQL Server, which is the order the contract asks for (D-61), so ORDER BY needs no NULL clause.</para>
/// </remarks>
internal sealed class SqlServerDialect(string schema) : ISqlDialect
{
    /// <summary>SQL Server's identifier limit.</summary>
    public const int IdentifierLimit = SqlServerProvider.IdentifierLimit;

    /// <summary>SQL Server allows 2 100 parameters per command; two are kept free for what the driver adds.</summary>
    public const int ParameterLimit = SqlServerProvider.ParameterLimit;

    private const string LikeEscape = "\\";

    private readonly string quotedSchema = "[" + new SqlIdentifier(schema, IdentifierLimit).Value + "]";

    public string ConcatText(string left, string right) => $"CONCAT(CAST({left} AS nvarchar(max)), CAST({right} AS nvarchar(max)))";

    public bool SupportsWiderScalarAliases => true;

    public string ScalarFunction(SpoScalarFunction function, string operand, SchemaColumn column, string? trimCharacters)
    {
        if (column.ExistingStorage?.Kind == ExistingColumnKind.DateTimeOffset)
            operand = $"SWITCHOFFSET({operand}, '+00:00')";
        return function switch
        {
            SpoScalarFunction.ToUpper => $"(UPPER({operand} COLLATE Latin1_General_100_CI_AS_SC) COLLATE Latin1_General_100_BIN2)",
            SpoScalarFunction.ToLower => $"(LOWER({operand} COLLATE Latin1_General_100_CI_AS_SC) COLLATE Latin1_General_100_BIN2)",
            SpoScalarFunction.Length => $"CAST(DATALENGTH(CAST({operand} AS nvarchar(max))) / 2 AS int)",
            SpoScalarFunction.Trim => $"TRIM({trimCharacters} FROM {operand} COLLATE Latin1_General_100_BIN2)",
            SpoScalarFunction.Date => $"CAST(CAST({operand} AS date) AS datetime2(6))",
            SpoScalarFunction.Year => $"DATEPART(year, {operand})",
            SpoScalarFunction.Month => $"DATEPART(month, {operand})",
            SpoScalarFunction.Day => $"DATEPART(day, {operand})",
            SpoScalarFunction.Hour => $"DATEPART(hour, {operand})",
            SpoScalarFunction.Minute => $"DATEPART(minute, {operand})",
            SpoScalarFunction.Second => $"DATEPART(second, {operand})",
            _ => throw Core.Query.SpoQueryNotSupportedException.ForOperator(function.ToString()),
        };
    }

    public int MaxIdentifierLength => IdentifierLimit;

    public int MaxParameters => ParameterLimit;

    // The database collation is binary (an activation check), so names keep their case and compare ordinally.
    public StringComparer NameComparer => StringComparer.Ordinal;

    public string FoldName(string name) => name;

    // SqlIdentifier allows no bracket, quote or space, so nothing inside the brackets needs escaping.
    public string QuoteIdentifier(string identifier) => "[" + new SqlIdentifier(identifier, MaxIdentifierLength).Value + "]";

    public string QuoteTable(string table) => QualifiedName.SchemaOf(table) is { } explicitSchema
        ? QuoteIdentifier(explicitSchema) + "." + QuoteIdentifier(QualifiedName.Bare(table))
        : quotedSchema + "." + QuoteIdentifier(table);

    public string QualifiedColumn(string alias, string column) => QuoteIdentifier(alias) + "." + QuoteIdentifier(column);

    public string AliasedTable(string table, string alias) => QuoteTable(table) + " AS " + QuoteIdentifier(alias);

    public string ParameterMarker(int index) => Marker(index);

    /// <summary>Cached parameter markers, indexed by parameter position and shared by every instance.</summary>
    private static readonly string[] Markers = [.. Enumerable.Range(0, 128).Select(static i => "@p" + i)];

    public static string Marker(int index) => (uint)index < (uint)Markers.Length ? Markers[index] : "@p" + index;

    // There is no boolean literal: a constant predicate is a comparison of constants.
    public string BooleanLiteral(bool value) => value ? "(1 = 1)" : "(1 = 0)";

    /// <inheritdoc />
    /// <remarks>
    /// The provider's renderer hands every value over bound to its column (<see cref="Data.SqlServerBound"/>); the literal is of the stored value
    /// inside. Every literal carries its type, so the server never guesses it from the context.
    /// </remarks>
    public string Literal(SchemaColumn column, object? stored) => stored switch
    {
        Data.SqlServerBound bound => Literal(column, bound.Value),
        null or DBNull => "NULL",
        bool flag => flag ? "CAST(1 AS bit)" : "CAST(0 AS bit)",
        int number => SqlLiteralText.Integer(column, number),
        long number => number is >= int.MinValue and <= int.MaxValue ? SqlLiteralText.Integer(column, number) : "CAST(" + SqlLiteralText.Integer(column, number) + " AS bigint)",
        short or byte => SqlLiteralText.Integer(column, stored),
        double number => "CAST(" + SqlLiteralText.Float(column, number) + " AS float)",
        decimal number => "CAST(" + SqlLiteralText.Decimal(number) + " AS decimal(" + SqlLiteralText.Size(number).Precision + ", " + SqlLiteralText.Size(number).Scale + "))",
        // T-SQL drops a backslash that ends a line inside a string (line continuation): the text would change, so it is refused.
        string text => text.Contains("\\\n", StringComparison.Ordinal) || text.Contains("\\\r", StringComparison.Ordinal)
            ? throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForLiteral(column.Name)
            : SqlLiteralText.Text(column, text, "N"),
        Guid guid => "CONVERT(uniqueidentifier, '" + guid.ToString("D", System.Globalization.CultureInfo.InvariantCulture) + "')",
        DateTime time => "CAST('" + SqlLiteralText.Timestamp(column, time) + "' AS datetime2(6))",
        DateOnly date => "CAST('" + SqlLiteralText.Date(date) + "' AS date)",
        TimeOnly time => "CAST('" + SqlLiteralText.Time(column, time) + "' AS time(6))",
        byte[] bytes => "0x" + SqlLiteralText.Hex(bytes),
        _ => throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForLiteral(column.Name),
    };

    /// <inheritdoc />
    public string CreateView(string name, string select) => $"CREATE VIEW {QuoteTable(name)} AS {select}";

    /// <inheritdoc />
    public string DropView(string name) => $"DROP VIEW {QuoteTable(name)}";

    /// <inheritdoc />
    public string ViewKey(IReadOnlyList<(string Expression, SchemaColumn Column)> parts) => string.Join(" + N'|' + ", parts.Select(part =>
    {
        var text = part.Column.StorageType switch
        {
            SpoStorageType.String when !part.Column.EnumFormat.IsText() => $"(CAST({part.Expression} AS nvarchar(max)) COLLATE Latin1_General_100_BIN2)",
            SpoStorageType.Guid => GuidText(part.Expression),
            SpoStorageType.Int32 or SpoStorageType.Int64 when !part.Column.EnumFormat.IsText() => $"CAST({part.Expression} AS nvarchar(40))",
            _ => throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForColumn(part.Column.Name, part.Column.StorageType.ToString()),
        };
        return $"COALESCE(REPLACE(REPLACE({text}, N'\\', N'\\\\'), N'|', N'\\|'), N'\\N')";
    }));

    // The canonical text of a Guid column: SQL Server keeps the bytes in the stored arrangement of SqlServerGuids (so its order is the
    // order of the text), and a plain CAST would print that arrangement. The hex groups are moved back to the Guid's own text.
    private static string GuidText(string expression)
    {
        var hex = $"REPLACE(LOWER(CAST({expression} AS nchar(36))), N'-', N'')";
        string At(int start, int length) => $"SUBSTRING({hex}, {start}, {length})";
        return $"({At(21, 8)} + N'-' + {At(29, 4)} + N'-' + {At(17, 4)} + N'-' + {At(15, 2)} + {At(13, 2)} + N'-' + "
            + $"{At(11, 2)} + {At(9, 2)} + {At(7, 2)} + {At(5, 2)} + {At(3, 2)} + {At(1, 2)})";
    }

    public string NullSafeEquals(string left, string right) => $"{left} IS NOT DISTINCT FROM {right}";

    public string NullSafeNotEquals(string left, string right) => $"{left} IS DISTINCT FROM {right}";

    // = alone calls 'A' and 'A ' equal, and 0x01 and 0x0100 as well: SQL Server ignores trailing spaces in text and trailing 0x00 in binary.
    private static bool IgnoresTrailingPadding(SchemaColumn schema) =>
        (SqlServerIndexSizes.IsText(schema) && schema.ExistingStorage?.Kind != ExistingColumnKind.FixedText) || schema.StorageType == SpoStorageType.Binary;

    // The parameter is never NULL. For text and binary, = alone would hide the padding, so the byte lengths are compared as well; the
    // equality still lets the server seek an index. The NULL test keeps the predicate two-valued.
    public string NullSafeEquals(string left, string right, SchemaColumn schema) =>
        IgnoresTrailingPadding(schema)
            ? $"{left} IS NOT NULL AND {left} = {right} AND DATALENGTH({left}) = DATALENGTH({right})"
            : NullSafeEquals(left, right);

    public string NullSafeNotEquals(string left, string right, SchemaColumn schema) =>
        IgnoresTrailingPadding(schema)
            ? $"{left} IS NULL OR {left} <> {right} OR DATALENGTH({left}) <> DATALENGTH({right})"
            : NullSafeNotEquals(left, right);

    public string KeyEquals(string column, string parameter, SchemaColumn schema) =>
        IgnoresTrailingPadding(schema)
            ? $"{column} = {parameter} AND DATALENGTH({column}) = DATALENGTH({parameter})"
            : $"{column} = {parameter}";

    public string TwoValuedComparison(string column, string comparison, string parameter) =>
        $"({column} IS NOT NULL AND {column} {comparison} {parameter})";

    // SQL Server has no boolean values for COALESCE: both NULL tests come first, so the comparison is only reached with two values.
    public string TwoValuedColumnComparison(string left, string comparison, string right) =>
        $"({left} IS NOT NULL AND {right} IS NOT NULL AND {left} {comparison} {right})";

    // Text and binary: = alone ignores trailing padding, so the byte lengths are compared too; the NULL tests keep it two-valued.
    public string ColumnEquals(string left, string right, SchemaColumn schema) =>
        IgnoresTrailingPadding(schema)
            ? $"(({left} IS NULL AND {right} IS NULL) OR ({left} IS NOT NULL AND {right} IS NOT NULL AND {left} = {right} AND DATALENGTH({left}) = DATALENGTH({right})))"
            : NullSafeEquals(left, right);

    public string ColumnNotEquals(string left, string right, SchemaColumn schema) =>
        IgnoresTrailingPadding(schema) ? $"NOT {ColumnEquals(left, right, schema)}" : NullSafeNotEquals(left, right);

    public bool PadsKeyLists => true;

    public string KeyInList(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> markerRows) =>
        KeyInList(columns, markerRows, []);

    // One column that is not text is a plain IN list. Text needs its length compared per element, and SQL Server has no row values,
    // so those lists are written out: (a = @p0 AND b = @p1) OR (a = @p2 AND b = @p3).
    public string KeyInList(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> markerRows, IReadOnlyList<SchemaColumn> schema)
    {
        bool Text(int i) => i < schema.Count && IgnoresTrailingPadding(schema[i]);
        if (columns.Count == 1 && !Text(0))
            return $"{columns[0]} IN ({string.Join(", ", markerRows.Select(r => r[0]))})";

        var sql = new StringBuilder();
        for (var row = 0; row < markerRows.Count; row++)
        {
            if (row > 0)
                sql.Append(" OR ");
            sql.Append('(');
            for (var i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                    sql.Append(" AND ");
                var marker = markerRows[row][i];
                sql.Append(columns[i]).Append(" = ").Append(marker);
                if (Text(i))
                    sql.Append(" AND DATALENGTH(").Append(columns[i]).Append(") = DATALENGTH(").Append(marker).Append(')');
            }
            sql.Append(')');
        }
        return sql.ToString();
    }

    // Every uniqueidentifier parameter holds the arrangement of SqlServerGuids.
    public Guid ModelGuid(Guid stored) => SqlServerGuids.FromStored(stored);

    // Card P1.F5e.10b: OPENJSON reads each element into the column's type. Dates, times and decimals travel as text, so no floating point and no
    // local format is involved; bytes travel as base64. A float is refused: its text form is not promised to read back to the same bits.
    public JsonKeyList? KeyInJson(SchemaColumn column, IReadOnlyList<object> stored)
    {
        var values = stored.Select(static v => v is Data.SqlServerBound bound ? bound.Value : v).ToList();
        // A column mapped to an existing type: only the physical forms OPENJSON reads back exactly (see ExistingListType).
        if (column.ExistingStorage is { } existing && !ExistingListCarried(column, existing))
            return null;
        var longest = 0;
        var json = JsonKeyList.Write(values, (writer, value) =>
        {
            switch (value)
            {
                case bool flag:
                    writer.WriteBooleanValue(flag);
                    return true;
                case int number:
                    writer.WriteNumberValue(number);
                    return true;
                // The physical value of a mapped smallint or tinyint column.
                case short number:
                    writer.WriteNumberValue(number);
                    return true;
                case byte number:
                    writer.WriteNumberValue(number);
                    return true;
                case long number:
                    writer.WriteNumberValue(number);
                    return true;
                case string text:
                    longest = Math.Max(longest, text.Length);
                    return JsonKeyList.Text(writer, text);
                case byte[] data:
                    longest = Math.Max(longest, data.Length);
                    writer.WriteBase64StringValue(data);
                    return true;
                case decimal number:
                    writer.WriteStringValue(number.ToString(CultureInfo.InvariantCulture));
                    return true;
                case Guid id:
                    writer.WriteStringValue(id);
                    return true;
                case DateTime time:
                    writer.WriteStringValue(time.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture));
                    return true;
                case DateOnly date:
                    writer.WriteStringValue(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    return true;
                case TimeOnly time:
                    writer.WriteStringValue(time.ToString("HH:mm:ss.ffffff", CultureInfo.InvariantCulture));
                    return true;
                default:
                    return false;
            }
        });
        if (json is null || ElementType(column, longest) is not { } type)
            return null;
        // Card P1.F23.4: the text of a Guid list holds stored forms, so the log is told the model's values (a text-mapped Guid is already its text).
        if (column.StorageType == SpoStorageType.Guid && Core.Diagnostics.ValueMarks.Enabled && values.TrueForAll(static v => v is Guid))
            json = (string)Core.Diagnostics.ValueMarks.Typed(json, values.ConvertAll(v => (object)ModelGuid((Guid)v)));
        var padded = IgnoresTrailingPadding(column);
        // The element of a column with a culture collation takes the column's: two implicit collations would conflict. A Guid kept as text
        // accepts any collation of the column (the converter needs the canonical text, so case never tells values apart): its element takes the
        // database's, an explicit label that wins over the column's implicit one, so the comparison never fails on a collation conflict.
        var explicitCollation = SqlServerCollations.IsCollated(column) ? "COLLATE " + SqlServerCollations.Of(column)
            : column.ExistingStorage is not null && column.StorageType == SpoStorageType.Guid ? "COLLATE DATABASE_DEFAULT" : null;
        // The element is named so it never equals the column: inside the subquery an unqualified name binds to the innermost source, so a column
        // called like the element would compare the element with itself (a predicate that matches every row, also in a bulk update or delete).
        var alias = string.Equals(column.Name, "spo_value", StringComparison.OrdinalIgnoreCase) ? "spo_list_value" : "spo_value";
        var element = explicitCollation is null ? $"[{alias}]" : $"[{alias}] " + explicitCollation;
        return new JsonKeyList(json, (name, marker) =>
        {
            var list = $"OPENJSON({marker}) WITH ([{alias}] {type} '$')";
            // Text and binary: = alone ignores trailing padding, so the byte lengths are compared too, as for one parameter per value.
            if (padded)
                return $"EXISTS (SELECT 1 FROM {list} WHERE {name} = {element} AND DATALENGTH({name}) = DATALENGTH([{alias}]))";
            return explicitCollation is null
                ? $"{name} IN (SELECT [{alias}] FROM {list})"
                : $"EXISTS (SELECT 1 FROM {list} WHERE {name} = {element})";
        });
    }

    // A column mapped to an existing type goes as JSON where OPENJSON reads the physical value back exactly: integers (the element is as wide as
    // the model's type, never narrower than a value the query holds, so a value outside a narrow column matches nothing), exact decimals, text
    // (a Guid kept as text, 36 characters) and datetime2 of at most microseconds, which the text form of the elements carries. A datetime
    // rounds to 3.33 ms and a datetimeoffset keeps an offset: those stay one parameter per value.
    private static bool ExistingListCarried(SchemaColumn column, ExistingColumnStorage storage) => storage.Kind switch
    {
        ExistingColumnKind.Byte or ExistingColumnKind.Int16 or ExistingColumnKind.Int32 or ExistingColumnKind.Int64 => true,
        ExistingColumnKind.Decimal => column.Precision is not null,
        ExistingColumnKind.BoundedText or ExistingColumnKind.FixedText => true,
        ExistingColumnKind.Timestamp => storage.Size is null or <= 6,
        _ => false,
    };

    private static string? ElementType(SchemaColumn column, int longest)
    {
        // A mapped column: its physical form decides, not the model's type. Integers are read as bigint, which holds every value the
        // query has; the comparison widens the narrow column, so a value outside its range simply finds no row.
        if (column.ExistingStorage?.Kind is ExistingColumnKind.Byte or ExistingColumnKind.Int16 or ExistingColumnKind.Int32 or ExistingColumnKind.Int64)
            return "bigint";
        if (column.EnumFormat.IsText() || column.StorageType == SpoStorageType.String || column.ExistingStorage?.Kind is ExistingColumnKind.BoundedText or ExistingColumnKind.FixedText)
            return longest <= 4000 ? "nvarchar(4000)" : "nvarchar(max)";
        return column.StorageType switch
        {
            SpoStorageType.Boolean => "bit",
            SpoStorageType.Int32 => "int",
            SpoStorageType.Int64 => "bigint",
            SpoStorageType.Decimal => string.Create(CultureInfo.InvariantCulture,
                $"decimal({column.Precision ?? SqlServerActivationChecks.MaximumDecimalPrecision},{column.Scale ?? 0})"),
            SpoStorageType.Guid => "uniqueidentifier",
            SpoStorageType.DateTime or SpoStorageType.DateTimeOffset => "datetime2(6)",
            SpoStorageType.DateOnly => "date",
            SpoStorageType.TimeOnly => "time(6)",
            SpoStorageType.Binary => longest <= 8000 ? "varbinary(8000)" : "varbinary(max)",
            _ => null,
        };
    }

    // A binary collation keeps the header and its names ordinal. LEN works for the prefix because it has no trailing space.
    public string ListHeaderHas(string column, string prefix, string end, string items)
    {
        var text = $"{column} COLLATE {SqlServerActivationChecks.RequiredCollation}";
        var endAt = $"CHARINDEX({end}, {text})";
        var header = $"SUBSTRING({text}, LEN({prefix}) + 1, GREATEST(0, {endAt} - LEN({prefix}) - 1))";
        var has = $"EXISTS (SELECT 1 FROM OPENJSON({items}) AS denied WHERE CHARINDEX(N',' + denied.[value] + N',', N',' + {header} + N',') > 0)";
        return $"(CASE WHEN {column} IS NULL OR LEFT({text}, LEN({prefix})) <> {prefix} THEN 0 WHEN {endAt} = 0 THEN 1 WHEN {has} THEN 1 ELSE 0 END = 1)";
    }

    // LIKE with every special character of the value escaped, so the value matches literally; the binary collation makes it ordinal (D-45).
    public string StringMatch(SpoStringMatchKind kind, string column, string text) =>
        StringMatchCore(kind, column, column, text);

    // A match is ordinal (D-45) also on a column with a culture collation (card P1.F18.20, P1.F19.2b): apply the collation before rendering the literal so a literal containing "<column> LIKE " is never altered.
    public string StringMatch(SpoStringMatchKind kind, string column, string text, SchemaColumn schema) =>
        StringMatchCore(kind, column, SqlServerCollations.IsCollated(schema) ? $"{column} COLLATE {SqlServerActivationChecks.RequiredCollation}" : column, text);

    private static string StringMatchCore(SpoStringMatchKind kind, string column, string matchColumn, string text)
    {
        var literal = Escaped(text);
        var pattern = kind switch
        {
            SpoStringMatchKind.StartsWith => $"{literal} + N'%'",
            SpoStringMatchKind.EndsWith => $"N'%' + {literal}",
            _ => $"N'%' + {literal} + N'%'",
        };
        return $"({column} IS NOT NULL AND {matchColumn} LIKE {pattern} ESCAPE N'{LikeEscape}')";
    }

    // The escape character first, then the characters LIKE gives a meaning: % _ [ and, for symmetry, ].
    private static string Escaped(string text)
    {
        var sql = text;
        foreach (var special in new[] { LikeEscape, "%", "_", "[", "]" })
            sql = $"REPLACE({sql}, N'{special}', N'{LikeEscape}{special}')";
        return sql;
    }

    // A binary collation compares code points; the lengths are compared too, since SQL Server ignores trailing spaces in an equality.
    // Both lengths are counted under that collation: LEN counts a surrogate pair once under a _SC collation and twice under another.
    public string OrdinalTextIn(string column, IReadOnlyList<string> literals) =>
        "(" + string.Join(" OR ", literals.Select(literal =>
            $"({column} COLLATE {SqlServerActivationChecks.RequiredCollation} = {literal} AND LEN({column} COLLATE {SqlServerActivationChecks.RequiredCollation} + N'.') = LEN({literal} COLLATE {SqlServerActivationChecks.RequiredCollation} + N'.'))")) + ")";

    public string DerivedTable(string select) => $"({select}) AS [t]";

    // D-154, card P1.F18.20: an order by a culture uses the Windows collation mapped for it; only a Frelis SPO collation name of a text
    // column whose culture has one is taken, and the collation name comes from the fixed map, never from the query.
    public string OrderingKey(string column, SchemaColumn schema, bool descending, string collation) =>
        OrderingOperand(column, schema, collation) + (descending ? " DESC" : " ASC");

    // Card P1.F18.4: what ORDER BY sorts by, without the direction; a keyset comparison uses the same operand, so it agrees with the order.
    public string OrderingOperand(string column, SchemaColumn schema, string? collation)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (collation is null)
            return column;
        ArgumentException.ThrowIfNullOrEmpty(collation);
        if (schema.StorageType != SpoStorageType.String || Frelis.SPO.Core.Text.TextCollation.TryResolveSqlName(collation, invariantGlobalization: false) is not { } known
            || !string.Equals(known.SqlName, collation, StringComparison.Ordinal) || SqlServerCollations.Native(known.Name, known.IgnoreCase) is not { } native)
            throw new ArgumentException("The collation is not a Frelis SPO collation of a text column.", nameof(collation));
        return $"{column} COLLATE {native}";
    }

    public string OrderingKey(string column, SchemaColumn schema, bool descending) => column + (descending ? " DESC" : " ASC");

    // AVG of an integer column is an integer on SQL Server; the contract is a floating-point average.
    public string AverageArgument(string column, SchemaColumn schema) =>
        schema.StorageType is SpoStorageType.Int32 or SpoStorageType.Int64 ? $"CAST({column} AS float)" : column;

    // float holds no NaN: the value is refused by name instead of by the driver.
    public bool StoresNaN => false;

    // SUM of an int column is an int here and fails with an overflow error where the other providers return 64 bits and the
    // ObjectSpace reports the overflow as LINQ does; a group's sum is read as a 64-bit integer.
    public string SumExpression(string column, SchemaColumn schema) =>
        schema.StorageType == SpoStorageType.Int32 ? $"SUM(CAST({column} AS bigint))" : $"SUM({column})";

    // COUNT is an int here; a group's count is read as a 64-bit integer.
    public string CountExpression(string argument) => $"COUNT_BIG({argument})";

    public bool IsComparable(SchemaColumn column) => column.StorageType != SpoStorageType.Binary;

    // A derived table needs a name for every column.
    public string CountedColumn => "1 AS [c]";

    // D-86: SAVE TRANSACTION and ROLLBACK TRANSACTION <name>; there is no release statement. A name has at most 32 characters,
    // and a generated one at most 25.
    public string CreateSavepoint(Frelis.SPO.Abstractions.Providers.SpoSavepoint savepoint) => "SAVE TRANSACTION " + savepoint.Name;

    public string? ReleaseSavepoint(Frelis.SPO.Abstractions.Providers.SpoSavepoint savepoint) => null;

    public string RollbackToSavepoint(Frelis.SPO.Abstractions.Providers.SpoSavepoint savepoint) => "ROLLBACK TRANSACTION " + savepoint.Name;

    // D-86: UPDLOCK takes an update lock and holds it to the end of the transaction: other writers and other update locks wait,
    // while the shared lock of a foreign-key check (another writer inserting a row that refers to this one) still gets in.
    // REPEATABLEREAD holds a shared lock to the end of the transaction, where read committed would take none. ROWLOCK keeps both
    // to the one row.
    public string BulkReturning(IReadOnlyList<string> quotedColumns, bool deleted) =>
        " OUTPUT " + string.Join(", ", quotedColumns.Select(c => (deleted ? "deleted." : "inserted.") + c));

    public bool BulkReturningBeforeWhere => true;

    internal const string InsertedIdentity = "spo_inserted_identity";

    public string InsertReturning(IReadOnlyList<SchemaColumn> generated) =>
        $"; SELECT CONVERT({ColumnType(generated.Single())}, SCOPE_IDENTITY()) AS {QuoteIdentifier(InsertedIdentity)}";

    public string LockHint(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, bool noWait) => mode switch
    {
        Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive => noWait ? " WITH (UPDLOCK, ROWLOCK, NOWAIT)" : " WITH (UPDLOCK, ROWLOCK)",
        Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Shared => noWait ? " WITH (REPEATABLEREAD, ROWLOCK, NOWAIT)" : " WITH (REPEATABLEREAD, ROWLOCK)",
        _ => string.Empty,
    };

    // For the session, until it is set again. 0 is "do not wait", which is what a wait of no time means here.
    public string? LockWaitStatement(long milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(milliseconds, int.MaxValue);
        return "SET LOCK_TIMEOUT " + milliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public string ExistsStatement(string select) => $"SELECT CASE WHEN EXISTS({select}) THEN 1 ELSE 0 END";

    public string Paging(int? skip, int? take, Func<object, string> addParameter) =>
        Paging(skip, take, addParameter, ordered: true, () => string.Empty);

    // OFFSET and FETCH need an ORDER BY; a query without one is paged in the order of its key. FETCH refuses zero rows, so a take of
    // zero skips every row instead.
    public string Paging(int? skip, int? take, Func<object, string> addParameter, bool ordered, Func<string> defaultOrder)
    {
        ArgumentNullException.ThrowIfNull(addParameter);
        ArgumentNullException.ThrowIfNull(defaultOrder);
        if (skip is null && take is null)
            return string.Empty;
        var sql = new StringBuilder();
        if (!ordered)
        {
            var order = defaultOrder();
            sql.Append(" ORDER BY ").Append(string.IsNullOrEmpty(order) ? "(SELECT NULL)" : order);
        }
        if (take == 0)
            return sql.Append(" OFFSET ").Append(addParameter(long.MaxValue)).Append(" ROWS").ToString();
        sql.Append(" OFFSET ").Append(addParameter(skip ?? 0)).Append(" ROWS");
        if (take is { } rows)
            sql.Append(" FETCH NEXT ").Append(addParameter(rows)).Append(" ROWS ONLY");
        return sql.ToString();
    }

    /// <summary>The column type in DDL. A string is <c>nvarchar(max)</c> here; the table decides which string columns are bounded (<see cref="SqlServerIndexSizes"/>).</summary>
    public string ColumnType(SchemaColumn column) => ColumnType(column, null);

    /// <summary>The column type in DDL, with the declared text length when the table bounds the column.</summary>
    public static string ColumnType(SchemaColumn column, int? textLength)
    {
        if (SqlServerIndexSizes.IsText(column))
            return textLength is { } length ? FormattableString.Invariant($"nvarchar({length})") : "nvarchar(max)";
        return column.StorageType switch
        {
            SpoStorageType.Boolean => "bit",
            SpoStorageType.Int32 => "int",
            SpoStorageType.Int64 => "bigint",
            SpoStorageType.Double => "float(53)",
            SpoStorageType.Decimal => FormattableString.Invariant($"decimal({column.Precision ?? SqlServerActivationChecks.MaximumDecimalPrecision},{column.Scale ?? 0})"),
            SpoStorageType.DateTime or SpoStorageType.DateTimeOffset => "datetime2(6)",
            SpoStorageType.Guid => "uniqueidentifier",
            // A bounded binary column (the keyed hash of a searchable protected field, card P1.F16.5) can be indexed; an unbounded one cannot.
            SpoStorageType.Binary => column.MaxLength is { } bytes ? FormattableString.Invariant($"varbinary({bytes})") : "varbinary(max)",
            SpoStorageType.DateOnly => "date",
            SpoStorageType.TimeOnly => "time(6)",
            _ => throw new ArgumentOutOfRangeException(nameof(column)),
        };
    }

    /// <summary>A Guid as a literal in its stored form (<see cref="SqlServerGuids"/>), for DDL defaults and fixed values.</summary>
    public static string GuidLiteral(Guid value) =>
        "CONVERT(uniqueidentifier, '" + SqlServerGuids.ToStored(value).ToString("D", System.Globalization.CultureInfo.InvariantCulture) + "')";

    /// <summary>The SQL expression that gives the .NET text (the "D" form) of a stored Guid column: the stored bytes put back in the order of the text.</summary>
    public static string GuidAsText(string column)
    {
        var bytes = $"CONVERT(binary(16), {column})";
        var ordered = $"SUBSTRING({bytes}, 11, 6) + SUBSTRING({bytes}, 9, 2) + SUBSTRING({bytes}, 7, 2) + SUBSTRING({bytes}, 5, 2) + SUBSTRING({bytes}, 1, 4)";
        var hex = $"LOWER(CONVERT(char(32), {ordered}, 2))";
        return $"STUFF(STUFF(STUFF(STUFF({hex}, 9, 0, '-'), 14, 0, '-'), 19, 0, '-'), 24, 0, '-')";
    }

    public string RenderCreateTable(SchemaTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return RenderCreateTable(table, null, null);
    }

    /// <summary>
    /// Renders the statements that create a table: CREATE TABLE with its named constraints, then one filtered unique index for each
    /// unique key that has a nullable column. SQL Server needs a referenced table to exist, so with <paramref name="created"/> a foreign
    /// key to a table not created yet is not inlined but added to <paramref name="deferred"/> as an ALTER TABLE statement to run once
    /// every table exists. Without it every key is inlined.
    /// </summary>
    /// <remarks>
    /// Text columns carry the binary collation, so they compare ordinally whatever the database default is. Constraint names are
    /// unique per schema on SQL Server, so each includes its table. A unique key with a nullable column is a filtered index
    /// (<c>WHERE col IS NOT NULL</c>): SQL Server would otherwise allow only one NULL, where the other providers allow many.
    /// </remarks>
    internal string RenderCreateTable(SchemaTable table, ISet<string>? created, List<string>? deferred) =>
        RenderCreateTable(table, created, deferred, column => SqlServerIndexSizes.StringLength(table, column));

    /// <summary>
    /// The migration history table. Its key is the stream and the version; the stream is bounded to
    /// <see cref="SqlServerIndexSizes.HistoryKeyLength"/> characters so that the key stays well inside the index key size.
    /// </summary>
    internal string RenderHistoryTable(SchemaTable history) =>
        RenderCreateTable(history, null, null, column => SqlServerIndexSizes.IsIndexed(history, column.Name) ? SqlServerIndexSizes.HistoryKeyLength : null);

    private string RenderCreateTable(SchemaTable table, ISet<string>? created, List<string>? deferred, Func<SchemaColumn, int?> textLength)
    {
        var name = QuoteTable(table.Name);
        var sql = new StringBuilder("CREATE TABLE ").Append(name).Append(" (");
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];
            if (i > 0)
                sql.Append(", ");
            sql.Append(QuoteIdentifier(column.Name)).Append(' ').Append(ColumnType(column, textLength(column)));
            if (SqlServerIndexSizes.IsText(column))
                sql.Append(" COLLATE ").Append(SqlServerCollations.Of(column));
            if (column.IsGenerated)
                sql.Append(" IDENTITY(1,1)");
            sql.Append(column.IsNullable ? " NULL" : " NOT NULL");
            if (column.DefaultExpression is { } expression)
                sql.Append(" CONSTRAINT ").Append(QuoteIdentifier(ConstraintName("df", table.Name, [column.Name])))
                    .Append(" DEFAULT ").Append(ColumnDefaultSql.Parenthesized(expression));
        }
        if (table.PrimaryKey.Count > 0)
        {
            sql.Append(", CONSTRAINT ").Append(QuoteIdentifier(ConstraintName("pk", table.Name, [])))
                .Append(" PRIMARY KEY CLUSTERED (").Append(string.Join(", ", table.PrimaryKey.Select(QuoteIdentifier))).Append(')');
        }

        var filtered = new List<string>();
        foreach (var unique in table.UniqueKeys)
        {
            var constraint = QuoteIdentifier(ConstraintName("ux", table.Name, unique));
            var columns = string.Join(", ", unique.Select(QuoteIdentifier));
            var nullable = unique.Where(u => table.Columns.Any(c => string.Equals(c.Name, u, StringComparison.Ordinal) && c.IsNullable)).ToList();
            if (nullable.Count == 0)
                sql.Append(", CONSTRAINT ").Append(constraint).Append(" UNIQUE (").Append(columns).Append(')');
            else
                filtered.Add($"CREATE UNIQUE INDEX {constraint} ON {name} ({columns}) WHERE {string.Join(" AND ", nullable.Select(n => QuoteIdentifier(n) + " IS NOT NULL"))}");
        }

        foreach (var key in table.ForeignKeys)
        {
            var constraint = $"CONSTRAINT {QuoteIdentifier(key.Name ?? ConstraintName("fk", table.Name, key.Columns))} FOREIGN KEY ({string.Join(", ", key.Columns.Select(QuoteIdentifier))}) " +
                $"REFERENCES {QuoteTable(key.ReferencedTable)} ({string.Join(", ", key.ReferencedColumns.Select(QuoteIdentifier))})";
            if (created is null || deferred is null || string.Equals(key.ReferencedTable, table.Name, StringComparison.Ordinal) || created.Contains(key.ReferencedTable))
                sql.Append(", ").Append(constraint);
            else
                deferred.Add($"ALTER TABLE {name} ADD {constraint}");
        }
        sql.Append(')');
        foreach (var index in filtered)
            sql.Append("; ").Append(index);
        foreach (var index in table.Indexes)
            sql.Append("; ").Append(RenderCreateIndex(table, index));
        return sql.ToString();
    }

    /// <summary>The <c>CREATE INDEX</c> statement of one index of a table whose columns are known.</summary>
    /// <remarks>
    /// A unique index is filtered on <c>IS NOT NULL</c> of each nullable column, in key order, in front of its own condition: SQL
    /// Server would otherwise allow only one NULL, where the other providers allow many.
    /// </remarks>
    internal string RenderCreateIndex(SchemaTable table, SchemaIndex index)
    {
        var sql = $"CREATE {(index.IsUnique ? "UNIQUE " : string.Empty)}INDEX {QuoteIdentifier(index.Name)} ON {QuoteTable(table.Name)} ({string.Join(", ", index.Columns.Select(QuoteIdentifier))})";
        var filter = IndexFilter(table, index);
        return filter is null ? sql : sql + " WHERE " + filter;
    }

    /// <summary>The filter an index of the model is created with, or null for none: the <c>IS NOT NULL</c> terms of a unique index, then its condition.</summary>
    internal string? IndexFilter(SchemaTable table, SchemaIndex index)
    {
        var terms = new List<string>();
        if (index.IsUnique)
        {
            foreach (var column in index.Columns)
            {
                if (table.Columns.Any(c => string.Equals(c.Name, column, StringComparison.Ordinal) && c.IsNullable) && !RequiresValue(index.Condition, column))
                    terms.Add(QuoteIdentifier(column) + " IS NOT NULL");
            }
        }
        if (index.Condition is not null)
            terms.Add(RenderIndexCondition(index.Condition));
        return terms.Count == 0 ? null : string.Join(" AND ", terms);
    }

    /// <summary>Whether the condition already asks for a value in the column, so the filter does not say it twice.</summary>
    internal static bool RequiresValue(SchemaIndexCondition? condition, string column) =>
        condition is not null && condition.Terms.Any(t => t.Operator == SchemaIndexOperator.IsNotNull && string.Equals(t.Column, column, StringComparison.Ordinal));

    /// <summary>The condition of an index as SQL Server takes it: a <c>bit</c> is 0 or 1.</summary>
    internal string RenderIndexCondition(SchemaIndexCondition condition) => SchemaIndexCheck.Render(condition, QuoteIdentifier, "1", "0");

    /// <summary>
    /// The name of a constraint or index: the prefix, the table and the columns. A name above the identifier limit is cut and ends in
    /// eight hex digits of a hash of the whole name, so two long names stay different and the name is the same on every run.
    /// </summary>
    internal static string ConstraintName(string prefix, string table, IReadOnlyList<string> columns) =>
        SchemaNames.Constraint(prefix, table, columns, IdentifierLimit);

    /// <summary>The provider's schema name, validated when the dialect was created.</summary>
    public string SchemaName => schema;

    /// <summary>The schema as a string literal for the catalog queries. Safe: the name passed <see cref="SqlIdentifier"/>, which allows no quote.</summary>
    public string SchemaLiteral => "N'" + schema + "'";

    public string ListTables() => $"SELECT t.name FROM sys.tables t WHERE t.schema_id = SCHEMA_ID({SchemaLiteral})";

    /// <summary>Describes one table of the provider's schema; the name is a parameter.</summary>
    public string DescribeTable(string tableMarker) => DescribeTablesCore($"t.name = {tableMarker}") + " ORDER BY t.name, c.column_id";

    /// <summary>
    /// Describes every named table of the provider's schema in one catalog query. <paramref name="namesMarker"/> is one parameter
    /// holding a JSON array of table names, so the statement is the same for any number of tables and never holds a name.
    /// </summary>
    /// <remarks>
    /// One row per column: table, column, base type name, max length in bytes, precision, scale, collation, nullable, has-default
    /// (a default, an identity or a computed column) and the position in the primary key (0 if none).
    /// </remarks>
    // The reader indexes the rows by table and column name. It needs no catalog sort for the batched check.
    public string DescribeTables(string namesMarker) => DescribeTablesCore($"t.name IN ({SqlServerCatalogNames.Read(namesMarker)})");

    internal string DescribeTablesWithDefaults(string namesMarker) =>
        DescribeTablesCore($"t.name IN ({SqlServerCatalogNames.Read(namesMarker)})", readDefaults: true);

    internal string DescribeTablesWithIdentity(string namesMarker, bool readDefaults) =>
        DescribeTablesCore($"t.name IN ({SqlServerCatalogNames.Read(namesMarker)})", readDefaults, readIdentity: true);

    private string DescribeTablesCore(string tableFilter, bool readDefaults = false, bool readIdentity = false) =>
        "SELECT t.name, c.name, ty.name, CAST(c.max_length AS int), CAST(c.precision AS int), CAST(c.scale AS int), c.collation_name, " +
        "CAST(c.is_nullable AS int), CASE WHEN c.default_object_id <> 0 OR c.is_identity = 1 OR c.is_computed = 1 THEN 1 ELSE 0 END, " +
        "ISNULL((SELECT CAST(ic.key_ordinal AS int) FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id " +
        "WHERE i.object_id = t.object_id AND i.is_primary_key = 1 AND ic.column_id = c.column_id), 0) " +
        (readDefaults ? ", OBJECT_DEFINITION(c.default_object_id) " : "") +
        // An enabled INSTEAD OF INSERT trigger runs the insert in its own scope: SCOPE_IDENTITY() is then NULL and OUTPUT INSERTED is
        // refused (Msg 334), so no generated key can be read back. The schema check refuses such a table (fail closed).
        (readIdentity ? ", CAST(c.is_identity AS int), CAST(CASE WHEN c.is_identity = 1 AND EXISTS (SELECT 1 FROM sys.triggers tr " +
            "WHERE tr.parent_id = t.object_id AND tr.is_instead_of_trigger = 1 AND tr.is_disabled = 0 " +
            "AND OBJECTPROPERTY(tr.object_id, 'ExecIsInsertTrigger') = 1) THEN 1 ELSE 0 END AS int) " : "") +
        "FROM sys.tables t JOIN sys.columns c ON c.object_id = t.object_id JOIN sys.types ty ON ty.user_type_id = c.system_type_id " +
        $"WHERE t.schema_id = SCHEMA_ID({SchemaLiteral}) AND {tableFilter}";

    /// <summary>
    /// The key columns of the indexes of the named tables that are not primary keys, one row per column: table, index, has-filter,
    /// the filter as the catalog stores it, column, position in the key, and unique.
    /// </summary>
    /// <remarks>
    /// The rows come in no order; the reader groups them by table and index and orders the columns by position. A <c>STRING_AGG</c>
    /// over the names made SQL Server request a large and unstable memory grant (nvarchar(max)), and a bounded nvarchar(4000) result
    /// cannot hold the 32 key columns of 128 characters SQL Server allows. Without a group or a sort the plan needs no workspace.
    /// </remarks>
    public string DescribeIndexes(string namesMarker) =>
        "SELECT t.name, i.name, CAST(i.has_filter AS int), i.filter_definition, c.name, CAST(ic.key_ordinal AS int), CAST(i.is_unique AS int) " +
        "FROM sys.tables t JOIN sys.indexes i ON i.object_id = t.object_id AND i.is_primary_key = 0 AND i.name IS NOT NULL " +
        "JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0 " +
        "JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id " +
        $"WHERE t.schema_id = SCHEMA_ID({SchemaLiteral}) AND t.name IN ({SqlServerCatalogNames.Read(namesMarker)})";

    /// <summary>
    /// The foreign keys of every named table of the schema in one catalog statement (card P1.F10.3a), one row per key column:
    /// foreign key id, table, referred table, column, referred column, and position in the key. The names are one JSON array
    /// parameter.
    /// </summary>
    /// <remarks>
    /// The rows come in no order; the reader groups them by foreign key and orders the columns by position, for the same reason as
    /// <see cref="DescribeIndexes"/>.
    /// </remarks>
    public string DescribeForeignKeys(string namesMarker) =>
        "SELECT fk.object_id, t.name, rt.name, pc.name, rc.name, CAST(fkc.constraint_column_id AS int) " +
        "FROM sys.foreign_keys fk JOIN sys.tables t ON t.object_id = fk.parent_object_id JOIN sys.tables rt ON rt.object_id = fk.referenced_object_id " +
        "JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id " +
        "JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id " +
        "JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id " +
        $"WHERE t.schema_id = SCHEMA_ID({SchemaLiteral}) AND t.name IN ({SqlServerCatalogNames.Read(namesMarker)})";

    /// <summary>Describes the named views, with the columns in their declared order.</summary>
    internal string DescribeViews(string namesMarker, string? schemaMarker = null) =>
        "SELECT v.name, c.name, TYPE_NAME(c.system_type_id) FROM sys.views v JOIN sys.columns c ON c.object_id = v.object_id " +
        $"WHERE v.schema_id = SCHEMA_ID({schemaMarker ?? SchemaLiteral}) AND v.name IN ({SqlServerCatalogNames.Read(namesMarker)}) " +
        "ORDER BY v.name, c.column_id";

    /// <summary>
    /// SQL Server has no <c>ON CONFLICT</c>: one batch moves the counter on with an <c>UPDATE</c>, or creates it with an
    /// <c>INSERT</c> when the series has none, and returns the first number. The start value of a new counter is the highest number
    /// stored in the series (<see cref="Seed"/>); with a floor (supplied numbers, repair) the counter is first raised to it, and
    /// never lowered.
    /// </summary>
    /// <remarks>
    /// <para>
    /// No <c>HOLDLOCK</c>: under serializable a lookup of a counter that does not exist yet locks the key range up to the next key in
    /// the index, and that next key is another counter's row (the next series, or the first counter of the next property). Two
    /// savers then each held a range lock on the other's counter and waited for it: a deadlock (1205) that no order of counters
    /// inside a commit avoids. Here the <c>UPDATE</c> takes an update lock on the counter's own row (<c>UPDLOCK, ROWLOCK</c>, a
    /// locking read also under <c>READ_COMMITTED_SNAPSHOT</c>) and keeps it to the end of the transaction; the <c>INSERT</c> of a new
    /// counter holds only the lock of its own new key. Two savers that start a series at the same moment: the second waits for the
    /// first's new key, gets the duplicate key error (2601, 2627) once the first commits, and then moves the counter on (D-87).
    /// </para>
    /// <para>
    /// The duplicate key error is caught in the batch, so it must not doom the transaction: an application's connection (D-59) may
    /// run with <c>XACT_ABORT ON</c>, which the batch turns off for itself and turns on again on every path. A transaction that is
    /// doomed anyway (<c>XACT_STATE() = -1</c>) and every other error are thrown again unchanged, so a lock timeout or a deadlock
    /// still maps to its typed error (<see cref="MapLockError(Exception)"/>).
    /// </para>
    /// <para>
    /// The start value is read with <c>READCOMMITTED</c>, which under the required <c>READ_COMMITTED_SNAPSHOT</c> reads committed
    /// row versions and takes no lock, whatever the isolation of the transaction: it never waits for, or blocks, a saver of another
    /// series. The rows of the counter's own series are written only by savers that hold its counter.
    /// </para>
    /// </remarks>
    public string TakeNumbers(SqlNumberParts p)
    {
        var moved = $"{(p.Floor is null ? $"c.{p.NextValue}" : Greatest($"c.{p.NextValue}", p.Floor))} + {p.Count}";
        var update = $"UPDATE c SET {p.NextValue} = {moved} OUTPUT inserted.{p.NextValue} - {p.Count}, NULL INTO @spo_n " +
            $"FROM {p.Counters} c WITH (UPDLOCK, ROWLOCK) WHERE {CounterKey(p)};";
        var insert = $"INSERT INTO {p.Counters} ({p.KeyColumns}, {p.NextValue}) OUTPUT inserted.{p.NextValue} - {p.Count}, NULL INTO @spo_n " +
            $"SELECT {p.KeyValues}, {(p.Floor is null ? $"{Seed(p)} + 1" : Greatest($"{Seed(p)} + 1", p.Floor))} + {p.Count};";
        return CounterBatch(update, insert, "SELECT v FROM @spo_n;");
    }

    // D-87: sets the counter when the series is below the number. The counter's row is locked and compared as in TakeNumbers; an
    // existing counter is written back unchanged when nothing changes, and only a change comes back as a row.
    public string SetNextNumber(SqlNumberParts p)
    {
        var below = $"{Seed(p)} < {p.Floor}";
        var update = $"UPDATE c SET {p.NextValue} = IIF(c.{p.NextValue} < {p.Floor} AND {below}, {p.Floor}, c.{p.NextValue}) " +
            $"OUTPUT inserted.{p.NextValue}, deleted.{p.NextValue} INTO @spo_n FROM {p.Counters} c WITH (UPDLOCK, ROWLOCK) WHERE {CounterKey(p)};";
        var insert = $"INSERT INTO {p.Counters} ({p.KeyColumns}, {p.NextValue}) OUTPUT inserted.{p.NextValue}, NULL INTO @spo_n " +
            $"SELECT {p.KeyValues}, {p.Floor} WHERE {below};";
        return CounterBatch(update, insert, "SELECT v FROM @spo_n WHERE o IS NULL OR o <> v;");
    }

    // In tenant mode the tenant leads the counter's key (D-88, card P1.F10.4b), in company mode the company follows it (card P1.F10.5a-3).
    private static string CounterKey(SqlNumberParts p) =>
        (p.Tenant is null ? string.Empty : $"c.{p.Tenant} = {p.TenantValue} AND ") +
        (p.Company is null ? string.Empty : $"c.{p.Company} = {p.CompanyValue} AND ") +
        $"c.{p.EntityId} = {p.EntityIdValue} AND c.{p.FieldNumber} = {p.FieldNumberValue} AND c.{p.Key} = {p.KeyValue}";

    // The update, else the insert, else (a saver created the counter in between) the update again; XACT_ABORT off for the batch
    // and back as it was on every path, see TakeNumbers.
    private static string CounterBatch(string update, string insert, string result) =>
        "DECLARE @spo_n TABLE (v bigint, o bigint); DECLARE @spo_xa bit = IIF(@@OPTIONS & 16384 = 16384, 1, 0); " +
        "IF @spo_xa = 1 SET XACT_ABORT OFF; " +
        "BEGIN TRY " +
        update + " " +
        "IF @@ROWCOUNT = 0 BEGIN BEGIN TRY " + insert + " END TRY " +
        "BEGIN CATCH IF ERROR_NUMBER() NOT IN (2601, 2627) OR XACT_STATE() = -1 THROW; " + update + " END CATCH END " +
        "END TRY " +
        "BEGIN CATCH IF @spo_xa = 1 SET XACT_ABORT ON; THROW; END CATCH; " +
        "IF @spo_xa = 1 SET XACT_ABORT ON; " +
        result;

    // The highest stored number of the series, through the number's unique index (the condition matches its filter), without a lock.
    private static string Seed(SqlNumberParts p) =>
        $"(SELECT COALESCE(MAX({p.Number}), 0) FROM {p.Table} {p.Alias} WITH (READCOMMITTED) WHERE {p.Where})";

    /// <summary>GREATEST came with SQL Server 2022; IIF works on every supported version.</summary>
    public string Greatest(string left, string right) => $"IIF({left} > {right}, {left}, {right})";

    // D-86: 1222 lock request time out (a LOCK_TIMEOUT that ran out, NOWAIT on a locked row), 1205 deadlock victim, 3960 and 3961
    // update conflict under snapshot isolation. The first error of the list that is one of them decides.
    public Exception? MapLockError(Exception exception) => Data.SqlServerErrorMap.MapLockError(exception);

    internal static Exception? MapLockError(int number, Exception exception) => Data.SqlServerErrorMap.MapLockError(number, exception);

    // 8114 conversion of a parameter, 8115 arithmetic overflow, 8152 and 2628 a text that does not fit, 241 and 242 a date that cannot be
    // converted, 245 and 248 a value that cannot be converted, 220 and 232 an integer or float out of range, 8116 an argument type.
    public bool IsRowDataError(Exception exception) => Data.SqlServerErrorMap.IsRowDataError(exception);

    public SpoConstraintViolationException? MapConstraintViolation(Exception exception, string? defaultTable = null, string? entity = null, IReadOnlyList<string>? primaryKey = null) =>
        Data.SqlServerErrorMap.MapConstraintViolation(exception, defaultTable, entity, primaryKey);

    internal static SpoConstraintViolationException? MapConstraintViolation(int number, string message, Exception inner, string? table, string? entity,
        IReadOnlyList<string>? primaryKey) =>
        Data.SqlServerErrorMap.MapConstraintViolation(number, message, inner, table, entity, primaryKey);

    public Exception? MapTransientError(Exception exception) => Data.SqlServerErrorMap.MapTransientError(exception);

    public Exception? MapValueError(Exception exception, string? defaultTable = null) => Data.SqlServerErrorMap.MapValueError(exception, defaultTable);
}
