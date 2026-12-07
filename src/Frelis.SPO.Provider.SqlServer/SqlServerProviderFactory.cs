using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;

[assembly: SpoProviderFactory(typeof(Frelis.SPO.Provider.SqlServer.SqlServerProviderFactory))]

namespace Frelis.SPO.Provider.SqlServer;

/// <summary>Creates the SQL Server provider for the key <c>sqlserver</c>, so a data layer can choose it by name (P1.F9.2, D-146).</summary>
/// <remarks>
/// The only setting is <see cref="SpoProviderSettings.ConnectionStringKey"/>, which is required; any other key is refused with
/// <c>SPO1135</c>. A connection string that turns on multiple active result sets is <c>SPO1100</c>.
/// </remarks>
public sealed class SqlServerProviderFactory : ISpoProviderFactory
{
    /// <summary>The key, <c>sqlserver</c>.</summary>
    public const string ProviderKey = "sqlserver";

    /// <inheritdoc />
    public string Key => ProviderKey;

    /// <inheritdoc />
    /// <exception cref="SpoModelException">A setting other than the connection string is given, or the connection string is missing (<c>SPO1135</c>).</exception>
    /// <exception cref="SpoSqlServerActivationException">The connection string turns on multiple active result sets (<c>SPO1100</c>).</exception>
    public ISpoProvider Create(SpoProviderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SpoProviderSettingsCheck.OnlyKnownKeys(settings, ProviderKey, SpoProviderSettings.ConnectionStringKey);
        return new SqlServerProvider(SpoProviderSettingsCheck.RequireConnectionString(settings, ProviderKey));
    }
}
