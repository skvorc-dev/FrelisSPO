using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The migration scaffolder (card P1.F9.4b, D-145): for each covered change, release 1 is installed by its scaffolded migration, the
/// change is scaffolded, <c>Migrate</c> applies it, <c>CheckOnly</c> accepts the database, and a second scaffold is empty.
/// </summary>
public abstract class MigrationScaffoldTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>A migration that replays scaffolded operations through the public builder, as the scaffolded C# class does.</summary>
    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns, o.KeyColumns, o.ForeignKeys),
                    SpoMigrationOperationKind.DropTable => m.DropTable(o.Table),
                    SpoMigrationOperationKind.RenameTable => m.RenameTable(o.Table, o.NewName!),
                    SpoMigrationOperationKind.AddColumn when o.ForeignKeys.Count == 1 =>
                        m.AddColumn(o.Table, o.Column!, o.ForeignKeys[0].ReferencedTable, o.ForeignKeys[0].ReferencedColumns[0]),
                    SpoMigrationOperationKind.AddColumn => m.AddColumn(o.Table, o.Column!),
                    SpoMigrationOperationKind.DropColumn => m.DropColumn(o.Table, o.Name!),
                    SpoMigrationOperationKind.RenameColumn => m.RenameColumn(o.Table, o.Name!, o.NewName!),
                    SpoMigrationOperationKind.ChangeMaxLength => m.ChangeMaxLength(o.Table, o.Column!, o.PreviousMaxLength),
                    SpoMigrationOperationKind.MakeNullable => m.MakeNullable(o.Table, o.Column!),
                    SpoMigrationOperationKind.CreateIndex when o.Condition is { } c => m.CreateIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateIndex => m.CreateIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.CreateUniqueIndex when o.Condition is { } c => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateUniqueIndex => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.DropIndex => m.DropIndex(o.Table, o.Name!),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    private bool IsSqlite => NewProvider().Name == "SQLite";

    private SpoMigrationScaffoldResult Scaffold(SpoModelBuilder builder, string? previous, long version) =>
        SpoMigrationScaffolder.Scaffold(builder.Define(), NewProvider(), previous, new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });

    private static SpoMigrationRegistration Registration(SpoMigrationScaffoldResult result, long version) =>
        new("app", version, "M" + version, new Replay(result.Operations), null, result.LosesData);

    // Release 1 installed by its own scaffolded migration, so the history has it as version 1.
    private SpoMigrationScaffoldResult Install(SpoModelBuilder before)
    {
        var first = Scaffold(before, null, 1);
        Assert.Empty(first.Refused);
        Db.ApplyMigrations(before.UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Registration(first, 1)]).Build(NewProvider()));
        return first;
    }

    public static TheoryData<string> AppliedCases => [.. ScaffoldCases.Applied];

    public static TheoryData<string, string> LossyCases
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var (name, property) in ScaffoldCases.Lossy)
                data.Add(name, property);
            return data;
        }
    }

    [ConformanceTheory]
    [MemberData(nameof(AppliedCases))]
    public async Task AScaffoldedChangeMigratesTheDatabaseToTheModelAndASecondScaffoldIsEmpty(string name)
    {
        var first = Install(ScaffoldCases.Before(name)!);
        var change = Scaffold(ScaffoldCases.Current(), first.Snapshot, 2);
        Assert.Empty(change.Refused);
        Assert.True(change.HasChanges);
        Assert.Equal(name is "remove-property" or "remove-entity", change.LosesData);

        // The public async call, as an application runs it; a provider that owns its connection source takes no connection string.
        await ScaffoldCases.Current().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Registration(first, 1), Registration(change, 2)])
            .Build(NewProvider()).ApplyMigrationsAsync(NewProvider().HasConnectionSource ? null : Db.ConnectionString);
        Open(ScaffoldCases.Current().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())).Dispose();

        var again = Scaffold(ScaffoldCases.Current(), change.Snapshot, 3);
        Assert.False(again.HasChanges);
        Assert.Empty(again.Refused);
        Assert.Equal((string.Empty, string.Empty), (again.MigrationCode, again.Script));
    }

    [ConformanceFact]
    public void TheWholeModelFromNothingReplaysToTheModel()
    {
        var create = Scaffold(ScaffoldCases.Current(), null, 1);
        var model = ScaffoldCases.Current().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Registration(create, 1)]).Build(NewProvider());
        // The replay applies the migration to the empty database and compares it with the model by the CheckOnly rules.
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);
        Assert.False(Scaffold(ScaffoldCases.Current(), create.Snapshot, 2).HasChanges);
    }

    [ConformanceFact]
    public void AModelWithManyToManyLinkTablesFromNothingReplaysToTheModel()
    {
        var builder = () => new SpoModelBuilder().AddModule<ManyToManyModule>();
        var create = Scaffold(builder(), null, 1);
        Assert.Empty(create.Refused);
        var model = builder().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Registration(create, 1)]).Build(NewProvider());
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);
        Assert.False(Scaffold(builder(), create.Snapshot, 2).HasChanges);
    }

    [ConformanceFact]
    public void MakingAPropertyNullableMigratesWhereTheDatabaseCanAndIsRefusedOnSqliteNamingTheProperty()
    {
        var first = Install(ScaffoldCases.Before("make-nullable")!);
        var change = Scaffold(ScaffoldCases.Current(), first.Snapshot, 2);
        if (IsSqlite)
        {
            var refusal = Assert.Single(change.Refused);
            Assert.Equal((SpoScaffoldRefusalKind.NotSupportedByProvider, typeof(ScNote).FullName, "Memo", "ScNote", "Memo"),
                (refusal.Kind, refusal.Entity, refusal.Property, refusal.Table, refusal.Column));
            Assert.Contains("ScNote.Memo", refusal.Message, StringComparison.Ordinal);
            Assert.False(change.HasChanges);

            // A hand-written MakeNullable fails at migrate time too, with its own code and the column.
            var error = Assert.Throws<SpoMigrationOperationException>(() => Db.ApplyOperations(
                new Replay([.. new SpoMigrationBuilder().MakeNullable("ScNote", new SpoMigrationColumn("Memo", SpoStorageType.String, true)).Operations]).GetOperations()));
            Assert.Equal((SpoMigrationOperationException.NeedsTableRebuildCode, "Memo"), (error.Code, error.Column));
            return;
        }
        Assert.Equal(SpoMigrationOperationKind.MakeNullable, Assert.Single(change.Changes).Operation);
        Db.ApplyMigrations(ScaffoldCases.Current().UseSchemaMode(SpoSchemaMode.Migrate)
            .UseMigrations([Registration(first, 1), Registration(change, 2)]).Build(NewProvider()));
        Open(ScaffoldCases.Current().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())).Dispose();
        Assert.False(Scaffold(ScaffoldCases.Current(), change.Snapshot, 3).HasChanges);
    }

    [ConformanceTheory]
    [MemberData(nameof(LossyCases))]
    public void ALossyChangeIsReportedWithThePropertyAndNoFileIsWritten(string name, string property)
    {
        var first = Scaffold(ScaffoldCases.Before(name)!, null, 1);
        var change = Scaffold(ScaffoldCases.Current(), first.Snapshot, 2);

        var refusal = Assert.Single(change.Refused);
        Assert.Equal((typeof(ScNote).FullName, property), (refusal.Entity, refusal.Property));
        Assert.Contains("ScNote." + property, refusal.Message, StringComparison.Ordinal);
        Assert.False(change.HasChanges);
        Assert.Equal((string.Empty, string.Empty, string.Empty), (change.MigrationCode, change.Script, change.Snapshot));

        var directory = Directory.CreateTempSubdirectory("spo-scaffold-");
        try
        {
            var error = Assert.Throws<SpoModelException>(() => change.WriteFiles(directory.FullName));
            Assert.Equal(SpoModelException.ScaffoldRefused, error.Code);
            Assert.Contains("ScNote." + property, error.Message, StringComparison.Ordinal);
            Assert.Empty(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
