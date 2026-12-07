using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Golden;

/// <summary>Compares the SQL the SQLite dialect renders for fixed cases with the committed files in this folder (D-105).</summary>
/// <remarks>
/// The files record the renderer for fixed inputs shaped like the ones the ObjectSpace passes; P1.F2.7 will feed them from change bits.
/// Regenerate deliberately with <c>SPO_UPDATE_GOLDEN=1</c> on a developer machine; CI never sets it.
/// </remarks>
public sealed class SqliteGoldenSqlTests
{
    private static readonly SqlRenderer Renderer = new(SqliteDialect.Instance, (_, value, _) => value ?? DBNull.Value);

    public static TheoryData<string> Cases => [.. GoldenSql.CaseNames];

    [Theory]
    [MemberData(nameof(Cases))]
    public void RenderedSqlMatchesTheGoldenFile(string name) => GoldenSql.Verify(Renderer, name);

    public static TheoryData<string> FilterCases => [.. GoldenSql.FilterCaseNames];

    /// <summary>A <c>SpoFilter</c> rendered through the query model (card P1.F10.6a): each operator, combinator and context value.</summary>
    [Theory]
    [MemberData(nameof(FilterCases))]
    public void RenderedFilterMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderFilter(Renderer, SqliteDialect.Instance, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    // The type condition's literals pass through the value converter, so the read shapes take the provider's real one.
    private static readonly SqlRenderer StoringRenderer = new(SqliteDialect.Instance, Frelis.SPO.Provider.SQLite.Data.SqliteValueConverter.ToStored);

    public static TheoryData<string> HierarchyReadCases => [.. GoldenSql.HierarchyReadCaseNames];

    /// <summary>The reads of a parent-table hierarchy (card P1.F2b.5): the root table, with the type condition for a derived class.</summary>
    [Theory]
    [MemberData(nameof(HierarchyReadCases))]
    public void RenderedHierarchyReadMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyRead(StoringRenderer, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    public static TheoryData<string> HierarchySeamCases => [.. GoldenSql.HierarchySeamCaseNames];

    /// <summary>The query filters over a hierarchy (card P1.F2b.10): the class's and its ancestors' filters, each descendant's behind its type.</summary>
    [Theory]
    [MemberData(nameof(HierarchySeamCases))]
    public void RenderedHierarchySeamMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchySeam(StoringRenderer, SqliteDialect.Instance, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    public static TheoryData<string> HierarchyKeyedWriteCases => [.. GoldenSql.HierarchyKeyedWriteCaseNames];

    /// <summary>The keyed writes of a hierarchy with filters (card P1.F2b.13): the first statement carries the filters, the later ones the scope.</summary>
    [Theory]
    [MemberData(nameof(HierarchyKeyedWriteCases))]
    public void RenderedHierarchyKeyedWriteMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyKeyedWrite(StoringRenderer, SqliteDialect.Instance, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    public static TheoryData<string> HierarchyNumberCases => [.. GoldenSql.HierarchyNumberCaseNames];

    /// <summary>The counter statement of a number on a class of a hierarchy (card P1.F2b.8b): the MAX reads the table that stores the number.</summary>
    [Theory]
    [MemberData(nameof(HierarchyNumberCases))]
    public void RenderedHierarchyNumberMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyNumber(StoringRenderer, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    public static TheoryData<string> HierarchyBulkCases => [.. GoldenSql.HierarchyBulkCaseNames];

    /// <summary>The bulk statements on classes of a hierarchy (card P1.F2b.10): the type condition, one statement per changed table, keys from the joined read.</summary>
    [Theory]
    [MemberData(nameof(HierarchyBulkCases))]
    public void RenderedHierarchyBulkMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyBulk(StoringRenderer, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    public static TheoryData<string> HierarchyJoinCases => [.. GoldenSql.HierarchyJoinCaseNames];

    /// <summary>The reads of a hierarchy with own tables (card P1.F2b.6): the joins a statement needs, and only those.</summary>
    [Theory]
    [MemberData(nameof(HierarchyJoinCases))]
    public void RenderedHierarchyJoinMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyJoin(StoringRenderer, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    public static TheoryData<string> HierarchyTypeFilterCases => [.. GoldenSql.HierarchyTypeFilterCaseNames];

    /// <summary>The type filters over a hierarchy (card P1.F2b.7): OfType and is as the type condition, all types as none, no type as false.</summary>
    [Theory]
    [MemberData(nameof(HierarchyTypeFilterCases))]
    public void RenderedHierarchyTypeFilterMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyTypeFilter(StoringRenderer, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    public static TheoryData<string> HierarchyWriteCases => [.. GoldenSql.HierarchyWriteCaseNames];

    /// <summary>The writes of a hierarchy object across its tables (card P1.F2b.4): insert, updates, hard and soft delete, in the order the save sends them.</summary>
    [Theory]
    [MemberData(nameof(HierarchyWriteCases))]
    public void RenderedHierarchyWriteMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyWrite(Renderer, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    public static TheoryData<string> FieldCases => [.. GoldenSql.FieldCaseNames];

    /// <summary>Field access (card P1.F10.9): a column not granted for read is selected as NULL in its place.</summary>
    [Theory]
    [MemberData(nameof(FieldCases))]
    public void RenderedFieldAccessMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderField(Renderer, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    public static TheoryData<string> DelayedCases => [.. GoldenSql.DelayedCaseNames];

    /// <summary>Delayed properties (card P1.F5e.1): a delayed column is selected as NULL in its place in a read of whole rows, and named in a projection and in its load.</summary>
    [Theory]
    [MemberData(nameof(DelayedCases))]
    public void RenderedDelayedMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderDelayed(Renderer, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    public static TheoryData<string> GlobalCases => [.. GoldenSql.GlobalCaseNames];

    /// <summary>The named global query filters (card P1.F10.7b): one WHERE with the tenant, the companies, soft delete, the global filter and the seam.</summary>
    [Theory]
    [MemberData(nameof(GlobalCases))]
    public void RenderedGlobalFilterMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderGlobal(Renderer, SqliteDialect.Instance, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    public static TheoryData<string> SeamCases => [.. GoldenSql.SeamCaseNames];

    /// <summary>The query-filter seam (card P1.F10.7): the filters of the data layer ANDed into queries and keyed statements.</summary>
    [Theory]
    [MemberData(nameof(SeamCases))]
    public void RenderedSeamMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderSeam(Renderer, SqliteDialect.Instance, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));

    /// <summary>A filter that answers null adds nothing (card P1.F10.7): the query is the one of a model without filters.</summary>
    [Fact]
    public void ANullQueryFilterRendersTheQueryOfAModelWithoutFilters() =>
        Assert.Equal(GoldenSql.RenderSeam(Renderer, SqliteDialect.Instance, new Frelis.SPO.Provider.SQLite.SqliteProvider(), "seam-query-plain"), GoldenSql.RenderSeam(Renderer, SqliteDialect.Instance, new Frelis.SPO.Provider.SQLite.SqliteProvider(), "seam-query-null"));

    /// <summary>The DDL of a created schema for reference columns (P1.F5c.1b): the tables, then one CREATE INDEX per reference.</summary>
    [Fact]
    public void TheReferenceSchemaMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.ReferenceSchemaCase, string.Join(";\n", GoldenSql.ReferenceTables.SelectMany(table =>
            new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    /// <summary>The DDL of the counter table of sequential numbers and of a numbered table with its unique index (P1.F8.2b).</summary>
    [Fact]
    public void TheSequenceSchemaMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.SequenceSchemaCase, string.Join(";\n", GoldenSql.SequenceTables.SelectMany(table =>
            new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    /// <summary>The DDL of the key table of protected fields and of its unique index (P1.F16.3a).</summary>
    [Fact]
    public void TheKeySchemaMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.KeySchemaCase, string.Join(";\n", GoldenSql.KeyTables.SelectMany(table =>
            new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    /// <summary>The DDL of a table with a searchable protected column: the hidden hash column and the unique index on it (card P1.F16.5).</summary>
    [Fact]
    public void TheSearchableSchemaMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.SearchableSchemaCase, string.Join(";\n", GoldenSql.SearchableTables.SelectMany(table =>
            new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    /// <summary>The DDL of the run-record table of update scripts and seeders (D-187, card P1.F9.7b).</summary>
    [Fact]
    public void TheUpdateScriptSchemaMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.UpdateScriptSchemaCase, string.Join(";\n", GoldenSql.UpdateScriptTables.SelectMany(table =>
            new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    /// <summary>The DDL of <c>spo_retention_policy</c> and <c>spo_subject_state</c> (D-94, card P1.F17.2).</summary>
    [Fact]
    public void ThePersonalDataSchemaMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.PersonalDataSchemaCase, string.Join(";\n", GoldenSql.PersonalDataTables.SelectMany(table =>
            new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    /// <summary>The statement of a migration that deletes the counters of one sequential property (P1.F8.3b); the application prefix is part of the table name.</summary>
    [Fact]
    public void TheSequenceResetMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.SequenceResetCase, string.Join(";\n",
            new Frelis.SPO.Provider.SQLite.Migrations.SqliteMigrationRenderer("app_").Render(GoldenSql.SequenceReset())));

    /// <summary>The DDL of the link table of a many-to-many association (P1.F5c.6): the table, then its index.</summary>
    [Fact]
    public void TheLinkSchemaMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.LinkSchemaCase, string.Join(";\n", GoldenSql.LinkTables.SelectMany(table =>
            new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    /// <summary>The DDL of a model in tenant mode and without it (card P1.F10.3a): every table, then its indexes, in model order.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTenantSchemaMatchesTheGoldenFile(bool tenantMode) =>
        GoldenSql.VerifyText(tenantMode ? GoldenSql.TenantSchemaCase : GoldenSql.TenantSchemaOffCase, string.Join(";\n",
            GoldenSql.TenantSchemaTables(new Frelis.SPO.Provider.SQLite.SqliteProvider(), tenantMode).SelectMany(table =>
                new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    /// <summary>The DDL of a model in company mode with and without tenant mode (card P1.F10.5a-1): every table, then its indexes, in model order.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCompanySchemaMatchesTheGoldenFile(bool tenantMode) =>
        GoldenSql.VerifyText(tenantMode ? GoldenSql.CompanySchemaCase : GoldenSql.CompanySchemaNoTenantCase, string.Join(";\n",
            GoldenSql.CompanySchemaTables(new Frelis.SPO.Provider.SQLite.SqliteProvider(), tenantMode).SelectMany(table =>
                new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    /// <summary>The DDL of a hierarchy (card P1.F2b.2, D-84): the mixed chain, without and with tenant mode (card P1.F2b.10).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheHierarchySchemaMatchesTheGoldenFile(bool tenantMode) =>
        GoldenSql.VerifyText(tenantMode ? GoldenSql.HierarchySchemaTenantCase : GoldenSql.HierarchySchemaCase, string.Join(";\n",
            GoldenSql.HierarchySchemaTables(new Frelis.SPO.Provider.SQLite.SqliteProvider(), tenantMode).SelectMany(table =>
                new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    /// <summary>The DDL of complex value types under each naming convention (card P1.F2b.11, D-131).</summary>
    [Theory]
    [InlineData(Frelis.SPO.Abstractions.Schema.SpoNamingConvention.None)]
    [InlineData(Frelis.SPO.Abstractions.Schema.SpoNamingConvention.SnakeCase)]
    [InlineData(Frelis.SPO.Abstractions.Schema.SpoNamingConvention.LowerCase)]
    public void TheValueTypeSchemaMatchesTheGoldenFile(Frelis.SPO.Abstractions.Schema.SpoNamingConvention convention) =>
        GoldenSql.VerifyText(GoldenSql.ValueTypeSchemaCase(convention), string.Join(";\n",
            GoldenSql.ValueTypeSchemaTables(new Frelis.SPO.Provider.SQLite.SqliteProvider(), convention).SelectMany(table =>
                new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    /// <summary>The savepoint statements of a transaction block (D-86): generated names, never input.</summary>
    [Fact]
    public void TheSavepointStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.SavepointCase, GoldenSql.Savepoints(SqliteDialect.Instance));

    /// <summary>The locked reads of GetForUpdate and the lock-wait statements (D-86, card P1.F7.3).</summary>
    [Fact]
    public void TheRowLockStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.RowLockCase, GoldenSql.RowLocks(Renderer, SqliteDialect.Instance));

    /// <summary>The commit-time EXISTS query for a restricted data subject 2 hops away (D-94, card P1.F17.4b).</summary>
    [Fact]
    public void TheSubjectRestrictionExistsMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.SubjectRestrictionExistsCase, GoldenSql.RenderSubjectRestrictionExists(Renderer, new Frelis.SPO.Provider.SQLite.SqliteProvider()));

    /// <summary>The retention-erase UPDATE statement with version and cut-off in WHERE (D-94, card P1.F17.5).</summary>
    [Fact]
    public void TheRetentionEraseMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.RetentionEraseCase, GoldenSql.RenderRetentionErase(Renderer, new Frelis.SPO.Provider.SQLite.SqliteProvider()));
}
