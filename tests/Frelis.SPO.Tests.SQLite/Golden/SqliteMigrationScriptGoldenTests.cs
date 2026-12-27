using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Provider.SQLite.Migrations;
using Frelis.SPO.Provider.SQLite.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Golden;

public sealed class SqliteMigrationScriptGoldenTests
{
    [Fact]
    public void TheScriptQuotesConfiguredValuesAndKeepsPlaceholderTextInCommentsAndLiterals()
    {
        var dialect = SqliteDialect.Instance;
        var sql = SqliteMigrationRunner.ScriptSql;
        const string operation = "SELECT $value, '$value' /* $value */ -- $value";
        var body = MigrationScriptParameters.Render(operation,
            new Dictionary<string, object?> { ["value"] = "value'); DROP TABLE notes; --" }, dialect, "SQLite");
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
        GoldenSql.VerifyText("migration-audit-insert", MigrationAudit.InsertCommand(table, SqliteDialect.Instance).Sql);
    }

}
