using System.Text.RegularExpressions;
using Frelis.SPO.Provider.SqlServer;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// Rewrites the portable SQL and the neutral DDL of the shared suites for SQL Server. Text in, text out: nothing here needs a server.
/// </summary>
/// <remarks>
/// The suites write unqualified, double-quoted table names. SQL Server has no default schema per connection, so each name gets the
/// schema of the test's database.
/// </remarks>
internal static partial class SqlServerPortableSql
{
    private const string Collate = " COLLATE " + SqlServerActivationChecks.RequiredCollation;

    // A table name follows one of these words; a name that already has a schema is left alone.
    [GeneratedRegex("""\b(FROM|INTO|UPDATE|JOIN|REFERENCES|TABLE)(\s+)"([^"]+)"(?!\s*\.)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TableAfterKeyword();

    // CREATE INDEX "ix" ON "t" (...): the table of an index.
    [GeneratedRegex("""\bON(\s+)"([^"]+)"(\s*\()""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TableOfIndex();

    [GeneratedRegex("""\bALTER\s+TABLE\s+"([^"]+)"\s+RENAME\s+TO\s+"([^"]+)"\s*;?""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RenameTable();

    [GeneratedRegex("""\bALTER\s+TABLE\s+"([^"]+)"\s+ALTER\s+COLUMN\s+"([^"]+)"\s+DROP\s+NOT\s+NULL""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DropNotNull();

    // SQL Server adds a column with ADD alone.
    [GeneratedRegex("""\bADD\s+COLUMN\b""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddColumn();

    // A bit column takes 0 and 1; TRUE and FALSE outside quotes are the portable spelling.
    [GeneratedRegex("""(?<![\w'"])(TRUE|FALSE)(?![\w'"])""", RegexOptions.CultureInvariant)]
    private static partial Regex BooleanLiteral();

    [GeneratedRegex("""\bcount\(\*\)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CountAll();

    // WHERE "IsDeleted", AND NOT "Counted": a quoted column that stands alone as a condition. A compared column is followed by an operator.
    [GeneratedRegex("""\b(WHERE|AND|OR|NOT)(\s+)"([^"]+)"(?=\s*(?:\)|$|AND\b|OR\b))""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareBoolean();

    [GeneratedRegex("""\b(?:PRIMARY\s+KEY|FOREIGN\s+KEY|UNIQUE)\s*\(([^)]*)\)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyClause();

    [GeneratedRegex(""" "([^"]+)"\s+TEXT\b[^,]*\bPRIMARY\s+KEY """, RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex InlineTextKey();

    [GeneratedRegex(""" "([^"]+)" """, RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex QuotedName();

    [GeneratedRegex(""" "([^"]+)"(\s+)TEXT\b """, RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex TextColumn();

    [GeneratedRegex(@"\b(TEXT|INTEGER|BLOB|INT32|BOOL|DECIMAL|TICKS|UTCTEXT|BYTES)\b", RegexOptions.CultureInvariant)]
    private static partial Regex NeutralType();

    /// <summary>
    /// Qualifies the table names with <paramref name="schema"/> and rewrites the forms SQL Server writes differently: a table rename,
    /// dropping NOT NULL (which needs the column's whole type again, from <paramref name="declaredType"/>), a 64-bit row count, and a
    /// boolean column that stands alone as a condition.
    /// </summary>
    /// <remarks>
    /// Only portable SQL is rewritten: a statement in which a double-quoted table name was found. Transact-SQL a provider test wrote
    /// itself (bracketed or already qualified names) comes back unchanged, so its <c>COUNT(*)</c> stays an <c>int</c>.
    /// </remarks>
    public static string Qualify(string sql, string schema, Func<string, string, string> declaredType)
    {
        var renamed = RenameTable().Replace(sql, m => $"EXEC sp_rename N'[{schema}].[{Name(m.Groups[1].Value)}]', N'{Name(m.Groups[2].Value)}'");
        var portable = DropNotNull().Replace(renamed, m =>
            $"ALTER TABLE \"{m.Groups[1].Value}\" ALTER COLUMN \"{m.Groups[2].Value}\" {declaredType(m.Groups[1].Value, m.Groups[2].Value)} NULL");
        var qualified = TableAfterKeyword().Replace(portable, m => $"{m.Groups[1].Value}{m.Groups[2].Value}[{schema}].\"{m.Groups[3].Value}\"");
        qualified = TableOfIndex().Replace(qualified, m => $"ON{m.Groups[1].Value}[{schema}].\"{m.Groups[2].Value}\"{m.Groups[3].Value}");
        if (ReferenceEquals(qualified, portable) || string.Equals(qualified, portable, StringComparison.Ordinal))
            return portable;

        // COUNT(*) is an int here; the suites compare the count with a long, as the other providers return it.
        qualified = CountAll().Replace(qualified, "COUNT_BIG(*)");
        qualified = AddColumn().Replace(qualified, "ADD");
        qualified = BooleanLiteral().Replace(qualified, m => m.Value == "TRUE" ? "1" : "0");
        // A bit column is no condition by itself here.
        return BareBoolean().Replace(qualified, m => $"{m.Groups[1].Value}{m.Groups[2].Value}\"{m.Groups[3].Value}\" = 1");
    }

    /// <summary>
    /// The neutral DDL written the way the provider creates the same table, so that a hand-made table passes the schema check.
    /// </summary>
    /// <remarks>
    /// INTEGER is 64 bit; BLOB stands for a GUID key; a TEXT column of a key is bounded (it must be indexable), any other is
    /// <c>nvarchar(max)</c>; DECIMAL is the precision the shared entities declare. SQL Server has no deferred constraints: such a
    /// foreign key is checked at once.
    /// </remarks>
    public static string Ddl(string neutralSql)
    {
        var keyed = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match clause in KeyClause().Matches(neutralSql))
        {
            foreach (Match name in QuotedName().Matches(clause.Groups[1].Value))
                keyed.Add(name.Groups[1].Value);
        }
        foreach (Match inline in InlineTextKey().Matches(neutralSql))
            keyed.Add(inline.Groups[1].Value);

        var sql = neutralSql.Replace("DEFERRABLE INITIALLY DEFERRED", string.Empty, StringComparison.Ordinal);
        // A Guid is uniqueidentifier whatever the storage format says (D-153).
        sql = sql.Replace("GUIDTEXT", "uniqueidentifier", StringComparison.Ordinal);
        // TEXT250 is the audit "by" column: a text of at most 250 characters (D-130).
        sql = sql.Replace("TEXT250", "nvarchar(250)" + Collate, StringComparison.Ordinal);
        sql = TextColumn().Replace(sql, m =>
            $"\"{m.Groups[1].Value}\"{m.Groups[2].Value}nvarchar({(keyed.Contains(m.Groups[1].Value) ? "450" : "max")}){Collate}");
        return NeutralType().Replace(sql, m => m.Value switch
        {
            "TEXT" => "nvarchar(max)" + Collate,
            "INTEGER" => "bigint",
            "BLOB" => "uniqueidentifier",
            "INT32" => "int",
            "BOOL" => "bit",
            "DECIMAL" => "decimal(18,4)",
            "BYTES" => "varbinary(max)",
            _ => "datetime2(6)",
        });
    }

    // A name inside N'...' and inside [...]: the suites' names have neither character, so doubling both is enough here.
    private static string Name(string value) => value.Replace("'", "''", StringComparison.Ordinal).Replace("]", "]]", StringComparison.Ordinal);
}
