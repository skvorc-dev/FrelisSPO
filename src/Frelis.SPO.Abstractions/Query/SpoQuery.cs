using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>A provider-neutral query over one table: filter, order and page.</summary>
/// <remarks>It selects whole rows in schema column order, or only <paramref name="Columns"/> in the order given. The provider never receives expression trees or SQL text from callers.</remarks>
/// <param name="Table">The table to read.</param>
/// <param name="Where">The filter, or null for all rows.</param>
/// <param name="OrderBy">The ordering keys, in order.</param>
/// <param name="Skip">Rows to skip, or null.</param>
/// <param name="Take">Maximum rows to return, or null; zero returns no rows.</param>
/// <param name="Columns">The columns to return, by name, or null for every column in schema order. Ignored by counts.</param>
public sealed record SpoQuery(SchemaTable Table, SpoPredicate? Where, IReadOnlyList<SpoOrdering> OrderBy, int? Skip, int? Take,
    IReadOnlyList<string>? Columns = null)
{
    private const byte HasSkipBit = 1;
    private const byte HasTakeBit = 2;
    private const byte DistinctBit = 4;

    private int _skip = Skip ?? 0;
    private int _take = Take ?? 0;
    private byte _flags = (byte)((Skip.HasValue ? HasSkipBit : 0) | (Take.HasValue ? HasTakeBit : 0));
    private SpoQueryExpressions? _expressions;

    /// <summary>Rows to skip, or null.</summary>
    public int? Skip
    {
        get => (_flags & HasSkipBit) != 0 ? _skip : null;
        init
        {
            if (value.HasValue)
            {
                _skip = value.Value;
                _flags = (byte)(_flags | HasSkipBit);
            }
            else
            {
                _skip = 0;
                _flags = (byte)(_flags & ~HasSkipBit);
            }
        }
    }

    /// <summary>Maximum rows to return, or null; zero returns no rows.</summary>
    public int? Take
    {
        get => (_flags & HasTakeBit) != 0 ? _take : null;
        init
        {
            if (value.HasValue)
            {
                _take = value.Value;
                _flags = (byte)(_flags | HasTakeBit);
            }
            else
            {
                _take = 0;
                _flags = (byte)(_flags & ~HasTakeBit);
            }
        }
    }

    /// <summary>The alias of <see cref="Table"/>, or null to refer to the table by its name.</summary>
    /// <remarks>When set, every column of the query is rendered qualified with the alias (<c>"alias"."column"</c>). Validated as an identifier by the dialect.</remarks>
    public string? Alias { get; init; }

    /// <summary>The slot of the cached plan this query was built from (card P1.F6.15), or null; the renderer renders from the plan's SQL template when the query fits it.</summary>
    internal SpoRenderSlot? Render { get; init; }

    /// <summary>The columns of <see cref="Table"/> selected as <c>NULL</c>: not granted to the context (card P1.F10.9); null for none.</summary>
    /// <remarks>The position of each column stays, so a row is read as before; its value never leaves the database.</remarks>
    internal IReadOnlyList<string>? Withheld { get; init; }

    /// <summary>Whether the selected columns are distinct: <c>SELECT DISTINCT</c> (card P1.F18.11); only with <see cref="Columns"/>, and a count over it counts distinct rows.</summary>
    /// <remarks>Internal: the translator sets it after it checked that every ordering key is among the selected columns and that each column compares exactly.</remarks>
    internal bool Distinct
    {
        get => (_flags & DistinctBit) != 0;
        init => _flags = value ? (byte)(_flags | DistinctBit) : (byte)(_flags & ~DistinctBit);
    }

    /// <summary>An inner join with a second table, or null for a query over <see cref="Table"/> alone.</summary>
    /// <remarks>The ordering, paging and filter of this query apply to the joined rows; the join's own filter applies to its side. Needs an <see cref="Alias"/>.</remarks>
    public SpoJoin? Join { get; init; }

    /// <summary>The joins after <see cref="Join"/> (card P1.F18.29), in order, each on a column of this query's table or of an earlier join; null for none.</summary>
    /// <remarks>Only with <see cref="Join"/>. The result rows carry this query's columns, then each joined query's, in join order. Every alias differs.</remarks>
    internal IReadOnlyList<SpoJoin>? MoreJoins { get; init; }

    /// <summary>The reference paths the query reads (card P1.F18.2), each one <c>LEFT JOIN</c>, parents first; null for none.</summary>
    /// <remarks>A column named <c>Path.Column</c> anywhere in the query reads the joined table of that path. Needs an <see cref="Alias"/>.</remarks>
    internal IReadOnlyList<SpoReferenceJoin>? References { get; init; }

    /// <summary>A <c>GROUP BY</c> over the rows the query selects, or null for a query of rows (G-01).</summary>
    /// <remarks>
    /// With a grouping, <see cref="Columns"/> is ignored, <see cref="Join"/> must be null, and the ordering names keys or aggregates
    /// (<see cref="SpoGroupOutput.Name"/>). <see cref="Where"/> filters rows before they are grouped.
    /// </remarks>
    public SpoGrouping? Grouping { get; init; }

    /// <summary>Computed value expressions parallel to <see cref="Columns"/> (card P1.F5e.2b); entry <c>i</c> is non-null when slot <c>i</c> is a value expression rather than a stored column.</summary>
    internal IReadOnlyList<SpoValueExpression?>? SelectExpressions
    {
        get => _expressions?.Select;
        init => _expressions = value is null && _expressions?.Aggregate is null
            ? null
            : new SpoQueryExpressions(value, _expressions?.Aggregate);
    }

    /// <summary>The computed value expression for a scalar aggregate (<c>Sum</c>, <c>Min</c>, <c>Max</c>, <c>Average</c>) over a value alias (card P1.F5e.2b).</summary>
    internal SpoValueExpression? AggregateExpression
    {
        get => _expressions?.Aggregate;
        init => _expressions = value is null && _expressions?.Select is null
            ? null
            : new SpoQueryExpressions(_expressions?.Select, value);
    }
}

internal sealed record SpoQueryExpressions(IReadOnlyList<SpoValueExpression?>? Select, SpoValueExpression? Aggregate);
