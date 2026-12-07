using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Schema;

/// <summary>A foreign key as a database catalog describes it: its columns in order and the table and columns it refers to.</summary>
/// <param name="Columns">The referring columns, in key order.</param>
/// <param name="ReferencedTable">The table referred to.</param>
/// <param name="ReferencedColumns">The referred columns, in the order of <paramref name="Columns"/>.</param>
internal sealed record ActualForeignKey(IReadOnlyList<string> Columns, string ReferencedTable, IReadOnlyList<string> ReferencedColumns);

/// <summary>Compares the foreign keys of a model table with those a catalog reports, by shape (card P1.F10.3a).</summary>
/// <remarks>
/// Nothing here talks to a database. A foreign key of the model is found when the catalog has one with the same columns in the same
/// order that refers to the same table and the same columns; its name is not compared (P1.F10.2: an adopted or older schema may name
/// its constraints differently). A foreign key the model does not have is not looked at. The providers run it in
/// <see cref="SpoSchemaMode.CheckOnly"/> in tenant or company mode only, where the composite foreign key is what keeps a reference inside
/// its tenant or company (D-88, D-156).
/// </remarks>
internal static class SchemaForeignKeyCheck
{
    /// <summary>Whether a schema check compares foreign keys: in <see cref="SpoSchemaMode.CheckOnly"/> of a model in tenant or company mode.</summary>
    public static bool Applies(SchemaModel model, SpoSchemaMode mode) => mode == SpoSchemaMode.CheckOnly && (model.TenantColumn is not null || model.CompanyColumn is not null);

    /// <summary>Whether the check after a migration compares the foreign keys of <paramref name="tables"/>: in tenant or company mode.</summary>
    public static bool Applies(IEnumerable<SchemaTable> tables) => tables.Any(static t => t.TenantColumn is not null || t.CompanyMode);

    /// <summary>Adds one <see cref="SpoSchemaMismatchKind.ForeignKeyMissing"/> per foreign key of <paramref name="table"/> the catalog does not have, in model order.</summary>
    /// <param name="table">The model table.</param>
    /// <param name="actual">The foreign keys the catalog reports for the table.</param>
    /// <param name="names">How the database compares names.</param>
    /// <param name="differences">The list the differences are added to; a difference names the table and the foreign key's columns.</param>
    public static void Collect(SchemaTable table, IEnumerable<ActualForeignKey> actual, IEqualityComparer<string> names, List<SpoSchemaDifference> differences)
    {
        if (table.ForeignKeys.Count == 0)
            return;
        var found = actual.ToList();
        foreach (var key in table.ForeignKeys)
        {
            if (!found.Exists(f => names.Equals(f.ReferencedTable, key.ReferencedTable) && f.Columns.SequenceEqual(key.Columns, names)
                && f.ReferencedColumns.SequenceEqual(key.ReferencedColumns, names)))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.ForeignKeyMissing, table.Name, string.Join(", ", key.Columns)));
        }
    }
}
