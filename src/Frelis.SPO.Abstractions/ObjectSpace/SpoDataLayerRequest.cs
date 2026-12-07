namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What a <see cref="ISpoDataLayerResolver"/> is asked: the layer, the execution context and, for a call by key, the key (card P1.F10.13; experimental, D-64).</summary>
public sealed class SpoDataLayerRequest
{
    /// <summary>Creates a request.</summary>
    /// <param name="dataLayer">The layer's name, or null for the default layer.</param>
    /// <param name="context">The execution context; <see cref="SpoExecutionContext.Empty"/> for a call by key.</param>
    /// <param name="targetKey">The key asked for by <c>Migrate</c>, <c>Activate</c>, <c>GetMigrationStatus</c> or a system ObjectSpace, or null when an ObjectSpace is created.</param>
    public SpoDataLayerRequest(string? dataLayer, ISpoExecutionContext context, string? targetKey = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        DataLayer = dataLayer;
        Context = context;
        TargetKey = targetKey;
    }

    /// <summary>The layer's name, or null for the default layer.</summary>
    public string? DataLayer { get; }

    /// <summary>The execution context of the ObjectSpace being created: tenant, companies, user, roles and items.</summary>
    public ISpoExecutionContext Context { get; }

    /// <summary>The key the call asked for, or null when an ObjectSpace is created and the context decides.</summary>
    public string? TargetKey { get; }
}
