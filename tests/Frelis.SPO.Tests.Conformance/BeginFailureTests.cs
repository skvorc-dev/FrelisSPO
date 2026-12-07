using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A BEGIN that fails or is cancelled: the ObjectSpace gives its connection back and opens another at its next call.</summary>
public abstract class BeginFailureTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private Action? _onBegin;
    private int _closed;

    private ISpoObjectSpaceFactory Factory()
    {
        var provider = CommitFaultProvider.Wrap(NewProvider(), onBegin: () => _onBegin?.Invoke(), onDispose: _ => Interlocked.Increment(ref _closed));
        var definition = new SpoModelBuilder().AddModule<GetByKeyCacheModule>().Define();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
    }

    // An ObjectSpace of a data layer with its connection open, and a new object to write.
    private static ISpoObjectSpace Opened(ISpoObjectSpaceFactory factory, int id)
    {
        var space = factory.CreateObjectSpace();
        Assert.Null(space.GetObjectByKey<GcInt>(id));
        space.CreateObject<GcInt>(id).Name = "written";
        return space;
    }

    private static bool IsOpened(ISpoObjectSpace space) => ((SpoObjectSpace)space).IsOpened;

    private static string? NameOf(ISpoObjectSpaceFactory factory, int id)
    {
        using var check = factory.CreateObjectSpace();
        return check.GetObjectByKey<GcInt>(id)?.Name;
    }

    [ConformanceFact]
    public void ARefusedBeginClosesTheConnectionAndTheNextCommitOpensAnother()
    {
        using var factory = Factory();
        using var space = Opened(factory, 1);
        var closed = _closed;
        _onBegin = () => throw new InvalidOperationException("BEGIN refused");

        Assert.ThrowsAny<Exception>(() => space.CommitChanges());

        Assert.False(IsOpened(space));
        Assert.Equal(closed + 1, _closed);
        _onBegin = null;
        space.CommitChanges();
        Assert.True(IsOpened(space));
        Assert.Equal("written", NameOf(factory, 1));
    }

    [ConformanceFact]
    public async Task ACancelledBeginClosesTheConnectionAndTheChangesStayPending()
    {
        using var factory = Factory();
        await using var space = Opened(factory, 2);
        using var cancel = new CancellationTokenSource();
        _onBegin = cancel.Cancel; // cancelled as the BEGIN is about to run

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync(cancel.Token));

        Assert.False(IsOpened(space));
        _onBegin = null;
        await space.CommitChangesAsync();
        Assert.Equal("written", NameOf(factory, 2));
    }

    [ConformanceFact]
    public void ABlockWhoseBeginFailsClosesTheConnection()
    {
        using var factory = Factory();
        using var space = Opened(factory, 3);
        _onBegin = () => throw new InvalidOperationException("BEGIN refused");

        Assert.ThrowsAny<Exception>(() => space.ExecuteInTransaction(_ => space.CommitChanges()));

        Assert.False(IsOpened(space));
        _onBegin = null;
        space.ExecuteInTransaction(_ => space.CommitChanges());
        Assert.Equal("written", NameOf(factory, 3));
    }

    [ConformanceFact]
    public void AnObjectSpaceThatWasHandedItsConnectionKeepsIt()
    {
        var provider = CommitFaultProvider.Wrap(NewProvider(), onBegin: () => _onBegin?.Invoke());
        var model = new SpoModelBuilder().AddModule<GetByKeyCacheModule>().Build(provider);
        using var space = Db.OpenObjectSpace(model);
        space.CreateObject<GcInt>(4).Name = "written";
        _onBegin = () => throw new InvalidOperationException("BEGIN refused");

        Assert.ThrowsAny<Exception>(() => space.CommitChanges());

        // It could open no other, so it stays usable on the one it has.
        Assert.True(IsOpened(space));
        _onBegin = null;
        space.CommitChanges();
    }
}
