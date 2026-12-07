namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Where the fields of a derived persistent class are stored (D-84, card P1.F2b.1).</summary>
public enum SpoInheritance
{
    /// <summary>The derived class's fields become extra columns of the table of its nearest ancestor that has a table.</summary>
    ParentTable,

    /// <summary>The derived class has a table of its own, joined to its ancestor's by <c>Id</c>.</summary>
    OwnTable,
}
