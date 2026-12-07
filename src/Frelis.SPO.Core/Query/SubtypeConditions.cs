using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// The model's side of a subtype condition (card P1.F18.25): which class it names, for the filter renderer and the in-memory evaluator alike,
/// so both refuse the same classes.
/// </summary>
/// <remarks>
/// The class must be a readable class of the model in the hierarchy of the class the filter is used for; anything else is the error
/// <c>OfType&lt;T&gt;()</c> gives (SPO1189), never an empty result that hides a mistake.
/// </remarks>
internal static class SubtypeConditions
{
    /// <summary>The class <paramref name="subtype"/> names in the hierarchy of <paramref name="info"/>, or SPO1189.</summary>
    public static EntityInfo TargetOf(EntityInfo info, Type subtype, Func<Type, EntityInfo?>? findEntity)
    {
        if (info.Levels is null || findEntity?.Invoke(subtype) is not { IsReadable: true, Levels: not null } target
            || !string.Equals(target.Identity, info.Identity, StringComparison.Ordinal))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.TypeNotInHierarchy, CoreMessages.QueryTypeNotInHierarchy(subtype.Name, info.Metadata.ClrName));
        return target;
    }

    /// <summary>Refuses a condition of a subtype condition that is no plain condition of the class's row: a nested subtype or children (SPO1013).</summary>
    public static void CheckInner(SpoFilterNode? node)
    {
        switch (node)
        {
            case SpoFilterSubtype nested:
                throw SpoQueryNotSupportedException.ForOperator(nested.Subtype.Name);
            case SpoFilterCollection collection:
                throw SpoQueryNotSupportedException.ForOperator(collection.Collection);
            case SpoFilterAnd a:
                CheckInner(a.Left);
                CheckInner(a.Right);
                break;
            case SpoFilterOr o:
                CheckInner(o.Left);
                CheckInner(o.Right);
                break;
            case SpoFilterNot n:
                CheckInner(n.Operand);
                break;
        }
    }

    /// <summary>Whether the predicate holds a subtype condition anywhere.</summary>
    public static bool Contains(SpoPredicate? predicate) => predicate switch
    {
        SpoSubtypePredicate => true,
        SpoAndPredicate a => Contains(a.Left) || Contains(a.Right),
        SpoOrPredicate o => Contains(o.Left) || Contains(o.Right),
        SpoNotPredicate n => Contains(n.Operand),
        SpoCollectionPredicate c => Contains(c.Condition),
        _ => false,
    };

    /// <summary>The class name of the first subtype condition in a predicate, for an error message.</summary>
    public static string? NameOf(SpoPredicate? predicate) => predicate switch
    {
        SpoSubtypePredicate s => s.Name,
        SpoAndPredicate a => NameOf(a.Left) ?? NameOf(a.Right),
        SpoOrPredicate o => NameOf(o.Left) ?? NameOf(o.Right),
        SpoNotPredicate n => NameOf(n.Operand),
        SpoCollectionPredicate c => NameOf(c.Condition),
        _ => null,
    };
}
