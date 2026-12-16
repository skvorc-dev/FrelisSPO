using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>A row with a unique name and an unindexed note, whose column a test makes narrower than the model says (card P1.INNER).</summary>
[SpoEntity("01ab0c12-5e30-7a41-9b62-3c4d5e6f7a20"), SpoIndex(nameof(Name), Unique = true)]
public partial class ReItem : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(60)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(60)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
}

/// <summary>The classes of the provider error model.</summary>
public sealed class RemoteProviderErrorModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ReItem.SpoMetadata];
}

/// <summary>
/// The provider's error text, which may quote a value, stays on the server (card P1.INNER): a database refuses a write of a sentinel value, and
/// the value is nowhere in the client's exception, in what the server logs or in the server's spans.
/// </summary>
/// <remarks>Derive it with the provider's <see cref="RemoteFixture"/> and say how that database is made to fail.</remarks>
public abstract class RemoteProviderErrorTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>SQL that makes the column <c>ReItem.Note</c> at most ten characters long, or null where the database enforces no length.</summary>
    protected virtual string? ShortenNoteSql => null;

    /// <summary>SQL after which an insert into <c>ReItem</c> fails with an error whose text holds <paramref name="sentinel"/>.</summary>
    protected abstract IReadOnlyList<string> FailingTriggerSql(string sentinel);

    [ConformanceFact]
    public void AUniqueViolationCarriesNoValueToTheClientTheLogOrASpan()
    {
        var sentinel = NewSentinel();
        using var run = Start();
        run.Insert(sentinel, "first");

        var error = run.Refused(sentinel, "second");

        var unique = Assert.IsType<SpoUniqueViolationException>(error);
        AssertNoValue(sentinel, unique, run);
    }

    [ConformanceFact]
    public void ATruncationCarriesNoValueToTheClientTheLogOrASpan()
    {
        if (ShortenNoteSql is not { } shorten)
            return; // SQLite stores a text of any length
        var sentinel = NewSentinel();
        using var run = Start();
        run.Insert("a row first, so the schema is checked before it changes", "short");
        Database.Execute(shorten);

        var error = run.Refused("truncated", sentinel);

        Assert.Equal(SpoValueException.ValueTooLongCode, Assert.IsType<SpoValueException>(error).Code);
        AssertNoValue(sentinel, error, run);
    }

    [ConformanceFact]
    public void ADatabaseErrorThatQuotesAValueCarriesItNowhere()
    {
        var sentinel = NewSentinel();
        using var run = Start();
        run.Insert("a row first, so the schema is checked before it changes", "short");
        foreach (var sql in FailingTriggerSql(sentinel))
            Database.Execute(sql);

        var error = run.Refused("triggered", sentinel);

        AssertNoValue(sentinel, error, run);
    }

    private ProviderDatabase Database => Db is RemoteDatabase remote ? remote.Inner : throw new InvalidOperationException("Derive the remote tests with a RemoteFixture.");

    // Short enough for the model's length, long enough not to fit ten characters.
    private static string NewSentinel() => "sn-" + Guid.NewGuid().ToString("N");

    private static void AssertNoValue(string sentinel, Exception client, Run run)
    {
        Assert.DoesNotContain(sentinel, client.ToString(), StringComparison.OrdinalIgnoreCase);
        for (var current = client; current is not null; current = current.InnerException)
        {
            Assert.DoesNotContain(sentinel, current.Message, StringComparison.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in current.Data)
                Assert.DoesNotContain(sentinel, $"{entry.Key}={entry.Value}", StringComparison.OrdinalIgnoreCase);
        }
        Assert.NotEmpty(run.Logs); // the server did log the statements of the failed commit
        Assert.All(run.Logs, line => Assert.DoesNotContain(sentinel, line, StringComparison.OrdinalIgnoreCase));
        Assert.All(run.Spans, line => Assert.DoesNotContain(sentinel, line, StringComparison.OrdinalIgnoreCase));
    }

    private Run Start()
    {
        var database = Database;
        var provider = database.CreateProvider();
        var logs = new ConcurrentQueue<string>();
        var spans = new ConcurrentQueue<string>();
        var listener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == SpoActivities.SourceName,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => spans.Enqueue(Text(activity)),
        };
        ActivitySource.AddActivityListener(listener);
        var definition = new SpoModelBuilder().AddModule<RemoteProviderErrorModule>().Define();
        var server = RemoteServer.Start(definition, provider, provider.HasConnectionSource ? null : database.ConnectionString,
            logging: b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(new Lines(logs)));
        return new Run(server, listener, logs, spans);
    }

    private static string Text(Activity activity) => string.Join('|',
        [activity.DisplayName, activity.StatusDescription,
            .. activity.TagObjects.Select(static t => $"{t.Key}={t.Value}"),
            .. activity.Events.SelectMany(static e => e.Tags.Select(t => $"{e.Name}.{t.Key}={t.Value}"))]);

    private sealed class Run(RemoteServer server, ActivityListener listener, ConcurrentQueue<string> logs, ConcurrentQueue<string> spans) : IDisposable
    {
        public IEnumerable<string> Logs => logs;

        public IEnumerable<string> Spans => spans;

        public void Insert(string name, string note)
        {
            using var space = server.Open(context: null, options: null);
            Add(space, name, note);
            space.CommitChanges();
        }

        public Exception Refused(string name, string note)
        {
            using var space = server.Open(context: null, options: null);
            Add(space, name, note);
            return Assert.ThrowsAny<Exception>(space.CommitChanges);
        }

        private static void Add(ISpoObjectSpace space, string name, string note)
        {
            var item = space.CreateObject<ReItem>();
            item.Name = name;
            item.Note = note;
        }

        public void Dispose()
        {
            server.Dispose();
            listener.Dispose();
        }
    }

    // Everything a logger is given, as a provider that writes exceptions would write it.
    private sealed class Lines(ConcurrentQueue<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue(formatter(state, exception) + Environment.NewLine + exception);

        public void Dispose()
        {
        }
    }
}
