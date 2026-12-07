namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>Marks a <see cref="SpoMigration"/> class and gives it its place in a stream (D-68).</summary>
/// <remarks>
/// The source generator lists every class with this attribute in generated code; nothing is found by reflection or assembly
/// scanning. Experimental (D-64): the shape may change before the developer preview.
/// </remarks>
/// <param name="stream">The stream ID, set once and never changed: a module's stream, or <c>app</c> for the application's own.</param>
/// <param name="version">The positive version, unique within the stream; only the order matters (recommended form <c>yyyyMMddNN</c>).</param>
/// <param name="name">A short name for messages and the history; not an identifier.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoMigrationAttribute(string stream, long version, string name) : Attribute
{
    /// <summary>The stream ID.</summary>
    public string Stream { get; } = stream;

    /// <summary>The version within the stream.</summary>
    public long Version { get; } = version;

    /// <summary>The migration's name.</summary>
    public string Name { get; } = name;

    /// <summary>
    /// A migration of another stream that must be applied first, written <c>stream:version</c>; null when there is none.
    /// </summary>
    /// <remarks>A dependency that would be applied later, or does not exist, is an activation error (migrations.md).</remarks>
    public string? After { get; init; }

    /// <summary>
    /// Allows the migration to drop tables and columns. Without it, a migration with <c>DropTable</c> or <c>DropColumn</c> fails activation.
    /// </summary>
    public bool AllowDataLoss { get; init; }
}
