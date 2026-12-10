using System.Linq.Expressions;
using System.Reflection;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;

using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// Resolves a field read through references (<c>x.Customer.Country.Name</c>, card P1.F18.2) to the column of the target and the LEFT JOIN
/// of each reference on the way, shared by the LINQ translator and the filter renderer.
/// </summary>
/// <remarks>
/// Up to <see cref="MaxDepth"/> references; each reference must be a stored reference whose target has metadata. A path is joined once per query: the joins are collected in a list the caller owns. Every refusal is SPO1013 naming
/// the member only. The column is named with the path (<c>Customer.Country.Name</c>) and is always nullable.
/// </remarks>
internal static class ReferencePaths
{
    /// <summary>The deepest path: three references, then the member; one more is SPO1013.</summary>
    public const int MaxDepth = 3;

    /// <summary>The column <paramref name="member"/> of the object reached over <paramref name="references"/> from <paramref name="info"/>.</summary>
    public static (SchemaColumn Column, PropertyMetadata? Property) Resolve(EntityInfo info, IReadOnlyList<string> references, string member,
        Func<Type, EntityInfo?>? findEntity, List<SpoReferenceJoin> joins)
    {
        if (references.Count == 0 || references.Count > MaxDepth || findEntity is null)
            throw SpoQueryNotSupportedException.ForOperator(member);
        var current = info;
        string? path = null;
        foreach (var name in references)
        {
            var index = current.FindColumn(name);
            var target = index >= 0 && current.PropertyAt(index)?.ReferencedType is { } type ? findEntity(type) : null;
            var parent = path;
            path = parent is null ? name : parent + "." + name;
            if (target is null)
            {
                var collection = CollectionConditions.CollectionOf(current, name);
                if (collection is not { ForeignKeyFieldNumbers.Count: 1 })
                    throw SpoQueryNotSupportedException.ForOperator(member);
                target = CollectionConditions.ChildOf(collection, findEntity);
                var number = collection.ForeignKeyFieldNumbers[0];
                var foreign = target.FindColumnByNumber(number);
                if (foreign < 0 || !target.Metadata.Associations.Any(a => a.Kind == AssociationKind.Reference && a.IsUnique
                    && a.AssociationName == collection.AssociationName && a.ForeignKeyFieldNumbers.Contains(number)))
                    throw SpoQueryNotSupportedException.ForOperator(member);
                SpoPredicate? live = target.HasSoftDelete
                    ? new SpoComparisonPredicate(target.Table.Columns[target.IsDeletedColumn].Name, SpoComparisonOperator.Equal, false)
                    : null;
                if (!joins.Exists(j => j.Path == path))
                    joins.Add(new(path, parent, current.Table.PrimaryKey[0], target.Table, target.Table.Columns[foreign].Name, live));
            }
            else
            {
                if (target.Levels is null && (target.Table.Shape is not null || target.Table.ReadAs is not null))
                    throw SpoQueryNotSupportedException.ForOperator(member);
                if (!joins.Exists(j => j.Path == path))
                    joins.Add(new SpoReferenceJoin(path, parent, current.Table.Columns[index].Name, target.Table, target.Table.PrimaryKey[0])
                    {
                        HierarchyTarget = target.Levels is null ? null : target.Table,
                    });
            }
            current = target;
        }
        var at = current.FindColumn(member);
        if (at < 0)
            throw SpoQueryNotSupportedException.ForOperator(member);
        if (current.IsProtectedColumn(at))
            throw SpoQueryNotSupportedException.ForProtected(path + "." + member);
        var column = current.Table.Columns[at];
        return (ParameterField.Copy(column with { Name = path + "." + column.Name, IsNullable = true }, column), current.PropertyAt(at));
    }

    // A text sort uses a marker to represent the inverse hop without enumerating the collection.
    internal static readonly MethodInfo InverseHop = typeof(ReferencePaths).GetMethod(nameof(InverseTarget), BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException(nameof(InverseTarget));

    private static T InverseTarget<T>(IEnumerable<T> collection) where T : class =>
        throw SpoQueryNotSupportedException.ForOperator(nameof(InverseTarget));

    /// <summary>
    /// Splits <c>x.A.B.Member</c> into its references (<c>A</c>, <c>B</c>) and the member; <c>x.A.B.Id</c> into <c>A</c> and the member
    /// <c>B</c>, the column that holds B's key. False when <paramref name="e"/> is no member read through at least one reference of <paramref name="x"/>.
    /// </summary>
    public static bool TrySplit(Expression e, ParameterExpression x, out List<string> references, out string member)
    {
        references = [];
        member = "";
        while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } u)
            e = u.Operand;
        if (e is MemberExpression { Member.Name: "Value", Expression: { } inner } && Nullable.GetUnderlyingType(inner.Type) is not null)
            e = inner;
        if (e is not MemberExpression { Member: var last, Expression: { } owner })
            return false;
        var reached = false;
        var lastHopIsInverse = false;
        for (var at = owner; ;)
        {
            var inverse = at is MethodCallExpression call && call.Method.IsGenericMethod && call.Method.GetGenericMethodDefinition() == InverseHop;
            if (inverse)
                at = ((MethodCallExpression)at).Arguments[0];
            if (at is not MemberExpression { Member: var reference, Expression: { } next } step
                || (!inverse && !typeof(Abstractions.Entities.SPOLiteObject).IsAssignableFrom(step.Type)))
                break;
            if (references.Count == 0)
                lastHopIsInverse = inverse;
            references.Insert(0, reference.Name);
            if (QueryTranslator.OwnerOf(next, reference.Name, x) == x)
            {
                reached = true;
                break;
            }
            at = next;
        }
        if (!reached)
            return false;
        member = last.Name;
        if (member == "Id" && !lastHopIsInverse)
        {
            member = references[^1];
            references.RemoveAt(references.Count - 1);
        }
        return references.Count > 0;
    }
}
