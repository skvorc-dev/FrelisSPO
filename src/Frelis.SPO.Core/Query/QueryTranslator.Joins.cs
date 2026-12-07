using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Query;

// Explicit joins (associations.md; card P1.F18.29): Join (INNER JOIN), LeftJoin and the GroupJoin + SelectMany(DefaultIfEmpty) pair the query
// syntax writes (LEFT JOIN), one after another over a pair of sides (new { a, b }), and a result selector or Select of columns at the end.
// Every side is a plain filtered query of this ObjectSpace; the row scope later scopes each one as a query of its class (RowScope.Query).
internal sealed partial class QueryTranslator
{
    private JoinPlan? join;

    // One side of a join chain: the translator that read its query and resolves its columns, its alias, whether a left join may leave it empty,
    // and the parameter that stands for it in the rewritten key and result selectors.
    private sealed record JoinSide(QueryTranslator Translator, string Alias, bool Nullable, ParameterExpression Parameter);

    // What an element of the chain is: one side, or a pair (an anonymous type) whose members are sides or pairs.
    private abstract record JoinShape;

    private sealed record SideShape(int Index) : JoinShape;

    private sealed record PairShape(IReadOnlyDictionary<string, JoinShape> Members) : JoinShape;

    // A GroupJoin waiting for its SelectMany(g => g.DefaultIfEmpty()): the element's member that holds the outer shape, and the group's member.
    private sealed record GroupJoinStep(JoinShape Outer, string OuterMember, string GroupMember, int Side);

    private sealed class JoinPlan
    {
        public List<JoinSide> Sides { get; } = [];

        public List<SpoJoin> Joins { get; } = [];

        // The element while the chain goes on: a pair of sides, which only another join or a Select may follow.
        public JoinShape? Pending { get; set; }

        public GroupJoinStep? Group { get; set; }

        public Projection? Projection { get; set; }

        public IReadOnlyList<string>[] Columns { get; set; } = [];
    }

    private void ApplyAfterJoin(MethodCallExpression call)
    {
        var plan = join!; // Safe: only called with a join.
        var name = call.Method.Name;
        if (call.Method.DeclaringType != typeof(Queryable) || plan.Projection is not null)
            throw SpoQueryNotSupportedException.ForOperator(name);
        if (plan.Group is { } group)
        {
            if (name != nameof(Queryable.SelectMany) || call.Arguments.Count != 3)
                throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.GroupJoin));
            CompleteGroupJoin(call, group);
            return;
        }
        switch (name)
        {
            case nameof(Queryable.Join) or nameof(Queryable.LeftJoin) or nameof(Queryable.GroupJoin):
                JoinStep(call);
                return;
            case nameof(Queryable.Select) when call.Arguments.Count == 2 && plan.Pending is { } pending:
                var selector = Selector(call, 1, 1);
                Finish(selector.Body, selector.Parameters, [pending]);
                return;
            default:
                throw SpoQueryNotSupportedException.ForOperator(name);
        }
    }

    private void JoinStep(MethodCallExpression call)
    {
        var name = call.Method.Name;
        // Only the overloads without a comparer; never a client-side join over objects in memory.
        if (call.Arguments.Count != 5 || infoFor is null)
            throw SpoQueryNotSupportedException.ForOperator(name);
        var outerKey = Selector(call, 2, 1);
        var innerKey = Selector(call, 3, 1);
        JoinShape current;
        if (join is null)
        {
            // The outer side is a plain filtered query: what it shapes, orders or pages would apply before the join. An Include (the result is
            // what the selector reads, so there is nothing to load into) and a Distinct on entities (keys are unique) change no row and stay allowed.
            if (projection is not null || ordering.Count > 0 || paged || terminal != QueryTerminal.List || group is not null
                || distinct || references.Count > 0)
                throw SpoQueryNotSupportedException.ForOperator(name);
            // A join has several sides and one set of ignored filters: refused, so a filter is never left out of a side by accident (card P1.F10.7b).
            if (ignoredFilters is { Count: > 0 })
                throw SpoQueryNotSupportedException.ForOperator(nameof(SpoQueryableExtensions.IgnoreFilter));
            join = new JoinPlan();
            join.Sides.Add(new JoinSide(this, OuterAlias, false, Expression.Parameter(outerKey.Parameters[0].Type, OuterAlias)));
            current = new SideShape(0);
        }
        else
        {
            current = join.Pending ?? throw SpoQueryNotSupportedException.ForOperator(name);
            join.Pending = null;
        }
        var inner = JoinedSide(call.Arguments[1], name);
        var left = name is nameof(Queryable.LeftJoin) or nameof(Queryable.GroupJoin);
        var side = AddSide(inner, innerKey, outerKey, current, left, name);
        if (name == nameof(Queryable.GroupJoin))
        {
            // (o, g) => new { o, g }, as the query syntax writes it; the group is only ever flattened by SelectMany(DefaultIfEmpty) next.
            var pair = Selector(call, 4, 2);
            if (pair.Body is not NewExpression { Members: { Count: 2 } members, Arguments: var arguments }
                || arguments[0] != pair.Parameters[0] || arguments[1] != pair.Parameters[1])
                throw SpoQueryNotSupportedException.ForOperator(name);
            join.Group = new GroupJoinStep(current, members[0].Name, members[1].Name, side);
            return;
        }
        var result = Selector(call, 4, 2);
        Complete(result, [current, new SideShape(side)]);
    }

    // SelectMany(x => x.g.DefaultIfEmpty(), (x, i) => …) after GroupJoin: the left join's result selector, with x.o standing for the outer shape.
    private void CompleteGroupJoin(MethodCallExpression call, GroupJoinStep step)
    {
        var collection = Selector(call, 1, 1);
        if (collection.Body is not MethodCallExpression { Method.Name: nameof(Enumerable.DefaultIfEmpty), Arguments: [MemberExpression { Member.Name: var member, Expression: var holder }] } flatten
            || flatten.Method.DeclaringType != typeof(Enumerable) || holder != collection.Parameters[0] || member != step.GroupMember)
            throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.GroupJoin));
        var plan = join!; // Safe: only called with a join.
        plan.Group = null;
        var result = Selector(call, 2, 2);
        Complete(result, [new PairShape(new Dictionary<string, JoinShape>(StringComparer.Ordinal) { [step.OuterMember] = step.Outer }), new SideShape(step.Side)]);
    }

    // The inner query of a join: a plain filtered query of this ObjectSpace, translated by its own translator.
    private QueryTranslator JoinedSide(Expression source, string name)
    {
        if (Root(source) is not ConstantExpression { Value: ISpoQueryRoot root } || !ReferenceEquals(root.Space, space))
            throw SpoQueryNotSupportedException.ForOperator(name); // never a client-side join over objects in memory
        var innerInfo = infoFor!(root.EntityType); // Safe: JoinStep checked infoFor.
        ObjectSpace.SpoObjectSpace.RefuseNonPersistentStatement(innerInfo);
        var inner = new QueryTranslator(innerInfo, dialect, infoFor, space, findEntity) { collations = collations };
        inner.Visit(source);
        if (inner.projection is not null || inner.ordering.Count > 0 || inner.paged || inner.terminal != QueryTerminal.List || inner.join is not null
            || inner.group is not null || inner.distinct || inner.references.Count > 0)
            throw SpoQueryNotSupportedException.ForOperator(name);
        if (inner.ignoredFilters is { Count: > 0 })
            throw SpoQueryNotSupportedException.ForOperator(nameof(SpoQueryableExtensions.IgnoreFilter));
        return inner;
    }

    // Adds the inner side and its join on one column of each side; returns the new side's index.
    private int AddSide(QueryTranslator inner, LambdaExpression innerKey, LambdaExpression outerKey, JoinShape current, bool left, string name)
    {
        var plan = join!; // Safe: only called with a join.
        var outerBody = Rewrite(outerKey.Body, outerKey.Parameters, [current]);
        var outerSide = SideOf(outerBody) ?? throw SpoQueryNotSupportedException.ForOperator(name);
        var outer = plan.Sides[outerSide];
        var outerColumn = outer.Translator.Column(outerBody, outer.Parameter);
        var innerColumn = inner.Column(innerKey.Body, innerKey.Parameters[0]);
        if (outerColumn is null || innerColumn is null || outerColumn.Index < 0 || innerColumn.Index < 0)
            throw SpoQueryNotSupportedException.ForOperator(name);
        var leftColumn = outer.Translator.info.Table.Columns[outerColumn.Index];
        var rightColumn = inner.info.Table.Columns[innerColumn.Index]; // an OfType<T>() inside the inner query narrows it
        // Equal in SQL only when both sides store the same CLR type the same way, and the keys are read as they are, without a numeric conversion.
        if (!outer.Translator.IsComparable(leftColumn) || !inner.IsComparable(rightColumn) || outerColumn.Property!.ClrType != innerColumn.Property!.ClrType
            || !KeyReadAsStored(outerBody, outerColumn) || !KeyReadAsStored(innerKey.Body, innerColumn)
            || leftColumn.StorageType != rightColumn.StorageType || leftColumn.EnumFormat != rightColumn.EnumFormat || leftColumn.GuidFormat != rightColumn.GuidFormat
            || leftColumn.DateTimeFormat != rightColumn.DateTimeFormat || leftColumn.DateTimeOffsetFormat != rightColumn.DateTimeOffsetFormat
            || leftColumn.DecimalFormat != rightColumn.DecimalFormat || leftColumn.Scale != rightColumn.Scale)
            throw SpoQueryNotSupportedException.ForOperator(name);
        var built = inner.Build();
        // A condition over children correlates to its table's alias, which a joined side renames.
        if (CollectionConditions.Contains(built.Where))
            throw SpoQueryNotSupportedException.ForOperator(name);
        var index = plan.Sides.Count;
        var alias = "j" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        plan.Sides.Add(new JoinSide(inner, alias, left, Expression.Parameter(innerKey.Parameters[0].Type, alias)));
        plan.Joins.Add(new SpoJoin(built with { Alias = alias }, leftColumn.Name, rightColumn.Name)
        {
            Left = left,
            OuterAlias = outerSide == 0 ? null : outer.Alias,
        });
        return index;
    }

    // A result selector: a new pair of sides goes on to the next join or Select; anything else is the result, read from the sides' columns.
    private void Complete(LambdaExpression result, JoinShape[] shapes)
    {
        if (Pair(result.Body, result.Parameters, shapes) is { } pair)
        {
            join!.Pending = pair; // Safe: only called with a join.
            return;
        }
        Finish(result.Body, result.Parameters, shapes);
    }

    private void Finish(Expression body, IReadOnlyList<ParameterExpression> parameters, JoinShape[] shapes)
    {
        var plan = join!; // Safe: only called with a join.
        var rewritten = Rewrite(body, parameters, shapes);
        plan.Projection = Projection.ParseJoin(rewritten, [.. plan.Sides.Select(static s => (s.Parameter, s.Translator.info, s.Nullable))], out var columns);
        plan.Columns = columns;
    }

    // new { a, b } (also nested, new { t, c }): every member a side or a pair; null for anything else.
    private static PairShape? Pair(Expression body, IReadOnlyList<ParameterExpression> parameters, JoinShape[] shapes)
    {
        if (body is not NewExpression { Members: { } members, Constructor: not null } created || members.Count != created.Arguments.Count || members.Count == 0)
            return null;
        var map = new Dictionary<string, JoinShape>(StringComparer.Ordinal);
        for (var i = 0; i < members.Count; i++)
        {
            if (ShapeOf(created.Arguments[i], parameters, shapes) is not { } shape)
                return null;
            map[members[i].Name] = shape;
        }
        return new PairShape(map);
    }

    private static JoinShape? ShapeOf(Expression e, IReadOnlyList<ParameterExpression> parameters, JoinShape[] shapes) => e switch
    {
        ParameterExpression p when IndexOf(parameters, p) is var i and >= 0 => shapes[i],
        MemberExpression { Expression: { } holder, Member.Name: var name }
            when ShapeOf(holder, parameters, shapes) is PairShape pair && pair.Members.TryGetValue(name, out var member) => member,
        _ => null,
    };

    private static int IndexOf(IReadOnlyList<ParameterExpression> parameters, ParameterExpression p)
    {
        for (var i = 0; i < parameters.Count; i++)
            if (parameters[i] == p)
                return i;
        return -1;
    }

    // Every reference to a side (a parameter, or a member chain through pairs) becomes that side's parameter; what is left of a pair stays,
    // and the projection or key refuses it (SPO1013).
    private Expression Rewrite(Expression body, IReadOnlyList<ParameterExpression> parameters, JoinShape[] shapes) =>
        new SideRewriter(join!.Sides, parameters, shapes).Visit(body)!; // Safe: only called with a join, and a visitor maps a node to a node.

    private sealed class SideRewriter(List<JoinSide> sides, IReadOnlyList<ParameterExpression> parameters, JoinShape[] shapes) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) =>
            node is ParameterExpression or MemberExpression && ShapeOf(node, parameters, shapes) is SideShape side ? sides[side.Index].Parameter : base.Visit(node);
    }

    // The one side a rewritten key reads; null when it reads none or several.
    private int? SideOf(Expression body)
    {
        var finder = new SideFinder(join!.Sides); // Safe: only called with a join.
        finder.Visit(body);
        return finder.Found.Count == 1 ? finder.Found[0] : null;
    }

    private sealed class SideFinder(List<JoinSide> sides) : ExpressionVisitor
    {
        public List<int> Found { get; } = [];

        protected override Expression VisitParameter(ParameterExpression node)
        {
            var index = sides.FindIndex(s => s.Parameter == node);
            if (index >= 0 && !Found.Contains(index))
                Found.Add(index);
            return node;
        }
    }

    // The joined query: the outer side's columns, then each joined side's, under its own alias.
    private SpoQuery BuildJoined(SpoQuery query)
    {
        var plan = join!; // Safe: only called with a join.
        if (plan.Projection is null)
            throw SpoQueryNotSupportedException.ForOperator(plan.Group is not null ? nameof(Queryable.GroupJoin) : nameof(Queryable.Join)); // a pair of entities or a group is never the result
        var joins = plan.Joins.Select((j, i) => j with { Inner = j.Inner with { Columns = plan.Columns[i + 1] } }).ToList();
        return query with
        {
            Alias = OuterAlias,
            Columns = plan.Columns[0],
            Join = joins[0],
            MoreJoins = joins.Count > 1 ? joins.Skip(1).ToList() : null,
        };
    }
}
