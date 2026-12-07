using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>The filter nodes of a boolean alias property (card P1.F5e.5, D-83): its expression read by the filter builder as any lambda is.</summary>
internal static class AliasNodes
{
    /// <summary>The conditions of the alias <paramref name="name"/> of <paramref name="info"/>'s class, for the renderer and the evaluator.</summary>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013: the class has no such alias, or its expression is outside what a filter takes.</exception>
    public static SpoFilterNode Expand(EntityInfo info, string name)
    {
        if (info.Alias(name) is not { } tree || tree.ReturnType != typeof(bool))
            throw SpoQueryNotSupportedException.ForOperator(name);
        return FilterBuilder.Build(tree).Root;
    }
}
