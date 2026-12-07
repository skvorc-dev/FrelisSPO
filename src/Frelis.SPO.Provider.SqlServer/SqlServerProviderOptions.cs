using Microsoft.Data.SqlClient;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Provider.SqlServer;

/// <summary>Options of the SQL Server provider.</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SqlServerProviderOptions
{
    internal Action<SqlConnection>? ConnectionOpened { get; private set; }

    internal string Schema { get; private set; } = SqlServerProvider.DefaultSchema;

    /// <summary>
    /// Runs application code on every connection the provider opens, after it is open and before any FrankenSPO statement (D-57):
    /// the place for an application role or a session setting the schema needs.
    /// </summary>
    /// <param name="hook">The callback. It is application code: a trust boundary like raw SQL.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>
    /// An exception in it fails the open with <see cref="SpoSqlServerActivationException"/> (<c>SPO1023</c>) and closes the connection.
    /// The hook must leave the session options that filtered indexes need as the driver sets them (<c>SPO1099</c>).
    /// </remarks>
    public SqlServerProviderOptions OnConnectionOpened(Action<SqlConnection> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        ConnectionOpened = hook;
        return this;
    }

    /// <summary>Sets the database schema FrankenSPO's tables live in; the default is <c>dbo</c>.</summary>
    /// <param name="schema">The schema name: a plain identifier of at most 128 characters. FrankenSPO does not create the schema.</param>
    /// <returns>These options, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="schema"/> is not a valid identifier.</exception>
    public SqlServerProviderOptions UseSchema(string schema)
    {
        Schema = new SqlIdentifier(schema, SqlServerProvider.IdentifierLimit).Value;
        return this;
    }
}
