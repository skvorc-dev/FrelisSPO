using System.Data;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// SQL Server key-list and company-list rendering (P1.F12.4, P1.F12.11): qualified columns, composite predicates without row values,
/// byte-length checks for text, splitting batches below SQL Server's 2 100-parameter limit, and server execution.
/// </summary>
public sealed class SqlServerKeyListTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    private static readonly SqlServerDialect Dialect = new("dbo");

    [Fact]
    public void DialectRendersQualifiedColumnsAndAliasedTables()
    {
        Assert.Equal("[o].[Id]", Dialect.QualifiedColumn("o", "Id"));
        Assert.Equal("[dbo].[Orders] AS [o]", Dialect.AliasedTable("Orders", "o"));
        Assert.ThrowsAny<ArgumentException>(() => Dialect.QualifiedColumn("o]; --", "Id"));
        Assert.ThrowsAny<ArgumentException>(() => Dialect.AliasedTable("Orders", "o o"));
    }

    [Fact]
    public void DialectRendersKeyListsForSingleCompositeAndTextColumns()
    {
        var intColumn = new SchemaColumn("A", SpoStorageType.Int32, false);
        var textColumn = new SchemaColumn("B", SpoStorageType.String, false);
        var tenantColumn = new SchemaColumn("TenantId", SpoStorageType.Guid, false);

        Assert.Equal("[A] IN (@p0, @p1)", Dialect.KeyInList(["[A]"], [["@p0"], ["@p1"]], [intColumn]));
        Assert.Equal("([B] = @p0 AND DATALENGTH([B]) = DATALENGTH(@p0)) OR ([B] = @p1 AND DATALENGTH([B]) = DATALENGTH(@p1))",
            Dialect.KeyInList(["[B]"], [["@p0"], ["@p1"]], [textColumn]));
        Assert.Equal("([TenantId] = @p0 AND [B] = @p1 AND DATALENGTH([B]) = DATALENGTH(@p1)) OR ([TenantId] = @p2 AND [B] = @p3 AND DATALENGTH([B]) = DATALENGTH(@p3))",
            Dialect.KeyInList(["[TenantId]", "[B]"], [["@p0", "@p1"], ["@p2", "@p3"]], [tenantColumn, textColumn]));
    }

    [Fact]
    public void CompanyListScopeRendersEmptySingleAndMultipleCompaniesAsData()
    {
        var tenant = new Guid("0199a000-0000-7000-8000-0000000000aa");
        var companyA = new Guid("0199a000-0000-7000-8000-0000000000ca");
        var companyB = new Guid("0199a000-0000-7000-8000-0000000000cb");
        var table = new SchemaTable("Ledger",
        [
            new("TenantId", SpoStorageType.Guid, false),
            new("CompanyId", SpoStorageType.Guid, false),
            new("Id", SpoStorageType.Int32, false),
            new("Title", SpoStorageType.String, false),
        ], ["TenantId", "Id"])
        {
            TenantColumn = "TenantId",
            CompanyColumn = "CompanyId",
            CompanyMode = true,
            UniqueKeys = [["TenantId", "CompanyId", "Id"]],
        };

        var renderer = new SqlRenderer(Dialect, (column, value, tableName) => SqlServerValueConverter.ToStored(column, value, tableName));
        SqlStatement Render(IReadOnlyList<Guid> companies, string? titleFilter = null)
        {
            var scoped = RowScope.ForCompanies(tenant, companies, companies.Count > 0 ? companies[0] : null).Query(new SpoQuery(
                RowScope.View(table),
                titleFilter is null ? null : new SpoComparisonPredicate("Title", SpoComparisonOperator.Equal, titleFilter),
                [new SpoOrdering("Id", false)], null, null, ["Id"]));
            return renderer.Select(scoped);
        }

        Assert.Equal("SELECT [Id] FROM [dbo].[Ledger] WHERE [TenantId] = @p0 AND (1 = 0) ORDER BY [Id] ASC", Render([]).Text);
        Assert.Equal("SELECT [Id] FROM [dbo].[Ledger] WHERE [TenantId] = @p0 AND ([CompanyId] IN (@p1)) ORDER BY [Id] ASC", Render([companyA]).Text);

        var multi = Render([companyA, companyB], "x'; DROP TABLE [Ledger]; --");
        Assert.Equal("SELECT [Id] FROM [dbo].[Ledger] WHERE [TenantId] = @p0 AND ([CompanyId] IN (@p1, @p2)) AND (([Title] IS NOT NULL AND [Title] = @p3 AND DATALENGTH([Title]) = DATALENGTH(@p3))) ORDER BY [Id] ASC",
            multi.Text);
        Assert.DoesNotContain("DROP TABLE", multi.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("x'; DROP TABLE [Ledger]; --", multi.Parameters);
    }

    [Fact]
    public void LargeKeyListWithTenantAndActiveCompaniesSplitsBelowSqlServerParameterLimit()
    {
        var tenant = new Guid("0199a000-0000-7000-8000-0000000000aa");
        var companies = Enumerable.Range(0, 5).Select(i => new Guid($"0199a000-0000-7000-8000-0000000000c{i}")).ToArray();
        var table = new SchemaTable("Items",
        [
            new("TenantId", SpoStorageType.Guid, false),
            new("CompanyId", SpoStorageType.Guid, false),
            new("Id", SpoStorageType.Int32, false),
            new("Code", SpoStorageType.String, false),
        ], ["TenantId", "Id"])
        {
            TenantColumn = "TenantId",
            CompanyColumn = "CompanyId",
            CompanyMode = true,
            UniqueKeys = [["TenantId", "CompanyId", "Id"]],
        };

        var provider = new SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1");
        Assert.True(provider.MaxParameters <= 2100);
        var renderer = provider.Renderer;
        var scope = RowScope.ForCompanies(tenant, companies, companies[0]);

        // Single-column keys exceeding ParameterLimit (2098): every batch fits with tenant + 5 company parameters.
        var singleKeys = Enumerable.Range(1, 2_500).Select(i => (IReadOnlyList<object>)[i]).ToArray();
        var singleQuery = scope.Query(new SpoQuery(RowScope.View(table), new SpoKeyInPredicate(["Id"], singleKeys), [], null, null, ["Id"]));
        var singleBatches = renderer.SelectBatches(singleQuery);
        Assert.Equal(2, singleBatches.Count);
        Assert.All(singleBatches, b => Assert.True(b.Parameters.Count <= provider.MaxParameters, $"Got {b.Parameters.Count} parameters"));

        // Composite keys (2 columns per row) with 1 200 rows (> 2 400 parameters total): split below ParameterLimit cleanly.
        var compositeKeys = Enumerable.Range(1, 1_200).Select(i => (IReadOnlyList<object>)[i, "k-" + i]).ToArray();
        var compositeQuery = scope.Query(new SpoQuery(RowScope.View(table), new SpoKeyInPredicate(["Id", "Code"], compositeKeys), [], null, null, ["Id"]));
        var compositeBatches = renderer.SelectBatches(compositeQuery);
        Assert.Equal(2, compositeBatches.Count);
        Assert.All(compositeBatches, b => Assert.True(b.Parameters.Count <= provider.MaxParameters, $"Got {b.Parameters.Count} parameters"));
    }

    [ConformanceFact]
    public void CompositeTenantAndHostileKeysAreMatchedAsDataOnARealServer()
    {
        using var db = fixture.CreateDatabase();
        var table = $"[{db.Schema}].[ScopedItems]";
        db.Execute($"CREATE TABLE {table} ([TenantId] uniqueidentifier NOT NULL, [Code] nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL, [Total] int NOT NULL)");

        var tenantA = SqlServerGuids.ToStored(new Guid("0199a000-0000-7000-8000-0000000000a1"));
        var tenantB = SqlServerGuids.ToStored(new Guid("0199a000-0000-7000-8000-0000000000b2"));
        var tenantColumn = new SchemaColumn("TenantId", SpoStorageType.Guid, false);
        var codeColumn = new SchemaColumn("Code", SpoStorageType.String, false);

        using (var connection = new SqlConnection(db.ConnectionString))
        {
            connection.Open();
            using var insert = connection.CreateCommand();
            insert.CommandText = $"INSERT INTO {table} ([TenantId], [Code], [Total]) VALUES " +
                "(@ta, N'x', 10), (@ta, N'x ', 20), (@tb, N'x', 30), (@ta, N'it''s', 40), (@tb, N'; DROP TABLE [ScopedItems]; --', 50)";
            insert.Parameters.AddWithValue("@ta", tenantA);
            insert.Parameters.AddWithValue("@tb", tenantB);
            insert.ExecuteNonQuery();

            var dialect = new SqlServerDialect(db.Schema);
            var where = dialect.KeyInList(
                [dialect.QualifiedColumn("i", "TenantId"), dialect.QualifiedColumn("i", "Code")],
                [["@p0", "@p1"], ["@p2", "@p3"], ["@p4", "@p5"], ["@p6", "@p7"]],
                [tenantColumn, codeColumn]);

            using var select = connection.CreateCommand();
            select.CommandText = $"SELECT {dialect.QualifiedColumn("i", "Total")} FROM {dialect.AliasedTable("ScopedItems", "i")} WHERE {where} ORDER BY 1";
            object[] values =
            [
                tenantA, "it's",
                tenantB, "; DROP TABLE [ScopedItems]; --",
                tenantA, "x ", // must NOT match "x" (10)
                tenantB, "x' OR '1'='1",
            ];
            for (var i = 0; i < values.Length; i++)
            {
                select.Parameters.Add(values[i] is string s
                    ? new SqlParameter("@p" + i, SqlDbType.NVarChar, -1) { Value = s }
                    : new SqlParameter("@p" + i, SqlDbType.UniqueIdentifier) { Value = values[i] });
            }

            var totals = new List<int>();
            using (var reader = select.ExecuteReader())
                while (reader.Read())
                    totals.Add(reader.GetInt32(0));

            Assert.Equal([20, 40, 50], totals);
        }
        Assert.Equal(5, Convert.ToInt32(db.Scalar($"SELECT COUNT(*) FROM {table}"), System.Globalization.CultureInfo.InvariantCulture));
    }
}
