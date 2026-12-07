using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Thrown when an object is changed in a way its state forbids: its <c>Id</c> is fixed or missing for a link, or it belongs to another ObjectSpace (D-106, D-110).</summary>
/// <remarks>The message names the entity class only, never keys or values. Nothing was changed on the object.</remarks>
public sealed class SpoObjectStateException : InvalidOperationException
{
    /// <summary>The <c>Id</c> was set after the object was loaded or first committed; an <c>Id</c> never changes after that (D-110).</summary>
    public const string IdCommitted = "SPO1072";

    /// <summary>The <c>Id</c> was set after another object was linked to this one; set the <c>Id</c> before linking (D-110).</summary>
    public const string IdLinked = "SPO1073";

    /// <summary>The object was to join an ObjectSpace while it belongs to another one (D-106); use <c>GetObject</c> to get the other ObjectSpace's object for its row.</summary>
    public const string OwnedByOtherObjectSpace = "SPO1074";

    /// <summary>Another object was linked to this one while its <see cref="string"/> <c>Id</c> was null or empty; set the <c>Id</c> before linking (D-110).</summary>
    public const string LinkWithoutId = "SPO1076";

    /// <summary>An empty key (a null or empty <see cref="string"/>, <see cref="Guid.Empty"/>) was assigned to the <c>Id</c> of an object that belongs to an ObjectSpace (D-110).</summary>
    public const string IdEmpty = "SPO1078";

    // SPO1079 (a soft-deleted instance was added to an ObjectSpace) is retired since P1.F5.8: an existing instance never joins an
    // ObjectSpace; a new object with the key of a soft-deleted row is SPO1071 at the commit. The code is not reused.

    /// <summary>A property of an object that a read-only query returned was set; such an object refuses every write (D-118).</summary>
    /// <remarks>Thrown before anything is stored or notified, also for a value equal to the current one. Use <c>GetObject</c> to get the tracked object of the same row.</remarks>
    public const string ReadOnly = "SPO1089";

    /// <summary>An object was removed from a collection while its reference to the owner is required (not nullable), so the reference cannot be cleared (D-83).</summary>
    /// <remarks>Assign the object to another owner, or delete it. Nothing was changed.</remarks>
    public const string ReferenceRequired = "SPO1108";

    /// <summary><c>AddNew</c> of a collection was called while the collection's owner belongs to no ObjectSpace, so there is none to create the child (D-179).</summary>
    /// <remarks>Create the owner with <c>CreateObject</c> first, or create the child with <c>new</c> and use <c>Add</c>. Nothing was created.</remarks>
    public const string NoObjectSpaceToCreate = "SPO1193";

    /// <summary>The value a delayed property had when the object was loaded is unknown, because the property was written without being read, and something asked for it (card P1.F5e.1).</summary>
    /// <remarks>Read the property or call <c>LoadDelayed</c> first. A default that looks like data would be wrong, so the question fails closed.</remarks>
    public const string OriginalNotLoaded = "SPO1450";

    /// <summary>The error of <see cref="OriginalNotLoaded"/>; <see cref="Property"/> names the delayed property.</summary>
    internal static SpoObjectStateException ForOriginalNotLoaded(string entity, string property) =>
        new(OriginalNotLoaded, entity, AbstractionsMessages.DelayedOriginalNotLoaded(entity, property)) { Property = property };

    private SpoObjectStateException(string code, string entity, string message)
        : base(message)
    {
        Code = code;
        Entity = entity;
    }

    /// <summary>The property the error is about for <see cref="OriginalNotLoaded"/>; null for the other codes.</summary>
    public string? Property { get; private init; }

    internal SpoObjectStateException(string code, string entity)
        : base(AbstractionsMessages.ObjectState(code, entity))
    {
        Code = code;
        Entity = entity;
    }

    /// <summary>The stable error code, the same in every language.</summary>
    public string Code { get; }

    /// <summary>The entity class name.</summary>
    public string Entity { get; }
}
