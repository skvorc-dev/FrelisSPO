namespace Frelis.SPO.Abstractions.Query;

/// <summary>One parameter of a statement shown by <c>ToSqlString</c>: the name the SQL text uses and the type of what would be sent; a value only where asked for and switched on.</summary>
/// <param name="Name">The parameter's name as the SQL text spells it.</param>
/// <param name="Type">The .NET type of the stored value the driver would be given; null for a database NULL.</param>
/// <remarks>Experimental (D-64).</remarks>
public readonly record struct SpoSqlTextParameter(string Name, Type? Type)
{
    /// <summary>
    /// The value as text, only from <c>ToSqlString(includeValues: true)</c> on a data layer that switched on <c>LogParameterValues</c>
    /// (card P1.F23.4); null otherwise. Already redacted by the rule of D-190. Experimental (D-64).
    /// </summary>
    public string? Value { get; init; }
}
