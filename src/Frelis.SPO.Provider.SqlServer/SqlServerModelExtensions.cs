using System.Data;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Resources;

namespace Frelis.SPO.Provider.SqlServer;

/// <summary>Opens an ObjectSpace on a SQL Server connection, and optionally a transaction, that the application owns (CONN-01, D-59).</summary>
/// <remarks>Experimental (D-64).</remarks>
public static class SqlServerModelExtensions
{
    /// <summary>Opens an ObjectSpace that works on the application's own connection and, if given, inside its transaction.</summary>
    /// <param name="model">A model built with <see cref="SqlServerProvider"/>.</param>
    /// <param name="connection">An open connection; it stays the application's and is never closed by Frelis SPO.</param>
    /// <param name="transaction">The application's transaction on that connection, or null. Each commit is a savepoint in it; the application commits or rolls back.</param>
    /// <param name="context">The execution context, or null.</param>
    /// <param name="schemaMode">How the schema is checked. Null uses <see cref="SpoSchemaMode.RequireCurrent"/> for a model in that mode, and <see cref="SpoSchemaMode.CheckOnly"/> otherwise.</param>
    /// <returns>The ObjectSpace.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="model"/> or <paramref name="connection"/> is null.</exception>
    /// <exception cref="SpoApplicationConnectionException">The connection is closed (<c>SPO1062</c>), or the transaction belongs to another connection or has ended (<c>SPO1063</c>).</exception>
    /// <exception cref="ArgumentException">The model was built with a different provider, or <paramref name="schemaMode"/> is <see cref="SpoSchemaMode.Migrate"/>.</exception>
    /// <exception cref="SpoSqlServerActivationException">The server, the database or the connection's settings are refused.</exception>
    /// <remarks>
    /// The first open of a database in a schema mode checks the schema on this connection. Inside a transaction that check cannot be repeated
    /// when SQL Server ends it as a deadlock victim, which can happen while schemas change in the same database: the transaction is already
    /// rolled back, and the call throws <c>SpoDeadlockException</c>; run the transaction again. To keep the check out of your transactions,
    /// open one ObjectSpace without a transaction first, for example at start: that check is repeated after a deadlock, and later opens of the
    /// same database in the same mode run none (unless the model checks at every open).
    /// </remarks>
    public static ISpoObjectSpace OpenObjectSpace(this SpoModel model, SqlConnection connection, SqlTransaction? transaction = null,
        ISpoExecutionContext? context = null, SpoSchemaMode? schemaMode = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(connection);
        var provider = model.Provider as SqlServerProvider ?? throw new ArgumentException(SqlServerMessages.NotSqlServerModel, nameof(model));
        if (schemaMode == SpoSchemaMode.Migrate)
            throw new ArgumentException(SqlServerMessages.MigrateOnApplicationConnection, nameof(schemaMode));
        if (connection.State != ConnectionState.Open)
            throw new SpoApplicationConnectionException(SpoApplicationConnectionKind.Closed, provider.Name);
        if (transaction is not null && !ReferenceEquals(transaction.Connection, connection))
            throw new SpoApplicationConnectionException(SpoApplicationConnectionKind.TransactionMismatch, provider.Name);

        provider.PrepareApplicationConnection(connection, transaction);
        var mode = schemaMode ?? (model.SchemaMode == SpoSchemaMode.RequireCurrent ? SpoSchemaMode.RequireCurrent : SpoSchemaMode.CheckOnly);
        var wrapper = new SqlServerSpoConnection(provider, connection) { OwnsConnection = false, ApplicationTransaction = transaction };
        return model.OpenOn(wrapper, context, mode);
    }
}
