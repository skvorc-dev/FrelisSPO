using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("5e1d2f3a-4b5c-4d6e-8f70-1a2b3c4d5e81")]
public partial class KeySetting : SPOLiteObject<string>
{
    [SpoField(1)] public string Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); } = "";

    [SpoAssociation("KeySettingUse-Setting")] public partial SpoCollection<KeySettingUse> Uses { get; }
}

[SpoEntity("5e1d2f3a-4b5c-4d6e-8f70-1a2b3c4d5e82")]
public partial class KeyCounter : SPOLiteObject<int>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("5e1d2f3a-4b5c-4d6e-8f70-1a2b3c4d5e83")]
public partial class KeyBig : SPOLiteObject<long>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("5e1d2f3a-4b5c-4d6e-8f70-1a2b3c4d5e84")]
public partial class KeySettingUse : SPOBaseObject
{
    [SpoField(2)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";

    [SpoField(1), SpoAssociation("KeySettingUse-Setting")] public partial KeySetting? Setting { get; set; }

    [SpoKeyOf(nameof(Setting))] public partial string? SettingKey { get; }
}

public sealed class KeyTypesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [KeySetting.SpoMetadata, KeyCounter.SpoMetadata, KeyBig.SpoMetadata, KeySettingUse.SpoMetadata];
}

/// <summary>Lite objects with a string, int or long <c>Id</c> that the application assigns (D-71, D-110, KEY-01).</summary>
public abstract class KeyTypeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<KeyTypesModule>().Build(NewProvider());

    [ConformanceFact]
    public void AStringKeyedEntityInsertsGetsUpdatesAndDeletes()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<KeySetting>("theme").Value = "dark";
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            var setting = space.GetObjectByKey<KeySetting>("theme")!;
            Assert.Equal("dark", setting.Value);
            setting.Value = "light";
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            var setting = space.GetObjectByKey<KeySetting>("theme")!;
            Assert.Equal("light", setting.Value);
            space.Delete(setting);
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
            Assert.Null(space.GetObjectByKey<KeySetting>("theme"));
    }

    [ConformanceFact]
    public void AnIntKeyedEntityRoundTripsIncludingZeroAndNegativeKeys()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            foreach (var number in new[] { 0, -5, 42 })
                space.CreateObject<KeyCounter>(number).Label = $"n{number}";
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            Assert.Equal($"n{-5}", space.GetObjectByKey<KeyCounter>(-5)!.Label);
            Assert.Equal("n0", space.GetObjectByKey<KeyCounter>(0)!.Label);
            space.GetObjectByKey<KeyCounter>(42)!.Label = "changed";
            space.CommitChanges();
            space.Delete(space.GetObjectByKey<KeyCounter>(0)!);
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            Assert.Equal("changed", space.GetObjectByKey<KeyCounter>(42)!.Label);
            Assert.Null(space.GetObjectByKey<KeyCounter>(0));
            Assert.Equal([-5, 42], space.Query<KeyCounter>().OrderBy(c => c.Id).Select(c => c.Id).ToList());
        }
    }

    [ConformanceFact]
    public void ALongKeyedEntityRoundTripsBeyondTheIntRange()
    {
        var model = Model();
        var serial = 9_000_000_000L;
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<KeyBig>(serial).Label = "big";
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("big", read.GetObjectByKey<KeyBig>(serial)!.Label);
        Assert.Throws<ArgumentException>(() => read.GetObjectByKey<KeyBig>(5)); // an int is not a long key: the CLR type counts
        Assert.Null(read.GetObjectByKey<KeyBig>(5L));
    }

    [ConformanceFact]
    public void StringKeysAreComparedOrdinallySoCaseAndAccentsDiffer()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            foreach (var key in OrdinalKeys())
                space.CreateObject<KeySetting>(key).Value = "v:" + key;
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("v:A", read.GetObjectByKey<KeySetting>("A")!.Value);
        if (OrdinalKeys().Contains("a "))
            Assert.Equal("v:a ", read.GetObjectByKey<KeySetting>("a ")!.Value);
        Assert.Null(read.GetObjectByKey<KeySetting>("b"));
        Assert.Equal(OrdinalKeys().Length, read.Query<KeySetting>().Count());
    }

    [ConformanceTheory]
    [InlineData("")]
    [InlineData(null)]
    public void ANullOrEmptyStringKeyIsRefusedWithItsCode(string? key)
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);

        var ex = Assert.Throws<SpoObjectSpaceException>(() => key is null ? space.CreateObject<KeySetting>() : space.CreateObject<KeySetting>(key));

        Assert.Equal("SPO1065", ex.Code);
        space.CommitChanges();
        Assert.Equal(0, space.Query<KeySetting>().Count());
    }

    [ConformanceFact]
    public void ADuplicateKeyIsAUniqueViolationOfTheDatabase()
    {
        var model = Model();
        using (var first = model.OpenObjectSpace(Db))
        {
            first.CreateObject<KeySetting>("dup").Value = "one";
            first.CommitChanges();
        }

        using var second = model.OpenObjectSpace(Db);
        second.CreateObject<KeySetting>("dup").Value = "two";
        Assert.Throws<SpoUniqueViolationException>(() => second.CommitChanges());
    }

    [ConformanceFact]
    public void TheSameKeyTwiceInOneObjectSpaceIsRefusedBeforeAnySql()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<KeySetting>("k");

        Assert.Throws<ArgumentException>(() => space.CreateObject<KeySetting>("k"));
    }

    [ConformanceFact]
    public void AKeyOfTheWrongTypeDoesNotFitAndAGuidLookupOnANonGuidKeyIsRefused()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);

        Assert.Throws<ArgumentException>(() => space.GetObjectByKey<KeySetting>(Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => space.GetObjectByKey<KeySetting>(5));
        Assert.Throws<ArgumentException>(() => space.GetObjectByKey<KeyCounter>("5"));
    }

    [ConformanceFact]
    public void ThePrimaryKeyIsTheIdColumnWithTheKeysStorageType()
    {
        Model().OpenObjectSpace(Db).Dispose();

        Assert.Equal("Id", Db.PrimaryKeyColumn("KeySetting"));
        Assert.Equal("TEXT", Db.ColumnType("KeySetting", "Id"));
        Assert.Equal("Id", Db.PrimaryKeyColumn("KeyCounter"));
        Assert.Equal("INTEGER", Db.ColumnType("KeyCounter", "Id"));
        Assert.Equal("Id", Db.PrimaryKeyColumn("KeyBig"));
        Assert.Equal("INTEGER", Db.ColumnType("KeyBig", "Id"));
    }

    [ConformanceFact]
    public void AReferenceToAStringKeyedEntitySavesInOrderAndLoadsThroughIncludeAndLoad()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            // The referrer is added first; the save writes the target first (A-08).
            var use = space.CreateObject<KeySettingUse>();
            use.Note = "uses theme";
            var setting = space.CreateObject<KeySetting>("theme");
            setting.Value = "dark";
            use.Setting = setting;
            space.CreateObject<KeySettingUse>().Note = "no setting";
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        var loaded = read.Query<KeySettingUse>().Include(u => u.Setting).OrderBy(u => u.Note).ToList();
        Assert.Equal(["no setting", "uses theme"], loaded.Select(u => u.Note));
        Assert.Null(loaded[0].Setting);
        Assert.Equal("dark", loaded[1].Setting!.Value);
        Assert.Equal("theme", loaded[1].SettingKey);

        var setting2 = read.GetObjectByKey<KeySetting>("theme")!;
        read.Load(setting2, s => s.Uses);
        Assert.Equal("uses theme", Assert.Single(setting2.Uses).Note);

        var viaQuery = read.Query(setting2, s => s.Uses).ToList();
        Assert.Single(viaQuery);
    }

    [ConformanceFact]
    public void AForeignKeyToAMissingStringKeyViolatesTheConstraint()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var keySettingUse = space.CreateObject<KeySettingUse>();
        keySettingUse.Note = "dangling";
        ReferenceKey.Set(keySettingUse, "Setting", "nobody");

        Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges());
    }

    [ConformanceFact]
    public void CollectionIncludeOfStringKeyedParentsGroupsTheChildren()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var a = space.CreateObject<KeySetting>("a");
            var b = space.CreateObject<KeySetting>("b");
            var keySettingUse = space.CreateObject<KeySettingUse>();
            keySettingUse.Note = "a1";
            keySettingUse.Setting = a;
            var keySettingUse2 = space.CreateObject<KeySettingUse>();
            keySettingUse2.Note = "a2";
            keySettingUse2.Setting = a;
            var keySettingUse3 = space.CreateObject<KeySettingUse>();
            keySettingUse3.Note = "b1";
            keySettingUse3.Setting = b;
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        var settings = read.Query<KeySetting>().Include(s => s.Uses).OrderBy(s => s.Id).ToList();
        Assert.Equal([2, 1], settings.Select(s => s.Uses.Count));
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsTheTablesAndTheSnapshotRecordsTheKeyTypes()
    {
        var model = Model();
        model.OpenObjectSpace(Db).Dispose();

        var checkOnly = new SpoModelBuilder().AddModule<KeyTypesModule>().UseSchemaMode(Frelis.SPO.Abstractions.Schema.SpoSchemaMode.CheckOnly).Build(NewProvider());
        checkOnly.OpenObjectSpace(Db).Dispose();

        var snapshot = model.ExportSchemaSnapshot();
        Assert.Contains("\"Int32\"", snapshot);
        Assert.Contains("\"Int64\"", snapshot);
        Assert.Contains("\"String\"", snapshot);
    }
}
