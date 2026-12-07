namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>A forward-only schema change, applied once per database in its stream (D-68).</summary>
/// <remarks>
/// Derive a sealed class, mark it with <see cref="SpoMigrationAttribute"/> and describe the change in <see cref="Up"/> in terms of
/// tables and columns as they were at that version. A migration never uses an ObjectSpace or the generated entity classes. It needs a
/// public parameterless constructor. There are no down-migrations. Experimental (D-64).
/// </remarks>
public abstract class SpoMigration
{
    /// <summary>Describes the change.</summary>
    /// <param name="m">Collects the operations.</param>
    protected abstract void Up(SpoMigrationBuilder m);

    /// <summary>Runs <see cref="Up"/> and returns the operations it described.</summary>
    /// <returns>The operations, in order. Nothing touches a database.</returns>
    public IReadOnlyList<SpoMigrationOperation> GetOperations()
    {
        var builder = new SpoMigrationBuilder();
        Up(builder);
        return builder.Operations;
    }
}
