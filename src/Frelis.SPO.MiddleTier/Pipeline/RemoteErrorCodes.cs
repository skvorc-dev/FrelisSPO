namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>The codes the middle-tier server answers with in the error envelope (D-164, card P1.F26.7); listed in <c>docs/error-codes.md</c>.</summary>
/// <remarks>The client turns them into exceptions (card P1.F26.10); the envelope carries no message, so nothing of a request leaks into one.</remarks>
internal static class RemoteErrorCodes
{
    /// <summary>A malformed message, value or header (the Core wire code).</summary>
    public const string Malformed = Core.Remote.SpoWireException.ErrorCode;

    /// <summary>The request has no authenticated user.</summary>
    public const string AuthenticationRequired = "SPO1206";

    /// <summary><c>MapIdentity</c> refused the user, or built an identity without a user id or with an invalid role or company.</summary>
    public const string IdentityRefused = "SPO1207";

    /// <summary>The protocol version or route is not known to this server.</summary>
    public const string RouteUnknown = Core.Remote.SpoWireProtocol.RouteUnknownCode;

    /// <summary>The model fingerprint is missing or differs from the server's.</summary>
    public const string ModelMismatch = "SPO1209";

    /// <summary>A server limit is exceeded; the envelope names it.</summary>
    public const string LimitExceeded = "SPO1210";

    /// <summary>The request selects a company outside the identity's allowed companies.</summary>
    public const string CompanyNotAllowed = "SPO1211";

    /// <summary>The application's request authenticator refused the request.</summary>
    public const string RequestRejected = "SPO1212";

    /// <summary>The route exists, but its operation comes with a later card (temporary: cards P1.F26.8, 9 and 11).</summary>
    public const string OperationNotAvailable = "SPO1213";

    /// <summary>The request ran past the server's timeout and was cancelled.</summary>
    public const string Timeout = "SPO1214";

    /// <summary>The request touches an entity that is not exposed for the operation, or not in the model; both answer the same.</summary>
    public const string NotExposed = "SPO1215";

    /// <summary>A filter holds a context-value node (<c>context</c> or its <c>key</c>); the server fills context values from the identity, never a client (403).</summary>
    public const string ContextValueRefused = "SPO1219";

    /// <summary>A filter holds a leading-wildcard text match (<c>contains</c>, <c>endswith</c>), which scans every row; refused on the wire (400).</summary>
    public const string LeadingWildcardRefused = "SPO1220";

    /// <summary>A member, include or filter path names model members but cannot be walked remotely: through a non-reference or a hierarchy class, into a collection, or too long (400).</summary>
    public const string PathRefused = "SPO1221";

    /// <summary>A commit reuses a request id the caller already committed with another body (409); nothing was written by this request.</summary>
    public const string RequestReused = "SPO1222";

    /// <summary>The request id was voided by <c>outcome</c> before a commit with it could finish: definitely not committed (409).</summary>
    public const string RequestVoided = "SPO1223";

    /// <summary>The request id of a commit or action is older than the request log's retention, or a request id is far ahead of the server's clock (400): nothing ran.</summary>
    public const string RequestIdNotFresh = "SPO1239";

    /// <summary>The server failed in a way it does not describe to a client (500): the failure is logged on the server, and nothing of it is in the answer.</summary>
    public const string ServerFailure = "SPO1225";

    /// <summary>A scalar's result (a count or an aggregate) does not fit its type (400), where a local ObjectSpace throws <see cref="OverflowException"/>; the client rethrows that.</summary>
    public const string ScalarOverflow = Core.Remote.SpoWireErrorReader.ScalarOverflowCode;
}
