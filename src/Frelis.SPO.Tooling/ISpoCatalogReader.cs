using System.Data.Common;

namespace Frelis.SPO.Tooling;

/// <summary>Reads the schema of an existing database using its provider's catalog.</summary>
public interface ISpoCatalogReader
{
    /// <summary>Reads tables, columns, keys, indexes and views without writing to the database.</summary>
    /// <param name="connection">An open provider connection with no active transaction. The caller retains ownership.</param>
    /// <param name="options">Optional schema and table filters.</param>
    /// <param name="cancellationToken">Cancels the catalog read.</param>
    /// <returns>The catalog entries and their provider metadata for the selected schema and tables.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="connection"/> is closed or belongs to a different provider.</exception>
    /// <exception cref="OperationCanceledException">The cancellation token was signaled.</exception>
    Task<SpoCatalogModel> ReadAsync(DbConnection connection, SpoCatalogReadOptions? options = null,
        CancellationToken cancellationToken = default);
}
