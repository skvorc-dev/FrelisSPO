using System.Linq.Expressions;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>Reads the property a selector such as <c>e =&gt; e.Salary</c> names (card P1.F14.4); nothing else is a field.</summary>
internal static class FieldSelector
{
    internal static string NameOf<T>(Expression<Func<T, object?>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        // A value-typed property is boxed: Convert(e.Salary).
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert ? convert.Operand : selector.Body;
        if (body is MemberExpression { Member: System.Reflection.PropertyInfo property, Expression: ParameterExpression })
            return property.Name;
        throw new ArgumentException(SecurityMessages.FieldSelectorInvalid, nameof(selector));
    }
}
