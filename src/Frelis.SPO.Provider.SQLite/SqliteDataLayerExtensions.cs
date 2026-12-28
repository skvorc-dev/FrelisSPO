using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Provider.SQLite;

/// <summary>Chooses SQLite for a data layer (P1.F9.2).</summary>
public static class SqliteDataLayerExtensions
{
    /// <summary>Chooses SQLite with <paramref name="connectionString"/> for this data layer.</summary>
    /// <param name="options">The layer's options.</param>
    /// <param name="connectionString">The connection string; <c>Data Source=:memory:</c> is one database for the whole factory.</param>
    /// <param name="configure">Sets the provider's options, for example the connection hook; or null.</param>
    /// <returns><paramref name="options"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> or <paramref name="connectionString"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or whitespace.</exception>
    /// <remarks>
    /// The provider is made when the factory of ObjectSpaces is created, and the layer owns it. A layer chooses one provider: a second
    /// choice is an <see cref="ArgumentException"/> at <see cref="SpoDataLayers.Create"/>.
    /// </remarks>
    public static SpoDataLayerOptions UseSqlite(this SpoDataLayerOptions options, string connectionString, Action<SqliteProviderOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return options.UseOwnedProvider(() => configure is null ? new SqliteProvider() : new SqliteProvider(configure), connectionString);
    }
}
