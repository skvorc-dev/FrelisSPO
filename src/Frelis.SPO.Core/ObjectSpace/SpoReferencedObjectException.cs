using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// Thrown when a commit would delete a row for good (a delete of a class without soft delete, or a purge) while other objects
/// still refer to it (D-83).
/// </summary>
/// <remarks>
/// Nothing of the commit is written: the transaction is rolled back and every change stays pending. Delete the referring objects
/// in the same commit, or point their references elsewhere, and commit again. Soft-deleted referrers count: their rows still hold
/// the key. What the object owns (<c>[SpoAggregated]</c>) and its many-to-many links never block: they go with it. The message
/// and the properties name classes and keys only, never values or SQL (D-32). The check gives a readable error; the foreign key
/// of the database is what protects against a referrer that another connection inserts at the same moment. Experimental (D-64).
/// </remarks>
public sealed class SpoReferencedObjectException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1110";

    internal SpoReferencedObjectException(string entity, SpoKeyValue key, SPOLiteObject? obj, IReadOnlyList<SpoReferringClass> referrers)
        : base(CoreMessages.ObjectSpaceReferencedObject(entity, string.Join(", ", referrers.Select(static r => r.Entity))))
    {
        Entity = entity;
        Key = key;
        Object = obj;
        Referrers = referrers;
    }

    // A new object that was deleted again: there is no row to delete, so the message says that instead.
    internal static SpoReferencedObjectException ForDeletedNewObject(string entity, SpoKeyValue key, SPOLiteObject obj, IReadOnlyList<SpoReferringClass> referrers) =>
        new(CoreMessages.ObjectSpaceReferencedNewObject(entity, string.Join(", ", referrers.Select(static r => r.Entity))), entity, key, obj, referrers);

    private SpoReferencedObjectException(string message, string entity, SpoKeyValue key, SPOLiteObject obj, IReadOnlyList<SpoReferringClass> referrers)
        : base(message)
    {
        Entity = entity;
        Key = key;
        Object = obj;
        Referrers = referrers;
    }

    // Rebuilt on a middle-tier client from the code (card P1.F26.20): the server sends no referring class, so none is listed and the message names
    // the placeholder instead.
    internal SpoReferencedObjectException(string entity, SpoKeyValue key, string referrersNotReported, SPOLiteObject? obj = null)
        : base(CoreMessages.ObjectSpaceReferencedObject(entity, referrersNotReported))
    {
        Entity = entity;
        Key = key;
        Object = obj;
        Referrers = [];
    }

    // The same refusal naming the client's tracked object, once the client found it by the class and key of its own change set (card P1.F26.24b).
    internal SpoReferencedObjectException WithObject(SPOLiteObject obj) =>
        Referrers.Count > 0 ? new(Entity, Key, obj, Referrers) : new(Entity, Key, Remote.SpoWireErrorReader.UnknownName, obj);

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The name of the entity type of the object that could not be deleted.</summary>
    public string Entity { get; }

    /// <summary>The key of the object that could not be deleted.</summary>
    public SpoKeyValue Key { get; }

    /// <summary>The tracked object that could not be deleted; it is still tracked and still marked.</summary>
    public SPOLiteObject? Object { get; }

    /// <summary>The referring classes, each with the keys of up to five of its referring objects.</summary>
    public IReadOnlyList<SpoReferringClass> Referrers { get; }
}
