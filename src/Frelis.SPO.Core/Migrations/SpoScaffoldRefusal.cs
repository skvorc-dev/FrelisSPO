namespace Frelis.SPO.Core.Migrations;

/// <summary>A change of the model the migration scaffolder cannot express (card P1.F9.4b).</summary>
/// <param name="Kind">Why.</param>
/// <param name="Entity">The class by its CLR name, or the table name of a class that is no longer in the model.</param>
/// <param name="Property">The property by its CLR name, the column name of a property that is no longer in the model, or null for the whole class.</param>
/// <param name="Table">The table, without the application prefix.</param>
/// <param name="Column">The column, or null for the whole table.</param>
/// <param name="Message">The localized message, which names the class and the property.</param>
public sealed record SpoScaffoldRefusal(SpoScaffoldRefusalKind Kind, string Entity, string? Property, string Table, string? Column, string Message);
