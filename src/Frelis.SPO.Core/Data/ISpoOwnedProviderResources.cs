namespace Frelis.SPO.Core.Data;

/// <summary>A provider that holds a resource it created itself, for example the data source it made from a connection string (P1.F9.2).</summary>
/// <remarks>
/// A data layer releases it with the factory only when the layer created the provider (from a factory or a connection string),
/// never for a provider the application passed in (D-59). It is not <see cref="IDisposable"/>, so the provider's public type does
/// not offer a disposal the application could call on a provider it shares.
/// </remarks>
internal interface ISpoOwnedProviderResources
{
    /// <summary>Releases what the provider created.</summary>
    void ReleaseOwned();

    /// <summary>The async twin of <see cref="ReleaseOwned"/>.</summary>
    ValueTask ReleaseOwnedAsync();
}
