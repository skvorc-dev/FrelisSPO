using Npgsql;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL;

/// <summary>The PostgreSQL provider: declares its capabilities and opens connections from the application's data source (D-59).</summary>
/// <remarks>
/// The application owns the <see cref="NpgsqlDataSource"/> it passes in: its connection string, credentials, TLS, pooling and search path,
/// and the provider never disposes it. Only a data layer chosen with a connection string or the <c>postgresql</c> key
/// (<see cref="PostgreSqlDataLayerExtensions.UsePostgreSql(SpoDataLayerOptions, string, Action{PostgreSqlProviderOptions}?)"/>,
/// <see cref="PostgreSqlProviderFactory"/>) builds a data source of its own, and that layer disposes it with the factory.
/// </remarks>
public sealed class PostgreSqlProvider : ISpoProvider, IMigrationScriptConnectionSource, Frelis.SPO.Core.Data.ISpoAvailabilityProbe, IMicrosecondTimestamps, ISchemaCheckOnEveryOpen, Frelis.SPO.Core.Data.ISpoOwnedProviderResources,
    Frelis.SPO.Core.Migrations.IMigrationScriptProvider, Frelis.SPO.Core.Migrations.ITenantSwitchProvider, Frelis.SPO.Core.Migrations.ICompanySwitchProvider,
    Frelis.SPO.Core.Data.IDatabaseKeyProvider, Frelis.SPO.Core.Data.ILegacyColumnProvider, Frelis.SPO.Core.Data.IDatabaseValueProvider, Frelis.SPO.Core.Sql.ISqlDialectProvider, Frelis.SPO.Core.Sql.ISqlRendererProvider, Frelis.SPO.Core.Text.ITextCollationProvider
{
    // D-135: an identity column is generated whatever else is in the key.
    bool Frelis.SPO.Core.Data.IDatabaseKeyProvider.GeneratesKeyInTenantMode => true;

    // The renderer without a connection, for ToSqlString: the one every connection of this provider uses (card P1.F18.8).
    Frelis.SPO.Core.Sql.SqlRenderer Frelis.SPO.Core.Sql.ISqlRendererProvider.Renderer => Data.PostgreSqlSpoConnection.Renderer;

    // The dialect without a connection, for the checks at activation (card P1.F10.10): a global filter must render for this provider.
    Frelis.SPO.Core.Sql.ISqlDialect Frelis.SPO.Core.Sql.ISqlDialectProvider.Dialect => Sql.PostgreSqlDialect.Instance;

    // D-154, card P1.F18.20: a declared collation is an ICU collation of the schema, created with the tables (PostgreSqlCollations); the
    // database sorts, but the write gates' in-memory check compares with .NET's ICU, so invariant globalization is refused here too.
    bool Frelis.SPO.Core.Text.ITextCollationProvider.InvariantGlobalization => Frelis.SPO.Core.Text.TextCollation.InvariantGlobalization;

    void Frelis.SPO.Core.Text.ITextCollationProvider.Use(Frelis.SPO.Core.Text.TextCollation collation)
    {
        // Nothing to register per connection: the schema holds the collation.
    }

    IReadOnlyList<string> Frelis.SPO.Core.Migrations.IMigrationScriptProvider.RenderScript(
        IReadOnlyList<Frelis.SPO.Abstractions.Migrations.SpoMigrationOperation> operations, string? tablePrefix) =>
        Migrations.PostgreSqlMigrationScript.Render(operations, tablePrefix);

    private static readonly IReadOnlySet<SpoCapability> Supported =
        new HashSet<SpoCapability>
        {
            SpoCapability.AtomicSaveChanges, SpoCapability.Savepoints, SpoCapability.TransactionIsolation, SpoCapability.RowLocks,
            // The tenant and company scope, the query filters and field access are rendered by the shared SQL renderer (card P1.F10.10).
            SpoCapability.TenantPolicy, SpoCapability.RowPolicy, SpoCapability.FieldPolicy,
            // D-135, card P1.F20.5.
            SpoCapability.Schemas,
        };

    private readonly NpgsqlDataSource dataSource;
    private readonly bool ownsDataSource;
    private readonly string? connectionString;
    private readonly string maintenanceDatabase = PostgreSqlDatabaseCreator.DefaultMaintenanceDatabase;

    /// <summary>Creates a provider that takes its connections from <paramref name="dataSource"/>.</summary>
    /// <param name="dataSource">The application's data source; it stays owned by the application.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> is null.</exception>
    public PostgreSqlProvider(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        this.dataSource = dataSource;
    }

    /// <summary>Creates a provider that takes its connections from <paramref name="dataSource"/>, with options.</summary>
    /// <param name="dataSource">The application's data source; it stays owned by the application.</param>
    /// <param name="configure">Sets the options, for example <see cref="PostgreSqlProviderOptions.UseSchemaChangeCounter"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> or <paramref name="configure"/> is null.</exception>
    /// <remarks>Experimental (D-64).</remarks>
    public PostgreSqlProvider(NpgsqlDataSource dataSource, Action<PostgreSqlProviderOptions> configure)
        : this(dataSource)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new PostgreSqlProviderOptions();
        configure(options);
        SchemaCheck = options.UseSchemaChangeCounter ? PostgreSqlSchemaCheck.Counter : PostgreSqlSchemaCheck.Fingerprint;
        maintenanceDatabase = options.MaintenanceDatabase;
    }

    // A provider with a data source it built itself (P1.F9.2); only the data layer that created it releases it.
    internal PostgreSqlProvider(NpgsqlDataSource dataSource, bool schemaChangeCounter, bool ownsDataSource, string? connectionString = null,
        string? maintenanceDatabase = null)
        : this(dataSource)
    {
        SchemaCheck = schemaChangeCounter ? PostgreSqlSchemaCheck.Counter : PostgreSqlSchemaCheck.Fingerprint;
        this.ownsDataSource = ownsDataSource;
        this.connectionString = connectionString;
        if (!string.IsNullOrWhiteSpace(maintenanceDatabase))
            this.maintenanceDatabase = maintenanceDatabase;
    }

    // Builds the data source for a provider that owns it; a malformed connection string fails here, in the driver.
    internal static PostgreSqlProvider Owned(string connectionString, bool schemaChangeCounter, string? maintenanceDatabase = null,
        int maxAutoPrepare = DefaultMaxAutoPrepare) =>
        new(NpgsqlDataSource.Create(WithAutoPrepare(connectionString, maxAutoPrepare)), schemaChangeCounter, ownsDataSource: true, connectionString,
            maintenanceDatabase);

    /// <summary>The number of statements kept prepared per connection on a data source built here.</summary>
    internal const int DefaultMaxAutoPrepare = 50;

    /// <summary>
    /// Adds automatic statement preparation (from the second use) to a connection string, unless the string sets either key itself
    /// or <paramref name="maxAutoPrepare"/> is 0. A string the driver cannot parse is returned unchanged: the driver then reports it.
    /// </summary>
    internal static string WithAutoPrepare(string connectionString, int maxAutoPrepare)
    {
        if (maxAutoPrepare <= 0)
            return connectionString;
        try
        {
            // The generic builder lists only the keys the string sets; the Npgsql builder answers true for every known key.
            var given = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
            if (given.ContainsKey("Max Auto Prepare") || given.ContainsKey("MaxAutoPrepare")
                || given.ContainsKey("Auto Prepare Min Usages") || given.ContainsKey("AutoPrepareMinUsages"))
                return connectionString;
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            builder.MaxAutoPrepare = maxAutoPrepare;
            builder.AutoPrepareMinUsages = 2;
            return builder.ConnectionString;
        }
        catch (ArgumentException)
        {
            return connectionString;
        }
    }

    void Frelis.SPO.Core.Data.ISpoOwnedProviderResources.ReleaseOwned()
    {
        if (ownsDataSource)
            dataSource.Dispose();
    }

    ValueTask Frelis.SPO.Core.Data.ISpoOwnedProviderResources.ReleaseOwnedAsync() => ownsDataSource ? dataSource.DisposeAsync() : ValueTask.CompletedTask;

    /// <summary>True when the provider owns a connection string and may create a missing database in CreateOrCheck or Migrate.</summary>
    internal bool OwnsConnectionString => connectionString is not null;

    /// <summary>
    /// How opens tell that a checked schema is unchanged when the model checks at every open; settable for the tests, which also compare the full check.
    /// </summary>
    internal PostgreSqlSchemaCheck SchemaCheck { get; set; } = PostgreSqlSchemaCheck.Fingerprint;

    // The counter exists to be read at every open, so asking for it also asks for the per-open check (D-122); it is never a silent no-op.
    bool ISchemaCheckOnEveryOpen.CheckSchemaOnEveryOpen => SchemaCheck == PostgreSqlSchemaCheck.Counter;

    /// <summary>The identity of the data source's database for the check-once record (D-122): its connection string, read once.</summary>
    internal string DatabaseIdentity => dataSource.ConnectionString;

    /// <summary>The data source, for the tests of who disposes it.</summary>
    internal NpgsqlDataSource DataSource => dataSource;

    /// <inheritdoc />
    public string Name => "PostgreSQL";

    /// <inheritdoc />
    public IReadOnlySet<SpoCapability> Capabilities => Supported;

    /// <inheritdoc />
    public int MaxIdentifierLength => PostgreSqlDialect.IdentifierLimit;

    /// <inheritdoc />
    public int MaxParameters => PostgreSqlDialect.ParameterLimit;

    /// <inheritdoc />
    public bool HasConnectionSource => true;

    // D-185, card P1.F9.6: a pooled open and SELECT 1 with a short timeout; never the schema. A server that answers "no such database"
    // answers: creating the database is the activation's job. Whatever is thrown is read by the caller for its type only.
    async Task Frelis.SPO.Core.Data.ISpoAvailabilityProbe.ProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                var command = connection.CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.CommandText = "SELECT 1";
                    command.CommandTimeout = ProbeTimeoutSeconds;
                    await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (PostgresException ex) when (PostgreSqlDatabaseCreator.IsDatabaseMissing(ex))
        {
            // The server answered.
        }
    }

    private const int ProbeTimeoutSeconds = 5;

    // A server that cannot be reached or is going down or full: a network failure, class 08 (connection), 57P (shutdown), 53300 (too many
    // connections). A wrong password or a missing right is a failure of the application, not of the server, and does not count.
    bool Frelis.SPO.Core.Data.ISpoAvailabilityProbe.IsUnreachable(Exception exception) => exception switch
    {
        PostgresException server => server.SqlState is { } state
            && (state.StartsWith("08", StringComparison.Ordinal) || state.StartsWith("57P", StringComparison.Ordinal) || state == "53300"),
        NpgsqlException or System.Net.Sockets.SocketException or System.IO.IOException or TimeoutException => true,
        _ => false,
    };

    /// <summary>Opens a connection from the data source.</summary>
    ISpoConnection ISpoProvider.Open()
    {
        try
        {
            return new PostgreSqlSpoConnection(this, dataSource.OpenConnection()) { SchemaCheck = SchemaCheck, Database = DatabaseIdentity };
        }
        catch (PostgresException ex) when (PostgreSqlDatabaseCreator.IsDatabaseMissing(ex))
        {
            return new PostgreSqlSpoConnection(this, null, ex) { SchemaCheck = SchemaCheck, Database = DatabaseIdentity };
        }
        catch (Exception ex) when (Sql.PostgreSqlDialect.MapOpenError(ex) is { } unreachable)
        {
            throw unreachable;
        }
    }

    /// <summary>Opens a connection from the data source without blocking (D-81).</summary>
    async ValueTask<ISpoConnection> ISpoProvider.OpenAsync(CancellationToken cancellationToken)
    {
        try
        {
            return new PostgreSqlSpoConnection(this, await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            {
                SchemaCheck = SchemaCheck,
                Database = DatabaseIdentity,
            };
        }
        catch (PostgresException ex) when (PostgreSqlDatabaseCreator.IsDatabaseMissing(ex))
        {
            return new PostgreSqlSpoConnection(this, null, ex) { SchemaCheck = SchemaCheck, Database = DatabaseIdentity };
        }
        catch (Exception ex) when (Sql.PostgreSqlDialect.MapOpenError(ex) is { } unreachable)
        {
            throw unreachable;
        }
    }

    // Opening the data source does not create a database. The script reader switches its catalog transaction to read-only.
    ISpoConnection IMigrationScriptConnectionSource.OpenForMigrationScript(string? connectionString) => ((ISpoProvider)this).Open();

    ValueTask<ISpoConnection> IMigrationScriptConnectionSource.OpenForMigrationScriptAsync(
        string? connectionString, CancellationToken cancellationToken) => ((ISpoProvider)this).OpenAsync(cancellationToken);

    /// <summary>Opening with a connection string is not supported on a provider that owns its connection source (D-59).</summary>
    ISpoConnection ISpoProvider.Open(string connectionString) =>
        throw new InvalidOperationException("The PostgreSQL provider uses a data source; pass no connection string.");

    internal async Task<NpgsqlConnection> CreateDatabaseAndOpenCore(bool async, CancellationToken cancellationToken)
    {
        if (connectionString is null)
            throw new SpoModelException(SpoModelException.ApplicationDatabaseNotCreated, Resources.PostgreSqlMessages.ApplicationDatabaseNotCreated());

        if (async)
            await PostgreSqlDatabaseCreator.CreateIfMissingAsync(connectionString, maintenanceDatabase, cancellationToken).ConfigureAwait(false);
        else
            PostgreSqlDatabaseCreator.CreateIfMissing(connectionString, maintenanceDatabase);

        using (var probe = dataSource.CreateConnection())
            NpgsqlConnection.ClearPool(probe);

        return async
            ? await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false)
            : dataSource.OpenConnection();
    }
}
