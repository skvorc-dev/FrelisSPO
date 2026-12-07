namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Where a lifecycle hook runs: on the client, on the server, or on both (D-78).</summary>
/// <remarks>
/// With a direct connection the client and the server are one process, so a hook runs exactly once per pass whatever its side.
/// The side matters in a remote ObjectSpace (D-164): a client runs the <see cref="Client"/> and <see cref="Both"/> hooks, the server the
/// <see cref="Server"/> and <see cref="Both"/> ones; a <see cref="Both"/> hook runs on each side, so it must be repeatable.
/// <c>OnSavingServer</c> runs on the server only, and the life-cycle hooks <c>AfterConstruction</c>, <c>OnLoading</c> and <c>OnLoaded</c> on both. Experimental (D-64).
/// </remarks>
public enum SpoHookSide
{
    /// <summary>The hook runs where the object is edited.</summary>
    Client = 1,

    /// <summary>The hook runs where the data is written.</summary>
    Server = 2,

    /// <summary>The hook runs on the client and on the server; the default when an override has no <see cref="SpoHookAttribute"/>.</summary>
    Both = Client | Server,
}
