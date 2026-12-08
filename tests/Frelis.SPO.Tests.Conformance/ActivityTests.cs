using System.Diagnostics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-0000000a1301")]
public partial class SpnOwner : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(60)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-0000000a1302")]
[SpoIndex(nameof(Code), Unique = true)]
public partial class SpnItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(80)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(80)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(3), SpoAssociation("SpnItem-Owner")] public partial SpnOwner? Owner { get; set; }
}

public sealed class SpanModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SpnOwner.SpoMetadata, SpnItem.SpoMetadata];
}

/// <summary>
/// The spans of FrankenSPO (card P1.F23.2, D-120): an operation span per commit, query, keyed load and get-by-key with the listed tags, statement spans by the
/// provider and the switch, the error status of a failed commit, and no value, file path or connection string in any tag. On every provider, with a real database.
/// </summary>
public abstract class ActivityTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Marker = "MARKER-span-value-4f2a";

    private const string TestSourceName = "Frelis.SPO.Tests.Activities";
    private static readonly ActivitySource TestSource = new(TestSourceName);

    // A listener for this test only: every span made while it lives and inside its root activity is kept. Tests of other classes run in parallel and may open
    // ObjectSpaces meanwhile; the trace id of the root keeps their spans out.
    private sealed class Capture : IDisposable
    {
        private readonly ActivityListener listener;
        private readonly List<Activity> all = [];

        public Capture(ActivitySamplingResult sampling = ActivitySamplingResult.AllDataAndRecorded, bool withRoot = true)
        {
            listener = new ActivityListener
            {
                // By name: TestSource may be created inside this callback (first touch of the static field), and a reference
                // comparison then misses it, the root is not sampled, and spans of tests running in parallel are counted.
                ShouldListenTo = source => source.Name is SpoActivities.SourceName or TestSourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => sampling,
                ActivityStopped = activity =>
                {
                    if (activity.Source.Name == SpoActivities.SourceName)
                        lock (all)
                            all.Add(activity);
                },
            };
            ActivitySource.AddActivityListener(listener);
            Root = withRoot ? TestSource.StartActivity("test") ?? throw new InvalidOperationException("the test root activity was not sampled") : null;
        }

        public Activity? Root { get; }

        public IReadOnlyList<Activity> Spans
        {
            get
            {
                lock (all)
                    return [.. all.Where(a => Root is null || a.TraceId == Root.TraceId)];
            }
        }

        public void Dispose()
        {
            Root?.Dispose();
            listener.Dispose();
        }
    }

    private SpoModel Model(SpoStatementSpans spans = SpoStatementSpans.Auto) =>
        new SpoModelBuilder().AddModule<SpanModule>().UseTablePrefix("sp_").UseStatementSpans(spans).Build(NewProvider());

    private string System => SpoActivities.SystemOf(NewProvider().Name);

    private bool StatementSpansByDefault => NewProvider().Name == "SQLite";

    private static string? Tag(Activity activity, string name) => activity.GetTagItem(name)?.ToString();

    private static Activity Single(IReadOnlyList<Activity> spans, string name) => Assert.Single(spans, s => s.OperationName == name);

    private (Guid Owner, Guid Item) Seed(SpoModel model, string tag = "-1")
    {
        using var space = Open(model);
        var owner = space.CreateObject<SpnOwner>();
        owner.Name = "owner";
        var item = space.CreateObject<SpnItem>();
        (item.Code, item.Note, item.Owner) = (Marker + tag, Marker, owner);
        space.CommitChanges();
        return (owner.Id, item.Id);
    }

    [ConformanceFact]
    public void ACommitAQueryAKeyedLoadAndAGetEachGiveOneOperationSpanWithTheListedTags()
    {
        var model = Model();
        Seed(model); // creates the tables; the next steps are watched one by one

        Guid itemId;
        using (var space = Open(model))
            itemId = space.Query<SpnItem>().Single().Id;

        using (var capture = new Capture())
        {
            using (var space = Open(model))
            {
                var owner = space.CreateObject<SpnOwner>();
                owner.Name = "second";
                var item = space.CreateObject<SpnItem>();
                (item.Code, item.Owner) = (Marker + "-2", owner);
                space.CommitChanges();
            }

            var commit = Single(capture.Spans, "spo.commit");
            Assert.Equal((System, "commit", "2", "0", "0"),
                (Tag(commit, "db.system.name"), Tag(commit, "db.operation.name"), Tag(commit, "spo.objects.inserted"), Tag(commit, "spo.objects.updated"), Tag(commit, "spo.objects.deleted")));
            Assert.EndsWith("SpnOwner", Tag(commit, "spo.entity")!, StringComparison.Ordinal);
            Assert.NotNull(Tag(commit, "db.collection.name"));
            Assert.Equal(ActivityStatusCode.Unset, commit.Status);
        }

        using (var capture = new Capture())
        {
            using (var space = Open(model))
                Assert.Equal(2, space.Query<SpnItem>().Where(i => i.Code != "none").ToList().Count);

            var query = Single(capture.Spans, "spo.query");
            Assert.Equal((System, "query", "2"), (Tag(query, "db.system.name"), Tag(query, "db.operation.name"), Tag(query, "spo.rows")));
            Assert.EndsWith("SpnItem", Tag(query, "spo.entity")!, StringComparison.Ordinal);
            Assert.NotNull(Tag(query, "db.collection.name"));
        }

        using (var capture = new Capture())
        {
            using (var space = Open(model))
                Assert.NotNull(space.GetObjectByKey<SpnItem>(itemId));

            var get = Single(capture.Spans, "spo.get");
            Assert.Equal((System, "get", "1"), (Tag(get, "db.system.name"), Tag(get, "db.operation.name"), Tag(get, "spo.rows")));
            Assert.EndsWith("SpnItem", Tag(get, "spo.entity")!, StringComparison.Ordinal);
        }

        using (var capture = new Capture())
        {
            using (var space = Open(model))
            {
                var item = space.GetObjectByKey<SpnItem>(itemId)!;
                Assert.Equal("owner", item.Owner!.Name); // the lazy load of the reference
            }

            var load = Single(capture.Spans, "spo.load");
            Assert.Equal((System, "load"), (Tag(load, "db.system.name"), Tag(load, "db.operation.name")));
            Assert.Equal(1, capture.Spans.Count(s => s.OperationName == "spo.get"));
        }
    }

    [ConformanceFact]
    public void StatementSpansFollowTheProviderUnderAutoAndTheSwitchWhenItIsSet()
    {
        foreach (var (spans, expected) in new[] { (SpoStatementSpans.Auto, StatementSpansByDefault), (SpoStatementSpans.On, true), (SpoStatementSpans.Off, false) })
        {
            var model = Model(spans);
            Seed(model, "-" + spans);
            using var capture = new Capture();
            using (var space = Open(model))
                Assert.NotEmpty(space.Query<SpnItem>().Where(i => i.Code != "none").ToList());

            var query = Single(capture.Spans, "spo.query");
            var statements = capture.Spans.Where(s => s.OperationName == "spo.statement").ToList();
            Assert.Equal(expected, statements.Count > 0);
            if (!expected)
                continue;
            var statement = Assert.Single(statements);
            Assert.Equal(query.Id, statement.ParentId);
            Assert.Equal((System, "SELECT", Tag(query, "spo.rows")), (Tag(statement, "db.system.name"), Tag(statement, "db.operation.name"), Tag(statement, "spo.rows")));
            Assert.Contains("SpnItem", Tag(statement, "db.query.text")!, StringComparison.Ordinal);
        }
    }

    [ConformanceFact]
    public void AFailedCommitHasTheErrorStatusAndFrelisCode()
    {
        var model = Model(SpoStatementSpans.On);
        Seed(model);
        using var capture = new Capture();
        SpoUniqueViolationException failure;
        using (var space = Open(model))
        {
            var duplicate = space.CreateObject<SpnItem>();
            duplicate.Code = Marker + "-1";
            failure = Assert.Throws<SpoUniqueViolationException>(space.CommitChanges);
        }

        var commit = Single(capture.Spans, "spo.commit");
        Assert.Equal(ActivityStatusCode.Error, commit.Status);
        Assert.Equal(failure.Code, Tag(commit, "error.type"));
        var recorded = Assert.Single(commit.Events, e => e.Name == "exception");
        Assert.Equal(failure.Code, recorded.Tags.Single(t => t.Key == "spo.error.code").Value);
        Assert.DoesNotContain(recorded.Tags, t => t.Key is "exception.message" or "exception.stacktrace");
        // The statement that failed has the error status too, with the driver's type name and no message.
        Assert.Contains(capture.Spans, s => s.OperationName == "spo.statement" && s.Status == ActivityStatusCode.Error);
    }

    [ConformanceFact]
    public void NoValueFilePathOrConnectionStringIsInAnyTagOrEvent()
    {
        var model = Model(SpoStatementSpans.On);
        using var capture = new Capture();
        var (_, itemId) = Seed(model);
        using (var space = Open(model))
        {
            Assert.Single(space.Query<SpnItem>().Where(i => i.Code == Marker + "-1" && i.Note == Marker).ToList());
            Assert.NotNull(space.GetObjectByKey<SpnItem>(itemId));
            var duplicate = space.CreateObject<SpnItem>();
            duplicate.Code = Marker + "-1";
            Assert.Throws<SpoUniqueViolationException>(space.CommitChanges);
        }

        var text = string.Join("\n", capture.Spans.SelectMany(s => s.TagObjects.Select(t => t.Key + "=" + t.Value)
            .Concat(s.Events.SelectMany(e => e.Tags.Select(t => t.Key + "=" + t.Value)))
            .Append(s.DisplayName).Append(s.StatusDescription ?? string.Empty)));
        Assert.DoesNotContain(Marker, text, StringComparison.Ordinal);
        Assert.DoesNotContain(itemId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Data Source", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UNIQUE constraint", text, StringComparison.OrdinalIgnoreCase);
        if (NewProvider().Name == "SQLite")
        {
            Assert.DoesNotContain(capture.Spans, s => s.GetTagItem("db.namespace") is not null); // a file path is never a name
            Assert.DoesNotContain(Path.GetTempPath(), text, StringComparison.Ordinal);
        }
    }

    [ConformanceFact]
    public void ARawStringStatementsSpanHasTheHashAndLengthNotTheText()
    {
        var model = Model(SpoStatementSpans.On);
        Seed(model);
        using var capture = new Capture();
        using (var space = Open(model))
            Assert.Equal(1, space.SqlQuery<int>($"SELECT 1 /* {Marker}-text */", new SpoSqlParameters(), new SpoSqlOptions { AcceptNotEnforcedReadOnly = true }).ToList().Single());

        var raw = Single(capture.Spans, "spo.raw");
        Assert.Equal("raw", Tag(raw, "db.operation.name"));
        var statement = Assert.Single(capture.Spans, s => s.OperationName == "spo.statement" && s.ParentId == raw.Id);
        Assert.Contains("runtime SQL text withheld: hash ", Tag(statement, "db.query.text")!, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, string.Join("\n", capture.Spans.SelectMany(s => s.TagObjects.Select(t => t.Value?.ToString()))), StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void WithoutAListenerNoActivityIsAllocatedAndASamplerThatSamplesNothingCostsNothing()
    {
        var model = Model();
        Seed(model);
        long Allocated(bool listener)
        {
            using var capture = listener ? new Capture(ActivitySamplingResult.None, withRoot: false) : null;
            using var space = Open(model);
            for (var i = 0; i < 20; i++)
                _ = space.Query<SpnItem>().Where(x => x.Code != "none").ToList(); // warm
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 200; i++)
                _ = space.Query<SpnItem>().Where(x => x.Code != "none").ToList();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        var without = Allocated(listener: false);
        var sampledNothing = Allocated(listener: true);
        Assert.InRange(sampledNothing, without * 95 / 100, without * 105 / 100);

        long everything;
        using (var capture = new Capture())
        {
            using var space = Open(model);
            for (var i = 0; i < 20; i++)
                _ = space.Query<SpnItem>().Where(x => x.Code != "none").ToList();
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 200; i++)
                _ = space.Query<SpnItem>().Where(x => x.Code != "none").ToList();
            everything = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(capture.Spans.Count >= 200);
        }

        Assert.True(everything > without, "spans that are sampled are allocated; the check above would prove nothing otherwise");
    }
}
