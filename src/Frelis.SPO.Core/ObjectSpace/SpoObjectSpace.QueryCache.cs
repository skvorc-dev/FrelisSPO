using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// The translation cache for simple queries, FindObject and SpoFilter plans (cards P1.F6b.3, P1.F6.5, D-118 (2)): the second execution of a shape takes the
// plan of the first, with its own values, and translates nothing. The plans live in the Queries partition of the layer's statement cache.
internal sealed partial class SpoObjectSpace
{
    private static readonly IReadOnlyList<IncludeNode> NoIncludes = [];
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
        TranslateCold(Expression expression, EntityInfo info, List<FindSlot>? slots = null, ValueTape? tape = null) =>
        QueryTranslator.Translate(expression, info, Dialect, InfoFor, this, model.FindEntity, model.OrderingCollations, slots, tape);

    /// <summary>Translates a query expression, from the plan of its shape when it is a simple one.</summary>
    private (SpoQuery Query, QueryTerminal Terminal, Projection? Projection, Func<IReadOnlyList<object?>, object?>? Project, int? AggregateColumn, IReadOnlyList<IncludeNode> Includes, bool IncludeDeleted, bool ReadOnly, IReadOnlyList<string> IgnoredFilters, EntityInfo Target)
        TranslateQuery(Expression expression, EntityInfo info)
    {
        if (model.StatementCache is not { } cache)
            return TranslateCold(expression, info);
        // A bare root (Query<T>().ToList()) has nothing to translate and a select list that is cheap to render: measured, the scan and the key cost
        // more than they save, so it keeps the path it always had.
        if (expression is ConstantExpression)
            return TranslateCold(expression, info);
        var simple = SimpleShape.TryScan(expression, info, out var shape);
        if (!simple || !TryPlanKey("q:", shape.Key, info, out var key))
        {
            cache.NoteUncacheable(); // a projection, an include, a group, a join, an aggregate, a restricted root or a comparer: translated as ever
            return TranslateCold(expression, info, tape: shape.Filters.Tape.ForTranslator);
        }

        var known = cache.TryGet(StatementPartition.Queries, key)?.Binding as QueryPlan;
        openedTrace?.NoteCache(known is not null); // card P1.F6.11
        if (known is { } plan)
        {
            var built = plan.Build(shape.Filters.Values, shape.Counts);
            if (cache.Verify)
            {
                var cold = TranslateCold(expression, info, tape: shape.Filters.Tape.ForTranslator);
                if (!plan.SameAs(built, cold.Query, cold.Terminal, cold.ReadOnly, cold.IncludeDeleted))
                    throw new StatementCacheMismatchException();
            }
            return (built, plan.Terminal, null, null, null, NoIncludes, plan.IncludeDeleted, plan.ReadOnly, NoIgnoredFilters, info);
        }

        var slots = new List<FindSlot>(shape.Filters.Values.Count);
        var tape = shape.Filters.Tape;
        var translated = TranslateCold(expression, info, slots, tape.ForTranslator); // a failure is never cached
        // Cached only when the translator read exactly the values the scan keyed, and nothing else, in the same order: otherwise the key may miss an input.
        if (!tape.Poisoned && !tape.Unscanned && !tape.Unread && Agree(slots, shape.Filters.Values)
            && translated.Projection is null && translated.Project is null && translated.AggregateColumn is null && ReferenceEquals(translated.Target, info)
            && translated.Includes.Count == 0 && translated.IgnoredFilters.Count == 0 && translated.Query.Join is null && translated.Query.Grouping is null
            && translated.Query.References is not { Count: > 0 })
        {
            var made = new QueryPlan(translated.Query, translated.Terminal, translated.ReadOnly, translated.IncludeDeleted, slots, shape.Paging, NewRenderSlot(cache));
            cache.Add(StatementPartition.Queries, key, new StatementCacheEntry(string.Empty, [], made));
            translated.Query = translated.Query with { Render = made.Render }; // this execution renders first, and its statement becomes the template
        }
        else
            cache.NoteUncacheable();
        return translated;
    }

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
            if (cache.Verify && !PredicateEquality.Same(built, QueryTranslator.TranslatePredicate(predicate, info, Dialect, [], model.FindEntity, shape.Tape.ForTranslator, null, this)))
                throw new StatementCacheMismatchException();
            render = plan.Render;
            return built;
        }
        var slots = new List<FindSlot>(shape.Values.Count);
        var tape = shape.Tape;
        var where = QueryTranslator.TranslatePredicate(predicate, info, Dialect, slots, model.FindEntity, tape.ForTranslator, joins, this);
        // Cached only when the translator read exactly the values the scan keyed, in the same order; otherwise the shape is translated each time, which is always right.
        // A predicate over reference paths is not cached: a plan keeps no joins (as for a filter, card P1.F18.2).
        if (joins.Count == 0 && !tape.Poisoned && !tape.Unscanned && !tape.Unread && Agree(slots, shape.Values))
        {
            render = NewRenderSlot(cache);
            cache.Add(StatementPartition.Queries, key, new StatementCacheEntry(string.Empty, [], new FindPlan(where, slots) { Render = render }));
        }
        else
            cache.NoteUncacheable();
        return where;
    }
}
