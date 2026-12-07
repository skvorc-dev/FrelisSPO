using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Schema;

/// <summary>Keeps the rows of the type table (D-84, card P1.F2b.3): written by the modes that create or migrate, compared by <c>CheckOnly</c>.</summary>
/// <remarks>
/// Upsert only by <c>type_id</c>, never a delete: two models, or two named data layers, that share a database and a prefix must not remove each
/// other's rows, and a class removed from the model keeps its row while rows of that type may remain. A rename updates the row; the Guid never
/// changes. <c>RequireCurrent</c> neither writes nor compares. A row of a type the model does not know is never a difference: module subsets of
/// one database (step F9) and other models share the table and its prefix.
/// </remarks>
internal static class TypeTableSync
{
    public static void Run(ISpoConnection connection, SchemaTable table, IReadOnlyList<TypeRow> rows, SpoSchemaMode mode)
    {
        switch (mode)
        {
            case SpoSchemaMode.CheckOnly:
                Check(table, rows, connection.Query(All(table)));
                break;
            case SpoSchemaMode.CreateOrCheck or SpoSchemaMode.Migrate:
                var missing = Plan(table, rows, connection.Query(All(table)));
                if (missing.Count == 0)
                    break;
                try
                {
                    using var transaction = connection.BeginTransaction();
                    foreach (var row in missing)
                        Write(connection, transaction, table, row);
                    transaction.Commit();
                }
                catch (Exception) when (Plan(table, rows, connection.Query(All(table))).Count == 0)
                {
                    // Another process wrote the same rows first (a duplicate key): the table is as wanted.
                }
                break;
        }
    }

    public static async Task RunAsync(ISpoConnection connection, SchemaTable table, IReadOnlyList<TypeRow> rows, SpoSchemaMode mode, CancellationToken cancellationToken)
    {
        switch (mode)
        {
            case SpoSchemaMode.CheckOnly:
                Check(table, rows, await connection.QueryAsync(All(table), cancellationToken).ConfigureAwait(false));
                break;
            case SpoSchemaMode.CreateOrCheck or SpoSchemaMode.Migrate:
                var missing = Plan(table, rows, await connection.QueryAsync(All(table), cancellationToken).ConfigureAwait(false));
                if (missing.Count == 0)
                    break;
                try
                {
                    var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                    await using (transaction.ConfigureAwait(false))
                    {
                        foreach (var row in missing)
                            await WriteAsync(connection, transaction, table, row, cancellationToken).ConfigureAwait(false);
                        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested && Plan(table, rows, connection.Query(All(table))).Count == 0)
                {
                    // Another process wrote the same rows first (a duplicate key): the table is as wanted.
                }
                break;
        }
    }

    private static SpoQuery All(SchemaTable table) => new(table, null, [], null, null);

    // The rows to write: those the database lacks or has with other values.
    private static List<(TypeRow Row, bool Exists)> Plan(SchemaTable table, IReadOnlyList<TypeRow> rows, IReadOnlyList<IReadOnlyList<object?>> found)
    {
        var have = found.ToDictionary(static r => (Guid)r[0]!, static r => (Name: (string)r[1]!, Class: (string)r[2]!, Root: (string)r[3]!));
        var plan = new List<(TypeRow, bool)>();
        foreach (var row in rows)
        {
            if (!have.TryGetValue(row.Id, out var existing))
                plan.Add((row, false));
            else if (existing != (row.Name, row.Class, row.Root))
                plan.Add((row, true));
        }
        return plan;
    }

    private static void Check(SchemaTable table, IReadOnlyList<TypeRow> rows, IReadOnlyList<IReadOnlyList<object?>> found)
    {
        var have = found.ToDictionary(static r => (Guid)r[0]!, static r => (Name: (string)r[1]!, Class: (string)r[2]!, Root: (string)r[3]!));
        var differences = new List<SpoSchemaDifference>();
        foreach (var row in rows)
        {
            if (!have.TryGetValue(row.Id, out var existing))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.TypeRowMissing, table.Name, row.Class));
            else if (existing != (row.Name, row.Class, row.Root))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.TypeRowDiffers, table.Name, row.Class));
        }
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
    }

    private static void Write(ISpoConnection connection, ISpoTransaction transaction, SchemaTable table, (TypeRow Row, bool Exists) item)
    {
        var (row, exists) = item;
        if (exists)
        {
            connection.Update(transaction, table, new SpoKeyValue(row.Id), Changes(row), null, null);
            return;
        }
        connection.Insert(transaction, table, [row.Id, row.Name, row.Class, row.Root]);
    }

    private static async Task WriteAsync(ISpoConnection connection, ISpoTransaction transaction, SchemaTable table, (TypeRow Row, bool Exists) item, CancellationToken ct)
    {
        var (row, exists) = item;
        if (exists)
        {
            await connection.UpdateAsync(transaction, table, new SpoKeyValue(row.Id), Changes(row), null, null, ct).ConfigureAwait(false);
            return;
        }
        await connection.InsertAsync(transaction, table, [row.Id, row.Name, row.Class, row.Root], ct).ConfigureAwait(false);
    }

    private static SpoColumnValue[] Changes(TypeRow row) =>
    [
        new(TypeTable.TypeName, row.Name),
        new(TypeTable.ClassName, row.Class),
        new(TypeTable.RootName, row.Root),
    ];
}
