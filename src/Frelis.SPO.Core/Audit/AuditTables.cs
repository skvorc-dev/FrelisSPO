using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Audit;

/// <summary>Whether a table is an audit table and whether it allows the sealer's one-time <c>seq</c> assignment (card P1.F15.2).</summary>
internal enum AuditTableKind
{
    None = 0,
    Entries = 1,
    AppendOnly = 2,
}

/// <summary>
/// The five system tables of the audit trail (D-92, card P1.F15.2): <c>spo_audit</c>, <c>spo_audit_value</c>, <c>spo_audit_seal</c>,
/// <c>spo_audit_read</c>, and <c>spo_audit_read_key</c>, in FrankenSPO-owned migration streams.
/// </summary>
internal static class AuditTables
{
    public const string Stream = "frankenspo-audit";
    public const string ReadStream = "frankenspo-audit-reads";

    public const string AuditName = "spo_audit";
    public const string ValueName = "spo_audit_value";
    public const string SealName = "spo_audit_seal";
    public const string ReadName = "spo_audit_read";
    public const string ReadKeyName = "spo_audit_read_key";

    // Common & spo_audit columns
    public const string Id = "id";
    public const string TenantId = "tenant_id";
    public const string CompanyId = "company_id";
    public const string Seq = "seq";
    public const string OccurredAt = "occurred_at";
    public const string ActorId = "actor_id";
    public const string Actor = "actor";
    public const string OnBehalfId = "on_behalf_id";
    public const string OnBehalf = "on_behalf";
    public const string Kind = "kind";
    public const string EntityId = "entity_id";
    public const string EntityName = "entity_name";
    public const string EntityKey = "entity_key";
    public const string RowVersion = "row_version";
    public const string RelatedEntityId = "related_entity_id";
    public const string RelatedEntityKey = "related_entity_key";
    public const string EntryHash = "entry_hash";
    public const string TransactionId = "transaction_id";
    public const string CorrelationId = "correlation_id";
    public const string CausationId = "causation_id";
    public const string Reason = "reason";
    public const string ClientInfo = "client_info";

    // spo_audit_value columns
    public const string AuditId = "audit_id";
    public const string FieldNumber = "field_number";
    public const string FieldName = "field_name";
    public const string Treatment = "treatment";
    public const string OldValue = "old_value";
    public const string NewValue = "new_value";
    public const string OldHint = "old_hint";
    public const string NewHint = "new_hint";
    public const string KeyId = "key_id";

    // spo_audit_seal columns
    public const string SealNumber = "seal_number";
    public const string FromSeq = "from_seq";
    public const string ToSeq = "to_seq";
    public const string SealedAt = "sealed_at";
    public const string EntriesHash = "entries_hash";
    public const string PreviousSealHash = "previous_seal_hash";
    public const string SealHash = "seal_hash";

    // spo_audit_read / spo_audit_read_key columns
    public const string FilterText = "filter_text";
    public const string RowCount = "row_count";
    public const string Truncated = "truncated";
    public const string ReadId = "read_id";

    // Column lengths (sized so composite indexes stay within SQL Server's 900-byte key limit even in tenant mode).
    public const int ActorLength = 250;
    public const int NameLength = 200;
    public const int EntityKeyLength = 400;
    public const int CorrelationLength = 200;
    public const int ReasonLength = 1000;
    public const int ClientInfoLength = 500;
    public const int HintLength = 200;

    /// <summary>Identifies whether <paramref name="tableName"/> (with or without application prefix) is an audit table.</summary>
    public static AuditTableKind KindOf(string tableName)
    {
        if (tableName.EndsWith(AuditName, StringComparison.Ordinal))
            return AuditTableKind.Entries;
        if (tableName.EndsWith(ValueName, StringComparison.Ordinal)
            || tableName.EndsWith(SealName, StringComparison.Ordinal)
            || tableName.EndsWith(ReadName, StringComparison.Ordinal)
            || tableName.EndsWith(ReadKeyName, StringComparison.Ordinal))
            return AuditTableKind.AppendOnly;
        return AuditTableKind.None;
    }

    /// <summary>Compares a stored, whole-microsecond audit time against an arbitrary UTC clock boundary without rounding rows in or out.</summary>
    internal static SpoComparisonPredicate OccurredAtBoundary(SpoComparisonOperator operation, DateTime utc)
    {
        var remainder = utc.Ticks % TimeSpan.TicksPerMicrosecond;
        var ticks = utc.Ticks - remainder;
        // Greater-than and less-than-or-equal use the floor; greater-than-or-equal and less-than use the ceiling.
        if (remainder != 0 && operation is SpoComparisonOperator.GreaterThanOrEqual or SpoComparisonOperator.LessThan)
        {
            if (ticks <= DateTime.MaxValue.Ticks - TimeSpan.TicksPerMicrosecond)
                ticks += TimeSpan.TicksPerMicrosecond;
            else
                // At the last representable microsecond, change the inclusive/strict operator instead of overflowing.
                operation = operation == SpoComparisonOperator.GreaterThanOrEqual
                    ? SpoComparisonOperator.GreaterThan : SpoComparisonOperator.LessThanOrEqual;
        }
        return new SpoComparisonPredicate(OccurredAt, operation, new DateTime(ticks, DateTimeKind.Utc));
    }

    public static SchemaTable AuditTable(string? prefix, SpoStorageFormats formats, int maxId, bool tenantMode, bool companyMode)
    {
        var name = (prefix ?? string.Empty) + AuditName;
        var cols = new List<SchemaColumn>();
        if (tenantMode)
            cols.Add(new SchemaColumn(TenantId, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(Id, SpoStorageType.Guid, false, formats.Guid));
        if (companyMode)
            cols.Add(new SchemaColumn(CompanyId, SpoStorageType.Guid, true, formats.Guid));
        cols.Add(new SchemaColumn(Seq, SpoStorageType.Int64, true));
        cols.Add(new SchemaColumn(OccurredAt, SpoStorageType.DateTime, false, DateTimeFormat: formats.DateTime));
        cols.Add(new SchemaColumn(ActorId, SpoStorageType.Guid, true, formats.Guid));
        cols.Add(new SchemaColumn(Actor, SpoStorageType.String, false) { MaxLength = ActorLength });
        cols.Add(new SchemaColumn(OnBehalfId, SpoStorageType.Guid, true, formats.Guid));
        cols.Add(new SchemaColumn(OnBehalf, SpoStorageType.String, true) { MaxLength = ActorLength });
        cols.Add(new SchemaColumn(Kind, SpoStorageType.Int32, false));
        cols.Add(new SchemaColumn(EntityId, SpoStorageType.Guid, true, formats.Guid));
        cols.Add(new SchemaColumn(EntityName, SpoStorageType.String, true) { MaxLength = NameLength });
        cols.Add(new SchemaColumn(EntityKey, SpoStorageType.String, true) { MaxLength = EntityKeyLength });
        cols.Add(new SchemaColumn(RowVersion, SpoStorageType.Int64, true));
        cols.Add(new SchemaColumn(RelatedEntityId, SpoStorageType.Guid, true, formats.Guid));
        cols.Add(new SchemaColumn(RelatedEntityKey, SpoStorageType.String, true) { MaxLength = EntityKeyLength });
        cols.Add(new SchemaColumn(EntryHash, SpoStorageType.Binary, true));
        cols.Add(new SchemaColumn(TransactionId, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(CorrelationId, SpoStorageType.String, true) { MaxLength = CorrelationLength });
        cols.Add(new SchemaColumn(CausationId, SpoStorageType.String, true) { MaxLength = CorrelationLength });
        cols.Add(new SchemaColumn(Reason, SpoStorageType.String, true) { MaxLength = ReasonLength });
        cols.Add(new SchemaColumn(ClientInfo, SpoStorageType.String, true) { MaxLength = ClientInfoLength });

        string[] pk = tenantMode ? [TenantId, Id] : [Id];
        string[] idxEntity = tenantMode ? [TenantId, EntityId, EntityKey, OccurredAt] : [EntityId, EntityKey, OccurredAt];
        string[] idxRelated = tenantMode ? [TenantId, RelatedEntityId, RelatedEntityKey, OccurredAt] : [RelatedEntityId, RelatedEntityKey, OccurredAt];
        string[] idxActor = tenantMode ? [TenantId, ActorId, OccurredAt] : [ActorId, OccurredAt];
        string[] idxTx = tenantMode ? [TenantId, TransactionId] : [TransactionId];
        string[] idxSeq = tenantMode ? [TenantId, Seq] : [Seq];

        return new SchemaTable(name, cols, pk)
        {
            Indexes =
            [
                new SchemaIndex(SchemaNames.Index(name, idxEntity, maxId, unique: false), idxEntity, isUnique: false),
                new SchemaIndex(SchemaNames.Index(name, idxRelated, maxId, unique: false), idxRelated, isUnique: false),
                new SchemaIndex(SchemaNames.Index(name, idxActor, maxId, unique: false), idxActor, isUnique: false),
                new SchemaIndex(SchemaNames.Index(name, idxTx, maxId, unique: false), idxTx, isUnique: false),
                new SchemaIndex(SchemaNames.Index(name, idxSeq, maxId, unique: false), idxSeq, isUnique: false),
            ],
        };
    }

    public static SchemaTable ValueTable(string? prefix, SpoStorageFormats formats, int maxId, bool tenantMode)
    {
        var name = (prefix ?? string.Empty) + ValueName;
        var cols = new List<SchemaColumn>();
        if (tenantMode)
            cols.Add(new SchemaColumn(TenantId, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(Id, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(AuditId, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(FieldNumber, SpoStorageType.Int32, false));
        cols.Add(new SchemaColumn(FieldName, SpoStorageType.String, false) { MaxLength = NameLength });
        cols.Add(new SchemaColumn(Treatment, SpoStorageType.Int32, false));
        cols.Add(new SchemaColumn(OldValue, SpoStorageType.String, true));
        cols.Add(new SchemaColumn(NewValue, SpoStorageType.String, true));
        cols.Add(new SchemaColumn(OldHint, SpoStorageType.String, true) { MaxLength = HintLength });
        cols.Add(new SchemaColumn(NewHint, SpoStorageType.String, true) { MaxLength = HintLength });
        cols.Add(new SchemaColumn(KeyId, SpoStorageType.Guid, true, formats.Guid));

        string[] pk = tenantMode ? [TenantId, Id] : [Id];
        string[] idxAudit = tenantMode ? [TenantId, AuditId] : [AuditId];
        return new SchemaTable(name, cols, pk)
        {
            Indexes = [new SchemaIndex(SchemaNames.Index(name, idxAudit, maxId, unique: false), idxAudit, isUnique: false)],
        };
    }

    public static SchemaTable SealTable(string? prefix, SpoStorageFormats formats, int maxId, bool tenantMode)
    {
        var name = (prefix ?? string.Empty) + SealName;
        var cols = new List<SchemaColumn>();
        if (tenantMode)
            cols.Add(new SchemaColumn(TenantId, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(Id, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(SealNumber, SpoStorageType.Int64, false));
        cols.Add(new SchemaColumn(FromSeq, SpoStorageType.Int64, false));
        cols.Add(new SchemaColumn(ToSeq, SpoStorageType.Int64, false));
        cols.Add(new SchemaColumn(SealedAt, SpoStorageType.DateTime, false, DateTimeFormat: formats.DateTime));
        cols.Add(new SchemaColumn(EntriesHash, SpoStorageType.Binary, false));
        cols.Add(new SchemaColumn(PreviousSealHash, SpoStorageType.Binary, true));
        cols.Add(new SchemaColumn(SealHash, SpoStorageType.Binary, false));
        cols.Add(new SchemaColumn(KeyId, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(Kind, SpoStorageType.Int32, false));

        string[] pk = tenantMode ? [TenantId, Id] : [Id];
        string[] idxSeal = tenantMode ? [TenantId, SealNumber] : [SealNumber];
        return new SchemaTable(name, cols, pk)
        {
            Indexes = [new SchemaIndex(SchemaNames.Index(name, idxSeal, maxId, unique: true), idxSeal, isUnique: true)],
        };
    }

    public static SchemaTable ReadTable(string? prefix, SpoStorageFormats formats, int maxId, bool tenantMode, bool companyMode)
    {
        var name = (prefix ?? string.Empty) + ReadName;
        var cols = new List<SchemaColumn>();
        if (tenantMode)
            cols.Add(new SchemaColumn(TenantId, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(Id, SpoStorageType.Guid, false, formats.Guid));
        if (companyMode)
            cols.Add(new SchemaColumn(CompanyId, SpoStorageType.Guid, true, formats.Guid));
        cols.Add(new SchemaColumn(OccurredAt, SpoStorageType.DateTime, false, DateTimeFormat: formats.DateTime));
        cols.Add(new SchemaColumn(ActorId, SpoStorageType.Guid, true, formats.Guid));
        cols.Add(new SchemaColumn(Actor, SpoStorageType.String, false) { MaxLength = ActorLength });
        cols.Add(new SchemaColumn(EntityId, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(EntityName, SpoStorageType.String, false) { MaxLength = NameLength });
        cols.Add(new SchemaColumn(FilterText, SpoStorageType.String, true));
        cols.Add(new SchemaColumn(RowCount, SpoStorageType.Int32, false));
        cols.Add(new SchemaColumn(Truncated, SpoStorageType.Boolean, false));
        cols.Add(new SchemaColumn(CorrelationId, SpoStorageType.String, true) { MaxLength = CorrelationLength });
        cols.Add(new SchemaColumn(ClientInfo, SpoStorageType.String, true) { MaxLength = ClientInfoLength });

        string[] pk = tenantMode ? [TenantId, Id] : [Id];
        string[] idxEntity = tenantMode ? [TenantId, EntityId, OccurredAt] : [EntityId, OccurredAt];
        return new SchemaTable(name, cols, pk)
        {
            Indexes = [new SchemaIndex(SchemaNames.Index(name, idxEntity, maxId, unique: false), idxEntity, isUnique: false)],
        };
    }

    public static SchemaTable ReadKeyTable(string? prefix, SpoStorageFormats formats, int maxId, bool tenantMode)
    {
        var name = (prefix ?? string.Empty) + ReadKeyName;
        var cols = new List<SchemaColumn>();
        if (tenantMode)
            cols.Add(new SchemaColumn(TenantId, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(Id, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(ReadId, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(EntityId, SpoStorageType.Guid, false, formats.Guid));
        cols.Add(new SchemaColumn(EntityKey, SpoStorageType.String, false) { MaxLength = EntityKeyLength });
        cols.Add(new SchemaColumn(OccurredAt, SpoStorageType.DateTime, false, DateTimeFormat: formats.DateTime));

        string[] pk = tenantMode ? [TenantId, Id] : [Id];
        string[] idxEntity = tenantMode ? [TenantId, EntityId, EntityKey, OccurredAt] : [EntityId, EntityKey, OccurredAt];
        return new SchemaTable(name, cols, pk)
        {
            Indexes = [new SchemaIndex(SchemaNames.Index(name, idxEntity, maxId, unique: false), idxEntity, isUnique: false)],
        };
    }

    public static SpoMigrationRegistration Migration(SpoStorageFormats formats, int maxId, bool tenantMode, bool companyMode) =>
        new(Stream, 1, "CreateAuditTables", new CreateAudit(formats, maxId, tenantMode, companyMode), null, false);

    public static SpoMigrationRegistration ReadMigration(SpoStorageFormats formats, int maxId, bool tenantMode, bool companyMode) =>
        new(ReadStream, 1, "CreateAuditReadTables", new CreateAuditReads(formats, maxId, tenantMode, companyMode), null, false);

    private static void EmitTable(SpoMigrationBuilder m, SchemaTable table)
    {
        var cols = table.Columns.Select(static c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
        {
            Format = c.StorageType switch
            {
                SpoStorageType.Guid => c.GuidFormat.ToString(),
                SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
                _ => null,
            },
            MaxLength = c.MaxLength,
        }).ToArray();
        m.CreateTable(table.Name, cols, [.. table.PrimaryKey]);
        foreach (var index in table.Indexes)
        {
            if (index.IsUnique)
                m.CreateUniqueIndex(table.Name, index.Name, [.. index.Columns]);
            else
                m.CreateIndex(table.Name, index.Name, [.. index.Columns]);
        }
    }

    private sealed class CreateAudit(SpoStorageFormats formats, int maxId, bool tenantMode, bool companyMode) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            EmitTable(m, AuditTable(null, formats, maxId, tenantMode, companyMode));
            EmitTable(m, ValueTable(null, formats, maxId, tenantMode));
            EmitTable(m, SealTable(null, formats, maxId, tenantMode));
        }
    }

    private sealed class CreateAuditReads(SpoStorageFormats formats, int maxId, bool tenantMode, bool companyMode) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            EmitTable(m, ReadTable(null, formats, maxId, tenantMode, companyMode));
            EmitTable(m, ReadKeyTable(null, formats, maxId, tenantMode));
        }
    }
}
