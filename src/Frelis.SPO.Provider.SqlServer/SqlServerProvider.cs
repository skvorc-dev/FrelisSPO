using System.Data;
using System.Runtime.CompilerServices;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Resources;

namespace Frelis.SPO.Provider.SqlServer;

/// <summary>The SQL Server provider: declares its limits and opens connections from a connection string or the application's factory (D-59, D-95).</summary>
/// <remarks>
/// <para><b>In development and not complete.</b> This build creates and checks the schema, applies migrations, reads and writes
/// objects, and handles transaction isolation levels, row locks, lock timeouts, savepoint error recovery, doomed transactions,
/// truncation mapping and transient cloud error retries inside transaction blocks. The remaining SQL Server provider cards are not complete yet.</para>
/// <para>Supported: SQL Server 2022 and newer, Azure SQL Database, Azure SQL Managed Instance. The database must have the collation
/// <c>Latin1_General_100_BIN2</c>, <c>READ_COMMITTED_SNAPSHOT</c> and snapshot isolation on, and compatibility level 160 or higher;
/// anything else is refused with <see cref="SpoSqlServerActivationException"/>, never changed.</para>
/// <para>A connection factory stays the application's: its connection string, credentials and pooling are used as they are, and
/// FrankenSPO never creates a database through it.</para>
/// </remarks>
public sealed partial class SqlServerProvider : ISpoProvider, Frelis.SPO.Core.Data.ISpoAvailabilityProbe, IMicrosecondTimestamps, Frelis.SPO.Core.Migrations.IMigrationScriptProvider,
    Frelis.SPO.Core.Migrations.ITenantSwitchProvider, Frelis.SPO.Core.Migrations.ICompanySwitchProvider,
    Frelis.SPO.Core.Sql.ISqlDialectProvider, Frelis.SPO.Core.Sql.ISqlRendererProvider, Frelis.SPO.Core.Text.ITextCollationProvider,
    Frelis.SPO.Core.Query.INamedExistingViewProvider, Frelis.SPO.Core.Data.IDatabaseKeyProvider
{
    // For ToSqlString (card P1.F18.8): the renderer of this provider; a value travels bound to its column, so the type is the stored value's.
    Frelis.SPO.Core.Sql.SqlRenderer Frelis.SPO.Core.Sql.ISqlRendererProvider.Renderer => Renderer;

    Type? Frelis.SPO.Core.Sql.ISqlRendererProvider.ParameterType(object stored) =>
        stored is Data.SqlServerBound bound ? bound.Value is DBNull ? null : bound.Value.GetType() : stored is DBNull ? null : stored.GetType();

    // D-154, card P1.F18.20: a declared collation is a Windows collation on the column (SqlServerCollations); the database sorts, but the
    // write gates' in-memory check compares with .NET's ICU, so invariant globalization is refused here too.
    bool Frelis.SPO.Core.Text.ITextCollationProvider.InvariantGlobalization => Frelis.SPO.Core.Text.TextCollation.InvariantGlobalization;

    void Frelis.SPO.Core.Text.ITextCollationProvider.Use(Frelis.SPO.Core.Text.TextCollation collation)
    {
        // Nothing to register: the column carries the collation.
    }

    // Latin1_General_100 exists on every server, so the general Unicode order needs no declaration for an order by a culture.
    bool Frelis.SPO.Core.Text.ITextCollationProvider.HasDefaultCollations => true;

    // Only a culture of the fixed list has a Windows collation; any other is SPO1237 at activation.
    bool Frelis.SPO.Core.Text.ITextCollationProvider.Supports(Frelis.SPO.Core.Text.TextCollation collation) =>
        Sql.SqlServerCollations.Native(collation.Name, collation.IgnoreCase) is not null;

    // The dialect without a connection, for the checks at activation (card P1.F10.10): a global filter must render for this provider.
    Frelis.SPO.Core.Sql.ISqlDialect Frelis.SPO.Core.Sql.ISqlDialectProvider.Dialect => Dialect;

    IReadOnlyList<string> Frelis.SPO.Core.Migrations.IMigrationScriptProvider.RenderScript(
        IReadOnlyList<Frelis.SPO.Abstractions.Migrations.SpoMigrationOperation> operations, string? tablePrefix) =>
        Migrations.SqlServerMigrationScript.Render(operations, Dialect, tablePrefix);

    bool Frelis.SPO.Core.Data.IDatabaseKeyProvider.GeneratesKeyInTenantMode => true;

    internal const string DefaultSchema = "dbo";
    internal const int IdentifierLimit = 128;

    // SQL Server allows 2 100 parameters per command; two are kept free for what the driver adds.
    internal const int ParameterLimit = 2098;

    private static readonly IReadOnlySet<SpoCapability> Supported =
        new HashSet<SpoCapability>
        {
            SpoCapability.AtomicSaveChanges, SpoCapability.Savepoints, SpoCapability.TransactionIsolation, SpoCapability.RowLocks,
            // The tenant and company scope, the query filters and field access are rendered by the shared SQL renderer (card P1.F10.10).
            SpoCapability.TenantPolicy, SpoCapability.RowPolicy, SpoCapability.FieldPolicy,
        };

    private readonly string? connectionString;
    private readonly Func<SqlConnection>? connectionFactory;
    private readonly Action<SqlConnection>? connectionOpened;
    // Application-owned connections that were prepared and checked already; weak, so a closed connection is not kept alive.
    private readonly ConditionalWeakTable<SqlConnection, object> prepared = new();
    private int databaseChecked;

    /// <summary>Creates a provider that opens its connections with <paramref name="connectionString"/>.</summary>
    /// <param name="connectionString">The connection string. Multiple active result sets must be off.</param>
    /// <exception cref="SpoSqlServerActivationException">The connection string turns on multiple active result sets (<c>SPO1100</c>).</exception>
    public SqlServerProvider(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        SqlServerActivationChecks.CheckConnectionString(connectionString);
        this.connectionString = connectionString;
    }

    /// <summary>Creates a provider that opens its connections with <paramref name="connectionString"/>, with options.</summary>
    /// <param name="connectionString">The connection string. Multiple active result sets must be off.</param>
    /// <param name="configure">Sets the options, for example <see cref="SqlServerProviderOptions.OnConnectionOpened"/>.</param>
    /// <exception cref="SpoSqlServerActivationException">The connection string turns on multiple active result sets (<c>SPO1100</c>).</exception>
    /// <remarks>Experimental (D-64).</remarks>
    public SqlServerProvider(string connectionString, Action<SqlServerProviderOptions> configure)
        : this(connectionString)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new SqlServerProviderOptions();
        configure(options);
        connectionOpened = options.ConnectionOpened;
        Schema = options.Schema;
    }

    /// <summary>Creates a provider that takes its connections from the application's factory (D-59).</summary>
    /// <param name="connectionFactory">Returns a new connection, open or closed, on every call. FrankenSPO opens a closed one and disposes each connection when it is done with it.</param>
    /// <remarks>Experimental (D-64). The factory's connections are used as they are; a missing database is never created through it.</remarks>
    public SqlServerProvider(Func<SqlConnection> connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        this.connectionFactory = connectionFactory;
    }

    /// <summary>Creates a provider that takes its connections from the application's factory, with options.</summary>
    /// <param name="connectionFactory">Returns a new connection, open or closed, on every call.</param>
    /// <param name="configure">Sets the options.</param>
    /// <remarks>Experimental (D-64).</remarks>
    public SqlServerProvider(Func<SqlConnection> connectionFactory, Action<SqlServerProviderOptions> configure)
        : this(connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new SqlServerProviderOptions();
        configure(options);
        connectionOpened = options.ConnectionOpened;
        Schema = options.Schema;
    }

    /// <summary>The database schema of FrankenSPO's tables.</summary>
    internal string Schema { get; } = DefaultSchema;

    /// <summary>The dialect of this provider: Transact-SQL with this provider's schema.</summary>
    internal Sql.SqlServerDialect Dialect => dialect ??= new Sql.SqlServerDialect(Schema);

    private Sql.SqlServerDialect? dialect;

    /// <summary>The renderer of this provider. A query value travels with its column, so its parameter gets the column's type.</summary>
    internal Frelis.SPO.Core.Sql.SqlRenderer Renderer => renderer ??= new Frelis.SPO.Core.Sql.SqlRenderer(Dialect,
        (column, value, table) => new SqlServerBound(column, SqlServerValueConverter.ToStored(column, value, table), 0, Rendered: true));

    private Frelis.SPO.Core.Sql.SqlRenderer? renderer;

    /// <summary>True when the provider owns a connection string, so it may create a missing database.</summary>
    internal bool OwnsConnectionString => connectionString is not null;

    /// <inheritdoc />
    public string Name => "SQL Server";

    /// <inheritdoc />
    public IReadOnlySet<SpoCapability> Capabilities => Supported;

    /// <inheritdoc />
    public int MaxIdentifierLength => IdentifierLimit;

    /// <inheritdoc />
    public int MaxParameters => ParameterLimit;

    /// <inheritdoc />
    public bool HasConnectionSource => true;

    // D-185, card P1.F9.6: a pooled open and SELECT 1 with a short timeout; never the schema, the hook or the database checks. A server
    // that answers "cannot open the database" answers: creating the database is the activation's job.
    async Task Frelis.SPO.Core.Data.ISpoAvailabilityProbe.ProbeAsync(CancellationToken cancellationToken)
    {
        var connection = connectionFactory is null
            ? new SqlConnection(connectionString)
            : connectionFactory() ?? throw new InvalidOperationException(SqlServerMessages.ConnectionFactoryReturnedNull);
        await using (connection.ConfigureAwait(false))
        {
            try
            {
                if (connection.State != ConnectionState.Open)
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                var command = connection.CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.CommandText = "SELECT 1";
                    command.CommandTimeout = ProbeTimeoutSeconds;
                    await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (SqlException ex) when (SqlServerDatabaseCreator.IsDatabaseMissing(ex))
            {
                // The server answered.
            }
        }
    }

    private const int ProbeTimeoutSeconds = 5;

    // Error numbers of a server that cannot be reached or is not taking work: a timeout, no network path, a closed or reset connection,
    // a transient cloud error (40197, 40501, 40613, 49918 to 49920). A failed login or a missing right is not among them.
    private static readonly HashSet<int> UnreachableErrors = [-2, 2, 20, 53, 64, 121, 233, 10053, 10054, 10060, 10061, 11001, 40197, 40501, 40613, 49918, 49919, 49920];

    bool Frelis.SPO.Core.Data.ISpoAvailabilityProbe.IsUnreachable(Exception exception) => exception switch
    {
        SqlException server => server.Errors.Cast<SqlError>().Any(static error => UnreachableErrors.Contains(error.Number)) || UnreachableErrors.Contains(server.Number)
            || (server.Class >= 20 && Data.SqlServerErrorMap.MapOpenError(server) is not null),
        System.IO.IOException or System.Net.Sockets.SocketException or TimeoutException => true,
        _ => false,
    };

    /// <summary>Opens a connection. A database that does not exist yet is created when the schema is ensured, if the schema mode allows it.</summary>
    ISpoConnection ISpoProvider.Open()
    {
        try
        {
            return new SqlServerSpoConnection(this, OpenConnection());
        }
        catch (SqlException ex) when (OwnsConnectionString && SqlServerDatabaseCreator.IsDatabaseMissing(ex))
        {
            // Whether it may be created depends on the schema mode, which the model passes with the schema.
            return new SqlServerSpoConnection(this, null);
        }
        catch (SqlException ex) when (Data.SqlServerErrorMap.MapOpenError(ex) is { } unreachable)
        {
            throw unreachable;
        }
    }

    /// <summary>Opens a connection without blocking (D-81); a missing database is handled as in the sync open.</summary>
    async ValueTask<ISpoConnection> ISpoProvider.OpenAsync(CancellationToken cancellationToken)
    {
        try
        {
            return new SqlServerSpoConnection(this, await OpenConnectionAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (SqlException ex) when (OwnsConnectionString && SqlServerDatabaseCreator.IsDatabaseMissing(ex))
        {
            return new SqlServerSpoConnection(this, null);
        }
        catch (SqlException ex) when (Data.SqlServerErrorMap.MapOpenError(ex) is { } unreachable)
        {
            throw unreachable;
        }
    }

    /// <summary>Opening with a connection string is not supported: the provider was given its connection source when it was created.</summary>
    ISpoConnection ISpoProvider.Open(string connectionString) =>
        throw new InvalidOperationException(SqlServerMessages.ConnectionStringNotUsed);

    /// <summary>Opens a connection, runs the application's hook on it and checks the database the first time.</summary>
    internal SqlConnection OpenConnection(bool runHook = true)
    {
        var connection = connectionFactory is null
            ? new SqlConnection(connectionString)
            : connectionFactory() ?? throw new InvalidOperationException(SqlServerMessages.ConnectionFactoryReturnedNull);
        try
        {
            if (connection.State != ConnectionState.Open)
                connection.Open();
            if (runHook)
                RunConnectionHook(connection);
            CheckOnce(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>The async twin of <see cref="OpenConnection"/>: the driver's async open and an async read of the database facts.</summary>
    internal async Task<SqlConnection> OpenConnectionAsync(CancellationToken cancellationToken, bool runHook = true)
    {
        var connection = connectionFactory is null
            ? new SqlConnection(connectionString)
            : connectionFactory() ?? throw new InvalidOperationException(SqlServerMessages.ConnectionFactoryReturnedNull);
        try
        {
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            if (runHook)
                RunConnectionHook(connection);
            if (Volatile.Read(ref databaseChecked) == 0)
            {
                if (connectionFactory is not null)
                    SqlServerActivationChecks.CheckConnectionString(connection.ConnectionString);
                SqlServerActivationChecks.Check(await SqlServerActivationChecks.ReadFactsAsync(connection, cancellationToken).ConfigureAwait(false));
                Volatile.Write(ref databaseChecked, 1);
            }
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Creates the missing database of the connection string and opens a connection to it.</summary>
    internal SqlConnection CreateDatabaseAndOpen()
    {
        if (connectionString is null)
            throw new SpoSqlServerActivationException(SpoSqlServerActivationKind.DatabaseMissing, SqlServerMessages.DatabaseMissing);
        SqlServerDatabaseCreator.CreateIfMissing(connectionString);

        // The failed open may have left the pool in its error state, and a new database takes a moment to accept logins.
        using (var probe = new SqlConnection(connectionString))
            SqlConnection.ClearPool(probe);
        var delay = TimeSpan.FromMilliseconds(100);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return OpenConnection();
            }
            catch (SqlException ex) when (attempt < 30 && SqlServerDatabaseCreator.IsDatabaseMissing(ex))
            {
                Thread.Sleep(delay);
                if (delay < TimeSpan.FromSeconds(1))
                    delay += delay;
            }
        }
    }

    /// <summary>Prepares a connection the application passed in (CONN-01): the hook and the checks run once per connection object.</summary>
    internal void PrepareApplicationConnection(SqlConnection connection, SqlTransaction? transaction)
    {
        if (!prepared.TryAdd(connection, new object()))
            return;
        try
        {
            SqlServerActivationChecks.CheckConnectionString(connection.ConnectionString);
            RunConnectionHook(connection);
            SqlServerActivationChecks.CheckDatabase(connection, transaction);
        }
        catch
        {
            prepared.Remove(connection);
            throw;
        }
    }

    // The database and server facts do not change between connections, and the driver sets the session options the same way on
    // each of them, so the full check runs on the first connection of this provider. A failed check runs again on the next open.
    private void CheckOnce(SqlConnection connection)
    {
        if (Volatile.Read(ref databaseChecked) != 0)
            return;
        if (connectionFactory is not null)
            SqlServerActivationChecks.CheckConnectionString(connection.ConnectionString);
        SqlServerActivationChecks.CheckDatabase(connection, null);
        Volatile.Write(ref databaseChecked, 1);
    }

    // The hook runs before any FrankenSPO SQL. A failure becomes a coded exception that keeps the hook's exception (D-57).
    private void RunConnectionHook(SqlConnection connection)
    {
        if (connectionOpened is null)
            return;
        try
        {
            connectionOpened(connection);
        }
        catch (Exception ex)
        {
            throw new SpoSqlServerActivationException(SpoSqlServerActivationKind.ConnectionHook, SqlServerMessages.ConnectionHookFailed, ex);
        }
    }
}
