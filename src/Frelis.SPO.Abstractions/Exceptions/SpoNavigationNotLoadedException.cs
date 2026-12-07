using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Thrown when a reference or a collection is read that is not loaded and cannot be loaded by reading it (D-63, D-83, SPO1033).</summary>
/// <remarks>
/// By default reading loads (a lazy load), so this is the error of the cases where it cannot: the model was built with
/// <c>UseExplicitLoading()</c>, the object belongs to no ObjectSpace (made with <c>new</c>, or read by a read-only query), or its
/// ObjectSpace was disposed. It never pretends that nothing is related; load with <c>Include</c> or <c>Load</c>.
/// </remarks>
public sealed class SpoNavigationNotLoadedException : InvalidOperationException
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1033";

    /// <summary>Creates the exception; called by generated code.</summary>
    /// <param name="entity">The entity class name.</param>
    /// <param name="navigation">The navigation property name.</param>
    public SpoNavigationNotLoadedException(string entity, string navigation)
        : base(AbstractionsMessages.NavigationNotLoaded(entity, navigation))
    {
        Entity = entity;
        Navigation = navigation;
    }

    /// <summary>Creates the exception for an object whose ObjectSpace was disposed: nothing can load the navigation any more.</summary>
    /// <param name="entity">The entity class name.</param>
    /// <param name="navigation">The navigation property name.</param>
    /// <param name="objectSpaceGone">True; the other message is the public constructor's.</param>
    internal SpoNavigationNotLoadedException(string entity, string navigation, bool objectSpaceGone)
        : base(objectSpaceGone ? AbstractionsMessages.NavigationNotLoadedSpaceGone(entity, navigation) : AbstractionsMessages.NavigationNotLoaded(entity, navigation))
    {
        Entity = entity;
        Navigation = navigation;
    }

    /// <summary>
    /// The error of a delayed property (card P1.F5e.1) that is read while it is not loaded and nothing can load it by reading: the object belongs to no
    /// ObjectSpace or was read by a read-only query, the model loads explicitly only, or the ObjectSpace is disposed. <see cref="Navigation"/> holds the property.
    /// </summary>
    internal static SpoNavigationNotLoadedException ForDelayed(string entity, string property, bool objectSpaceGone = false) =>
        new(entity, property, AbstractionsMessages.DelayedNotLoadedMessage(entity, property, objectSpaceGone));

    private SpoNavigationNotLoadedException(string entity, string property, string message)
        : base(message)
    {
        Entity = entity;
        Navigation = property;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The entity class name.</summary>
    public string Entity { get; }

    /// <summary>The navigation property name.</summary>
    public string Navigation { get; }
}
