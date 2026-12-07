using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// Builds the unscoped <see cref="SpoCollectionPredicate"/> of a condition over a collection (card P1.F18.11, D-165), for the LINQ translator
/// and the filter renderer alike, so both ask the same questions of the model.
/// </summary>
/// <remarks>
/// The child must be a plain class: a class of a hierarchy reads from several tables, and its rows cannot be probed here yet (SPO1013 naming
/// the collection). Soft-deleted children are never counted, as a collection load hides them. The row scope scopes the node.
/// </remarks>
internal static class CollectionConditions
{
    /// <summary>The deepest nesting of collection conditions: <c>Any</c> inside <c>Any</c>; one more is SPO1013.</summary>
    public const int MaxDepth = 2;

    /// <summary>The collection <paramref name="name"/> of <paramref name="owner"/> as an association, or null when it is no collection.</summary>
    public static AssociationMetadata? CollectionOf(EntityInfo owner, string name) =>
        owner.Metadata.Associations.FirstOrDefault(a => a.Kind == AssociationKind.Collection && a.Name == name);

    /// <summary>The child class of <paramref name="collection"/>, or SPO1013.</summary>
    public static EntityInfo ChildOf(AssociationMetadata collection, Func<Type, EntityInfo?>? find)
    {
        var child = find?.Invoke(collection.TargetClrType);
        if (child is null || child.Levels is not null || child.Table.ReadAs is not null || child.Table.Shape is not null || child.Table.TypeFilter is not null)
            throw SpoQueryNotSupportedException.ForOperator(collection.Name);
        return child;
    }

    /// <summary>The node for <paramref name="collection"/>; <paramref name="condition"/> is the inner condition over the child's columns, or null.</summary>
    public static SpoCollectionPredicate Create(EntityInfo owner, AssociationMetadata collection, EntityInfo child, SpoCollectionKind kind, SpoPredicate? condition,
        SpoComparisonOperator countOperator = SpoComparisonOperator.Equal, int countValue = 0)
    {
        string? childColumn = null;
        if (collection.ForeignKeyFieldNumbers.Count != 0)
        {
            var reference = child.Metadata.Properties.FirstOrDefault(p => p.Number == collection.ForeignKeyFieldNumbers[0]);
            var at = reference is null ? -1 : child.FindColumn(reference.ClrName);
            if (at < 0)
                throw SpoQueryNotSupportedException.ForOperator(collection.Name);
            childColumn = child.Table.Columns[at].Name;
        }
        // A soft-deleted child is no child, as in a collection load; the owner's IncludeDeleted() never reaches it.
        SpoPredicate? rows = child.HasSoftDelete
            ? child.DeletedRows(false)
            : null;
        return new SpoCollectionPredicate(kind, collection.Name, child.Table, childColumn, owner.Table.PrimaryKey[0], owner.Metadata.ClrName, condition, rows)
        {
            CountOperator = countOperator,
            CountValue = countValue,
        };
    }

    /// <summary>Whether the predicate holds a collection condition anywhere.</summary>
    public static bool Contains(SpoPredicate? predicate) => predicate switch
    {
        SpoCollectionPredicate => true,
        SpoAndPredicate a => Contains(a.Left) || Contains(a.Right),
        SpoOrPredicate o => Contains(o.Left) || Contains(o.Right),
        SpoNotPredicate n => Contains(n.Operand),
        _ => false,
    };
}
