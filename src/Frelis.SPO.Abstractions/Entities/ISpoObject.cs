namespace Frelis.SPO.Abstractions.Entities;

/// <summary>A persistent object with a key: every FrankenSPO entity has an <see cref="Id"/> (D-110).</summary>
/// <typeparam name="TKey">The key type: <see cref="Guid"/>, <see cref="string"/>, <see cref="int"/> or <see cref="long"/>.</typeparam>
/// <remarks>
/// Implemented by <see cref="SPOLiteObject{TKey}"/> and so by every entity. C# cannot restrict <typeparamref name="TKey"/> to the four
/// supported types; the source generator refuses any other type and a nullable one (SPO0017).
/// </remarks>
public interface ISpoObject<TKey>
    where TKey : notnull
{
    /// <summary>The primary key.</summary>
    TKey Id { get; }
}
