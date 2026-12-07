using Frelis.SPO.Provider.PostgreSQL.Schema;

namespace Frelis.SPO.Provider.PostgreSQL;

/// <summary>The settings of a <see cref="PostgreSqlProvider"/>, chosen once when the provider is created.</summary>
public sealed class PostgreSqlProviderOptions
{
    /// <summary>True when <see cref="UseSchemaChangeCounter"/> was called.</summary>
    internal bool SchemaChangeCounter { get; private set; }

    /// <summary>
    /// How many statements Npgsql keeps prepared per connection on a data source FrankenSPO builds from a connection string (default 50;
    /// 0 turns automatic preparation off).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    /// <remarks>
    /// Experimental (D-64). A statement is prepared on the server from its second use, which saves parsing and planning. A value the
    /// connection string sets itself (<c>Max Auto Prepare</c>, <c>Auto Prepare Min Usages</c>) always wins, and an application-owned
    /// <c>NpgsqlDataSource</c> is never changed. Turn it off behind PgBouncer in transaction mode.
    /// </remarks>
    public int MaxAutoPrepare
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = PostgreSqlProvider.DefaultMaxAutoPrepare;

    /// <summary>
    /// The maintenance database FrankenSPO connects to when creating a missing target database in <c>CreateOrCheck</c> or <c>Migrate</c>
    /// mode (default <c>postgres</c>; card P1.F12.17).
    /// </summary>
    /// <exception cref="ArgumentException">The value is null, empty or whitespace.</exception>
    /// <remarks>Experimental (D-64). Ignored when the provider uses an application-owned <c>NpgsqlDataSource</c>.</remarks>
    public string MaintenanceDatabase
    {
        get;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = value;
        }
    } = PostgreSqlDatabaseCreator.DefaultMaintenanceDatabase;

    /// <summary>
    /// Checks the schema at every open through the schema change counter that an administrator installed with
    /// <c>docs/sql/postgresql-schema-change-counter.sql</c>: each open reads the counter and skips the catalog fingerprint while it is
    /// unchanged (D-117, D-122).
    /// </summary>
    /// <returns>This object, for chaining.</returns>
    /// <remarks>
    /// <para>
    /// Experimental (D-64). Without the option a model checks the database once, at its first open, and later opens run no schema
    /// statement. The option turns the check at every open on by itself; <c>SpoModelBuilder.CheckSchemaOnEveryOpen()</c> is not needed
    /// next to it. Each open in <c>CreateOrCheck</c> or <c>CheckOnly</c> mode then reads the counter and checks that both event triggers
    /// of the script still exist and are enabled <c>ALWAYS</c>; an unchanged counter skips the fingerprint. A missing or disabled
    /// trigger, a missing counter table or no right to read it falls back to the fingerprint at that open, never to no check.
    /// </para>
    /// <para>
    /// FrankenSPO never creates the counter: the script needs a superuser. Event triggers do not fire in single-user mode or when a
    /// superuser sets <c>event_triggers = off</c>; raise the counter by hand after such maintenance (see the script). With the option
    /// the full check of <c>RequireCurrent</c> and <c>Migrate</c> runs at every open.
    /// </para>
    /// </remarks>
    public PostgreSqlProviderOptions UseSchemaChangeCounter()
    {
        SchemaChangeCounter = true;
        return this;
    }
}
