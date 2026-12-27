using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Provider.PostgreSQL.Migrations;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Golden;

public sealed class PostgreSqlMigrationScriptGoldenTests
{
    [Fact]
    public void TheScriptQuotesConfiguredValuesAndKeepsPlaceholderTextInCommentsAndLiterals()
    {
        var dialect = PostgreSqlDialect.Instance;
        var sql = PostgreSqlMigrationRunner.ScriptSql;
        const string operation = "SELECT $value, '$value', ARRAY[$value], $tag$$value$tag$ /* $value */ -- $value";
        var command = MigrationScriptParameters.ForServerCommand(operation, ["value"], postgreSql: true);
        Assert.StartsWith("SELECT @value, '$value'", command, StringComparison.Ordinal);
        Assert.EndsWith("/* $value */ -- $value", command, StringComparison.Ordinal);
        var body = MigrationScriptParameters.Render(operation,
            new Dictionary<string, object?> { ["value"] = "value'); DROP TABLE notes; --" }, dialect, "PostgreSQL");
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
        GoldenSql.VerifyText("migration-audit-insert", MigrationAudit.InsertCommand(table, PostgreSqlDialect.Instance).Sql);
    }

}
