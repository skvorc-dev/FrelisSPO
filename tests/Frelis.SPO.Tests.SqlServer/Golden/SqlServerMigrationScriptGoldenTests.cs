using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Provider.SqlServer.Migrations;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Golden;

public sealed class SqlServerMigrationScriptGoldenTests
{
    [Fact]
    public void ADoubleClosingBracketStaysInsideASqlServerIdentifier()
    {
        const string operation = "SELECT [display]]$value] + $value";
        var sql = MigrationScriptParameters.Render(operation,
            new Dictionary<string, object?> { ["value"] = 2L }, new SqlServerDialect("app"), "SQL Server");

        Assert.Equal("SELECT [display]]$value] + 2", sql);
        Assert.Equal("SELECT [display]]$value] + @value", MigrationScriptParameters.ForServerCommand(operation, ["value"], postgreSql: false));
    }

    [Fact]
    public void TheScriptQuotesConfiguredValuesAndKeepsPlaceholderTextInCommentsAndLiterals()
    {
        var dialect = new SqlServerDialect("app");
        var sql = SqlServerMigrationRunner.ScriptSql(dialect);
        const string operation = "SELECT $value, '$value' /* $value */ -- $value";
        var command = MigrationScriptParameters.ForServerCommand(operation, ["value"], postgreSql: false);
        Assert.StartsWith("SELECT @value, '$value'", command, StringComparison.Ordinal);
        Assert.EndsWith("/* $value */ -- $value", command, StringComparison.Ordinal);
        var body = MigrationScriptParameters.Render(operation,
            new Dictionary<string, object?> { ["value"] = "value'); DROP TABLE notes; --" }, dialect, "SQL Server");
        Assert.Contains("'$value'", body, StringComparison.Ordinal);
        Assert.EndsWith("/* $value */ -- $value", body, StringComparison.Ordinal);
        var history = new SchemaHistory("spo_migrations", [], DateTimeOffset.UnixEpoch, "test");
        var row = new SchemaHistoryRecord("application", 2, "operator's change", "migration", null, "checksum", "model",
            true, "applied", history.AppliedAt, history.FrameworkVersion, 0);
        var statements = new List<string>();
        sql.AddTransaction(statements, ["-- Migration application:2 operator's change (checksum checksum)",
            sql.DataStatement(body), sql.InsertHistory(history, row)]);
        GoldenSql.VerifyText("migration-script-history-and-values", MigrationScriptSql.Render(statements).TrimEnd('\n'));
    }
    [Fact]
    public void TheNativeRunnerParameterizesTheMigrationAuditRow()
    {
        var table = AuditTables.AuditTable(null, new SpoStorageFormats(), 63, tenantMode: true, companyMode: true);
        GoldenSql.VerifyText("migration-audit-insert", MigrationAudit.InsertCommand(table, new SqlServerDialect("app")).Sql);
    }

}
