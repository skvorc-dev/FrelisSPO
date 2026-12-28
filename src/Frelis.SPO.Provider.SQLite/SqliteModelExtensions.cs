using Microsoft.Data.Sqlite;
using System.Data;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite.Data;

namespace Frelis.SPO.Provider.SQLite;

/// <summary>Opens an ObjectSpace on the application's own SQLite connection and transaction (CONN-01).</summary>
public static class SqliteModelExtensions
{
    /// <summary>Opens an ObjectSpace on a connection (and transaction) the application owns, for a gradual switch from existing data access.</summary>
    /// <param name="model">A model built with <see cref="SqliteProvider"/>.</param>
    /// <param name="connection">The application's open connection. Frelis SPO never opens, closes or disposes it, and it stays usable after the ObjectSpace is disposed.</param>
    /// <param name="transaction">
    /// The application's open transaction on <paramref name="connection"/>, or null. With a transaction, reads and saves run inside it: a save is a
    /// savepoint (committed to the transaction on success, rolled back to on failure), and nothing is ever committed or rolled back for the
    /// application. Without one, each save uses its own transaction on the connection, as for a connection FrankenSPO opened.
    /// </param>
    /// <param name="context">The execution context (CTX-01), or null for the empty context.</param>
    /// <param name="schemaMode">
    /// How the schema is checked on this connection. The default, null, checks without changing anything: <see cref="SpoSchemaMode.CheckOnly"/>,
    /// or <see cref="SpoSchemaMode.RequireCurrent"/> if the model was built with it. <see cref="SpoSchemaMode.CreateOrCheck"/> may be passed to
    /// create the tables in an empty database (inside the application's transaction if it has one); <see cref="SpoSchemaMode.Migrate"/> is refused.
    /// </param>
    /// <returns>An ObjectSpace; disposing it leaves the connection and the transaction open.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="model"/> or <paramref name="connection"/> is null.</exception>
    /// <exception cref="SpoApplicationConnectionException">The connection is closed (SPO1062), the transaction is not this connection's or no longer active (SPO1063), or foreign keys are off inside the open transaction (SPO1064).</exception>
    /// <exception cref="ArgumentException">The model was not built with the SQLite provider, or <paramref name="schemaMode"/> is <see cref="SpoSchemaMode.Migrate"/>.</exception>
    /// <remarks>
    /// Experimental (D-64). If the application rolls its transaction back after a save, the objects still look saved but the data is gone: dispose
    /// the ObjectSpace and open a new one. See <c>docs/architecture/objectspace.md</c>.
    /// </remarks>
    public static ISpoObjectSpace OpenObjectSpace(this SpoModel model, SqliteConnection connection, SqliteTransaction? transaction = null,
        ISpoExecutionContext? context = null, SpoSchemaMode? schemaMode = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(connection);
        var provider = model.Provider as SqliteProvider ?? throw new ArgumentException("The model was not built with the SQLite provider.", nameof(model));
        if (schemaMode == SpoSchemaMode.Migrate)
            throw new ArgumentException("Migrations are not applied on the application's connection; use ApplyMigrations on a source FrankenSPO opens.", nameof(schemaMode));
        if (connection.State != ConnectionState.Open)
            throw new SpoApplicationConnectionException(SpoApplicationConnectionKind.Closed, provider.Name);
        if (transaction is not null && !ReferenceEquals(transaction.Connection, connection))
            throw new SpoApplicationConnectionException(SpoApplicationConnectionKind.TransactionMismatch, provider.Name);

        provider.PrepareApplicationConnection(connection, transaction);
        var mode = schemaMode ?? (model.SchemaMode == SpoSchemaMode.RequireCurrent ? SpoSchemaMode.RequireCurrent : SpoSchemaMode.CheckOnly);
        var wrapper = new SqliteSpoConnection(connection) { OwnsConnection = false, ApplicationTransaction = transaction, CommitHooks = provider.CommitHooks };
        return model.OpenOn(wrapper, context, mode);
    }
}
