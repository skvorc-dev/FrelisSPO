using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Logs both setter hooks with what the getter returns at that moment.</summary>
[SpoEntity("7b1c9e42-5a3d-4c8f-a2e6-4d9b0f1c3a01")]
public partial class PcItem : SPOBaseObject
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public Guid OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }

    public List<string> Log { get; } = [];

    /// <summary>Whether <c>OnChanging</c> throws.</summary>
    public bool Fault { get; set; }

    protected override void OnChanging(string propertyName, object? oldValue, object? newValue)
    {
        Log.Add($"OnChanging {propertyName} {oldValue} -> {newValue} getter={(propertyName == nameof(Name) ? Name : propertyName == nameof(Count) ? Count : Id)}");
        if (Fault)
            throw new InvalidOperationException("fault in OnChanging");
    }

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) =>
        Log.Add($"OnChanged {propertyName} {oldValue} -> {newValue}");
}

/// <summary>No setter hook overridden: the generated mask is empty.</summary>
[SpoEntity("7b1c9e42-5a3d-4c8f-a2e6-4d9b0f1c3a02")]
public partial class PcPlain : SPOBaseObject
{
    [SpoField(1)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
}

public sealed class PcModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PcItem.SpoMetadata, PcPlain.SpoMetadata];
}

/// <summary>The property changing notification on generated entities (P1.F4.7, D-119).</summary>
public abstract class PropertyChangingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<PcModule>().Build(NewProvider());

    [ConformanceFact]
    public void AGeneratedEntityNotifiesBeforeAndAfterAChangeThatIsSaved()
    {
        var model = Model();
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            var item = space.CreateObject<PcItem>();
            item.Name = "a";
            item.Count = 1;
            id = item.Id;
            space.CommitChanges();
            item.Log.Clear();
            item.PropertyChanging += (_, e) => item.Log.Add($"PropertyChanging {e.PropertyName} getter={item.Name}");
            item.PropertyChanged += (_, e) => item.Log.Add($"PropertyChanged {e.PropertyName} getter={item.Name}");

            item.Name = "b";
            item.Name = "b"; // equal: nothing

            Assert.Equal(
                [
                    "OnChanging Name a -> b getter=a",
                    "PropertyChanging Name getter=a",
                    "OnChanged Name a -> b",
                    "PropertyChanged Name getter=b",
                ],
                item.Log);
            space.CommitChanges();
        }

        using var check = model.OpenObjectSpace(Db);
        Assert.Equal("b", check.GetObjectByKey<PcItem>(id)!.Name);
    }

    [ConformanceFact]
    public void LoadingARowRaisesNoChangingNotification()
    {
        var model = Model();
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            var pcItem = space.CreateObject<PcItem>();
            pcItem.Name = "a";
            pcItem.Count = 1;
            id = pcItem.Id;
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        var loaded = read.GetObjectByKey<PcItem>(id)!;

        Assert.Equal(("a", 1), (loaded.Name, loaded.Count));
        Assert.Empty(loaded.Log);
    }

    [ConformanceFact]
    public void AThrowingOnChangingStoresNothingAndTheNextSaveWritesNoChange()
    {
        var model = Model();
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            var item = space.CreateObject<PcItem>();
            item.Name = "a";
            item.Count = 1;
            id = item.Id;
            space.CommitChanges();
            item.Fault = true;

            Assert.Throws<InvalidOperationException>(() => item.Name = "b");

            Assert.Equal("a", item.Name);
            item.Fault = false;
            item.Count = 2;
            space.CommitChanges();
        }

        using var check = model.OpenObjectSpace(Db);
        var loaded = check.GetObjectByKey<PcItem>(id)!;
        Assert.Equal(("a", 2), (loaded.Name, loaded.Count));
    }

    [ConformanceFact]
    public void AThrowingOnChangingOnTheIdOfANewObjectLeavesItTrackedUnderItsOldKey()
    {
        var model = Model();
        Guid oldId;
        using (var space = model.OpenObjectSpace(Db))
        {
            var item = space.CreateObject<PcItem>();
            item.Name = "a";
            oldId = item.Id;
            item.Fault = true;

            Assert.Throws<InvalidOperationException>(() => item.OwnId = Guid.CreateVersion7());

            Assert.Equal(oldId, item.Id);
            Assert.Same(item, space.GetObjectByKey<PcItem>(oldId));
            item.Fault = false;
            space.CommitChanges();
        }

        using var check = model.OpenObjectSpace(Db);
        Assert.Equal("a", check.GetObjectByKey<PcItem>(oldId)!.Name);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM \"PcItem\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void AGeneratedClassWithoutSetterHooksAllocatesNothingOnAChangeEvenWithAListener()
    {
        using var space = Model().OpenObjectSpace(Db);
        var plain = space.CreateObject<PcPlain>();
        var raised = 0;
        plain.PropertyChanging += (_, _) => raised++;
        plain.Count = 1;
        plain.Count = 2; // the event args are cached and the old-value store exists from here on

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            plain.Count = 1000 + i;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1002, raised);
    }

    [ConformanceFact]
    public void TheGeneratedMaskNamesTheSetterHooks()
    {
        Assert.Equal(SpoHookMask.OnChanging | SpoHookMask.OnChanged, PcItem.SpoMetadata.Hooks);
        Assert.Equal(SpoHookMask.None, PcPlain.SpoMetadata.Hooks);
    }
}
