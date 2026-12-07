namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>
/// The operation behind each route, run after every check of the pipeline; returns the answer as UTF-8 JSON. The <c>session</c> operation is
/// built in; read and scalar come from card P1.F26.8, commit and outcome from card P1.F26.9, named server actions from card P1.F26.11.
/// </summary>
/// <remarks>The token is the request's: cancelled when the client disconnects or the timeout passes, and the token of the scope's ObjectSpace.</remarks>
internal sealed class RemoteOperations
{
    private readonly Dictionary<RemoteRoute, Func<RemoteRequest, CancellationToken, ValueTask<byte[]>>> operations = [];

    public Func<RemoteRequest, CancellationToken, ValueTask<byte[]>>? Find(RemoteRoute route) => operations.GetValueOrDefault(route);

    public void Set(RemoteRoute route, Func<RemoteRequest, CancellationToken, ValueTask<byte[]>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        operations[route] = operation;
    }
}
