using System.Text.Json.Nodes;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoCompanyOwned, SpoDatabaseKey]
[SpoEntity("ec48c234-ee1a-4473-97aa-607153d4e581", Table = "DkEntry")]
public partial class DkOwnedEntry : SPOLiteObject<long>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class DkOwnedEntryModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DkOwnedEntry.SpoMetadata];
}

public abstract class GeneratedKeyMigrationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid Company = new("91e62548-aca0-472a-92ba-2fc4c35443e9");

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
                    SpoMigrationOperationKind.MarkCompanyOwned => migration.MarkCompanyOwned(Company, operation.Name!, operation.Tables,
                        operation.Links, operation.EntityIds),
                    SpoMigrationOperationKind.UnmarkCompanyOwned => migration.UnmarkCompanyOwned(operation.Name!, operation.Tables,
                        operation.Links, operation.EntityIds),
                    SpoMigrationOperationKind.EnableCompanyMode => migration.EnableCompanyMode(operation.Name!),
                    SpoMigrationOperationKind.DisableCompanyMode => migration.DisableCompanyMode(operation.Name!),
                    _ => throw new InvalidOperationException(operation.Kind.ToString()),
                };
        }
    }

    private static SpoModelBuilder Builder<T>(bool company = false) where T : ISpoModule, new()
    {
        var builder = new SpoModelBuilder().AddModule<T>();
        return company ? builder.UseCompanyMode() : builder;
    }

    private SpoMigrationScaffoldResult Scaffold<T>(string? previous = null, long version = 1, bool company = false) where T : ISpoModule, new() =>
        SpoMigrationScaffolder.Scaffold(Builder<T>(company).Define(), NewProvider(), previous,
            new SpoMigrationScaffoldOptions { Version = version, Name = "V" + version });

    private static SpoMigrationRegistration Registration(SpoMigrationScaffoldResult result, long version) =>
        new("app", version, "V" + version, new Replay(result.Operations), null, result.LosesData);

    private SpoModel Migrate<T>(bool company, params SpoMigrationRegistration[] migrations) where T : ISpoModule, new() =>
        Builder<T>(company).UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(NewProvider());

    private SpoModel CheckOnly<T>(bool company = false) where T : ISpoModule, new() =>
        Builder<T>(company).UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());

    // The test uses two C# declarations for different versions of the same stable production entity.
    private static string WithEntityId(string snapshot, Guid id)
    {
        var json = JsonNode.Parse(snapshot)!.AsObject();
        Assert.Single(json["entities"]!.AsArray())!["id"] = id.ToString("D");
        return json.ToJsonString();
    }

    [ConformanceFact]
    public void ScaffoldingAnIdentityTableReplaysAndTheObjectSpaceReadsBackItsKey()
    {
        var initial = Scaffold<DkEntryModule>();
        Assert.Empty(initial.Refused);
        var create = Assert.Single(initial.Operations);
        Assert.True(Assert.Single(create.Columns, column => column.Name == "Id").IsGenerated);
        Assert.Contains("IsGenerated = true", initial.MigrationCode, StringComparison.Ordinal);

        Db.ApplyMigrations(Migrate<DkEntryModule>(false, Registration(initial, 1)));
        using var check = Open(CheckOnly<DkEntryModule>());
        var entry = check.CreateObject<DkEntry>();
        entry.Name = "first";
        check.CommitChanges();
        Assert.True(entry.Id > 0);
        Assert.Equal("first", check.GetObjectByKey<DkEntry>(entry.Id)!.Name);
    }

    [ConformanceFact]
    public void SwitchingGenerationKeepsExistingKeysAndForeignReferencesOrRefusesBeforeWriting()
    {
        var original = Scaffold<DkAssignedEntryModule>();
        var next = Scaffold<DkEntryModule>(WithEntityId(original.Snapshot, DkEntry.SpoMetadata.Id.Value), version: 2);
        if (NewProvider().Name == "SQL Server")
        {
            Assert.Equal(SpoScaffoldRefusalKind.KeyChange, Assert.Single(next.Refused).Kind);
            Assert.Empty(next.Operations);
            var generated = Scaffold<DkEntryModule>();
            var back = Scaffold<DkAssignedEntryModule>(WithEntityId(generated.Snapshot, DkAssignedEntry.SpoMetadata.Id.Value), version: 2);
            Assert.Equal(SpoScaffoldRefusalKind.KeyChange, Assert.Single(back.Refused).Kind);
            Assert.Empty(back.Operations);
            return;
        }

        Assert.Empty(next.Refused);
        Assert.Equal(SpoMigrationOperationKind.ChangeGeneratedKey, Assert.Single(next.Operations).Kind);
        Assert.True(next.Operations[0].Column!.IsGenerated);
        Db.ApplyMigrations(Migrate<DkAssignedEntryModule>(false, Registration(original, 1)));
        using (var seed = Open(CheckOnly<DkAssignedEntryModule>()))
        {
            seed.CreateObject<DkAssignedEntry>(23L).Name = "kept";
            seed.CommitChanges();
        }
        Db.Execute("""CREATE TABLE "DkAuditReference" ("Id" BIGINT PRIMARY KEY, "Entry" BIGINT NOT NULL REFERENCES "DkEntry" ("Id"))""");
        Db.Execute("""INSERT INTO "DkAuditReference" ("Id", "Entry") VALUES (4, 23)""");

        Db.ApplyMigrations(Migrate<DkEntryModule>(false, Registration(original, 1), Registration(next, 2)));
        long generatedId;
        using (var check = Open(CheckOnly<DkEntryModule>()))
        {
            Assert.Equal("kept", check.GetObjectByKey<DkEntry>(23L)!.Name);
            var inserted = check.CreateObject<DkEntry>();
            inserted.Name = "generated";
            check.CommitChanges();
            generatedId = inserted.Id;
            Assert.True(generatedId > 23);
        }

        var backToAssigned = Scaffold<DkAssignedEntryModule>(WithEntityId(next.Snapshot, DkAssignedEntry.SpoMetadata.Id.Value), version: 3);
        Assert.Empty(backToAssigned.Refused);
        Assert.False(Assert.Single(backToAssigned.Operations).Column!.IsGenerated);
        Db.ApplyMigrations(Migrate<DkAssignedEntryModule>(false, Registration(original, 1), Registration(next, 2), Registration(backToAssigned, 3)));
        using (var check = Open(CheckOnly<DkAssignedEntryModule>()))
        {
            Assert.Equal("kept", check.GetObjectByKey<DkAssignedEntry>(23L)!.Name);
            Assert.Equal("generated", check.GetObjectByKey<DkAssignedEntry>(generatedId)!.Name);
        }
        var rows = Db.Rows("""SELECT r."Entry" FROM "DkAuditReference" r JOIN "DkEntry" e ON e."Id" = r."Entry" """);
        Assert.Equal(23L, Convert.ToInt64(Assert.Single(Assert.Single(rows)), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void SwitchingCompanyOwnershipKeepsTheGeneratedKeyAndDeletedHighWaterMark()
    {
        var original = Scaffold<DkEntryModule>();
        var mark = Scaffold<DkOwnedEntryModule>(WithEntityId(original.Snapshot, DkOwnedEntry.SpoMetadata.Id.Value), version: 2, company: true);
        Assert.Empty(mark.Refused);
        Assert.Contains(mark.Operations, operation => operation.Kind == SpoMigrationOperationKind.MarkCompanyOwned);
        Db.ApplyMigrations(Migrate<DkEntryModule>(false, Registration(original, 1)));
        long high;
        using (var seed = Open(CheckOnly<DkEntryModule>()))
        {
            seed.CreateObject<DkEntry>().Name = "kept";
            var deleted = seed.CreateObject<DkEntry>();
            deleted.Name = "deleted";
            seed.CommitChanges();
            high = deleted.Id;
            seed.Delete(deleted);
            seed.CommitChanges();
        }

        Db.ApplyMigrations(Migrate<DkOwnedEntryModule>(true, Registration(original, 1), Registration(mark, 2)));
        var context = SpoExecutionContext.Create(options => options.CurrentCompanyId = Company);
        using (var owned = Db.OpenObjectSpace(CheckOnly<DkOwnedEntryModule>(company: true), context))
        {
            Assert.Equal("kept", Assert.Single(owned.Query<DkOwnedEntry>().ToList()).Name);
            var generated = owned.CreateObject<DkOwnedEntry>();
            generated.Name = "owned";
            owned.CommitChanges();
            Assert.True(generated.Id > high);
            high = generated.Id;
            owned.Delete(generated);
            owned.CommitChanges();
        }

        var unmark = Scaffold<DkEntryModule>(WithEntityId(mark.Snapshot, DkEntry.SpoMetadata.Id.Value), version: 3);
        Assert.Empty(unmark.Refused);
        Assert.Contains(unmark.Operations, operation => operation.Kind == SpoMigrationOperationKind.UnmarkCompanyOwned);
        Db.ApplyMigrations(Migrate<DkEntryModule>(false, Registration(original, 1), Registration(mark, 2), Registration(unmark, 3)));
        using var check = Open(CheckOnly<DkEntryModule>());
        Assert.Equal("kept", Assert.Single(check.Query<DkEntry>().ToList()).Name);
        var inserted = check.CreateObject<DkEntry>();
        inserted.Name = "shared";
        check.CommitChanges();
        Assert.True(inserted.Id > high);
    }

    public static string InitialSql(ISpoProvider provider) =>
        SpoMigrationScaffolder.Scaffold(Builder<DkEntryModule>().Define(), provider, null,
            new SpoMigrationScaffoldOptions { Version = 1, Name = "Identity" }).Script.TrimEnd('\r', '\n');
}
