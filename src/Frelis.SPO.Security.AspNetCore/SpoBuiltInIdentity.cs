using System.Security.Claims;

namespace Frelis.SPO.Security.AspNetCore;

/// <summary>
/// The user, security stamp and tenant that the host's session (for example its cookie) carries for a built-in user, and from which the
/// middleware re-issues the sealed <see cref="SpoSecurityContext"/> on every request (built-in mode, card ASPNET.BUILTIN).
/// </summary>
/// <remarks>
/// <para>Experimental (D-64). It is the input of <see cref="ISpoSecurity.CreateContextAsync"/>; the service re-checks the user and the stamp on every
/// request and refuses an inactive or locked user and a stamp that has changed, so a session ends when the user's access changes (the same idea
/// as ASP.NET Core Identity's security stamp validation).</para>
/// <para>Take it from the signed-in context with <see cref="FromContext"/>. Keep the stamp only in the signed, protected session
/// and never in a response body, a log or a URL. <see cref="ToClaims"/> and <see cref="FromPrincipal"/> use the claim types
/// <see cref="UserKeyClaimType"/>, <see cref="SecurityStampClaimType"/> and <see cref="TenantClaimType"/>; the host's
/// cookie or token scheme must sign or encrypt them.</para>
/// </remarks>
public sealed class SpoBuiltInIdentity
{
    /// <summary>The claim type that carries the user's key.</summary>
    public const string UserKeyClaimType = "frelis_spo_user";

    /// <summary>The claim type that carries the user's security stamp.</summary>
    public const string SecurityStampClaimType = "frelis_spo_stamp";

    /// <summary>The claim type that carries the tenant id; absent when there is no tenant.</summary>
    public const string TenantClaimType = "frelis_spo_tenant";

    /// <summary>Creates the identity of a built-in user.</summary>
    /// <param name="userKey">The user's key; not empty.</param>
    /// <param name="securityStamp">The user's current security stamp; not empty.</param>
    /// <param name="tenantId">The tenant of the user, or <see langword="null"/> when the model has no tenant mode.</param>
    /// <exception cref="ArgumentException"><paramref name="userKey"/> or <paramref name="securityStamp"/> is the empty <see cref="Guid"/>.</exception>
    public SpoBuiltInIdentity(Guid userKey, Guid securityStamp, Guid? tenantId = null)
    {
        if (userKey == Guid.Empty)
            throw new ArgumentException("The user key must not be empty.", nameof(userKey));
        if (securityStamp == Guid.Empty)
            throw new ArgumentException("The security stamp must not be empty.", nameof(securityStamp));
        UserKey = userKey;
        SecurityStamp = securityStamp;
        TenantId = tenantId;
    }

    /// <summary>The user's key.</summary>
    public Guid UserKey { get; }

    /// <summary>The user's security stamp as it was when the session was issued.</summary>
    public Guid SecurityStamp { get; }

    /// <summary>The tenant of the user, or <see langword="null"/>.</summary>
    public Guid? TenantId { get; }

    /// <summary>Takes the identity of a built-in user from the context that sign-in issued.</summary>
    /// <param name="context">The sealed context, for example <see cref="SpoSignInResult.Context"/> after a successful sign-in.</param>
    /// <returns>The identity, or <see langword="null"/> for an external identity, which has no stamp.</returns>
    public static SpoBuiltInIdentity? FromContext(SpoSecurityContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.UserKey is { } userKey && context.SecurityStamp is { } stamp
            ? new SpoBuiltInIdentity(userKey, stamp, context.TenantId)
            : null;
    }

    /// <summary>The claims a host puts into its signed session so that <see cref="FromPrincipal"/> can read them back.</summary>
    /// <returns>Two claims, three when there is a tenant.</returns>
    public IReadOnlyList<Claim> ToClaims()
    {
        var claims = new List<Claim>(3)
        {
            new(UserKeyClaimType, UserKey.ToString("D")),
            new(SecurityStampClaimType, SecurityStamp.ToString("D")),
        };
        if (TenantId is { } tenant)
            claims.Add(new Claim(TenantClaimType, tenant.ToString("D")));
        return claims;
    }

    /// <summary>Reads the claims written by <see cref="ToClaims"/>.</summary>
    /// <param name="principal">The authenticated principal of the request.</param>
    /// <returns>The identity, or <see langword="null"/> when the principal is not authenticated, a claim is missing, repeated or not a non-empty Guid.</returns>
    public static SpoBuiltInIdentity? FromPrincipal(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Identity?.IsAuthenticated != true)
            return null;
        if (!TryReadOne(principal, UserKeyClaimType, out var user) || user is not { } userKey
            || !TryReadOne(principal, SecurityStampClaimType, out var stamp) || stamp is not { } securityStamp
            || !TryReadOne(principal, TenantClaimType, out var tenant))
            return null;
        return userKey == Guid.Empty || securityStamp == Guid.Empty || tenant == Guid.Empty
            ? null
            : new SpoBuiltInIdentity(userKey, securityStamp, tenant);
    }

    // True with null when the claim is absent; false when it is repeated or not a Guid, which would otherwise let a stray claim pick the user.
    private static bool TryReadOne(ClaimsPrincipal principal, string type, out Guid? value)
    {
        value = null;
        // Only what an authentication scheme vouches for: a principal can carry further identities that nobody signed in.
        var found = principal.Identities.Where(identity => identity.IsAuthenticated).SelectMany(identity => identity.FindAll(type)).Take(2).ToList();
        if (found.Count == 0)
            return true;
        if (found.Count > 1 || !Guid.TryParseExact(found[0].Value, "D", out var parsed))
            return false;
        value = parsed;
        return true;
    }
}
