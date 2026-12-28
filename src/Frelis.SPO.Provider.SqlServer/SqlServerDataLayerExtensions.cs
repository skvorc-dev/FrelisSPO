using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Provider.SqlServer;

/// <summary>Chooses SQL Server for a data layer (P1.F9.2, D-146).</summary>
public static class SqlServerDataLayerExtensions
{
    /// <summary>Chooses SQL Server with <paramref name="connectionString"/> for this data layer.</summary>
    /// <param name="options">The layer's options.</param>
    /// <param name="connectionString">The connection string. Multiple active result sets must be off.</param>
    /// <param name="configure">Sets the provider's options, for example the connection hook; or null.</param>
    /// <returns><paramref name="options"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> or <paramref name="connectionString"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or whitespace.</exception>
    /// <remarks>The provider is made when the factory of ObjectSpaces is created; a malformed connection string is <c>SPO1132</c> there.</remarks>
    public static SpoDataLayerOptions UseSqlServer(this SpoDataLayerOptions options, string connectionString, Action<SqlServerProviderOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return options.UseOwnedProvider(() => configure is null ? new SqlServerProvider(connectionString) : new SqlServerProvider(connectionString, configure), null);
    }
}
