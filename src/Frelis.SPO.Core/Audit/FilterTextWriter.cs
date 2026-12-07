using System.Text;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Formats a <see cref="SpoPredicate"/> into sanitized filter text where every literal/parameter value is replaced
/// with <c>?</c> so filter text never leaks user input or data values (D-92, D-32, card P1.F15.8).
/// </summary>
internal static class FilterTextWriter
{
    internal const int MaxFilterLength = 2000;

    /// <summary>Formats <paramref name="accessKind"/> and <paramref name="predicate"/> with <c>?</c> for every value.</summary>
    internal static string Format(string accessKind, SpoPredicate? predicate)
    {
        var sb = new StringBuilder(128);
        sb.Append(accessKind);
        if (predicate is not null)
        {
            sb.Append(": ");
            WritePredicate(sb, predicate);
        }
        return sb.Length <= MaxFilterLength ? sb.ToString() : sb.ToString(0, MaxFilterLength);
    }

    private static void WritePredicate(StringBuilder sb, SpoPredicate predicate)
    {
        if (sb.Length >= MaxFilterLength)
            return;

        switch (predicate)
        {
            case SpoComparisonPredicate cmp:
                sb.Append(cmp.Column);
                sb.Append(' ');
                sb.Append(OpText(cmp.Operator));
                sb.Append(" ?");
                break;

            case SpoColumnComparisonPredicate colCmp:
                sb.Append(colCmp.Column);
                sb.Append(' ');
                sb.Append(OpText(colCmp.Operator));
                sb.Append(' ');
                sb.Append(colCmp.OtherColumn);
                break;

            case SpoNullCheckPredicate nullCheck:
                sb.Append(nullCheck.Column);
                sb.Append(nullCheck.IsNull ? " IS NULL" : " IS NOT NULL");
                break;

            case SpoStringMatchPredicate str:
                sb.Append(str.Column);
                sb.Append(' ');
                sb.Append(str.Kind switch
                {
                    SpoStringMatchKind.Contains => "CONTAINS",
                    SpoStringMatchKind.StartsWith => "STARTS WITH",
                    SpoStringMatchKind.EndsWith => "ENDS WITH",
                    _ => "MATCHES",
                });
                sb.Append(" ?");
                break;

            case SpoKeyInPredicate keyIn:
                sb.Append(string.Join(',', keyIn.Columns));
                sb.Append(" IN (?)");
                break;

            case SpoAndPredicate and:
                sb.Append('(');
                WritePredicate(sb, and.Left);
                sb.Append(" AND ");
                WritePredicate(sb, and.Right);
                sb.Append(')');
                break;

            case SpoOrPredicate or:
                sb.Append('(');
                WritePredicate(sb, or.Left);
                sb.Append(" OR ");
                WritePredicate(sb, or.Right);
                sb.Append(')');
                break;

            case SpoNotPredicate not:
                sb.Append("NOT (");
                WritePredicate(sb, not.Operand);
                sb.Append(')');
                break;

            case SpoConstantPredicate constant:
                sb.Append(constant.Value ? "TRUE" : "FALSE");
                break;

            case SpoTypePredicate:
                sb.Append("TYPE IN (?)");
                break;

            case SpoCompanyScopePredicate:
                sb.Append("COMPANY IN (?)");
                break;

            case SpoKeysetComparisonPredicate:
                sb.Append("KEYSET > ?");
                break;

            default:
                sb.Append(predicate.GetType().Name);
                break;
        }
    }

    private static string OpText(SpoComparisonOperator op) => op switch
    {
        SpoComparisonOperator.Equal => "=",
        SpoComparisonOperator.NotEqual => "<>",
        SpoComparisonOperator.LessThan => "<",
        SpoComparisonOperator.LessThanOrEqual => "<=",
        SpoComparisonOperator.GreaterThan => ">",
        SpoComparisonOperator.GreaterThanOrEqual => ">=",
        _ => "?",
    };
}
