using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Hosting;

namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>
/// Every middle-tier request, in this order (D-164, card P1.F26.7): authenticated user → protocol version (the route) → model fingerprint →
/// request id → <c>MapIdentity</c> → company selection → the context the model needs (a tenant in tenant mode, a company in company mode) →
/// the application's request authenticator → body size and shape → structural limits → allowlist → the application's context items (card
/// P1.F26.45) → operation. Each refusal is the error envelope with its code, before any ObjectSpace of the request exists. A named server action (card P1.F26.11) reads only the raw body, bounded, at the body step;
/// after the authenticator its name is looked up and its policy evaluated, and only then are its arguments parsed.
/// </summary>
/// <remarks>
/// The request's token is linked to the client's connection and to the timeout; it is set on the scope with the mapped context
/// (<see cref="SpoScopeOverride"/>), so the scoped ObjectSpace of an operation runs under that identity and is cancelled with the request.
/// Every exception ends as an envelope (card P1.F26.19): a known one by its code only, any other as the generic <c>SPO1225</c> (500) and a log
/// entry on the server, which has the exception's types, code and stack but no message (card P1.INNER). No answer carries a message, a CLR, table or column name, SQL, a value or a stack trace.
/// </remarks>
internal sealed class RemotePipeline(SpoMiddleTierOptions options, RemoteOperations operations, RemoteAllowlist allowlist, string fingerprint, Operations.PathCheck check,
    Core.Model.SpoModelDefinition definition, Operations.FileOperation files)
{
    // Card P1.INNER: the exception itself is never handed to the logger, which would write its messages; see FailureLog.
    private static readonly Action<ILogger, string, string, string, Exception?> RequestFailed = LoggerMessage.Define<string, string, string>(
        LogLevel.Error, new EventId(2, "RequestFailed"),
        "A middle-tier request failed on the server; the client got the generic error SPO1225. Exception {ExceptionType}, code {ErrorCode}.\n{StackTrace}");
    private static readonly Action<ILogger, string, string, string, Exception?> ItemRefused = LoggerMessage.Define<string, string, string>(
        LogLevel.Error, new EventId(3, "ContextItemRefused"),
        "The middle-tier context items hook refused an item. The client received {Code}. Exception {ExceptionType}.\n{StackTrace}");

    internal string Fingerprint => fingerprint;

    public async Task HandleAsync(HttpContext http, RemoteRoute route)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        // Card P1.F5d.10: content is streamed at the pace of the connection, so the file routes have their own time.
        timeout.CancelAfter(route is RemoteRoute.File or RemoteRoute.Upload ? options.FileTimeout : options.Timeout);
        try
        {
            var request = await AcceptAsync(http, route, timeout.Token).ConfigureAwait(false);
            if (!request.OutcomeStatusOnly)
                http.RequestServices.GetRequiredService<SpoScopeOverride>().Set(request.Context, timeout.Token);
            if (route == RemoteRoute.File)
            {
                await files.DownloadAsync(request, timeout.Token).ConfigureAwait(false);
                return;
            }
            var operation = route == RemoteRoute.Upload ? files.UploadAsync
                : operations.Find(route) ?? throw RemoteError.Of(StatusCodes.Status501NotImplemented, RemoteErrorCodes.OperationNotAvailable);
            var answer = await operation(request, timeout.Token).ConfigureAwait(false);
            if (!request.OutcomeStatusOnly && definition.Options.ContextAdmission is Core.Model.ISpoPermissionSnapshotProvider snapshots
                && snapshots.ObservedSecurityVersion(request.Context) is { } securityVersion)
                http.Response.Headers[SpoWireProtocol.SecurityVersionHeader] = securityVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
            http.Response.StatusCode = StatusCodes.Status200OK;
            http.Response.ContentType = SpoWireProtocol.MediaType;
            await http.Response.Body.WriteAsync(answer, http.RequestAborted).ConfigureAwait(false);
        }
        catch (RemoteError error)
        {
            await WriteErrorAsync(http, error.Status, error.Envelope).ConfigureAwait(false);
        }
        // Card P1.F26.45: an application hook set a refused item. The client gets the code and the server logs sanitized details.
        catch (SpoMiddleTierException refused) when (refused.Code is SpoMiddleTierException.ContextItemInvalid or SpoMiddleTierException.SharedItemsTooLarge)
        {
            if (http.RequestServices.GetService<ILoggerFactory>() is { } loggers)
                ItemRefused(loggers.CreateLogger(LogCategory), refused.Code, FailureLog.Types(refused), FailureLog.Stack(refused), null);
            await WriteErrorAsync(http, StatusCodes.Status500InternalServerError, new SpoWireError { Code = refused.Code }).ConfigureAwait(false);
        }
        catch (Exception failure) when (Operations.ReadErrors.Map(failure, definition, allowlist, () => ServedModel(http)) is { } mapped)
        {
            await WriteErrorAsync(http, mapped.Status, mapped.Envelope).ConfigureAwait(false);
        }
        catch (OverflowException) when (route == RemoteRoute.Scalar)
        {
            // A count past int or a sum past its type: a local ObjectSpace throws OverflowException, which the code lets the client rethrow.
            await WriteErrorAsync(http, StatusCodes.Status400BadRequest, new SpoWireError { Code = RemoteErrorCodes.ScalarOverflow }).ConfigureAwait(false);
        }
        catch (SpoWireException)
        {
            await WriteErrorAsync(http, StatusCodes.Status400BadRequest, new SpoWireError { Code = RemoteErrorCodes.Malformed }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !http.RequestAborted.IsCancellationRequested)
        {
            await WriteErrorAsync(http, StatusCodes.Status504GatewayTimeout, new SpoWireError { Code = RemoteErrorCodes.Timeout }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            // The client is gone: nobody reads an answer.
        }
        catch (Exception failure)
        {
            // Fail closed: what the server does not describe stays on the server. The log has its types and stack; the answer only the generic code.
            if (http.RequestServices.GetService<ILoggerFactory>() is { } loggers)
                RequestFailed(loggers.CreateLogger(LogCategory), FailureLog.Types(failure), FailureLog.Code(failure), FailureLog.Stack(failure), null);
            await WriteErrorAsync(http, StatusCodes.Status500InternalServerError, new SpoWireError { Code = RemoteErrorCodes.ServerFailure }).ConfigureAwait(false);
        }
    }

    // The model of the request's ObjectSpace (the operation has already made it), asked only to name the column of a value error (card P1.F26.22).
    private static Core.Model.SpoModel? ServedModel(HttpContext http) =>
        (http.RequestServices.GetService<ISpoObjectSpace>() as Core.ObjectSpace.SpoObjectSpace)?.Model;

    /// <summary>The log category of the server failures the pipeline answers with the generic code.</summary>
    internal const string LogCategory = "Frelis.SPO.MiddleTier";

    /// <summary>
    /// A route under the base that this server does not serve: another protocol version, another route or another method. Without an authenticated
    /// user it answers 401 like every route, so the routes a server serves are not told to an anonymous caller.
    /// </summary>
    public Task UnknownAsync(HttpContext http) =>
        !Authenticated(http)
            ? WriteErrorAsync(http, StatusCodes.Status401Unauthorized, new SpoWireError { Code = RemoteErrorCodes.AuthenticationRequired })
            : WriteErrorAsync(http, StatusCodes.Status404NotFound, new SpoWireError
            {
                Code = RemoteErrorCodes.RouteUnknown,
                Reason = SpoWireProtocol.VersionMismatchReason(http.Request.RouteValues["rest"] as string),
            });

    // The request log keeps a marker for RequestLogRetention plus RequestIdFutureSkew (the age is read on the system clock, which made the id), so an id is answered from a marker or applied once, and it must not
    // outlive its marker: a commit or action id whose own time (UUIDv7) is older than the retention, and any id far ahead of the clock, is
    // refused (SPO1239) before anything runs. A marker already there for an old id is not consulted: the refusal is the same on every day.
    private void RefuseUnfreshRequestId(RemoteRoute route, Guid requestId)
    {
        if (route is not (RemoteRoute.Commit or RemoteRoute.Action or RemoteRoute.Outcome))
            return; // only these routes are keyed by the request log
        var now = TimeProvider.System.GetUtcNow(); // the clock that made the id, not a model clock a test or an application may have set
        var milliseconds = MillisecondsOf(requestId);
        // Compared as a number first: a time past the last date a DateTimeOffset holds (up to 2^48 - 1 ms) is far ahead, not a failure.
        if (milliseconds > (now + RequestIdFutureSkew).ToUnixTimeMilliseconds())
            throw RemoteError.Of(StatusCodes.Status400BadRequest, RemoteErrorCodes.RequestIdNotFresh);
        // An outcome asks for a marker first, which may still be there; without one an old id is refused too (CommitOperation).
        if (route != RemoteRoute.Outcome && OutlivesItsMarker(requestId, options.RequestLogRetention))
            throw RemoteError.Of(StatusCodes.Status400BadRequest, RemoteErrorCodes.RequestIdNotFresh);
    }

    /// <summary>Whether a request id is older than the retention of the request log, so that its marker may be gone.</summary>
    internal static bool OutlivesItsMarker(Guid requestId, TimeSpan retention) =>
        MillisecondsOf(requestId) < (TimeProvider.System.GetUtcNow() - retention).ToUnixTimeMilliseconds();

    private static long MillisecondsOf(Guid requestId)
    {
        var bytes = requestId.ToByteArray(bigEndian: true);
        return ((long)bytes[0] << 40) | ((long)bytes[1] << 32) | ((long)bytes[2] << 24) | ((long)bytes[3] << 16) | ((long)bytes[4] << 8) | bytes[5];
    }

    /// <summary>
    /// How far ahead of the server's clock a request id may be. Clients on a phone or offline may run a clock ahead; an hour is more than any
    /// honest one and far less than the retention. The request log keeps a marker this much longer than the retention, so an id made ahead
    /// of the clock is never fresh after its marker is purged.
    /// </summary>
    internal static readonly TimeSpan RequestIdFutureSkew = TimeSpan.FromHours(1);

    private bool Authenticated(HttpContext http) => http.User.Identity?.IsAuthenticated == true || options.AnonymousInDevelopment;

    private async Task<RemoteRequest> AcceptAsync(HttpContext http, RemoteRoute route, CancellationToken cancellationToken)
    {
        if (!Authenticated(http))
            throw RemoteError.Of(StatusCodes.Status401Unauthorized, RemoteErrorCodes.AuthenticationRequired);

        var headers = http.Request.Headers;
        if (!string.Equals(headers[SpoWireProtocol.ModelHeader].ToString(), fingerprint, StringComparison.Ordinal))
            throw RemoteError.Of(StatusCodes.Status409Conflict, RemoteErrorCodes.ModelMismatch);
        if (!SpoWireProtocol.TryParseRequestId(headers[SpoWireProtocol.RequestHeader].ToString(), out var requestId))
            throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
        RefuseUnfreshRequestId(route, requestId);

        // Card P1.F26.27: the caller is mapped and vetted before any body byte is parsed, so a rejected caller with a malformed body gets 403, not 400.
        var identity = Identity(http);
        var companies = Companies(headers[SpoWireProtocol.CompaniesHeader].ToString(), identity);
        RequireModelContext(route, identity, companies);
        // The outcome route without a company in company mode reads a marker by its key, never a row; its ObjectSpace needs some company, so it
        // gets the one no company has, under which no application row is visible.
        var selected = route == RemoteRoute.Outcome && companies.Length == 0 && definition.Options.CompanyMode ? [Operations.RequestLog.NoScope] : companies;
        ISpoExecutionContext context;
        var outcomeStatusOnly = false;
        if (definition.Options.ContextAdmission is { } admission)
        {
            var sealedResult = await admission.SealRemoteAsync(identity.UserId!, identity.TenantId, identity.Roles,
                identity.AllowedCompanyIds, selected, allowEmptyCompany: route == RemoteRoute.Outcome && companies.Length == 0, identity.SecurityStamp, cancellationToken).ConfigureAwait(false);
            if (sealedResult.CompanyNotAllowed)
                throw RemoteError.Of(StatusCodes.Status403Forbidden, RemoteErrorCodes.CompanyNotAllowed);
            if (sealedResult.Context is { } sealedContext)
                context = sealedContext;
            else if (route == RemoteRoute.Outcome && await admission.CanReadLockedOutcomeAsync(identity.UserId!, identity.TenantId, cancellationToken).ConfigureAwait(false))
            {
                // No sealed execution context or scoped application ObjectSpace is issued for this status-only operation.
                outcomeStatusOnly = true;
                context = Context(identity, selected);
            }
            else
                throw RemoteError.Of(StatusCodes.Status403Forbidden, RemoteErrorCodes.IdentityRefused);
        }
        else
        {
            context = Context(identity, selected);
        }

        if (options.Authenticator is { } authenticate && !await authenticate(http, identity, cancellationToken).ConfigureAwait(false))
            throw RemoteError.Of(StatusCodes.Status403Forbidden, RemoteErrorCodes.RequestRejected);

        var (parsed, bytes) = await ReadBodyAsync(http, route, cancellationToken).ConfigureAwait(false);
        var body = parsed;
        // A change set names its request id twice: the header and the body must agree, or the request log could key a marker by one and answer the other.
        if (body is SpoChangeSet set && set.RequestId != requestId)
            throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
        // The id an outcome asks about keys a marker as a commit's does, so it passes the same check (card P1.F26.20): a UUIDv7, never Guid.Empty.
        if (body is SpoRemoteOutcomeRequest outcome && !SpoWireProtocol.TryParseRequestId(outcome.RequestId.ToString("D", System.Globalization.CultureInfo.InvariantCulture), out _))
            throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
        if (body is SpoRemoteOutcomeRequest asked)
            RefuseUnfreshRequestId(route, asked.RequestId);
        RequestLimits.Check(body, options);

        string? action = null;
        if (route == RemoteRoute.Action)
        {
            var named = await AuthorizeActionAsync(http).ConfigureAwait(false);
            action = named.Name;
            RefuseLoneSurrogate(bytes);
            body = new ActionCall(named, named.Read(bytes));
        }
        allowlist.RequireNamed(body);
        var filter = check.Check(body);
        var hash = route is RemoteRoute.Commit or RemoteRoute.Action ? ReplayHash(bytes, companies) : null;
        // Card P1.F26.45: the items come after every check, so a refused request never runs the application's function. The outcome route without a
        // company in company mode reads no row and is the way to settle a lost commit, so it does not depend on the function.
        IReadOnlyList<SpoRemoteItem>? shared = null;
        if (!outcomeStatusOnly && options.ContextItems is { } enrich && !(route == RemoteRoute.Outcome && definition.Options.CompanyMode && companies.Length == 0))
        {
            (var items, shared) = await ItemsAsync(http, enrich, identity, companies, context, options.MaxSharedItemBytes, cancellationToken)
                .ConfigureAwait(false);
            if (items.Count > 0)
                context = WithItems(context, identity, companies, items);
        }
        return new RemoteRequest(http, route, action, requestId, identity, context, companies, body, hash, shared, outcomeStatusOnly, filter);
    }

    // The function runs in a scope of its own, whose ObjectSpace has the caller's context without items: what it resolves there can never become
    // the request's ObjectSpace. The scope ends with the call. A failure of the function is the generic error, whatever its type: it is not the
    // operation's, so it is never answered as one.
    private static async Task<(FrozenDictionary<string, object?> Items, IReadOnlyList<SpoRemoteItem>? Shared)> ItemsAsync(HttpContext http,
        Func<SpoContextItemsRequest, CancellationToken, ValueTask> enrich, SpoRemoteIdentity identity, Guid[] companies, ISpoExecutionContext context,
        int maxSharedBytes, CancellationToken cancellationToken)
    {
        var scope = http.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var scoped = scope.ServiceProvider.GetRequiredService<SpoScopeOverride>();
            scoped.Set(context, cancellationToken);
            scoped.ServerSide = true;
            var request = new SpoContextItemsRequest(identity, Array.AsReadOnly([.. companies]), http.User, scope.ServiceProvider, maxSharedBytes);
            try
            {
                await enrich(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is not (OperationCanceledException or SpoMiddleTierException))
            {
                throw new InvalidOperationException("The context items hook of the middle tier failed.", failure);
            }
            finally
            {
                request.Close();
            }
            return (request.Items(), request.Shared());
        }
    }

    // A model with security takes only the context its security service sealed, so the items are added to that context; any other model gets the
    // context the pipeline builds itself, with the items.
    private ISpoExecutionContext WithItems(ISpoExecutionContext context, SpoRemoteIdentity identity, Guid[] companies, FrozenDictionary<string, object?> items)
    {
        if (definition.Options.ContextAdmission is null)
            return Context(identity, companies, items);
        return context is Core.Model.ISpoApplicationItemsContext sealedContext
            ? sealedContext.WithApplicationItems(items)
            : throw new InvalidOperationException("The sealed context of the model takes no application items.");
    }

    // The replay hash covers the body and the formatted company list (card P1.F26.26): the same id and body under other companies is another request,
    // whose rows and rules are other ones. A marker written before this card holds the body-only hash, so its repeat is SPO1222 (the log keeps markers
    // only for the retention period, and the middle tier has no release yet).
    internal static string ReplayHash(byte[] body, IReadOnlyList<Guid> companies)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(body);
        hash.AppendData([0]);
        hash.AppendData(System.Text.Encoding.ASCII.GetBytes(SpoWireProtocol.FormatCompanies(companies)));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    // Card P1.F26.11: an invalid name, an unknown action and a caller outside the action's policy answer the same 403 SPO1168, before the arguments are
    // read, so neither the names a server maps nor the shape of their arguments can be probed from outside a policy.
    private async Task<ServerAction> AuthorizeActionAsync(HttpContext http)
    {
        var name = http.Request.RouteValues["name"] as string;
        if (!ServerAction.IsValidName(name) || !options.Actions.TryGetValue(name, out var action))
            throw RemoteError.Of(StatusCodes.Status403Forbidden, Operations.ReadErrors.AccessDenied);
        var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
        var result = await authorization.AuthorizeAsync(http.User, null, action.Policy).ConfigureAwait(false);
        if (!result.Succeeded)
            throw RemoteError.Of(StatusCodes.Status403Forbidden, Operations.ReadErrors.AccessDenied);
        return action;
    }

    private SpoRemoteIdentity Identity(HttpContext http)
    {
        // Safe: AddSpoMiddleTier refuses a setup without MapIdentity.
        var identity = options.IdentityMap!(http.User);
        if (identity is null || string.IsNullOrWhiteSpace(identity.UserId) || identity.TenantId == Guid.Empty
            || identity.Roles is null || identity.Roles.Any(string.IsNullOrWhiteSpace)
            || identity.AllowedCompanyIds is null || identity.AllowedCompanyIds.Contains(Guid.Empty))
            throw RemoteError.Of(StatusCodes.Status403Forbidden, RemoteErrorCodes.IdentityRefused);
        return identity;
    }

    private Guid[] Companies(string header, SpoRemoteIdentity identity)
    {
        if (header.AsSpan().Count(',') >= options.MaxCompanies)
            throw RemoteError.Limit(StatusCodes.Status400BadRequest, nameof(SpoMiddleTierOptions.MaxCompanies));
        var companies = SpoWireProtocol.ParseCompanies(header, options.MaxCompanies);
        foreach (var company in companies)
            if (!identity.AllowedCompanyIds.Contains(company))
                throw RemoteError.Of(StatusCodes.Status403Forbidden, RemoteErrorCodes.CompanyNotAllowed);
        return companies;
    }

    // The context the model needs before any ObjectSpace can exist (SPO1144, SPO1145), refused here so no ObjectSpace is ever asked for one
    // without it. The session route has no ObjectSpace: it answers the allowed companies, so a client can choose before it reads or writes.
    private void RequireModelContext(RemoteRoute route, SpoRemoteIdentity identity, Guid[] companies)
    {
        if (definition.Options.TenantMode && identity.TenantId is null)
            throw RemoteError.Of(StatusCodes.Status403Forbidden, SpoExecutionContextException.TenantMissingCode);
        // The outcome route reads a marker by its key (tenant, user, request id) and sends no row without a company, so it needs none (card P1.F26.26).
        if (definition.Options.CompanyMode && companies.Length == 0 && route is not (RemoteRoute.Session or RemoteRoute.Outcome))
            throw RemoteError.Of(StatusCodes.Status403Forbidden, SpoExecutionContextException.CurrentCompanyMissingCode);
    }

    private static SpoExecutionContext Context(SpoRemoteIdentity identity, Guid[] companies, FrozenDictionary<string, object?>? items = null) =>
        SpoExecutionContext.Create(b =>
        {
            b.UserId = identity.UserId;
            b.TenantId = identity.TenantId;
            foreach (var role in identity.Roles)
                b.Roles.Add(role);
            if (companies.Length > 0)
                b.CurrentCompanyId = companies[0];
            foreach (var company in companies)
                b.ActiveCompanyIds.Add(company);
            foreach (var (key, value) in items ?? FrozenDictionary<string, object?>.Empty)
                b.SetItem(key, value);
        });

    private async Task<(object Body, byte[] Bytes)> ReadBodyAsync(HttpContext http, RemoteRoute route, CancellationToken cancellationToken)
    {
        if (route == RemoteRoute.Upload)
            return (await ReadUploadHeadAsync(http, cancellationToken).ConfigureAwait(false), []);
        // A JSON media type is required: a cross-site form post cannot send one without a CORS preflight.
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var type)
            || !type.MediaType.Equals(SpoWireProtocol.MediaType, StringComparison.OrdinalIgnoreCase))
            throw new RemoteError(StatusCodes.Status415UnsupportedMediaType, new SpoWireError { Code = RemoteErrorCodes.Malformed });
        if (http.Request.ContentLength > options.MaxBodyBytes)
            throw RemoteError.Limit(StatusCodes.Status413PayloadTooLarge, nameof(SpoMiddleTierOptions.MaxBodyBytes));

        var bytes = await ReadBoundedAsync(http.Request.Body, options.MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (route != RemoteRoute.Action)
            RefuseLoneSurrogate(bytes); // an action's arguments are looked at only once the caller may run it
        return (route switch
        {
            RemoteRoute.Session => Read(bytes, SpoWireJsonContext.Default.SpoRemoteSessionRequest),
            RemoteRoute.Read => Read(bytes, SpoWireJsonContext.Default.SpoRemoteRead),
            RemoteRoute.Scalar => Read(bytes, SpoWireJsonContext.Default.SpoRemoteScalar),
            RemoteRoute.Commit => Read(bytes, SpoWireJsonContext.Default.SpoChangeSet),
            RemoteRoute.Outcome => Read(bytes, SpoWireJsonContext.Default.SpoRemoteOutcomeRequest),
            RemoteRoute.Permissions => Read(bytes, SpoWireJsonContext.Default.SpoRemotePermissionsRequest),
            RemoteRoute.File => Read(bytes, SpoWireJsonContext.Default.SpoRemoteFileRequest),
            // A named action's arguments are read by the action's own JSON context (card P1.F26.11).
            _ => bytes,
        }, bytes);
    }

    // Card P1.F5d.10: the JSON part in front of an upload's content, bounded; the content stays in the body for the operation, which reads it
    // under the upload limits. A body that says it is longer than they allow is refused before any of it is read.
    private async Task<SpoRemoteUploadRequest> ReadUploadHeadAsync(HttpContext http, CancellationToken cancellationToken)
    {
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var type)
            || !type.MediaType.Equals(SpoWireProtocol.UploadMediaType, StringComparison.OrdinalIgnoreCase))
            throw new RemoteError(StatusCodes.Status415UnsupportedMediaType, new SpoWireError { Code = RemoteErrorCodes.Malformed });
        var most = options.MaxUploadBytes > long.MaxValue - SpoRemoteUploadRequest.MaxLength - 4
            ? long.MaxValue
            : options.MaxUploadBytes + SpoRemoteUploadRequest.MaxLength + 4;
        if (http.Request.ContentLength > most)
            throw RemoteError.Limit(StatusCodes.Status413PayloadTooLarge, nameof(SpoMiddleTierOptions.MaxUploadBytes));
        // The web server's own bound for a body would stand in front of the upload limit.
        if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bound)
            bound.MaxRequestBodySize = most;
        var length = new byte[4];
        if (await http.Request.Body.ReadAtLeastAsync(length, length.Length, false, cancellationToken).ConfigureAwait(false) < length.Length)
            throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
        var size = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(length);
        if (size is <= 0 or > SpoRemoteUploadRequest.MaxLength)
            throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
        var head = new byte[size];
        if (await http.Request.Body.ReadAtLeastAsync(head, size, false, cancellationToken).ConfigureAwait(false) < size)
            throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
        RefuseLoneSurrogate(head);
        return Read(head, SpoWireJsonContext.Default.SpoRemoteUploadRequest);
    }

    // A text that is not Unicode is refused as a value is (SPO1317), before any of the message is read; for an action after its policy.
    private static void RefuseLoneSurrogate(byte[] json)
    {
        if (Core.Data.UnicodeText.HasLoneSurrogateInJson(json))
            throw RemoteError.Of(StatusCodes.Status400BadRequest, Core.Data.SpoValueException.TextNotUnicodeCode);
    }

    private static T Read<T>(byte[] bytes, JsonTypeInfo<T> info)
        where T : class => SpoWireJson.Read(bytes, info);

    // The body is read with its bound even without a Content-Length (chunked), so a large body never fills memory.
    private static async Task<byte[]> ReadBoundedAsync(Stream body, long max, CancellationToken cancellationToken)
    {
        return await BoundedWireBody.ReadAsync(body, true, max, cancellationToken).ConfigureAwait(false)
            ?? throw RemoteError.Limit(StatusCodes.Status413PayloadTooLarge, nameof(SpoMiddleTierOptions.MaxBodyBytes));
    }

    private static async Task WriteErrorAsync(HttpContext http, int status, SpoWireError envelope)
    {
        if (http.Response.HasStarted)
        {
            // Content that fails half sent (card P1.F5d.10) must not end like a whole answer: the connection is cut.
            http.Abort();
            return;
        }
        http.Response.StatusCode = status;
        http.Response.ContentType = SpoWireProtocol.MediaType;
        await http.Response.Body.WriteAsync(SpoWireJson.Write(envelope, SpoWireJsonContext.Default.SpoWireError), CancellationToken.None).ConfigureAwait(false);
    }
}
