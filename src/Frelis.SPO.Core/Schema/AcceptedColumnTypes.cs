using System.Globalization;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Schema;

internal enum ExistingColumnProvider { SQLite, PostgreSQL, SqlServer }

/// <summary>The fixed catalog types for ordinary model fields on a database checked for adoption or with CheckOnly.</summary>
internal static class AcceptedColumnTypes
{
    internal sealed record Rule(ExistingColumnProvider Provider, SpoStorageType StorageType, string Name, string Label, ExistingColumnKind? Kind);

    internal static IReadOnlyList<Rule> Rules { get; } =
    [
        new(ExistingColumnProvider.SQLite, SpoStorageType.Int32, "integer", "INTEGER", ExistingColumnKind.SqliteInteger),
        new(ExistingColumnProvider.SQLite, SpoStorageType.Int64, "integer", "INTEGER", ExistingColumnKind.SqliteInteger),
        new(ExistingColumnProvider.SQLite, SpoStorageType.Boolean, "integer", "INTEGER", ExistingColumnKind.SqliteInteger),
        new(ExistingColumnProvider.SQLite, SpoStorageType.String, "text", "TEXT", ExistingColumnKind.SqliteText),
        new(ExistingColumnProvider.SQLite, SpoStorageType.DateTime, "text", "TEXT (ISO-8601 UTC)", ExistingColumnKind.SqliteUtcText),
        new(ExistingColumnProvider.SQLite, SpoStorageType.Decimal, "text", "TEXT", ExistingColumnKind.SqliteDecimalText),
        new(ExistingColumnProvider.SQLite, SpoStorageType.Decimal, "integer", "INTEGER (scaled)", ExistingColumnKind.SqliteScaledDecimal),

        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Int32, "smallint", "smallint", ExistingColumnKind.Int16),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Int32, "integer", "integer", ExistingColumnKind.Int32),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Int32, "bigint", "bigint", ExistingColumnKind.Int64),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Int64, "smallint", "smallint", ExistingColumnKind.Int16),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Int64, "integer", "integer", ExistingColumnKind.Int32),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Int64, "bigint", "bigint", ExistingColumnKind.Int64),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Boolean, "boolean", "boolean", null),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Boolean, "smallint", "smallint (0/1)", ExistingColumnKind.Int16),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Boolean, "integer", "integer (0/1)", ExistingColumnKind.Int32),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.String, "text", "text", ExistingColumnKind.Text),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.String, "character varying", "varchar(n)", ExistingColumnKind.BoundedText),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.String, "character", "char(n)", ExistingColumnKind.FixedText),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Guid, "uuid", "uuid", null),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Guid, "character", "char(36)", ExistingColumnKind.FixedText),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Guid, "text", "text", ExistingColumnKind.Text),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.DateTime, "timestamp with time zone", "timestamp with time zone", null),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.DateTime, "timestamp without time zone", "timestamp without time zone", ExistingColumnKind.Timestamp),
        new(ExistingColumnProvider.PostgreSQL, SpoStorageType.Decimal, "numeric", "numeric or numeric(p,s)", ExistingColumnKind.Decimal),

        new(ExistingColumnProvider.SqlServer, SpoStorageType.Int32, "smallint", "smallint", ExistingColumnKind.Int16),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Int32, "int", "int", ExistingColumnKind.Int32),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Int32, "bigint", "bigint", ExistingColumnKind.Int64),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Int64, "smallint", "smallint", ExistingColumnKind.Int16),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Int64, "int", "int", ExistingColumnKind.Int32),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Int64, "bigint", "bigint", ExistingColumnKind.Int64),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Boolean, "bit", "bit", null),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Boolean, "tinyint", "tinyint (0/1)", ExistingColumnKind.Byte),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Boolean, "smallint", "smallint (0/1)", ExistingColumnKind.Int16),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Boolean, "int", "int (0/1)", ExistingColumnKind.Int32),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.String, "nvarchar", "nvarchar(n/max)", ExistingColumnKind.BoundedText),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.String, "nchar", "nchar(n)", ExistingColumnKind.FixedText),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Guid, "uniqueidentifier", "uniqueidentifier", null),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Guid, "nchar", "nchar(36)", ExistingColumnKind.FixedText),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Guid, "nvarchar", "nvarchar(36)", ExistingColumnKind.BoundedText),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.DateTime, "datetime2", "datetime2", ExistingColumnKind.Timestamp),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.DateTime, "datetime", "datetime", ExistingColumnKind.DateTime),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.DateTime, "datetimeoffset", "datetimeoffset", ExistingColumnKind.DateTimeOffset),
        new(ExistingColumnProvider.SqlServer, SpoStorageType.Decimal, "decimal", "decimal(p,s) or numeric(p,s)", ExistingColumnKind.Decimal),
    ];

    private static readonly ILookup<(ExistingColumnProvider, SpoStorageType), Rule> ByColumn = Rules.ToLookup(r => (r.Provider, r.StorageType));

    // The catalog has already normalized the spelling of native types. Collation remains a separate schema contract.
    public static void Check(ExistingColumnProvider provider, SchemaTable table, SchemaColumn column, string expected, string actual,
        bool structureMatches, List<SpoSchemaDifference> differences, ExistingColumnMap? bindings)
    {
        var difference = new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, table.Name, column.Name);
        var comparison = provider == ExistingColumnProvider.SqlServer ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var exactType = string.Equals(expected, actual, comparison);
        if (bindings is null || !column.AcceptsExistingType)
        {
            if (!exactType || !structureMatches)
                differences.Add(difference);
            return;
        }

        var rules = ByColumn[(provider, column.StorageType)];
        var catalogType = WithoutCollation(actual);
        var name = Parse(catalogType, out var size, out var scale);
        var rule = rules.FirstOrDefault(r => r.Name == name);
        var native = exactType && provider != ExistingColumnProvider.SQLite
            && !(provider == ExistingColumnProvider.PostgreSQL && rule?.Kind == ExistingColumnKind.BoundedText);
        if (native || exactType && rule is null)
        {
            if (!structureMatches)
                differences.Add(difference);
            return;
        }

        if (structureMatches && rule is not null && CollationMatches(expected, actual, provider, column)
            && Fits(rule, column, size, scale))
        {
            if (rule.Kind is { } kind)
                bindings.Add(table.Name, column.Name, new ExistingColumnStorage(kind, size, scale),
                    needsCustomStatements: !exactType || kind is ExistingColumnKind.BoundedText or ExistingColumnKind.SqliteUtcText);
            return;
        }

        // Keep the existing schema mismatch for a declared width, precision, nullability or collation that differs.
        // An unknown physical form receives the additional unsupported-type diagnostic.
        var unsupported = rule is null || column.StorageType == SpoStorageType.Guid && !Fits(rule, column, size, scale);
        differences.Add(unsupported && rules.Any() ? difference with
        {
            ActualType = DisplayType(catalogType),
            AcceptedTypes = string.Join(", ", rules.Select(static r => r.Label).Prepend(WithoutCollation(expected)).Distinct(StringComparer.OrdinalIgnoreCase)),
        } : difference);
    }

    private static bool Fits(Rule rule, SchemaColumn column, int? size, int? scale) => rule.Kind switch
    {
        ExistingColumnKind.BoundedText or ExistingColumnKind.FixedText when column.StorageType == SpoStorageType.Guid => size == 36,
        ExistingColumnKind.BoundedText or ExistingColumnKind.FixedText when column.MaxLength is { } length => size == length,
        ExistingColumnKind.FixedText => size is > 0,
        ExistingColumnKind.BoundedText => size is > 0 || rule.Provider == ExistingColumnProvider.SqlServer && size == -1,
        ExistingColumnKind.Text when column.StorageType == SpoStorageType.String => column.MaxLength is null,
        ExistingColumnKind.Decimal => size is null
            ? rule.Provider == ExistingColumnProvider.PostgreSQL && column.Precision is null
            : size is > 0 && scale is >= 0 && scale <= size && (column.Precision is null
                || scale >= column.Scale.GetValueOrDefault() && size - scale >= column.Precision - column.Scale.GetValueOrDefault()),
        ExistingColumnKind.SqliteScaledDecimal => column.Precision is > 0 and <= 18 && column.Scale is >= 0,
        _ => true,
    };

    private static string WithoutCollation(string type)
    {
        var at = type.IndexOf(" COLLATE ", StringComparison.OrdinalIgnoreCase);
        return at < 0 ? type : type[..at];
    }

    private static bool CollationMatches(string expected, string actual, ExistingColumnProvider provider, SchemaColumn column)
    {
        var expectedCollation = expected.AsSpan(WithoutCollation(expected).Length);
        var actualCollation = actual.AsSpan(WithoutCollation(actual).Length);
        if (expectedCollation.Equals(actualCollation, StringComparison.OrdinalIgnoreCase))
            return true;
        // A SQL Server text GUID uses the database's native collation. Its converter requires canonical GUID text.
        return provider == ExistingColumnProvider.SqlServer && column.StorageType == SpoStorageType.Guid && expectedCollation.IsEmpty;
    }

    private static string Parse(string type, out int? size, out int? scale)
    {
        size = scale = null;
        var open = type.IndexOf('(');
        if (open < 0)
            return type.ToLowerInvariant();
        var close = type.IndexOf(')', open + 1);
        if (close < 0)
            return type.ToLowerInvariant();

        var arguments = type.AsSpan(open + 1, close - open - 1);
        var comma = arguments.IndexOf(',');
        if (comma >= 0)
        {
            size = Number(arguments[..comma]);
            scale = Number(arguments[(comma + 1)..]);
        }
        else
            size = arguments.Equals("max", StringComparison.OrdinalIgnoreCase) ? -1 : Number(arguments);
        return string.Concat(type.AsSpan(0, open), type.AsSpan(close + 1)).ToLowerInvariant();
    }

    private static int? Number(ReadOnlySpan<char> text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

    // SQLite permits application-defined type spellings. Report a type name, without letting arbitrary catalog text enter logs.
    private static string DisplayType(string type) =>
        type.Length is > 0 and <= 100 && type.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '(' or ')' or ',' or '-' or '_')
            ? type
            : "(unrecognized)";
}

internal sealed class ExistingColumnMap
{
    private Dictionary<(string Table, string Column), ExistingColumnStorage>? columns;

    public bool IsEmpty => columns is null;

    // SQLite's exact INTEGER and TEXT forms need storage-class checks but can reuse the normal statement shapes.
    public bool NeedsCustomStatements { get; private set; }

    public void Clear()
    {
        columns = null;
        NeedsCustomStatements = false;
    }

    public void Add(string table, string column, ExistingColumnStorage storage, bool needsCustomStatements)
    {
        (columns ??= []).Add((table, column), storage);
        NeedsCustomStatements |= needsCustomStatements;
    }

    public SchemaColumn Bind(SchemaTable table, SchemaColumn column, int ordinal = -1)
    {
        if (columns is null)
            return column;
        if (table.Shape is { } shape)
        {
            if (ordinal < 0)
                for (var i = 0; i < table.Columns.Count; i++)
                    if (ReferenceEquals(table.Columns[i], column))
                    {
                        ordinal = i;
                        break;
                    }
            if (ordinal >= 0)
                table = shape.Levels[shape.LevelOfColumn[ordinal]].Table;
        }
        return Bind(table.Name, column);
    }

    private SchemaColumn Bind(string table, SchemaColumn column) =>
        columns is not null && columns.TryGetValue((table, column.Name), out var storage)
            ? Frelis.SPO.Core.Sql.ParameterField.Copy(column with { ExistingStorage = storage }, column)
            : column;
}
