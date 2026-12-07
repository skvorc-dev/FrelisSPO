namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>One changed field of an updated entity: the value it was loaded or last saved with, and the value it has now.</summary>
/// <param name="Field">The property name from the entity's metadata.</param>
/// <param name="Original">The value at the last load or save (the tracker's snapshot).</param>
/// <param name="Current">The value the entity holds now.</param>
public sealed record SpoFieldChange(string Field, object? Original, object? Current);
