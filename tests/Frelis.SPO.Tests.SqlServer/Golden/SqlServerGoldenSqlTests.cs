using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Golden;

/// <summary>Compares the SQL the SQL Server dialect renders for fixed cases with the committed files in this folder (D-105).</summary>
/// <remarks>
/// The same cases as the SQLite and PostgreSQL golden files. Rendering needs no server. Regenerate deliberately with
/// <c>SPO_UPDATE_GOLDEN=1</c> on a developer machine; CI never sets it.
/// </remarks>
public sealed class SqlServerGoldenSqlTests
{
    [Fact]
    public void APhysicalUnicodeKeyBindsWithoutConvertingTheColumnToUniqueidentifier()
    {
        var id = Guid.Parse("010ceabb-abcd-4123-a88a-0123456789ab");
        var column = new Frelis.SPO.Abstractions.Schema.SchemaColumn("Id", Frelis.SPO.Abstractions.Schema.SpoStorageType.Guid, false)
        {
            ExistingStorage = new(Frelis.SPO.Abstractions.Schema.ExistingColumnKind.FixedText, 36),
        };
        var stored = Frelis.SPO.Provider.SqlServer.Data.SqlServerValueConverter.ToStored(column, id, "ExistingSeek");
        var parameter = Frelis.SPO.Provider.SqlServer.Data.SqlServerParameters.FromValue("@p0",
            new Frelis.SPO.Provider.SqlServer.Data.SqlServerBound(column, stored, 0, Rendered: true));

        Assert.Equal(System.Data.SqlDbType.NChar, parameter.SqlDbType);
        Assert.Equal(36, parameter.Size);
        Assert.Equal(id.ToString("D"), parameter.Value);
        Assert.Equal("[Id] = @p0", new SqlServerDialect("dbo").KeyEquals("[Id]", "@p0", column));
    }

    private static readonly SqlRenderer Renderer = new(new SqlServerDialect("dbo"), (_, value, _) => value ?? DBNull.Value);

    public static TheoryData<string> Cases => [.. GoldenSql.CaseNames];

    [Theory]
    [MemberData(nameof(Cases))]
    public void RenderedSqlMatchesTheGoldenFile(string name) => GoldenSql.Verify(Renderer, name);

    public static TheoryData<string> FilterCases => [.. GoldenSql.FilterCaseNames];

    /// <summary>A <c>SpoFilter</c> rendered through the query model (card P1.F10.6a): each operator, combinator and context value.</summary>
    [Theory]
    [MemberData(nameof(FilterCases))]
    public void RenderedFilterMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderFilter(Renderer, new SqlServerDialect("dbo"), new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    // The provider's own renderer: its values reach the dialect bound to their column, exactly as in a running ObjectSpace.
    private static readonly SqlRenderer StoringRenderer = new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1").Renderer;

    public static TheoryData<string> HierarchyReadCases => [.. GoldenSql.HierarchyReadCaseNames];

    /// <summary>The reads of a parent-table hierarchy (card P1.F2b.5): the root table, with the type condition for a derived class.</summary>
    [Theory]
    [MemberData(nameof(HierarchyReadCases))]
    public void RenderedHierarchyReadMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyRead(StoringRenderer, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    public static TheoryData<string> HierarchySeamCases => [.. GoldenSql.HierarchySeamCaseNames];

    /// <summary>The query filters over a hierarchy (card P1.F2b.10): the class's and its ancestors' filters, each descendant's behind its type.</summary>
    [Theory]
    [MemberData(nameof(HierarchySeamCases))]
    public void RenderedHierarchySeamMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchySeam(StoringRenderer, new SqlServerDialect("dbo"), new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    public static TheoryData<string> HierarchyKeyedWriteCases => [.. GoldenSql.HierarchyKeyedWriteCaseNames];

    /// <summary>The keyed writes of a hierarchy with filters (card P1.F2b.13): the first statement carries the filters, the later ones the scope.</summary>
    [Theory]
    [MemberData(nameof(HierarchyKeyedWriteCases))]
    public void RenderedHierarchyKeyedWriteMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyKeyedWrite(StoringRenderer, new SqlServerDialect("dbo"), new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    public static TheoryData<string> HierarchyNumberCases => [.. GoldenSql.HierarchyNumberCaseNames];

    /// <summary>The counter statement of a number on a class of a hierarchy (card P1.F2b.8b): the MAX reads the table that stores the number.</summary>
    [Theory]
    [MemberData(nameof(HierarchyNumberCases))]
    public void RenderedHierarchyNumberMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyNumber(StoringRenderer, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    public static TheoryData<string> HierarchyBulkCases => [.. GoldenSql.HierarchyBulkCaseNames];

    /// <summary>The bulk statements on classes of a hierarchy (card P1.F2b.10): the type condition, one statement per changed table, keys from the joined read.</summary>
    [Theory]
    [MemberData(nameof(HierarchyBulkCases))]
    public void RenderedHierarchyBulkMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyBulk(StoringRenderer, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    public static TheoryData<string> HierarchyJoinCases => [.. GoldenSql.HierarchyJoinCaseNames];

    /// <summary>The reads of a hierarchy with own tables (card P1.F2b.6): the joins a statement needs, and only those.</summary>
    [Theory]
    [MemberData(nameof(HierarchyJoinCases))]
    public void RenderedHierarchyJoinMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyJoin(StoringRenderer, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    public static TheoryData<string> HierarchyTypeFilterCases => [.. GoldenSql.HierarchyTypeFilterCaseNames];

    /// <summary>The type filters over a hierarchy (card P1.F2b.7): OfType and is as the type condition, all types as none, no type as false.</summary>
    [Theory]
    [MemberData(nameof(HierarchyTypeFilterCases))]
    public void RenderedHierarchyTypeFilterMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyTypeFilter(StoringRenderer, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    public static TheoryData<string> HierarchyWriteCases => [.. GoldenSql.HierarchyWriteCaseNames];

    /// <summary>The writes of a hierarchy object across its tables (card P1.F2b.4): insert, updates, hard and soft delete, in the order the save sends them.</summary>
    [Theory]
    [MemberData(nameof(HierarchyWriteCases))]
    public void RenderedHierarchyWriteMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderHierarchyWrite(Renderer, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    public static TheoryData<string> FieldCases => [.. GoldenSql.FieldCaseNames];

    /// <summary>Field access (card P1.F10.9): a column not granted for read is selected as NULL in its place.</summary>
    [Theory]
    [MemberData(nameof(FieldCases))]
    public void RenderedFieldAccessMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderField(Renderer, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    public static TheoryData<string> DelayedCases => [.. GoldenSql.DelayedCaseNames];

    /// <summary>Delayed properties (card P1.F5e.1): a delayed column is selected as NULL in its place in a read of whole rows, and named in a projection and in its load.</summary>
    [Theory]
    [MemberData(nameof(DelayedCases))]
    public void RenderedDelayedMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderDelayed(Renderer, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    public static TheoryData<string> GlobalCases => [.. GoldenSql.GlobalCaseNames];

    /// <summary>The named global query filters (card P1.F10.7b): one WHERE with the tenant, the companies, soft delete, the global filter and the seam.</summary>
    [Theory]
    [MemberData(nameof(GlobalCases))]
    public void RenderedGlobalFilterMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderGlobal(Renderer, new SqlServerDialect("dbo"), new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    public static TheoryData<string> SeamCases => [.. GoldenSql.SeamCaseNames];

    /// <summary>The query-filter seam (card P1.F10.7): the filters of the data layer ANDed into queries and keyed statements.</summary>
    [Theory]
    [MemberData(nameof(SeamCases))]
    public void RenderedSeamMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderSeam(Renderer, new SqlServerDialect("dbo"), new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    /// <summary>A filter that answers null adds nothing (card P1.F10.7): the query is the one of a model without filters.</summary>
    [Fact]
    public void ANullQueryFilterRendersTheQueryOfAModelWithoutFilters() =>
        Assert.Equal(GoldenSql.RenderSeam(Renderer, new SqlServerDialect("dbo"), new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), "seam-query-plain"), GoldenSql.RenderSeam(Renderer, new SqlServerDialect("dbo"), new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), "seam-query-null"));

    /// <summary>
    /// The DDL of a created schema for reference columns (P1.F5c.1b), in the order the schema initializer runs it: every table with
    /// its indexes, then the foreign keys to tables created later.
    /// </summary>
    [Fact]
    public void TheReferenceSchemaMatchesTheGoldenFile()
    {
        var dialect = new SqlServerDialect("dbo");
        // The targets exist already, as in a model that lists them first.
        var created = new HashSet<string>(StringComparer.Ordinal) { "Customer", "Region", "Rank", "Ledger" };
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in GoldenSql.ReferenceTables)
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(GoldenSql.ReferenceSchemaCase, string.Join(";\n", statements.Concat(deferred)));
    }

    [Fact]
    public void TheTenantFileSchemaMatchesTheGoldenFile()
    {
        var provider = new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Initial Catalog=golden;Integrated Security=true");
        var dialect = provider.Dialect;
        var created = new HashSet<string>(dialect.NameComparer);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in FileSchemaGolden.TenantTables(provider))
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(FileSchemaGolden.TenantCase, string.Join(";\n", statements.Concat(deferred)));
    }

    /// <summary>The DDL of the counter table of sequential numbers and of a numbered table with its unique index (P1.F8.2b).</summary>
    [Fact]
    public void TheSequenceSchemaMatchesTheGoldenFile()
    {
        var dialect = new SqlServerDialect("dbo");
        var created = new HashSet<string>(StringComparer.Ordinal);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in GoldenSql.SequenceTables)
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(GoldenSql.SequenceSchemaCase, string.Join(";\n", statements.Concat(deferred)));
        // The key of the counter table is exactly as wide as a clustered key may be: 16 + 4 + 2 x 440 bytes.
        Frelis.SPO.Provider.SqlServer.Schema.SqlServerIndexSizes.Check(new Frelis.SPO.Abstractions.Schema.SchemaModel(GoldenSql.SequenceTables));
    }

    /// <summary>The DDL of the key table of protected fields and of its unique index (P1.F16.3a).</summary>
    [Fact]
    public void TheKeySchemaMatchesTheGoldenFile()
    {
        var dialect = new SqlServerDialect("dbo");
        var created = new HashSet<string>(StringComparer.Ordinal);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in GoldenSql.KeyTables)
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(GoldenSql.KeySchemaCase, string.Join(";\n", statements.Concat(deferred)));
    }

    /// <summary>The DDL of a table with a searchable protected column: the hidden hash column and the unique index on it (card P1.F16.5).</summary>
    [Fact]
    public void TheSearchableSchemaMatchesTheGoldenFile()
    {
        var dialect = new SqlServerDialect("dbo");
        var created = new HashSet<string>(StringComparer.Ordinal);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in GoldenSql.SearchableTables)
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(GoldenSql.SearchableSchemaCase, string.Join(";\n", statements.Concat(deferred)));
    }

    /// <summary>The DDL of the run-record table of update scripts and seeders (D-187, card P1.F9.7b).</summary>
    [Fact]
    public void TheUpdateScriptSchemaMatchesTheGoldenFile()
    {
        var dialect = new SqlServerDialect("dbo");
        var created = new HashSet<string>(StringComparer.Ordinal);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in GoldenSql.UpdateScriptTables)
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(GoldenSql.UpdateScriptSchemaCase, string.Join(";\n", statements.Concat(deferred)));
    }

    /// <summary>The DDL of <c>spo_retention_policy</c> and <c>spo_subject_state</c> (D-94, card P1.F17.2).</summary>
    [Fact]
    public void ThePersonalDataSchemaMatchesTheGoldenFile()
    {
        var dialect = new SqlServerDialect("dbo");
        var created = new HashSet<string>(StringComparer.Ordinal);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in GoldenSql.PersonalDataTables)
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(GoldenSql.PersonalDataSchemaCase, string.Join(";\n", statements.Concat(deferred)));
    }

    /// <summary>The statement of a migration that deletes the counters of one sequential property (P1.F8.3b); the application prefix is part of the table name.</summary>
    [Fact]
    public void TheSequenceResetMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.SequenceResetCase, string.Join(";\n",
            new Frelis.SPO.Provider.SqlServer.Migrations.SqlServerMigrationRenderer(new SqlServerDialect("dbo"), "app_").Render(GoldenSql.SequenceReset())));

    /// <summary>The DDL of the link table of a many-to-many association (P1.F5c.6); both end tables exist already.</summary>
    [Fact]
    public void TheLinkSchemaMatchesTheGoldenFile()
    {
        var dialect = new SqlServerDialect("dbo");
        var created = new HashSet<string>(StringComparer.Ordinal) { "Invoice", "Tag" };
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in GoldenSql.LinkTables)
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(GoldenSql.LinkSchemaCase, string.Join(";\n", statements.Concat(deferred)));
    }

    /// <summary>
    /// The DDL of a model in tenant mode and without it (card P1.F10.3a), in the order the schema initializer runs it: every table,
    /// then the foreign keys to tables created later. Building the model opens nothing.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTenantSchemaMatchesTheGoldenFile(bool tenantMode)
    {
        var dialect = new SqlServerDialect("dbo");
        var created = new HashSet<string>(StringComparer.Ordinal);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in GoldenSql.TenantSchemaTables(new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), tenantMode))
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(tenantMode ? GoldenSql.TenantSchemaCase : GoldenSql.TenantSchemaOffCase, string.Join(";\n", statements.Concat(deferred)));
    }

    /// <summary>The DDL of a model in company mode with and without tenant mode (card P1.F10.5a-1): tables in model order, then deferred statements.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCompanySchemaMatchesTheGoldenFile(bool tenantMode)
    {
        var dialect = new SqlServerDialect("dbo");
        var created = new HashSet<string>(StringComparer.Ordinal);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in GoldenSql.CompanySchemaTables(new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), tenantMode))
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(tenantMode ? GoldenSql.CompanySchemaCase : GoldenSql.CompanySchemaNoTenantCase, string.Join(";\n", statements.Concat(deferred)));
    }

    /// <summary>The DDL of a hierarchy (card P1.F2b.2, D-84): the mixed chain, and the parent-table classes in tenant mode.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheHierarchySchemaMatchesTheGoldenFile(bool tenantMode)
    {
        var dialect = new SqlServerDialect("dbo");
        var created = new HashSet<string>(StringComparer.Ordinal);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in GoldenSql.HierarchySchemaTables(new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), tenantMode))
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(tenantMode ? GoldenSql.HierarchySchemaTenantCase : GoldenSql.HierarchySchemaCase, string.Join(";\n", statements.Concat(deferred)));
    }

    /// <summary>The DDL of complex value types under each naming convention (card P1.F2b.11, D-131).</summary>
    [Theory]
    [InlineData(Frelis.SPO.Abstractions.Schema.SpoNamingConvention.None)]
    [InlineData(Frelis.SPO.Abstractions.Schema.SpoNamingConvention.SnakeCase)]
    [InlineData(Frelis.SPO.Abstractions.Schema.SpoNamingConvention.LowerCase)]
    public void TheValueTypeSchemaMatchesTheGoldenFile(Frelis.SPO.Abstractions.Schema.SpoNamingConvention convention)
    {
        var dialect = new SqlServerDialect("dbo");
        var created = new HashSet<string>(StringComparer.Ordinal);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in GoldenSql.ValueTypeSchemaTables(new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), convention))
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText(GoldenSql.ValueTypeSchemaCase(convention), string.Join(";\n", statements.Concat(deferred)));
    }

    /// <summary>The savepoint statements of a transaction block (D-86): generated names, never input.</summary>
    [Fact]
    public void TheSavepointStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.SavepointCase, GoldenSql.Savepoints(new SqlServerDialect("dbo")));

    /// <summary>The locked reads of GetForUpdate and the lock-wait statements (D-86, card P1.F7.3).</summary>
    [Fact]
    public void TheRowLockStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.RowLockCase, GoldenSql.RowLocks(Renderer, new SqlServerDialect("dbo")));

    /// <summary>The commit-time EXISTS query for a restricted data subject 2 hops away (D-94, card P1.F17.4b).</summary>
    [Fact]
    public void TheSubjectRestrictionExistsMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.SubjectRestrictionExistsCase, GoldenSql.RenderSubjectRestrictionExists(Renderer, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1")));

    /// <summary>The retention-erase UPDATE statement with version and cut-off in WHERE (D-94, card P1.F17.5).</summary>
    [Fact]
    public void TheRetentionEraseMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(GoldenSql.RetentionEraseCase, GoldenSql.RenderRetentionErase(Renderer, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1")));
}
