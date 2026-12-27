using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Migrations;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.SqlServer;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>The audit guard triggers of SQL Server as text, and the error they throw (D-92, card P1.F12.13); no server needed.</summary>
public sealed class SqlServerAuditGuardGoldenTests
{
    private static readonly SqlServerDialect Dialect = new("dbo");

    [Fact]
    public void TheTriggersOfTheSealedTableAndOfAnAppendOnlyTable()
    {
        var formats = new SpoStorageFormats();
        var statements = new[]
        {
            AuditTables.AuditTable(null, formats, SqlServerProviderLimit, tenantMode: true, companyMode: true),
            AuditTables.SealTable("app_", formats, SqlServerProviderLimit, tenantMode: false),
        }.SelectMany(table => SqlServerAuditGuard.CreateStatements(Dialect, table));

        GoldenSql.VerifyText("audit-guard", string.Join("\n", statements));
    }

    private const int SqlServerProviderLimit = Frelis.SPO.Provider.SqlServer.SqlServerProvider.IdentifierLimit;

    [Fact]
    public void GuardCatalogLookupReturnsTheRequestedTableName()
    {
        var sql = SqlServerAuditGuard.CatalogSql(Dialect);
        Assert.StartsWith("SELECT names.[value], m.definition", sql, StringComparison.Ordinal);
        Assert.Contains("t.name = names.[value]", sql, StringComparison.Ordinal);
        Assert.Contains("g.name = N'trg_' + names.[value] + N'_guard'", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void GuardDefinitionComparisonNormalizesBothSources()
    {
        Assert.True(SqlServerAuditGuard.SameDefinition("CREATE TRIGGER test\nAS BEGIN END", "CREATE TRIGGER test\r\nAS BEGIN END"));
        Assert.False(SqlServerAuditGuard.SameDefinition("CREATE TRIGGER test\nAS BEGIN END", "CREATE TRIGGER another\r\nAS BEGIN END"));
    }

    [Fact]
    public void OnlyAuditTablesGetAGuard()
    {
        var other = new SchemaTable("custom_spo_audit", [new SchemaColumn("Id", SpoStorageType.Int32, false)], ["Id"]);

        Assert.Empty(SqlServerAuditGuard.CreateStatements(Dialect, other));
    }

    [Fact]
    public void AMigrationThatCreatesAnAuditTableCreatesItsGuardAfterIt()
    {
        var renderer = new SqlServerMigrationRenderer(Dialect, "app_");

        var registration = AuditTables.Migration(new SpoStorageFormats(), SqlServerProviderLimit, tenantMode: false, companyMode: false);
        var operation = Assert.Single(registration.Migration.GetOperations(), op => op.Kind == SpoMigrationOperationKind.CreateTable && op.Table == AuditTables.SealName);
        var statements = renderer.Render(operation);

        Assert.Equal(2, statements.Count);
        Assert.StartsWith("CREATE TABLE [dbo].[app_spo_audit_seal]", statements[0], StringComparison.Ordinal);
        Assert.StartsWith("EXEC(N'CREATE TRIGGER [dbo].[trg_app_spo_audit_seal_guard] ON [dbo].[app_spo_audit_seal] AFTER UPDATE, DELETE", statements[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(229)]
    [InlineData(262)]
    [InlineData(3701)]
    public void GuardRepairPermissionErrorPreservesTheDatabaseException(int errorNumber)
    {
        var denied = SqlServerTestErrors.Create(errorNumber);
        var mismatch = Assert.IsType<SpoSchemaMismatchException>(SqlServerAuditGuard.MapRepairPermissionError("spo_audit", denied));
        Assert.Equal(SpoSchemaMismatchKind.AuditGuardMissing, mismatch.Kind);
        Assert.Equal("spo_audit", mismatch.Table);
        Assert.Same(denied, mismatch.InnerException);
        Assert.Null(SqlServerAuditGuard.MapRepairPermissionError("spo_audit", SqlServerTestErrors.Create(102)));
    }

    [Fact]
    public void TheErrorOfTheTriggerIsATypedErrorWithoutTheDriversText()
    {
        var inner = new InvalidOperationException("secret-driver-text");

        var mapped = Assert.IsType<SpoObjectSpaceException>(SqlServerErrorMap.MapAuditGuard(SqlServerAuditGuard.ErrorNumber, inner));

        Assert.Equal((SpoObjectSpaceException.AuditTableAppendOnly, "SPO1381"), (mapped.Code, mapped.Code));
        Assert.Same(inner, mapped.InnerException);
        Assert.Contains("SPO1381", mapped.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-driver-text", mapped.Message, StringComparison.Ordinal);
        Assert.Null(SqlServerErrorMap.MapAuditGuard(2627, inner));
        Assert.Null(SqlServerErrorMap.MapTransientError(SqlServerAuditGuard.ErrorNumber, inner));
    }
}
