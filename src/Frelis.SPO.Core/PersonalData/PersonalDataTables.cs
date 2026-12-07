using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>
/// System tables <c>spo_retention_policy</c> and <c>spo_subject_state</c> (D-94, card P1.F17.2).
/// </summary>
/// <remarks>
/// Both tables are tenant-isolated system tables (not company-owned) carrying the application table prefix,
/// created by the FrankenSPO-owned stream <see cref="Stream"/> whenever the model has protected fields or data subjects.
/// </remarks>
internal static class PersonalDataTables
{
    /// <summary>The migration stream FrankenSPO owns for these tables.</summary>
    public const string Stream = "frankenspo-personal-data";

    /// <summary>Unprefixed name of the append-only retention policy table.</summary>
    public const string PolicyName = "spo_retention_policy";

    /// <summary>Unprefixed name of the subject state table (plus the per-tenant version sentinel row).</summary>
    public const string SubjectStateName = "spo_subject_state";

    // spo_retention_policy columns
    public const string Id = "id";
    public const string TenantId = "tenant_id";
    public const string CompanyId = "company_id";
    public const string Purpose = "purpose";
    public const string Retention = "retention";
    public const string LegalBasis = "legal_basis";
    public const string LawReference = "law_reference";
    public const string ValidFrom = "valid_from";
    public const string CreatedAt = "created_at";
    public const string CreatedBy = "created_by";
    public const string Reason = "reason";
    public const string BackdateReason = "backdate_reason";

    // spo_subject_state columns
    public const string EntityId = "entity_id";
    public const string SubjectKey = "subject_key";
    public const string State = "state";
    public const string ChangedAt = "changed_at";
    public const string ChangedBy = "changed_by";
    public const string StateVersion = "state_version";

    public const int PurposeMaxLength = 64;
    public const int RetentionMaxLength = 32;
    public const int LawReferenceMaxLength = 500;
    public const int ActorMaxLength = 200;
    public const int ReasonMaxLength = 200;
    public const int SubjectKeyMaxLength = 200;

    /// <summary>Unique index enforcing append-only uniqueness of (tenant_id, company_id, purpose, valid_from).</summary>
    public static string PolicyUniqueIndexName(string? tablePrefix, int maxIdentifierLength)
    {
        var name = "ux_" + (tablePrefix ?? string.Empty) + PolicyName + "_key";
        return name.Length <= maxIdentifierLength ? name : name[..maxIdentifierLength];
    }

    public static SchemaTable PolicyTable(string? tablePrefix, SpoStorageFormats formats, int maxIdentifierLength) =>
        new((tablePrefix ?? string.Empty) + PolicyName,
        [
            new SchemaColumn(Id, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(TenantId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(CompanyId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(Purpose, SpoStorageType.String, false) { MaxLength = PurposeMaxLength },
            new SchemaColumn(Retention, SpoStorageType.String, true) { MaxLength = RetentionMaxLength },
            new SchemaColumn(LegalBasis, SpoStorageType.Int32, true),
            new SchemaColumn(LawReference, SpoStorageType.String, true) { MaxLength = LawReferenceMaxLength },
            new SchemaColumn(ValidFrom, SpoStorageType.DateOnly, false),
            new SchemaColumn(CreatedAt, SpoStorageType.DateTime, false, DateTimeFormat: formats.DateTime),
            new SchemaColumn(CreatedBy, SpoStorageType.String, true) { MaxLength = ActorMaxLength },
            new SchemaColumn(Reason, SpoStorageType.String, false) { MaxLength = ReasonMaxLength },
            new SchemaColumn(BackdateReason, SpoStorageType.String, true) { MaxLength = ReasonMaxLength },
        ],
        [Id])
        {
            Indexes =
            [
                new SchemaIndex(PolicyUniqueIndexName(tablePrefix, maxIdentifierLength), [TenantId, CompanyId, Purpose, ValidFrom], true),
            ],
        };

    public static SchemaTable SubjectStateTable(string? tablePrefix, SpoStorageFormats formats) =>
        new((tablePrefix ?? string.Empty) + SubjectStateName,
        [
            new SchemaColumn(TenantId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(CompanyId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(EntityId, SpoStorageType.Guid, false, formats.Guid),
            new SchemaColumn(SubjectKey, SpoStorageType.String, false) { MaxLength = SubjectKeyMaxLength },
            new SchemaColumn(State, SpoStorageType.Int32, false),
            new SchemaColumn(ChangedAt, SpoStorageType.DateTime, false, DateTimeFormat: formats.DateTime),
            new SchemaColumn(ChangedBy, SpoStorageType.String, true) { MaxLength = ActorMaxLength },
            new SchemaColumn(Reason, SpoStorageType.String, false) { MaxLength = ReasonMaxLength },
            new SchemaColumn(StateVersion, SpoStorageType.Int64, false),
        ],
        [TenantId, CompanyId, EntityId, SubjectKey]);

    /// <summary>Built-in migration version 1 of <see cref="Stream"/> creating both tables and the policy unique index.</summary>
    public static SpoMigrationRegistration Migration(SpoStorageFormats formats, int maxIdentifierLength) =>
        new(Stream, 1, "CreatePersonalDataTables", new Create(formats.Guid, formats.DateTime, maxIdentifierLength), null, false);

    private sealed class Create(SpoGuidFormat guidFormat, SpoDateTimeFormat dateTimeFormat, int maxIdentifierLength) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            m.CreateTable(PolicyName,
            [
                new SpoMigrationColumn(Id, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                new SpoMigrationColumn(TenantId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                new SpoMigrationColumn(CompanyId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                new SpoMigrationColumn(Purpose, SpoStorageType.String, false) { MaxLength = PurposeMaxLength },
                new SpoMigrationColumn(Retention, SpoStorageType.String, true) { MaxLength = RetentionMaxLength },
                new SpoMigrationColumn(LegalBasis, SpoStorageType.Int32, true),
                new SpoMigrationColumn(LawReference, SpoStorageType.String, true) { MaxLength = LawReferenceMaxLength },
                new SpoMigrationColumn(ValidFrom, SpoStorageType.DateOnly, false),
                new SpoMigrationColumn(CreatedAt, SpoStorageType.DateTime, false) { Format = dateTimeFormat.ToString() },
                new SpoMigrationColumn(CreatedBy, SpoStorageType.String, true) { MaxLength = ActorMaxLength },
                new SpoMigrationColumn(Reason, SpoStorageType.String, false) { MaxLength = ReasonMaxLength },
                new SpoMigrationColumn(BackdateReason, SpoStorageType.String, true) { MaxLength = ReasonMaxLength },
            ],
            [Id]);
            m.CreateUniqueIndex(PolicyName, PolicyUniqueIndexName(null, maxIdentifierLength), [TenantId, CompanyId, Purpose, ValidFrom]);

            m.CreateTable(SubjectStateName,
            [
                new SpoMigrationColumn(TenantId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                new SpoMigrationColumn(CompanyId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                new SpoMigrationColumn(EntityId, SpoStorageType.Guid, false) { Format = guidFormat.ToString() },
                new SpoMigrationColumn(SubjectKey, SpoStorageType.String, false) { MaxLength = SubjectKeyMaxLength },
                new SpoMigrationColumn(State, SpoStorageType.Int32, false),
                new SpoMigrationColumn(ChangedAt, SpoStorageType.DateTime, false) { Format = dateTimeFormat.ToString() },
                new SpoMigrationColumn(ChangedBy, SpoStorageType.String, true) { MaxLength = ActorMaxLength },
                new SpoMigrationColumn(Reason, SpoStorageType.String, false) { MaxLength = ReasonMaxLength },
                new SpoMigrationColumn(StateVersion, SpoStorageType.Int64, false),
            ],
            [TenantId, CompanyId, EntityId, SubjectKey]);
        }
    }
}
