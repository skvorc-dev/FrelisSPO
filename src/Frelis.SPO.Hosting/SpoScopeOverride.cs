using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Hosting;

/// <summary>
/// The context and token a middle-tier request sets for its scope (D-164, card P1.F26.7). When set, the scoped ObjectSpace of every layer is
/// created with them instead of <see cref="SpoHostingOptions.UseScopeContext"/> and <see cref="SpoHostingOptions.UseScopeCancellation"/>:
/// the same scope path, with the identity the server mapped and never one the application's own function would build for the request.
/// </summary>
/// <remarks>Registered per scope by <c>AddSpoMiddleTier</c> only; set once, before the request's first ObjectSpace.</remarks>
internal sealed class SpoScopeOverride
{
    public bool IsSet { get; private set; }

    public ISpoExecutionContext? Context { get; private set; }

    public CancellationToken Cancellation { get; private set; }

    /// <summary>Whether the scope's ObjectSpace runs the server side of the hooks: the scope of a middle tier's context items hook (card P1.F26.45).</summary>
    public bool ServerSide { get; set; }

    public void Set(ISpoExecutionContext context, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (IsSet)
            throw new InvalidOperationException("The scope's middle-tier context is already set.");
        Context = context;
        Cancellation = cancellation;
        IsSet = true;
    }
}
