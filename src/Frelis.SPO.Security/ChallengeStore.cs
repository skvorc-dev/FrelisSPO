using System.Security.Cryptography;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Security;

internal static class ChallengeStore
{
    internal const int MaximumAttempts = 5;
    internal const int MaximumDiscoverable = 256;
    internal const int MaximumDiscoverablePerSource = 8;
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private const int TokenSize = 32;

    internal sealed record Pending(Guid Id, Guid? BoundUserId, Guid Stamp, int FailedAttempts, bool? SecondFactorSatisfied, bool? VerifiedExternal,
        string? OptionsJson, Guid? ParentId, ChallengePurpose Purpose, DateTime ExpiresUtc)
    {
        internal Guid UserId => BoundUserId.GetValueOrDefault();
    }

    // Called with this user's row locked. One outstanding challenge per purpose keeps the live set bounded.
    internal static async Task<SpoPendingHandle> IssueAsync(ISpoObjectSpace space, SpoUser user, ChallengePurpose purpose, DateTime now,
        CancellationToken cancellationToken, bool secondFactorSatisfied = false, bool verifiedExternal = false, string? optionsJson = null,
        Guid? parentId = null, DateTime? deadline = null)
    {
        await space.Query<SpoSecurityChallenge>()
            .Where(item => item.UserId == user.Id && (item.Purpose == purpose || item.ExpiresUtc <= now || item.UsedUtc != null))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        return Create(space, user, purpose, now, optionsJson, parentId, secondFactorSatisfied, verifiedExternal, deadline);
    }

    // The discoverable caller uses serializable isolation so concurrent instances share the same limit.
    internal static async Task<SpoPendingHandle> IssueDiscoverableAsync(ISpoObjectSpace space, DateTime now, string optionsJson, string sourceBucketHash, CancellationToken ct)
    {
        var requests = space.Query<SpoSecurityChallenge>().Where(entry => entry.Purpose == ChallengePurpose.PasskeyDiscoverable);
        await requests.Where(entry => entry.ExpiresUtc <= now || entry.UsedUtc != null).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        if (await requests.Where(entry => entry.SourceBucketHash == sourceBucketHash).CountAsync(ct).ConfigureAwait(false) >= MaximumDiscoverablePerSource
            || await requests.CountAsync(ct).ConfigureAwait(false) >= MaximumDiscoverable)
            throw SpoSecurityException.PasskeyBusy();
        return Create(space, null, ChallengePurpose.PasskeyDiscoverable, now, optionsJson, null, false, false,
            sourceBucketHash: sourceBucketHash);
    }

    private static SpoPendingHandle Create(ISpoObjectSpace space, SpoUser? user, ChallengePurpose purpose, DateTime now,
        string? optionsJson, Guid? parentId, bool secondFactorSatisfied, bool verifiedExternal, DateTime? deadline = null,
        string? sourceBucketHash = null)
    {
        var token = MakeToken();
        var entry = space.CreateObject<SpoSecurityChallenge>();
        entry.User = user;
        entry.SecurityStamp = user?.SecurityStamp ?? Guid.Empty;
        entry.Purpose = purpose;
        entry.ExpiresUtc = deadline is { } limit && limit < now.Add(Lifetime) ? limit : now.Add(Lifetime);
        entry.TokenHash = token.Hash;
        entry.PasskeyOptionsJson = optionsJson;
        entry.ParentChallengeId = parentId;
        entry.SourceBucketHash = sourceBucketHash;
        if (secondFactorSatisfied)
            entry.SecondFactorSatisfied = true;
        if (verifiedExternal)
            entry.VerifiedExternal = true;
        return new(token.Text);
    }

    internal static async Task<Pending?> FindAsync(ISpoObjectSpace space, SpoPendingHandle supplied, ChallengePurpose purpose, DateTime now,
        CancellationToken cancellationToken)
    {
        if (Digest(supplied.Token) is not { } hash)
            return null;
        return await space.Query<SpoSecurityChallenge>()
            .Where(entry => entry.TokenHash == hash && entry.Purpose == purpose && entry.UsedUtc == null
                && entry.ExpiresUtc > now && entry.FailedAttempts < MaximumAttempts)
            .Select(entry => new Pending(entry.Id, entry.UserId, entry.SecurityStamp, entry.FailedAttempts,
                entry.SecondFactorSatisfied, entry.VerifiedExternal, entry.PasskeyOptionsJson, entry.ParentChallengeId, entry.Purpose, entry.ExpiresUtc))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static Task<Pending?> RefreshAsync(ISpoObjectSpace space, Pending pending, DateTime now, CancellationToken cancellationToken) =>
        space.Query<SpoSecurityChallenge>()
            .Where(entry => entry.Id == pending.Id && entry.Purpose == pending.Purpose && entry.SecurityStamp == pending.Stamp && entry.UsedUtc == null
                && entry.ExpiresUtc > now && entry.FailedAttempts < MaximumAttempts)
            .Select(entry => new Pending(entry.Id, entry.UserId, entry.SecurityStamp, entry.FailedAttempts,
                entry.SecondFactorSatisfied, entry.VerifiedExternal, entry.PasskeyOptionsJson, entry.ParentChallengeId, entry.Purpose, entry.ExpiresUtc))
            .FirstOrDefaultAsync(cancellationToken);

    internal static Task<Pending?> FindParentAsync(ISpoObjectSpace space, Pending ceremony, ChallengePurpose purpose, DateTime now,
        CancellationToken ct) =>
        space.Query<SpoSecurityChallenge>()
            .Where(entry => entry.Id == ceremony.ParentId && entry.UserId == ceremony.UserId && entry.SecurityStamp == ceremony.Stamp
                && entry.Purpose == purpose && entry.UsedUtc == null && entry.ExpiresUtc > now && entry.FailedAttempts < MaximumAttempts)
            .Select(entry => new Pending(entry.Id, entry.UserId, entry.SecurityStamp, entry.FailedAttempts,
                entry.SecondFactorSatisfied, entry.VerifiedExternal, entry.PasskeyOptionsJson, entry.ParentChallengeId, entry.Purpose, entry.ExpiresUtc))
            .FirstOrDefaultAsync(ct);

    internal static async Task<bool> UseAsync(ISpoObjectSpace space, Pending pending, DateTime now, CancellationToken cancellationToken) =>
        await Current(space, pending, now).ExecuteUpdateAsync(set => set.Set(entry => entry.UsedUtc, (DateTime?)now), cancellationToken)
            .ConfigureAwait(false) == 1;

    internal static async Task<bool> RejectAsync(ISpoObjectSpace space, Pending pending, DateTime now, CancellationToken cancellationToken)
    {
        var attempts = pending.FailedAttempts + 1;
        DateTime? burnedAt = attempts >= MaximumAttempts ? now : null;
        return await Current(space, pending, now)
            .ExecuteUpdateAsync(set => set.Set(entry => entry.FailedAttempts, attempts).Set(entry => entry.UsedUtc, burnedAt), cancellationToken)
            .ConfigureAwait(false) == 1;
    }

    private static IQueryable<SpoSecurityChallenge> Current(ISpoObjectSpace space, Pending pending, DateTime now) =>
        space.Query<SpoSecurityChallenge>().Where(entry => entry.Id == pending.Id && entry.Purpose == pending.Purpose && entry.SecurityStamp == pending.Stamp
            && entry.UsedUtc == null && entry.ExpiresUtc > now && entry.FailedAttempts == pending.FailedAttempts);

    private static (string Text, string Hash) MakeToken()
    {
        Span<byte> bytes = stackalloc byte[TokenSize];
        RandomNumberGenerator.Fill(bytes);
        try
        {
            return (Convert.ToHexString(bytes), Convert.ToHexString(SHA256.HashData(bytes)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static string? Digest(string token)
    {
        if (token.Length != TokenSize * 2)
            return null;
        foreach (var character in token)
            if (character is not (>= '0' and <= '9' or >= 'A' and <= 'F'))
                return null;
        var bytes = Convert.FromHexString(token);
        try
        {
            return Convert.ToHexString(SHA256.HashData(bytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
