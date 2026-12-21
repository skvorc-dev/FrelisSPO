using System.Globalization;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Schema;

/// <summary>A column as the catalog describes it, with its type in the text form the dialect renders in DDL.</summary>
internal sealed record SqlServerActualColumn(string Name, string Type, bool NotNull, bool HasDefault, int KeyPosition, string? DefaultExpression = null,
    bool IsIdentity = false, bool HasInsteadOfInsertTrigger = false);

/// <summary>
/// Compares a table of the model with what the catalog says about it (card P1.F12.5). Nothing here talks to the database, so every
/// rule is tested without a server; <see cref="SqlServerSchemaInitializer"/> reads the catalog.
/// </summary>
/// <remarks>
/// A column differs when its type text (with length, precision and scale, and for text the collation) or its nullability differs.
/// <see cref="SpoSchemaMode.CheckOnly"/> also compares the primary key, the indexes of the model by name (columns, uniqueness and
/// filter, D-130) and the filter of the unique keys of a table a migration created: a unique key with a nullable column must be a
/// filtered index, or the database would allow one NULL where the other providers allow many. A wrong filter of such a unique key
/// is reported as <see cref="SpoSchemaMismatchKind.KeyDiffers"/> with the key's columns, as a primary key difference is.
/// </remarks>
internal static class SqlServerSchemaCheck
{
    /// <summary>The type of a model column as the catalog must show it: the DDL type, and for text the binary collation or the declared one's (D-154).</summary>
    public static string ExpectedType(SchemaTable table, SchemaColumn column)
    {
        var type = SqlServerDialect.ColumnType(column, SqlServerIndexSizes.StringLength(table, column));
        return SqlServerIndexSizes.IsText(column) ? type + " COLLATE " + SqlServerCollations.Of(column) : type;
    }

    /// <summary>The type of a catalog column in the same text form: <c>sys.types.name</c> with the sizes of <c>sys.columns</c>.</summary>
    public static string ActualType(string typeName, int maxLength, int precision, int scale, string? collation)
    {
        var type = typeName switch
        {
            "nvarchar" or "nchar" => typeName + (maxLength < 0 ? "(max)" : string.Create(CultureInfo.InvariantCulture, $"({maxLength / 2})")),
            "varchar" or "char" or "varbinary" or "binary" => typeName + (maxLength < 0 ? "(max)" : string.Create(CultureInfo.InvariantCulture, $"({maxLength})")),
            "decimal" or "numeric" => string.Create(CultureInfo.InvariantCulture, $"decimal({precision},{scale})"),
            "datetime2" or "time" or "datetimeoffset" => string.Create(CultureInfo.InvariantCulture, $"{typeName}({scale})"),
            "float" => string.Create(CultureInfo.InvariantCulture, $"float({precision})"),
            _ => typeName,
        };
        return collation is null ? type : type + " COLLATE " + collation;
    }

    /// <summary>The differences of one existing table, in model order: columns, then the key and the unique filters, then extra columns by name (CHK-01).</summary>
    public static void Collect(IReadOnlyDictionary<string, SqlServerActualColumn> actual, IReadOnlyList<ActualIndex> indexes, SchemaTable table,
        SpoSchemaMode mode, List<SpoSchemaDifference> differences, SqlServerDialect dialect, IReadOnlyList<ActualForeignKey>? foreignKeys = null, ExistingColumnMap? bindings = null, SpoTraceScope? trace = null)
    {
        var expected = new HashSet<string>(table.Columns.Select(c => c.Name), StringComparer.Ordinal);
        foreach (var column in table.Columns)
        {
            if (!actual.TryGetValue(column.Name, out var found))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, table.Name, column.Name));
            else
            {
                AcceptedColumnTypes.Check(ExistingColumnProvider.SqlServer, table, column, ExpectedType(table, column), found.Type,
                    found.NotNull == !column.IsNullable, differences, bindings);
                if (column.IsGenerated && !found.IsIdentity)
                    differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, table.Name, column.Name));
                else if (column.IsGenerated && found.HasInsteadOfInsertTrigger)
                    differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, table.Name, column.Name));
                if (mode == SpoSchemaMode.CheckOnly && trace is not null)
                    ColumnDefaultSql.WarnIfDifferent(table, column, found.DefaultExpression, trace);
            }
        }

        if (mode == SpoSchemaMode.CheckOnly)
        {
            var keyInDatabase = actual.Values.Where(c => c.KeyPosition > 0).OrderBy(c => c.KeyPosition).Select(c => c.Name);
            if (!keyInDatabase.SequenceEqual(table.PrimaryKey, StringComparer.Ordinal))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, table.Name, string.Join(", ", table.PrimaryKey)));
            foreach (var unique in table.UniqueKeys)
            {
                // Only an index that exists on exactly these columns is compared; a missing unique index is not a difference here,
                // as on the other providers, whose check does not look at unique keys.
                var index = indexes.FirstOrDefault(i => i.IsUnique && i.Columns.SequenceEqual(unique, StringComparer.Ordinal));
                if (index is not null && !string.Equals(NormalizedFilter(index.Condition), ExpectedFilter(table, unique), StringComparison.Ordinal))
                    differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, table.Name, string.Join(", ", unique)));
            }
            SchemaIndexCheck.Collect(table, indexes, index => dialect.IndexFilter(table, index), StringComparer.Ordinal, differences);
            // Given only in tenant mode, where the foreign keys are compared by shape (card P1.F10.3a).
            if (foreignKeys is not null)
                SchemaForeignKeyCheck.Collect(table, foreignKeys, StringComparer.Ordinal, differences);
        }

        var extras = actual.Values.Where(c => !expected.Contains(c.Name)).OrderBy(c => c.Name, StringComparer.Ordinal);
        if (mode == SpoSchemaMode.CheckOnly && table.IsGeneratedLinkTable && extras.Any())
            differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.GeneratedLinkTableHasExtraColumns, table.Name));
        var rejected = mode == SpoSchemaMode.CheckOnly && !table.IsGeneratedLinkTable ? extras.Where(c => c.NotNull && !c.HasDefault) : extras;
        differences.AddRange(rejected.Select(extra => new SpoSchemaDifference(SpoSchemaMismatchKind.ExtraColumn, table.Name, extra.Name)));
    }

    /// <summary>The filter a unique key needs, normalized: one <c>IS NOT NULL</c> per nullable column, in key order; empty when no column is nullable.</summary>
    public static string ExpectedFilter(SchemaTable table, IReadOnlyList<string> unique) =>
        string.Join("AND", unique
            .Where(name => table.Columns.Any(c => string.Equals(c.Name, name, StringComparison.Ordinal) && c.IsNullable))
            .Select(name => name + "ISNOTNULL"));

    /// <summary>A filter as the catalog stores it (<c>([A] IS NOT NULL AND [B] IS NOT NULL)</c>) without spaces, brackets and parentheses.</summary>
    public static string NormalizedFilter(string? filter)
    {
        if (string.IsNullOrEmpty(filter))
            return string.Empty;
        return string.Concat(filter.Where(ch => !char.IsWhiteSpace(ch) && ch is not ('(' or ')' or '[' or ']')));
    }
}
