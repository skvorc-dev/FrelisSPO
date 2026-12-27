using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// The query-filter seam of one ObjectSpace (D-88, card P1.F10.7): the registered <see cref="ISpoQueryFilter"/>s asked once per entity type
/// and operation, their answers checked against the entity, ANDed and rendered to the neutral predicate the SQL renderer takes. The named
/// global filters of a class (D-128, card P1.F10.7b) are the first part of its read restriction, in front of the seam's own filters.
/// </summary>
/// <remarks>
/// Only <see cref="RowScope"/> reads it, so the seam joins the one filter pipeline behind the tenant and company scope. The rendered
/// predicate is kept with the answer: the context of an ObjectSpace does not change. A filter that cannot be rendered on the provider
/// fails the statement (SPO1013) and is asked again by the next one, which fails the same way; nothing is evaluated in memory.
/// <para>
/// A global filter restricts reads only, never an update or a delete of an object the ObjectSpace holds. A query may leave out the ones its
/// declaration allows (<c>IgnoreFilter</c>); the answer for such a query is kept under the sorted names it ignores. The tenant, the company
/// and the registered filters are never left out.
/// </para>
/// </remarks>
internal sealed class QueryFilterSeam
{
    private readonly SpoModel model;
    private readonly ISpoExecutionContext context;
    private readonly Func<ISqlDialect?> dialect;
    // The ObjectSpace the seam belongs to, for a filter that reads what the ObjectSpace knows (ISpoSpaceQueryFilter); null in the tests that build a seam alone.
    private readonly ISpoObjectSpace? space;
    private readonly Dictionary<(EntityInfo Info, SpoOperation Operation, string? Ignored, SpoWriteOperation? ExactWrite), SpoPredicate?> answers = [];
    private readonly Lock gate = new();
    private readonly Dictionary<ISpoQueryFilter, Dictionary<(EntityInfo Info, SpoOperation Operation), SpoFilter?>> applicationWriteAnswers
        = new(ReferenceEqualityComparer.Instance);
    // The registered filters behind each answer, without the global filters, for the write gate's checks in memory (card P1.F10.8).
    private readonly Dictionary<(EntityInfo Info, SpoOperation Operation, SpoWriteOperation? ExactWrite), SpoFilter[]> sources = [];
    // The part of each class alone, without the classes above and below it in a hierarchy (card P1.F2b.10).
    private readonly Dictionary<(EntityInfo Info, SpoOperation Operation, SpoWriteOperation? ExactWrite), (SpoPredicate? Predicate, SpoFilter[] Filters)> owns = [];

    // The restriction a keyed write of an object of a hierarchy class carries, per class and operation (card P1.F2b.13).
    private readonly Dictionary<(EntityInfo Info, SpoOperation Operation, SpoWriteOperation? ExactWrite), SpoPredicate?> chains = [];

    private QueryFilterSeam(SpoModel model, ISpoExecutionContext context, Func<ISqlDialect?> dialect, ISpoObjectSpace? space)
    {
        this.space = space;
        this.model = model;
        this.context = context;
        this.dialect = dialect;
    }

    /// <summary>The seam of an ObjectSpace of <paramref name="model"/>, or null when its data layer has no query filter and no class a global filter.</summary>
    /// <param name="model">The model with the layer's filters.</param>
    /// <param name="context">The ObjectSpace's checked context.</param>
    /// <param name="dialect">The dialect of the ObjectSpace's connection, read when a filter is first rendered.</param>
    /// <param name="space">The ObjectSpace, handed to filters that implement <see cref="ISpoSpaceQueryFilter"/>.</param>
    public static QueryFilterSeam? For(SpoModel model, ISpoExecutionContext context, Func<ISqlDialect?> dialect, ISpoObjectSpace? space = null) =>
        model.QueryFilters.Count == 0 && !model.HasGlobalFilters ? null : new(model, context, dialect, space);

    /// <summary>
    /// Forgets every answer, so the next statement asks the filters again (card P1.F14.6b): the security package's commit re-check calls it when it installs newer
    /// knowledge of the context, which the filters read.
    /// </summary>
    public void Forget()
    {
        lock (gate)
        {
            answers.Clear();
            applicationWriteAnswers.Clear();
            sources.Clear();
            owns.Clear();
            chains.Clear();
            readGrants.Clear();
        }
    }

    /// <summary>The restriction on the rows of <paramref name="table"/>'s entity for <paramref name="operation"/>; null for none or for a table that is no entity's.</summary>
    /// <param name="table">The table.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="ignored">The names of the global filters the query leaves out, sorted, for a read of the query's own entity; null for none.</param>
    /// <remarks>
    /// Card P1.F2b.10: the view or the joined read of a class of a hierarchy gets the class's whole restriction (see
    /// <see cref="For(EntityInfo, SpoOperation, IReadOnlyList{string}?, SpoWriteOperation?)"/>). One stored table of a hierarchy gets the filters of the class
    /// that owns the table alone; the keyed write of an object of a hierarchy does not ask it (card P1.F2b.13, <see cref="ForKeyedWrite"/>).
    /// </remarks>
    public SpoPredicate? For(SchemaTable table, SpoOperation operation, IReadOnlyList<string>? ignored = null, SpoWriteOperation? exactWrite = null)
    {
        if (model.EntityOfTable(table) is not { } info)
            return null;
        if (info.Levels is null || ReferenceEquals(table, info.Table) || table.Shape is not null)
            return For(info, operation, ignored, exactWrite);
        return Render(info, operation, operation == SpoOperation.Read && ignored is { Count: > 0 } ? ignored : null, null, exactWrite);
    }

    /// <summary>The restriction on the rows of <paramref name="info"/> for <paramref name="operation"/>, or null.</summary>
    /// <remarks>
    /// Card P1.F2b.10: for a class of a hierarchy, the filters of the class and of every class above it restrict all its rows, and the
    /// filters of each class below it restrict only that class's rows, behind its type condition (<c>NOT spo_type IN (…) OR filter</c>).
    /// A query that leaves out global filters leaves out only the ones of the class it reads.
    /// </remarks>
    public SpoPredicate? For(EntityInfo info, SpoOperation operation, IReadOnlyList<string>? ignored = null, SpoWriteOperation? exactWrite = null)
    {
        // Only a read is restricted by a global filter, so only a read has a different answer when one is left out.
        var key = (info, operation, operation == SpoOperation.Read && ignored is { Count: > 0 } ? string.Join('\u001f', ignored) : null, exactWrite);
        lock (gate)
        {
            if (answers.TryGetValue(key, out var known))
                return known;
        }
        var used = key.Item3 is null ? new List<SpoFilter>() : null;
        var rendered = info.Levels is null
            ? Render(info, operation, key.Item3 is null ? null : ignored, used, exactWrite)
            : Hierarchy(info, operation, key.Item3 is null ? null : ignored, used, exactWrite);
        lock (gate)
        {
            answers[key] = rendered;
            if (used is not null)
                sources[(info, operation, exactWrite)] = [.. used];
        }
        return rendered;
    }

    /// <summary>
    /// The registered query filters of <paramref name="info"/> for <paramref name="operation"/>, without the class's global filters: for
    /// the write gate (card P1.F10.8), which evaluates them in memory against one object. A global filter is not a security rule and does
    /// not restrict writes (D-128), so it is not among them. Empty for none. Each filter is asked only once. For a class of a hierarchy the filters of the classes above it come first (card P1.F2b.10).
    /// </summary>
    public IReadOnlyList<SpoFilter> Filters(EntityInfo info, SpoOperation operation, SpoWriteOperation? exactWrite = null)
    {
        For(info, operation, exactWrite: exactWrite);
        lock (gate)
            return sources.TryGetValue((info, operation, exactWrite), out var used) ? used : [];
    }

    /// <summary>
    /// The restriction of a keyed write (update, soft delete, restore, delete) of an object of the hierarchy class <paramref name="info"/>
    /// (card P1.F2b.13): the filters of <paramref name="operation"/> of the class and of every class above it, never those of the classes
    /// below it, which restrict their own rows only. Null when no filter applies.
    /// </summary>
    /// <remarks>
    /// The row is the class's own, so the answer carries no type condition of the classes below. It is one instance per class and operation,
    /// which the row scope keeps its statements for.
    /// </remarks>
    public SpoPredicate? ForKeyedWrite(EntityInfo info, SpoOperation operation, SpoWriteOperation? exactWrite = null)
    {
        lock (gate)
        {
            if (chains.TryGetValue((info, operation, exactWrite), out var known))
                return known;
        }
        SpoPredicate? combined = null;
        foreach (var above in model.AncestorsOf(info))
            if (Render(above, operation, null, null, exactWrite) is { } predicate)
                combined = combined is null ? predicate : new SpoAndPredicate(combined, predicate);
        lock (gate)
            return chains.TryAdd((info, operation, exactWrite), combined) ? combined : chains[(info, operation, exactWrite)];
    }

    private readonly Dictionary<EntityInfo, bool> readGrants = [];

    /// <summary>
    /// Whether the context may read <paramref name="info"/> at all (D-178 (1)): false when a filter that implements <see cref="ISpoSpaceQueryFilter"/> says so.
    /// Asked once per class and kept, like the filters' answers; always true for a system ObjectSpace.
    /// </summary>
    public bool GrantsRead(EntityInfo info)
    {
        if (context.IsSystem || space is null)
            return true;
        lock (gate)
        {
            if (readGrants.TryGetValue(info, out var known))
                return known;
        }
        var granted = true;
        foreach (var source in model.QueryFilters)
            if (source is ISpoSpaceQueryFilter withSpace && !withSpace.GrantsRead(info.Metadata, Ready(space), space))
                granted = false;
        lock (gate)
            readGrants[info] = granted;
        return granted;
    }

    /// <summary>Whether the current read seam permits every row of this class, disregarding named filters that a query can ignore.</summary>
    internal bool AllowsEveryRow(EntityInfo info)
    {
        if (info.Levels is null)
            return AllowsEveryOwnRow(info);
        foreach (var ancestor in model.AncestorsOf(info))
            if (!AllowsEveryOwnRow(ancestor))
                return false;
        foreach (var descendant in model.ClassesOf(info))
            if (!ReferenceEquals(descendant, info) && !AllowsEveryOwnRow(descendant))
                return false;
        return true;
    }

    private bool AllowsEveryOwnRow(EntityInfo info)
    {
        if (!GrantsRead(info))
            return false;
        var own = Own(info, SpoOperation.Read, null);
        if (!info.GlobalFilters.Any(static filter => filter.CanIgnore))
            return own.Predicate is null || ConstantValue(own.Predicate) == true;

        // The ordinary cached answer includes the convenience filters. Re-render only mandatory globals and the
        // registered filters already used in that answer; never ask a registered filter again or suppress its restriction.
        foreach (var global in info.GlobalFilters)
            if (!global.CanIgnore && ConstantValue(RenderFilter(global.Filter, info)) != true)
                return false;
        foreach (var filter in own.Filters)
            if (ConstantValue(RenderFilter(filter, info)) != true)
                return false;
        return true;
    }

    // Only structural constants are proved here. Anything depending on a row remains restricted.
    private static bool? ConstantValue(SpoPredicate predicate) => predicate switch
    {
        SpoConstantPredicate c => c.Value,
        SpoAndPredicate a => ConstantValue(a.Left) & ConstantValue(a.Right),
        SpoOrPredicate o => ConstantValue(o.Left) | ConstantValue(o.Right),
        SpoNotPredicate n => !ConstantValue(n.Operand),
        _ => null,
    };

    // Card P1.F14.6: a filter that reads what the ObjectSpace knows of its context is asked after the ObjectSpace's first database call has refreshed that
    // knowledge; a sync call reaches the seam before it opens its connection (the plan key of FindObject, for one), so the seam opens it first.
    private ISpoExecutionContext Ready(ISpoObjectSpace target)
    {
        (target as SpoObjectSpace)?.EnsureContextKnown();
        return context;
    }

    /// <summary>Whether any filter restricts <paramref name="info"/> for any operation: such a class is read and written without typed row access.</summary>
    public bool Restricts(EntityInfo info) =>
        For(info, SpoOperation.Read) is not null || For(info, SpoOperation.Update) is not null || For(info, SpoOperation.Delete) is not null;

    // The restriction of a class of a hierarchy (card P1.F2b.10). Fail closed: a filter declared for any class whose rows the statement can
    // return takes part, never only the one of the class that owns the table.
    private SpoPredicate? Hierarchy(EntityInfo info, SpoOperation operation, IReadOnlyList<string>? ignored, List<SpoFilter>? used, SpoWriteOperation? exactWrite)
    {
        SpoPredicate? combined = null;
        foreach (var above in model.AncestorsOf(info))
            if (Render(above, operation, ReferenceEquals(above, info) ? ignored : null, used, exactWrite) is { } predicate)
                combined = combined is null ? predicate : new SpoAndPredicate(combined, predicate);
        foreach (var below in model.ClassesOf(info))
        {
            if (ReferenceEquals(below, info) || below.Table.TypeFilter is not { } type || Render(below, operation, null, null, exactWrite) is not { } own)
                continue;
            var conditioned = new SpoOrPredicate(new SpoNotPredicate(type), own);
            combined = combined is null ? conditioned : new SpoAndPredicate(combined, conditioned);
        }
        return combined;
    }

    // A class of a hierarchy takes part in the answers of the classes above and below it; its own part is asked once (card P1.F2b.10).
    private SpoPredicate? Render(EntityInfo info, SpoOperation operation, IReadOnlyList<string>? ignored, List<SpoFilter>? used, SpoWriteOperation? exactWrite)
    {
        if (ignored is not null)
            return RenderOwn(info, operation, ignored, used, exactWrite);
        var own = Own(info, operation, exactWrite);
        used?.AddRange(own.Filters);
        return own.Predicate;
    }

    private (SpoPredicate? Predicate, SpoFilter[] Filters) Own(EntityInfo info, SpoOperation operation, SpoWriteOperation? exactWrite)
    {
        (SpoPredicate? Predicate, SpoFilter[] Filters) own;
        lock (gate)
            own = owns.TryGetValue((info, operation, exactWrite), out var known) ? known : default;
        if (own.Filters is null)
        {
            var filters = new List<SpoFilter>();
            own = (RenderOwn(info, operation, null, filters, exactWrite), [.. filters]);
            lock (gate)
                owns[(info, operation, exactWrite)] = own;
        }
        return own;
    }

    private SpoPredicate RenderFilter(SpoFilter filter, EntityInfo info) =>
        FilterRenderer.Render(filter, info, context, dialect(), model.Provider.Name, null, null, model.FindEntity, rowFilter: true);

    private SpoPredicate? RenderOwn(EntityInfo info, SpoOperation operation, IReadOnlyList<string>? ignored, List<SpoFilter>? used, SpoWriteOperation? exactWrite)
    {
        SpoPredicate? combined = null;
        if (operation == SpoOperation.Read)
            foreach (var global in info.GlobalFilters)
            {
                if (ignored is not null && ignored.Contains(global.Name, StringComparer.Ordinal))
                    continue;
                var predicate = RenderFilter(global.Filter, info);
                combined = combined is null ? predicate : new SpoAndPredicate(combined, predicate);
            }
        // A system ObjectSpace skips the registered query filters, a security seam (card P1.F10.10); the named global filters of the
        // classes are part of the model, like soft delete, and stay.
        // A view marked [SpoViewUnrestricted] opts out of registered query filters too (card P1.F19.4); tenant and company isolation stay.
        if (context.IsSystem || info.ViewUnrestrictedReason is not null)
            return combined;
        foreach (var source in model.QueryFilters)
        {
            var answer = FilterFor(source, info, operation, exactWrite);
            // Fail closed (card P1.F19.4): a view without its own declaration shows nothing when a registered filter restricts one of its sources.
            // For an application's filter a rule for the view is such a declaration. A filter that answers from grants (the security package) is
            // not: what it grants on the view only narrows, so its sources are asked whatever it answered.
            var granting = source is ISpoSpaceQueryFilter && space is not null;
            if ((granting ? !SpoFilter.False.Equals(answer) : answer is null)
                && info.IsView && info.GlobalFilters.Count == 0 && info.ViewSourceEntities is { Count: > 0 } viewSources
                && RestrictsAny(source, viewSources, operation, exactWrite))
                answer = SpoFilter.False;
            if (answer is not { } filter)
                continue;
            Check(source, filter, info);
            var predicate = RenderFilter(filter, info);
            used?.Add(filter);
            combined = combined is null ? predicate : new SpoAndPredicate(combined, predicate);
        }
        return combined;
    }

    // Whether the filter restricts a source of a view: asked for every class whose filter takes part in a read of the source (see Hierarchy).
    private bool RestrictsAny(ISpoQueryFilter source, IReadOnlyList<EntityInfo> sources, SpoOperation operation, SpoWriteOperation? exactWrite)
    {
        foreach (var src in sources)
            foreach (var part in model.FilteredWith(src))
            {
                var answer = FilterFor(source, part, operation, exactWrite);
                if (answer is not null)
                    return true;
            }
        return false;
    }

    // An application sees the public operation and gives the same answer for all of its internal write variants.
    private SpoFilter? FilterFor(ISpoQueryFilter source, EntityInfo info, SpoOperation operation, SpoWriteOperation? exactWrite)
    {
        if (source is ISpoSpaceQueryFilter withSpace && space is not null)
            return withSpace.FilterFor(info.Metadata, operation, Ready(space), space, exactWrite);
        if (operation == SpoOperation.Read)
            return source.FilterFor(info.Metadata, operation, context);

        lock (gate)
            if (applicationWriteAnswers.TryGetValue(source, out var cached) && cached.TryGetValue((info, operation), out var known))
                return known;
        var filter = source.FilterFor(info.Metadata, operation, context);
        lock (gate)
        {
            if (!applicationWriteAnswers.TryGetValue(source, out var cached))
                applicationWriteAnswers[source] = cached = [];
            cached[(info, operation)] = filter;
        }
        return filter;
    }

    // The renderer matches fields by name (card P1.F10.6a), so a filter built for another entity would read the wrong columns. A filter
    // over one of FrankenSPO's base classes (a rule on CreatedBy for every class) fits any entity whose table has its fields.
    private static void Check(ISpoQueryFilter source, SpoFilter filter, EntityInfo info)
    {
        if (BuiltFor(filter, info.Metadata.ClrName))
            return;
        throw new SpoObjectSpaceException(SpoObjectSpaceException.QueryFilterEntityMismatch,
            CoreMessages.QueryFilterEntityMismatch(source.GetType().Name, filter.EntityType!.Name, info.Metadata.ClrName)) { EntityName = info.Metadata.ClrName }; // Safe: a filter without an entity type fits any entity
    }

    /// <summary>Whether <paramref name="filter"/> fits the entity named <paramref name="clrName"/>: built for it, for a base class of FrankenSPO, or for none.</summary>
    internal static bool BuiltFor(SpoFilter filter, string clrName) =>
        filter.EntityType is not { } type
        || string.Equals(type.FullName?.Replace('+', '.'), clrName, StringComparison.Ordinal)
        || type.Assembly == typeof(SPOLiteObject).Assembly;
}
