namespace Frelis.SPO.Core.Diagnostics;

/// <summary>One parameter of a traced statement: its name and the type of what was sent; the value only where the data layer switched it on.</summary>
/// <param name="Name">The parameter's name as the SQL text uses it.</param>
/// <param name="Type">The .NET type of the stored value the driver was given; null for a database NULL.</param>
public readonly record struct SpoTraceParameter(string Name, Type? Type)
{
    /// <summary>
    /// The value as text, only where the data layer switched parameter values on (<c>LogParameterValues</c>, card P1.F23.4); null otherwise. It is
    /// already redacted by the rule of D-190, so <c>&lt;redacted&gt;</c> stands for a value that may not be shown. Experimental (D-64).
    /// </summary>
    public string? Value { get; init; }
}
