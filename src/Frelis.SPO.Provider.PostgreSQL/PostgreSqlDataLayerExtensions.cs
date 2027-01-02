using Npgsql;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Provider.PostgreSQL;

/// <summary>Chooses PostgreSQL for a data layer (P1.F9.2).</summary>
public static class PostgreSqlDataLayerExtensions
{
#pragma warning disable RS0026 // P1.F9.2: the two forms differ in a required parameter's type (string or data source), so no call is ambiguous
    /// <summary>Chooses PostgreSQL with <paramref name="connectionString"/> for this data layer; the layer builds and owns the data source.</summary>
    /// <param name="options">The layer's options.</param>
    /// <param name="connectionString">The connection string of the data source the layer builds.</param>
    /// <param name="configure">Sets the provider's options, for example the schema change counter; or null.</param>
    /// <returns><paramref name="options"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> or <paramref name="connectionString"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or whitespace.</exception>
    /// <remarks>
    /// The data source is built when the factory of ObjectSpaces is created and disposed with it. A malformed connection string is
    /// <c>SPO1132</c> there, which never shows the connection string. To share a data source, pass it with
    /// <see cref="UsePostgreSql(SpoDataLayerOptions, NpgsqlDataSource, Action{PostgreSqlProviderOptions}?)"/>.
    /// </remarks>
    public static SpoDataLayerOptions UsePostgreSql(this SpoDataLayerOptions options, string connectionString, Action<PostgreSqlProviderOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var settings = new PostgreSqlProviderOptions();
        configure?.Invoke(settings);
        return options.UseOwnedProvider(() => PostgreSqlProvider.Owned(connectionString, settings.UseSchemaChangeCounter, settings.MaintenanceDatabase, settings.MaxAutoPrepare), null);
    }

    /// <summary>Chooses PostgreSQL on the application's data source for this data layer; the application keeps owning it.</summary>
    /// <param name="options">The layer's options.</param>
    /// <param name="dataSource">The application's data source; Frelis SPO never disposes it.</param>
    /// <param name="configure">Sets the provider's options; or null.</param>
    /// <returns><paramref name="options"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> or <paramref name="dataSource"/> is null.</exception>
    public static SpoDataLayerOptions UsePostgreSql(this SpoDataLayerOptions options, NpgsqlDataSource dataSource, Action<PostgreSqlProviderOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(dataSource);
        return options.UseProvider(configure is null ? new PostgreSqlProvider(dataSource) : new PostgreSqlProvider(dataSource, configure), null);
    }
#pragma warning restore RS0026
}
