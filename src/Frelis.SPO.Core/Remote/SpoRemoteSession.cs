namespace Frelis.SPO.Core.Remote;

/// <summary>The body of the <c>session</c> route; the company selection travels in its header, so the body has no members (D-164).</summary>
/// <remarks>A body with any member, for example a tenant, is refused: tenant and companies never come from a request field.</remarks>
internal sealed record SpoRemoteSessionRequest;

/// <summary>The answer of the <c>session</c> route: the sealed context the server built from the identity, and its limits (D-164).</summary>
internal sealed record SpoRemoteSession
{
    public required string UserId { get; init; }

    public required IReadOnlyList<string> Roles { get; init; }

    public Guid? TenantId { get; init; }

    /// <summary>Every company the identity may use.</summary>
    public required IReadOnlyList<Guid> AllowedCompanyIds { get; init; }

    /// <summary>The selection of this ObjectSpace, checked against <see cref="AllowedCompanyIds"/>; the first is the current company.</summary>
    public required IReadOnlyList<Guid> CompanyIds { get; init; }

    public required SpoRemoteLimits Limits { get; init; }

    /// <summary>The application items the server shares with the client (card P1.F26.45); null when there are none.</summary>
    /// <remarks>The client's copy is advisory: no request carries it back, and the server builds its own for every request.</remarks>
    public IReadOnlyList<SpoRemoteItem>? Items { get; init; }
}

/// <summary>The server's limits, so a client can stay inside them before it sends (D-164; the server checks them anyway).</summary>
internal sealed record SpoRemoteLimits
{
    public required long MaxBodyBytes { get; init; }

    public required int MaxChangeSetEntries { get; init; }

    public required int MaxFilterDepth { get; init; }

    public required int MaxFilterNodes { get; init; }

    public required int MaxInItems { get; init; }

    /// <summary>The most fields of one insert or update entry.</summary>
    public required int MaxChangeSetFields { get; init; }

    /// <summary>The longest filter literal, in UTF-8 bytes.</summary>
    public required int MaxFilterLiteralLength { get; init; }

    /// <summary>The most rows of one answer, loads and includes counted; a query may ask for one more (the look-ahead row of a page). No default page size exists.</summary>
    public required int MaxPageSize { get; init; }

    public required int MaxIncludeDepth { get; init; }

    public required int TimeoutSeconds { get; init; }
}
