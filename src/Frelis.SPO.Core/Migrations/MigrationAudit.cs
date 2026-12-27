using System.Data.Common;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Collects the audit events that belong to a native migration runner's history transaction.</summary>
internal sealed class MigrationAudit(SchemaModel model, IReadOnlySet<string> existing)
{
    private bool tablesExist = HasAuditTables(model, existing);
    private List<SchemaHistoryRecord>? entries;

    public void Adopted(SchemaHistoryRecord record)
    {
        if (tablesExist && model.History!.Baselines.Any(baseline => baseline.Stream == record.Stream))
            (entries ??= []).Add(record);
    }

    public void Applied(SchemaHistoryRecord record, IReadOnlySet<string> tableNames)
    {
        var existedBefore = tablesExist;
        tablesExist = HasAuditTables(model, tableNames);
        if (existedBefore && tablesExist)
            (entries ??= []).Add(record);
    }

    private static bool HasAuditTables(SchemaModel schema, IReadOnlySet<string> names) =>
        schema.MigrationAudit is { } audit && names.Contains(audit.Entries.Name)
        && names.Contains(audit.Values.Name) && names.Contains(audit.Seals.Name);

    public void Write(DbConnection connection, DbTransaction transaction, ISqlDialect dialect,
        Func<string, SchemaTable, SchemaColumn, object?, DbParameter> parameter)
    {
        if (entries is not { Count: > 0 } || model.MigrationAudit is not { } audit)
            return;

        var table = audit.Entries;
        var columns = table.Columns;
        var (sql, markers) = InsertCommand(table, dialect);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;

        var tenantMode = columns.Any(column => column.Name == AuditTables.TenantId);
        var companyMode = columns.Any(column => column.Name == AuditTables.CompanyId);
        var transactionId = SpoGuid.NewVersion7(audit.Clock);
        foreach (var record in entries)
        {
            var now = audit.Clock.GetUtcNow();
            var reason = FormattableString.Invariant($"stream={record.Stream} version={record.Version} checksum={record.Checksum} duration_ms={record.DurationMs} status={record.Kind}");
            var entry = new AuditCanonicalWriter.EntryInput(tenantMode, Guid.Empty, SpoGuid.NewVersion7(audit.Clock, now),
                null, AuditWriter.WholeMicroseconds(now), null, AuditEntryBuilder.ActorOf(null, "migration"), null, null,
                SpoAuditKind.Migration, null, null, null, null, null, null, transactionId,
                null, null, AuditEntryBuilder.Sanitize(reason, AuditTables.ReasonLength), null);
            var row = AuditEntryBuilder.BuildAdminRow(in entry, companyMode);
            command.Parameters.Clear();
            for (var index = 0; index < columns.Count; index++)
                command.Parameters.Add(parameter(markers[index], table, columns[index], row[index]));
            try
            {
                command.ExecuteNonQuery();
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                throw new SpoMigrationRunException(SpoMigrationRunKind.MigrationFailed, record.Stream, record.Version, record.Name, failure);
            }
        }
    }

    internal static (string Sql, string[] Markers) InsertCommand(SchemaTable table, ISqlDialect dialect)
    {
        var columns = string.Join(", ", table.Columns.Select(column => dialect.QuoteIdentifier(column.Name)));
        var markers = Enumerable.Range(0, table.Columns.Count).Select(dialect.ParameterMarker).ToArray();
        return ($"INSERT INTO {dialect.QuoteTable(table.Name)} ({columns}) VALUES ({string.Join(", ", markers)})", markers);
    }
}
