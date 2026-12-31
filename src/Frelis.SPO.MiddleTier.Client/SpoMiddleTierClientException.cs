using Frelis.SPO.MiddleTier.Client.Resources;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>Thrown by the middle-tier client when a request cannot be sent, the answer cannot be trusted, or the server answers with an error that has no exception type of its own (D-164, card P1.F26.10).</summary>
/// <remarks>
/// <para>Experimental (D-64). For an error the server sends with a code a local ObjectSpace also throws, the client throws that exception type instead
/// (for example <c>SpoConcurrencyException</c>). This type carries the rest: the client's own failures, with the codes below, and the server's
/// refusals of the request itself (authentication, model fingerprint, limits, allowlist), which keep the server's <see cref="Code"/>.</para>
/// <para>The message never holds a token, a body or a value of a request.</para>
/// </remarks>
public sealed class SpoMiddleTierClientException : Exception
{
    /// <summary>The client is set up wrongly: no or a relative base address, <c>http</c> without <c>AllowInsecureHttp</c>, or a bad limit.</summary>
    public const string SetupInvalid = "SPO1240";

    /// <summary>A synchronous call without <c>AccessTokenSync</c> while <c>AccessToken</c> is set: the client never waits on an async token callback.</summary>
    public const string SyncTokenMissing = "SPO1241";

    /// <summary>The server answered with a redirect (<c>3xx</c>); the client never follows one, so the token never leaves the base address.</summary>
    public const string Redirected = "SPO1242";

    /// <summary>An answer is longer than <see cref="SpoMiddleTierClientOptions.MaxResponseBytes"/>.</summary>
    public const string ResponseTooLarge = "SPO1243";

    /// <summary>The server could not be reached, dropped the connection, timed out, or answered with something that is not a middle-tier answer.</summary>
    public const string Unreachable = "SPO1244";

    /// <summary>The server answers but reports that its database does not (the ping answered <c>503</c>): server up, database down (D-185, card P1.F26.44).</summary>
    public const string ServerDatabaseUnavailable = "SPO1352";

    /// <summary>The commit is known not to have happened: its request ID was voided or never reached the server (<c>SPO1223</c> on the wire).</summary>
    public const string NotCommitted = "SPO1223";

    private SpoMiddleTierClientException(string code, string message, int? status, Guid? entity, int? field, string? limit, Exception? inner)
        : base(message, inner)
    {
        Code = code;
        StatusCode = status;
        Entity = entity;
        Field = field;
        Limit = limit;
    }

    /// <summary>The stable error code: one of the constants above, or the code the server sent.</summary>
    public string Code { get; }

    /// <summary>The HTTP status of the answer, when there was one.</summary>
    public int? StatusCode { get; }

    /// <summary>The entity ID the server named, when it did.</summary>
    public Guid? Entity { get; }

    /// <summary>The field number the server named, when it did.</summary>
    public int? Field { get; }

    /// <summary>The name of the server limit the request exceeded, when the server named one.</summary>
    public string? Limit { get; }

    internal static SpoMiddleTierClientException Setup(string message) => new(SetupInvalid, message, null, null, null, null, null);

    internal static SpoMiddleTierClientException NoSyncToken() => new(SyncTokenMissing, ClientMessages.SyncTokenMissing, null, null, null, null, null);

    internal static SpoMiddleTierClientException Redirect(int status) => new(Redirected, ClientMessages.Redirected(status), status, null, null, null, null);

    internal static SpoMiddleTierClientException TooLarge(long max) => new(ResponseTooLarge, ClientMessages.ResponseTooLarge(max), null, null, null, null, null);

    internal static SpoMiddleTierClientException Unreached(Exception? inner, int? status = null) =>
        new(Unreachable, status is null ? ClientMessages.Unreachable : ClientMessages.UnexpectedAnswer(status.Value), status, null, null, null, inner);

    internal static SpoMiddleTierClientException ProtocolVersionMismatch(int status, string requested, string supported) =>
        new(Core.Remote.SpoWireProtocol.RouteUnknownCode, ClientMessages.ProtocolVersionMismatch(requested, supported), status, null, null, null, null);

    internal static SpoMiddleTierClientException NotDone() => new(NotCommitted, ClientMessages.NotCommitted, null, null, null, null, null);

    /// <summary>An error of the server that has no exception type of its own: it keeps the server's code and the safe fields.</summary>
    internal static SpoMiddleTierClientException FromServer(string code, int status, Guid? entity, int? field, string? limit) =>
        new(code, ClientMessages.ServerRefused(code, status), status, entity, field, limit, null);
}
