using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// The translation of a query shape, holding only metadata and the places where a call binds its own values.
/// </summary>
/// <remarks>
/// Immutable. <see cref="Build"/> makes the query of one execution from this execution's values: the filter values go through the same
/// coercion and checks as a cold translation (<see cref="FindPlan"/>), and <c>Skip</c> and <c>Take</c> are worked out again from the counts
/// with the translator's own arithmetic, so a value that fails cold fails warm, and a count never comes from the first execution.
/// </remarks>
internal sealed class QueryPlan
{
    private readonly SpoQuery template;
    private readonly FindPlan? filters;
    private readonly string paging;

    public QueryPlan(SpoQuery template, QueryTerminal terminal, bool readOnly, bool includeDeleted, FindPlan? filters, string paging, IReadOnlyList<IncludeNode> includes, SpoRenderSlot render)
    {
        // Every query built from the plan carries the slot, so the first rendering makes the SQL template the later ones bind (card P1.F6.15).
        this.template = template with { Where = null, Skip = null, Take = null, Render = render };
        Render = render;
        Terminal = terminal;
        ReadOnly = readOnly;
        IncludeDeleted = includeDeleted;
        this.paging = paging;
        this.filters = filters;
        Includes = includes;
    }

    public QueryTerminal Terminal { get; }

    /// <summary>The slot of the plan's SQL template; the queries <see cref="Build"/> makes carry it.</summary>
    public SpoRenderSlot Render { get; }

    public bool ReadOnly { get; }

    public bool IncludeDeleted { get; }

    public IReadOnlyList<IncludeNode> Includes { get; }

    /// <summary>The query for one execution.</summary>
    /// <param name="values">The filter values in the order the translator reads them.</param>
    /// <param name="counts">The <c>Skip</c> and <c>Take</c> arguments in the order they appear.</param>
    public SpoQuery Build(List<object?> values, List<int> counts)
    {
        var query = filters is null ? template : template with { Where = filters.Build(values) };
        if (paging.Length == 0)
            return query;
        // The arithmetic of QueryTranslator.Apply: Skip adds and saturates, Take keeps the smaller.
        var skip = 0;
        int? take = null;
        for (var i = 0; i < paging.Length; i++)
        {
            if (paging[i] == 'S')
                skip = (int)Math.Min((long)skip + Math.Max(0, counts[i]), int.MaxValue);
            else
                take = take is { } current ? Math.Min(current, Math.Max(0, counts[i])) : Math.Max(0, counts[i]);
        }
        return query with { Skip = skip > 0 ? skip : null, Take = take };
    }

    /// <summary>Whether a cold translation made the same query and flags as <see cref="Build"/> did for the same execution (verify mode).</summary>
    public bool SameAs(SpoQuery built, SpoQuery cold, QueryTerminal terminal, bool readOnly, bool includeDeleted, IReadOnlyList<IncludeNode> includes) =>
        terminal == Terminal && readOnly == ReadOnly && includeDeleted == IncludeDeleted
        && PredicateEquality.Same(built.Where, cold.Where) && built.Skip == cold.Skip && built.Take == cold.Take && ReferenceEquals(built.Table, cold.Table)
        && built.OrderBy.SequenceEqual(cold.OrderBy) && built.Columns is null && cold.Columns is null && built.Join is null && cold.Join is null
        && built.Grouping is null && cold.Grouping is null
        && built.Alias == cold.Alias && PredicateEquality.SameReferences(built.References, cold.References)
        && SameIncludes(Includes, includes);

    private static bool SameIncludes(IReadOnlyList<IncludeNode> a, IReadOnlyList<IncludeNode> b)
    {
        if (a.Count != b.Count)
            return false;
        for (var i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i].OwnerInfo, b[i].OwnerInfo) || !ReferenceEquals(a[i].TargetInfo, b[i].TargetInfo)
                || a[i].Association != b[i].Association || !SameIncludes(a[i].Children, b[i].Children))
                return false;
        return true;
    }
}

/// <summary>Structural equality of translated predicates for verify mode: records compare by value, but a <c>byte[]</c> value by content.</summary>
internal static class PredicateEquality
{
    internal static bool SameReferences(IReadOnlyList<SpoReferenceJoin>? a, IReadOnlyList<SpoReferenceJoin>? b)
    {
        if ((a?.Count ?? 0) != (b?.Count ?? 0))
            return false;
        for (var i = 0; i < (a?.Count ?? 0); i++)
        {
            var left = a![i];
            var right = b![i];
            if (left.Path != right.Path || left.Parent != right.Parent || left.ParentColumn != right.ParentColumn
                || !ReferenceEquals(left.Table, right.Table) || left.Column != right.Column || left.Scoped != right.Scoped
                || !ReferenceEquals(left.HierarchyTarget, right.HierarchyTarget) || !Same(left.On, right.On))
                return false;
        }
        return true;
    }

    public static bool Same(SpoPredicate? a, SpoPredicate? b) => (a, b) switch
    {
        (null, null) => true,
        (null, _) or (_, null) => false,
        (SpoAndPredicate x, SpoAndPredicate y) => Same(x.Left, y.Left) && Same(x.Right, y.Right),
        (SpoOrPredicate x, SpoOrPredicate y) => Same(x.Left, y.Left) && Same(x.Right, y.Right),
        (SpoNotPredicate x, SpoNotPredicate y) => Same(x.Operand, y.Operand),
        (SpoComparisonPredicate x, SpoComparisonPredicate y) =>
            x.Column == y.Column && x.Operator == y.Operator && (x.Value is byte[] bx && y.Value is byte[] by ? bx.AsSpan().SequenceEqual(by) : Equals(x.Value, y.Value)),
        (SpoKeyInPredicate x, SpoKeyInPredicate y) =>
            x.Columns.SequenceEqual(y.Columns) && x.Keys.Count == y.Keys.Count && x.Keys.Zip(y.Keys).All(pair => pair.First.Count == pair.Second.Count
                && pair.First.Zip(pair.Second).All(v => v.First is byte[] bx && v.Second is byte[] by ? bx.AsSpan().SequenceEqual(by) : Equals(v.First, v.Second))),
        // A node with no list or array in it compares by value as a record; an unknown node with one would be unequal by reference: a mismatch is the safe answer in verify mode.
        _ => Equals(a, b),
    };
}
