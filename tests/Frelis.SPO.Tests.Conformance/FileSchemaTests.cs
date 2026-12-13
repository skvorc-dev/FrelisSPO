using System.Globalization;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum FsStores { Database }

/// <summary>An application's file class: its own column in the file table, and a way for its own code to assign what only FrankenSPO sets.</summary>
[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("6c1d8f42-3a57-4e90-b2c4-8f0a15d7e301")]
public partial class FsDocument : SpoFile
{
    [SpoField(1000), SpoMaxLength(40)] public string? Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); }

    public void ForgeSize(long size) => Size = size;

    public void ForgeOwner(Guid type) => OwnerType = type;

    public void ForgeDetectedType(string? type) => DetectedType = type;
}

public sealed class FsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FsDocument.SpoMetadata];
}

/// <summary>
/// Card P1.F5d.1a (D-90): the built-in file and image classes join a model through <c>UseFileStorage</c>, with their tables, the type
/// column, one owner per file by a unique index, the switches per type, and the fields only FrankenSPO sets.
/// </summary>
public abstract class FileSchemaTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid Owner = FileRows.Owner;

    private static SpoModelBuilder Files() => new SpoModelBuilder().AddModule<FsModule>().UseFileStorage<FsStores>();

    private SpoModel Model(SpoModelBuilder builder) => builder.Build(NewProvider());

    private static SchemaTable Table(SpoModel model, string name) => model.Schema.Tables.Single(t => t.Name == name);

    private static string[] Columns(SchemaTable table) => [.. table.Columns.Select(static c => c.Name)];

    private static SchemaIndex OwnerIndex(SchemaTable table) =>
        Assert.Single(table.Indexes, static i => i.IsUnique && i.Columns.SequenceEqual(["OwnerType", "OwnerId", "OwnerField"]));

    [ConformanceFact]
    public void AModelWithoutFileStorageHasNoFileTable() =>
        Assert.DoesNotContain(Model(new SpoModelBuilder().AddModule<CursorPagingModule>()).Schema.Tables, static t => t.Name is "spo_file" or "spo_image");

    [ConformanceFact]
    public void TheFileAndImageTablesHaveTheSharedColumnsTheTypeColumnAndOneOwnerPerLiveRow()
    {
        var model = Model(Files().UseTablePrefix("app_"));

        var file = Table(model, "app_spo_file");
        var image = Table(model, "app_spo_image");

        string[] shared = ["Id", "IsDeleted", "Version", "spo_type", "FileName", "MimeType", "Size", "Sha256", "Store", "OwnerType", "OwnerId", "OwnerField"];
        Assert.Subset(Columns(file).ToHashSet(), shared.ToHashSet());
        Assert.Subset(Columns(image).ToHashSet(), shared.Concat(["Width", "Height"]).ToHashSet());
        Assert.Contains("Title", Columns(file));
        Assert.DoesNotContain("Width", Columns(file));
        // The image table has the type column without any class derived from it.
        Assert.Contains("spo_type", Columns(image));
        Assert.NotNull(OwnerIndex(file).Condition);
        Assert.NotNull(OwnerIndex(image).Condition);
    }

    [ConformanceTheory]
    [InlineData(null, null, true)]
    [InlineData(false, null, false)]
    [InlineData(null, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public void ASwitchOnTheBuilderWinsOverTheModelAndTheDefaultIsOn(bool? files, bool? modelWide, bool expected)
    {
        var builder = new SpoModelBuilder().AddModule<FsModule>().UseFileStorage<FsStores>(f =>
        {
            if (files is { } on)
                f.SoftDelete<SpoFile>(on).Versioning<SpoFile>(on);
        });
        // Called after UseFileStorage: the order of the two does not matter.
        if (modelWide is { } wide)
            builder.UseSoftDelete(wide).UseVersioning(wide);

        var model = Model(builder);

        var file = Table(model, "spo_file");
        Assert.Equal(expected, Columns(file).Contains("IsDeleted"));
        Assert.Equal(expected, Columns(file).Contains("Version"));
        Assert.Equal(expected, OwnerIndex(file).Condition is not null);
        // The other family follows the model, not the file's switch.
        Assert.Equal(modelWide ?? true, Columns(Table(model, "spo_image")).Contains("IsDeleted"));
    }

    [ConformanceFact]
    public void TheTablesAreCreatedAndPassCheckOnly()
    {
        using (var connection = OpenConnection())
            connection.EnsureSchema(Model(Files()).Schema, SpoSchemaMode.CreateOrCheck);
        using var again = OpenConnection();

        again.EnsureSchema(Model(Files()).Schema, SpoSchemaMode.CheckOnly);

        Assert.Contains("spo_file", Db.TableNames());
        Assert.Contains("spo_image", Db.TableNames());
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDatabaseRefusesASecondLiveFileOfOneOwnerProperty(bool softDelete)
    {
        var builder = () => new SpoModelBuilder().AddModule<FsModule>().UseFileStorage<FsStores>(f => f.SoftDelete<SpoFile>(softDelete));
        var model = Model(builder());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        Insert(model, Guid.CreateVersion7(), ownerField: 1);

        Assert.ThrowsAny<Exception>(() => Insert(model, Guid.CreateVersion7(), ownerField: 1));
        Insert(model, Guid.CreateVersion7(), ownerField: 2); // another property of the same object
        if (softDelete)
            Insert(model, Guid.CreateVersion7(), ownerField: 1, deleted: true); // a deleted row owns nothing
    }

    [ConformanceFact]
    public void AStoredFileLoadsAsItsClassAndItsNameIsTheApplications()
    {
        var model = Model(Files());
        var id = Stored(model);
        using var space = Open(model);

        var file = Assert.IsType<FsDocument>(Assert.Single(space.Query<SpoFile>().ToList()));
        file.FileName = "renamed.pdf";
        file.Title = "A title";
        space.CommitChanges();

        using var read = Open(model);
        var again = read.GetObjectByKey<FsDocument>(id)!;
        Assert.Equal(("renamed.pdf", "A title", 3L, 1), (again.FileName, again.Title, again.Size, again.OwnerField));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatFrankenSpoSetsOnAStoredFileCannotBeChangedByTheApplication(bool owner)
    {
        var model = Model(Files());
        var id = Stored(model);
        using var space = Open(model);
        var file = space.GetObjectByKey<FsDocument>(id)!;

        if (owner)
            file.ForgeOwner(Guid.CreateVersion7());
        else
            file.ForgeSize(99);
        var error = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal(SpoObjectSpaceException.SystemFieldChanged, error.Code);
        using var read = Open(model);
        Assert.Equal((3L, Owner), (read.GetObjectByKey<FsDocument>(id)!.Size, read.GetObjectByKey<FsDocument>(id)!.OwnerType));
    }

    [ConformanceFact]
    public void ANewFileTheApplicationFilledItselfIsRefusedBeforeAnythingIsWritten()
    {
        var model = Model(Files());
        using var space = Open(model);
        space.CreateObject<FsDocument>().ForgeSize(1);

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal(SpoObjectSpaceException.SystemFieldChanged, error.Code);
        using var read = Open(model);
        Assert.Empty(read.Query<SpoFile>().ToList());
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDetectedTypeOfAFileIsNeverTheApplications(bool stored)
    {
        var model = Model(Files());
        var id = Stored(model);
        using var space = Open(model);
        if (stored)
            space.GetObjectByKey<FsDocument>(id)!.ForgeDetectedType("application/pdf");
        else
            space.CreateObject<FsDocument>().ForgeDetectedType("application/pdf");

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal(SpoObjectSpaceException.SystemFieldChanged, error.Code);
        using var read = Open(model);
        Assert.Null(read.GetObjectByKey<FsDocument>(id)!.StoredDetectedType);
    }

    private Guid Stored(SpoModel model)
    {
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        Open(model).Dispose(); // the type rows
        var id = Guid.CreateVersion7();
        Insert(model, id, ownerField: 1);
        return id;
    }

    private void Insert(SpoModel model, Guid id, int ownerField, bool deleted = false) =>
        FileRows.Insert(Db, NewProvider().Name, model, id, ownerField, deleted);
}

/// <summary>Content and ownership come with later cards, so a stored file row is written as the database holds it: every column that needs a value.</summary>
internal static class FileRows
{
    internal static readonly Guid Owner = new("0195f3a0-0000-7000-8000-0000000000f1");

    public static void Insert(ProviderDatabase db, string provider, SpoModel model, Guid id, int ownerField, bool deleted)
    {
        string Bool(bool value) => provider == "PostgreSQL" ? (value ? "true" : "false") : value ? "1" : "0";
        var table = model.Schema.Tables.Single(static t => t.Name == "spo_file");
        var names = new List<string>();
        var values = new List<string>();
        foreach (var column in table.Columns)
        {
            var value = column.Name switch
            {
                "Id" => db.GuidLiteral(id),
                "spo_type" => db.GuidLiteral((model.Schema.Tables.Any(static t => t.Columns.Any(static c => c.Name == "Title")) ? FsDocument.SpoMetadata : SpoFile.SpoMetadata).Id.Value),
                "OwnerType" => db.GuidLiteral(Owner),
                "OwnerId" => "'1'",
                "OwnerField" => ownerField.ToString(CultureInfo.InvariantCulture),
                "Size" => "3",
                "IsDeleted" => Bool(deleted),
                _ when column.IsNullable => null,
                _ => column.StorageType switch
                {
                    SpoStorageType.String => "'x'",
                    SpoStorageType.Int32 or SpoStorageType.Int64 => "1",
                    SpoStorageType.Boolean => Bool(false),
                    SpoStorageType.Binary => provider switch { "SQLite" => "X'00'", "PostgreSQL" => "'\\x00'", _ => "0x00" },
                    SpoStorageType.DateTime => provider == "SQLite" ? "638000000000000000" : "'2026-01-01 00:00:00'",
                    _ => throw new InvalidOperationException(column.Name + " " + column.StorageType),
                },
            };
            if (value is null)
                continue;
            names.Add($"\"{column.Name}\"");
            values.Add(value);
        }
        db.Execute($"INSERT INTO \"{table.Name}\" ({string.Join(", ", names)}) VALUES ({string.Join(", ", values)})");
    }
}
