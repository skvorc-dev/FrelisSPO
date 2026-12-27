using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;

[assembly: SpoProviderFactory(typeof(Frelis.SPO.Provider.SQLite.SqliteProviderFactory))]

namespace Frelis.SPO.Provider.SQLite;

/// <summary>Creates the SQLite provider for the key <c>sqlite</c>, so a data layer can choose it by name (P1.F9.2).</summary>
/// <remarks>
/// The settings are <see cref="SpoProviderSettings.ConnectionStringKey"/>, which is required, and <see cref="PoolConnectionsKey"/>
/// (<c>true</c> by default; <c>false</c> turns the data layer's connection pool off). Any other key is refused with
/// <c>SPO1135</c>. The connection hook is not a setting: use
/// <see cref="SqliteDataLayerExtensions.UseSqlite(SpoDataLayerOptions, string, Action{SqliteProviderOptions}?)"/> for it.
/// </remarks>
public sealed class SqliteProviderFactory : ISpoProviderFactory
{
    /// <summary>The key, <c>sqlite</c>.</summary>
    public const string ProviderKey = "sqlite";

    /// <summary>The setting that turns the connection pool of the data layer off: <c>false</c>; on by default.</summary>
    public const string PoolConnectionsKey = "PoolConnections";

    /// <inheritdoc />
    public string Key => ProviderKey;

    /// <inheritdoc />
    /// <exception cref="SpoModelException">A setting other than the connection string is given, or the connection string is missing (<c>SPO1135</c>).</exception>
    public ISpoProvider Create(SpoProviderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SpoProviderSettingsCheck.OnlyKnownKeys(settings, ProviderKey, SpoProviderSettings.ConnectionStringKey, PoolConnectionsKey);
        SpoProviderSettingsCheck.RequireConnectionString(settings, ProviderKey);
        var pooling = SpoProviderSettingsCheck.Boolean(settings, ProviderKey, PoolConnectionsKey, fallback: true);
        return new SqliteProvider(o => o.PoolConnections = pooling);
    }
}
