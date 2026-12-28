using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier.Pipeline;

namespace Frelis.SPO.MiddleTier;

/// <summary>The setup of a middle-tier server for <c>AddSpoMiddleTier</c> (D-164, card P1.F26.7).</summary>
/// <remarks>
/// <para>Experimental (D-64). Fail closed: only entities named by <see cref="Expose{T}(SpoRemoteAccess)"/> are reachable, and only for
/// the operations given; <see cref="MapIdentity"/> is required; every request needs an authenticated user unless
/// <see cref="AllowAnonymousInDevelopment"/> is set in the Development environment.</para>
/// <para>The limits are checked before any database work; a request past one is refused with the limit's name. They also travel to the
/// client in the session answer.</para>
/// </remarks>
public sealed class SpoMiddleTierOptions
{
    private readonly Dictionary<Type, SpoRemoteAccess> exposed = [];
    private readonly Dictionary<string, ServerAction> actions = new(StringComparer.Ordinal);
    private long maxBodyBytes = 4 * 1024 * 1024;
    private int maxChangeSetEntries = 1000;
    private int maxFilterDepth = 16;
    private int maxFilterNodes = 100;
    private int maxInItems = 1000;
    private int maxChangeSetFields = 512;
    private int maxFilterLiteralLength = 1024;
    private int maxPageSize = 1000;
    private int maxIncludeDepth = 3;
    private int maxCompanies = 64;
    private TimeSpan timeout = TimeSpan.FromSeconds(30);
    private TimeSpan requestLogRetention = TimeSpan.FromHours(24);
    private TimeSpan requestLogPurgeInterval = TimeSpan.FromMinutes(15);
    private int maxActionResultBytes = 16 * 1024;
    private TimeSpan cursorLifetime = TimeSpan.FromHours(24);
    private int minSearchTermLength = 3;
    private int maxSearchClauses = 4;
    private int maxSharedItemBytes = SpoRemoteItems.DefaultMaxSharedBytes;
    private TimeSpan fileTimeout = TimeSpan.FromMinutes(10);
    private int maxFileTransfersPerUser = 4;
    private long maxUploadBytes = 128L * 1024 * 1024;
    private int maxPendingUploadsPerUser = 100;
    private int maxFailedCommitsPerUpload = 3;
    private long maxPendingUploadBytesPerUser = 512L * 1024 * 1024;

    /// <summary>Makes an entity reachable for the given operations.</summary>
    /// <typeparam name="T">An entity class of the served model.</typeparam>
    /// <param name="access">The operations allowed. Defaults to <see cref="SpoRemoteAccess.All"/>.</param>
    /// <returns>These options, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="access"/> is empty, contains unknown flags,
    /// or enables search without read access.</exception>
    /// <remarks>Calling it again for the same class replaces its operations. A class that is not in the model is an error when the routes are mapped.</remarks>
    public SpoMiddleTierOptions Expose<T>(SpoRemoteAccess access = SpoRemoteAccess.All)
        where T : SPOLiteObject
    {
        // Search is an addition to reading, never alone (card P1.F26.18).
        if (access == SpoRemoteAccess.None || (access & ~(SpoRemoteAccess.All | SpoRemoteAccess.Search)) != 0
            || ((access & SpoRemoteAccess.Search) != 0 && (access & SpoRemoteAccess.Read) == 0))
            throw new ArgumentOutOfRangeException(nameof(access));
        exposed[typeof(T)] = access;
        return this;
    }

    /// <summary>Maps a named server action on the route <c>action/{name}</c> (card P1.F26.11).</summary>
    /// <typeparam name="TArgs">The arguments: a data transfer type of <paramref name="jsonContext"/>, with no entity class anywhere in it.</typeparam>
    /// <typeparam name="TResult">The result: a data transfer type of <paramref name="jsonContext"/>, with no entity class anywhere in it.</typeparam>
    /// <param name="name">The action's name; matches <c>^[A-Za-z][A-Za-z0-9_.-]{0,63}$</c> and is compared ordinally.</param>
    /// <param name="handler">Runs the action inside one transaction of the request's server ObjectSpace (<see cref="SpoActionContext"/>).</param>
    /// <param name="jsonContext">The application's source-generated JSON context that holds <typeparamref name="TArgs"/> and <typeparamref name="TResult"/>.</param>
    /// <param name="policy">The ASP.NET Core authorization policy a caller must satisfy; required.</param>
    /// <returns>These options, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> or <paramref name="jsonContext"/> is null.</exception>
    /// <exception cref="ArgumentException">The name does not match the pattern, or is mapped already.</exception>
    /// <exception cref="SpoMiddleTierException">No policy (SPO1227), or an argument or result type that is or contains an entity class, or that the
    /// context does not hold (SPO1228).</exception>
    /// <remarks>
    /// <para>Experimental (D-64). A request runs the whole pipeline first (user, model fingerprint, request id, body size, identity, companies, the
    /// request authenticator); then the action is looked up and its policy evaluated with <c>IAuthorizationService</c> against the request's user, and
    /// only then are the arguments read. An unknown action answers exactly as a denied one, 403 <c>SPO1168</c>, so a caller cannot probe for names.
    /// Arguments are read with a depth of at most 32, no duplicate and no unknown member, within <see cref="MaxBodyBytes"/>.</para>
    /// <para>Idempotent through the request log: the action's marker (its name, the SHA-256 of the body and the serialized result) is written inside the
    /// action's transaction. A repeat of the request ID with the same body answers the stored result without running again; with another body it is
    /// <c>SPO1222</c>, and after <c>outcome</c> voided the ID <c>SPO1223</c>. The result is kept for <see cref="RequestLogRetention"/>, so put no secret
    /// in it; a result longer than <see cref="MaxActionResultBytes"/> fails the action (<c>SPO1210</c>) and rolls it back.</para>
    /// <para>The handler's reads and writes run under the caller's row filters and field grants like any server code; the entity allowlist of
    /// <see cref="Expose{T}(SpoRemoteAccess)"/> does not apply to them, since an action is not an entity operation.</para>
    /// </remarks>
    public SpoMiddleTierOptions MapAction<TArgs, TResult>(string name, Func<SpoActionContext, TArgs, CancellationToken, Task<TResult>> handler,
        JsonSerializerContext jsonContext, string policy)
    {
        if (!ServerAction.IsValidName(name))
            throw new ArgumentException(Resources.MiddleTierMessages.ActionNameInvalid, nameof(name));
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(jsonContext);
        if (string.IsNullOrWhiteSpace(policy))
            throw SpoMiddleTierException.NoActionPolicy(name);
        if (actions.ContainsKey(name))
            throw new ArgumentException(Resources.MiddleTierMessages.ActionNameMapped(name), nameof(name));
        actions[name] = new ServerAction<TArgs, TResult>(name, policy, handler, jsonContext);
        return this;
    }

    /// <summary>Builds the identity of a request from the validated user; required.</summary>
    /// <param name="map">Called once per request after authentication; returns the identity, or null to refuse the request.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>Tenant and companies come only from here, never from a request field. Calling it again replaces the earlier function.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is null.</exception>
    public SpoMiddleTierOptions MapIdentity(Func<ClaimsPrincipal, SpoRemoteIdentity?> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        IdentityMap = map;
        return this;
    }

    /// <summary>Lets unauthenticated requests through, in the Development environment only; elsewhere the server does not start.</summary>
    /// <returns>These options, for chaining.</returns>
    /// <remarks><see cref="MapIdentity"/> still runs and gets the anonymous user; an identity without a user id is still refused.</remarks>
    public SpoMiddleTierOptions AllowAnonymousInDevelopment()
    {
        AnonymousInDevelopment = true;
        return this;
    }

    /// <summary>A check of the application that may refuse a request after its identity is built and before any ObjectSpace work.</summary>
    /// <param name="authenticate">Returns false to refuse the request, for example for a device the application does not trust.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>Calling it again replaces the earlier function.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="authenticate"/> is null.</exception>
    public SpoMiddleTierOptions UseRequestAuthenticator(Func<HttpContext, SpoRemoteIdentity, CancellationToken, ValueTask<bool>> authenticate)
    {
        ArgumentNullException.ThrowIfNull(authenticate);
        Authenticator = authenticate;
        return this;
    }

    /// <summary>
    /// Adds the application's own items to the execution context of every request (card P1.F26.45), for example the signed-in user's permissions,
    /// so that hooks, query filters and actions read them with <see cref="ISpoExecutionContext.TryGetItem{T}"/> as in a local application.
    /// </summary>
    /// <param name="items">Called once per request; sets the items on the <see cref="SpoContextItemsRequest"/>.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>
    /// <para>Experimental (D-64). The server is the authority: it builds the items from the authenticated user and nothing in a request carries one.
    /// An item set with <see cref="SpoContextItemsRequest.SetItem"/> stays on the server; one set with
    /// <see cref="SpoContextItemsRequest.SetSharedItem"/> also reaches the client's context through the <c>session</c> answer, so a client hook can
    /// refuse early. The client's copy is advisory: the server runs its hooks again with its own items.</para>
    /// <para>The function runs on every request that passed all checks (user, model, request id, identity, companies, the request authenticator,
    /// body, limits, allowlist), under the request's timeout, before the operation: keep it fast and cache what it reads. It does not run for
    /// <c>outcome</c> without a company in company mode, which reads no row, nor for the ping. A failure fails the request (<c>SPO1225</c>;
    /// <c>SPO1245</c> or <c>SPO1246</c> for a refused item) before any database work of the operation. A repeat of a commit or action answered
    /// from the request log is not checked against changed items.</para>
    /// <para>The items decide what the server's rules allow, so the function is part of the application's trusted code. Calling it again replaces
    /// the earlier function.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
    public SpoMiddleTierOptions UseContextItems(Func<SpoContextItemsRequest, CancellationToken, ValueTask> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        ContextItems = items;
        return this;
    }

    /// <summary>The largest total of the shared context items of one request, in UTF-8 bytes of their JSON; 64 KiB by default.</summary>
    /// <remarks>Experimental (D-64). Past it <see cref="SpoContextItemsRequest.SetSharedItem"/> throws <c>SPO1246</c>. Server-only items are not counted. Must be positive.</remarks>
    public int MaxSharedItemBytes
    {
        get => maxSharedItemBytes;
        set => maxSharedItemBytes = Positive(value);
    }

    /// <summary>The largest request body, in bytes; 4 MiB by default.</summary>
    public long MaxBodyBytes
    {
        get => maxBodyBytes;
        set => maxBodyBytes = Positive(value);
    }

    /// <summary>The most entries of one change set; 1 000 by default.</summary>
    public int MaxChangeSetEntries
    {
        get => maxChangeSetEntries;
        set => maxChangeSetEntries = Positive(value);
    }

    /// <summary>The deepest nesting of a filter; 16 by default.</summary>
    public int MaxFilterDepth
    {
        get => maxFilterDepth;
        set => maxFilterDepth = Positive(value);
    }

    /// <summary>The most nodes of a filter; 100 by default.</summary>
    public int MaxFilterNodes
    {
        get => maxFilterNodes;
        set => maxFilterNodes = Positive(value);
    }

    /// <summary>The most values of one list in a request: an <c>In</c> list of a filter, the keys of a load or refresh (a refresh also at most <see cref="MaxPageSize"/>); 1 000 by default. The includes, sort keys and selected paths of a query have fixed bounds of their own (16, 8 and 64).</summary>
    public int MaxInItems
    {
        get => maxInItems;
        set => maxInItems = Positive(value);
    }

    /// <summary>The most fields one insert or update entry of a change set may carry; 512 by default.</summary>
    /// <remarks>Experimental (D-64). Checked with the other structural limits, before the fields are looked up in the model.</remarks>
    public int MaxChangeSetFields
    {
        get => maxChangeSetFields;
        set => maxChangeSetFields = Positive(value);
    }

    /// <summary>The longest literal of a filter, in UTF-8 bytes of its JSON token without the quotes of a string; 1 024 by default.</summary>
    /// <remarks>Experimental (D-64). A filter with a longer literal is refused with the limit error before any database work.</remarks>
    public int MaxFilterLiteralLength
    {
        get => maxFilterLiteralLength;
        set => maxFilterLiteralLength = Positive(value);
    }

    /// <summary>The most rows one answer may carry, the rows of its loads and includes counted with the query's own; 1 000 by default.</summary>
    /// <remarks>
    /// There is no default page size: a query without a page size reads up to this many rows and fails with the limit error when there are more,
    /// never a silently shorter list. A query may ask for one row more than this (<c>ToPage</c> reads one row ahead to tell whether a next page
    /// exists). A load or include that would pass the budget fails the same way. Must be less than <see cref="int.MaxValue"/>.
    /// </remarks>
    public int MaxPageSize
    {
        get => maxPageSize;
        set => maxPageSize = value < int.MaxValue ? Positive(value) : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>The longest include path; 3 by default.</summary>
    public int MaxIncludeDepth
    {
        get => maxIncludeDepth;
        set => maxIncludeDepth = Positive(value);
    }

    /// <summary>The most companies one request may select; 64 by default.</summary>
    public int MaxCompanies
    {
        get => maxCompanies;
        set => maxCompanies = Positive(value);
    }

    /// <summary>How long a request may run before it is cancelled. Defaults to 30 seconds.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero, negative or longer than one hour.</exception>
    public TimeSpan Timeout
    {
        get => timeout;
        set => timeout = value > TimeSpan.Zero && value <= TimeSpan.FromHours(1) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>How long commit and action markers are kept in the request log. Defaults to 24 hours.</summary>
    /// <remarks>
    /// Within this time a repeated request id answers from its marker instead of writing again, and <c>outcome</c> answers for it. A marker older
    /// than this (plus the hour a request id may run ahead of the server's clock) is purged on <see cref="RequestLogPurgeInterval"/>. A commit or action whose request id (a UUIDv7) is older than this is refused with
    /// <c>SPO1239</c>, so an id never runs twice because its marker is gone. Must be positive.
    /// </remarks>
    public TimeSpan RequestLogRetention
    {
        get => requestLogRetention;
        set => requestLogRetention = Positive(value);
    }

    /// <summary>The shortest term of a <c>Contains</c> or <c>EndsWith</c> match on an entity exposed with <see cref="SpoRemoteAccess.Search"/>, in characters; 3 by default.</summary>
    /// <remarks>Experimental (D-64). A shorter term answers <c>SPO1220</c> before any database work. Must be positive.</remarks>
    public int MinSearchTermLength
    {
        get => minSearchTermLength;
        set => minSearchTermLength = Positive(value);
    }

    /// <summary>The most <c>Contains</c> and <c>EndsWith</c> matches one filter may hold; 4 by default.</summary>
    /// <remarks>Experimental (D-64). Past it the request answers the limit error (<c>SPO1210</c>, <c>MaxSearchClauses</c>). Must be positive.</remarks>
    public int MaxSearchClauses
    {
        get => maxSearchClauses;
        set => maxSearchClauses = Positive(value);
    }

    /// <summary>How long a keyset cursor the middle tier issued stays valid; 24 hours by default (card P1.F26.17).</summary>
    /// <remarks>
    /// Experimental (D-64). A cursor carries the time it was issued (signed with it); one older than this answers the cursor-expired error
    /// (<c>SPO1283</c>). Measured on the <see cref="TimeProvider"/> of the service provider. Must be positive.
    /// </remarks>
    public TimeSpan CursorLifetime
    {
        get => cursorLifetime;
        set => cursorLifetime = Positive(value);
    }

    /// <summary>How often markers past <see cref="RequestLogRetention"/> are purged from the request log; 15 minutes by default.</summary>
    /// <remarks>The purge runs in a hosted background service on the model's clock, in bounded batches. Must be positive.</remarks>
    public TimeSpan RequestLogPurgeInterval
    {
        get => requestLogPurgeInterval;
        set => requestLogPurgeInterval = Positive(value);
    }

    /// <summary>The longest serialized result of a named server action, in UTF-8 bytes; 16 KiB by default.</summary>
    /// <remarks>
    /// Experimental (D-64). The result is stored in the request log so that a repeat can answer it; a longer result fails the action with
    /// <c>SPO1210</c> naming this option and rolls it back, so a result is never silently dropped. Must be positive.
    /// </remarks>
    public int MaxActionResultBytes
    {
        get => maxActionResultBytes;
        set => maxActionResultBytes = Positive(value);
    }

    /// <summary>The longest one <c>file</c> request may take, its content included; 10 minutes by default, at most a day.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Not positive, or longer than a day.</exception>
    public TimeSpan FileTimeout
    {
        get => fileTimeout;
        set => fileTimeout = value > TimeSpan.Zero && value <= TimeSpan.FromDays(1) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>The most file contents one user may be transferring at the same time on this server instance; 4 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Not positive.</exception>
    public int MaxFileTransfersPerUser
    {
        get => maxFileTransfersPerUser;
        set => maxFileTransfersPerUser = Positive(value);
    }

    /// <summary>The largest content of one uploaded file; 128 MiB by default. The limits of the model and its stores can only narrow it.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Not positive.</exception>
    public long MaxUploadBytes
    {
        get => maxUploadBytes;
        set => maxUploadBytes = Positive(value);
    }

    /// <summary>The most uploads of one user that wait for a commit to claim them; 100 by default.</summary>
    /// <remarks>Uploads that arrive at the same time are checked each on its own, so a user can pass this by the transfers running.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">Not positive.</exception>
    public int MaxPendingUploadsPerUser
    {
        get => maxPendingUploadsPerUser;
        set => maxPendingUploadsPerUser = Positive(value);
    }

    /// <summary>The most bytes the uploads of one user that wait for a commit may hold together; 512 MiB by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Not positive.</exception>
    public long MaxPendingUploadBytesPerUser
    {
        get => maxPendingUploadBytesPerUser;
        set => maxPendingUploadBytesPerUser = Positive(value);
    }

    /// <summary>
    /// The most commits that use one upload and fail for good before the server consumes the upload (its row and staged bytes are deleted) and a
    /// later commit that names it is answered like an upload that is not there; 3 by default.
    /// </summary>
    /// <remarks>
    /// Without it, a caller could make the server read, stage and delete the content of one upload again and again until the upload expires.
    /// A commit that fails after its upload was taken out counts; a commit whose outcome is uncertain, one that is cancelled before the
    /// content is written, and one that succeeds do not. The count is kept outside the failed transaction. Commits that fail at the same
    /// time may be counted as one.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Not positive.</exception>
    public int MaxFailedCommitsPerUpload
    {
        get => maxFailedCommitsPerUpload;
        set => maxFailedCommitsPerUpload = Positive(value);
    }

    // How long an upload can be claimed; configurable with a later card.
    internal TimeSpan UploadLifetime { get; set; } = TimeSpan.FromHours(1);

    internal IReadOnlyDictionary<Type, SpoRemoteAccess> Exposed => exposed;

    internal IReadOnlyDictionary<string, ServerAction> Actions => actions;

    internal Func<ClaimsPrincipal, SpoRemoteIdentity?>? IdentityMap { get; private set; }

    internal bool AnonymousInDevelopment { get; private set; }

    internal Func<HttpContext, SpoRemoteIdentity, CancellationToken, ValueTask<bool>>? Authenticator { get; private set; }

    internal Func<SpoContextItemsRequest, CancellationToken, ValueTask>? ContextItems { get; private set; }

    private static TimeSpan Positive(TimeSpan value) => value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value));

    private static T Positive<T>(T value)
        where T : System.Numerics.INumber<T> =>
        value > T.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value));
}
