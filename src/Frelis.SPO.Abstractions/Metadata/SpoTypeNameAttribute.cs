namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Sets the readable name of a persistent class in the <c>spo_types</c> table of its hierarchy (D-84, card P1.F2b.1); the class name by default.</summary>
/// <remarks>Experimental (D-64). The name is data for people reading the table; no code depends on it.</remarks>
/// <param name="name">The name.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoTypeNameAttribute(string name) : Attribute
{
    /// <summary>The name.</summary>
    public string Name { get; } = name;
}
