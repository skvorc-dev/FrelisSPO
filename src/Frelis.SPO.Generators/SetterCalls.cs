using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Frelis.SPO.Generators;

/// <summary>Which property a <c>SetPropertyValue</c> call in a setter tracks (D-76); one rule for the analyzer and the row code.</summary>
internal static class SetterCalls
{
    internal const string MethodName = "SetPropertyValue";
    private const string NameParameter = "propertyName";

    /// <summary>What a call's <c>propertyName</c> argument says about the property it tracks.</summary>
    internal enum Target
    {
        /// <summary>Not a <c>SetPropertyValue</c> call, or one without a <c>propertyName</c> parameter.</summary>
        NotACall,

        /// <summary>The name is a constant that names another property.</summary>
        OtherProperty,

        /// <summary>The name is not a compile-time constant, so its value cannot be known.</summary>
        Unknown,

        /// <summary>The name is this property's: a constant equal to it, or left to <c>[CallerMemberName]</c>.</summary>
        ThisProperty,
    }

    /// <summary>Classifies <paramref name="invocation"/>, written inside an accessor of the property named <paramref name="propertyName"/>.</summary>
    internal static Target TargetOf(SemanticModel model, InvocationExpressionSyntax invocation, string propertyName, CancellationToken ct) =>
        TargetOf(model, invocation, propertyName, MethodName, out _, ct);

    /// <summary>
    /// Classifies a call of the base-class method <paramref name="methodName"/> (<c>SetPropertyValue</c>, <c>GetPropertyValue</c>,
    /// <c>GetCollection</c>) by its <c>propertyName</c> argument, with the same rules as a setter call; <paramref name="method"/> is the method called.
    /// </summary>
    internal static Target TargetOf(
        SemanticModel model, InvocationExpressionSyntax invocation, string propertyName, string methodName, out IMethodSymbol? method, CancellationToken ct)
    {
        method = model.GetSymbolInfo(invocation, ct).Symbol as IMethodSymbol;
        if (method is null || method.Name != methodName)
            return Target.NotACall;

        var index = -1;
        for (var i = 0; i < method.Parameters.Length; i++)
            if (method.Parameters[i].Name == NameParameter)
                index = i;
        if (index < 0)
            return Target.NotACall;

        var arguments = invocation.ArgumentList.Arguments;
        var argument = arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == NameParameter)
            ?? (index < arguments.Count && arguments[index].NameColon is null ? arguments[index] : null);
        if (argument is null)
            return Target.ThisProperty; // [CallerMemberName] fills in the property's own name.

        var value = model.GetConstantValue(argument.Expression, ct);
        return !value.HasValue ? Target.Unknown : value.Value as string == propertyName ? Target.ThisProperty : Target.OtherProperty;
    }

    /// <summary>A name as it is written in code: a C# keyword gets the <c>@</c> prefix.</summary>
    internal static string Identifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
}
