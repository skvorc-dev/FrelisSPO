using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Schema;

/// <summary>A hierarchy with a legacy type column: the names, the ids of the database and the type name of each class.</summary>
internal sealed record LegacyTypeHierarchy(SpoLegacyTypeColumn Names, SpoLegacyTypeIds Ids, IReadOnlyList<(Guid Id, string Name, string Class)> Classes);

/// <summary>Reads the application's own type table when a database is activated, and adds the rows of new classes (D-118 (1), card P1.F20.7).</summary>
/// <remarks>
/// The table is not part of the model's schema: FrankenSPO never creates or alters it and never changes or deletes a row. A missing class is a
/// difference unless the mode creates or migrates and the provider reads a generated key back; the id is then the table's own generator's.
/// </remarks>
internal static class LegacyTypeTable
{
    // The id is read as nullable: a table whose id column has no generator answers the insert with NULL.
    private static SchemaTable Table(SpoLegacyTypeColumn names) => new(names.TypeTable,
    [
        new SchemaColumn(names.IdColumn, SpoStorageType.Int32, true) { IsGenerated = true },
        new SchemaColumn(names.NameColumn, SpoStorageType.String, false),
    ], [names.IdColumn]);

    public static async Task ReadAsync(bool async, ISpoConnection connection, SpoLegacyTypeColumn names,
        IEnumerable<LegacyTypeHierarchy> hierarchies, bool canAdd, CancellationToken ct)
    {
        var table = Table(names);
        var found = await RowsAsync(async, connection, table, ct).ConfigureAwait(false);
        var classes = hierarchies.SelectMany(static hierarchy => hierarchy.Classes).ToArray();
        var missing = classes.Where(c => !found.ContainsKey(c.Name)).ToArray();
        // Card P1.CR.6: rows added inside the application's transaction are gone if it rolls back, so their ids are only provisional; so are
        // those a later read in such a transaction sees again.
        var inTransaction = connection is Data.IApplicationTransactionConnection { InApplicationTransaction: true };
        var added = false;
        if (missing.Length > 0 && canAdd)
        {
            added = inTransaction;
            foreach (var name in missing.Select(static item => item.Name).Distinct(StringComparer.Ordinal))
                await AddAsync(async, connection, table, name, ct).ConfigureAwait(false);
            found = await RowsAsync(async, connection, table, ct).ConfigureAwait(false);
            missing = classes.Where(c => !found.ContainsKey(c.Name)).ToArray();
        }
        if (missing.Length > 0)
            throw new SpoSchemaMismatchException([.. missing.Select(c => new SpoSchemaDifference(SpoSchemaMismatchKind.TypeRowMissing, table.Name, c.Class))]);
        foreach (var hierarchy in hierarchies)
            if (!hierarchy.Ids.Take(hierarchy.Classes.ToDictionary(static c => c.Id, c => found[c.Name]), added, inTransaction))
                throw new SpoSchemaMismatchException([.. hierarchy.Classes.Select(c => new SpoSchemaDifference(SpoSchemaMismatchKind.TypeRowDiffers, table.Name, c.Class))]);
    }

    private static async Task<Dictionary<string, int[]>> RowsAsync(bool async, ISpoConnection connection, SchemaTable table, CancellationToken ct)
    {
        var query = new SpoQuery(table, null, [], null, null);
        var rows = async ? await connection.QueryAsync(query, ct).ConfigureAwait(false) : connection.Query(query);
        return rows.Where(static r => r[0] is int && r[1] is string)
            .GroupBy(static r => (string)r[1]!, static r => (int)r[0]!, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.Distinct().Order().ToArray(), StringComparer.Ordinal);
    }

    // One row in its own transaction. Another process may add the same name at the same moment: a failure is none when the row is there.
    // On PostgreSQL the table is locked first and its sequence moved past the largest id, which the older application may have written by hand.
    private static async Task AddAsync(bool async, ISpoConnection connection, SchemaTable table, string name, CancellationToken ct)
    {
        try
        {
            var transaction = async ? await connection.BeginTransactionAsync(ct).ConfigureAwait(false) : connection.BeginTransaction();
            try
            {
                if (connection is Data.ITypeRowConnection rows
                    && await rows.PrepareTypeRowAsync(async, transaction, table, table.Columns[0].Name, table.Columns[1].Name, name, ct).ConfigureAwait(false))
                {
                    if (async)
                        await transaction.CommitAsync(ct).ConfigureAwait(false);
                    else
                        transaction.Commit();
                    return;
                }
                var generated = async
                    ? await connection.InsertAsync(transaction, table, [null, name], ct).ConfigureAwait(false)
                    : connection.Insert(transaction, table, [null, name]);
                if (generated.Count != 1 || generated[0] is null)
                    throw NoGenerator(table, null);
                if (async)
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                else
                    transaction.Commit();
            }
            finally
            {
                if (async)
                    await transaction.DisposeAsync().ConfigureAwait(false);
                else
                    transaction.Dispose();
            }
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            if ((await RowsAsync(async, connection, table, ct).ConfigureAwait(false)).ContainsKey(name))
                return;
            // The database refused the insert that names no id (SQLite answers a missing generator with its own NOT NULL error).
            if (failure is SpoConstraintViolationException or System.Data.Common.DbException { IsTransient: false })
                throw NoGenerator(table, failure);
            throw;
        }
    }

    private static SpoModelException NoGenerator(SchemaTable table, Exception? cause) =>
        cause is null ? new(SpoModelException.TypeTableWithoutGenerator, CoreMessages.ModelTypeTableWithoutGenerator(table.Name))
            : new(SpoModelException.TypeTableWithoutGenerator, CoreMessages.ModelTypeTableWithoutGenerator(table.Name), cause);
}
