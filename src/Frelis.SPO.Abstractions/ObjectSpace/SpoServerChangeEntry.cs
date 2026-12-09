using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What the server side of a commit changed on one object (D-80): the fields and the version, never the client's own values.</summary>
/// <remarks>
/// <see cref="Fields"/> lists only what the commit's server side set (server hooks, numbers, stamps and "by" values, soft-delete
/// fields, the version); an object that a server hook created lists every field. A field the context may not read is left out, and so is
/// an entry for a row the context may not read. Experimental (D-64).
/// </remarks>
public sealed class SpoServerChangeEntry
{
    internal SpoServerChangeEntry(
        SpoServerChangeOperation operation, Guid entityId, SpoKeyValue key, long? version, IReadOnlyList<SpoServerFieldValue> fields, int position)
    {
        Operation = operation;
        EntityId = entityId;
        Key = key;
        Version = version;
        Fields = fields;
        Position = position;
    }

    /// <summary>What the commit did to the object.</summary>
    public SpoServerChangeOperation Operation { get; }

    /// <summary>The entity's ID (<c>[SpoEntity]</c>).</summary>
    public Guid EntityId { get; }

    /// <summary>The object's key.</summary>
    public SpoKeyValue Key { get; }

    /// <summary>The version the row has after the commit; null for a class without a version or a row that is gone.</summary>
    public long? Version { get; }

    /// <summary>The fields the server side changed, by field number.</summary>
    public IReadOnlyList<SpoServerFieldValue> Fields { get; }

    /// <summary>The position of an inserted entry in save order, or -1 when no position is available.</summary>
    /// <remarks>A generated key received from the middle tier is matched to the insert's position in the client's change set.</remarks>
    public int Position { get; }

    /// <summary>
    /// The field numbers the server holds a value for that the context may not read (card P1.F26.21), or null: the client marks them not granted
    /// (<c>SPO1169</c>) instead of keeping its own value. Set only from a middle-tier commit answer.
    /// </summary>
    internal IReadOnlyList<int>? Withheld { get; init; }

    /// <summary>The company of a row a server hook created in company mode, from a middle-tier commit answer; null otherwise.</summary>
    internal Guid? Company { get; init; }
}
