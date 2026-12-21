using System.Runtime.CompilerServices;
using System.Text;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// Golden-SQL support shared by the two provider test projects (the SQLite project owns this file; the PostgreSQL project links it).
/// </summary>
/// <remarks>
/// A golden file holds the exact SQL one provider renders for one fixed case, with parameter markers and never values (D-105).
/// Set <c>SPO_UPDATE_GOLDEN=1</c> on a developer machine to rewrite the files instead of comparing; CI never sets it, so a changed
/// renderer output fails the build there and shows up as a diff of the committed file in review.
/// The cases record what the renderer produces for fixed inputs shaped like the ones the ObjectSpace passes; P1.F2.7 will feed them
/// from change bits.
/// </remarks>
internal static class GoldenSql
{
    private static readonly SchemaColumn[] BaseColumns =
    [
        new("Id", SpoStorageType.Guid, false),
        new("CreatedAt", SpoStorageType.DateTimeOffset, false),
        new("ModifiedAt", SpoStorageType.DateTimeOffset, false),
        new("IsDeleted", SpoStorageType.Boolean, false),
        new("DeletedAt", SpoStorageType.DateTimeOffset, true),
        new("Version", SpoStorageType.Int64, false),
        new("CreatedBy", SpoStorageType.String, true),
        new("ModifiedBy", SpoStorageType.String, true),
        new("DeletedBy", SpoStorageType.String, true),
    ];

    private static readonly SchemaColumn Title = new("Title", SpoStorageType.String, false);
    private static readonly SchemaColumn Amount = new("Amount", SpoStorageType.Int32, false);

    /// <summary>A full-class table: the base columns of an SPOBaseObject plus two own columns.</summary>
    private static readonly SchemaTable Full = new("Invoice", [.. BaseColumns, Title, Amount], ["Id"]);

    /// <summary>A lite-class table: the key and own columns only, no system columns and no version.</summary>
    private static readonly SchemaTable Lite = new("Note", [BaseColumns[0], Title, Amount], ["Id"]);

    /// <summary>The names of the cases every provider records, one <c>&lt;name&gt;.sql</c> file each.</summary>
    public static IReadOnlyList<string> CaseNames { get; } =
    [
        "full-insert", "full-update-changed", "full-update-version", "full-soft-delete", "full-hard-delete",
        "full-select-by-key", "full-key-list",
        "find-comparison", "find-string-match", "find-null-check",
        "full-only-deleted", "full-restore", "full-purge",
        "lite-insert", "lite-insert-many", "full-insert-many", "tenant-insert-many", "tenant-link-insert-many", "full-update-many", "full-delete-many", "lite-update-changed", "lite-hard-delete", "lite-select-by-key",
        "reference-comparison", "reference-null-check", "element-entity-comparison",
        "keyed-reference-load", "keyed-collection-load", "query-parent-collection",
        "keyed-link-load", "referrer-guard",
        "sequence-take-series", "sequence-take-plain", "sequence-take-floor", "sequence-set-next",
        "tenant-select-by-key", "tenant-query", "tenant-keyed-load", "tenant-update", "tenant-insert",
        "tenant-link-insert", "tenant-link-delete", "tenant-link-read", "tenant-sequence-take", "tenant-sequence-set-next",
        "company-select-by-key", "company-query", "company-query-one", "company-query-none", "company-keyed-load", "company-update",
        "company-delete", "company-insert", "company-link-insert", "company-link-delete", "company-link-read",
        "company-sequence-take", "company-sequence-set-next", "company-shared-sequence-take",
        "bulk-update", "bulk-update-expression", "bulk-soft-delete", "bulk-hard-delete", "bulk-update-returning", "bulk-soft-delete-returning", "bulk-hard-delete-returning", "bulk-tenant-update", "bulk-tenant-delete-with-links", "bulk-company-update",
        "searchable-query", "searchable-query-list", "key-rotation-cas",
        "subject-set-own", "subject-set-one-hop", "subject-set-three-hop", "subject-set-hierarchy", "subject-set-link", "subject-set-references",
    ];

    /// <summary>The golden file of the DDL a provider renders for <see cref="SearchableTables"/>.</summary>
    public const string SearchableSchemaCase = "searchable-schema";

    /// <summary>
    /// A table in tenant mode with a searchable protected column (card P1.F16.5): the ciphertext column and, behind it, its hidden keyed-hash column of 32
    /// bytes, with the unique index of the declared index on the field leading with the tenant, as the schema builder makes them.
    /// </summary>
    public static readonly SchemaTable Contact = new("Contact",
        [new("TenantId", SpoStorageType.Guid, false), new("Id", SpoStorageType.Guid, false), new("Email", SpoStorageType.Binary, true),
            new("Email__h", SpoStorageType.Binary, true) { MaxLength = 32, SearchOf = "Email" }], ["TenantId", "Id"])
    {
        TenantColumn = "TenantId",
        Indexes = [new SchemaIndex("ux_Contact_TenantId_Email__h", ["TenantId", "Email__h"], isUnique: true)],
    };

    /// <summary>The tables of <see cref="SearchableSchemaCase"/>.</summary>
    public static IReadOnlyList<SchemaTable> SearchableTables { get; } = [Contact];

    // The hash of a constant, as a parameter: 32 bytes, never the constant.
    private static readonly byte[] SearchHashConstant = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    private static readonly Guid SubjectKeyConstant = new("0199a000-0000-7000-8000-0000000000e1");

    private static readonly SchemaTable SubjectInvoice = new("SsInvoice",
        [new("TenantId", SpoStorageType.Guid, false), new("Id", SpoStorageType.Guid, false), new("Customer", SpoStorageType.Guid, true),
            new("CustomerName", SpoStorageType.Binary, true), new("DeliveryNote", SpoStorageType.Binary, true)], ["TenantId", "Id"]) { TenantColumn = "TenantId" };

    private static readonly SchemaTable SubjectInvoiceLine = new("SsInvoiceLine",
        [new("TenantId", SpoStorageType.Guid, false), new("Id", SpoStorageType.Guid, false), new("Invoice", SpoStorageType.Guid, true),
            new("RecipientNote", SpoStorageType.Binary, true)], ["TenantId", "Id"]) { TenantColumn = "TenantId" };

    private static readonly SchemaTable SubjectLineNote = new("SsLineNote",
        [new("TenantId", SpoStorageType.Guid, false), new("Id", SpoStorageType.Guid, false), new("Line", SpoStorageType.Guid, true),
            new("Comment", SpoStorageType.Binary, true)], ["TenantId", "Id"]) { TenantColumn = "TenantId" };

    private static readonly SchemaTable SubjectPerson = new("SsPerson",
        [new("TenantId", SpoStorageType.Guid, false), new("Id", SpoStorageType.Guid, false), new("SpoType", SpoStorageType.Guid, false),
            new("Name", SpoStorageType.String, false)], ["TenantId", "Id"]) { TenantColumn = "TenantId" };

    private static readonly SchemaTable SubjectCustomerTag = new("SsCustomerTag",
        [new("TenantId", SpoStorageType.Guid, false), new("Customer", SpoStorageType.Guid, false), new("Tag", SpoStorageType.Guid, false)],
        ["TenantId", "Customer", "Tag"]) { TenantColumn = "TenantId" };

    private static readonly SchemaTable SubjectApproval = new("SsApproval",
        [new("TenantId", SpoStorageType.Guid, false), new("Id", SpoStorageType.Guid, false), new("Approver", SpoStorageType.Guid, true)],
        ["TenantId", "Id"]) { TenantColumn = "TenantId" };

    /// <summary>
    /// A company-owned table with tenant mode (card P1.F10.5a-2, D-156): the hidden tenant and company columns first, the key
    /// ([tenant,] Id) without the company, the unique key with it; the ObjectSpace sees its view.
    /// </summary>
    private static readonly SchemaTable Owned = new("Ledger",
        [new("TenantId", SpoStorageType.Guid, false), new("CompanyId", SpoStorageType.Guid, false), new("Id", SpoStorageType.Int32, false), Title, Amount],
        ["TenantId", "Id"]) { TenantColumn = "TenantId", CompanyColumn = "CompanyId", CompanyMode = true, UniqueKeys = [["TenantId", "CompanyId", "Id"]] };

    /// <summary>The same table without tenant mode.</summary>
    private static readonly SchemaTable OwnedNoTenant = new("Ledger",
        [new("CompanyId", SpoStorageType.Guid, false), new("Id", SpoStorageType.Int32, false), Title, Amount],
        ["Id"]) { CompanyColumn = "CompanyId", CompanyMode = true, UniqueKeys = [["CompanyId", "Id"]] };

    /// <summary>A link table between company-owned classes: the company is part of its key.</summary>
    private static readonly SchemaTable OwnedLink = new("LedgerTag",
        [new("TenantId", SpoStorageType.Guid, false), new("CompanyId", SpoStorageType.Guid, false), new("Ledger", SpoStorageType.Int32, false),
            new("Tag", SpoStorageType.Int32, false)],
        ["TenantId", "CompanyId", "Ledger", "Tag"]) { TenantColumn = "TenantId", CompanyColumn = "CompanyId", CompanyMode = true };

    private static readonly Guid CompanyOne = new("0199a000-0000-7000-8000-0000000000c1");
    private static readonly Guid CompanyTwo = new("0199a000-0000-7000-8000-0000000000c2");

    // Two active companies of one tenant; one company without a tenant; no active company at all.
    private static readonly Frelis.SPO.Core.ObjectSpace.RowScope CompanyScope =
        Frelis.SPO.Core.ObjectSpace.RowScope.ForCompanies(new Guid("0199a000-0000-7000-8000-0000000000aa"), [CompanyTwo, CompanyOne], CompanyOne);
    private static readonly Frelis.SPO.Core.ObjectSpace.RowScope OneCompanyScope = Frelis.SPO.Core.ObjectSpace.RowScope.ForCompanies(null, [CompanyOne], CompanyOne);
    private static readonly Frelis.SPO.Core.ObjectSpace.RowScope NoCompanyScope = Frelis.SPO.Core.ObjectSpace.RowScope.ForCompanies(null, []);

    // The stored key of the company-owned table (tenant and Id) and the table a keyed statement is sent for, with the active companies.
    private static (SchemaColumn Column, object Value)[] OwnedKey(int id) =>
        [.. CompanyScope.Key(Frelis.SPO.Core.ObjectSpace.RowScope.View(Owned), id).Values.Select((v, i) => (Owned.Columns[i == 0 ? 0 : 2], v))];

    private static SchemaTable OwnedKeyed => CompanyScope.KeyedTable(Frelis.SPO.Core.ObjectSpace.RowScope.View(Owned));

    private static SpoQuery OwnedQuery(SchemaTable table) => new(Frelis.SPO.Core.ObjectSpace.RowScope.View(table),
        new SpoOrPredicate(new SpoComparisonPredicate("Amount", SpoComparisonOperator.GreaterThan, 0), new SpoComparisonPredicate("Title", SpoComparisonOperator.Equal, "x")),
        [new SpoOrdering("Id", false)], null, 10);

    /// <summary>A table in tenant mode (card P1.F10.4a): the hidden tenant column first and in the key; the ObjectSpace sees its view.</summary>
    private static readonly SchemaTable Tenanted = new("Ledger",
        [new("TenantId", SpoStorageType.Guid, false), new("Id", SpoStorageType.Int32, false), Title, Amount], ["TenantId", "Id"]) { TenantColumn = "TenantId" };

    private static readonly Frelis.SPO.Core.ObjectSpace.RowScope TenantScope =
        Frelis.SPO.Core.ObjectSpace.RowScope.ForTenant(new Guid("0199a000-0000-7000-8000-0000000000aa"));

    /// <summary>A link table in tenant mode (card P1.F10.4b): no view; the tenant leads its columns and its key.</summary>
    private static readonly SchemaTable TenantLink = new("LedgerTag",
        [new("TenantId", SpoStorageType.Guid, false), new("Ledger", SpoStorageType.Int32, false), new("Tag", SpoStorageType.Int32, false)],
        ["TenantId", "Ledger", "Tag"]) { TenantColumn = "TenantId" };

    /// <summary>The counter table and an entity table with a sequential number, both in tenant mode (card P1.F10.4b).</summary>
    private static readonly SchemaTable TenantCounters = Frelis.SPO.Core.Schema.SequenceTable.Table(null, new SpoStorageFormats(), "TenantId");

    // A property, not a field: SequenceTables is initialized further down.
    private static SchemaTable TenantReceipt => new("Receipt",
        [new("TenantId", SpoStorageType.Guid, false), .. SequenceTables[1].Columns], ["TenantId", "Id"]) { TenantColumn = "TenantId" };

    /// <summary>The counter table in tenant and company mode (card P1.F10.5a-3): the tenant, then the company column, lead its key.</summary>
    private static readonly SchemaTable CompanyCounters = Frelis.SPO.Core.Schema.SequenceTable.Table(null, new SpoStorageFormats(), "TenantId", "CompanyId");

    /// <summary>A company-owned entity table with a sequential number: the hidden tenant and company columns first.</summary>
    private static SchemaTable CompanyReceipt => new("Receipt",
        [new("TenantId", SpoStorageType.Guid, false), new("CompanyId", SpoStorageType.Guid, false), .. SequenceTables[1].Columns], ["TenantId", "Id"])
    { TenantColumn = "TenantId", CompanyColumn = "CompanyId", CompanyMode = true, UniqueKeys = [["TenantId", "CompanyId", "Id"]] };

    private static (SchemaColumn Column, object Value)[] CompanyCounterKey(Guid id) =>
        [(CompanyCounters.Columns[2], id), (CompanyCounters.Columns[3], 4), (CompanyCounters.Columns[4], "k")];

    // The counter's own key columns behind its tenant column, with placeholder values.
    private static (SchemaColumn Column, object Value)[] TenantCounterKey(Guid id) =>
        [(TenantCounters.Columns[1], id), (TenantCounters.Columns[2], 4), (TenantCounters.Columns[3], "k")];

    // The stored key RowScope makes from the view's key, with the stored table's key columns.
    private static (SchemaColumn Column, object Value)[] TenantKey(int id) =>
        [.. TenantScope.Key(Frelis.SPO.Core.ObjectSpace.RowScope.View(Tenanted), id).Values.Select((v, i) => (Tenanted.Columns[i], v))];

    /// <summary>The golden file of the savepoint statements a provider runs inside a transaction block (D-86, card P1.F7.1a).</summary>
    public const string SavepointCase = "savepoints";

    /// <summary>
    /// The statements for a savepoint inside a savepoint: both are created, the inner one is released, the outer one is rolled back
    /// (and ended, where the database has a statement for that). The names are generated, <c>spo_&lt;depth&gt;_&lt;n&gt;</c>.
    /// </summary>
    public static string Savepoints(ISqlDialect dialect)
    {
        var outer = new Frelis.SPO.Abstractions.Providers.SpoSavepoint(1, 1);
        var inner = new Frelis.SPO.Abstractions.Providers.SpoSavepoint(2, 2);
        string?[] statements =
        [
            dialect.CreateSavepoint(outer), dialect.CreateSavepoint(inner), dialect.ReleaseSavepoint(inner),
            dialect.RollbackToSavepoint(outer), dialect.ReleaseSavepoint(outer),
        ];
        return string.Join(";\n", statements.Where(static statement => statement is not null));
    }

    /// <summary>The golden file of the locked reads and the lock-wait statements of <c>GetForUpdate</c> (D-86, card P1.F7.3).</summary>
    public const string RowLockCase = "row-locks";

    /// <summary>
    /// The read of one row by its key in every lock mode, with and without "no wait", then the statements that bound the lock wait
    /// (a block's 10 seconds, a call's own 1.5 seconds); a dialect without one renders none. The key is a parameter in every line.
    /// </summary>
    public static string RowLocks(SqlRenderer renderer, ISqlDialect dialect)
    {
        (SchemaColumn Column, object Value)[] key = [(BaseColumns[0], Guid.Empty)];
        var lines = new List<string>();
        foreach (var mode in new[] { Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.None, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Shared, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive })
            foreach (var noWait in new[] { false, true })
                if (!(noWait && mode == Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.None))
                    lines.Add($"-- {mode}{(noWait ? ", no wait" : string.Empty)}\n{renderer.ReadRow(Lite, key, mode, noWait).Text}");
        foreach (var wait in new[] { TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1.5) })
            if (dialect.LockWaitStatement(new Frelis.SPO.Abstractions.ObjectSpace.SpoLockWait(wait).Milliseconds) is { } statement)
                lines.Add($"-- lock wait {wait.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)} ms\n{statement}");
        return string.Join(";\n", lines);
    }

    /// <summary>The golden file of the DDL a provider renders for <see cref="LinkTables"/>.</summary>
    public const string LinkSchemaCase = "link-schema";

    /// <summary>
    /// The link table of a many-to-many association as the schema builder describes it (P1.F5c.6): one column per end with the key
    /// type of its class, the pair as primary key, a foreign key per column and an index on the second column.
    /// </summary>
    public static IReadOnlyList<SchemaTable> LinkTables { get; } =
    [
        new("InvoiceTags", [new("Invoice", SpoStorageType.Guid, false), new("Tag", SpoStorageType.Int32, false)], ["Invoice", "Tag"])
        {
            ForeignKeys = [new(["Invoice"], "Invoice", ["Id"]), new(["Tag"], "Tag", ["Id"])],
            Indexes = [new SchemaIndex("ix_InvoiceTags_Tag", ["Tag"])],
        },
    ];

    /// <summary>The golden file of the statement that deletes the counters of one sequential property in a migration (P1.F8.3b).</summary>
    public const string SequenceResetCase = "sequence-reset";

    /// <summary>The operation of <see cref="SequenceResetCase"/>, as a migration plan hands it to a provider: with the model's Guid format.</summary>
    public static Frelis.SPO.Abstractions.Migrations.SpoMigrationOperation SequenceReset()
    {
        var operation = new ResetMigration().GetOperations()[0];
        operation.GuidFormat = nameof(SpoGuidFormat.BlobBigEndian);
        return operation;
    }

    private sealed class ResetMigration : Frelis.SPO.Abstractions.Migrations.SpoMigration
    {
        protected override void Up(Frelis.SPO.Abstractions.Migrations.SpoMigrationBuilder m) =>
            m.ResetSequence(new Guid("8e3a4b52-3c4d-4e6f-a071-7b8c9d0e1f01"), 4);
    }

    /// <summary>The golden file of the DDL a provider renders for <see cref="KeyTables"/>.</summary>
    public const string KeySchemaCase = "key-schema";

    /// <summary>The key table of protected fields (P1.F16.3a) under an application prefix, with the unique index of its active keys, and the tenant key table (P1.F16.3c).</summary>
    public static IReadOnlyList<SchemaTable> KeyTables { get; } =
    [
        Frelis.SPO.Core.Schema.KeyTable.Table("app_", new SpoStorageFormats(), 63),
        Frelis.SPO.Core.Schema.TenantKeyTable.Table("app_", new SpoStorageFormats()),
    ];

    /// <summary>The golden file of the DDL a provider renders for <see cref="UpdateScriptTables"/> (D-187, card P1.F9.7b).</summary>
    public const string UpdateScriptSchemaCase = "update-script-schema";

    /// <summary>The run-record table of update scripts and seeders (D-187) under an application prefix.</summary>
    public static IReadOnlyList<SchemaTable> UpdateScriptTables { get; } =
    [
        Frelis.SPO.Core.Schema.UpdateScriptTable.Table("app_", new SpoStorageFormats()),
    ];

    /// <summary>The golden file of the DDL a provider renders for <see cref="PersonalDataTables"/> (D-94, card P1.F17.2).</summary>
    public const string PersonalDataSchemaCase = "personal-data-schema";

    /// <summary>The retention policy and subject state system tables (D-94, card P1.F17.2) under an application prefix.</summary>
    public static IReadOnlyList<SchemaTable> PersonalDataTables { get; } =
    [
        Frelis.SPO.Core.PersonalData.PersonalDataTables.PolicyTable("app_", new SpoStorageFormats(), 63),
        Frelis.SPO.Core.PersonalData.PersonalDataTables.SubjectStateTable("app_", new SpoStorageFormats()),
    ];

    /// <summary>The golden file of the DDL a provider renders for <see cref="SequenceTables"/>.</summary>
    public const string SequenceSchemaCase = "sequence-schema";

    /// <summary>
    /// The schema of sequential numbers (P1.F8.2b): the counter table as Core describes it, and a table with a numbered property
    /// and its unique index over the rows whose number is set.
    /// </summary>
    public static IReadOnlyList<SchemaTable> SequenceTables { get; } =
    [
        Frelis.SPO.Core.Schema.SequenceTable.Table(null, new SpoStorageFormats()),
        new("Receipt",
            [
                new SchemaColumn("Id", SpoStorageType.Guid, false),
                new SchemaColumn("Device", SpoStorageType.String, false) { MaxLength = 20 },
                new SchemaColumn("Year", SpoStorageType.Int32, false),
                new SchemaColumn("Number", SpoStorageType.Int64, false),
                new SchemaColumn("Ticket", SpoStorageType.Int32, true),
            ], ["Id"])
        {
            Indexes =
            [
                new SchemaIndex("ux_Receipt_Device_Year_Number", ["Device", "Year", "Number"], isUnique: true, SchemaIndexCondition.NotEqual("Number", 0)),
                new SchemaIndex("ux_Receipt_Ticket", ["Ticket"], isUnique: true, SchemaIndexCondition.NotNull("Ticket").And(SchemaIndexCondition.NotEqual("Ticket", 0))),
            ],
        },
    ];

    /// <summary>The golden file of the DDL of <see cref="TenantSchemaTables"/> in tenant mode (card P1.F10.3a).</summary>
    public const string TenantSchemaCase = "tenant-schema";

    /// <summary>The golden file of the DDL of the same model without tenant mode: what every model rendered before tenant mode.</summary>
    public const string TenantSchemaOffCase = "tenant-schema-off";

    /// <summary>
    /// The tables of <see cref="Frelis.SPO.Tests.Conformance.TenantSchemaModule"/> as the schema builder describes them for
    /// <paramref name="provider"/>: an entity with an int key, a declared unique index and a self reference; an entity with a string
    /// key; a many-to-many link table; a reference and a sequential number with the counter table; a one-to-one reference. In
    /// tenant mode every table starts with the tenant column and every key, foreign key and index leads with it (D-88).
    /// </summary>
    public static IReadOnlyList<SchemaTable> TenantSchemaTables(Frelis.SPO.Abstractions.Providers.ISpoProvider provider, bool tenantMode)
    {
        var builder = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.TenantSchemaModule>();
        if (tenantMode)
            builder.UseTenantMode();
        return builder.Build(provider).Schema.Tables;
    }

    /// <summary>The golden file of the DDL of <see cref="CompanySchemaTables"/> in company mode with tenant mode (card P1.F10.5a-1).</summary>
    public const string CompanySchemaCase = "company-schema";

    /// <summary>The golden file of the DDL of the same model in company mode without tenant mode.</summary>
    public const string CompanySchemaNoTenantCase = "company-schema-no-tenant";

    /// <summary>
    /// The tables of <see cref="Frelis.SPO.Tests.Conformance.CompanySchemaModule"/> in company mode (D-156): company-owned classes with
    /// an int and a string key, a self reference, a reference to a shared class, a declared unique index, a many-to-many link, a
    /// sequential number and a one-to-one reference to a shared class, beside one shared class.
    /// </summary>
    public static IReadOnlyList<SchemaTable> CompanySchemaTables(Frelis.SPO.Abstractions.Providers.ISpoProvider provider, bool tenantMode)
    {
        var builder = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.CompanySchemaModule>().UseCompanyMode();
        if (tenantMode)
            builder.UseTenantMode();
        return builder.Build(provider).Schema.Tables;
    }

    /// <summary>The golden file of the DDL of <see cref="HierarchySchemaTables"/>: the mixed chain (card P1.F2b.2).</summary>
    public const string HierarchySchemaCase = "hierarchy-schema";

    /// <summary>The golden file of the DDL of the mixed chain in tenant mode (card P1.F2b.10).</summary>
    public const string HierarchySchemaTenantCase = "hierarchy-schema-tenant";

    /// <summary>
    /// The tables of <see cref="Frelis.SPO.Tests.Conformance.HierarchySchemaModule"/> (D-84): a root with the type column and the columns of a
    /// parent-table class, an own table joined by its id to the root, a parent-table class stored in that own table, and a plain class. With
    /// <paramref name="tenantMode"/> the same chain in tenant mode (card P1.F2b.10): the own table leads its key and its reference to the root with the tenant.
    /// </summary>
    public static IReadOnlyList<SchemaTable> HierarchySchemaTables(Frelis.SPO.Abstractions.Providers.ISpoProvider provider, bool tenantMode) =>
        tenantMode
            ? new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchySchemaModule>().UseTenantMode().Build(provider).Schema.Tables
            : new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchySchemaModule>().Build(provider).Schema.Tables;

    /// <summary>The golden file of the DDL of <see cref="ValueTypeSchemaTables"/> under a naming convention (card P1.F2b.11): <c>value-type-schema</c> with none, <c>-snake</c> and <c>-lower</c>.</summary>
    public static string ValueTypeSchemaCase(Frelis.SPO.Abstractions.Schema.SpoNamingConvention convention) => convention switch
    {
        Frelis.SPO.Abstractions.Schema.SpoNamingConvention.SnakeCase => "value-type-schema-snake",
        Frelis.SPO.Abstractions.Schema.SpoNamingConvention.LowerCase => "value-type-schema-lower",
        _ => "value-type-schema",
    };

    /// <summary>
    /// The tables of <see cref="Frelis.SPO.Tests.Conformance.ValueTypeModule"/> (D-131, card P1.F2b.11): a struct and a record class value type, one used
    /// twice with a nullable property, a member with a column name of its own, and a second entity that uses the same value type.
    /// </summary>
    public static IReadOnlyList<SchemaTable> ValueTypeSchemaTables(Frelis.SPO.Abstractions.Providers.ISpoProvider provider, Frelis.SPO.Abstractions.Schema.SpoNamingConvention convention) =>
        new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.ValueTypeModule>().UseNamingConvention(convention).Build(provider).Schema.Tables;

    /// <summary>A full-class child table with a reference column (<c>Invoice</c>), for the keyed loads of P1.F5c.2.</summary>
    private static readonly SchemaTable Child = new("Line", [.. BaseColumns, new SchemaColumn("Invoice", SpoStorageType.Guid, false)], ["Id"]);

    /// <summary>The golden file of the DDL a provider renders for <see cref="ReferenceTables"/>; each provider renders it with its own dialect.</summary>
    public const string ReferenceSchemaCase = "reference-schema";

    /// <summary>
    /// A table with a reference to a target of each key type (<see cref="Guid"/>, <see cref="string"/>, <see cref="int"/>,
    /// <see cref="long"/>), as the schema builder describes it (P1.F5c.1b): the column has the target's key storage type and the
    /// nullability of the property, a foreign key to the target's <c>Id</c> and a plain index. The passport has the unique key of a
    /// table a migration creates; the licence and the profile have indexes with a shape (P1.F8.2a).
    /// </summary>
    public static IReadOnlyList<SchemaTable> ReferenceTables { get; } =
    [
        new("Order",
            [
                new("Id", SpoStorageType.Guid, false),
                new("Customer", SpoStorageType.Guid, false),
                new("Region", SpoStorageType.String, true),
                new("Rank", SpoStorageType.Int32, true),
                new("Ledger", SpoStorageType.Int64, true),
            ], ["Id"])
        {
            ForeignKeys =
            [
                new(["Customer"], "Customer", ["Id"]), new(["Region"], "Region", ["Id"]),
                new(["Rank"], "Rank", ["Id"]), new(["Ledger"], "Ledger", ["Id"]),
            ],
            Indexes =
            [
                new SchemaIndex("ix_Order_Customer", ["Customer"]), new SchemaIndex("ix_Order_Region", ["Region"]),
                new SchemaIndex("ix_Order_Rank", ["Rank"]), new SchemaIndex("ix_Order_Ledger", ["Ledger"]),
            ],
        },
        new("Passport", [new("Id", SpoStorageType.Guid, false), new("Customer", SpoStorageType.Guid, false)], ["Id"])
        {
            ForeignKeys = [new(["Customer"], "Customer", ["Id"])],
            UniqueKeys = [["Customer"]],
        },
        // P1.F8.2a: the schema builder describes a one-to-one reference as a unique index; on a class with soft delete the index
        // covers only the rows that are not soft-deleted, and a nullable reference column shows the filter SQL Server adds.
        new("Licence", [new("Id", SpoStorageType.Guid, false), new("Customer", SpoStorageType.Guid, false)], ["Id"])
        {
            ForeignKeys = [new(["Customer"], "Customer", ["Id"])],
            Indexes = [new SchemaIndex("ux_Licence_Customer", ["Customer"], isUnique: true)],
        },
        // P1.F8.8: declared lengths. A string key with a length, a bounded text, one too long for a bounded type on SQL Server,
        // and a text without a length.
        new("Tagged",
            [
                new SchemaColumn("Id", SpoStorageType.String, false) { MaxLength = 20 },
                new SchemaColumn("Name", SpoStorageType.String, false) { MaxLength = 40 },
                new SchemaColumn("Body", SpoStorageType.String, true) { MaxLength = 5000 },
                new SchemaColumn("Note", SpoStorageType.String, true),
            ], ["Id"]),
        new("Profile", [new("Id", SpoStorageType.Guid, false), new("IsDeleted", SpoStorageType.Boolean, false), new("Customer", SpoStorageType.Guid, true), new("Number", SpoStorageType.Int64, true)], ["Id"])
        {
            ForeignKeys = [new(["Customer"], "Customer", ["Id"])],
            Indexes =
            [
                new SchemaIndex("ux_Profile_Customer", ["Customer"], isUnique: true, SchemaIndexCondition.Equal("IsDeleted", false)),
                new SchemaIndex("ux_Profile_Number", ["Number"], isUnique: true, SchemaIndexCondition.NotNull("Number").And(SchemaIndexCondition.NotEqual("Number", 0))),
                new SchemaIndex("ix_Profile_Customer_Number", ["Customer", "Number"], isUnique: false, SchemaIndexCondition.Equal("IsDeleted", false)),
            ],
        },
    ];

    private static readonly Guid FilterKey = new("0199d000-0000-7000-8000-0000000000f1");
    private static readonly Guid FilterCompanyOne = new("0199d000-0000-7000-8000-0000000000c1");
    private static readonly Guid FilterCompanyTwo = new("0199d000-0000-7000-8000-0000000000c2");
    private static readonly Guid FilterCompanyThree = new("0199d000-0000-7000-8000-0000000000c3");

    // A context with every value: a user, a tenant, three active companies (the current one among them), a role and two items.
    private static readonly Frelis.SPO.Abstractions.ObjectSpace.ISpoExecutionContext FilterContext =
        Frelis.SPO.Abstractions.ObjectSpace.SpoExecutionContext.Create(b =>
        {
            b.UserId = "u";
            b.TenantId = FilterKey;
            b.CurrentCompanyId = FilterCompanyOne;
            b.ActiveCompanyIds.Add(FilterCompanyTwo);
            b.ActiveCompanyIds.Add(FilterCompanyThree);
            b.Roles.Add("Admin");
            b.SetItem("limit", 3);
            b.SetItem("prefix", "p");
        });

    // A context without a user, without companies and without items.
    private static readonly Frelis.SPO.Abstractions.ObjectSpace.ISpoExecutionContext EmptyFilterContext =
        Frelis.SPO.Abstractions.ObjectSpace.SpoExecutionContext.Create(_ => { });

    private static SpoFilter Filter(System.Linq.Expressions.Expression<Func<Frelis.SPO.Tests.Conformance.SfTask, bool>> lambda) =>
        Frelis.SPO.Core.Query.SpoFilterExtensions.FromLambda(lambda);

    private static readonly Guid[] FilterKeys = [FilterCompanyThree, FilterCompanyOne, FilterCompanyTwo];
    private static readonly byte[] FilterBytes = [1, 2, 3];
    private static readonly string[] FilterTitles = ["b", "a"];
    private static readonly List<Guid?> FilterBranches = [FilterCompanyOne, null];

    /// <summary>
    /// The filter cases of card P1.F10.6a, one file <c>&lt;name&gt;.sql</c> each: every operator and combinator, each context value,
    /// a null user, an empty and a three-element company set. The filter is rendered for <c>Conformance.SfTask</c> through the query model.
    /// </summary>
    private static readonly Dictionary<string, (SpoFilter Filter, Frelis.SPO.Abstractions.ObjectSpace.ISpoExecutionContext? Context)> FilterCases = new()
    {
        ["filter-equality"] = (Filter(x => x.Title == "t" || x.Note != "n"), null),
        ["filter-ordering"] = (Filter(x => x.Rank < 1 || x.Rank <= 2 || x.Size > 3 || x.Size >= 4), null),
        ["filter-null-check"] = (Filter(x => x.Note == null || x.Size.HasValue || x.Customer == null), null),
        ["filter-string-match"] = (Filter(x => x.Title.StartsWith("a", StringComparison.Ordinal) || x.Title.EndsWith("b", StringComparison.Ordinal)
            || x.Note!.Contains("c")), null),
        ["filter-combinators"] = (Filter(x => !(x.Active && x.Rank == 1) || !x.Active), null),
        ["filter-constants"] = (SpoFilter.True.And(Filter(x => x.Rank == 1)).Or(SpoFilter.False), null),
        ["filter-guid"] = (Filter(x => x.Code == FilterKey || x.Branch != FilterKey), null),
        ["filter-bytes"] = (Filter(x => x.Data == FilterBytes || x.Data != FilterBytes || x.Data == null || x.Data != null), null),
        ["filter-reference"] = (Filter(x => x.Customer!.Id == FilterKey || x.Customer != null), null),
        ["filter-enum"] = (Filter(x => x.State > Frelis.SPO.Tests.Conformance.SfState.Draft || x.Stage == Frelis.SPO.Tests.Conformance.SfState.Open), null),
        ["filter-date"] = (Filter(x => x.Due < new DateTime(2026, 11, 17, 0, 0, 0, DateTimeKind.Utc)), null),
        ["filter-set"] = (Filter(x => FilterKeys.Contains(x.Code) || FilterTitles.Contains(x.Title) || FilterBranches.Contains(x.Branch)), null),
        ["filter-context-user"] = (Filter(x => x.CreatedBy == SpoFilterContext.UserId), FilterContext),
        ["filter-context-user-null"] = (Filter(x => x.CreatedBy == SpoFilterContext.UserId || x.ModifiedBy != SpoFilterContext.UserId), EmptyFilterContext),
        ["filter-context-tenant"] = (Filter(x => x.Code == SpoFilterContext.TenantId), FilterContext),
        ["filter-context-company"] = (Filter(x => x.Branch == SpoFilterContext.CurrentCompanyId), FilterContext),
        ["filter-context-companies-three"] = (Filter(x => SpoFilterContext.ActiveCompanyIds.Contains(x.Code)), FilterContext),
        ["filter-context-companies-empty"] = (Filter(x => SpoFilterContext.ActiveCompanyIds.Contains(x.Code) || x.Rank == 1), EmptyFilterContext),
        ["filter-context-roles"] = (Filter(x => SpoFilterContext.Roles.Contains("Admin") || SpoFilterContext.Roles.Contains(x.Title)), FilterContext),
        ["filter-context-item"] = (Filter(x => x.Rank <= SpoFilterContext.Item<int>("limit")
            && x.Title.StartsWith(SpoFilterContext.Item<string>("prefix")!, StringComparison.Ordinal)), FilterContext),
    };

    /// <summary>The names of the filter cases (card P1.F10.6a).</summary>
    public static IReadOnlyList<string> FilterCaseNames { get; } = [.. FilterCases.Keys];

    /// <summary>Renders one filter case for a model of <paramref name="provider"/>: the filter's predicate as the WHERE of a key-only select.</summary>
    public static string RenderFilter(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.SpoFilterModule>().Build(provider);
        var info = model.FindEntity(typeof(Frelis.SPO.Tests.Conformance.SfTask))!; // Safe: the module registers SfTask.
        var (filter, context) = FilterCases[name];
        var predicate = Frelis.SPO.Core.Query.FilterRenderer.Render(filter, info, context, dialect, provider.Name);
        return renderer.Select(new SpoQuery(info.Table, predicate, [new SpoOrdering(info.Table.PrimaryKey[0], false)], null, null, ["Id"])).Text;
    }

    /// <summary>The cases of the query-filter seam (card P1.F10.7).</summary>
    public static IReadOnlyList<string> SeamCaseNames { get; } =
    [
        "seam-query", "seam-query-null", "seam-count", "seam-select-by-key", "seam-update", "seam-delete", "seam-keyed-load", "seam-tenant-query",
        "seam-tenant-select-by-key", "seam-gate-reference-count",
    ];

    // "Created by the current user" and "Amount below 30" on QfNote, ANDed; a third filter answers null. A second set, for the keyed
    // load, puts a set condition beside the key list.
    private sealed class SeamFilter(Frelis.SPO.Abstractions.Query.SpoFilter? filter) : Frelis.SPO.Abstractions.ObjectSpace.ISpoQueryFilter
    {
        public Frelis.SPO.Abstractions.Query.SpoFilter? FilterFor(Frelis.SPO.Abstractions.Metadata.EntityMetadata type,
            Frelis.SPO.Abstractions.ObjectSpace.SpoOperation operation, Frelis.SPO.Abstractions.ObjectSpace.ISpoExecutionContext context) =>
            type.ClrName == Frelis.SPO.Tests.Conformance.QfNote.SpoMetadata.ClrName ? filter : null;
    }

    /// <summary>
    /// Renders one case of the query-filter seam (card P1.F10.7) for a model of <paramref name="provider"/>: the filters of the data layer
    /// ANDed behind the query's own filter, and behind the key of a keyed statement; a null answer adds nothing.
    /// </summary>
    public static string RenderSeam(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var builder = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.QueryFilterSeamModule>();
        if (name.StartsWith("seam-tenant-", StringComparison.Ordinal))
            builder.UseTenantMode();
        if (name == "seam-keyed-load")
            builder.UseQueryFilter(new SeamFilter(Frelis.SPO.Core.Query.SpoFilterExtensions.FromLambda<Frelis.SPO.Tests.Conformance.QfNote>(
                x => new[] { 10, 20, 30 }.Contains(x.Amount))));
        else if (name is not ("seam-query-null" or "seam-query-plain"))
        {
            builder.UseQueryFilter(new SeamFilter(Frelis.SPO.Core.Query.SpoFilterExtensions.FromLambda<Frelis.SPO.Tests.Conformance.QfNote>(
                x => x.CreatedBy == SpoFilterContext.UserId)));
            builder.UseQueryFilter(new SeamFilter(Frelis.SPO.Core.Query.SpoFilterExtensions.FromLambda<Frelis.SPO.Tests.Conformance.QfNote>(x => x.Amount < 30)));
        }
        // "seam-query-plain" (no golden file): the same query of a model without any filter, which "seam-query-null" must equal.
        if (name != "seam-query-plain")
            builder.UseQueryFilter(new SeamFilter(null));
        var model = builder.Build(provider);
        var info = model.FindEntity(typeof(Frelis.SPO.Tests.Conformance.QfNote))!; // Safe: the module registers QfNote.
        var context = Frelis.SPO.Abstractions.ObjectSpace.SpoExecutionContext.Create(b =>
        {
            b.UserId = "u";
            b.TenantId = new Guid("0195f3a0-0000-7000-8000-0000000000a1");
        });
        var seam = Frelis.SPO.Core.ObjectSpace.QueryFilterSeam.For(model, context, () => dialect);
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, context, seam);
        var own = new SpoComparisonPredicate("Text", SpoComparisonOperator.Equal, "x");
        var query = new SpoQuery(info.Table, own, [new SpoOrdering("Id", false)], null, 10);
        var stored = info.Table.StoredTable ?? info.Table;
        IReadOnlyList<(SchemaColumn Column, object Value)> Key(int id) =>
            [.. scope.Key(info.Table, new Frelis.SPO.Abstractions.Entities.SpoKeyValue(id)).Values.Select((v, i) => (stored.Columns.First(c => c.Name == stored.PrimaryKey[i]), v))];
        var title = stored.Columns.First(c => c.Name == "Text");
        return name switch
        {
            "seam-query" or "seam-query-null" or "seam-query-plain" or "seam-tenant-query" => renderer.Select(scope.Query(query)).Text,
            "seam-count" => renderer.Count(scope.Query(query with { Take = null, OrderBy = [] })).Text,
            "seam-select-by-key" or "seam-tenant-select-by-key" => renderer.ReadRow(scope.KeyedTable(info.Table), Key(7)).Text,
            "seam-update" => renderer.Update(scope.KeyedTable(info.Table, Frelis.SPO.Abstractions.ObjectSpace.SpoOperation.Update), [(title, "t")], Key(7), null).Text,
            "seam-delete" => renderer.Delete(scope.KeyedTable(info.Table, Frelis.SPO.Abstractions.ObjectSpace.SpoOperation.Delete), Key(7), null).Text,
            "seam-keyed-load" => renderer.Select(scope.Query(new SpoQuery(info.Table,
                new SpoKeyInPredicate(["Id"], [[1], [2], [3]]), [new SpoOrdering("Id", false)], null, null))).Text,
            // The write gate (card P1.F10.8): the existing targets of a commit's changed references, counted through the read pipeline.
            "seam-gate-reference-count" => renderer.Count(scope.Query(new SpoQuery(info.Table, new SpoKeyInPredicate(["Id"], [[1], [2], [3]]), [], null, null))).Text,
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
    }

    /// <summary>The cases of the named global query filters (card P1.F10.7b).</summary>
    public static IReadOnlyList<string> GlobalCaseNames { get; } =
        ["global-query", "global-query-ignored", "global-count", "global-select-by-key", "global-update", "global-delete"];

    private sealed class GlobalSeamFilter : Frelis.SPO.Abstractions.ObjectSpace.ISpoQueryFilter
    {
        public Frelis.SPO.Abstractions.Query.SpoFilter? FilterFor(Frelis.SPO.Abstractions.Metadata.EntityMetadata type,
            Frelis.SPO.Abstractions.ObjectSpace.SpoOperation operation, Frelis.SPO.Abstractions.ObjectSpace.ISpoExecutionContext context) =>
            type.ClrName == Frelis.SPO.Tests.Conformance.GfOwned.SpoMetadata.ClrName
                ? Frelis.SPO.Core.Query.SpoFilterExtensions.FromLambda<Frelis.SPO.Tests.Conformance.GfOwned>(x => x.CreatedBy == SpoFilterContext.UserId)
                : null;
    }

    /// <summary>
    /// Renders one case of the named global filters (card P1.F10.7b) for a company-owned class in tenant and company mode with a
    /// registered query filter: one <c>WHERE</c> with the tenant, the companies, the query's own filter, soft delete, the global
    /// filter and the seam, in that order; <c>IgnoreFilter</c> leaves only the global filter out; only reads take a global filter.
    /// </summary>
    public static string RenderGlobal(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.GlobalFilterCompanyModule>()
            .UseTenantMode().UseCompanyMode().UseQueryFilter(new GlobalSeamFilter()).Build(provider);
        var info = model.FindEntity(typeof(Frelis.SPO.Tests.Conformance.GfOwned))!; // Safe: the module registers GfOwned.
        var context = Frelis.SPO.Abstractions.ObjectSpace.SpoExecutionContext.Create(b =>
        {
            b.UserId = "u";
            b.TenantId = new Guid("0195f3a0-0000-7000-8000-0000000000a1");
            b.CurrentCompanyId = FilterCompanyOne;
            b.ActiveCompanyIds.Add(FilterCompanyTwo);
        });
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, context, Frelis.SPO.Core.ObjectSpace.QueryFilterSeam.For(model, context, () => dialect));
        var stored = info.Table.StoredTable ?? info.Table;
        IReadOnlyList<(SchemaColumn Column, object Value)> Key() =>
            [.. scope.Key(info.Table, new Frelis.SPO.Abstractions.Entities.SpoKeyValue(7)).Values.Select((v, i) => (stored.Columns.First(c => c.Name == stored.PrimaryKey[i]), v))];

        IQueryable<Frelis.SPO.Tests.Conformance.GfOwned> source = Array.Empty<Frelis.SPO.Tests.Conformance.GfOwned>().AsQueryable().Where(x => x.Name == "x");
        if (name == "global-query-ignored")
            source = Frelis.SPO.Core.Query.SpoQueryableExtensions.IgnoreFilter(source, "active");
        var translated = Frelis.SPO.Core.Query.QueryTranslator.Translate(source.Expression, info);
        var query = translated.Query with { Take = 10 };
        var queryScope = translated.IgnoredFilters.Count == 0 ? scope : scope.Ignoring(info, translated.IgnoredFilters);
        var title = stored.Columns.First(c => c.Name == "Name");
        return name switch
        {
            "global-query" or "global-query-ignored" => renderer.Select(queryScope.Query(query)).Text,
            "global-count" => renderer.Count(queryScope.Query(query with { Take = null, OrderBy = [] })).Text,
            "global-select-by-key" => renderer.ReadRow(scope.KeyedTable(info.Table), Key()).Text,
            "global-update" => renderer.Update(scope.KeyedTable(info.Table, Frelis.SPO.Abstractions.ObjectSpace.SpoOperation.Update), [(title, "t")], Key(), null).Text,
            "global-delete" => renderer.Delete(scope.KeyedTable(info.Table, Frelis.SPO.Abstractions.ObjectSpace.SpoOperation.Delete), Key(), null).Text,
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
    }

    /// <summary>The write shapes of a hierarchy object across its tables (card P1.F2b.4), one file each with the statements in the order the save sends them.</summary>
    public static IReadOnlyList<string> HierarchyWriteCaseNames { get; } =
        ["hierarchy-insert", "hierarchy-insert-many", "hierarchy-update-own", "hierarchy-update-root", "hierarchy-hard-delete", "hierarchy-soft-delete"];

    /// <summary>
    /// Renders one write shape of <see cref="Frelis.SPO.Tests.Conformance.HsPartialCredit"/> (root table document, own table credit note) from the
    /// tables the model gives the class (D-84, card P1.F2b.4): an insert writes every column of the root row (the type column with the concrete
    /// class, other classes' columns empty) and then the own table's row; an update of an own column writes the root row (modified stamp,
    /// version with its check) first; a hard delete removes the own table's row first and the root row with its version check last; a soft
    /// delete writes the root row only. The conformance tests check that the save sends these statements in this order.
    /// </summary>
    public static string RenderHierarchyWrite(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchySaveModule>().Build(provider);
        var levels = model.FindEntity(typeof(Frelis.SPO.Tests.Conformance.HsPartialCredit))!.Levels!; // Safe: a class of a hierarchy has levels.
        var (root, own) = (levels[0].Table, levels[1].Table);
        (SchemaColumn Column, object Value) Of(SchemaTable table, string column) => (table.Columns.First(c => c.Name == column), 0);
        IReadOnlyList<(SchemaColumn Column, object Value)> Key(SchemaTable table) => [Of(table, "Id")];
        // The save sends the changed columns in the table's column order; the "by" columns stay as they were without a user in the context.
        IReadOnlyList<(SchemaColumn Column, object Value)> Set(SchemaTable table, params string[] columns) =>
            [.. table.Columns.Where(c => columns.Contains(c.Name)).Select(c => (c, (object)0))];
        var version = Of(root, "Version");
        IEnumerable<string> statements = name switch
        {
            "hierarchy-insert" => [renderer.Insert(root, [.. root.Columns.Select(_ => (object)0)]).Text, renderer.Insert(own, [.. own.Columns.Select(_ => (object)0)]).Text],
            // Card P1.F6.9b: a bucket of two objects writes the root rows in one statement, then the own table's rows in one.
            "hierarchy-insert-many" => [renderer.InsertMany(root, 2), renderer.InsertMany(own, 2)],
            "hierarchy-update-own" => [renderer.Update(root, Set(root, "ModifiedAt", "Version"), Key(root), version).Text,
                renderer.Update(own, Set(own, "Share"), Key(own), null).Text],
            "hierarchy-update-root" => [renderer.Update(root, Set(root, "ModifiedAt", "Version", "Number"), Key(root), version).Text],
            "hierarchy-hard-delete" => [renderer.Delete(own, Key(own), null).Text, renderer.Delete(root, Key(root), version).Text],
            "hierarchy-soft-delete" => [renderer.Update(root, Set(root, "ModifiedAt", "IsDeleted", "DeletedAt", "Version"), Key(root), version).Text],
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
        return string.Join(";\n", statements);
    }

    /// <summary>The bulk statements on classes of a hierarchy (card P1.F2b.10), one file each with the statements in the order they run.</summary>
    public static IReadOnlyList<string> HierarchyBulkCaseNames { get; } =
        ["hierarchy-bulk-update-parent", "hierarchy-bulk-update-own", "hierarchy-bulk-update-filtered-field", "hierarchy-bulk-hard-delete",
         "hierarchy-bulk-purge-root", "hierarchy-bulk-delete-links"];

    /// <summary>
    /// Renders one bulk statement on a class of a hierarchy (D-84, D-137, card P1.F2b.10) as the ObjectSpace builds it: the filter goes to the
    /// class's read table behind its type condition. A class whose rows live in the root's table alone gets the plain statement; otherwise
    /// each table that changes gets its own statement, selecting its rows by key from the class's joined read (only the joins its filter
    /// needs): the table whose fields the filter reads and the statement changes runs last, and a hard delete removes the own tables' rows
    /// (those of the classes below first) before the root's. Link rows of the hierarchy's associations go before everything.
    /// </summary>
    public static string RenderHierarchyBulk(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var parentModel = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchyLoadModule>().Build(provider);
        var ownModel = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchySaveModule>().Build(provider);
        var linkModel = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchyAssociationModule>().Build(provider);
        BulkCommand Build(Frelis.SPO.Core.Model.SpoModel model, Type type, SpoPredicate? where, IReadOnlyList<BulkAssignment>? sets,
            Func<Frelis.SPO.Core.ObjectSpace.EntityInfo, SpoPredicate?, IReadOnlyList<(SchemaTable Table, SpoPredicate Where)>>? links = null)
        {
            var info = model.FindEntity(type)!; // Safe: the module registers the class.
            var typed = info.Table.TypeFilter is { } filter ? where is null ? filter : new SpoAndPredicate(filter, where) : where;
            var rowScope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, null);
            var scoped = rowScope.Where(info.Table.ReadAs!, typed);
            return Frelis.SPO.Core.ObjectSpace.HierarchyBulk.Build(info, scoped, sets, links?.Invoke(info, scoped) ?? [], model.EntityOfTable,
                (table, inner) => rowScope.Where(table, inner, filtered: false)!);
        }
        BulkAssignment Set(string column, object? value) => new(column, new BulkConstant(value));
        var stamps = new[] { new BulkAssignment("Version", new BulkBinary('+', new BulkColumn("Version"), new BulkConstant(1L))), Set("ModifiedAt", DateTime.UnixEpoch) };
        var command = name switch
        {
            "hierarchy-bulk-update-parent" => Build(parentModel, typeof(Frelis.SPO.Tests.Conformance.HlInvoice),
                new SpoComparisonPredicate("Total", SpoComparisonOperator.GreaterThan, 100),
                [new BulkAssignment("Total", new BulkBinary('+', new BulkColumn("Total"), new BulkConstant(1))), .. stamps]),
            "hierarchy-bulk-update-own" => Build(ownModel, typeof(Frelis.SPO.Tests.Conformance.HsPartialCredit),
                new SpoComparisonPredicate("Reason", SpoComparisonOperator.Equal, "late"), [Set("Share", 41), Set("Number", "P-2"), .. stamps]),
            "hierarchy-bulk-update-filtered-field" => Build(ownModel, typeof(Frelis.SPO.Tests.Conformance.HsCreditNote),
                new SpoComparisonPredicate("Reason", SpoComparisonOperator.Equal, "damaged"), [Set("Reason", "fixed"), .. stamps]),
            "hierarchy-bulk-hard-delete" => Build(ownModel, typeof(Frelis.SPO.Tests.Conformance.HsReview),
                new SpoComparisonPredicate("Title", SpoComparisonOperator.Equal, "check"), null),
            "hierarchy-bulk-purge-root" => Build(ownModel, typeof(Frelis.SPO.Tests.Conformance.HsDocument),
                new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, true), null),
            "hierarchy-bulk-delete-links" => Build(linkModel, typeof(Frelis.SPO.Tests.Conformance.HaCreditNote),
                new SpoComparisonPredicate("Number", SpoComparisonOperator.Equal, "C-1"), null, (info, rows) =>
                    linkModel.Links.Select(link => (link.Table, (SpoPredicate)new SpoSubqueryPredicate(
                        link.First.ClrName.EndsWith("HaDocument", StringComparison.Ordinal) ? link.FirstColumn : link.SecondColumn, info.Table.ReadAs!, "Id", rows))).ToList()),
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
        return Bulk(renderer, command);
    }

    /// <summary>The read shapes of a parent-table hierarchy (card P1.F2b.5), one statement each.</summary>
    public static IReadOnlyList<string> HierarchyReadCaseNames { get; } =
        ["hierarchy-query-root", "hierarchy-query-derived", "hierarchy-query-leaf", "hierarchy-count-derived", "hierarchy-select-by-key-derived"];

    /// <summary>
    /// Renders one read of <see cref="Frelis.SPO.Tests.Conformance.HierarchyLoadModule"/> (D-84, card P1.F2b.5): every read goes to the root
    /// table and selects all its columns, so each row can become its own class. A read of the root has no type condition; a read of a
    /// derived class puts the type condition in front of its own filter, with <c>=</c> for a class without descendants and <c>IN</c> for a
    /// class with them. The type values are literals the dialect renders from the entity ids of the model, never parameters. The renderer
    /// must carry the provider's real value converter, since the literals pass through it.
    /// </summary>
    public static string RenderHierarchyRead(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchyLoadModule>().Build(provider);
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, null);
        // Safe: the module registers these classes.
        SchemaTable View<T>() => model.FindEntity(typeof(T))!.Table;
        var byNumber = new SpoOrdering("Number", false);
        var invoices = View<Frelis.SPO.Tests.Conformance.HlInvoice>();
        return name switch
        {
            "hierarchy-query-root" => renderer.Select(scope.Query(new SpoQuery(View<Frelis.SPO.Tests.Conformance.HlDocument>(), null, [byNumber], null, 10))).Text,
            "hierarchy-query-derived" => renderer.Select(scope.Query(new SpoQuery(invoices,
                new SpoComparisonPredicate("Total", SpoComparisonOperator.LessThan, 110), [byNumber], null, 10))).Text,
            "hierarchy-query-leaf" => renderer.Select(scope.Query(new SpoQuery(View<Frelis.SPO.Tests.Conformance.HlReceipt>(), null, [byNumber], null, 10))).Text,
            "hierarchy-count-derived" => renderer.Count(scope.Query(new SpoQuery(invoices, null, [], null, null))).Text,
            "hierarchy-select-by-key-derived" => renderer.ReadRow(scope.KeyedTable(invoices),
                [(invoices.Columns.First(c => c.Name == "Id"), new Guid("0195f3a0-0000-7000-8000-0000000000b1"))]).Text,
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
    }

    /// <summary>The counter statement of a number on a class of a hierarchy (card P1.F2b.8b): the MAX reads the table that stores the number.</summary>
    public static IReadOnlyList<string> HierarchyNumberCaseNames { get; } = ["hierarchy-number-parent", "hierarchy-number-own"];

    /// <summary>
    /// Renders the counter statement of <see cref="Frelis.SPO.Tests.Conformance.HierarchyVariantModule"/>: a number of a parent-table class
    /// is counted in its root's table, a number of an own-table class in its own table, never in its root's.
    /// </summary>
    public static string RenderHierarchyNumber(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchyVariantModule>().Build(provider);
        // Safe: the module registers these classes and the model has the counter table.
        var info = model.FindEntity(name == "hierarchy-number-own" ? typeof(Frelis.SPO.Tests.Conformance.HvCredit) : typeof(Frelis.SPO.Tests.Conformance.HvInvoice))!;
        var counters = model.SequenceCounters!;
        var (table, number, _) = info.NumberColumns(info.Sequentials[0]);
        return renderer.TakeNumbers(counters,
            [(counters.Columns[0], info.Metadata.Id.Value), (counters.Columns[1], info.Sequentials[0].Property.Number), (counters.Columns[2], "")],
            counters.Columns[3], 1L, table, table.Columns.First(c => c.Name == number), []).Text;
    }

    /// <summary>The query filters over a hierarchy (card P1.F2b.10), one statement each.</summary>
    public static IReadOnlyList<string> HierarchySeamCaseNames { get; } =
        ["hierarchy-seam-query-derived", "hierarchy-seam-query-root", "hierarchy-seam-select-by-key-derived", "hierarchy-seam-update-level"];

    /// <summary>
    /// Renders one statement of <see cref="Frelis.SPO.Tests.Conformance.HierarchyFilterModule"/> with the filters of
    /// <see cref="Frelis.SPO.Tests.Conformance.HierarchyFilterTests.Rules"/> (card P1.F2b.10): a read of a class gets the filters of the class
    /// and of the classes above it, and the filter of each class below it behind that class's type condition (<c>NOT spo_type IN (…) OR …</c>);
    /// a derived class's global filter takes part as well. The keyed writes are in <see cref="HierarchyKeyedWriteCaseNames"/>.
    /// </summary>
    public static string RenderHierarchySeam(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchyFilterModule>()
            .UseQueryFilter(new Frelis.SPO.Tests.Conformance.HierarchyFilterTests.Rules()).Build(provider);
        var context = Frelis.SPO.Abstractions.ObjectSpace.SpoExecutionContext.Create(b => b.UserId = "u");
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, context, Frelis.SPO.Core.ObjectSpace.QueryFilterSeam.For(model, context, () => dialect));
        // Safe: the module registers these classes.
        Frelis.SPO.Core.ObjectSpace.EntityInfo Info<T>() => model.FindEntity(typeof(T))!;
        var byNumber = new SpoOrdering("Number", false);
        var key = new Guid("0195f3a0-0000-7000-8000-0000000000c1");
        var corrections = Info<Frelis.SPO.Tests.Conformance.HfCorrection>();
        var root = corrections.Levels![0].Table; // Safe: a class of a hierarchy has levels.
        return name switch
        {
            "hierarchy-seam-query-derived" => renderer.Select(scope.Query(new SpoQuery(Info<Frelis.SPO.Tests.Conformance.HfInvoice>().Table, null, [byNumber], null, 10))).Text,
            "hierarchy-seam-query-root" => renderer.Select(scope.Query(new SpoQuery(Info<Frelis.SPO.Tests.Conformance.HfDocument>().Table, null, [byNumber], null, 10))).Text,
            "hierarchy-seam-select-by-key-derived" => renderer.ReadRow(scope.KeyedTable(corrections.Table),
                [(corrections.Table.Columns.First(c => c.Name == "Id"), key)]).Text,
            // Card P1.F2b.13: the update of a parent-table class's row carries the filters of the class and of every class above it, and its type.
            "hierarchy-seam-update-level" => renderer.Update(scope.KeyedWriteTable(root, Frelis.SPO.Abstractions.ObjectSpace.SpoOperation.Update, corrections),
                [(root.Columns.First(c => c.Name == "Delta"), 7)], [(root.Columns.First(c => c.Name == "Id"), key)], null).Text,
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
    }

    /// <summary>The keyed writes of an object of a hierarchy with own tables and filters (card P1.F2b.13), one statement each.</summary>
    public static IReadOnlyList<string> HierarchyKeyedWriteCaseNames { get; } =
        ["hierarchy-write-update-root", "hierarchy-write-update-own-first", "hierarchy-write-update-own-later", "hierarchy-write-soft-delete-root",
         "hierarchy-write-delete-own-first", "hierarchy-write-delete-own-later", "hierarchy-write-delete-root", "hierarchy-write-tenant-update-root",
         "hierarchy-write-tenant-delete-own-first"];

    /// <summary>
    /// Renders one keyed write of <see cref="Frelis.SPO.Tests.Conformance.HierarchyKeyedWriteModule"/> with the filters of
    /// <see cref="Frelis.SPO.Tests.Conformance.HierarchyKeyedWriteFilterTests.Rules"/> (card P1.F2b.13): the first statement of the object's write
    /// carries the filters of its class and of the classes above it as <c>EXISTS</c> over the joined tables (a plain condition when it writes the
    /// root and the filters read only the root's columns), with the key as parameters of the sub-select; the later statements carry the scope alone.
    /// </summary>
    public static string RenderHierarchyKeyedWrite(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var tenant = name.Contains("tenant", StringComparison.Ordinal);
        var tenantId = new Guid("0b1c2d3e-0000-4000-8000-00000000000a");
        var builder = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchyKeyedWriteModule>()
            .UseQueryFilter(new Frelis.SPO.Tests.Conformance.HierarchyKeyedWriteFilterTests.Rules([Frelis.SPO.Abstractions.ObjectSpace.SpoOperation.Update, Frelis.SPO.Abstractions.ObjectSpace.SpoOperation.Delete]));
        var model = (tenant ? builder.UseTenantMode() : builder).Build(provider);
        var context = Frelis.SPO.Abstractions.ObjectSpace.SpoExecutionContext.Create(b =>
        {
            b.UserId = "u";
            if (tenant)
                b.TenantId = tenantId;
        });
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, context, Frelis.SPO.Core.ObjectSpace.QueryFilterSeam.For(model, context, () => dialect));
        var firm = model.FindEntity(typeof(Frelis.SPO.Tests.Conformance.HkFirm))!; // Safe: the module registers it.
        var levels = firm.Levels!; // Safe: a class of a hierarchy has levels.
        var key = new Guid("0195f3a0-0000-7000-8000-0000000000c2");
        var update = Frelis.SPO.Abstractions.ObjectSpace.SpoOperation.Update;
        var delete = Frelis.SPO.Abstractions.ObjectSpace.SpoOperation.Delete;
        SchemaTable Stored(SchemaTable table) => table.StoredTable ?? table;
        IReadOnlyList<(SchemaColumn Column, object Value)> Key(SchemaTable table) =>
            [.. table.PrimaryKey.Select(k => (table.Columns.First(c => c.Name == k), k == table.TenantColumn ? (object)tenantId : key))];
        SqlStatement Update(SchemaTable keyed, string column, SchemaTable level) =>
            renderer.Update(keyed, [(keyed.Columns.First(c => c.Name == column), 7)], Key(keyed), null);
        var (rootTable, middleTable, ownTable) = (levels[0].Table, levels[1].Table, levels[2].Table);
        return name switch
        {
            "hierarchy-write-update-root" or "hierarchy-write-tenant-update-root" =>
                Update(scope.KeyedWriteTable(rootTable, update, firm), "Name", rootTable).Text,
            "hierarchy-write-update-own-first" => Update(scope.KeyedWriteTable(ownTable, update, firm), "Rating", ownTable).Text,
            "hierarchy-write-update-own-later" => Update(scope.KeyedTable(ownTable, null), "Rating", ownTable).Text,
            "hierarchy-write-soft-delete-root" => Update(scope.KeyedWriteTable(rootTable, delete, firm), "IsDeleted", rootTable).Text,
            "hierarchy-write-delete-own-first" or "hierarchy-write-tenant-delete-own-first" =>
                renderer.Delete(scope.KeyedWriteTable(ownTable, delete, firm), Key(Stored(ownTable)) is var k0 && k0.Count > 0 ? k0 : [], null).Text,
            "hierarchy-write-delete-own-later" => renderer.Delete(scope.KeyedTable(middleTable, null), Key(Stored(middleTable)), null).Text,
            "hierarchy-write-delete-root" => renderer.Delete(scope.KeyedTable(rootTable, null), Key(Stored(rootTable)), null).Text,
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
    }

    /// <summary>The read shapes of a hierarchy with own tables (card P1.F2b.6), one statement each.</summary>
    public static IReadOnlyList<string> HierarchyJoinCaseNames { get; } =
        ["hierarchy-join-query-root", "hierarchy-join-query-own", "hierarchy-join-query-parent-under-own", "hierarchy-join-projection",
         "hierarchy-join-count", "hierarchy-join-select-by-key", "hierarchy-join-select-by-key-locked", "hierarchy-join-tenant-query-own",
         "hierarchy-join-tenant-select-by-key", "hierarchy-lock-own-row"];

    /// <summary>
    /// Renders one read of <see cref="Frelis.SPO.Tests.Conformance.HierarchyQueryModule"/> (D-84, card P1.F2b.6): the root table under the
    /// alias <c>h</c>, the own tables of the class's chain by INNER JOIN and those of its descendants by LEFT JOIN, each on the key, and only
    /// the tables whose columns the statement uses. A locked read locks the root row.
    /// </summary>
    public static string RenderHierarchyJoin(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchyQueryModule>().Build(provider);
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, null);
        // Safe: the module registers these classes.
        SchemaTable View<T>() => model.FindEntity(typeof(T))!.Table;
        var byNumber = new SpoOrdering("Number", false);
        var notes = View<Frelis.SPO.Tests.Conformance.HqCreditNote>();
        IReadOnlyList<(SchemaColumn Column, object Value)> Key(SchemaTable table) =>
            [(table.Columns.First(c => c.Name == "Id"), new Guid("0195f3a0-0000-7000-8000-0000000000b2"))];
        // Card P1.F2b.10: in tenant mode the stored read joins each own table on (tenant, id) and is scoped by the root's tenant column.
        var tenantModel = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchyQueryModule>().UseTenantMode().Build(provider);
        var tenant = new Guid("0195f3a0-0000-7000-8000-0000000000a1");
        var tenantScope = Frelis.SPO.Core.ObjectSpace.RowScope.ForTenant(tenant);
        var tenantNotes = tenantModel.FindEntity(typeof(Frelis.SPO.Tests.Conformance.HqCreditNote))!.Table;
        string TenantReadByKey()
        {
            var keyed = tenantScope.KeyedTable(tenantNotes);
            return renderer.ReadRow(keyed, [(keyed.Columns.First(c => c.Name == "TenantId"), tenant), (keyed.Columns.First(c => c.Name == "Id"), new Guid("0195f3a0-0000-7000-8000-0000000000b2"))]).Text;
        }
        // Card P1.F2b.10: GetForUpdate on a lite class also locks the row of its own table, read by key without the seams.
        string OwnRowLock()
        {
            var lite = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchySaveModule>().Build(provider);
            var own = lite.FindEntity(typeof(Frelis.SPO.Tests.Conformance.HsReview))!.Levels![1].Table; // Safe: an own-table class has two levels.
            var keyed = Frelis.SPO.Core.ObjectSpace.RowScope.For(lite, null).KeyedTable(own, null);
            return renderer.ReadRow(keyed, Key(keyed), Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive, noWait: false).Text;
        }
        return name switch
        {
            "hierarchy-lock-own-row" => OwnRowLock(),
            "hierarchy-join-tenant-query-own" => renderer.Select(tenantScope.Query(new SpoQuery(tenantNotes,
                new SpoComparisonPredicate("Reason", SpoComparisonOperator.Equal, "x"), [byNumber], null, 10))).Text,
            "hierarchy-join-tenant-select-by-key" => TenantReadByKey(),
            "hierarchy-join-query-root" => renderer.Select(scope.Query(new SpoQuery(View<Frelis.SPO.Tests.Conformance.HqDocument>(), null, [byNumber], null, 10))).Text,
            "hierarchy-join-query-own" => renderer.Select(scope.Query(new SpoQuery(notes,
                new SpoComparisonPredicate("Reason", SpoComparisonOperator.Equal, "x"), [byNumber], null, 10))).Text,
            "hierarchy-join-query-parent-under-own" => renderer.Select(scope.Query(new SpoQuery(View<Frelis.SPO.Tests.Conformance.HqPartialCredit>(),
                new SpoComparisonPredicate("Share", SpoComparisonOperator.GreaterThan, 1), [byNumber], null, 10))).Text,
            "hierarchy-join-projection" => renderer.Select(scope.Query(new SpoQuery(View<Frelis.SPO.Tests.Conformance.HqRefund>(), null, [byNumber], null, null,
                ["Number", "Bank"]))).Text,
            "hierarchy-join-count" => renderer.Count(scope.Query(new SpoQuery(notes, null, [], null, null))).Text,
            "hierarchy-join-select-by-key" => renderer.ReadRow(scope.KeyedTable(notes), Key(notes)).Text,
            "hierarchy-join-select-by-key-locked" => renderer.ReadRow(scope.KeyedTable(notes), Key(notes),
                Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive, noWait: false).Text,
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
    }

    /// <summary>The type filters over a hierarchy (card P1.F2b.7), one statement each.</summary>
    public static IReadOnlyList<string> HierarchyTypeFilterCaseNames { get; } =
        ["hierarchy-type-oftype-leaf", "hierarchy-type-oftype-middle", "hierarchy-type-is-in-or", "hierarchy-type-oftype-then-field",
         "hierarchy-type-oftype-then-own-field", "hierarchy-type-all", "hierarchy-type-none"];

    /// <summary>
    /// Renders one type filter of <see cref="Frelis.SPO.Tests.Conformance.HierarchyTypeFilterModule"/> (D-84, card P1.F2b.7) through the query
    /// translator: <c>OfType&lt;T&gt;()</c> and <c>x is T</c> become the type condition of <c>Query&lt;T&gt;()</c>, with <c>=</c> for a leaf and
    /// <c>IN</c> for a class with descendants; a type every row is renders no condition and a class outside the queried class's chain
    /// renders constant false.
    /// </summary>
    public static string RenderHierarchyTypeFilter(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.HierarchyTypeFilterModule>().Build(provider);
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, null);
        IQueryable<T> Source<T>() => Array.Empty<T>().AsQueryable();
        var items = Source<Frelis.SPO.Tests.Conformance.HtItem>();
        var (expression, queried) = name switch
        {
            "hierarchy-type-oftype-leaf" => (items.OfType<Frelis.SPO.Tests.Conformance.HtTool>().Expression, typeof(Frelis.SPO.Tests.Conformance.HtItem)),
            "hierarchy-type-oftype-middle" => (items.OfType<Frelis.SPO.Tests.Conformance.HtBook>().Expression, typeof(Frelis.SPO.Tests.Conformance.HtItem)),
            "hierarchy-type-is-in-or" => (items.Where(x => x is Frelis.SPO.Tests.Conformance.HtTool || x.Name == "n").Expression, typeof(Frelis.SPO.Tests.Conformance.HtItem)),
            "hierarchy-type-oftype-then-field" => (items.OfType<Frelis.SPO.Tests.Conformance.HtBook>().Where(b => b.Pages > 100).Expression,
                typeof(Frelis.SPO.Tests.Conformance.HtItem)),
            "hierarchy-type-oftype-then-own-field" => (items.OfType<Frelis.SPO.Tests.Conformance.HtManual>().Where(m => m.Edition == 2).Expression,
                typeof(Frelis.SPO.Tests.Conformance.HtItem)),
            "hierarchy-type-all" => (items.Where(x => x is Frelis.SPO.Tests.Conformance.HtItem).Expression, typeof(Frelis.SPO.Tests.Conformance.HtItem)),
            "hierarchy-type-none" => (Source<Frelis.SPO.Tests.Conformance.HtBook>().Where(x => ((Frelis.SPO.Tests.Conformance.HtItem)x) is Frelis.SPO.Tests.Conformance.HtTool).Expression,
                typeof(Frelis.SPO.Tests.Conformance.HtBook)),
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
        // Safe: the module registers every class named above.
        var translated = Frelis.SPO.Core.Query.QueryTranslator.Translate(expression, model.FindEntity(queried)!, findEntity: model.FindEntity);
        return renderer.Select(scope.Query(translated.Query with { Take = 10 })).Text;
    }

    /// <summary>The cases of field access (card P1.F10.9).</summary>
    public static IReadOnlyList<string> FieldCaseNames { get; } = ["field-query", "field-select-by-key", "field-select-by-key-locked"];

    private sealed class NoSalaryRead : Frelis.SPO.Abstractions.ObjectSpace.ISpoFieldAccess
    {
        public Frelis.SPO.Abstractions.ObjectSpace.SpoFieldGrant Grant(Frelis.SPO.Abstractions.Metadata.EntityMetadata type,
            Frelis.SPO.Abstractions.Metadata.PropertyMetadata field, Frelis.SPO.Abstractions.ObjectSpace.SpoOperation operation,
            Frelis.SPO.Abstractions.ObjectSpace.ISpoExecutionContext context) =>
            operation == Frelis.SPO.Abstractions.ObjectSpace.SpoOperation.Read && field.ClrName == "Salary"
                ? Frelis.SPO.Abstractions.ObjectSpace.SpoFieldGrant.Denied
                : Frelis.SPO.Abstractions.ObjectSpace.SpoFieldGrant.Granted;
    }

    /// <summary>
    /// Renders one case of field access (card P1.F10.9): a column not granted for read keeps its place in the select list as <c>NULL</c>,
    /// in a query, in the read by key and in the locked read by key, so the positional row reads stay as they were.
    /// </summary>
    public static string RenderField(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.FieldAccessModule>()
            .UseFieldAccess(new NoSalaryRead()).Build(provider);
        var info = model.FindEntity(typeof(Frelis.SPO.Tests.Conformance.FaEmployee))!; // Safe: the module registers FaEmployee.
        var context = Frelis.SPO.Abstractions.ObjectSpace.SpoExecutionContext.Create(b => b.UserId = "u");
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, context,
            grants: Frelis.SPO.Core.ObjectSpace.FieldGrants.For(model, context, isSystem: false));
        IReadOnlyList<(SchemaColumn Column, object Value)> key = [(info.Table.Columns.First(c => c.Name == "Id"), 7)];
        return name switch
        {
            "field-query" => renderer.Select(scope.Query(new SpoQuery(info.Table,
                new SpoComparisonPredicate("Name", SpoComparisonOperator.Equal, "x"), [new SpoOrdering("Id", false)], null, 10))).Text,
            "field-select-by-key" => renderer.ReadRow(scope.KeyedTable(info.Table), key).Text,
            "field-select-by-key-locked" => renderer.ReadRow(scope.KeyedTable(info.Table), key,
                Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive, noWait: false).Text,
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
    }

    /// <summary>The cases of delayed properties (card P1.F5e.1).</summary>
    public static IReadOnlyList<string> DelayedCaseNames { get; } = ["delayed-query", "delayed-select-by-key", "delayed-projection", "delayed-load", "delayed-group-load"];

    /// <summary>
    /// Renders one case of delayed properties (card P1.F5e.1): a read of whole rows keeps the place of each delayed column in the select list as <c>NULL</c>, so
    /// the positional row reads stay as they were, and never selects its value; a projection that names the column reads it; the load of the value is
    /// one statement over the key and the column.
    /// </summary>
    public static string RenderDelayed(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.DelayedScanModule>().Build(provider);
        var info = model.FindEntity(typeof(Frelis.SPO.Tests.Conformance.DlScan))!; // Safe: the module registers DlScan.
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, null);
        IReadOnlyList<(SchemaColumn Column, object Value)> key = [(info.Table.Columns.First(c => c.Name == "Id"), 7)];
        var pages = new SpoComparisonPredicate("Pages", SpoComparisonOperator.GreaterThan, 3);
        if (name == "delayed-group-load")
        {
            // Card P1.F5e.6: the load of one member of a group names the key and every column of the group.
            var grouped = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.DelayedGroupModule>().Build(provider);
            var media = grouped.FindEntity(typeof(Frelis.SPO.Tests.Conformance.DlMedia))!; // Safe: the module registers DlMedia.
            string[] columns = ["Id", .. media.DelayedGroupOf(media.FindColumn("Thumb")).Select(c => media.Table.Columns[c].Name)];
            return renderer.Select(Frelis.SPO.Core.ObjectSpace.RowScope.For(grouped, null)
                .Query(new SpoQuery(media.Table, new SpoKeyInPredicate(["Id"], [[1], [2], [3]]), [], null, null, columns))).Text;
        }
        return name switch
        {
            "delayed-query" => renderer.Select(scope.Query(new SpoQuery(info.Table, pages, [new SpoOrdering("Id", false)], null, 10))).Text,
            "delayed-select-by-key" => renderer.ReadRow(scope.KeyedTable(info.Table), key).Text,
            "delayed-projection" => renderer.Select(scope.Query(new SpoQuery(info.Table, pages, [new SpoOrdering("Id", false)], null, 10, ["Id", "Image"]))).Text,
            "delayed-load" => renderer.Select(scope.Query(new SpoQuery(info.Table, new SpoKeyInPredicate(["Id"], [[1], [2], [3]]), [], null, null, ["Id", "Image"]))).Text,
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
    }

    /// <summary>Renders one case; the parameter values are placeholders, only the text is recorded.</summary>
    public static string Render(SqlRenderer renderer, string name)
    {
        var id = Guid.Empty;
        (SchemaColumn Column, object Value) Key(SchemaTable table) => (table.Columns[0], id);
        (SchemaColumn Column, object Value) Set(SchemaTable table, string column) => (table.Columns.First(c => c.Name == column), 0);
        var fullVersion = Set(Full, "Version");

        return name switch
        {
            "full-insert" => renderer.Insert(Full, [.. Full.Columns.Select(_ => (object)0)]).Text,
            "full-update-changed" => renderer.Update(Full, [Set(Full, "ModifiedAt"), Set(Full, "Title")], [Key(Full)], null).Text,
            "full-update-version" => renderer.Update(Full, [Set(Full, "ModifiedAt"), Set(Full, "Title"), fullVersion], [Key(Full)], fullVersion).Text,
            "full-soft-delete" => renderer.Update(Full,
                [Set(Full, "ModifiedAt"), Set(Full, "ModifiedBy"), Set(Full, "IsDeleted"), Set(Full, "DeletedAt"), Set(Full, "DeletedBy"), fullVersion], [Key(Full)], fullVersion).Text,
            "full-hard-delete" => renderer.Delete(Full, [Key(Full)], fullVersion).Text,
            "full-select-by-key" => renderer.ReadRow(Full, [Key(Full)]).Text,
            "full-key-list" => renderer.Select(new SpoQuery(Full,
                new SpoAndPredicate(new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, false),
                    new SpoKeyInPredicate(["Id"], [[id], [id], [id]])),
                [], null, null)).Text,
            // FindObject (P1.F5.1b): the predicate and the soft-delete filter, ordered by the key, limited to one row.
            "find-comparison" => renderer.Select(Find(new SpoComparisonPredicate("Amount", SpoComparisonOperator.GreaterThan, 0))).Text,
            "find-string-match" => renderer.Select(Find(new SpoStringMatchPredicate("Title", SpoStringMatchKind.StartsWith, "a"))).Text,
            "find-null-check" => renderer.Select(Find(new SpoNullCheckPredicate("ModifiedBy", true))).Text,
            // P1.F5.6: OnlyDeleted() turns the soft-delete filter round; a restore is an UPDATE that clears the deleted columns;
            // a purge is one DELETE with the version check, with no UPDATE before it.
            "full-only-deleted" => renderer.Select(new SpoQuery(Full, new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, true),
                [new SpoOrdering("Id", false)], null, null)).Text,
            "full-restore" => renderer.Update(Full,
                [Set(Full, "ModifiedAt"), Set(Full, "IsDeleted"), Set(Full, "DeletedAt"), Set(Full, "ModifiedBy"), Set(Full, "DeletedBy"), fullVersion], [Key(Full)], fullVersion).Text,
            "full-purge" => renderer.Delete(Full, [Key(Full)], fullVersion).Text,
            "lite-insert" => renderer.Insert(Lite, [.. Lite.Columns.Select(_ => (object)0)]).Text,
            // Card P1.F6.9: the multi-row insert of one bucket; row r takes the parameters r * columns upward.
            "lite-insert-many" => renderer.InsertMany(Lite, 4),
            "full-insert-many" => renderer.InsertMany(Full, 2),
            "tenant-insert-many" => renderer.InsertMany(Tenanted, 2),
            // Card P1.F6.9b: the rows of a link table go in the same statement, with the hidden tenant column stamped like the single row.
            "tenant-link-insert-many" => renderer.InsertMany(TenantLink, 2),
            // Card P1.F6.10: a batch of single-row statements; statement s takes its parameters from s * stride upward.
            "full-update-many" => string.Join(";\n", renderer.UpdateMany(Full, [Set(Full, "Title").Column, Set(Full, "ModifiedAt").Column, fullVersion.Column], [Key(Full).Column], fullVersion.Column, 2)),
            "full-delete-many" => string.Join(";\n", renderer.DeleteMany(Full, [Key(Full).Column], fullVersion.Column, 2)),
            "lite-update-changed" => renderer.Update(Lite, [Set(Lite, "Title")], [Key(Lite)], null).Text,
            "lite-hard-delete" => renderer.Delete(Lite, [Key(Lite)], null).Text,
            "lite-select-by-key" => renderer.ReadRow(Lite, [Key(Lite)]).Text,
            // P1.F5c.1b: x.Reference == entity, x.Reference.Id == key and x.KeyProperty == key are this one comparison on the reference's
            // column; x.Reference == null is the null check. Nothing is joined.
            "reference-comparison" => renderer.Select(new SpoQuery(ReferenceTables[0],
                new SpoComparisonPredicate("Customer", SpoComparisonOperator.Equal, id), [new SpoOrdering("Id", false)], null, null)).Text,
            "reference-null-check" => renderer.Select(new SpoQuery(ReferenceTables[0],
                new SpoNullCheckPredicate("Region", true), [new SpoOrdering("Id", false)], null, null)).Text,
            // P1.F5c.11: the element compared with an entity is the key column compared with its key — the same statement as Id == key.
            "element-entity-comparison" => renderer.Select(new SpoQuery(ReferenceTables[0],
                new SpoComparisonPredicate("Id", SpoComparisonOperator.Equal, id), [new SpoOrdering("Id", false)], null, null)).Text,
            // P1.F5c.2, the one keyed-load path. A reference load reads the targets by their keys, soft-deleted ones included; a
            // collection load reads the children whose reference column holds one of the owners' keys and hides soft-deleted children;
            // Query(parent, collection) is the same condition for one owner, as the root of an ordinary query.
            "keyed-reference-load" => renderer.Select(new SpoQuery(Full,
                new SpoKeyInPredicate(["Id"], [[id], [id], [id]]), [new SpoOrdering("Id", false)], null, null)).Text,
            "keyed-collection-load" => renderer.Select(new SpoQuery(Child,
                new SpoAndPredicate(new SpoKeyInPredicate(["Invoice"], [[id], [id], [id]]), new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, false)),
                [new SpoOrdering("Id", false)], null, null)).Text,
            "query-parent-collection" => renderer.Select(new SpoQuery(Child,
                new SpoAndPredicate(new SpoComparisonPredicate("Invoice", SpoComparisonOperator.Equal, id), new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, false)),
                [new SpoOrdering("Id", false)], null, null)).Text,
            // P1.F5c.6: a many-to-many collection load joins the target rows to the link rows of the owners; the owner's key is the
            // last column of every row, and soft-deleted targets are hidden.
            "keyed-link-load" => renderer.Select(new SpoQuery(Full,
                new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, false), [new SpoOrdering("Id", false)], null, null)
            {
                Alias = "t",
                Join = new SpoJoin(
                    new SpoQuery(LinkTables[0], new SpoKeyInPredicate(["Tag"], [[1], [2], [3]]), [], null, null, ["Tag"]) { Alias = "l" },
                    "Id", "Invoice"),
            }).Text,
            // P1.F5c.7: the guard in front of a real delete asks every association that refers to the row with one statement; a
            // class that refers to itself leaves the row's own reference out.
            "referrer-guard" => renderer.Probe(
            [
                (Child, new SpoComparisonPredicate("Invoice", SpoComparisonOperator.Equal, id)),
                (ReferenceTables[1], new SpoComparisonPredicate("Customer", SpoComparisonOperator.Equal, id)),
                (Full, new SpoAndPredicate(new SpoComparisonPredicate("Title", SpoComparisonOperator.Equal, "x"), new SpoComparisonPredicate("Id", SpoComparisonOperator.NotEqual, id))),
            ]).Text,
            // P1.F8.3a: the statement that takes numbers from a counter, with series fields and without. The values are placeholders.
            "sequence-take-series" => renderer.TakeNumbers(SequenceTables[0],
                [(SequenceTables[0].Columns[0], id), (SequenceTables[0].Columns[1], 4), (SequenceTables[0].Columns[2], "k")], SequenceTables[0].Columns[3], 3L,
                SequenceTables[1], SequenceTables[1].Columns[3], [(SequenceTables[1].Columns[1], "d"), (SequenceTables[1].Columns[2], 0)]).Text,
            "sequence-take-plain" => renderer.TakeNumbers(SequenceTables[0],
                [(SequenceTables[0].Columns[0], id), (SequenceTables[0].Columns[1], 5), (SequenceTables[0].Columns[2], "")], SequenceTables[0].Columns[3], 1L,
                SequenceTables[1], SequenceTables[1].Columns[4], []).Text,
            // P1.F8.4: the take that first raises the counter to a floor (supplied numbers, repair), and the statement that sets a
            // counter when the series is below the number.
            "sequence-take-floor" => renderer.TakeNumbers(SequenceTables[0],
                [(SequenceTables[0].Columns[0], id), (SequenceTables[0].Columns[1], 4), (SequenceTables[0].Columns[2], "k")], SequenceTables[0].Columns[3], 2L,
                SequenceTables[1], SequenceTables[1].Columns[3], [(SequenceTables[1].Columns[1], "d"), (SequenceTables[1].Columns[2], 0)], floor: 13L).Text,
            "sequence-set-next" => renderer.TakeNumbers(SequenceTables[0],
                [(SequenceTables[0].Columns[0], id), (SequenceTables[0].Columns[1], 4), (SequenceTables[0].Columns[2], "k")], SequenceTables[0].Columns[3], 0L,
                SequenceTables[1], SequenceTables[1].Columns[3], [(SequenceTables[1].Columns[1], "d"), (SequenceTables[1].Columns[2], 0)], floor: 1235L, exact: true).Text,
            // P1.F10.4a: the same statements in tenant mode, as RowScope shapes them: the tenant first in every key and filter, as a
            // parameter; the user's filter in its own parentheses; the view's columns selected; the tenant stamped on insert.
            "tenant-select-by-key" => renderer.ReadRow(Tenanted, TenantKey(7)).Text,
            "tenant-query" => renderer.Select(TenantScope.Query(new SpoQuery(Frelis.SPO.Core.ObjectSpace.RowScope.View(Tenanted),
                new SpoOrPredicate(new SpoComparisonPredicate("Amount", SpoComparisonOperator.GreaterThan, 0), new SpoComparisonPredicate("Title", SpoComparisonOperator.Equal, "x")),
                [new SpoOrdering("Id", false)], null, 10))).Text,
            "tenant-keyed-load" => renderer.Select(TenantScope.Query(new SpoQuery(Frelis.SPO.Core.ObjectSpace.RowScope.View(Tenanted),
                new SpoKeyInPredicate(["Id"], [[1], [2], [3]]), [new SpoOrdering("Id", false)], null, null))).Text,
            "tenant-update" => renderer.Update(Tenanted, [(Title, "t")], TenantKey(7), null).Text,
            "tenant-insert" => renderer.Insert(Tenanted, [.. TenantScope.Stamp(Frelis.SPO.Core.ObjectSpace.RowScope.View(Tenanted), [7, "t", 1]).Select(v => v!)]).Text,
            // P1.F10.4b: a link row is stamped with the tenant and deleted by its key with the tenant; the link rows of a deleted
            // owner are read by the owner's column behind the scope. The counter statement keys the counter by the tenant and reads
            // the MAX only from the tenant's rows, each a parameter of its own.
            "tenant-link-insert" => renderer.Insert(TenantLink, [.. TenantScope.Stamp(TenantLink, [1, 2]).Select(v => v!)]).Text,
            "tenant-link-delete" => renderer.Delete(TenantLink,
                [.. TenantScope.Key(TenantLink, new Frelis.SPO.Abstractions.Entities.SpoKeyValue(1, 2)).Values.Select((v, i) => (TenantLink.Columns[i], v))], null).Text,
            "tenant-link-read" => renderer.Select(TenantScope.Query(new SpoQuery(TenantLink,
                new SpoKeyInPredicate(["Ledger"], [[1], [2]]), [], null, null, ["Ledger", "Tag"]))).Text,
            "tenant-sequence-take" => renderer.TakeNumbers(TenantCounters, TenantCounterKey(id), TenantCounters.Columns[4], 3L,
                TenantReceipt, TenantReceipt.Columns[4], [(TenantReceipt.Columns[2], "d"), (TenantReceipt.Columns[3], 0)], tenant: TenantScope.Tenant).Text,
            "tenant-sequence-set-next" => renderer.TakeNumbers(TenantCounters, TenantCounterKey(id), TenantCounters.Columns[4], 0L,
                TenantReceipt, TenantReceipt.Columns[4], [(TenantReceipt.Columns[2], "d"), (TenantReceipt.Columns[3], 0)], floor: 1235L, exact: true,
                tenant: TenantScope.Tenant).Text,
            // P1.F10.5a-3: counters per company. The company follows the tenant in the counter's key and in the conditions of the MAX of a
            // company-owned table; a class that is not company-owned has the empty company in the key and no condition of its own.
            "company-sequence-take" => renderer.TakeNumbers(CompanyCounters, CompanyCounterKey(id), CompanyCounters.Columns[5], 3L,
                CompanyReceipt, CompanyReceipt.Columns[5], [(CompanyReceipt.Columns[3], "d"), (CompanyReceipt.Columns[4], 0)], tenant: TenantScope.Tenant, company: CompanyTwo).Text,
            "company-sequence-set-next" => renderer.TakeNumbers(CompanyCounters, CompanyCounterKey(id), CompanyCounters.Columns[5], 0L,
                CompanyReceipt, CompanyReceipt.Columns[5], [(CompanyReceipt.Columns[3], "d"), (CompanyReceipt.Columns[4], 0)], floor: 1235L, exact: true,
                tenant: TenantScope.Tenant, company: CompanyTwo).Text,
            "company-shared-sequence-take" => renderer.TakeNumbers(CompanyCounters, CompanyCounterKey(id), CompanyCounters.Columns[5], 3L,
                TenantReceipt, TenantReceipt.Columns[4], [(TenantReceipt.Columns[2], "d"), (TenantReceipt.Columns[3], 0)], tenant: TenantScope.Tenant,
                company: Frelis.SPO.Core.ObjectSpace.RowScope.NoCompany).Text,
            // P1.F10.5a-2: company mode, as RowScope shapes it: the active companies behind the tenant in every filter (an array on
            // PostgreSQL, a list elsewhere, false when empty) and behind the key of a keyed statement, whose key is the Id alone (D-156);
            // the company stamped on insert; a link row's company in its key.
            "company-select-by-key" => renderer.ReadRow(OwnedKeyed, OwnedKey(7)).Text,
            "company-query" => renderer.Select(CompanyScope.Query(OwnedQuery(Owned))).Text,
            "company-query-one" => renderer.Select(OneCompanyScope.Query(OwnedQuery(OwnedNoTenant))).Text,
            "company-query-none" => renderer.Select(NoCompanyScope.Query(OwnedQuery(OwnedNoTenant))).Text,
            "company-keyed-load" => renderer.Select(CompanyScope.Query(new SpoQuery(Frelis.SPO.Core.ObjectSpace.RowScope.View(Owned),
                new SpoKeyInPredicate(["Id"], [[1], [2], [3]]), [new SpoOrdering("Id", false)], null, null))).Text,
            "company-update" => renderer.Update(OwnedKeyed, [(Title, "t")], OwnedKey(7), null).Text,
            // P1.F22.1 (D-137): one set-based statement; the link rows of a hard delete go first, selected by the same scoped filter.
            "bulk-update" => Bulk(renderer, new BulkCommand(Full, new SpoAndPredicate(new SpoComparisonPredicate("Amount", SpoComparisonOperator.GreaterThan, 0),
                new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, false)),
                [new BulkAssignment("Title", new BulkConstant("t")), new BulkAssignment("Version", new BulkBinary('+', new BulkColumn("Version"), new BulkConstant(1L))),
                    new BulkAssignment("ModifiedAt", new BulkConstant(DateTime.UnixEpoch))], [])),
            "bulk-update-expression" => Bulk(renderer, new BulkCommand(Full, null,
                [new BulkAssignment("Amount", new BulkCoalesce(new BulkBinary('*', new BulkColumn("Amount"), new BulkConstant(2)), new BulkConstant(0))),
                    new BulkAssignment("ModifiedBy", new BulkConstant(null))], [])),
            "bulk-soft-delete" => Bulk(renderer, new BulkCommand(Full, new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, false),
                [new BulkAssignment("IsDeleted", new BulkConstant(true)), new BulkAssignment("DeletedAt", new BulkConstant(DateTime.UnixEpoch)),
                    new BulkAssignment("Version", new BulkBinary('+', new BulkColumn("Version"), new BulkConstant(1L)))], [])),
            "bulk-hard-delete" => Bulk(renderer, new BulkCommand(Lite, new SpoStringMatchPredicate("Title", SpoStringMatchKind.StartsWith, "a"), null, [])),
            // P1.F22.3: the rows a bulk statement changes come back with it (RETURNING, OUTPUT on SQL Server), for one audit entry per row.
            "bulk-update-returning" => Bulk(renderer, new BulkCommand(Full, new SpoComparisonPredicate("Amount", SpoComparisonOperator.GreaterThan, 0),
                [new BulkAssignment("Title", new BulkConstant("t")), new BulkAssignment("Version", new BulkBinary('+', new BulkColumn("Version"), new BulkConstant(1L)))], [])
                { Returning = ["Id", "Version"] }),
            "bulk-soft-delete-returning" => Bulk(renderer, new BulkCommand(Full, new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, false),
                [new BulkAssignment("IsDeleted", new BulkConstant(true)), new BulkAssignment("DeletedAt", new BulkConstant(DateTime.UnixEpoch))], [])
                { Returning = ["Id"] }),
            "bulk-hard-delete-returning" => Bulk(renderer, new BulkCommand(Lite, new SpoStringMatchPredicate("Title", SpoStringMatchKind.StartsWith, "a"), null, [])
                { Returning = ["Id"] }),
            "bulk-tenant-update" => Bulk(renderer, new BulkCommand(Tenanted, TenantScope.Where(Tenanted, new SpoNullCheckPredicate("Title", false)),
                [new BulkAssignment("Title", new BulkConstant("t"))], [])),
            "bulk-tenant-delete-with-links" => Bulk(renderer, TenantBulkDelete()),
            // P1.F16.5: an equality and a membership on a searchable field are the keyed hash column against binary parameters.
            "searchable-query" => renderer.Select(TenantScope.Query(new SpoQuery(Frelis.SPO.Core.ObjectSpace.RowScope.View(Contact),
                new SpoComparisonPredicate("Email__h", SpoComparisonOperator.Equal, SearchHashConstant), [new SpoOrdering("Id", false)], null, 10))).Text,
            "searchable-query-list" => renderer.Select(TenantScope.Query(new SpoQuery(Frelis.SPO.Core.ObjectSpace.RowScope.View(Contact),
                new SpoOrPredicate(new SpoComparisonPredicate("Email__h", SpoComparisonOperator.Equal, SearchHashConstant),
                    new SpoComparisonPredicate("Email__h", SpoComparisonOperator.Equal, SearchHashConstant.Reverse().ToArray())), [new SpoOrdering("Id", false)], null, null))).Text,
            // P1.F16.3b: the compare-and-swap of a key rotation: the row by its key and the column by the bytes that were read, nothing else written.
            "key-rotation-cas" => Bulk(renderer, new BulkCommand(Contact, TenantScope.Where(Contact, new SpoAndPredicate(
                new SpoComparisonPredicate("Id", SpoComparisonOperator.Equal, new Guid("0199a000-0000-7000-8000-0000000000d1")),
                new SpoComparisonPredicate("Email", SpoComparisonOperator.Equal, SearchHashConstant)), filtered: false),
                [new BulkAssignment("Email", new BulkConstant(SearchHashConstant))], [])),
            "bulk-company-update" => Bulk(renderer, new BulkCommand(Owned, CompanyScope.Where(Owned, new SpoComparisonPredicate("Amount", SpoComparisonOperator.LessThan, 5)),
                [new BulkAssignment("Amount", new BulkBinary('-', new BulkColumn("Amount"), new BulkConstant(1)))], [])),
            "company-delete" => renderer.Delete(OwnedKeyed, OwnedKey(7), null).Text,
            "company-insert" => renderer.Insert(Owned,
                [.. CompanyScope.Stamp(Frelis.SPO.Core.ObjectSpace.RowScope.View(Owned), [7, "t", 1], CompanyTwo).Select(v => v!)]).Text,
            "company-link-insert" => renderer.Insert(OwnedLink, [.. CompanyScope.Stamp(OwnedLink, [1, 2], CompanyTwo).Select(v => v!)]).Text,
            "company-link-delete" => renderer.Delete(CompanyScope.KeyedTable(OwnedLink),
                [.. CompanyScope.Key(OwnedLink, new Frelis.SPO.Abstractions.Entities.SpoKeyValue(1, 2), CompanyTwo).Values.Select((v, i) => (OwnedLink.Columns[i], v))], null).Text,
            "company-link-read" => renderer.Select(CompanyScope.Query(new SpoQuery(OwnedLink,
                new SpoKeyInPredicate(["Ledger"], [[1], [2]]), [], null, null, ["Ledger", "Tag", "CompanyId"]))).Text,
            // P1.F17.3a: subject-set discovery statements in tenant mode (own row, 1-hop, 3-hop, hierarchy probe, link, incoming reference).
            "subject-set-own" => renderer.Select(TenantScope.Unfiltered(new SpoQuery(Frelis.SPO.Core.ObjectSpace.RowScope.View(Contact),
                new SpoComparisonPredicate("Id", SpoComparisonOperator.Equal, SubjectKeyConstant), [], null, 1, ["Id", "Email"]))).Text,
            "subject-set-one-hop" => renderer.Select(TenantScope.Unfiltered(new SpoQuery(Frelis.SPO.Core.ObjectSpace.RowScope.View(SubjectInvoice),
                new SpoComparisonPredicate("Customer", SpoComparisonOperator.Equal, SubjectKeyConstant), [new SpoOrdering("Id", false)], null, null,
                ["Id", "CustomerName", "DeliveryNote"]))).Text,
            "subject-set-three-hop" => renderer.Select(TenantScope.Unfiltered(new SpoQuery(Frelis.SPO.Core.ObjectSpace.RowScope.View(SubjectLineNote),
                new SpoSubqueryPredicate("Line", SubjectInvoiceLine, "Id",
                    TenantScope.Where(SubjectInvoiceLine,
                        new SpoSubqueryPredicate("Invoice", SubjectInvoice, "Id",
                            TenantScope.Where(SubjectInvoice, new SpoComparisonPredicate("Customer", SpoComparisonOperator.Equal, SubjectKeyConstant), filtered: false)),
                        filtered: false)),
                [new SpoOrdering("Id", false)], null, null, ["Id", "Comment"]))).Text,
            "subject-set-hierarchy" => renderer.Select(TenantScope.Unfiltered(new SpoQuery(Frelis.SPO.Core.ObjectSpace.RowScope.View(SubjectPerson),
                new SpoComparisonPredicate("Id", SpoComparisonOperator.Equal, SubjectKeyConstant), [], null, 1, ["Id", "SpoType"]))).Text,
            "subject-set-link" => renderer.Select(TenantScope.Unfiltered(new SpoQuery(SubjectCustomerTag,
                new SpoComparisonPredicate("Customer", SpoComparisonOperator.Equal, SubjectKeyConstant),
                [new SpoOrdering("Customer", false), new SpoOrdering("Tag", false)], null, null, ["Customer", "Tag"]))).Text,
            "subject-set-references" => renderer.Select(TenantScope.Unfiltered(new SpoQuery(Frelis.SPO.Core.ObjectSpace.RowScope.View(SubjectApproval),
                new SpoComparisonPredicate("Approver", SpoComparisonOperator.Equal, SubjectKeyConstant), [new SpoOrdering("Id", false)], null, null, ["Id"]))).Text,
            _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
        };
    }

    private static string Bulk(SqlRenderer renderer, BulkCommand command) => string.Join(";\n", renderer.Bulk(command).Select(s => s.Text));

    private static BulkCommand TenantBulkDelete()
    {
        var where = TenantScope.Where(Tenanted, new SpoComparisonPredicate("Amount", SpoComparisonOperator.Equal, 3));
        var links = TenantScope.Where(TenantLink, new SpoSubqueryPredicate("Ledger", Tenanted, "Id", where), filtered: false)!;
        return new BulkCommand(Tenanted, where, null, [(TenantLink, links)]);
    }

    /// <summary>A table with declared collations (D-154, card P1.F18.20): Croatian, Croatian ignoring case, and the Unicode order.</summary>
    public static readonly SchemaTable CollatedTable = new("Word",
        [new("Id", SpoStorageType.Int32, false), new("Word", SpoStorageType.String, false) { Collation = "hr-HR", MaxLength = 100 },
            new("Code", SpoStorageType.String, false) { Collation = "hr-HR", CollationIgnoresCase = true, MaxLength = 100 },
            new("Title", SpoStorageType.String, true) { Collation = "unicode" }, new("Plain", SpoStorageType.String, true)],
        ["Id"]);

    /// <summary>The query cases over <see cref="CollatedTable"/>: equality (the column's case rule), an ordinal string match and the
    /// column's order.</summary>
    public static IReadOnlyList<string> CollatedColumnCaseNames { get; } = ["collated-query"];

    /// <summary>Renders one case of <see cref="CollatedColumnCaseNames"/>.</summary>
    public static string RenderCollatedColumn(SqlRenderer renderer, string name) => name switch
    {
        "collated-query" => renderer.Select(new SpoQuery(CollatedTable,
            new SpoAndPredicate(new SpoComparisonPredicate("Code", SpoComparisonOperator.Equal, "x"),
                new SpoStringMatchPredicate("Code", SpoStringMatchKind.StartsWith, "a")),
            [new SpoOrdering("Word", false), new SpoOrdering("Plain", true), new SpoOrdering("Id", false)], null, 10)).Text,
        _ => throw new ArgumentException("Unknown golden case.", nameof(name)),
    };

    private static SpoQuery Find(SpoPredicate predicate) => new(Full,
        new SpoAndPredicate(predicate, new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, false)),
        [new SpoOrdering("Id", false)], null, 1);

    /// <summary>The cases of an order by a culture (card P1.F18.12, D-154): only SQLite renders them; PostgreSQL and SQL Server refuse them.</summary>
    public static IReadOnlyList<string> CollationCaseNames { get; } = ["query-order-culture", "query-order-culture-translated"];

    /// <summary>Renders one case of <see cref="CollationCaseNames"/> for a model of <paramref name="provider"/>: a hand-built query in the
    /// Croatian collation, and a LINQ query with culture comparers translated against the model's collations.</summary>
    public static string RenderCollation(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string name)
    {
        if (name == "query-order-culture")
            return renderer.Select(new SpoQuery(Full, new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, false),
                [new SpoOrdering("Title", false) { Collation = "spo_hr_hr" }, new SpoOrdering("Amount", true),
                    new SpoOrdering("CreatedBy", true) { Collation = "spo_hr_hr_ci" }, new SpoOrdering("Id", false)], 20, 10)).Text;
        if (name != "query-order-culture-translated")
            throw new ArgumentException("Unknown golden case.", nameof(name));
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.SpoFilterModule>().Build(provider);
        var info = model.FindEntity(typeof(Frelis.SPO.Tests.Conformance.SfTask))!; // Safe: the module registers SfTask.
        var source = Array.Empty<Frelis.SPO.Tests.Conformance.SfTask>().AsQueryable().Where(x => x.Rank > 0)
            .OrderBy(x => x.Title, StringComparer.InvariantCultureIgnoreCase).ThenByDescending(x => x.Note, StringComparer.InvariantCulture);
        var translated = Frelis.SPO.Core.Query.QueryTranslator.Translate(source.Expression, info, findEntity: model.FindEntity, collations: model.OrderingCollations);
        return renderer.Select(translated.Query with { Take = 10 }).Text;
    }

    /// <summary>Compares the rendered case with its golden file, or rewrites the file when <c>SPO_UPDATE_GOLDEN=1</c>.</summary>
    /// <param name="renderer">The provider's renderer.</param>
    /// <param name="name">The case name.</param>
    /// <param name="testFile">The calling test file; its folder holds the committed files.</param>
    public static void Verify(SqlRenderer renderer, string name, [CallerFilePath] string testFile = "") =>
        VerifyText(name, Render(renderer, name), testFile: testFile);

    /// <summary>The restriction EXISTS query rendered for a 2-hop entity type during commit (D-94, card P1.F17.4b).</summary>
    public const string SubjectRestrictionExistsCase = "subject-restriction-exists";

    private sealed class GoldenRootKey : Frelis.SPO.Abstractions.ObjectSpace.ISpoTenantKeyProvider
    {
        private static readonly byte[] Root = new byte[32];
        public byte[]? GetRootKey(Guid tenantId) => Root;
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(Root);
    }

    /// <summary>Renders the commit-time EXISTS query for a 2-hop entity (<c>RestrOrderLine</c> -&gt; <c>RestrOrder</c> -&gt; <c>RestrPerson</c>).</summary>
    public static string RenderSubjectRestrictionExists(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder()
            .AddModule<Frelis.SPO.Tests.Conformance.SubjectRestrictionModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseTenantKeys(new GoldenRootKey())
            .Build(provider);
        var tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var company = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var ctx = Frelis.SPO.Abstractions.ObjectSpace.SpoExecutionContext.Create(c => { c.TenantId = tenant; c.CurrentCompanyId = company; });
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, ctx);
        var holder = model.FindEntity(typeof(Frelis.SPO.Tests.Conformance.RestrOrderLine))!;
        var personId = Frelis.SPO.Tests.Conformance.RestrPerson.SpoMetadata.Id.Value;
        var restricted = new Dictionary<Guid, IReadOnlyList<object>> { [personId] = [Guid.Empty] };
        var built = Frelis.SPO.Core.PersonalData.SubjectRestriction.BuildExistsQuery(model, scope, holder, [Guid.Empty], restricted)!;
        return renderer.Exists(built.Value.Query).Text;
    }

    /// <summary>The retention-erase UPDATE statement with version and cut-off in WHERE (D-94, card P1.F17.5).</summary>
    public const string RetentionEraseCase = "retention-erase";

    /// <summary>Renders the retention-erase statement for <c>RetCustomer.Email</c> (sets field + search hash NULL, bumps version, stamps ModifiedAt/ModifiedBy).</summary>
    public static string RenderRetentionErase(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder()
            .AddModule<Frelis.SPO.Tests.Conformance.RetentionModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseTenantKeys(new GoldenRootKey())
            .Build(provider);
        var tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var company = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var ctx = Frelis.SPO.Abstractions.ObjectSpace.SpoExecutionContext.Create(c => { c.TenantId = tenant; c.CurrentCompanyId = company; });
        var scope = Frelis.SPO.Core.ObjectSpace.RowScope.For(model, ctx);
        var info = model.FindEntity(typeof(Frelis.SPO.Tests.Conformance.RetCustomer))!;
        var emailCol = info.Protected.First(c => c.Property.ClrName == nameof(Frelis.SPO.Tests.Conformance.RetCustomer.Email));
        var fromCol = Frelis.SPO.Core.PersonalData.RetentionSearch.ResolveRetentionFromColumn(model, info, emailCol.Protection.RetentionFrom)!;
        var cutoff = Frelis.SPO.Core.PersonalData.RetentionCutoff.ToParameterValue(new DateOnly(2024, 6, 1), Frelis.SPO.Abstractions.Schema.SpoStorageType.DateOnly);
        var cmd = Frelis.SPO.Core.PersonalData.RetentionEraser.BuildEraseCommand(
            scope, info, [emailCol], fromCol, Guid.Empty, company, 3L, cutoff,
            new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc), "system:sweep");
        return string.Join(";\n", renderer.Bulk(cmd).Select(static s => s.Text));
    }

    /// <summary>Compares <paramref name="actual"/> with the golden file <paramref name="name"/>, or rewrites the file when <c>SPO_UPDATE_GOLDEN=1</c>.</summary>
    /// <param name="name">The case name.</param>
    /// <param name="actual">The text the provider rendered; several statements are separated by a line break.</param>
    /// <param name="extension">The extension of the file: <c>.sql</c>, or <c>.cs.txt</c> for a scaffolded C# migration (P1.F9.4b), which must not compile into the tests.</param>
    /// <param name="testFile">The calling test file; its folder holds the committed files.</param>
    public static void VerifyText(string name, string actual, string extension = ".sql", [CallerFilePath] string testFile = "")
    {
        if (Environment.GetEnvironmentVariable("SPO_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(testFile)!, name + extension), actual + "\n", new UTF8Encoding(false));
            return;
        }

        var path = Path.Combine(AppContext.BaseDirectory, "Golden", name + extension);
        Assert.True(File.Exists(path), $"Golden file {name}{extension} is missing; run the tests once with SPO_UPDATE_GOLDEN=1 to create it.");
        var expected = Normalize(File.ReadAllText(path));
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            Assert.Fail($"Golden SQL '{name}' changed (set SPO_UPDATE_GOLDEN=1 locally to accept):\n{Diff(expected, actual)}");
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');

    /// <summary>A unified-style line diff (whole statement as context); lines are those of the SQL split at <c>, </c> and keywords' line breaks.</summary>
    internal static string Diff(string expected, string actual)
    {
        var a = Wrap(expected);
        var b = Wrap(actual);
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        var text = new StringBuilder("--- golden\n+++ actual\n");
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y]) { text.Append("  ").Append(a[x]).Append('\n'); x++; y++; }
            else if (y < b.Length && (x == a.Length || lcs[x, y + 1] >= lcs[x + 1, y])) text.Append("+ ").Append(b[y++]).Append('\n');
            else text.Append("- ").Append(a[x++]).Append('\n');
        }
        return text.ToString();
    }

    // The statements are one line; break them after each comma and before keywords so a diff points at the changed part.
    private static string[] Wrap(string sql) =>
        sql.Replace(", ", ",\n").Replace(" FROM ", "\nFROM ").Replace(" WHERE ", "\nWHERE ").Replace(" SET ", "\nSET ")
            .Replace(" VALUES ", "\nVALUES ").Replace(" AND ", "\nAND ").Split('\n');
}
