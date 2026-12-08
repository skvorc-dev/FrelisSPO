using System.Collections.Immutable;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Query;

/// <summary>The query scope of a registered SQL expression.</summary>
public enum SpoQueryFunctionKind
{
    /// <summary>A value calculated for the current row.</summary>
    Scalar,

    /// <summary>A value aggregated over the visible rows of a child collection.</summary>
    Aggregate,
}

/// <summary>A typed query function with a trusted SQL expression template per provider.</summary>
public sealed class SpoQueryFunctionRegistration
{
    internal static readonly ImmutableDictionary<string, SpoQueryFunctionRegistration> Empty =
        ImmutableDictionary.Create<string, SpoQueryFunctionRegistration>(StringComparer.OrdinalIgnoreCase);

    private static readonly Type[] ScalarTypes =
    [
        typeof(bool), typeof(int), typeof(long), typeof(double), typeof(decimal), typeof(string), typeof(Guid),
        typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(byte[]),
    ];

    private readonly Dictionary<string, string> providerTemplates;

    /// <summary>Declares a function with numbered operand slots, beginning at zero.</summary>
    /// <param name="name">The logical function name. Use ASCII letters, digits and underscores, beginning with a letter or underscore. Filter keywords and built-in function names are reserved.</param>
    /// <param name="resultType">The CLR type returned by the function, including nullability for value types.</param>
    /// <param name="operandTypes">The ordered CLR types of the operands. The registration copies this list.</param>
    /// <param name="providerTemplates">Trusted SQL expression templates keyed by provider name. The registration copies this dictionary.</param>
    /// <remarks>Each template must reference every declared operand. The templates are model configuration and their contents are never supplied by a query or a remote request.</remarks>
    public SpoQueryFunctionRegistration(string name, Type resultType, IReadOnlyList<Type> operandTypes,
        IReadOnlyDictionary<string, string> providerTemplates)
        : this(name, resultType, operandTypes, providerTemplates, SpoQueryFunctionKind.Scalar)
    {
    }

    /// <summary>Declares a scalar function or a child-collection aggregate with numbered operand slots.</summary>
    /// <param name="name">The available logical function name.</param>
    /// <param name="resultType">The CLR result type, including nullability for value types.</param>
    /// <param name="operandTypes">The ordered CLR operand types.</param>
    /// <param name="providerTemplates">Trusted SQL expression templates keyed by provider name.</param>
    /// <param name="kind">The query scope in which the template runs.</param>
    public SpoQueryFunctionRegistration(string name, Type resultType, IReadOnlyList<Type> operandTypes,
        IReadOnlyDictionary<string, string> providerTemplates, SpoQueryFunctionKind kind)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(resultType);
        ArgumentNullException.ThrowIfNull(operandTypes);
        ArgumentNullException.ThrowIfNull(providerTemplates);
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (!IsAvailableName(name))
            throw new ArgumentException("The query function needs an available logical name.", nameof(name));
        if (!IsScalar(resultType))
            throw new ArgumentException("The query function result must have a supported scalar type.", nameof(resultType));
        Name = name;
        ResultType = resultType;
        Kind = kind;
        var operands = operandTypes.ToArray();
        if (operands.Any(static type => !IsScalar(type)))
            throw new ArgumentException("Each query function operand must have a supported scalar type.", nameof(operandTypes));
        OperandTypes = Array.AsReadOnly(operands);
        this.providerTemplates = new Dictionary<string, string>(providerTemplates, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The logical name used by a query.</summary>
    public string Name { get; }

    /// <summary>The query scope in which the function can run.</summary>
    public SpoQueryFunctionKind Kind { get; }

    /// <summary>The declared CLR type of the result.</summary>
    public Type ResultType { get; }

    /// <summary>The declared CLR types of the operands in slot order.</summary>
    public IReadOnlyList<Type> OperandTypes { get; }

    internal BoundQueryFunction Bind(string provider)
    {
        if (!providerTemplates.TryGetValue(provider, out var expression)
            || QueryFunctionTemplate.Parse(expression, OperandTypes.Count) is not { } template)
            throw new SpoModelException(SpoModelException.ProviderSettingInvalid, CoreMessages.ModelProviderSettingInvalid(provider, Name));
        return new BoundQueryFunction(this, template);
    }

    internal static bool IsAvailableName(string name) =>
        IsLogicalName(name) && !FilterLexer.IsKeyword(name) && !string.Equals(name, "is", StringComparison.OrdinalIgnoreCase)
        && !(Enum.TryParse<SpoScalarFunction>(name, ignoreCase: true, out var builtIn) && Enum.IsDefined(builtIn));

    internal static bool IsLogicalName(string name) =>
        name.Length != 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_')
        && name.All(static character => char.IsAsciiLetterOrDigit(character) || character == '_');

    internal static bool IsScalar(Type? type) => type is not null && ScalarTypes.Contains(Nullable.GetUnderlyingType(type) ?? type);
}
