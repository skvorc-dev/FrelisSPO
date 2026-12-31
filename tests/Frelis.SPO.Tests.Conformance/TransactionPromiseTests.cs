using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Promises of the transaction and retry guides (site/transactions.md, site/resilience.md).</summary>
public abstract class TransactionPromiseTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static Person NewPerson(ISpoObjectSpace space, string name)
    {
        var person = space.CreateObject<Person>();
        (person.Name, person.Joined) = (name, DateTimeOffset.UnixEpoch);
        return person;
    }

    // "A transaction block that asks for it ... runs the block again" also after a connection that was lost, not only after a lock error.
    [ConformanceFact]
    public void ABlockThatAsksForRetriesRunsAgainAfterATransientError()
    {
        var model = new SpoModelBuilder().AddModule<TransactionModule>().Build(NewProvider());
        using var space = Open(model);
        var runs = 0;

        space.ExecuteInTransaction(scope =>
        {
            runs++;
            NewPerson(space, "attempt " + scope.Attempt);
            space.CommitChanges();
            if (scope.Attempt == 1)
                throw new SpoTransientException();
        }, new SpoTransactionOptions { Retries = 1 });

        Assert.Equal(2, runs);
        Assert.Equal("attempt 2", Assert.Single(space.Query<Person>().ToList()).Name);
        Assert.False(space.IsModified);
    }

    // "A streamed read is not retried at all: once it has handed a row to your code, running it again would repeat rows."
    [ConformanceFact]
    public async Task AStreamedReadThatFailsAfterARowIsNotRunAgain()
    {
        var definition = new SpoModelBuilder().AddModule<TransactionModule>().Define();
        var disposals = new List<bool>();
        var provider = CommitFaultProvider.Wrap(Db.CreateProvider(), onDispose: disposals.Add);
        provider.RefuseOverlappingReads = true;
        var rowsAsked = 0;
        var armed = false;
        provider.OnStreamRow = () =>
        {
            if (armed && ++rowsAsked >= 2)
                throw new SpoTransientException();
        };
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.RetryOnTransientError(3, TimeSpan.FromMilliseconds(1))));
        Guid lastKey;
        using (var seed = factory.CreateObjectSpace())
        {
            NewPerson(seed, "a");
            NewPerson(seed, "b");
            lastKey = NewPerson(seed, "c").Id;
            seed.CommitChanges();
        }
        disposals.Clear();

        var seen = new List<string>();
        using (var space = factory.CreateObjectSpace())
        {
            armed = true;
            Assert.Throws<SpoTransientException>(() =>
            {
                foreach (var person in space.Query<Person>().OrderBy(p => p.Name).AsEnumerable())
                    seen.Add(person.Name);
            });
            Assert.Equal(["a"], seen);
            Assert.Equal(2, rowsAsked);

            armed = false;
            Assert.Equal("c", space.GetObjectByKey<Person>(lastKey)?.Name);
            Assert.Empty(disposals);
        }
        Assert.Equal([false], disposals);

        rowsAsked = 0;
        seen.Clear();
        await using (var again = factory.CreateObjectSpace())
        {
            armed = true;
            await Assert.ThrowsAsync<SpoTransientException>(async () =>
            {
                await foreach (var person in again.Query<Person>().OrderBy(p => p.Name).AsAsyncEnumerable())
                    seen.Add(person.Name);
            });
            Assert.Equal(["a"], seen);
            Assert.Equal(2, rowsAsked);

            armed = false;
            Assert.Equal("c", (await again.GetObjectByKeyAsync<Person>(lastKey))?.Name);
            Assert.Equal([false], disposals);
        }
        Assert.Equal([false, true], disposals);
    }

    // "Isolation and Retries are refused there (SPO1111): Frelis SPO did not start that transaction."
    [ConformanceFact]
    public void RetriesAreRefusedInsideTheApplicationsTransaction()
    {
        var model = new SpoModelBuilder().AddModule<TransactionModule>().Build(NewProvider());
        Open(model).Dispose();
        CheckSchemaOnApplicationConnection(model);
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        using var space = app.OpenObjectSpace(model, inTransaction: true);
        var ran = false;

        var error = Assert.Throws<SpoObjectSpaceException>(() =>
            space.ExecuteInTransaction(_ => ran = true, new SpoTransactionOptions { Retries = 1 }));

        Assert.Equal("SPO1111", error.Code);
        Assert.False(ran);
        app.Rollback();
    }

    // "A row that was deleted meanwhile is still SPO1017. A row another writer soft-deleted takes the value."
    [ConformanceFact]
    public void AnUnversionedUpdateOfADeletedRowIsAConflictAndOfASoftDeletedRowIsWritten()
    {
        var model = new SpoModelBuilder().AddModule<NotVersionedModule>().Build(NewProvider());
        Guid soft, gone;
        using (var seed = Open(model))
        {
            var first = seed.CreateObject<NvPage>();
            var second = seed.CreateObject<NvPage>();
            seed.CommitChanges();
            (soft, gone) = (first.Id, second.Id);
        }
        using var counter = Open(model);
        var softPage = counter.GetObjectByKey<NvPage>(soft)!;
        var gonePage = counter.GetObjectByKey<NvPage>(gone)!;
        using (var other = Open(model))
        {
            other.Delete(other.GetObjectByKey<NvPage>(soft)!);
            other.CommitChanges();
        }
        Db.Execute($"DELETE FROM \"{nameof(NvPage)}\" WHERE \"Id\" = {Db.GuidLiteral(gone)}");

        softPage.Views = 5;
        counter.CommitChanges();
        Assert.Equal(5, Convert.ToInt32(Db.Scalar($"SELECT \"Views\" FROM \"{nameof(NvPage)}\" WHERE \"Id\" = {Db.GuidLiteral(soft)}"), System.Globalization.CultureInfo.InvariantCulture));

        gonePage.Views = 6;
        Assert.Equal("SPO1017", Assert.Throws<SpoConcurrencyException>(() => counter.CommitChanges()).Code);
    }
}
