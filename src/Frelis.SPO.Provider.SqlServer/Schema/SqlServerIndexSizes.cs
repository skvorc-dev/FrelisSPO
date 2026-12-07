using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer.Resources;

namespace Frelis.SPO.Provider.SqlServer.Schema;

/// <summary>
/// The declared size of every column on SQL Server and the check that each key and unique index fits (card P1.F12.2). SQL Server
/// only warns when an index that may get too wide is created and fails later, at the insert; FrankenSPO refuses the model instead.
/// </summary>
/// <remarks>
/// <para><b>String lengths:</b> a column with a declared length (<c>[SpoMaxLength]</c>, D-130) is <c>nvarchar(n)</c> up to 4 000
/// characters and <c>nvarchar(max)</c> above. Without one, a string column that is part of the primary key, of a
/// unique key or of a foreign key is <c>nvarchar(450)</c>; every other string column is <c>nvarchar(max)</c> (owner, 2026-11-13).
/// 450 characters are 900 bytes, the most a clustered key may have. A foreign key column must have the length of the key it refers to,
/// which is why it is bounded as well. In a table of tenant mode the length is 442 (884 bytes), since the 16-byte tenant column
/// leads every key (card P1.F10.3a).</para>
/// <para>Limits: a clustered key (the primary key) at most 900 bytes, a non-clustered key (a unique index) at most 1 700 bytes.</para>
/// </remarks>
internal static class SqlServerIndexSizes
{
    /// <summary>The longest <c>nvarchar(n)</c>; a longer text is <c>nvarchar(max)</c>.</summary>
    public const int MaxBoundedLength = 4000;

    /// <summary>The length of a key or indexed string column without a declared length, in characters.</summary>
    public const int IndexedStringLength = 450;

    /// <summary>
    /// The same length in a table of tenant mode (D-88, card P1.F10.3a): the 16 bytes of the tenant column lead every key, so 442
    /// characters (884 bytes) keep a key of the tenant column and one string inside the 900 bytes of a clustered key. A declared
    /// length is not changed; one that does not fit is refused like any other key (<c>SPO1104</c>).
    /// </summary>
    public const int TenantIndexedStringLength = 442;

    /// <summary>
    /// The same length in every table of a model in company mode with tenant mode (D-156, card P1.F10.5a-1): the unique key ([tenant,]
    /// company, <c>Id</c>) of a company-owned table holds 32 bytes of hidden columns, so 434 characters (868 bytes) keep it inside 900 bytes.
    /// Every table of the model takes it, so a reference column has the length of the key it refers to. Company mode without tenant mode
    /// takes <see cref="TenantIndexedStringLength"/>.
    /// </summary>
    public const int CompanyIndexedStringLength = 434;

    /// <summary>The length of the text key column of the migration history table (the stream name), in characters.</summary>
    public const int HistoryKeyLength = 128;

    public const int ClusteredKeyBytes = 900;
    public const int NonClusteredKeyBytes = 1700;

    /// <summary>Whether the column is part of the primary key, a unique key or a foreign key of its table.</summary>
    public static bool IsIndexed(SchemaTable table, string column)
    {
        if (Contains(table.PrimaryKey, column))
            return true;
        foreach (var unique in table.UniqueKeys)
        {
            if (Contains(unique, column))
                return true;
        }
        foreach (var key in table.ForeignKeys)
        {
            if (Contains(key.Columns, column))
                return true;
        }
        return false;
    }

    /// <summary>The length of an enum stored as text, in characters.</summary>
    /// <remarks>
    /// Fixed, not the longest member name: a migration creates such a column without knowing the names, and the table a migration
    /// creates must be the table the model creates. A member name above it is refused at activation (<c>SPO1106</c>).
    /// </remarks>
    public const int EnumTextLength = 128;

    /// <summary>The declared length of a text column in characters, or null for <c>nvarchar(max)</c>.</summary>
    public static int? StringLength(SchemaTable table, SchemaColumn column)
    {
        if (column.EnumFormat.IsText())
            return EnumTextLength;
        // D-130: a declared length is the column's length, up to what nvarchar(n) takes; above that the column is nvarchar(max)
        // and the value check alone bounds it (such a column cannot be part of a key or an index).
        if (column.MaxLength is { } declared)
            return declared <= MaxBoundedLength ? declared : null;
        if (!IsIndexed(table, column.Name))
            return null;
        return (table.TenantColumn is not null, table.CompanyMode) switch
        {
            (true, true) => CompanyIndexedStringLength,
            (false, false) => IndexedStringLength,
            _ => TenantIndexedStringLength,
        };
    }

    /// <summary>Whether the column is stored as text: a string, or an enum in the text format.</summary>
    public static bool IsText(SchemaColumn column) => column.StorageType == SpoStorageType.String || column.EnumFormat.IsText();

    /// <summary>The most bytes the column's value takes in an index key, or null when the column cannot be part of one (<c>nvarchar(max)</c>, <c>varbinary(max)</c>).</summary>
    public static int? KeyBytes(SchemaTable table, SchemaColumn column) => IsText(column)
        ? (StringLength(table, column) is { } length ? 2 * length : null)
        : column.StorageType switch
    {
        // Always uniqueidentifier on SQL Server, whatever text or binary form the other providers use.
        SpoStorageType.Guid => 16,
        SpoStorageType.Boolean => 1,
        SpoStorageType.Int32 => 4,
        SpoStorageType.Int64 => 8,
        SpoStorageType.Double => 8,
        SpoStorageType.Decimal => DecimalBytes(column.Precision),
        // datetime2(6) for both; a date is 3 bytes and a time(6) 5.
        SpoStorageType.DateTime or SpoStorageType.DateTimeOffset => 8,
        SpoStorageType.DateOnly => 3,
        SpoStorageType.TimeOnly => 5,
        // Only a bounded binary column (the keyed hash of a searchable protected field, card P1.F16.5) fits an index key.
        SpoStorageType.Binary => column.MaxLength,
        _ => null,
    };

    /// <summary>Refuses a model whose primary key, a unique key or an index is wider than SQL Server can index.</summary>
    /// <exception cref="SpoSqlServerActivationException">
    /// A key is too wide (<c>SPO1104</c>; the message names the table and the columns), or an index is on a text column without a
    /// length (<c>SPO1122</c>; the message names the index, the table and the column).
    /// </exception>
    public static void Check(SchemaModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        foreach (var table in model.Tables)
        {
            if (table.PrimaryKey.Count > 0)
                CheckKey(table, table.PrimaryKey, ClusteredKeyBytes);
            foreach (var unique in table.UniqueKeys)
                CheckKey(table, unique, NonClusteredKeyBytes);
            foreach (var index in table.Indexes)
            {
                // An index does not bound its text columns: a migration that creates the index later could not know the length
                // the column was created with, so the table a migration creates would not be the table the model creates. A text
                // column of an index needs a length of its own (it has one as a key, unique key or reference column).
                foreach (var name in index.Columns)
                {
                    if (Find(table, name) is { } column && IsText(column) && StringLength(table, column) is null)
                        throw new SpoSqlServerActivationException(
                            SpoSqlServerActivationKind.IndexColumnUnbounded, SqlServerMessages.IndexColumnUnbounded(index.Name, table.Name, name));
                }
                CheckKey(table, index.Columns, NonClusteredKeyBytes);
            }
        }
    }

    private static void CheckKey(SchemaTable table, IReadOnlyList<string> columns, int limit)
    {
        var bytes = 0;
        foreach (var name in columns)
        {
            var column = Find(table, name);
            // A column the schema does not know is reported by the schema builder, not here.
            if (column is null)
                continue;
            // Safe: every column of a key or unique key is indexed, so a string has its bounded length and a size.
            bytes += KeyBytes(table, column) ?? limit + 1;
        }
        if (bytes > limit)
        {
            throw new SpoSqlServerActivationException(
                SpoSqlServerActivationKind.IndexKeyTooLarge, SqlServerMessages.IndexKeyTooLarge(table.Name, string.Join(", ", columns), bytes, limit));
        }
    }

    // decimal(p, s): 5 bytes up to precision 9, 9 up to 19, 13 up to 28, 17 above.
    private static int DecimalBytes(int? precision) => precision switch
    {
        null => 17,
        <= 9 => 5,
        <= 19 => 9,
        <= 28 => 13,
        _ => 17,
    };

    private static SchemaColumn? Find(SchemaTable table, string name)
    {
        var columns = table.Columns;
        for (var i = 0; i < columns.Count; i++)
        {
            if (string.Equals(columns[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return columns[i];
        }
        return null;
    }

    private static bool Contains(IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
        {
            if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
