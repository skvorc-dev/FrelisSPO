using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// The schema of keys the database generates (card P1.F20.1, D-135), shared by the provider test projects (the SQLite project owns this
/// file; the PostgreSQL project links it): classes with and without the attribute, a reference, a link table and a hierarchy.
/// </summary>
internal static class DatabaseKeyGolden
{
    /// <summary>
    /// The inserts of tables with a generated key (card P1.F20.2a), one per line: the key is left out and returned. A table of only a
    /// key names no value; a table without a generated key inserts as before.
    /// </summary>
    public static string Inserts(SqlRenderer renderer, ISpoProvider provider, bool tenantMode)
    {
        var notes = new SpoModelBuilder().AddModule<DkNoteModule>();
        if (tenantMode)
            notes.UseTenantMode();
        var tables = Tables(provider, tenantMode).Concat(notes.Build(provider).Schema.Tables);
        return string.Join("\n", tables.Where(static t => t.Name is "DkOrder" or "DkLine" or "DkTag" or "DkTicket")
            .Select(t => renderer.Insert(t, [.. t.Columns.Select(static _ => (object)0)]).Text));
    }

    public static IReadOnlyList<SchemaTable> Tables(ISpoProvider provider, bool tenantMode)
    {
        var builder = new SpoModelBuilder().AddModule<DkShopModule>();
        if (tenantMode)
            builder.UseTenantMode();
        return builder.Build(provider).Schema.Tables;
    }
}
