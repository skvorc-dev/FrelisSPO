using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A versioned document with soft delete, an owner and a field the clerk may neither read nor write.</summary>
[SpoEntity("5b0a7c13-e2d4-4f68-9a31-6c8d1e47b905")]
public partial class SbDoc : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Owner { get => field; set => SetPropertyValue(nameof(Owner), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(3), SpoMaxLength(40)] public string Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); } = "";
}

/// <summary>A document without a version and without soft delete: its deletes are real DELETE statements.</summary>
[SpoEntity("c7d31f9e-84a2-4b06-b5e8-2f1a96d03c74")]
public partial class SbLite : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Owner { get => field; set => SetPropertyValue(nameof(Owner), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

public sealed class SecuredBatchModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SbDoc.SpoMetadata, SbLite.SpoMetadata];
}

/// <summary>
/// Writes of a class under a query filter, the write gate and field access (card P1.F6.3c): inserts, updates and deletes use the typed rows and the
/// batches, and enforce what the boxed way enforces. A filter that restricts updates and deletes keeps those writes on the boxed way, so the same
/// cases run through both and must end in the same state.
/// </summary>
public abstract class SecuredBatchTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    /// <summary>Reads show a user his own rows only; with <c>restrictWrites</c> an update and a delete are restricted the same way, which keeps them on the boxed way.</summary>
    private sealed class OwnRows(bool restrictWrites) : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context)
        {
            if (context.UserId == "admin" || (operation != SpoOperation.Read && !restrictWrites))
                return null;
            return type.ClrName == SbDoc.SpoMetadata.ClrName ? SpoFilter.FromLambda<SbDoc>(x => x.Owner == SpoFilterContext.UserId)
                : type.ClrName == SbLite.SpoMetadata.ClrName ? SpoFilter.FromLambda<SbLite>(x => x.Owner == SpoFilterContext.UserId) : null;
        }
    }

    private sealed class ClerkSeesNoSecrets : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            context.UserId == "clerk" && type.ClrName == SbDoc.SpoMetadata.ClrName && field.ClrName == "Secret" ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private ISpoObjectSpaceFactory Factory(int batchSize = 100, bool restrictWrites = false)
    {
        var definition = new SpoModelBuilder().AddModule<SecuredBatchModule>().UseTrace(trace).UseQueryFilter(new OwnRows(restrictWrites))
            .UseFieldAccess(new ClerkSeesNoSecrets()).Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.BatchSize = batchSize));
    }

    private static ISpoObjectSpace As(ISpoObjectSpaceFactory factory, string user) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = user) });

    private int Statements(SpoTraceOperation operation) =>
        trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart && e.Command?.Operation == operation);

    private static void Seed(ISpoObjectSpace space, string owner, int first, int docs, int lites, bool withSecret = true)
    {
        for (var i = 1; i <= docs; i++)
        {
            var doc = space.CreateObject<SbDoc>(first + i);
            (doc.Owner, doc.Title) = (owner, "t" + i);
            if (withSecret)
                doc.Secret = "s" + i;
        }
        for (var i = 1; i <= lites; i++)
        {
            var lite = space.CreateObject<SbLite>(first + i);
            (lite.Owner, lite.Title) = (owner, "l" + i);
        }
    }

    // Every row of the key range as admin (no filter, every field), without the offset of the range.
    private static List<string> Snapshot(ISpoObjectSpaceFactory factory, int first)
    {
        using var admin = As(factory, "admin");
        return
        [
            .. admin.Query<SbDoc>().ToList().Where(d => d.Id > first && d.Id <= first + 1_000)
                .OrderBy(d => d.Id).Select(d => $"doc {d.Id - first}|{d.Owner}|{d.Title}|{d.Secret}|v{d.Version}"),
            .. admin.Query<SbLite>().ToList().Where(l => l.Id > first && l.Id <= first + 1_000)
                .OrderBy(l => l.Id).Select(l => $"lite {l.Id - first}|{l.Owner}|{l.Title}"),
        ];
    }

    // One scenario for a layer: 100 documents and 60 plain rows inserted, then updated and deleted (a soft delete for the documents) in one commit.
    private (List<string> State, int[] Counts) Scenario(int batchSize, bool restrictWrites, int first)
    {
        using var factory = Factory(batchSize, restrictWrites);
        int inserted;
        using (var alice = As(factory, "alice"))
        {
            Seed(alice, "alice", first, 100, 60);
            inserted = alice.CommitChanges().Inserted.Count;
        }
        using var again = As(factory, "alice");
        foreach (var doc in again.Query<SbDoc>().ToList().Where(d => d.Id > first && d.Id <= first + 1_000))
        {
            if ((doc.Id - first) % 5 == 0)
                again.Delete(doc);
            else
                doc.Title = "new " + ((doc.Id - first) % 3);
        }
        foreach (var lite in again.Query<SbLite>().ToList().Where(l => l.Id > first && l.Id <= first + 1_000))
        {
            if ((lite.Id - first) % 4 == 0)
                again.Delete(lite);
            else
                lite.Title = "n" + ((lite.Id - first) % 7);
        }
        var result = again.CommitChanges();
        return (Snapshot(factory, first), [inserted, result.Updated.Count, result.Deleted.Count + result.Purged.Count]);
    }

    [ConformanceFact]
    public void SecuredWritesEndInTheSameStateTypedBatchedRowByRowAndOnTheBoxedWay()
    {
        var typedBatched = Scenario(100, restrictWrites: false, first: 1_000);
        var typedSingle = Scenario(1, restrictWrites: false, first: 3_000);
        var boxedBatched = Scenario(100, restrictWrites: true, first: 5_000);
        var boxedSingle = Scenario(1, restrictWrites: true, first: 7_000);

        Assert.Equal([160, 80 + 45, 20 + 15], typedBatched.Counts);
        Assert.Equal(80 + 45, typedBatched.State.Count);
        Assert.Equal(typedBatched.State, typedSingle.State);
        Assert.Equal(typedBatched.State, boxedBatched.State);
        Assert.Equal(typedBatched.State, boxedSingle.State);
        Assert.Equal(typedBatched.Counts, typedSingle.Counts);
        Assert.Equal(typedBatched.Counts, boxedBatched.Counts);
        Assert.Equal(typedBatched.Counts, boxedSingle.Counts);
    }

    [ConformanceFact]
    public void InsertsOfAClassUnderAQueryFilterAndFieldAccessGoInOneStatementPerBucket()
    {
        using var factory = Factory();
        using var clerk = As(factory, "clerk");
        Seed(clerk, "clerk", 0, 100, 0, withSecret: false); // the clerk may not write the secret
        trace.Clear();

        Assert.Equal(100, clerk.CommitChanges().Inserted.Count);

        Assert.Equal(1, Statements(SpoTraceOperation.Insert)); // one multi-row statement, not 100
        Assert.Equal(100, Snapshot(factory, 0).Count);
    }

    [ConformanceFact]
    public void AFieldTheContextCannotWriteIsRefusedAndNothingIsWrittenWhateverTheBatchSize()
    {
        foreach (var batchSize in new[] { 1, 100 })
        {
            using var factory = Factory(batchSize);
            var first = batchSize * 10_000;
            using (var seed = As(factory, "alice"))
            {
                Seed(seed, "clerk", first, 100, 0);
                seed.CommitChanges();
            }
            var before = Snapshot(factory, first);

            using var clerk = As(factory, "clerk");
            var docs = clerk.Query<SbDoc>().ToList().Where(d => d.Id > first).OrderBy(d => d.Id).ToList();
            Assert.Equal(100, docs.Count);
            foreach (var doc in docs)
                doc.Title = "changed";
            docs[56].Secret = "forged"; // row 57 of 100
            var denied = Assert.Throws<SpoAccessDeniedException>(() => clerk.CommitChanges());

            Assert.Equal(SpoAccessDeniedException.FieldNotGranted, denied.ReasonCode);
            Assert.Equal(before, Snapshot(factory, first));
        }
    }

    [ConformanceFact]
    public void AWithheldFieldIsNeverWrittenByAnUpdateOfTheOthers()
    {
        using var factory = Factory();
        using (var seed = As(factory, "alice"))
        {
            Seed(seed, "clerk", 0, 100, 0);
            seed.CommitChanges();
        }
        using (var clerk = As(factory, "clerk"))
        {
            foreach (var doc in clerk.Query<SbDoc>().ToList())
                doc.Title = "edited " + doc.Id;
            Assert.Equal(100, clerk.CommitChanges().Updated.Count);
        }

        var state = Snapshot(factory, 0);
        Assert.Equal(100, state.Count);
        for (var i = 1; i <= 100; i++)
            Assert.Equal($"doc {i}|clerk|edited {i}|s{i}|v2", state[i - 1]);
    }

    [ConformanceFact]
    public void ARowChangedElsewhereInRow57Of100NamesThatRowAndNothingIsWritten()
    {
        foreach (var restrictWrites in new[] { false, true })
        {
            var first = restrictWrites ? 20_000 : 10_000;
            using var factory = Factory(100, restrictWrites);
            using (var seed = As(factory, "alice"))
            {
                Seed(seed, "alice", first, 100, 100);
                seed.CommitChanges();
            }
            var before = Snapshot(factory, first);

            using var docSpace = As(factory, "alice");
            using var liteSpace = As(factory, "alice");
            var docs = docSpace.Query<SbDoc>().ToList().Where(d => d.Id > first).ToList();
            var lites = liteSpace.Query<SbLite>().ToList().Where(l => l.Id > first).ToList();
            Assert.Equal((100, 100), (docs.Count, lites.Count));
            using (var admin = As(factory, "admin"))
            {
                admin.GetObjectByKey<SbDoc>(first + 57)!.Title = "moved on";
                admin.Delete(admin.GetObjectByKey<SbLite>(first + 57)!);
                admin.CommitChanges();
            }

            foreach (var doc in docs)
                doc.Title = "mine";
            var conflict = Assert.Throws<SpoConcurrencyException>(() => docSpace.CommitChanges());
            Assert.Equal(new SpoKeyValue(first + 57), conflict.Key);

            foreach (var lite in lites)
                liteSpace.Delete(lite);
            var missing = Assert.Throws<SpoObjectSpaceException>(() => liteSpace.CommitChanges());
            Assert.Equal(SpoObjectSpaceException.RowMissing, missing.Code);
            Assert.Equal(new SpoKeyValue(first + 57), missing.Key);

            // Only what admin did is in the database: nothing of either failed commit.
            var after = Snapshot(factory, first);
            Assert.DoesNotContain(after, row => row.Contains("mine", StringComparison.Ordinal));
            Assert.Equal(before.Count - 1, after.Count);
            Assert.Equal(1, after.Count(row => row.Contains("moved on", StringComparison.Ordinal)));
            Assert.Equal(99, after.Count(row => row.StartsWith("lite ", StringComparison.Ordinal)));
        }
    }
}
