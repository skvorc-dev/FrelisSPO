namespace Frelis.SPO.Core.Sql;

/// <summary>One parameterized statement: the text and the values of its parameters, in marker order.</summary>
/// <remarks>The text holds only validated identifiers and parameter markers; every value is in <see cref="Parameters"/>.</remarks>
internal sealed record SqlStatement(string Text, IReadOnlyList<object> Parameters, IReadOnlyList<ParameterField?>? ParameterFields = null)
{
    public ParameterField? FieldAt(int index) => ParameterFields is { } fields && fields.Count == Parameters.Count ? fields[index] : null;
}
