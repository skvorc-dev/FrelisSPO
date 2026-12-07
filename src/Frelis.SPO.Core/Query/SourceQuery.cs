using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// A LINQ query over a non-persistent class with a source (card P1.F5b.11): conditions become one <see cref="SpoFilter"/>, orders become sort
/// keys, and <c>Skip</c> and <c>Take</c> the page. Everything else is SPO1013: what a source cannot be asked for is never done in memory.
/// </summary>
internal sealed record SourceQuery(SpoFilter? Filter, IReadOnlyList<SpoSourceSort> Sort, int? Skip, int? Take, QueryTerminal Terminal)
{
    public static SourceQuery Read(Expression expression, EntityInfo info, bool scalar)
    {
        var terminal = QueryTerminal.List;
        LambdaExpression? terminalCondition = null;
        if (scalar)
        {
            if (expression is not MethodCallExpression call || call.Method.DeclaringType != typeof(Queryable) || call.Arguments.Count is < 1 or > 2)
                throw SpoQueryNotSupportedException.ForOperator((expression as MethodCallExpression)?.Method.Name ?? expression.NodeType.ToString());
            terminal = call.Method.Name switch
            {
                nameof(Queryable.First) => QueryTerminal.First,
                nameof(Queryable.FirstOrDefault) => QueryTerminal.FirstOrDefault,
                nameof(Queryable.Single) => QueryTerminal.Single,
                nameof(Queryable.SingleOrDefault) => QueryTerminal.SingleOrDefault,
                nameof(Queryable.Count) => QueryTerminal.Count,
                nameof(Queryable.LongCount) => QueryTerminal.LongCount,
                nameof(Queryable.Any) => QueryTerminal.Any,
                _ => throw SpoQueryNotSupportedException.ForOperator(call.Method.Name),
            };
            if (call.Arguments.Count == 2)
                terminalCondition = Lambda(call.Arguments[1]) ?? throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            expression = call.Arguments[0];
        }

        var operators = new List<MethodCallExpression>();
        while (expression is MethodCallExpression step)
        {
            operators.Add(step);
            expression = step.Arguments[0];
        }

        SpoFilter? filter = null;
        var sort = new List<SpoSourceSort>();
        int? skip = null, take = null;
        for (var i = operators.Count - 1; i >= 0; i--)
        {
            var call = operators[i];
            var name = call.Method.Name;
            var paged = skip is not null || take is not null;
            if (call.Method.DeclaringType == typeof(SpoQueryableExtensions) && name == nameof(Queryable.Where) && call.Arguments[1] is ConstantExpression { Value: SpoFilter given })
            {
                filter = paged ? throw SpoQueryNotSupportedException.ForOperator(name) : And(filter, given);
                continue;
            }
            if (call.Method.DeclaringType != typeof(Queryable) || call.Arguments.Count != 2)
                throw SpoQueryNotSupportedException.ForOperator(name);
            switch (name)
            {
                case nameof(Queryable.Where) when !paged && Lambda(call.Arguments[1]) is { Parameters.Count: 1 } condition:
                    filter = And(filter, FilterBuilder.Build(condition));
                    break;
                case nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending) when !paged:
                    sort.Clear();
                    sort.Add(Key(call, info, name == nameof(Queryable.OrderByDescending)));
                    break;
                case nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending) when !paged:
                    sort.Add(Key(call, info, name == nameof(Queryable.ThenByDescending)));
                    break;
                case nameof(Queryable.Skip) when skip is null && take is null && Number(call.Arguments[1]) is { } skipped:
                    skip = Math.Max(0, skipped);
                    break;
                case nameof(Queryable.Take) when take is null && Number(call.Arguments[1]) is { } taken:
                    take = Math.Max(0, taken);
                    break;
                default:
                    throw SpoQueryNotSupportedException.ForOperator(name);
            }
        }

        if (terminalCondition is not null)
            filter = skip is null && take is null ? And(filter, FilterBuilder.Build(terminalCondition)) : throw SpoQueryNotSupportedException.ForOperator(terminal.ToString());
        // A count of a page would have to be taken from the objects of the page: not asked of a source.
        if (terminal is QueryTerminal.Count or QueryTerminal.LongCount or QueryTerminal.Any && (skip is not null || take is not null))
            throw SpoQueryNotSupportedException.ForOperator(terminal.ToString());
        return new SourceQuery(filter, sort, skip, take, terminal);
    }

    private static SpoFilter And(SpoFilter? left, SpoFilter right) => left is null ? right : left.And(right);

    private static LambdaExpression? Lambda(Expression argument) =>
        argument is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression quoted } ? quoted : argument as LambdaExpression;

    private static int? Number(Expression argument) => argument is ConstantExpression { Value: int number } ? number : null;

    // A sort key is one stored property of the class, read straight from the item.
    private static SpoSourceSort Key(MethodCallExpression call, EntityInfo info, bool descending)
    {
        if (Lambda(call.Arguments[1]) is { Parameters.Count: 1 } selector)
        {
            var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : selector.Body;
            if (body is MemberExpression { Expression: { } owner } member && owner == selector.Parameters[0]
                && info.FindColumn(member.Member.Name) is var column and >= 0)
                return new SpoSourceSort(info.PropertyAt(column), descending);
        }
        throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
    }
}
