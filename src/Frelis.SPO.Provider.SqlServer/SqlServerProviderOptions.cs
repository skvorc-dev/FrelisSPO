using Microsoft.Data.SqlClient;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Provider.SqlServer;

/// <summary>Options of the SQL Server provider.</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SqlServerProviderOptions
{
    internal Action<SqlConnection>? ConnectionOpened { get; private set; }

    /// <summary>
    /// Runs application code on every connection the provider opens, after it is open and before any FrankenSPO statement (D-57):
    /// the place for an application role or a session setting the schema needs.
    /// </summary>
    /// <param name="hook">The callback. It is application code: a trust boundary like raw SQL.</param>
    /// <returns>These options, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="hook"/> is null.</exception>
    /// <remarks>
    /// A hook failure throws <see cref="SpoSqlServerActivationException"/> (<c>SPO1023</c>).
    /// The provider disposes connections it opened on failure. The application owns connections it supplied.
    /// The hook must preserve the session options required by filtered indexes (<c>SPO1099</c>).
    /// </remarks>
    public SqlServerProviderOptions OnConnectionOpened(Action<SqlConnection> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        ConnectionOpened = hook;
        return this;
    }

    /// <summary>Sets the database schema FrankenSPO's tables live in; the default is <c>dbo</c>.</summary>
    /// <value>A plain identifier of at most 128 characters. The schema must already exist.</value>
    /// <exception cref="ArgumentException">The value is not a valid identifier.</exception>
    public string Schema
    {
        get;
        set => field = new SqlIdentifier(value, SqlServerProvider.IdentifierLimit).Value;
    } = SqlServerProvider.DefaultSchema;
}
