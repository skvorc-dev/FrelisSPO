using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>Thrown when a save finds that a row changed or was deleted since this ObjectSpace read it (optimistic concurrency, D-31).</summary>
/// <remarks>
/// Nothing of the save is written: the transaction is rolled back, the changes stay pending and the entity keeps its version.
/// To retry, open a new ObjectSpace (or reload the entity), apply the change again and save. The message and properties name the
/// entity and ID only, never values or SQL (D-32).
/// </remarks>
public sealed class SpoConcurrencyException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1017";

    internal SpoConcurrencyException(string entity, SpoKeyValue key, SPOLiteObject? obj = null)
        : base(CoreMessages.ObjectSpaceConcurrencyConflict(entity))
    {
        Entity = entity;
        Key = key;
        Id = KeyValues.GuidOf(key);
        Object = obj;
    }

    /// <summary>The tracked object whose version check failed, so a form can reload exactly that object; null when the conflict is not about a tracked object.</summary>
    /// <remarks>The object is still tracked with its changes. Experimental (D-64, D-79).</remarks>
    public SPOLiteObject? Object { get; }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The name of the entity type whose row changed.</summary>
    public string Entity { get; }

    /// <summary>The key of the row whose version did not match, when that key is a single <see cref="Guid"/>; otherwise <see cref="Guid.Empty"/>.</summary>
    public Guid Id { get; }

    /// <summary>The key of the row whose version did not match (D-60).</summary>
    public SpoKeyValue Key { get; }
}
