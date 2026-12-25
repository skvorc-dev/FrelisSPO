using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Sql;

/// <summary>
/// Which conditions can fail a statement: a calculation can leave its type or divide by zero. A condition that can fail may only be evaluated
/// for the rows every other condition lets through; its error would otherwise say something about a row the scope or a read filter hides.
/// </summary>
internal static class Calculations
{
    /// <summary>Whether evaluating the condition can fail for some row. A node this method does not know counts as one that can.</summary>
    public static bool CanFail(SpoPredicate? predicate) => predicate switch
    {
        null or SpoConstantPredicate or SpoComparisonPredicate or SpoColumnComparisonPredicate or SpoNullCheckPredicate or SpoStringMatchPredicate
            or SpoKeyInPredicate or SpoTypePredicate or SpoScopePredicate or SpoCompanyScopePredicate or SpoKeysetComparisonPredicate
            or SpoRowComparisonPredicate or SpoListHeaderPredicate => false,
        SpoAndPredicate a => CanFail(a.Left) || CanFail(a.Right),
        SpoOrPredicate o => CanFail(o.Left) || CanFail(o.Right),
        SpoNotPredicate n => CanFail(n.Operand),
        SpoExpressionComparisonPredicate c => CanFail(c.Left) || CanFail(c.Right),
        SpoExpressionNullCheckPredicate c => CanFail(c.Expression),
        SpoCollectionPredicate c => c.Kind is SpoCollectionKind.Sum or SpoCollectionKind.Registered || c.RegisteredAggregate is not null
            || CanFail(c.Condition) || CanFail(c.Where) || CanFail(c.Rows),
        SpoSubqueryPredicate s => CanFail(s.Where),
        SpoKeyedExistsPredicate e => CanFail(e.Where),
        _ => true,
    };

    private static bool CanFail(SpoValueExpression expression) => expression switch
    {
        SpoColumnValueExpression or SpoConstantValueExpression => false,
        SpoFunctionValueExpression f => CanFail(f.Operand),
        SpoArithmeticValueExpression { StorageType: SpoStorageType.String } text => CanFail(text.Left) || CanFail(text.Right), // joined text
        SpoCoalesceValueExpression c => CanFail(c.Left) || CanFail(c.Right),
        SpoConditionalValueExpression c => CanFail(c.Condition) || CanFail(c.WhenTrue) || CanFail(c.WhenFalse),
        SpoCollectionValueExpression { Binding: { } binding } => CanFail(binding),
        _ => true, // arithmetic, a negation, a registered function
    };
}
