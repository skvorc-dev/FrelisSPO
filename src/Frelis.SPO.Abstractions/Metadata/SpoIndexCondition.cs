namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>The rows a declared index covers (<see cref="SpoIndexAttribute.Condition"/>).</summary>
/// <remarks>Experimental (D-64). An attribute cannot carry an expression, so the conditions are a fixed set.</remarks>
public enum SpoIndexCondition
{
    /// <summary>Every row.</summary>
    None,

    /// <summary>The rows that are not soft-deleted. Only on a class with soft delete.</summary>
    NotDeleted,

    /// <summary>The rows in which every indexed column has a value.</summary>
    NotNull,
}
