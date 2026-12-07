using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// A connection and transaction the "application" owns, as the provider's own types, for the shared CONN-01 suite. Raw SQL on it runs in the
/// transaction if one is open; it must be portable (double-quoted identifiers, single-quoted strings).
/// </summary>
public abstract class ApplicationConnection : IDisposable
{
    /// <summary>True while the connection is open.</summary>
    public abstract bool IsOpen { get; }

    /// <summary>Starts the application's transaction.</summary>
    public abstract void Begin();

    /// <summary>Commits the application's transaction.</summary>
    public abstract void Commit();

    /// <summary>Rolls the application's transaction back.</summary>
    public abstract void Rollback();

    /// <summary>Runs a statement on the connection, inside the transaction if one is open.</summary>
    public abstract void Execute(string sql);

    /// <summary>Runs a query on the connection, inside the transaction if one is open, and returns the first column of the first row.</summary>
    public abstract object? Scalar(string sql);

    /// <summary>Opens an ObjectSpace through the provider's overload, with the application's transaction or without one.</summary>
    public abstract ISpoObjectSpace OpenObjectSpace(SpoModel model, bool inTransaction, ISpoExecutionContext? context = null, SpoSchemaMode? schemaMode = null);

    /// <summary>Opens an ObjectSpace passing a transaction that belongs to a second connection.</summary>
    public abstract ISpoObjectSpace OpenObjectSpaceWithForeignTransaction(SpoModel model);

    /// <summary>Closes the connection.</summary>
    public abstract void Close();

    /// <summary>Disposes the connection and whatever the application still holds open.</summary>
    public abstract void Dispose();
}
