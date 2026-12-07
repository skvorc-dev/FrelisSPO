namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The base for a read-only row projected by a view.</summary>
/// <typeparam name="TKey">The type of the row identifier: GUID, string, int or long.</typeparam>
public abstract class SPOBaseView<TKey> where TKey : notnull
{
    /// <summary>Initializes the base of a view row.</summary>
    protected SPOBaseView() { }

    /// <summary>The non-null identifier projected by the view's definition.</summary>
    public TKey Id { get; init; } = default!; // The definition and generated reader both initialize Id.
}
