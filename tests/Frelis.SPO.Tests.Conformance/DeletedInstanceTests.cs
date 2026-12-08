using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("c1a2b3c4-d5e6-4f7a-8b9c-0d1e2f3a4b51")]
public partial class DiTarget : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("c1a2b3c4-d5e6-4f7a-8b9c-0d1e2f3a4b52")]
public partial class DiChild : SPOBaseObject
{
    [SpoField(2)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    [SpoField(1), SpoAssociation("DiChild-Target")] public partial DiTarget? Target { get; set; }

    [SpoKeyOf(nameof(Target))] public partial Guid? TargetId { get; }
}

[SpoEntity("c1a2b3c4-d5e6-4f7a-8b9c-0d1e2f3a4b53")]
public partial class DiSoftItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("c1a2b3c4-d5e6-4f7a-8b9c-0d1e2f3a4b54")]
[SpoSoftDelete(false)]
public partial class DiHardItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class DeletedInstanceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [DiTarget.SpoMetadata, DiChild.SpoMetadata, DiSoftItem.SpoMetadata, DiHardItem.SpoMetadata];
}

public abstract class DeletedInstanceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 10, 14, 30, 0, TimeSpan.Zero));

    private SpoModel Model(TimeProvider? clock = null) =>
        new SpoModelBuilder().AddModule<DeletedInstanceModule>().UseTimeProvider(clock ?? _time).Build(NewProvider());

    [ConformanceFact]
    public void UntrackedGuidTargetLinkedFromTrackedObjectUsesModelTimeProvider()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);

        var child = space.CreateObject<DiChild>();
        child.Label = "tracked-child";
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        var target = new DiTarget { Name = "untracked-target" };
#pragma warning restore SPO0047

        Assert.Equal(Guid.Empty, target.Id);
        Assert.Null(child.TargetId);

        // Linking untracked target from tracked child uses model's TimeProvider
        child.Target = target;

        Assert.NotEqual(Guid.Empty, target.Id);
        var bytes = target.Id.ToByteArray(bigEndian: true);
        var unixMs = ((long)bytes[0] << 40) | ((long)bytes[1] << 32) | ((long)bytes[2] << 24) | ((long)bytes[3] << 16) | ((long)bytes[4] << 8) | bytes[5];
        Assert.Equal(_time.Now.ToUnixTimeMilliseconds(), unixMs);

        // Child foreign key equals target.Id
        Assert.Equal(target.Id, child.TargetId);

        // An object made with new is never tracked; the row comes from an object created here with the key the link holds.
        Assert.Null(target.SpoOwner);
        var stored = space.CreateObject<DiTarget>(target.Id);
        stored.Name = "untracked-target";
        Assert.Same(stored, space.GetObjectByKey<DiTarget>(target.Id));

        space.CommitChanges();

        using var verify = model.OpenObjectSpace(Db);
        var loadedTarget = verify.GetObjectByKey<DiTarget>(target.Id);
        Assert.NotNull(loadedTarget);
        Assert.Equal("untracked-target", loadedTarget.Name);

        var loadedChild = verify.GetObjectByKey<DiChild>(child.Id);
        Assert.NotNull(loadedChild);
        Assert.Equal(target.Id, loadedChild.TargetId);
    }

    [ConformanceFact]
    public void UntrackedGuidTargetAndLinkingObjectBothUntrackedUsesSystemClock()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        var target = new DiTarget { Name = "untracked-target" };
        var child = new DiChild { Label = "untracked-child" };
#pragma warning restore SPO0047

        Assert.Equal(Guid.Empty, target.Id);

        // Neither object belongs to an ObjectSpace
        child.Target = target;

        var after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Assert.NotEqual(Guid.Empty, target.Id);
        Assert.Equal(target.Id, child.TargetId);

        var bytes = target.Id.ToByteArray(bigEndian: true);
        var unixMs = ((long)bytes[0] << 40) | ((long)bytes[1] << 32) | ((long)bytes[2] << 24) | ((long)bytes[3] << 16) | ((long)bytes[4] << 8) | bytes[5];
        Assert.InRange(unixMs, before - 1000, after + 1000);
    }

    [ConformanceFact]
    public void TheKeyOfASoftDeletedAndCommittedInstanceStaysTakenOnTheSameAndASecondSpace()
    {
        var model = Model();
        Guid id;
        DiSoftItem item;

        using (var space = model.OpenObjectSpace(Db))
        {
            item = space.CreateObject<DiSoftItem>();
            item.Name = "soft-1";
            space.CommitChanges();
            id = item.Id;

            space.Delete(item);
            space.CommitChanges();
            Assert.True(item.IsDeleted);

            // The instance left the ObjectSpace; a new object with its key cannot be inserted (SPO1071)
            Assert.Null(item.SpoOwner);
            var again = space.CreateObject<DiSoftItem>(id);
            var exSame = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());
            Assert.Equal(SpoObjectSpaceException.IdHeldByDeletedRow, exSame.Code);
            Assert.Equal("SPO1071", exSame.Code);

            // Without it the commit writes nothing
            space.Delete(again);
            space.CommitChanges();
        }

        // The same on a second ObjectSpace
        using (var second = model.OpenObjectSpace(Db))
        {
            second.CreateObject<DiSoftItem>(id);
            var exSecond = Assert.Throws<SpoObjectSpaceException>(() => second.CommitChanges());
            Assert.Equal("SPO1071", exSecond.Code);
        }

        // The database row stays as it was (is_deleted = true)
        var row = Db.Rows($"SELECT \"IsDeleted\" FROM \"DiSoftItem\" WHERE \"Id\" = {Db.GuidLiteral(id)}").Single();
        Assert.True(Db.ToBoolean(row[0]!));
    }

    [ConformanceFact]
    public void TheKeyOfAHardDeletedAndCommittedInstanceIsFreeAgain()
    {
        var model = Model();
        DiHardItem item;

        using (var space = model.OpenObjectSpace(Db))
        {
            item = space.CreateObject<DiHardItem>();
            item.Name = "hard-1";
            space.CommitChanges();
            var id = item.Id;

            space.Delete(item);
            space.CommitChanges();
            Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM \"DiHardItem\""));

            // A new object with the same key is inserted by the same space
            Assert.Null(item.SpoOwner);
            var again = space.CreateObject<DiHardItem>(id);
            again.Name = "hard-1";
            space.CommitChanges();
            Assert.Equal(1L, Db.Scalar("SELECT count(*) FROM \"DiHardItem\""));

            space.Delete(again);
            space.CommitChanges();
            Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM \"DiHardItem\""));
        }

        // And by a second space
        using (var second = model.OpenObjectSpace(Db))
        {
            second.CreateObject<DiHardItem>(item.Id).Name = "hard-1";
            second.CommitChanges();
            Assert.Equal(1L, Db.Scalar("SELECT count(*) FROM \"DiHardItem\""));
        }
    }

    [ConformanceFact]
    public async Task FailedOrCancelledSoftDeleteKeepsEntityTrackedUntilTheCommit()
    {
        var model = Model();
        await using var first = model.OpenObjectSpace(Db);
        var item = first.CreateObject<DiSoftItem>();
        item.Name = "cancelled";
        first.CommitChanges();

        first.Delete(item);

        using (var cts = new CancellationTokenSource())
        {
            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.CommitChangesAsync(cts.Token));
        }

        // Instance stays tracked in first space; not detached; IsDeleted in memory is false
        Assert.False(item.IsDeleted);

        await using var second = model.OpenObjectSpace(Db);
        // It still belongs to the first space, and the second does not track it
        Assert.Same(first, item.SpoOwner);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => second.Delete(item)).Code);

        // Failed save also leaves entity tracked in first space
        Db.Execute("ALTER TABLE \"DiSoftItem\" RENAME TO \"DiSoftItemMoved\"");
        try
        {
            Assert.ThrowsAny<Exception>(() => first.CommitChanges());
            Assert.Same(first, item.SpoOwner);
        }
        finally
        {
            Db.Execute("ALTER TABLE \"DiSoftItemMoved\" RENAME TO \"DiSoftItem\"");
        }

        // Now save succeeds and soft delete commits
        first.CommitChanges();
        Assert.True(item.IsDeleted);

        // After the successful commit the instance left its space, and its key stays with the deleted row
        Assert.Null(item.SpoOwner);
        await using var third = model.OpenObjectSpace(Db);
        third.CreateObject<DiSoftItem>(item.Id);
        var ex3 = Assert.Throws<SpoObjectSpaceException>(() => third.CommitChanges());
        Assert.Equal("SPO1071", ex3.Code);
    }
}
