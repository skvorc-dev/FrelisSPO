using System.Text.Json.Nodes;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>Review findings on the SQLite migration script export (CR-24): a script must do what the live runner does, or refuse.</summary>
public sealed class MigrationScriptReviewTests(SqliteFixture fixture) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder migration)
        {
            foreach (var operation in operations)
                _ = operation.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => migration.CreateTable(operation.Table, operation.Columns, operation.KeyColumns,
                        operation.ForeignKeys, operation.UniqueKeys),
                    SpoMigrationOperationKind.ChangeGeneratedKey => migration.ChangeGeneratedKey(operation.Table, operation.Column!),
                    SpoMigrationOperationKind.ChangeColumnDefault => migration.ChangeColumnDefault(operation.Table, operation.Column!),
                    _ => throw new InvalidOperationException(operation.Kind.ToString()),
                };
        }
    }

    private SpoScaffoldResult Scaffold<T>(string? previous = null, long version = 1) where T : ISpoModule, new() =>
        SpoMigrationScaffolder.Scaffold(new SpoModelBuilder().AddModule<T>().Define(), NewProvider(), previous,
            new SpoScaffoldOptions { Version = version, Name = "V" + version });

    private static SpoMigrationRegistration Registration(IReadOnlyList<SpoMigrationOperation> operations, long version) =>
        new("app", version, "V" + version, new Replay(operations), null, false);

    private static string WithEntityId(string snapshot, Guid id)
    {
        var json = JsonNode.Parse(snapshot)!.AsObject();
        Assert.Single(json["entities"]!.AsArray())!["id"] = id.ToString("D");
        return json.ToJsonString();
    }

    private Frelis.SPO.Abstractions.ObjectSpace.ISpoObjectSpaceFactory Factory<T>(params SpoMigrationRegistration[] migrations) where T : ISpoModule, new() =>
        Db.CreateFactory(new SpoModelBuilder().AddModule<T>().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Define());

    [Fact]
    public void ANegativeNumberIsParenthesizedSoItCannotStartAComment()
    {
        var sql = MigrationScriptParameters.Render("UPDATE t SET amount=0-$delta WHERE id=1",
            new Dictionary<string, object?> { ["delta"] = -1L }, SqliteDialect.Instance, "SQLite");

        Assert.Equal("UPDATE t SET amount=0-(-1) WHERE id=1", sql);
        Db.Execute("CREATE TABLE t (id INTEGER, amount INTEGER)");
        Db.Execute("INSERT INTO t VALUES (1, 5), (2, 5)");
        Db.Execute(sql);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT amount FROM t WHERE id = 1")));
        Assert.Equal(5L, Convert.ToInt64(Db.Scalar("SELECT amount FROM t WHERE id = 2")));
    }

    [Fact]
    public void AGeneratedKeyChangeIsExportedAsARebuildNotAComment()
    {
        var original = Scaffold<DkAssignedEntryModule>();
        var next = Scaffold<DkEntryModule>(WithEntityId(original.Snapshot, DkEntry.SpoMetadata.Id.Value), version: 2);
        var first = Registration(original.Operations, 1);
        using (var install = Factory<DkAssignedEntryModule>(first))
            install.Migrate();
        Db.Execute("INSERT INTO \"DkEntry\" (\"Id\", \"Name\") VALUES (23, 'kept')");
        using var factory = Factory<DkEntryModule>(first, Registration(next.Operations, 2));

        var script = factory.GenerateMigrationScript();

        Assert.Contains("AUTOINCREMENT", script.Sql, StringComparison.OrdinalIgnoreCase);
        Db.Execute(script.Sql);
        Assert.Contains("AUTOINCREMENT", (string)Db.Scalar("SELECT sql FROM sqlite_master WHERE name = 'DkEntry'")!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("kept", Db.Scalar("SELECT \"Name\" FROM \"DkEntry\" WHERE \"Id\" = 23"));
        Assert.Equal(2L, Convert.ToInt64(Db.Scalar("SELECT MAX(\"version\") FROM \"spo_migrations\"")));
    }

    [Fact]
    public void ADefaultRebuildScriptKeepsTheSequenceHighWaterMark()
    {
        var original = Scaffold<DkEntryModule>();
        var first = Registration(original.Operations, 1);
        using (var install = Factory<DkEntryModule>(first))
            install.Migrate();
        Db.Execute("INSERT INTO \"DkEntry\" (\"Name\") VALUES ('a'), ('b'), ('c')");
        Db.Execute("DELETE FROM \"DkEntry\"");
        var name = original.Operations.Single(static o => o.Kind == SpoMigrationOperationKind.CreateTable).Columns.Single(static c => c.Name == "Name");
        var second = Registration([new SpoMigrationOperation(SpoMigrationOperationKind.ChangeColumnDefault, "DkEntry")
            { Column = name with { ColumnDefault = new Frelis.SPO.Abstractions.Metadata.SpoColumnDefaultExpressions("'x'", null, null) } }], 2);
        using var factory = Factory<DkEntryModule>(first, second);

        var script = factory.GenerateMigrationScript();

        Assert.Contains("sqlite_sequence", script.Sql, StringComparison.Ordinal);
        Db.Execute(script.Sql);
        Assert.Equal(3L, Convert.ToInt64(Db.Scalar("SELECT seq FROM sqlite_sequence WHERE name = 'DkEntry'")));
    }
}
