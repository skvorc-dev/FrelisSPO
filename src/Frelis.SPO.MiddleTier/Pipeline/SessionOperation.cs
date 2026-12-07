using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>The <c>session</c> route: the sealed context the server built from the identity, the items shared with the client and the server's limits (D-164).</summary>
internal static class SessionOperation
{
    public static Func<RemoteRequest, CancellationToken, ValueTask<byte[]>> For(SpoMiddleTierOptions options)
    {
        var limits = new SpoRemoteLimits
        {
            MaxBodyBytes = options.MaxBodyBytes,
            MaxChangeSetEntries = options.MaxChangeSetEntries,
            MaxFilterDepth = options.MaxFilterDepth,
            MaxFilterNodes = options.MaxFilterNodes,
            MaxInItems = options.MaxInItems,
            MaxChangeSetFields = options.MaxChangeSetFields,
            MaxFilterLiteralLength = options.MaxFilterLiteralLength,
            MaxPageSize = options.MaxPageSize,
            MaxIncludeDepth = options.MaxIncludeDepth,
            TimeoutSeconds = (int)Math.Ceiling(options.Timeout.TotalSeconds),
        };
        return (request, _) => ValueTask.FromResult(SpoWireJson.Write(new SpoRemoteSession
        {
            // Safe: the pipeline refuses an identity without a user id.
            UserId = request.Identity.UserId!,
            Roles = [.. request.Identity.Roles.Order(StringComparer.Ordinal)],
            TenantId = request.Identity.TenantId,
            AllowedCompanyIds = [.. request.Identity.AllowedCompanyIds],
            CompanyIds = request.CompanyIds,
            Limits = limits,
            Items = request.SharedItems,
        }, SpoWireJsonContext.Default.SpoRemoteSession));
    }
}
