using System.Buffers.Text;
using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the API tests read and write on every entity below, whatever its key type.</summary>
public interface IApNamed
{
    string Name { get; set; }
}

[SpoEntity("657b6c95-ca7e-47a5-8c7d-af02ee284255")]
public partial class ApGuidItem : SPOBaseObject, IApNamed
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("47a1a952-7755-4199-9f39-aa490ae3341b")]
public partial class ApTextItem : SPOObject<string>, IApNamed
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("6799435a-c065-4fdc-9ccb-0f3062c7a4b1")]
public partial class ApIntItem : SPOObject<int>, IApNamed
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("66f3d829-5e35-4c83-a61f-2ec798b2a45e")]
public partial class ApLongItem : SPOObject<long>, IApNamed
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

// Counts its AfterConstruction runs per instance, so a test sees "once" without shared state.
[SpoEntity("1a418b3f-0abc-40b3-b92e-5c9f189b16bc")]
public partial class ApCounted : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    public int Constructed { get; private set; }

    public bool HadKeyAtConstruction { get; private set; }

    protected override void AfterConstruction()
    {
        Constructed++;
        HadKeyAtConstruction = Id != Guid.Empty;
        Name = "constructed";
    }
}

/// <summary>A class that no model knows.</summary>
public sealed class ApOutsider
{
    public int Id { get; set; }
}

public sealed class ApiModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [ApGuidItem.SpoMetadata, ApTextItem.SpoMetadata, ApIntItem.SpoMetadata, ApLongItem.SpoMetadata, ApCounted.SpoMetadata];
}

/// <summary>
/// The ObjectSpace API of step F5, card P1.F5.1 (D-80, D-81): <c>GetObjectByKey</c>, <c>CommitChanges</c>, <c>CreateObject(Type)</c>,
/// <c>Query&lt;T&gt;</c> checked against the model at the call, optional tokens and the async dispose.
/// </summary>
public abstract class ObjectSpaceApiTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<ApiModule>().Build(NewProvider());

    private static readonly Guid GuidKey = Guid.Parse("0198a7c2-5b1e-7c3d-9a4f-2e6b8d0c1a35");

    private long Count(string table) =>
        Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), System.Globalization.CultureInfo.InvariantCulture);

    // ---- GetObjectByKey for every key type ----

    private void GetByKey<T>(SpoKeyValue key, SpoKeyValue missing) where T : SPOLiteObject, IApNamed
    {
        var model = Model();
        using (var write = Open(model))
        {
            write.CreateObject<T>(key).Name = "stored";
            write.CommitChanges();
        }

        string handle;
        using (var space = Open(model))
        {
            var first = space.GetObjectByKey<T>(key);
            Assert.NotNull(first);
            Assert.Equal("stored", first.Name);
            // The identity map: the same instance, with its in-memory value.
            first.Name = "in memory";
            Assert.Same(first, space.GetObjectByKey<T>(key));
            Assert.Equal("in memory", space.GetObjectByKey<T>(key)!.Name);
            Assert.Null(space.GetObjectByKey<T>(missing));

            handle = space.GetObjectHandle(first);
            // A soft-deleted row is hidden; an object pending delete is hidden already.
            space.Delete(first);
            Assert.Null(space.GetObjectByKey<T>(key));
            Assert.Null(space.GetObjectByHandle(handle));
            space.CommitChanges();
        }

        using var read = Open(model);
        Assert.Null(read.GetObjectByKey<T>(key));
        Assert.Null(read.GetObjectByHandle(handle));
    }

    private async Task GetByKeyAsync<T>(SpoKeyValue key, SpoKeyValue missing) where T : SPOLiteObject, IApNamed
    {
        var model = Model();
        await using (var write = Open(model))
        {
            write.CreateObject<T>(key).Name = "stored";
            await write.CommitChangesAsync();
        }

        await using (var space = Open(model))
        {
            // No token: the parameter is optional.
            var first = await space.GetObjectByKeyAsync<T>(key);
            Assert.NotNull(first);
            Assert.Equal("stored", first.Name);
            Assert.Same(first, await space.GetObjectByKeyAsync<T>(key, CancellationToken.None));
            Assert.Null(await space.GetObjectByKeyAsync<T>(missing));

            space.Delete(first);
            await space.CommitChangesAsync();
        }

        await using var read = Open(model);
        Assert.Null(await read.GetObjectByKeyAsync<T>(key));
    }

    [ConformanceFact]
    public void GetObjectByKeyWithAGuidKey() => GetByKey<ApGuidItem>(GuidKey, Guid.NewGuid());

    [ConformanceFact]
    public void GetObjectByKeyWithAStringKey() => GetByKey<ApTextItem>("A-1", "A-2");

    [ConformanceFact]
    public void GetObjectByKeyWithAnIntKey() => GetByKey<ApIntItem>(7, 8);

    [ConformanceFact]
    public void GetObjectByKeyWithALongKey() => GetByKey<ApLongItem>(5_000_000_000L, 5_000_000_001L);

    [ConformanceFact]
    public Task GetObjectByKeyAsyncWithAGuidKey() => GetByKeyAsync<ApGuidItem>(GuidKey, Guid.NewGuid());

    [ConformanceFact]
    public Task GetObjectByKeyAsyncWithAStringKey() => GetByKeyAsync<ApTextItem>("A-1", "A-2");

    [ConformanceFact]
    public Task GetObjectByKeyAsyncWithAnIntKey() => GetByKeyAsync<ApIntItem>(7, 8);

    [ConformanceFact]
    public Task GetObjectByKeyAsyncWithALongKey() => GetByKeyAsync<ApLongItem>(5_000_000_000L, 5_000_000_001L);

    [ConformanceFact]
    public async Task ObjectHandlesRoundTripEveryKeyTypeAcrossSpaces()
    {
        var model = Model();
        var handles = new List<string>();
        await using (var write = Open(model))
        {
            SPOLiteObject[] records =
            [
                write.CreateObject<ApGuidItem>(GuidKey),
                write.CreateObject<ApTextItem>("x' OR 1=1 / + | 🚀"),
                write.CreateObject<ApIntItem>(7),
                write.CreateObject<ApLongItem>(5_000_000_000L),
            ];
            for (var i = 0; i < records.Length; i++)
            {
                ((IApNamed)records[i]).Name = "record " + i;
                handles.Add(await write.GetObjectHandleAsync(records[i]));
            }
            Assert.Null(await write.GetObjectByHandleAsync(handles[0]));
            await write.CommitChangesAsync();
            for (var i = 0; i < records.Length; i++)
            {
                Assert.Matches("^[A-Za-z0-9._-]+$", handles[i]);
                Assert.Equal(handles[i], write.GetObjectHandle(records[i]));
                Assert.Same(records[i], await write.GetObjectByHandleAsync(handles[i]));
            }
        }

        await using var read = Open(model);
        for (var i = 0; i < handles.Count; i++)
        {
            var found = Assert.IsAssignableFrom<IApNamed>(read.GetObjectByHandle(handles[i]));
            Assert.Equal("record " + i, found.Name);
            found.Name = "unsaved";
            Assert.Same(found, await read.GetObjectByHandleAsync(handles[i]));
            Assert.Equal("unsaved", found.Name);
        }
    }

    [ConformanceFact]
    public void MalformedTamperedAndForeignObjectHandlesGiveTheSameError()
    {
        using var space = Open(Model());
        var entity = space.CreateObject<ApIntItem>(1);
        var valid = space.GetObjectHandle(entity);
        var foreign = SpoObjectHandle.Write(Guid.NewGuid(), null, (SpoKeyValue)"foreign key");
        foreach (var handle in new[] { "spo9." + valid[5..], valid[..^1], valid + "=", foreign, "untrusted ' OR 1=1" })
        {
            var refused = Assert.Throws<SpoObjectSpaceException>(() => space.GetObjectByHandle(handle));
            Assert.Equal(SpoObjectSpaceException.InvalidObjectHandle, refused.Code);
            Assert.DoesNotContain(handle, refused.Message, StringComparison.Ordinal);
        }
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MistypedHandlePartsAreRefusedBeforeResolvingAStoredObject(bool unexpectedTenant)
    {
        var model = Model();
        await using var space = Open(model);
        var entity = space.CreateObject<ApIntItem>(1);
        entity.Name = "persisted item";
        await space.CommitChangesAsync();
        var valid = space.GetObjectHandle(entity);
        var entityId = ApIntItem.SpoMetadata.Id.Value;
        var invalid = unexpectedTenant ? SpoObjectHandle.Write(entityId, Guid.CreateVersion7(), new SpoKeyValue(1))
            : "spo1." + Base64Url.EncodeToString(Encoding.UTF8.GetBytes($$"""["{{entityId:D}}",null,1]"""));

        var failure = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.GetObjectByHandleAsync(invalid));

        Assert.Equal(SpoObjectSpaceException.InvalidObjectHandle, failure.Code);
        Assert.DoesNotContain(invalid, failure.Message, StringComparison.Ordinal);
        Assert.Same(entity, await space.GetObjectByHandleAsync(valid));
    }

    [ConformanceFact]
    public void GetObjectByKeyRefusesAKeyOfAnotherType()
    {
        using var space = Open(Model());

        Assert.Throws<ArgumentException>(() => space.GetObjectByKey<ApIntItem>("seven"));
        Assert.Throws<ArgumentNullException>(() => space.GetObjectByKey<ApIntItem>(null!));
    }

    [ConformanceFact]
    public async Task ACancelledTokenStopsTheAsyncCallsBeforeTheyStart()
    {
        await using var space = Open(Model());
        space.CreateObject<ApIntItem>(1).Name = "kept";
        using var source = new CancellationTokenSource();
        await source.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.GetObjectByKeyAsync<ApIntItem>(2, source.Token));
        var type = typeof(ApIntItem);
        var filter = SpoFilter.FromLambda<ApIntItem>(item => item.Id == 2);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.GetObjectByKeyAsync(type, 2, source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.FindObjectAsync(type, filter, source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.EvaluateAsync(type, SpoAggregate.Count, null, filter, source.Token));
        var pending = Assert.Single(space.ModifiedObjects);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.GetObjectHandleAsync(pending, source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.GetObjectByHandleAsync(space.GetObjectHandle(pending), source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync(source.Token));

        // Nothing was written, the change is still pending and the next commit saves it.
        Assert.Equal(0, Count("ApIntItem"));
        await space.CommitChangesAsync();
        Assert.Equal(1, Count("ApIntItem"));
    }

    // ---- CommitChanges ----

    [ConformanceFact]
    public void CommitChangesInsertsUpdatesAndDeletes()
    {
        var model = Model();
        using var space = Open(model);
        var kept = space.CreateObject<ApIntItem>(1);
        kept.Name = "first";
        var removed = space.CreateObject<ApCounted>();
        space.CommitChanges();
        Assert.Equal(1, Count("ApIntItem"));
        Assert.Equal(1, Count("ApCounted"));

        kept.Name = "second";
        space.Delete(removed); // a lite class: a real DELETE
        space.CommitChanges();

        Assert.Equal("second", Db.Scalar("SELECT \"Name\" FROM \"ApIntItem\""));
        Assert.Equal(0, Count("ApCounted"));
        // A commit with nothing pending writes nothing and is no error.
        space.CommitChanges();
    }

    [ConformanceFact]
    public async Task CommitChangesAsyncInsertsUpdatesAndDeletes()
    {
        var model = Model();
        await using var space = Open(model);
        var kept = space.CreateObject<ApIntItem>(1);
        kept.Name = "first";
        var removed = space.CreateObject<ApCounted>();
        await space.CommitChangesAsync();
        Assert.Equal(1, Count("ApIntItem"));
        Assert.Equal(1, Count("ApCounted"));

        kept.Name = "second";
        space.Delete(removed);
        await space.CommitChangesAsync(CancellationToken.None);

        Assert.Equal("second", Db.Scalar("SELECT \"Name\" FROM \"ApIntItem\""));
        Assert.Equal(0, Count("ApCounted"));
    }

    [ConformanceFact]
    public async Task TheAsyncQueryTerminalsRunWithoutAToken()
    {
        var model = Model();
        await using var space = Open(model);
        space.CreateObject<ApIntItem>(1).Name = "a";
        space.CreateObject<ApIntItem>(2).Name = "b";
        await space.CommitChangesAsync();

        Assert.Equal(2, (await space.Query<ApIntItem>().ToListAsync()).Count);
        Assert.Equal(2, await space.Query<ApIntItem>().CountAsync());
        Assert.Equal("b", (await space.Query<ApIntItem>().FirstAsync(i => i.Name == "b")).Name);
        Assert.Null(await space.Query<ApIntItem>().FirstOrDefaultAsync(i => i.Name == "c"));
        Assert.True(await space.Query<ApIntItem>().AnyAsync());
        Assert.Equal(3, await space.Query<ApIntItem>().SumAsync(i => i.Id));
        Assert.Equal(2, await space.Query<ApIntItem>().MaxAsync(i => i.Id));

        var type = typeof(ApIntItem);
        var filter = SpoFilter.FromLambda<ApIntItem>(item => item.Name == "b");
        var byKey = Assert.IsType<ApIntItem>(await space.GetObjectByKeyAsync(type, 2));
        Assert.Equal("b", byKey.Name);
        Assert.Same(byKey, await space.FindObjectAsync(type, filter));
        Assert.Same(byKey, await space.GetObjectByKeyAsync<ApIntItem>(2));
        Assert.Same(byKey, await space.FindObjectAsync<ApIntItem>(filter));
        Assert.Same(byKey, await space.FindObjectAsync((ApIntItem item) => item.Name == "b"));
        Assert.Equal(1, Assert.IsType<int>(await space.EvaluateAsync(type, SpoAggregate.Count, null, filter)));
    }

    // ---- CreateObject(Type) ----

    [ConformanceFact]
    public void CreateObjectByTypeReturnsATrackedNewObjectAfterOneAfterConstruction()
    {
        var model = Model();
        Guid id;
        using (var space = Open(model))
        {
            var created = space.CreateObject(typeof(ApCounted));

            var counted = Assert.IsType<ApCounted>(created);
            Assert.Equal(1, counted.Constructed);
            Assert.True(counted.HadKeyAtConstruction);
            Assert.Equal("constructed", counted.Name);
            id = counted.Id;
            Assert.Equal(7, id.Version);
            // Tracked: the identity map returns it, and the commit inserts it.
            Assert.Same(counted, space.GetObjectByKey<ApCounted>(id));
            space.CommitChanges();
            Assert.Equal(1, counted.Constructed);
        }

        using var read = Open(model);
        Assert.Equal("constructed", read.GetObjectByKey<ApCounted>(id)!.Name);
    }

    [ConformanceFact]
    public void CreateObjectByTypeOutsideTheModelIsRefused()
    {
        using var space = Open(Model());

        Assert.Equal("SPO1008", Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject(typeof(NotAnEntity))).Code);
        Assert.Equal("SPO1008", Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject(typeof(ApOutsider))).Code);
        Assert.Equal("SPO1008", Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject(typeof(string))).Code);
        Assert.Throws<ArgumentNullException>(() => space.CreateObject(null!));
        space.CommitChanges();
    }

    [ConformanceFact]
    public void CreateObjectByTypeWithAStringKeyNeedsTheKey()
    {
        using var space = Open(Model());

        // The same rule as CreateObject<T>(): a string key cannot be made up.
        Assert.Equal("SPO1065", Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject(typeof(ApTextItem))).Code);
    }

    // ---- Query<T> is checked against the model at the call ----

    [ConformanceFact]
    public void QueryOfAClassOutsideTheModelFailsAtTheCallAndNamesOnlyTheType()
    {
        using var space = Open(Model());

        var plain = Assert.Throws<SpoObjectSpaceException>(() => space.Query<ApOutsider>());
        Assert.Equal("SPO1088", plain.Code);
        Assert.Equal(SpoObjectSpaceException.NotQueryable, plain.Code);
        Assert.Contains("'ApOutsider'", plain.Message, StringComparison.Ordinal);
        Assert.Null(plain.Key);

        Assert.Equal("SPO1088", Assert.Throws<SpoObjectSpaceException>(() => space.Query<string>()).Code);
        // An entity class of another model is as unknown as a plain class.
        Assert.Equal("SPO1088", Assert.Throws<SpoObjectSpaceException>(() => space.Query<NotAnEntity>()).Code);
    }

    [ConformanceTheory]
    [InlineData("en", "The type 'ApOutsider' is not a queryable type of this model.")]
    [InlineData("de", "Der Typ 'ApOutsider' ist kein abfragbarer Typ dieses Modells.")]
    [InlineData("es", "El tipo 'ApOutsider' no es un tipo consultable de este modelo.")]
    [InlineData("hr", "Tip 'ApOutsider' nije tip ovog modela nad kojim se može postaviti upit.")]
    public void TheNotQueryableMessageIsLocalized(string culture, string expected)
    {
        using var space = Open(Model());
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
        try
        {
            Assert.Equal(expected, Assert.Throws<SpoObjectSpaceException>(() => space.Query<ApOutsider>()).Message);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    // ---- Dispose ----

    [ConformanceFact]
    public async Task AwaitUsingClosesTheConnectionThroughItsAsyncPath()
    {
        var closes = new List<bool>();
        var model = new SpoModelBuilder().AddModule<ApiModule>().Build(CommitFaultProvider.Wrap(NewProvider(), onDispose: closes.Add));

        await using (var space = Open(model))
        {
            space.CreateObject<ApIntItem>(1).Name = "a";
            await space.CommitChangesAsync();
        }

        // One close, the async one; no sync close anywhere.
        Assert.Equal([true], closes);
    }

    [ConformanceFact]
    public void UsingClosesTheConnectionThroughItsSyncPathAndASecondDisposeDoesNothing()
    {
        var closes = new List<bool>();
        var model = new SpoModelBuilder().AddModule<ApiModule>().Build(CommitFaultProvider.Wrap(NewProvider(), onDispose: closes.Add));

        var space = Open(model);
        space.Dispose();
        space.Dispose();

        Assert.Equal([false], closes);
        Assert.Throws<ObjectDisposedException>(() => space.CommitChanges());
    }

    [ConformanceFact]
    public async Task DisposingWithUncommittedChangesWritesNothing()
    {
        var model = Model();
        await using (var seed = Open(model))
        {
            seed.CreateObject<ApIntItem>(1).Name = "stored";
            await seed.CommitChangesAsync();
        }

        await using (var space = Open(model))
        {
            space.CreateObject<ApIntItem>(2).Name = "new";
            (await space.GetObjectByKeyAsync<ApIntItem>(1))!.Name = "changed";
        }

        using (var space = Open(model))
        {
            space.CreateObject<ApIntItem>(3).Name = "new";
            space.Delete(space.GetObjectByKey<ApIntItem>(1)!);
        }

        Assert.Equal(1, Count("ApIntItem"));
        Assert.Equal("stored", Db.Scalar("SELECT \"Name\" FROM \"ApIntItem\""));
        using var read = Open(model);
        Assert.NotNull(read.GetObjectByKey<ApIntItem>(1));
    }

    [ConformanceFact]
    public async Task AfterDisposeAsyncEveryCallThrowsObjectDisposedException()
    {
        var space = Open(Model());
        await space.DisposeAsync();
        await space.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => space.GetObjectByKey<ApIntItem>(1));
        Assert.Throws<ObjectDisposedException>(() => space.CreateObject(typeof(ApIntItem)));
        Assert.Throws<ObjectDisposedException>(() => space.Query<ApIntItem>());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => space.CommitChangesAsync());
    }
}
