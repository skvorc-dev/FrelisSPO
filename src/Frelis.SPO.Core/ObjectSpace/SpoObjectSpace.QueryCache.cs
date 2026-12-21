using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// Entity queries and FindObject share the layer's Queries partition. On each call the current operands bind to the plan and the current row scope is applied.
internal sealed partial class SpoObjectSpace
{
    private static readonly IReadOnlyList<string> NoIgnoredFilters = [];

    // The key of a plan: the kind and the shape text, then the entity, dialect and scope's shape; never a value. False when it cannot be keyed safely.
    private bool TryPlanKey(string kind, string shape, EntityInfo info, out StatementShapeKey key)
    {
        // The part after the shape is the entity, the dialect and the model's tenant and company mode, never an ObjectSpace's scope: the row scope is added to a
        // query after its plan, by each ObjectSpace for itself (see SpoModel.ScopeShape). A very long shape is not kept: the key size is bounded, and it is translated each time.
        if (shape.Length > MaxCachedShapeLength)
        {
            key = null!;
            return false;
        }
        key = StatementShapeKey.Compose(kind, shape, model.ScopeShape(info, Dialect));
        return true;
    }

    // About a hundred comparisons. Plans of server-mode SpoFilter pages share the Queries partition, which the cache bounds by count, so each key is bounded in size too.
    private const int MaxCachedShapeLength = 2_048;

    private (SpoQuery Query, QueryTerminal Terminal, Projection? Projection, Func<IReadOnlyList<object?>, object?>? Project, int? AggregateColumn, IReadOnlyList<IncludeNode> Includes, bool IncludeDeleted, bool ReadOnly, IReadOnlyList<string> IgnoredFilters, EntityInfo Target)
        TranslateCold(Expression expression, EntityInfo info, List<FindSlot>? slots = null, ValueTape? tape = null, bool verifyCache = false) =>
        QueryTranslator.Translate(expression, info, Dialect, InfoFor, this, model.FindEntity, model.OrderingCollations, slots, tape, verifyCache);

    /// <summary>Translates an entity query or binds its current operands to a cached translation.</summary>
    private (SpoQuery Query, QueryTerminal Terminal, Projection? Projection, Func<IReadOnlyList<object?>, object?>? Project, int? AggregateColumn, IReadOnlyList<IncludeNode> Includes, bool IncludeDeleted, bool ReadOnly, IReadOnlyList<string> IgnoredFilters, EntityInfo Target)
        TranslateQuery(Expression expression, EntityInfo info)
    {
        if (model.StatementCache is not { } cache)
            return TranslateCold(expression, info);
        // A bare root (Query<T>().ToList()) has nothing to translate and a select list that is cheap to render: measured, the scan and the key cost
        // more than they save, so it keeps the path it always had.
        if (expression is ConstantExpression)
            return TranslateCold(expression, info);
        var scanned = SimpleShape.TryScan(expression, info, model.FindEntity, Dialect, out var shape);
        if (!scanned || !TryPlanKey("q:", shape.Key, info, out var key))
        {
            cache.NoteUncacheable();
            return TranslateCold(expression, info, tape: shape.Filters.Tape.ForTranslator);
        }

        var known = cache.TryGet(StatementPartition.Queries, key)?.Binding as QueryPlan;
        openedTrace?.NoteCache(known is not null); // card P1.F6.11
        if (known is { } plan)
        {
            var projected = plan.Project(shape.ProjectionOperands);
            var built = plan.Build(shape.Filters.Values, shape.Counts);
            if (projected?.Expressions is { } expressions && built.Columns is not null)
                built = built with { SelectExpressions = expressions };
            if (cache.Verify)
            {
                var cold = TranslateCold(expression, info, tape: shape.Filters.Tape.ForTranslator, verifyCache: true);
                if (!plan.SameAs(built, cold.Query, cold.Terminal, cold.ReadOnly, cold.IncludeDeleted, cold.Includes))
                    throw new StatementCacheMismatchException();
            }
            Func<IReadOnlyList<object?>, object?>? project = projected is null ? plan.GroupProject : projected.Build;
            return (built, plan.Terminal, projected, project, null, plan.Includes, plan.IncludeDeleted, plan.ReadOnly, NoIgnoredFilters, info);
        }

        var slots = new List<FindSlot>(shape.Filters.Values.Count);
        var tape = shape.Filters.Tape;
        var translated = TranslateCold(expression, info, slots, tape.ForTranslator); // a failure is never cached
        // Cached only when the translator read exactly the values the scan keyed, and nothing else, in the same order: otherwise the key may miss an input.
        if (!tape.Poisoned && !tape.Unscanned && !tape.Unread && Agree(slots, shape.Filters.Values)
            && translated.AggregateColumn is null && ReferenceEquals(translated.Target, info)
            && translated.IgnoredFilters.Count == 0 && translated.Query.Join is null
            && translated.Query.AggregateExpression is null && translated.Query.OrderBy.All(static order => order.Expression is null)
            && StructuralGrouping(translated.Query.Grouping))
        {
            var render = NewRenderSlot(cache);
            var where = translated.Query.Where;
            var having = translated.Query.Grouping?.Having;
            var predicate = where is not null && having is not null ? new SpoAndPredicate(where, having) : where ?? having;
            var filters = predicate is null ? null : FindPlan.TryCreate(predicate, slots, null, render);
            var projection = translated.Projection is { } selected ? ProjectionPlan.TryCreate(selected, shape.ProjectionOperands) : null;
            if ((predicate is not null && filters is null) || (translated.Projection is not null && projection is null))
            {
                cache.NoteUncacheable();
                return translated;
            }
            var made = new QueryPlan(translated.Query, translated.Terminal, translated.ReadOnly, translated.IncludeDeleted, filters, shape.Paging,
                translated.Includes, render, projection, translated.Query.Grouping is null ? null : translated.Project);
            cache.Add(StatementPartition.Queries, key, new StatementCacheEntry(string.Empty, [], made));
            if (translated.Query.Grouping is null && translated.Query.SelectExpressions is null)
                translated.Query = translated.Query with { Render = made.Render };
        }
        else
            cache.NoteUncacheable();
        return translated;
    }

    // Computed group keys and outputs can contain value expressions; a group plan only retains mapped columns and aggregate metadata.
    private static bool StructuralGrouping(SpoGrouping? grouping) => grouping is null
        || grouping.KeyExpressions is null && grouping.Outputs.All(static output => output.Expression is null);

    // The slot of a new plan's SQL template (card P1.F6.15); it counts into the cache and follows its verify mode.
    private static SpoRenderSlot NewRenderSlot(SpoStatementCache cache) => new(cache.Verify, cache.NoteRender);

    /// <summary>The predicate of a <c>FindObject</c> call, from the plan of its shape when there is one (the shared cache replaced the private one of step F5).</summary>
    /// <param name="shape">The scan of the predicate.</param>
    /// <param name="render">The slot of the plan's SQL template, which the query made from the predicate carries; null for a shape that is translated each time.</param>
    private SpoPredicate FindPredicate<T>(Expression<Func<T, bool>> predicate, EntityInfo info, FindShape shape, List<SpoReferenceJoin> joins, out SpoRenderSlot? render)
    {
        render = null;
        if (model.StatementCache is not { } cache || !TryPlanKey("find:", shape.Key, info, out var key))
        {
            model.StatementCache?.NoteUncacheable();
            return QueryTranslator.TranslatePredicate(predicate, info, Dialect, [], model.FindEntity, shape.Tape.ForTranslator, joins, this);
        }
        var known = cache.TryGet(StatementPartition.Queries, key)?.Binding as FindPlan;
        openedTrace?.NoteCache(known is not null); // card P1.F6.11
        if (known is { } plan)
        {
            var built = plan.Build(shape.Values);
            if (cache.Verify)
            {
                List<SpoReferenceJoin> checkedJoins = [];
                var cold = QueryTranslator.TranslatePredicate(predicate, info, Dialect, [], model.FindEntity, shape.Tape.ForTranslator, checkedJoins, this);
                if (!PredicateEquality.Same(built, cold) || !PredicateEquality.SameReferences(plan.References, checkedJoins))
                    throw new StatementCacheMismatchException();
            }
            joins.AddRange(plan.References);
            render = plan.Render;
            return built;
        }
        var slots = new List<FindSlot>(shape.Values.Count);
        var tape = shape.Tape;
        var where = QueryTranslator.TranslatePredicate(predicate, info, Dialect, slots, model.FindEntity, tape.ForTranslator, joins, this);
        if (!tape.Poisoned && !tape.Unscanned && !tape.Unread && Agree(slots, shape.Values)
            && FindPlan.TryCreate(where, slots, [.. joins], NewRenderSlot(cache)) is { } made)
        {
            render = made.Render;
            cache.Add(StatementPartition.Queries, key, new StatementCacheEntry(string.Empty, [], made));
        }
        else
            cache.NoteUncacheable();
        return where;
    }
}
