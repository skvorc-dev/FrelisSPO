namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>The type of a hierarchy is stored in an existing integer column of the root's table that refers to an existing type table (D-118 (1), card P1.F20.7).</summary>
/// <remarks>
/// Only on the root of a hierarchy; the <c>spo_type</c> column is then not created. Each class has a type name (<see cref="SpoTypeNameAttribute"/>,
/// else the full class name); the integer id of a name is read from the type table of each data layer's database. A class without a row is
/// reported under <c>CheckOnly</c> and inserted under <c>Migrate</c> and <c>CreateOrCheck</c>, with the id the table's own generator gives.
/// A NULL in the column means the root class. The column and the ids are 32-bit integers. All four names are needed and are identifiers.
/// Experimental (D-64).
/// </remarks>
/// <param name="column">The type column of the root's table.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoLegacyTypeColumnAttribute(string column) : Attribute
{
    /// <summary>The type column of the root's table.</summary>
    public string Column { get; } = column;

    /// <summary>The existing type table.</summary>
    public string? TypeTable { get; set; }

    /// <summary>The id column of the type table, filled by the database.</summary>
    public string? IdColumn { get; set; }

    /// <summary>The type-name column of the type table.</summary>
    public string? NameColumn { get; set; }
}
