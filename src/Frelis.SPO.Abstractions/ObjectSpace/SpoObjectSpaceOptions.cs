namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What an ObjectSpace is opened with besides its connection: the limits of its calls and its execution context.</summary>
/// <remarks>
/// Passed to <c>SpoModel.OpenObjectSpace</c> and to <see cref="ISpoObjectSpaceFactory.CreateObjectSpace(SpoObjectSpaceOptions, string?)"/>.
/// Experimental (D-64, D-81).
/// </remarks>
public sealed class SpoObjectSpaceOptions
{
    /// <summary>The longest one database call may run before it is cancelled; null (the default) for no limit.</summary>
    /// <remarks>
    /// Per call, not per ObjectSpace lifetime: an ObjectSpace that has lived longer than the timeout still runs a short call.
    /// It is observed like any cancellation, at statement boundaries; a statement that cannot take a token (SQLite, a sync call)
    /// finishes first. A commit is never cancelled once its <c>COMMIT</c> has started. Must be positive.
    /// </remarks>
    public TimeSpan? Timeout { get; init; }

    /// <summary>A token that cancels the call in flight when the request the ObjectSpace serves is aborted; none by default.</summary>
    /// <remarks>It cancels calls, not the ObjectSpace: after a cancelled call the ObjectSpace is usable again and its changes are still pending.</remarks>
    public CancellationToken RequestAborted { get; init; }

    /// <summary>The execution context of the ObjectSpace (CTX-01); null for the empty context.</summary>
    public ISpoExecutionContext? Context { get; init; }

    /// <summary>Overrides the loading mode of the model or data layer for this ObjectSpace; null (the default) keeps it (D-83).</summary>
    /// <remarks>True: reading an unloaded reference or collection throws SPO1033 and never loads it. False: it loads lazily.</remarks>
    public bool? ExplicitLoading { get; init; }
}
