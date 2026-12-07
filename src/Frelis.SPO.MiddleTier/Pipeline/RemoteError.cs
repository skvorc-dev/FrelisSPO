using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>A refusal of the pipeline: the HTTP status and the error envelope it answers with.</summary>
internal sealed class RemoteError : Exception
{
    public RemoteError(int status, SpoWireError envelope)
        : base(envelope.Code)
    {
        Status = status;
        Envelope = envelope;
    }

    public int Status { get; }

    public SpoWireError Envelope { get; }

    public static RemoteError Of(int status, string code) => new(status, new SpoWireError { Code = code });

    public static RemoteError Limit(int status, string limit) => new(status, new SpoWireError { Code = RemoteErrorCodes.LimitExceeded, Limit = limit });

    public static RemoteError NotExposed(Guid entity) => new(403, new SpoWireError { Code = RemoteErrorCodes.NotExposed, Entity = entity });
}
