using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// What one scan of a simple query found (card P1.F6b.3, D-118 (2)): the shape key, the filter values in the order the translator reads
/// them, and the <c>Skip</c> and <c>Take</c> counts. A simple query is one entity with <c>Where</c>, optional <c>OrderBy</c>, <c>Skip</c> and
/// <c>Take</c>, includes and reference paths, the soft-delete and read-only switches and a terminal. Supported projections and grouped selectors also participate.
/// </summary>
/// <remarks>
/// The scan mirrors <see cref="QueryTranslator"/> operator by operator, root first, and reads every value through the
/// <see cref="ValueTape"/> the translator reads from too (card P1.F6.5), so a plan made from one translation is only cached when the translator read
/// exactly the values the key was built from. Everything that decides the SQL or the checks is in the key: the filter structure, the null state
/// of every value, a folded boolean, the operator and column of every ordering, which of <c>Skip</c> and <c>Take</c> appear and in which order,
/// the terminal and the switches. The counts and the filter values are the only inputs that are not.
/// </remarks>
internal sealed class SimpleShape
{
    private readonly Func<Type, EntityInfo?> findEntity;
    private readonly ISqlDialect? dialect;
    private EntityInfo? lastInclude;
    private List<object?>? operands;
    private bool grouped;
    private bool selected;

    private SimpleShape(Func<Type, EntityInfo?> findEntity, ISqlDialect? dialect)
    {
        this.findEntity = findEntity;
        this.dialect = dialect;
        Filters = new FindShape(findEntity, dialect);
    }

    /// <summary>The filter scan: its key holds the whole shape, its values are the comparison and string-match values in reading order.</summary>
    public FindShape Filters { get; }

    /// <summary>The <c>Skip</c> and <c>Take</c> arguments in the order they appear.</summary>
    public List<int> Counts => counts ?? NoCounts;

    // Most queries page nothing: they share one empty list, which is never added to (counts are added through Count).
    private static readonly List<int> NoCounts = [];
    private List<int>? counts;

    /// <summary>The order of the paging operators: <c>S</c> for <c>Skip</c>, <c>T</c> for <c>Take</c>.</summary>
    public string Paging { get; private set; } = string.Empty;

    /// <summary>Scalar operands passed to the projection reader for this execution.</summary>
    public IReadOnlyList<object?> ProjectionOperands => operands ?? (IReadOnlyList<object?>)[];

    /// <summary>The whole shape as text.</summary>
    public string Key => Filters.Key;

    /// <summary>Scans a query expression; false when it is not a simple shape (the caller translates it as it always did).</summary>
    public static bool TryScan(Expression expression, EntityInfo info, Func<Type, EntityInfo?> findEntity, ISqlDialect? dialect, out SimpleShape shape)
    {
        shape = new SimpleShape(findEntity, dialect);
        var paged = false;
        // A query that ends at its root (ToList) has no call at the top.
        return shape.Walk(expression, info, ref paged);
    }

    private bool Walk(Expression e, EntityInfo info, ref bool paged)
    {
        switch (e)
        {
            case ConstantExpression { Value: ISpoQueryRoot { Restriction: null } }:
                return true; // a root with a restriction (Query(parent, collection)) carries a predicate of its own: not keyed
            case MethodCallExpression { Arguments.Count: > 0 } call:
                return Walk(call.Arguments[0], info, ref paged) && Apply(call, info, ref paged);
            default:
                return false;
        }
    }

    private bool Apply(MethodCallExpression call, EntityInfo info, ref bool paged)
    {
        var name = call.Method.Name;
        var declaring = call.Method.DeclaringType;
        if (declaring == typeof(SpoQueryableExtensions))
        {
            switch (name)
            {
                case nameof(SpoQueryableExtensions.Include) or nameof(SpoQueryableExtensions.ThenInclude):
                    return Include(call, info, name == nameof(SpoQueryableExtensions.ThenInclude));
                case nameof(SpoQueryableExtensions.Where) when !paged && !grouped && !selected && call.Arguments.Count == 2:
                    if (call.Arguments[1] is not ConstantExpression { Value: SpoFilter filter }
                        || FilterRenderer.Scan(filter, info, dialect, findEntity) is not { } parsed)
                        return false;
                    Filters.Mark("F" + parsed.Key.Length + ":" + parsed.Key);
                    Filters.Values.AddRange(parsed.Values);
                    return true;
                case nameof(SpoQueryableExtensions.IncludeDeleted) when call.Arguments.Count == 1 && info.HasSoftDelete:
                    Filters.Mark("ID;");
                    return true;
                case nameof(SpoQueryableExtensions.OnlyDeleted) when call.Arguments.Count == 1 && info.HasSoftDelete:
                    Filters.Mark("OD;");
                    return true;
                case nameof(SpoQueryableExtensions.ReadOnly) when call.Arguments.Count == 1:
                    Filters.Mark("RO;");
                    return true;
                default:
                    return false; // IgnoreFilter and other operators keep their ordinary translation.
            }
        }
        if (declaring != typeof(Queryable))
            return false;
        switch (name)
        {
            case nameof(Queryable.GroupBy) when !paged && !grouped && !selected && call.Arguments.Count == 2:
                grouped = true;
                return Selector(call, info, "G", allowOperands: false);
            case nameof(Queryable.Select) when !selected && call.Arguments.Count == 2:
                selected = true;
                return Selector(call, info, "P", allowOperands: !grouped);
            case nameof(Queryable.Where) when !paged && call.Arguments.Count == 2:
                return grouped ? GroupPredicate(call, info) : !selected && Lambda(call, info, "W");
            case nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending) or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending)
                when !paged && call.Arguments.Count == 2:
                return grouped ? Selector(call, info, name, allowOperands: false) : !selected && Ordering(call, info, name);
            case nameof(Queryable.Skip) when call.Arguments.Count == 2 && !Paging.Contains('T'):
                // Skip and Take both end the shaping operators; a Where or OrderBy after either is refused by the translator.
                return Count(call, 'S') && MarkPaged(ref paged);
            case nameof(Queryable.Take) when call.Arguments.Count == 2:
                return Count(call, 'T') && MarkPaged(ref paged);
            case nameof(Queryable.First) or nameof(Queryable.FirstOrDefault) or nameof(Queryable.Single) or nameof(Queryable.SingleOrDefault)
                or nameof(Queryable.Count) or nameof(Queryable.LongCount) or nameof(Queryable.Any):
                return Terminal(call, info, name, paged);
            default:
                return false; // Explicit joins and unsupported operators keep their ordinary translation.
        }
    }

    private bool MarkPaged(ref bool paged)
    {
        paged = true;
        return true;
    }

    private bool Lambda(MethodCallExpression call, EntityInfo info, string marker)
    {
        if ((call.Arguments[1] as UnaryExpression)?.Operand is not LambdaExpression { Parameters.Count: 1 } lambda)
            return false;
        Filters.Mark(marker + "(");
        if (!Filters.ScanLambda(lambda, info))
            return false;
        Filters.Mark(")");
        return true;
    }

    private bool Ordering(MethodCallExpression call, EntityInfo info, string name)
    {
        if ((call.Arguments[1] as UnaryExpression)?.Operand is not LambdaExpression { Parameters.Count: 1 } lambda)
            return false;
        if (Filters.ColumnOf(lambda.Body, lambda.Parameters[0], info) is not { } column)
            return false;
        // An unorderable reference column is refused by the cold translation before it reads any later operand.
        if (column.RootIndex is null && !QueryTranslator.Orderable(dialect, column.Schema))
            return false;
        Filters.Mark("O" + name + ":" + column.Key + ";");
        return true;
    }

    private bool Selector(MethodCallExpression call, EntityInfo info, string marker, bool allowOperands)
    {
        if ((call.Arguments[1] as UnaryExpression)?.Operand is not LambdaExpression selector)
            return false;
        Filters.Mark(marker + ":");
        return PlanSelectorShape.Scan(selector, info, Filters, allowOperands ? operands ??= [] : null, grouped);
    }

    private bool GroupPredicate(MethodCallExpression call, EntityInfo info)
    {
        if ((call.Arguments[1] as UnaryExpression)?.Operand is not LambdaExpression selector)
            return false;
        Filters.Mark("H:");
        return PlanSelectorShape.Scan(selector, info, Filters, Filters.Values, grouped: true, predicate: true);
    }

    private bool Include(MethodCallExpression call, EntityInfo info, bool thenInclude)
    {
        var owner = thenInclude ? lastInclude : info;
        if (owner is null || call.Arguments.Count != 2
            || (call.Arguments[1] as UnaryExpression)?.Operand is not LambdaExpression { Parameters.Count: 1 } selector
            || selector.Body is not MemberExpression { Member: System.Reflection.PropertyInfo property, Expression: var receiver }
            || receiver != selector.Parameters[0]
            || owner.Metadata.Associations.FirstOrDefault(a => a.Name == property.Name) is not { } association
            || findEntity(association.TargetClrType) is not { } target)
            return false;
        Filters.Mark((thenInclude ? "TI:" : "I:") + owner.Metadata.Id.Value + ":" + association.Name + ":" + target.Metadata.Id.Value + ";");
        lastInclude = target;
        return true;
    }

    private bool Count(MethodCallExpression call, char kind)
    {
        // Skip and Take take an int that does not use the entity; its value is a parameter of the plan.
        if (call.Arguments[1].Type != typeof(int) || !Filters.Tape.TryScan(call.Arguments[1], out var read) || read is not int count)
            return false;
        (counts ??= []).Add(count);
        Paging += kind;
        Filters.Mark(kind + ";");
        return true;
    }

    private bool Terminal(MethodCallExpression call, EntityInfo info, string name, bool paged)
    {
        if (call.Arguments.Count == 2)
        {
            // A predicate is a Where; after Skip or Take the translator refuses it.
            if (paged || (grouped ? !GroupPredicate(call, info) : selected || !Lambda(call, info, "W")))
                return false;
        }
        else if (call.Arguments.Count != 1)
        {
            return false;
        }
        Filters.Mark("t:" + name + ";");
        return true;
    }
}
