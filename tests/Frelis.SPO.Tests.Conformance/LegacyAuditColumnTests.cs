using System.Globalization;
using System.Text.Json.Nodes;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A class of an existing database with both legacy columns.</summary>
[SpoLegacyColumns(SoftDeleteMarker = "DeletedMark", LockCounter = "LockCount")]
[SpoEntity("8d3e0b21-5f9c-4a67-b2d4-7c6e1f0a3b01")]
public partial class LaItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
}

/// <summary>A class without the attribute: its audit times stay required.</summary>
[SpoEntity("8d3e0b21-5f9c-4a67-b2d4-7c6e1f0a3b02")]
public partial class LaPlain : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A class with a table of its own below a legacy-mapped one.</summary>
[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("8d3e0b21-5f9c-4a67-b2d4-7c6e1f0a3b03")]
public partial class LaSpecial : LaItem
{
    [SpoField(2)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
}

public sealed class LaModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LaItem.SpoMetadata, LaPlain.SpoMetadata];
}

public sealed class LaSpecialModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LaItem.SpoMetadata, LaSpecial.SpoMetadata];
}

public sealed class LaItemModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LaItem.SpoMetadata];
}

/// <summary>The audit columns of a legacy-mapped class (card P1.F20.4, D-92, D-135): nullable, added by migration, NULL read as unknown.</summary>
public abstract class LegacyAuditColumnTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly string[] Audit = ["CreatedAt", "ModifiedAt", "CreatedBy", "ModifiedBy"];

    private SpoModel Model<TModule>() where TModule : ISpoModule, new() => new SpoModelBuilder().AddModule<TModule>().Build(NewProvider());

    // The older application's insert: it names its own columns and no audit column.
    private Guid OldInsert(string code)
    {
        var id = Guid.CreateVersion7();
        Db.Execute($"INSERT INTO \"LaItem\" (\"Id\", \"Code\") VALUES ({Db.GuidLiteral(id)}, '{code}')");
        return id;
    }

    private object? Value(string column, Guid id) => Db.Scalar($"SELECT \"{column}\" FROM \"LaItem\" WHERE \"Id\" = {Db.GuidLiteral(id)}") is var value and not DBNull ? value : null;

    private static async Task Commit(ISpoObjectSpace space, bool async)
    {
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
    }

    [ConformanceFact]
    public void TheTwoTimesAreNullableOnALegacyMappedClassOnly()
    {
        var schema = Model<LaModule>().Schema;
        SchemaColumn Column(string table, string name) => schema.Tables.Single(t => t.Name == table).Columns.Single(c => c.Name == name);

        foreach (var name in Audit)
            Assert.True(Column("LaItem", name).IsNullable);
        Assert.True(Column("LaItem", "CreatedAt").IsLegacyAuditTime);
        Assert.True(Column("LaItem", "ModifiedAt").IsLegacyAuditTime);
        Assert.False(Column("LaPlain", "CreatedAt").IsNullable);
        Assert.False(Column("LaPlain", "ModifiedAt").IsNullable);
        // A name for the whole model maps the class too.
        var named = new SpoModelBuilder().AddModule<LaModule>().UseLegacyColumns(lockCounter: "Locks").Build(NewProvider()).Schema;
        Assert.True(named.Tables.Single(static t => t.Name == "LaPlain").Columns.Single(static c => c.Name == "CreatedAt").IsLegacyAuditTime);
    }

    [ConformanceFact]
    public void OneMigrationAddsTheAuditColumnsAndNothingElseAndTheOlderInsertStillWorks()
    {
        SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<LaItemModule>();
        SpoMigrationScaffoldResult Scaffold(string? previous, long version) =>
            SpoMigrationScaffolder.Scaffold(Builder().Define(), NewProvider(), previous, new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });
        // The table as the older application has it: the model's own snapshot without the audit columns.
        var whole = Scaffold(null, 1);
        var snapshot = JsonNode.Parse(whole.Snapshot)!;
        var removed = 0;
        foreach (var entity in snapshot["entities"]!.AsArray())
        {
            var fields = entity!["fields"]!.AsArray();
            foreach (var field in fields.Where(f => Audit.Contains((string)f!["column"]!)).ToList())
            {
                fields.Remove(field);
                removed++;
            }
        }
        Assert.Equal(Audit.Length, removed);

        var added = Scaffold(snapshot.ToJsonString(), 2);

        Assert.Empty(added.Refused);
        Assert.Equal(Audit.Length, added.Changes.Count);
        Assert.All(added.Changes, static c => Assert.Equal((SpoMigrationOperationKind.AddColumn, "LaItem", false), (c.Operation, c.Table, c.LosesData)));
        Assert.Equal(Audit.Order(StringComparer.Ordinal), added.Changes.Select(static c => c.Name!).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("DEFAULT", added.Script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NOT NULL", added.Script, StringComparison.OrdinalIgnoreCase);

        Open(Model<LaItemModule>()).Dispose();
        OldInsert("old");
        Open(new SpoModelBuilder().AddModule<LaItemModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())).Dispose();
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowOfTheOlderApplicationReadsAsUnknownAndAnUpdateStampsTheModifiedColumns(bool async)
    {
        var model = Model<LaItemModule>();
        Open(model).Dispose();
        var id = OldInsert("old");
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(static b => b.UserId = "ana"));

        var item = space.Query<LaItem>().Single();
        Assert.Equal((default(DateTime), default(DateTime)), (item.CreatedAt, item.ModifiedAt));
        Assert.Equal(((string?)null, (string?)null), (item.CreatedBy, item.ModifiedBy));
        Assert.Equal(default, space.Query<LaItem>().Select(i => i.CreatedAt).Single());
        Assert.Equal(default, item.CreatedAtOffset.UtcDateTime);

        item.Code = "new";
        await Commit(space, async);

        Assert.Null(Value("CreatedAt", id));
        Assert.Null(Value("CreatedBy", id));
        Assert.NotNull(Value("ModifiedAt", id));
        Assert.Equal("ana", Value("ModifiedBy", id));
        using var read = Open(model);
        var again = read.GetObjectByKey<LaItem>(id)!;
        Assert.Equal(default, again.CreatedAt);
        Assert.NotEqual(default, again.ModifiedAt);

        // Deleting and restoring a row with an unknown time works and leaves it unknown.
        read.Delete(again);
        await Commit(read, async);
        read.Restore(read.Query<LaItem>().OnlyDeleted().Single());
        await Commit(read, async);
        Assert.Null(Value("CreatedAt", id));
    }

    [ConformanceFact]
    public void AnInsertOfFrankenSpoFillsTheColumnsAsAlways()
    {
        var model = Model<LaItemModule>();
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(static b => b.UserId = "ana"));
        var item = space.CreateObject<LaItem>();
        space.CommitChanges();

        Assert.NotEqual(default, item.CreatedAt);
        Assert.NotNull(Value("CreatedAt", item.Id));
        Assert.NotNull(Value("ModifiedAt", item.Id));
        Assert.Equal("ana", Value("CreatedBy", item.Id));
    }

    [ConformanceFact]
    public void AQueryForTheDefaultTimeFindsTheUnknownRowsAndARangeDoesNot()
    {
        var model = Model<LaItemModule>();
        using var space = Open(model);
        space.CreateObject<LaItem>().Code = "new";
        space.CommitChanges();
        OldInsert("old");
        var later = new DateTime(2100, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal("old", space.Query<LaItem>().Where(i => i.CreatedAt == default).Single().Code);
        Assert.Equal("new", space.Query<LaItem>().Where(i => i.CreatedAt != default).Single().Code);
        Assert.Equal("new", space.Query<LaItem>().Where(i => i.CreatedAt < later).Single().Code);
        Assert.Equal(["old", "new"], space.Query<LaItem>().OrderBy(i => i.CreatedAt).Select(i => i.Code).ToList());
        Assert.NotEqual(default, space.Query<LaItem>().Max(i => i.CreatedAt));
    }

    [ConformanceFact]
    public void ACursorThatEndsOnAnUnknownTimeRefusesTheNextPage()
    {
        var model = Model<LaItemModule>();
        Open(model).Dispose();
        OldInsert("a");
        OldInsert("b");
        using var space = Open(model);
        var query = space.Query<LaItem>().OrderBy(i => i.CreatedAt);
        var first = query.ToPageAfter(null, 1);

        Assert.Throws<SpoQueryNotSupportedException>(() => query.ToPageAfter(first.NextCursor, 1));
    }

    [ConformanceFact]
    public void AClassBelowALegacyMappedOneReadsUnknownTimesToo()
    {
        var model = Model<LaSpecialModule>();
        using var space = Open(model);
        var special = space.CreateObject<LaSpecial>();
        special.Note = "n";
        space.CommitChanges();
        Db.Execute($"UPDATE \"LaItem\" SET \"CreatedAt\" = NULL, \"ModifiedAt\" = NULL WHERE \"Id\" = {Db.GuidLiteral(special.Id)}");

        using var read = Open(model);

        Assert.Equal(default, read.Query<LaSpecial>().Single().CreatedAt);
        Assert.IsType<LaSpecial>(read.Query<LaItem>().Single());
    }
}
