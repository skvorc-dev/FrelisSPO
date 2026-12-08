using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A class whose soft delete is a legacy marker, with a unique code among the live rows and lines it owns.</summary>
[SpoLegacyColumns(SoftDeleteMarker = "DeletedMark")]
[SpoIndex(nameof(Code), Unique = true, Condition = SpoIndexCondition.NotDeleted)]
[SpoEntity("5a0e7c11-2b6d-4c83-9f4a-7e1d3b9c4a01")]
public partial class LmFolder : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoAssociation("LmFolder-Pages"), SpoAggregated] public partial SpoCollection<LmPage> Pages { get; }
}

[SpoLegacyColumns(SoftDeleteMarker = "DeletedMark")]
[SpoEntity("5a0e7c11-2b6d-4c83-9f4a-7e1d3b9c4a02")]
public partial class LmPage : SPOBaseObject
{
    [SpoField(1), SpoAssociation("LmFolder-Pages")] public partial LmFolder? Folder { get; set; }
    [SpoField(2)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

/// <summary>A class without the attribute: standard soft delete, unless the model names a marker.</summary>
[SpoEntity("5a0e7c11-2b6d-4c83-9f4a-7e1d3b9c4a03")]
public partial class LmPlain : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("5a0e7c11-2b6d-4c83-9f4a-7e1d3b9c4a04")]
public partial class LmLite : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A standard class that owns objects of a marker class: the two forms cannot be mixed in one aggregation.</summary>
[SpoEntity("5a0e7c11-2b6d-4c83-9f4a-7e1d3b9c4a05")]
public partial class LmMixedOwner : SPOBaseObject
{
    [SpoAssociation("LmMixedOwner-Items"), SpoAggregated] public partial SpoCollection<LmMixedItem> Items { get; }
}

[SpoLegacyColumns(SoftDeleteMarker = "Gone")]
[SpoEntity("5a0e7c11-2b6d-4c83-9f4a-7e1d3b9c4a06")]
public partial class LmMixedItem : SPOBaseObject
{
    [SpoField(1), SpoAssociation("LmMixedOwner-Items")] public partial LmMixedOwner? Owner { get; set; }
}

/// <summary>A folder with a table of its own below the marker class: the marker is on the root's table.</summary>
[SpoMapInheritance(SpoInheritance.OwnTable)]
[SpoEntity("5a0e7c11-2b6d-4c83-9f4a-7e1d3b9c4a07")]
public partial class LmBinder : LmFolder
{
    [SpoField(2)] public string? Colour { get => field; set => SetPropertyValue(nameof(Colour), ref field, value); }
}

public sealed class LmBinderModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LmFolder.SpoMetadata, LmPage.SpoMetadata, LmBinder.SpoMetadata];
}

public sealed class LmModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LmFolder.SpoMetadata, LmPage.SpoMetadata];
}

public sealed class LmPlainModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LmPlain.SpoMetadata, LmLite.SpoMetadata, LmFolder.SpoMetadata, LmPage.SpoMetadata];
}

public sealed class LmMixedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LmMixedOwner.SpoMetadata, LmMixedItem.SpoMetadata];
}

/// <summary>The legacy delete marker (<c>[SpoLegacyColumns]</c>, card P1.F20.3a, D-135): a nullable integer in place of the soft-delete columns.</summary>
public abstract class LegacyDeleteMarkerTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<LmModule>().Build(NewProvider());

    private object? Mark(string table, Guid id) => Db.Scalar($"SELECT \"DeletedMark\" FROM \"{table}\" WHERE \"Id\" = {Db.GuidLiteral(id)}") is DBNull ? null
        : Db.Scalar($"SELECT \"DeletedMark\" FROM \"{table}\" WHERE \"Id\" = {Db.GuidLiteral(id)}");

    private long MarkOf(string table, Guid id) => Convert.ToInt64(Mark(table, id), CultureInfo.InvariantCulture);

    private static LmFolder Folder(ISpoObjectSpace space, string code, params int[] pages)
    {
        var folder = space.CreateObject<LmFolder>();
        folder.Code = code;
        foreach (var number in pages)
        {
            var page = space.CreateObject<LmPage>();
            (page.Folder, page.Number) = (folder, number);
        }
        return folder;
    }

    [ConformanceFact]
    public void TheTableHasTheMarkerAndNoStandardSoftDeleteColumns()
    {
        var table = Model().Schema.Tables.Single(static t => t.Name == "LmFolder");

        var marker = table.Columns.Single(static c => c.Name == "DeletedMark");
        Assert.Equal((SpoStorageType.Int32, true, true), (marker.StorageType, marker.IsNullable, marker.IsDeleteMarker));
        Assert.DoesNotContain(table.Columns, static c => c.Name is "IsDeleted" or "DeletedAt" or "DeletedBy");
        var index = Assert.Single(table.Indexes, static i => i.IsUnique);
        Assert.Equal(SchemaIndexCondition.IsNull("DeletedMark"), index.Condition);
        Open(Model()).Dispose();
        Open(new SpoModelBuilder().AddModule<LmModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())).Dispose();
    }

    // Card P1.F18.4d: the marker is an integer column that reads, sorts and pages as the bool IsDeleted, also through a reference.
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACursorOrderedByIsDeletedPagesThroughBothValues(bool descending)
    {
        var model = Model();
        using (var seed = Open(model))
        {
            var folders = Enumerable.Range(0, 7).Select(i => Folder(seed, "f" + i, i, i + 100)).ToList();
            seed.CommitChanges();
            foreach (var gone in folders.Where(static (_, i) => i % 2 == 1))
                seed.Delete(gone);
            seed.CommitChanges();
        }
        using var space = Open(model);
        var folderQuery = space.Query<LmFolder>().IncludeDeleted();
        var byOwn = descending ? folderQuery.OrderByDescending(f => f.IsDeleted) : folderQuery.OrderBy(f => f.IsDeleted);
        var pageQuery = space.Query<LmPage>().IncludeDeleted();
        var byPath = descending ? pageQuery.OrderByDescending(p => p.Folder!.IsDeleted) : pageQuery.OrderBy(p => p.Folder!.IsDeleted);

        var ownExpected = byOwn.ToList().Select(static f => f.Id).ToList();
        var pathExpected = byPath.ToList().Select(static p => p.Id).ToList();

        Assert.Equal(7, ownExpected.Count);
        Assert.Equal(14, pathExpected.Count);
        foreach (var size in new[] { 1, 2 })
        {
            Assert.Equal(ownExpected, KeysetWalk.Ids(byOwn, size, static f => f.Id));
            Assert.Equal(pathExpected, KeysetWalk.Ids(byPath, size, static p => p.Id));
        }
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteQueryRestoreAndPurge(bool async)
    {
        var model = Model();
        using var space = Open(model);
        var (kept, gone) = (Folder(space, "a"), Folder(space, "b"));
        space.CommitChanges();
        Assert.Null(Mark("LmFolder", gone.Id));

        space.Delete(gone);
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();

        Assert.True(MarkOf("LmFolder", gone.Id) > 0);
        Assert.True(gone.IsDeleted);
        Assert.Null(gone.DeletedAt);
        Assert.Null(gone.DeletedBy);
        using var read = Open(model);
        Assert.Equal(["a"], read.Query<LmFolder>().Select(f => f.Code).ToList());
        Assert.Equal(2, read.Query<LmFolder>().IncludeDeleted().Count());
        var deleted = Assert.Single(read.Query<LmFolder>().OnlyDeleted().ToList());
        Assert.Equal(("b", true, (DateTime?)null, (string?)null), (deleted.Code, deleted.IsDeleted, deleted.DeletedAt, deleted.DeletedBy));
        Assert.Null(read.GetObjectByKey<LmFolder>(Guid.CreateVersion7()));
        // The property as a value of the application's own query.
        Assert.Equal(["b"], read.Query<LmFolder>().IncludeDeleted().Where(f => f.IsDeleted == true).Select(f => f.Code).ToList());
        Assert.Equal(["a"], read.Query<LmFolder>().IncludeDeleted().Where(f => f.IsDeleted == false).Select(f => f.Code).ToList());
        bool[] flags = [false, true];
        Assert.Equal(flags, read.Query<LmFolder>().IncludeDeleted().OrderBy(f => f.IsDeleted).Select(f => f.IsDeleted).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => read.Query<LmFolder>().IncludeDeleted().Select(f => f.IsDeleted).Distinct().ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => read.Query<LmFolder>().IncludeDeleted().GroupBy(f => f.IsDeleted).Select(g => g.Count()).ToList());

        var back = space.Query<LmFolder>().OnlyDeleted().Single();
        space.Restore(back);
        space.CommitChanges();
        Assert.Null(Mark("LmFolder", gone.Id));
        Assert.False(back.IsDeleted);
        Assert.False(kept.IsDeleted);
        Assert.Equal(2, read.Query<LmFolder>().Count());

        space.Delete(back);
        space.CommitChanges();
        space.Purge(space.Query<LmFolder>().OnlyDeleted().Single());
        space.CommitChanges();
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"LmFolder\""), CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void ARowAnotherClientMarkedIsHiddenAndAnyValueReadsAsDeleted()
    {
        var model = Model();
        Guid id;
        using (var space = Open(model))
        {
            id = Folder(space, "a").Id;
            space.CommitChanges();
        }
        Db.Execute($"UPDATE \"LmFolder\" SET \"DeletedMark\" = 0 WHERE \"Id\" = {Db.GuidLiteral(id)}");

        using var read = Open(model);
        Assert.Empty(read.Query<LmFolder>().ToList());
        Assert.True(Assert.Single(read.Query<LmFolder>().OnlyDeleted().ToList()).IsDeleted);
    }

    [ConformanceFact]
    public void OneCommitWritesOneValueAndAnIndexOverLiveRowsLetsADeletedCodeBeUsedAgain()
    {
        var model = Model();
        using var space = Open(model);
        var (a, b, c) = (Folder(space, "a"), Folder(space, "b"), Folder(space, "c"));
        space.CommitChanges();

        space.Delete(a);
        space.Delete(b);
        space.CommitChanges();
        space.Delete(c);
        space.CommitChanges();

        Assert.Equal(MarkOf("LmFolder", a.Id), MarkOf("LmFolder", b.Id));
        Assert.NotEqual(MarkOf("LmFolder", a.Id), MarkOf("LmFolder", c.Id));
        Folder(space, "a");
        space.CommitChanges();
    }

    [ConformanceFact]
    public void AnOwnersCascadeDeletesAndRestoresByTheMarkerAndLeavesWhatWasDeletedBefore()
    {
        var model = Model();
        Guid folderId, early, late;
        using (var seed = Open(model))
        {
            var folder = Folder(seed, "a", 1, 2);
            seed.CommitChanges();
            folderId = folder.Id;
            (early, late) = (folder.Pages.Single(static p => p.Number == 1).Id, folder.Pages.Single(static p => p.Number == 2).Id);
        }
        using (var first = Open(model))
        {
            first.Delete(first.GetObjectByKey<LmPage>(early)!);
            first.CommitChanges();
        }
        using (var space = Open(model))
        {
            space.Delete(space.GetObjectByKey<LmFolder>(folderId)!);
            space.CommitChanges();
        }
        Assert.Equal(MarkOf("LmFolder", folderId), MarkOf("LmPage", late));
        Assert.NotEqual(MarkOf("LmFolder", folderId), MarkOf("LmPage", early));

        using (var space = Open(model))
        {
            space.Restore(space.Query<LmFolder>().OnlyDeleted().Single());
            space.CommitChanges();
        }

        Assert.Null(Mark("LmFolder", folderId));
        Assert.Null(Mark("LmPage", late));
        Assert.True(MarkOf("LmPage", early) > 0);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheCascadeAndItsRestoreWorkAcrossAHierarchyAndInTenantMode(bool tenants)
    {
        var builder = new SpoModelBuilder().AddModule<LmBinderModule>();
        if (tenants)
            builder.UseTenantMode();
        var model = builder.Build(NewProvider());
        var tenant = Guid.CreateVersion7();
        ISpoObjectSpace Space() => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = tenants ? tenant : null));

        using (var seed = Space())
        {
            var binder = seed.CreateObject<LmBinder>();
            (binder.Code, binder.Colour) = ("a", "red");
            var page = seed.CreateObject<LmPage>();
            page.Folder = binder;
            seed.CommitChanges();
        }
        using (var space = Space())
        {
            space.Delete(space.Query<LmBinder>().Single());
            space.CommitChanges();
        }
        using (var space = Space())
        {
            Assert.Empty(space.Query<LmFolder>().ToList());
            Assert.Empty(space.Query<LmPage>().ToList());
            var binder = space.Query<LmBinder>().OnlyDeleted().Single();
            Assert.True(binder.IsDeleted);
            space.Restore(binder);
            space.CommitChanges();
        }

        using var check = Space();
        Assert.Equal("red", check.Query<LmBinder>().Single().Colour);
        Assert.Single(check.Query<LmPage>().ToList());
    }

    [ConformanceFact]
    public void ABulkDeleteWritesAMarker()
    {
        var model = Model();
        using var space = Open(model);
        var folder = Folder(space, "a", 1, 2);
        space.CommitChanges();
        var (one, two) = (folder.Pages.Single(static p => p.Number == 1).Id, folder.Pages.Single(static p => p.Number == 2).Id);

        // The pages own nothing, so they can go as a set.
        using var bulk = Open(model);
        Assert.Equal(1, bulk.Query<LmPage>().Where(p => p.Number == 1).ExecuteDelete());
        Assert.Equal(0, bulk.Query<LmPage>().Where(p => p.Number == 1).ExecuteDelete());

        Assert.True(MarkOf("LmPage", one) > 0);
        Assert.Null(Mark("LmPage", two));
    }

    [ConformanceFact]
    public void TheModelWideNameAppliesToTheFullClassesAndAClassKeepsItsOwn()
    {
        var schema = new SpoModelBuilder().AddModule<LmPlainModule>().UseLegacyColumns("Gone").Build(NewProvider()).Schema;
        string[] Columns(string table) => [.. schema.Tables.Single(t => t.Name == table).Columns.Where(static c => c.IsDeleteMarker).Select(static c => c.Name)];

        Assert.Equal(["Gone"], Columns("LmPlain"));
        Assert.Equal(["DeletedMark"], Columns("LmFolder"));
        Assert.Empty(Columns("LmLite"));
        var off = new SpoModelBuilder().AddModule<LmPlainModule>().UseLegacyColumns("Gone").UseSoftDelete(false).Build(NewProvider()).Schema;
        Assert.DoesNotContain(off.Tables.Single(static t => t.Name == "LmPlain").Columns, static c => c.IsDeleteMarker);
        // The class's own marker is a soft delete of its own.
        Assert.Contains(off.Tables.Single(static t => t.Name == "LmFolder").Columns, static c => c.IsDeleteMarker);
    }

    [ConformanceFact]
    public void AnAggregationAcrossTheTwoFormsIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<LmMixedModule>().Build(NewProvider()));

        Assert.Equal("SPO1503", error.Code);
        Assert.Contains(nameof(LmMixedOwner), error.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(LmMixedItem), error.Message, StringComparison.Ordinal);
        // With the model-wide name both have a marker, each its own.
        new SpoModelBuilder().AddModule<LmMixedModule>().UseLegacyColumns("Gone").Build(NewProvider());
    }
}
