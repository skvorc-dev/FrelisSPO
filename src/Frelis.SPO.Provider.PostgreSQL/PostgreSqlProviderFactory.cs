using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;

[assembly: SpoProviderFactory(typeof(Frelis.SPO.Provider.PostgreSQL.PostgreSqlProviderFactory))]

namespace Frelis.SPO.Provider.PostgreSQL;

/// <summary>Creates the PostgreSQL provider for the key <c>postgresql</c>, so a data layer can choose it by name (P1.F9.2).</summary>
/// <remarks>
/// Settings: <see cref="SpoProviderSettings.ConnectionStringKey"/> (required) and <see cref="SchemaChangeCounterKey"/>
/// (<c>true</c> or <c>false</c>, default <c>false</c>; see <see cref="PostgreSqlProviderOptions.UseSchemaChangeCounter"/>). Any other
/// key, or a value that is not a Boolean, is refused with <c>SPO1135</c>, which names the key and never the value. The provider builds a
/// data source of its own, which the data layer disposes with the factory.
/// </remarks>
public sealed class PostgreSqlProviderFactory : ISpoProviderFactory
{
    /// <summary>The key, <c>postgresql</c>.</summary>
    public const string ProviderKey = "postgresql";

    /// <summary>The setting that turns on the schema change counter: <c>true</c> or <c>false</c>.</summary>
    public const string SchemaChangeCounterKey = "SchemaChangeCounter";

    /// <summary>The maintenance database used when creating a missing database (default <c>postgres</c>).</summary>
    public const string MaintenanceDatabaseKey = "MaintenanceDatabase";

    /// <summary>The number of statements Npgsql keeps prepared per connection (default 50; <c>0</c> turns automatic preparation off).</summary>
    public const string MaxAutoPrepareKey = "MaxAutoPrepare";

    /// <inheritdoc />
    public string Key => ProviderKey;

    /// <inheritdoc />
    /// <exception cref="SpoModelException">An unknown setting, a missing connection string, or an invalid setting value (<c>SPO1135</c>).</exception>
    public ISpoProvider Create(SpoProviderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SpoProviderSettingsCheck.OnlyKnownKeys(settings, ProviderKey, SpoProviderSettings.ConnectionStringKey, SchemaChangeCounterKey, MaintenanceDatabaseKey, MaxAutoPrepareKey);
        var connectionString = SpoProviderSettingsCheck.RequireConnectionString(settings, ProviderKey);
        var counter = SpoProviderSettingsCheck.Boolean(settings, ProviderKey, SchemaChangeCounterKey, fallback: false);
        string? maintenance = null;
        if (settings.TryGetValue(MaintenanceDatabaseKey, out var configuredMaintenance) && configuredMaintenance is not null)
        {
            if (string.IsNullOrWhiteSpace(configuredMaintenance))
                throw new SpoModelException(SpoModelException.ProviderSettingInvalid, Frelis.SPO.Core.Resources.CoreMessages.ModelProviderSettingInvalid(ProviderKey, MaintenanceDatabaseKey));
            maintenance = configuredMaintenance;
        }
        var maxAutoPrepare = PostgreSqlProvider.DefaultMaxAutoPrepare;
        if (settings.TryGetValue(MaxAutoPrepareKey, out var configuredPrepare) && configuredPrepare is not null
            && (!int.TryParse(configuredPrepare, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out maxAutoPrepare)))
            throw new SpoModelException(SpoModelException.ProviderSettingInvalid, Frelis.SPO.Core.Resources.CoreMessages.ModelProviderSettingInvalid(ProviderKey, MaxAutoPrepareKey));
        return PostgreSqlProvider.Owned(connectionString, counter, maintenance, maxAutoPrepare);
    }
}
