using Microsoft.AspNetCore.Http;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>
/// A request that passed the pipeline's checks: its route, identity, context (with the application items of the hook, card P1.F26.45), selection,
/// parsed body and, for a commit, the body's hash; and the items shared with the client.
/// </summary>
/// <remarks><see cref="BodyHash"/> is the lowercase hex SHA-256 of the raw body bytes of a <c>commit</c> or a named action (the request log's replay check); null for other routes.</remarks>
internal sealed record RemoteRequest(
    HttpContext Http,
    RemoteRoute Route,
    string? ActionName,
    Guid RequestId,
    SpoRemoteIdentity Identity,
    ISpoExecutionContext Context,
    IReadOnlyList<Guid> CompanyIds,
    object Body,
    string? BodyHash = null,
    IReadOnlyList<SpoRemoteItem>? SharedItems = null,
    bool OutcomeStatusOnly = false,
    SpoFilter? Filter = null);
