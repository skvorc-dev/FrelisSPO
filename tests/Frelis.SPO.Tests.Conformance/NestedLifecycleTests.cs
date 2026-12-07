using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The life of a nested ObjectSpace (card P1.F5b.3, D-82, D-81, D-29): disposal, one thread for the whole tree, cancellation across it,
/// and <c>Rollback</c>, <c>ReloadObject</c> and <c>Refresh</c> in a child, which never touch the parent.
/// </summary>
public abstract class NestedLifecycleTests : ConformanceTests
{
    private readonly bool _remote;
    private readonly List<string> _statements = [];
    private Action? _onQuery;
    private Action? _afterCommit;

    protected NestedLifecycleTests(ProviderFixture fixture) : base(fixture)
    {
        _remote = fixture.IsRemote;
        NcScript.Reset();
    }

    private SpoModel Model() => new SpoModelBuilder().AddModule<NestedCommitModule>().Build(CommitFaultProvider.Wrap(
        NewProvider(),
        afterCommit: () => _afterCommit?.Invoke(),
        onQuery: query =>
        {
            _statements.Add("query " + query.Table.Name);
            _onQuery?.Invoke();
        },
        onBegin: () => _statements.Add("begin"),
        onWrite: write => _statements.Add("write " + write)));

    private sealed record Seeded(Guid First, Guid Second);

    private Seeded Seed(SpoModel model)
    {
        using var space = Open(model);
        var first = space.CreateObject<NcInvoice>();
        (first.Number, first.Total) = ("A-1", 1);
        var second = space.CreateObject<NcInvoice>();
        (second.Number, second.Total) = ("A-2", 1);
        var line = space.CreateObject<NcLine>();
        (line.Name, line.Invoice) = ("first line", first);
        space.CommitChanges();
        _statements.Clear();
        return new(first.Id, second.Id);
    }

    private static NcInvoice Get(ISpoObjectSpace space, Guid id) => space.GetObjectByKey<NcInvoice>(id)!;

    private static int Children(ISpoObjectSpace space) => ((SpoObjectSpace)space).OpenChildren;

    private static string CodeOf(Action call) => Assert.Throws<SpoObjectSpaceException>(call).Code;

    // The call of another thread, run to its end while this one waits.
    private static string? OnAnotherThread(Action call)
    {
        string? code = null;
        var thread = new Thread(() =>
        {
            try
            {
                call();
            }
            catch (SpoObjectSpaceException refused)
            {
                code = refused.Code;
            }
        });
        thread.Start();
        thread.Join();
        return code;
    }

    // ---- Disposal ----

    [ConformanceFact]
    public void DisposingAChildDiscardsItsChangesAndLeavesTheParentsList()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        var child = parent.CreateNestedObjectSpace();
        using var sibling = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(invoice);
        copy.Total = 5;
        Assert.Equal(2, Children(parent));

        child.Dispose();
        child.Dispose(); // a second dispose does nothing

        Assert.Equal(1, Children(parent));
        Assert.Throws<ObjectDisposedException>(() => child.Query<NcInvoice>().ToList());
        Assert.Throws<ObjectDisposedException>(() => child.CommitChanges());
        Assert.Throws<ObjectDisposedException>(() => child.CreateNestedObjectSpace());
        Assert.Equal(1, invoice.Total);
        Assert.False(parent.IsModified);
        Assert.Equal(1, Get(sibling, data.First).Total);
    }

    [ConformanceFact]
    public async Task DisposingAParentDisposesItsChildrenOfEveryLevel()
    {
        var model = Model();
        var data = Seed(model);
        var parent = Open(model);
        var child = parent.CreateNestedObjectSpace();
        var grand = child.CreateNestedObjectSpace();
        var other = parent.CreateNestedObjectSpace();
        var copy = grand.GetObject(Get(parent, data.First));

        await parent.DisposeAsync();

        foreach (var space in new[] { child, grand, other })
        {
            Assert.Throws<ObjectDisposedException>(() => space.Query<NcInvoice>().ToList());
            Assert.Throws<ObjectDisposedException>(() => space.GetObjectByKey<NcInvoice>(data.First));
            Assert.Throws<ObjectDisposedException>(() => space.Rollback());
            Assert.Equal(0, Children(space));
            space.Dispose(); // disposed already: nothing happens
        }
        Assert.Equal(0, Children(parent));
        Assert.Equal("A-1", copy.Number);
    }

    [ConformanceFact]
    public void DisposingAChildDisposesItsOwnChildrenAndLeavesTheParentUsable()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var child = parent.CreateNestedObjectSpace();
        var grand = child.CreateNestedObjectSpace();

        child.Dispose();

        Assert.Throws<ObjectDisposedException>(() => grand.Query<NcInvoice>().ToList());
        Assert.Equal(0, Children(parent));
        Assert.Equal(2, parent.Query<NcInvoice>().Count());
        Assert.NotNull(Get(parent, data.First));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference UseAndDisposeAChild(ISpoObjectSpace parent, Guid id)
    {
        var child = parent.CreateNestedObjectSpace();
        child.GetObject(Get(parent, id)).Total = 5;
        child.CommitChanges();
        child.Dispose();
        return new WeakReference(child);
    }

    [ConformanceFact]
    public void ADisposedChildIsNotKeptAliveByItsParent()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);

        var child = UseAndDisposeAChild(parent, data.First);
        for (var i = 0; i < 5 && child.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(child.IsAlive);
        Assert.Equal(0, Children(parent));
    }

    [ConformanceFact]
    public void AChildOfADiscardedObjectSpaceIsRefused()
    {
        if (_remote)
            return; // the fault is injected into the connection a remote client does not have
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var child = parent.CreateNestedObjectSpace();
        Get(parent, data.First).Total = 5;
        _afterCommit = () => throw new IOException("lost");
        Assert.Throws<SpoCommitUncertainException>(() => parent.CommitChanges());

        Assert.Equal(SpoObjectSpaceException.Discarded, CodeOf(() => parent.CreateNestedObjectSpace()));
        Assert.Equal(SpoObjectSpaceException.Discarded, CodeOf(() => child.Query<NcInvoice>().ToList()));
        Assert.Equal(SpoObjectSpaceException.Discarded, CodeOf(() => child.CommitChanges()));
        child.Dispose();
    }

    // ---- One thread for the whole tree ----

    [ConformanceFact]
    public void ACallOnTheTreeFromAnotherThreadWhileACallRunsIsRefused()
    {
        var model = Model();
        _ = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        using var sibling = parent.CreateNestedObjectSpace();
        var codes = new List<string?>();

        _onQuery = () =>
        {
            _onQuery = null;
            codes.Add(OnAnotherThread(() => child.Query<NcInvoice>().ToList()));
            codes.Add(OnAnotherThread(() => child.CreateObject<NcLine>()));
        };
        _ = parent.Query<NcInvoice>().ToList();
        _onQuery = () =>
        {
            _onQuery = null;
            codes.Add(OnAnotherThread(() => parent.CreateObject<NcLine>()));
            codes.Add(OnAnotherThread(() => sibling.Rollback()));
        };
        _ = child.Query<NcInvoice>().ToList();

        Assert.Equal(Enumerable.Repeat(SpoObjectSpaceException.ConcurrentUse, 4), codes);
        _ = child.CreateObject<NcLine>(); // the tree is free again
        _ = parent.CreateObject<NcLine>();
    }

    [ConformanceFact]
    public void AHookOfTheParentMayUseAChildAsItMayUseItsOwnSpaceButNotCommitIt()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(Get(parent, data.Second));
        copy.Total = 7;
        Get(parent, data.First).Total = 5;
        SpoObjectSpaceException? refused = null;
        var read = 0;
        parent.Committing += (_, _) =>
        {
            read = child.Query<NcInvoice>().ToList().Count;
            child.CreateObject<NcLine>().Name = "from the hook";
            refused = Assert.Throws<SpoObjectSpaceException>(() => child.CommitChanges());
            Assert.Equal(SpoObjectSpaceException.HookCallRefused, CodeOf(() => child.Rollback()));
            Assert.Equal(SpoObjectSpaceException.HookCallRefused, CodeOf(() => child.Dispose()));
        };

        parent.CommitChanges();

        Assert.Equal(2, read);
        Assert.Equal(SpoObjectSpaceException.HookCallRefused, refused!.Code);
        Assert.Contains("CommitChanges", refused.Message);
        Assert.Equal(7, copy.Total);
        Assert.Equal(2, child.ModifiedObjects.Count);
        child.CommitChanges(); // behind the parent's commit it may
    }

    [ConformanceFact]
    public void ACommitOfTheParentFromAHookOfTheChildsCommitIsRefused()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        child.GetObject(Get(parent, data.First)).Total = 5;
        var codes = new List<string>();
        child.Committing += (_, _) =>
        {
            codes.Add(CodeOf(() => parent.CommitChanges()));
            _ = parent.Query<NcInvoice>().ToList(); // reading is allowed, as for the child itself
        };

        child.CommitChanges();

        Assert.Equal([SpoObjectSpaceException.HookCallRefused], codes);
    }

    [ConformanceFact]
    public void AStreamInAHookIsRefusedAlsoOnAnotherObjectSpaceOfTheTree()
    {
        if (_remote)
            return; // a remote ObjectSpace does not stream
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        Get(parent, data.First).Total = 5;
        var codes = new List<string>();
        parent.Committing += (_, _) => codes.Add(CodeOf(() => _ = child.Query<NcInvoice>().AsEnumerable().ToList()));

        parent.CommitChanges();

        Assert.Equal([SpoObjectSpaceException.HookCallRefused], codes);
        Assert.Equal(2, child.Query<NcInvoice>().AsEnumerable().Count());
    }

    // ---- Cancellation ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOnTheParentCancelsAQueryRunningInAChild(bool grandchild)
    {
        var model = Model();
        _ = Seed(model);
        using var parent = Open(model);
        using var middle = parent.CreateNestedObjectSpace();
        using var deeper = middle.CreateNestedObjectSpace();
        var child = grandchild ? deeper : middle;
        _onQuery = () =>
        {
            _onQuery = null;
            parent.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => child.Query<NcInvoice>().Include(i => i.Lines).ToListAsync());

        // The cancel was for the call in flight only: neither space has one pending.
        Assert.Equal(2, parent.Query<NcInvoice>().ToList().Count);
        Assert.Equal(2, child.Query<NcInvoice>().Include(i => i.Lines).ToList().Count);
    }

    [ConformanceFact]
    public async Task ACallOfAChildInsideAParentsCallIsCancelledWithTheParentsToken()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        Get(parent, data.First).Total = 5;
        using var source = new CancellationTokenSource();
        var linked = false;
        parent.Committing += (_, _) =>
        {
            _onQuery = () =>
            {
                _onQuery = null;
                linked = child.CancellationToken.CanBeCanceled;
                source.Cancel();
            };
            _ = child.Query<NcInvoice>().Include(i => i.Lines).ToList();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => parent.CommitChangesAsync(source.Token));

        Assert.True(linked);
        Assert.True(parent.IsModified);
    }

    // ---- Rollback, reload and refresh in a child ----

    [ConformanceFact]
    public void RollbackInAChildLeavesTheParentAlone()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        invoice.Total = 3;
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(invoice);
        copy.Total = 5;
        child.CreateObject<NcLine>();
        child.Delete(child.GetObject(Get(parent, data.Second)));

        child.Rollback();

        Assert.Equal(3, copy.Total);
        Assert.False(child.IsModified);
        Assert.Equal(3, invoice.Total);
        Assert.Same(invoice, Assert.Single(parent.ModifiedObjects));
    }

    [ConformanceFact]
    public async Task ReloadObjectInAChildCopiesTheParentsCurrentValuesWithoutAStatement()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(invoice);
        copy.Note = "child";
        invoice.Total = 9;
        child.Delete(copy);
        var reloaded = 0;
        child.ObjectReloaded += (_, _) => reloaded++;
        _statements.Clear();

        await child.ReloadObjectAsync(copy);

        Assert.Empty(_statements);
        Assert.Equal((9, ""), (copy.Total, copy.Note));
        Assert.False(child.IsModified);
        Assert.False(child.IsObjectToDelete(copy));
        Assert.Equal(1, reloaded);
        // It starts from this moment: what the parent wrote before is no conflict any more.
        copy.Total = 10;
        child.CommitChanges();
        Assert.Equal(10, invoice.Total);
    }

    [ConformanceFact]
    public void ReloadObjectInAChildOfAnObjectTheParentDeletedIsRowGone()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(invoice);
        parent.Delete(invoice);

        Assert.Equal(SpoObjectSpaceException.ReloadRowGone, CodeOf(() => child.ReloadObject(copy)));
        Assert.Equal(SpoObjectSpaceException.NotTracked, CodeOf(() => child.IsModifiedObject(copy)));
    }

    [ConformanceFact]
    public void ReloadObjectInAChildOfARowOnlyItHoldsReadsTheDatabase()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        var copy = Get(child, data.First);
        using (var other = Open(model))
        {
            Get(other, data.First).Total = 4;
            other.CommitChanges();
        }

        child.ReloadObject(copy);

        Assert.Equal(4, copy.Total); // only the database has it
        Assert.Empty(parent.ModifiedObjects);
    }

    [ConformanceFact]
    public void RefreshInAChildCopiesAgainFromTheParentAndDropsWhatIsGoneThere()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = Get(parent, data.First);
        var second = Get(parent, data.Second);
        var parentNew = parent.CreateObject<NcInvoice>();
        using var child = parent.CreateNestedObjectSpace();
        var one = child.GetObject(first);
        var two = child.GetObject(second);
        var three = child.GetObject(parentNew);
        var created = child.CreateObject<NcLine>();
        one.Note = "child";
        first.Total = 6;
        parentNew.Total = 8;
        parent.Delete(second);
        _statements.Clear();

        child.Refresh();

        Assert.Empty(_statements);
        Assert.Equal((6, ""), (one.Total, one.Note));
        Assert.Equal(8, three.Total);
        Assert.False(child.IsModified);
        Assert.Equal(SpoObjectSpaceException.NotTracked, CodeOf(() => child.IsModifiedObject(two)));
        Assert.Equal(SpoObjectSpaceException.NotTracked, CodeOf(() => child.IsModifiedObject(created)));
        Assert.Equal(6, first.Total);
        Assert.Same(parentNew, parent.GetObject(three));
    }

    [ConformanceFact]
    public void TheParentMayRollBackRefreshAndCommitWithOpenChildren()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var child = parent.CreateNestedObjectSpace();
        invoice.Total = 3;
        var copy = child.GetObject(invoice);
        copy.Total = 5;

        parent.Rollback();
        parent.Refresh();
        invoice.Note = "committed";
        parent.CommitChanges();

        var error = Assert.Throws<SpoNestedConflictException>(() => child.CommitChanges());
        Assert.Contains(error.Conflicts, c => c.PropertyName == nameof(NcInvoice.Total));
        child.ReloadObject(copy);
        copy.Total = 5;
        child.CommitChanges();
        Assert.Equal((5, "committed"), (invoice.Total, invoice.Note));
    }
}
