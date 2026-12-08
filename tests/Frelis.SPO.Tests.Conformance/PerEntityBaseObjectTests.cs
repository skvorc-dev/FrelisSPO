using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("b1a2c3d4-0001-4000-8000-000000000001")]
[SpoSoftDelete(false)]
public partial class Gizmo : SPOBaseObject
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("b1a2c3d4-0002-4000-8000-000000000002")]
[SpoSoftDelete]
[SpoVersioning(true)]
public partial class Sprocket : SPOBaseObject
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("b1a2c3d4-0003-4000-8000-000000000003")]
public partial class Widget : SPOBaseObject
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("b1a2c3d4-0004-4000-8000-000000000004")]
[SpoSoftDelete(false)]
[SpoVersioning(false)]
public partial class Bolt : SPOObject<string>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("b1a2c3d4-0005-4000-8000-000000000005")]
[SpoSoftDelete(true)]
public partial class Nut : SPOObject<string>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

public sealed class PerEntityModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [Gizmo.SpoMetadata, Sprocket.SpoMetadata, Widget.SpoMetadata, Bolt.SpoMetadata, Nut.SpoMetadata];
}

/// <summary>
/// An entity's own <c>[SpoSoftDelete]</c> and <c>[SpoVersioning]</c> win over the model switches in both directions, and an
/// entity without them follows the model (D-77). Covers <c>SPOBaseObject</c> and <c>SPOObject&lt;string&gt;</c>.
/// </summary>
public abstract class PerEntityBaseObjectTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    // The model switches default to off in most cases below, so the class attributes that turn a feature on are the ones that win;
    // with the model on, the attributes that turn it off win.
    private ISpoObjectSpace Open(bool modelSoftDelete = true, bool modelVersioning = false) =>
        new SpoModelBuilder().AddModule<PerEntityModule>().UseSoftDelete(modelSoftDelete).UseVersioning(modelVersioning)
            .Build(NewProvider()).OpenObjectSpace(Db);

    private List<string> Columns(string table) => [.. Db.ColumnNames(table)];

    private object? Raw(string sql)
    {
        return Db.Scalar(sql);
    }

    [ConformanceFact]
    public void ClassWinsOverAModelThatSwitchesBothOff()
    {
        using (var space = Open(modelSoftDelete: false, modelVersioning: false)) space.CommitChanges();

        // Gizmo: soft delete off by class and model; versioning follows the model (off).
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "CreatedBy", "ModifiedBy", "Label"], Columns("Gizmo"));
        // Sprocket: both switched on by class, against the model.
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Label"], Columns("Sprocket"));
        // Widget sets nothing: the model switches both off.
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "CreatedBy", "ModifiedBy", "Label"], Columns("Widget"));
        // Bolt: both off by class. Nut: soft delete on by class, versioning follows the model (off).
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "CreatedBy", "ModifiedBy", "Label"], Columns("Bolt"));
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "CreatedBy", "ModifiedBy", "DeletedBy", "Label"], Columns("Nut"));
    }

    [ConformanceFact]
    public void ClassWinsOverAModelThatKeepsBothOn()
    {
        using (var space = Open(modelSoftDelete: true, modelVersioning: true)) space.CommitChanges();

        // Gizmo: soft delete switched off by class against the model; versioning follows the model (on).
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "Version", "CreatedBy", "ModifiedBy", "Label"], Columns("Gizmo"));
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Label"], Columns("Sprocket"));
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Label"], Columns("Widget"));
        // Bolt: both switched off by class against the model.
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "CreatedBy", "ModifiedBy", "Label"], Columns("Bolt"));
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Label"], Columns("Nut"));
    }

    [ConformanceFact]
    public void GeneratedMetadataRecordsOnlyTheWrittenSwitches()
    {
        Assert.Equal(new SpoBaseObjectSettings(false, null), Gizmo.SpoMetadata.BaseObject);
        Assert.Equal(new SpoBaseObjectSettings(true, true), Sprocket.SpoMetadata.BaseObject); // [SpoSoftDelete] alone means true
        Assert.Null(Widget.SpoMetadata.BaseObject);
        Assert.Equal(new SpoBaseObjectSettings(false, false), Bolt.SpoMetadata.BaseObject);
        Assert.Equal(new SpoBaseObjectSettings(true, null), Nut.SpoMetadata.BaseObject);
    }

    [ConformanceFact]
    public void DeleteIsHardWhereClassOrModelSwitchesSoftDeleteOff()
    {
        Guid gizmo, widget;
        using (var space = Open())
        {
            var gizmo2 = space.CreateObject<Gizmo>();
            gizmo2.Label = "g";
            gizmo = gizmo2.Id;
            var widget2 = space.CreateObject<Widget>();
            widget2.Label = "w";
            widget = widget2.Id;
            space.CreateObject<Bolt>("B1").Label = "b";
            space.CreateObject<Nut>("N1").Label = "n";
            space.CommitChanges();
        }

        using (var space = Open())
        {
            space.Delete(space.GetObjectByKey<Gizmo>(gizmo)!);
            space.Delete(space.GetObjectByKey<Widget>(widget)!);
            space.Delete(space.GetObjectByKey<Bolt>("B1")!);
            space.Delete(space.GetObjectByKey<Nut>("N1")!);
            space.CommitChanges();
        }

        Assert.Equal(0L, Raw("SELECT count(*) FROM \"Gizmo\""));
        Assert.Equal(0L, Raw("SELECT count(*) FROM \"Bolt\""));
        Assert.True(Db.ToBoolean(Raw("SELECT \"IsDeleted\" FROM \"Widget\"")!));
        Assert.True(Db.ToBoolean(Raw("SELECT \"IsDeleted\" FROM \"Nut\"")!));
        using var check = Open();
        Assert.Null(check.GetObjectByKey<Widget>(widget));
        Assert.Null(check.GetObjectByKey<Nut>("N1"));
    }

    [ConformanceFact]
    public void ClassSoftDeleteOnWinsOverAModelThatSwitchesItOff()
    {
        Guid sprocket;
        using (var space = Open(modelSoftDelete: false))
        {
            var sprocket2 = space.CreateObject<Sprocket>();
            sprocket2.Label = "s";
            sprocket = sprocket2.Id;
            space.CreateObject<Nut>("N1").Label = "n";
            space.CommitChanges();
        }

        using (var space = Open(modelSoftDelete: false))
        {
            space.Delete(space.GetObjectByKey<Sprocket>(sprocket)!);
            space.Delete(space.GetObjectByKey<Nut>("N1")!);
            space.CommitChanges();
        }

        Assert.True(Db.ToBoolean(Raw("SELECT \"IsDeleted\" FROM \"Sprocket\"")!));
        Assert.True(Db.ToBoolean(Raw("SELECT \"IsDeleted\" FROM \"Nut\"")!));
        using var check = Open(modelSoftDelete: false);
        Assert.Null(check.GetObjectByKey<Sprocket>(sprocket));
        Assert.Single(check.Query<Sprocket>().IncludeDeleted().ToList());
    }

    [ConformanceFact]
    public void IncludeDeletedIsNotSupportedWhereSoftDeleteIsOffAndWorksWhereItIsOn()
    {
        using var space = Open();
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Gizmo>().IncludeDeleted().ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Bolt>().IncludeDeleted().ToList()).Code);
        Assert.Empty(space.Query<Widget>().IncludeDeleted().ToList());
        Assert.Empty(space.Query<Nut>().IncludeDeleted().ToList());
    }

    [ConformanceFact]
    public void VersioningIsCheckedOnlyForTheEntityThatKeepsIt()
    {
        Guid sprocket, widget;
        using (var space = Open())
        {
            var sprocket2 = space.CreateObject<Sprocket>();
            sprocket2.Label = "s";
            sprocket = sprocket2.Id;
            var widget2 = space.CreateObject<Widget>();
            widget2.Label = "w";
            widget = widget2.Id;
            space.CommitChanges();
        }

        using var first = Open();
        using var second = Open();
        first.GetObjectByKey<Sprocket>(sprocket)!.Label = "first";
        second.GetObjectByKey<Sprocket>(sprocket)!.Label = "second";
        first.GetObjectByKey<Widget>(widget)!.Label = "first";
        second.GetObjectByKey<Widget>(widget)!.Label = "second";
        first.CommitChanges();

        Assert.Throws<SpoConcurrencyException>(() => second.CommitChanges()); // Sprocket keeps its version: conflict
        using var third = Open();
        third.GetObjectByKey<Widget>(widget)!.Label = "third";
        third.CommitChanges(); // Widget has no version (the model switched it off): a plain update by key, no conflict
    }

    [ConformanceFact]
    public void ClassVersioningOffWinsOverAModelThatKeepsItOn()
    {
        using (var space = Open(modelVersioning: true))
        {
            space.CreateObject<Bolt>("B1").Label = "b";
            space.CreateObject<Nut>("N1").Label = "n";
            space.CommitChanges();
        }

        using var first = Open(modelVersioning: true);
        using var second = Open(modelVersioning: true);
        first.GetObjectByKey<Bolt>("B1")!.Label = "first";
        second.GetObjectByKey<Bolt>("B1")!.Label = "second";
        first.GetObjectByKey<Nut>("N1")!.Label = "first";
        second.GetObjectByKey<Nut>("N1")!.Label = "second";
        first.CommitChanges();

        // Nut follows the model (versioned) and conflicts; Bolt switched versioning off by class and does not.
        Assert.Throws<SpoConcurrencyException>(() => second.CommitChanges());
        using var third = Open(modelVersioning: true);
        third.GetObjectByKey<Bolt>("B1")!.Label = "third";
        third.CommitChanges();
        using var check = Open(modelVersioning: true);
        Assert.Equal("third", check.GetObjectByKey<Bolt>("B1")!.Label);
    }

    [ConformanceFact]
    public async Task AsyncSaveAndDeleteFollowThePerEntitySwitch()
    {
        Guid gizmo;
        using (var space = Open())
        {
            var gizmo2 = space.CreateObject<Gizmo>();
            gizmo2.Label = "async";
            gizmo = gizmo2.Id;
            await space.CommitChangesAsync(CancellationToken.None);
        }

        using (var space = Open())
        {
            var loaded = await space.GetObjectByKeyAsync<Gizmo>(gizmo, CancellationToken.None);
            space.Delete(loaded!);
            await space.CommitChangesAsync(CancellationToken.None);
        }

        Assert.Equal(0L, Raw("SELECT count(*) FROM \"Gizmo\""));
    }
}
