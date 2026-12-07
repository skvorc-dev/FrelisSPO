using System.Diagnostics.Metrics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// A batch that fails in a way the rows cannot explain (card P1.F6.10), made deterministic by a provider wrapper that fails a statement of two or more
/// rows once. Runs on a provider that can build the errors a database raises; the real failures run in <see cref="BatchFailureTests"/>.
/// </summary>
public abstract class BatchFaultTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<string> statements = [];
    private Action<string, int>? fault;

    /// <summary>An error about one row: a unique violation as the provider's driver raises it.</summary>
    protected abstract Exception RowError();

    /// <summary>An error that is not about a row: a lock that timed out.</summary>
    protected abstract Exception LockError();

    private ISpoObjectSpaceFactory Factory()
    {
        var definition = new SpoModelBuilder().AddModule<BatchedInsertModule>().Define();
        var provider = CommitFaultProvider.Wrap(Db.CreateProvider(), onRows: (kind, count) =>
        {
            statements.Add($"{kind}:{count}");
            fault?.Invoke(kind, count);
        });
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.BatchSize = 100));
    }

    private void FailOnce(string kind, Func<Exception> error)
    {
        var raised = false;
        fault = (k, count) =>
        {
            if (raised || k != kind || count < 2)
                return;
            raised = true;
            throw error();
        };
    }

    private static void AddRows(ISpoObjectSpace space, int count, int firstKey = 1)
    {
        for (var i = 0; i < count; i++)
            space.CreateObject<BiRow>(firstKey + i).Name = "row " + i;
    }

    [ConformanceFact]
    public void AFailedInsertBatchWhoseRowsAllPassAloneIsRolledBackAndFailsClosed()
    {
        using var factory = Factory();
        using var space = factory.CreateObjectSpace();
        AddRows(space, 10);
        FailOnce("insert", RowError);
        var before = SpoBatchInconsistentException.Count;
        var passed = 0L;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == SpoMetrics.MeterName && instrument.Name == "spo.batch.reruns.passed")
                    l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref passed, value));
        listener.Start();

        var error = Assert.Throws<SpoBatchInconsistentException>(() => space.CommitChanges());

        Assert.Equal(1, passed);
        Assert.Equal("SPO1290", error.Code);
        Assert.Equal(typeof(BiRow).FullName, error.Entity);
        Assert.Equal(8, error.Rows);
        Assert.Equal(before + 1, SpoBatchInconsistentException.Count);
        Assert.Equal(["insert:8", "insert:1", "insert:1", "insert:1", "insert:1", "insert:1", "insert:1", "insert:1", "insert:1"], statements);
        using (var check = factory.CreateObjectSpace())
            Assert.Equal(0, check.Query<BiRow>().Count()); // nothing was written
        // The objects stay tracked and changed: the save can be repeated, and now it works.
        Assert.Equal(10, space.ModifiedObjects.Count);
        Assert.Equal(10, space.CommitChanges().Inserted.Count);
    }

    [ConformanceFact]
    public void AFailedUpdateBatchWhoseRowsAllPassAloneIsRolledBackAndFailsClosed()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            for (var i = 0; i < 20; i++)
                seed.CreateObject<BiNote>("note " + i).Name = "old";
            seed.CommitChanges();
        }

        using var space = factory.CreateObjectSpace();
        foreach (var note in space.Query<BiNote>().ToList())
            note.Name = "new";
        statements.Clear();
        FailOnce("update", RowError);

        var error = Assert.Throws<SpoBatchInconsistentException>(() => space.CommitChanges());

        Assert.Equal(16, error.Rows);
        Assert.Equal("update:16", statements[0]);
        Assert.Equal(16, statements.Skip(1).Count(s => s == "update:1"));
        using (var check = factory.CreateObjectSpace())
            Assert.All(check.Query<BiNote>().ToList(), n => Assert.Equal(("old", 1L), (n.Name, n.Version))); // the single updates of the re-run were rolled back
        Assert.Equal(20, space.CommitChanges().Updated.Count);
    }

    [ConformanceFact]
    public void ALockErrorOrAnUnknownErrorInABatchIsRaisedAtOnceAndNeverRerun()
    {
        foreach (var error in new Func<Exception>[] { LockError, () => new InvalidOperationException("the connection was lost") })
        {
            statements.Clear();
            using var factory = Factory();
            using var space = factory.CreateObjectSpace();
            AddRows(space, 10, firstKey: 100 * (statements.Count + 1));
            FailOnce("insert", error);

            var thrown = Assert.ThrowsAny<Exception>(() => space.CommitChanges());

            Assert.IsNotType<SpoBatchInconsistentException>(thrown);
            Assert.Equal(["insert:8"], statements); // the batch only: no row ran again
        }
    }

    [ConformanceFact]
    public void ARowErrorOfAnUpdateBatchIsNotRerunEitherWhenItIsALockError()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            for (var i = 0; i < 20; i++)
                seed.CreateObject<BiNote>("note " + i).Name = "old";
            seed.CommitChanges();
        }

        using var space = factory.CreateObjectSpace();
        foreach (var note in space.Query<BiNote>().ToList())
            note.Name = "new";
        statements.Clear();
        FailOnce("update", LockError);

        var thrown = Assert.ThrowsAny<Exception>(() => space.CommitChanges());

        Assert.IsNotType<SpoBatchInconsistentException>(thrown);
        Assert.Equal(["update:16"], statements);
    }

    [ConformanceFact]
    public void AnInconsistentBatchInsideABlockLeavesTheBlockUsableWithItsEarlierWrites()
    {
        using var factory = Factory();
        using var space = factory.CreateObjectSpace();
        space.ExecuteInTransaction(_ =>
        {
            AddRows(space, 3, firstKey: 1_000);
            space.CommitChanges();

            AddRows(space, 10);
            FailOnce("insert", RowError);
            Assert.Throws<SpoBatchInconsistentException>(() => space.CommitChanges());

            Assert.Equal(10, space.CommitChanges().Inserted.Count); // the same objects, saved again
        });

        using var check = factory.CreateObjectSpace();
        Assert.Equal(13, check.Query<BiRow>().Count());
    }
}
