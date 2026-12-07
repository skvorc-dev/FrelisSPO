using Frelis.SPO.MiddleTier.Resources;

namespace Frelis.SPO.MiddleTier;

/// <summary>
/// Thrown when the middle-tier server is set up so that it would not be safe to start (D-164, card P1.F26.7), and when its context items hook
/// sets an item the middle tier refuses (card P1.F26.45).
/// </summary>
/// <remarks>
/// Experimental (D-64). The setup errors are thrown by <c>AddSpoMiddleTier</c> and <c>MapSpoMiddleTier</c>, before any request is served.
/// <see cref="ContextItemInvalid"/> and <see cref="SharedItemsTooLarge"/> are thrown inside the hook of
/// <see cref="SpoMiddleTierOptions.UseContextItems"/>; unhandled there, the request fails and the client gets the same code.
/// </remarks>
public sealed class SpoMiddleTierException : Exception
{
    /// <summary>No authentication scheme is registered (and anonymous access is not allowed in Development).</summary>
    public const string AuthenticationMissing = "SPO1201";

    /// <summary><see cref="SpoMiddleTierOptions.MapIdentity"/> was not called.</summary>
    public const string IdentityMappingMissing = "SPO1202";

    /// <summary><see cref="SpoMiddleTierOptions.AllowAnonymousInDevelopment"/> outside the Development environment.</summary>
    public const string AnonymousOutsideDevelopment = "SPO1203";

    /// <summary>An exposed class is not an entity of the served model.</summary>
    public const string ExposedClassUnknown = "SPO1204";

    /// <summary>An exposed class is a security table, or derives from one: its hierarchy root is security relevant (card P1.F14.21).</summary>
    public const string ExposedSecurityTable = "SPO1490";

    /// <summary><c>MapSpoMiddleTier</c> without <c>AddSpoMiddleTier</c>, or without a default data layer registered by <c>AddSpo</c>.</summary>
    public const string SetupMissing = "SPO1205";

    /// <summary>The served model has no request log: <c>UseMiddleTierRequestLog</c> was not called on its model builder (card P1.F26.9).</summary>
    public const string RequestLogMissing = "SPO1224";

    /// <summary>Outside Development no cursor keys are configured for the served data layer, so keyset cursors could not be checked by another server instance (card P1.F26.17).</summary>
    public const string CursorKeysMissing = "SPO1229";

    /// <summary>
    /// A named server action cannot be authorized: <c>MapAction</c> without a policy, <c>MapSpoMiddleTier</c> without the authorization services
    /// (<c>AddAuthorization</c>), or a policy the default policy provider does not know (card P1.F26.11).
    /// </summary>
    public const string ActionPolicyMissing = "SPO1227";

    /// <summary>The argument or result type of a named server action is or contains an entity class, or is not in the given JSON context (card P1.F26.11).</summary>
    public const string ActionTypeRefused = "SPO1228";

    /// <summary>The served model uses security (<c>UseSecurity</c>), but no security service was created for it (card P1.F14.15).</summary>
    public const string SecurityServiceMissing = "SPO1370";

    /// <summary>A context item has a key that is not allowed, or a shared item a value outside the closed set of types (card P1.F26.45).</summary>
    public const string ContextItemInvalid = "SPO1245";

    /// <summary>The shared context items are more than 64, or longer than <see cref="SpoMiddleTierOptions.MaxSharedItemBytes"/> (card P1.F26.45).</summary>
    public const string SharedItemsTooLarge = "SPO1246";

    private SpoMiddleTierException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>The stable error code.</summary>
    public string Code { get; }

    internal static SpoMiddleTierException NoAuthentication() => new(AuthenticationMissing, MiddleTierMessages.AuthenticationMissing);

    internal static SpoMiddleTierException NoIdentityMapping() => new(IdentityMappingMissing, MiddleTierMessages.IdentityMappingMissing);

    internal static SpoMiddleTierException AnonymousNotDevelopment(string environment) =>
        new(AnonymousOutsideDevelopment, MiddleTierMessages.AnonymousOutsideDevelopment(environment));

    internal static SpoMiddleTierException UnknownExposedClass(string type) => new(ExposedClassUnknown, MiddleTierMessages.ExposedClassUnknown(type));

    internal static SpoMiddleTierException SecurityTableExposed(string type) => new(ExposedSecurityTable, MiddleTierMessages.ExposedSecurityTable(type));

    internal static SpoMiddleTierException NotAdded() => new(SetupMissing, MiddleTierMessages.MiddleTierNotAdded);

    internal static SpoMiddleTierException NoDefaultLayer() => new(SetupMissing, MiddleTierMessages.DefaultLayerMissing);

    internal static SpoMiddleTierException NoActionPolicy(string action) => new(ActionPolicyMissing, MiddleTierMessages.ActionPolicyMissing(action));

    internal static SpoMiddleTierException NoAuthorization() => new(ActionPolicyMissing, MiddleTierMessages.AuthorizationMissing);

    internal static SpoMiddleTierException UnknownActionPolicy(string action, string policy) =>
        new(ActionPolicyMissing, MiddleTierMessages.ActionPolicyUnknown(action, policy));

    internal static SpoMiddleTierException ActionTypeIsEntity(string action, string type) => new(ActionTypeRefused, MiddleTierMessages.ActionTypeIsEntity(action, type));

    internal static SpoMiddleTierException ActionTypeUnknown(string action, string type) => new(ActionTypeRefused, MiddleTierMessages.ActionTypeUnknown(action, type));

    internal static SpoMiddleTierException NoCursorKeys(string environment) => new(CursorKeysMissing, MiddleTierMessages.CursorKeysMissing(environment));

    internal static SpoMiddleTierException NoRequestLog() => new(RequestLogMissing, MiddleTierMessages.RequestLogMissing);

    internal static SpoMiddleTierException NoSecurityService() => new(SecurityServiceMissing, MiddleTierMessages.SecurityServiceMissing);

    internal static SpoMiddleTierException ContextItemKeyInvalid(string key) =>
        new(ContextItemInvalid, MiddleTierMessages.ContextItemKeyInvalid(Shortened(key)));

    internal static SpoMiddleTierException ContextItemTypeRefused(string key) => new(ContextItemInvalid, MiddleTierMessages.ContextItemTypeRefused(key));

    internal static SpoMiddleTierException SharedItemsPastLimit(string key, int items, int bytes) =>
        new(SharedItemsTooLarge, MiddleTierMessages.SharedItemsTooLarge(key, items, bytes));

    // A refused key may be far longer than an allowed one; the message shows no more than an allowed one holds.
    private static string Shortened(string key) =>
        key.Length <= Core.Remote.SpoRemoteItems.MaxKeyLength ? key : key[..Core.Remote.SpoRemoteItems.MaxKeyLength] + "…";
}
