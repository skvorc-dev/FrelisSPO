using System.Globalization;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The file tables under migrations (card P1.F5d.1a; owner decision of 2026-12-04, amends D-90 and D-68): they are a built-in module with
/// its own stream, <c>frelis-spo.files</c>, which the application scaffolds. A subclass column and a switch flip are ordinary migrations,
/// and soft delete is not switched off while soft-deleted rows exist.
/// </summary>
public abstract class FileMigrationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string FilesStream = "frelis-spo.files";

    /// <summary>Replays scaffolded operations through the public builder, as the scaffolded class does.</summary>
    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns, o.KeyColumns, o.ForeignKeys),
                    SpoMigrationOperationKind.CreateIndex when o.Condition is { } c => m.CreateIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateIndex => m.CreateIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.CreateUniqueIndex when o.Condition is { } c => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateUniqueIndex => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.DropIndex => m.DropIndex(o.Table, o.Name!),
                    SpoMigrationOperationKind.DropColumn => m.DropColumn(o.Table, o.Name!),
                    SpoMigrationOperationKind.AddColumn => m.AddColumn(o.Table, o.Column!),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    // The application's own empty migration, so that the application stream follows a release that only changes the file stream.
    private sealed class Nothing : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
        }
    }

    private static SpoModelBuilder Plain(bool softDelete = true) =>
        new SpoModelBuilder().UseFileStorage<FsStores>(f => f.SoftDelete<SpoFile>(softDelete));

    private SpoMigrationScaffoldResult Scaffold(SpoModelBuilder builder, string stream, string? previous, long version)
    {
        var result = SpoMigrationScaffolder.Scaffold(builder.Define(), NewProvider(), previous,
            new SpoMigrationScaffoldOptions { Stream = stream, Version = version, Name = "M" + version });
        Assert.Empty(result.Refused);
        return result;
    }

    private static SpoMigrationRegistration Registration(string stream, SpoMigrationScaffoldResult result, long version) =>
        new(stream, version, "M" + version, new Replay(result.Operations), null, result.LosesData);

    private SpoModel Migrating(SpoModelBuilder builder, params SpoMigrationRegistration[] migrations) =>
        builder.UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(NewProvider());

    private void ReplayMatches(SpoModel model) => SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);

    [ConformanceFact]
    public void TheApplicationScaffoldsTheFileStreamAndItReplaysToTheModel()
    {
        var first = Scaffold(Plain(), FilesStream, null, 1);

        Assert.Equal(["spo_file", "spo_image"], first.Operations.Where(static o => o.Kind == SpoMigrationOperationKind.CreateTable).Select(static o => o.Table).Order(StringComparer.Ordinal));
        ReplayMatches(Migrating(Plain(), Registration(FilesStream, first, 1)));
    }

    // The application's release that adds a file class with a column of its own: its migration adds the column to the file table.
    private (SpoMigrationScaffoldResult Files, SpoMigrationScaffoldResult App) Documents()
    {
        var files = Scaffold(Plain(), FilesStream, null, 1);
        return (files, Scaffold(Plain().AddModule<FsModule>(), "app", files.Snapshot, 1));
    }

    [ConformanceFact]
    public void ASubclassColumnIsAnOrdinaryMigrationOfTheApplicationAndReplaysToTheModel()
    {
        var (files, app) = Documents();

        var added = Assert.Single(app.Operations);
        Assert.Equal((SpoMigrationOperationKind.AddColumn, "spo_file", "Title"), (added.Kind, added.Table, added.Column!.Name));
        ReplayMatches(Migrating(Plain().AddModule<FsModule>(), Registration(FilesStream, files, 1), Registration("app", app, 1)));
    }

    [ConformanceFact]
    public void ADatabaseWithTheFileTablesIsUpgradedWithTheSubclassColumn()
    {
        var (files, app) = Documents();
        Db.ApplyMigrations(Migrating(Plain(), Registration(FilesStream, files, 1)));

        Db.ApplyMigrations(Migrating(Plain().AddModule<FsModule>(), Registration(FilesStream, files, 1), Registration("app", app, 1)));

        Assert.Contains("Title", Db.ColumnNames("spo_file"));
    }

    [ConformanceFact]
    public void SwitchingSoftDeleteOnIsAPlainColumnChange()
    {
        var off = Scaffold(Plain(softDelete: false), FilesStream, null, 1);

        var on = Scaffold(Plain(), FilesStream, off.Snapshot, 2);

        Assert.Equal(["DeletedAt", "DeletedBy", "IsDeleted"],
            on.Operations.Where(static o => o.Kind == SpoMigrationOperationKind.AddColumn).Select(static o => o.Column!.Name).Order(StringComparer.Ordinal));
        Assert.False(on.LosesData);
    }

    [ConformanceFact]
    public void SwitchingSoftDeleteOffIsRefusedWithTheCountWhileDeletedRowsExistAndPassesAfterAPurge()
    {
        var on = Scaffold(Plain(), FilesStream, null, 1);
        var off = Scaffold(Plain(softDelete: false), FilesStream, on.Snapshot, 2);
        Assert.Contains(off.Operations, static o => o.Kind == SpoMigrationOperationKind.DropColumn && o.Name == "IsDeleted");
        Assert.True(off.LosesData);
        var old = Migrating(Plain(), Registration(FilesStream, on, 1));
        Db.ApplyMigrations(old);
        Row(old, 1, deleted: true);
        Row(old, 2, deleted: true);
        Row(old, 3, deleted: false);
        var release = () => Migrating(Plain(softDelete: false), Registration(FilesStream, on, 1), Registration(FilesStream, off, 2),
            new SpoMigrationRegistration("app", 1, "Follow", new Nothing()));

        var checkedOnly = Assert.Throws<SpoSoftDeletedRowsException>(() =>
        {
            using var connection = OpenConnection();
            connection.EnsureSchema(Plain(softDelete: false).Build(NewProvider()).Schema, SpoSchemaMode.CheckOnly);
        });
        var migrated = Assert.Throws<SpoSoftDeletedRowsException>(() => Db.ApplyMigrations(release()));

        foreach (var error in new[] { checkedOnly, migrated })
            Assert.Equal((SpoSoftDeletedRowsException.ErrorCode, "spo_file", "IsDeleted", 2L), (error.Code, error.Table, error.Column, error.Count));
        Assert.Contains("IsDeleted", Db.ColumnNames("spo_file"));

        Db.Execute($"DELETE FROM \"spo_file\" WHERE \"IsDeleted\" = {Bool(true)}"); // the purge
        Db.ApplyMigrations(release());

        Assert.DoesNotContain("IsDeleted", Db.ColumnNames("spo_file"));
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"spo_file\""), CultureInfo.InvariantCulture));
    }

    private string Bool(bool value) => NewProvider().Name == "PostgreSQL" ? (value ? "true" : "false") : value ? "1" : "0";

    private void Row(SpoModel model, int ownerField, bool deleted) =>
        FileRows.Insert(Db, NewProvider().Name, model, Guid.CreateVersion7(), ownerField, deleted);
}
