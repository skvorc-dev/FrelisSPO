using System.Diagnostics.Metrics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-0000000a1401")]
public partial class MtrItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(80)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
}

public sealed class MeterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MtrItem.SpoMetadata];
}

/// <summary>
/// The instruments of FrankenSPO (card P1.F23.3, D-120): each moves for a scripted run, with the right unit and tags, and no tag carries a value. On every provider,
/// with a real database. Other tests run in parallel and may move the same instruments, so a check looks at the entity it owns or at "at least".
/// </summary>
public abstract class MetricsTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly bool _remote = fixture.IsRemote;
    private const string Marker = "MARKER-meter-value-6b1e";

    private sealed record Measurement(string Instrument, string Unit, double Value, IReadOnlyDictionary<string, object?> Tags);

    private sealed class Listener : IDisposable
    {
        private readonly MeterListener listener = new();
        private readonly List<Measurement> all = [];

        public Listener()
        {
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == SpoMetrics.MeterName)
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument, value, tags));
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument, value, tags));
            listener.Start();
        }

        private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var copy = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
            lock (all)
                all.Add(new Measurement(instrument.Name, instrument.Unit ?? string.Empty, value, copy));
        }

        public IReadOnlyList<Measurement> Seen
        {
            get
            {
                lock (all)
                    return [.. all];
            }
        }

        public void Dispose() => listener.Dispose();
    }

    private SpoModel Model() => new SpoModelBuilder().AddModule<MeterModule>().UseTablePrefix("mt_").Build(NewProvider());

    private string System => SpoActivities.SystemOf(NewProvider().Name);

    private static IEnumerable<Measurement> Of(IReadOnlyList<Measurement> seen, string name) => seen.Where(m => m.Instrument == name);

    private static bool Mine(Measurement m) => m.Tags.TryGetValue("spo.entity", out var entity) && entity?.ToString()!.EndsWith("MtrItem", StringComparison.Ordinal) == true;

    // Updates of this class may not be batched: a query filter restricts them, so each row is written by a statement of its own.
    private sealed class RestrictsUpdates : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == MtrItem.SpoMetadata.ClrName && operation == SpoOperation.Update ? SpoFilter.FromLambda<MtrItem>(item => item.Count >= 0) : null;
    }

    private static double Sum(IReadOnlyList<Measurement> seen, string name, string operation) =>
        Of(seen, name).Where(m => Mine(m) && (string?)m.Tags["spo.operation"] == operation).Sum(m => m.Value);

    // A layer that batches: SQLite's default is one row per statement.
    private ISpoObjectSpaceFactory Batching(bool restricted = false)
    {
        var builder = new SpoModelBuilder().AddModule<MeterModule>().UseTablePrefix("mt_");
        if (restricted)
            builder.UseQueryFilter(new RestrictsUpdates());
        var definition = builder.Define();
        var provider = NewProvider();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.BatchSize = 100));
    }

    [ConformanceFact]
    public void TheBatchCountersMoveForAKnownSequence()
    {
        using var factory = Batching();
        var items = new List<Guid>();
        using var listener = new Listener();
        using (var space = factory.CreateObjectSpace())
        {
            for (var i = 0; i < 100; i++)
            {
                var item = space.CreateObject<MtrItem>();
                (item.Name, item.Count) = (Marker, i);
                items.Add(item.Id);
            }
            space.CommitChanges();
        }
        var inserted = listener.Seen;
        Assert.Equal(100, Sum(inserted, "spo.batch.rows", "insert"));
        Assert.Equal(Of(inserted, "spo.batch.rows").Count(Mine), (int)Sum(inserted, "spo.batch.executed", "insert"));
        Assert.Equal(0, Sum(inserted, "spo.batch.reruns", "insert"));

        // Two new rows of which one has the key of a stored one: the statement fails and its rows are written again one by one.
        using (var space = factory.CreateObjectSpace())
        {
            space.CreateObject<MtrItem>().Name = Marker;
            space.CreateObject<MtrItem>(items[0]).Name = Marker;
            Assert.ThrowsAny<SpoConstraintViolationException>(() => space.CommitChanges());
        }
        Assert.Equal(1, Sum(listener.Seen, "spo.batch.reruns", "insert"));
        Assert.Equal(0, Sum(listener.Seen, "spo.batch.reruns.passed", "insert"));

        using var restricted = Batching(restricted: true);
        using (var space = restricted.CreateObjectSpace())
        {
            space.GetObjectByKey<MtrItem>(items[1])!.Count = 200;
            space.GetObjectByKey<MtrItem>(items[2])!.Count = 201;
            space.CommitChanges();
        }
        var all = listener.Seen;
        // SQLite batches no updates at all (it runs its cached statement per row), so there is nothing it falls back from.
        Assert.Equal(NewProvider().Name == "SQLite" ? 0 : 2, Sum(all, "spo.batch.fallbacks", "update"));
        Assert.All(all.Where(m => m.Instrument.StartsWith("spo.batch", StringComparison.Ordinal)),
            m => Assert.All(m.Tags.Keys, key => Assert.Contains(key, new[] { "db.system.name", "spo.datalayer", "spo.entity", "spo.operation" })));
        Assert.DoesNotContain(all.SelectMany(m => m.Tags.Values), value => value?.ToString()!.Contains(Marker, StringComparison.Ordinal) == true);
    }

    [ConformanceFact]
    public void ARowThatCannotBeBatchedIsCountedAsAFallback()
    {
        var provider = NewProvider();
        if (provider.Name == "SQL Server")
            return; // a key the database generates is refused there (SPO1491, card P1.F20.1)
        var definition = new SpoModelBuilder().AddModule<DkNoteModule>().Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.BatchSize = 100));
        using var listener = new Listener();
        using (var space = factory.CreateObjectSpace())
        {
            space.CreateObject<DkTicket>();
            space.CreateObject<DkTicket>();
            space.CommitChanges(); // the database makes each key: the rows are written one at a time
        }

        Assert.Equal(2, listener.Seen.Where(m => m.Instrument == "spo.batch.fallbacks"
            && m.Tags["spo.entity"]!.ToString()!.EndsWith(nameof(DkTicket), StringComparison.Ordinal) && (string?)m.Tags["spo.operation"] == "insert").Sum(m => m.Value));
    }

    [ConformanceFact]
    public void TheCommandEventSaysWhetherTheCacheHadTheStatement()
    {
        var trace = new RecordingTrace();
        var model = new SpoModelBuilder().AddModule<MeterModule>().UseTablePrefix("mt_").UseTrace(trace).Build(NewProvider());
        Guid id;
        using (var setup = Open(model))
        {
            var seed = setup.CreateObject<MtrItem>();
            seed.Name = Marker;
            setup.CommitChanges();
            id = seed.Id;
        }

        bool? Said(SpoTraceOperation operation, Action<ISpoObjectSpace> call)
        {
            using var space = Open(model);
            trace.Clear();
            call(space);
            return Assert.Single(trace.Entries, e => e.Id == SpoTraceEvent.CommandStart && e.Command!.Operation == operation).Command!.CacheHit;
        }

        Assert.False(Said(SpoTraceOperation.Query, s => s.Query<MtrItem>().Where(x => x.Count < 5).ToList()));
        Assert.True(Said(SpoTraceOperation.Query, s => s.Query<MtrItem>().Where(x => x.Count < 7).ToList()));
        Assert.False(Said(SpoTraceOperation.Query, s => s.Query<MtrItem>().Select(x => new { x.Name }).ToList()));
        Assert.True(Said(SpoTraceOperation.Query, s => s.Query<MtrItem>().Select(x => new { x.Name }).ToList()));
        Assert.Null(Said(SpoTraceOperation.Query, s => s.Query<MtrItem>().Select(x => x.Name.Trim()).ToList()));
        if (_remote)
            return;
        Assert.False(Said(SpoTraceOperation.Get, s => s.GetObjectByKey<MtrItem>(id)));
        Assert.True(Said(SpoTraceOperation.Get, s => s.GetObjectByKey<MtrItem>(id)));
        Assert.False(Said(SpoTraceOperation.Query, s => s.FindObject<MtrItem>(x => x.Name == Marker)));
        Assert.True(Said(SpoTraceOperation.Query, s => s.FindObject<MtrItem>(x => x.Name == "other")));
    }

    [ConformanceFact]
    public async Task EveryInstrumentMovesForAScriptedRunWithTheRightUnitAndTags()
    {
        var model = Model();
        Guid id;
        using (var setup = Open(model))
        {
            var seed = setup.CreateObject<MtrItem>();
            (seed.Name, seed.Count) = (Marker + "-seed", 1);
            setup.CommitChanges();
            id = seed.Id;
        }

        using var listener = new Listener();
        using (var space = Open(model))
        {
            for (var i = 0; i < 3; i++)
                Assert.NotEmpty(space.Query<MtrItem>().Where(x => x.Name != Marker).ToList()); // the same shape: the cache is looked at, the plan is kept
            Assert.NotEmpty(space.Query<MtrItem>().Select(x => x.Name.Trim()).ToList()); // computed string projections use the fallback

            var created = space.CreateObject<MtrItem>();
            (created.Name, created.Count) = (Marker, 2);
            var changed = space.GetObjectByKey<MtrItem>(id)!;
            changed.Count = 5;
            space.CommitChanges(); // an insert and an update

            // A second ObjectSpace changes the same row first, so this commit is a concurrency conflict.
            using (var other = Open(model))
            {
                other.GetObjectByKey<MtrItem>(id)!.Count = 6;
                other.CommitChanges();
            }

            changed.Count = 7;
            Assert.Throws<SpoConcurrencyException>(space.CommitChanges);
        }

        var seen = listener.Seen;
        Assert.Contains(Of(seen, "spo.command.duration"), m => Mine(m) && m.Unit == "s" && m.Value >= 0 && (string?)m.Tags["db.system.name"] == System);
        Assert.Contains(Of(seen, "spo.query.duration"), m => Mine(m) && m.Unit == "s" && (string?)m.Tags["spo.operation"] == "query");
        Assert.Contains(Of(seen, "spo.commit.duration"), m => m.Unit == "s" && (string?)m.Tags["db.system.name"] == System);
        var objects = Of(seen, "spo.commit.objects").ToList();
        Assert.All(objects, m => Assert.Equal("{object}", m.Unit));
        Assert.Contains(objects, m => (string?)m.Tags["spo.operation"] == "insert" && m.Value >= 1);
        Assert.Contains(objects, m => (string?)m.Tags["spo.operation"] == "update" && m.Value >= 1);
        Assert.Contains(Of(seen, "spo.concurrency.conflicts"), m => Mine(m) && m.Unit == "{conflict}" && m.Value == 1);
        Assert.Contains(Of(seen, "spo.objectspace.open"), m => m.Value == 1 && m.Unit == "{objectspace}");
        Assert.Contains(Of(seen, "spo.objectspace.open"), m => m.Value == -1);
        Assert.Contains(Of(seen, "spo.cache.hits"), m => m.Value == 1 && m.Unit == "{lookup}");
        Assert.Contains(Of(seen, "spo.cache.misses"), m => m.Value == 1);
        Assert.Contains(Of(seen, "spo.cache.uncacheable"), m => m.Value == 1 && m.Unit == "{statement}");
        await Task.CompletedTask;
    }

    [ConformanceFact]
    public void NoTagOfAnyMeasurementCarriesAValueAKeyOrSqlText()
    {
        var model = Model();
        Guid id;
        using (var setup = Open(model))
        {
            var seed = setup.CreateObject<MtrItem>();
            seed.Name = Marker;
            setup.CommitChanges();
            id = seed.Id;
        }

        using var listener = new Listener();
        using (var space = Open(model))
        {
            Assert.NotEmpty(space.Query<MtrItem>().Where(x => x.Name == Marker).ToList());
            Assert.NotNull(space.GetObjectByKey<MtrItem>(id));
            space.CreateObject<MtrItem>().Name = Marker + "-2";
            space.CommitChanges();
        }

        var allowed = new HashSet<string> { "db.system.name", "spo.datalayer", "spo.entity", "spo.operation" };
        var tagged = listener.Seen.SelectMany(m => m.Tags).ToList();
        Assert.NotEmpty(tagged);
        Assert.All(tagged, t => Assert.Contains(t.Key, allowed));
        var text = string.Join("\n", tagged.Select(t => t.Key + "=" + t.Value));
        Assert.DoesNotContain(Marker, text, StringComparison.Ordinal);
        Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SELECT", text, StringComparison.OrdinalIgnoreCase);
    }
}
