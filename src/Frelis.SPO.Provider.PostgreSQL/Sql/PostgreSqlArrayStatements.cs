using System.Text;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.PostgreSQL.Data;

namespace Frelis.SPO.Provider.PostgreSQL.Sql;

/// <summary>
/// Renders a batched INSERT (card P1.F6.9), UPDATE or DELETE (card P1.F6.10) as one statement over typed array parameters: <c>unnest(@p0::text[], …)</c>.
/// The text depends on the shape (table, changed columns, key, version), never on the row count, so one plan serves every batch size.
/// </summary>
/// <remarks>
/// For an INSERT, the parameters are the table's columns' arrays in schema order. For an UPDATE or DELETE, the parameters are the changed columns' arrays
/// in order, then the key columns', then the expected versions'; <c>RETURNING v.ord</c> gives the 1-based input position of every row the statement matched,
/// and the caller finds a missing row by position, never by return order.
/// The arrays are cast to the base type without a size, so a too-long or too-fine value is rejected by the column, not cut.
/// A table with a company or row-filter scope is refused: it never reaches the batch path, and this text would not carry the condition.
/// An insert of a company-owned table (card P1.F6.3) carries no condition: its company column is written like any other, and only a view
/// without it (which would leave the row without a company) is refused.
/// </remarks>
internal static class PostgreSqlArrayStatements
{
    public static string Insert(SchemaTable table)
    {
        RefuseInsert(table);
        Frelis.SPO.Core.Sql.ISqlDialect dialect = PostgreSqlDialect.Instance;
        var columns = new StringBuilder();
        var args = new StringBuilder();
        var names = new StringBuilder();
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];
            columns.Append(i == 0 ? "" : ", ").Append(dialect.QuoteIdentifier(column.Name));
            Add(args, names, dialect, i, column, "c" + i);
        }
        return $"INSERT INTO {dialect.QuoteTable(table.Name)} ({columns}) SELECT * FROM unnest({args}) AS v({names})";
    }

    public static string Update(SchemaTable table, IReadOnlyList<SchemaColumn> changes, IReadOnlyList<SchemaColumn> key, SchemaColumn? version)
    {
        Refuse(table);
        Frelis.SPO.Core.Sql.ISqlDialect dialect = PostgreSqlDialect.Instance;
        var args = new StringBuilder();
        var names = new StringBuilder();
        var parameter = 0;
        var sets = new StringBuilder();
        for (var i = 0; i < changes.Count; i++)
        {
            Add(args, names, dialect, parameter++, changes[i], "c" + i);
            sets.Append(i == 0 ? "" : ", ").Append(dialect.QuoteIdentifier(changes[i].Name)).Append(" = v.c").Append(i);
        }
        var where = Keys(args, names, dialect, ref parameter, key, version);
        return $"UPDATE {dialect.QuoteTable(table.Name)} AS t SET {sets} FROM unnest({args}) WITH ORDINALITY AS v({names}, ord) WHERE {where} RETURNING v.ord";
    }

    public static string Delete(SchemaTable table, IReadOnlyList<SchemaColumn> key, SchemaColumn? version)
    {
        Refuse(table);
        Frelis.SPO.Core.Sql.ISqlDialect dialect = PostgreSqlDialect.Instance;
        var args = new StringBuilder();
        var names = new StringBuilder();
        var parameter = 0;
        var where = Keys(args, names, dialect, ref parameter, key, version);
        return $"DELETE FROM {dialect.QuoteTable(table.Name)} AS t USING unnest({args}) WITH ORDINALITY AS v({names}, ord) WHERE {where} RETURNING v.ord";
    }

    private static string Keys(StringBuilder args, StringBuilder names, Frelis.SPO.Core.Sql.ISqlDialect dialect, ref int parameter, IReadOnlyList<SchemaColumn> key, SchemaColumn? version)
    {
        var where = new StringBuilder();
        for (var i = 0; i < key.Count; i++)
        {
            Add(args, names, dialect, parameter++, key[i], "k" + i);
            where.Append(i == 0 ? "" : " AND ").Append("t.").Append(dialect.QuoteIdentifier(key[i].Name)).Append(" = v.k").Append(i);
        }
        if (version is not null)
        {
            Add(args, names, dialect, parameter++, version, "x");
            where.Append(" AND t.").Append(dialect.QuoteIdentifier(version.Name)).Append(" = v.x");
        }
        return where.ToString();
    }

    private static void Add(StringBuilder args, StringBuilder names, Frelis.SPO.Core.Sql.ISqlDialect dialect, int parameter, SchemaColumn column, string alias)
    {
        if (args.Length > 0)
        {
            args.Append(", ");
            names.Append(", ");
        }
        args.Append(dialect.ParameterMarker(parameter)).Append("::").Append(PostgreSqlArrayBuffer.ArrayType(column));
        names.Append(alias);
    }

    private static void RefuseInsert(SchemaTable table)
    {
        if ((table.CompanyColumn is { } company && !table.Columns.Any(c => string.Equals(c.Name, company, StringComparison.Ordinal)))
            || table.CompanyScope is not null || table.RowFilter is not null)
            throw new InvalidOperationException($"The batched insert of table '{table.Name}' must write its company column and carry no scope."); // framework error, not localised
    }

    private static void Refuse(SchemaTable table)
    {
        if (table.CompanyColumn is not null || table.CompanyScope is not null || table.RowFilter is not null)
            throw new InvalidOperationException($"The batched write of table '{table.Name}' cannot carry a company or row-filter scope; such a table is written row by row."); // framework error, not localised
    }
}
