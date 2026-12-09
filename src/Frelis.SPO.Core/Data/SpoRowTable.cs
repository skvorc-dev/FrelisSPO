using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.Data;

/// <summary>A table bound for typed row access (D-107): which slot each column holds. A provider keeps its own binding in a subclass.</summary>
/// <remarks>Built once per entity and model by <see cref="ISpoRowConnection.BindRows"/>; immutable, so it may be shared by every ObjectSpace of the model.</remarks>
internal abstract class SpoRowTable
{
    private readonly ExistingColumnMap? existingColumns;

    protected SpoRowTable(SchemaTable table, IReadOnlyList<int> columnSlots, ExistingColumnMap? existingColumns = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(columnSlots);
        if (columnSlots.Count != table.Columns.Count)
            throw new ArgumentException(nameof(columnSlots), nameof(columnSlots));
        Table = table;
        this.existingColumns = existingColumns;
        ColumnSlots = [.. columnSlots];
        SlotCount = ColumnSlots.Length == 0 ? 0 : ColumnSlots.Max() + 1;
        var primaryKey = new SchemaColumn[table.PrimaryKey.Count];
        for (var i = 0; i < primaryKey.Length; i++)
            primaryKey[i] = FindColumn(table.PrimaryKey[i]) ?? throw new ArgumentException(table.PrimaryKey[i], nameof(table));
        PrimaryKeyColumns = primaryKey;
    }

    /// <summary>The table.</summary>
    public SchemaTable Table { get; }

    /// <summary>The primary-key columns of <see cref="Table"/>, in key order.</summary>
    public SchemaColumn[] PrimaryKeyColumns { get; }

    /// <summary>The slot of each column, in schema column order; -1 for a column no slot reads or writes.</summary>
    public int[] ColumnSlots { get; }

    /// <summary>One more than the highest slot: the length of a slot-indexed array.</summary>
    public int SlotCount { get; }

    /// <summary>Finds the column with <paramref name="name"/> on <see cref="Table"/> (case-insensitive), or null.</summary>
    public SchemaColumn? FindColumn(string name)
    {
        var columns = Table.Columns;
        for (var i = 0; i < columns.Count; i++)
        {
            if (string.Equals(columns[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return existingColumns?.Bind(Table, columns[i], i) ?? columns[i];
        }
        return null;
    }

    /// <summary>A slot-indexed array of the columns, each with its schema position; a slot without a column holds null and -1.</summary>
    public (SchemaColumn?[] Columns, int[] Positions) BySlot()
    {
        var columns = new SchemaColumn?[SlotCount];
        var positions = Enumerable.Repeat(-1, SlotCount).ToArray();
        for (var i = 0; i < ColumnSlots.Length; i++)
        {
            if (ColumnSlots[i] is var slot and >= 0)
                (columns[slot], positions[slot]) = (existingColumns?.Bind(Table, Table.Columns[i], i) ?? Table.Columns[i], i);
        }
        return (columns, positions);
    }
}

/// <summary>Identifies the ordered set of schema column positions an UPDATE sets (P1.F6a.2).</summary>
/// <remarks>Ascending positions below 64 fit in one 64-bit mask without allocating; wider or unordered sets keep a copy of the positions.</remarks>
internal readonly struct SpoColumnMask : IEquatable<SpoColumnMask>
{
    private readonly ulong _bits;
    private readonly int[]? _columns;

    public SpoColumnMask(IReadOnlyList<int> columns)
    {
        ulong bits = 0;
        var previous = -1;
        for (var i = 0; i < columns.Count; i++)
        {
            var column = columns[i];
            if (column <= previous || (uint)column >= 64)
            {
                _bits = 0;
                _columns = [.. columns];
                return;
            }
            bits |= 1UL << column;
            previous = column;
        }
        _bits = bits;
        _columns = null;
    }

    public bool Equals(SpoColumnMask other)
    {
        if (_columns is null && other._columns is null)
            return _bits == other._bits;
        if (_columns is null || other._columns is null)
            return false;
        return _columns.AsSpan().SequenceEqual(other._columns);
    }

    public override bool Equals(object? obj) => obj is SpoColumnMask other && Equals(other);

    public override int GetHashCode()
    {
        if (_columns is null)
            return _bits.GetHashCode();
        var hash = new HashCode();
        foreach (var column in _columns)
            hash.Add(column);
        return hash.ToHashCode();
    }
}

/// <summary>Cache key of a rendered UPDATE statement and parameter binding on a <see cref="SpoRowTable"/> (P1.F6a.2).</summary>
/// <param name="columns">The columns the statement sets.</param>
/// <param name="versionColumn">The version column of the condition, or null.</param>
/// <param name="companies">The number of active companies in the condition behind the key (card P1.F6.3): their markers are part of the text;
/// -1 for no company condition (a table that is not company-owned, or every company of the tenant).</param>
internal readonly struct SpoRowUpdateKey(SpoColumnMask columns, string? versionColumn, int companies = -1) : IEquatable<SpoRowUpdateKey>
{
    public SpoColumnMask Columns { get; } = columns;

    public string? VersionColumn { get; } = versionColumn;

    public int Companies { get; } = companies;

    /// <summary>The <c>companies</c> of a key for statements on <paramref name="keyed"/>: the number of its active companies, or -1 without a company condition.</summary>
    public static int CompaniesOf(SchemaTable? keyed) => keyed?.CompanyScope?.Count ?? -1;

    public bool Equals(SpoRowUpdateKey other) =>
        Columns.Equals(other.Columns) && Companies == other.Companies && string.Equals(VersionColumn, other.VersionColumn, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is SpoRowUpdateKey other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(Columns, Companies, VersionColumn is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(VersionColumn));
}
