#pragma warning disable SPO0090 // these tests commit once per pass on purpose: each pass is the commit they count, time or order
using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("05e9c3c2-adf4-4e49-aa79-4f7615fd2573")]
public partial class TcItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public long Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    [SpoAssociation("TcLine-Item")] public partial SpoCollection<TcLine> Lines { get; }
}

[SpoEntity("05641f6e-b73b-4b19-b658-07e901901a28")]
public partial class TcLine : SPOLiteObject<Guid>
{
    [SpoField(2)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoField(1), SpoAssociation("TcLine-Item")] public partial TcItem Item { get; set; }

    [SpoKeyOf(nameof(Item))] public partial Guid ItemId { get; }
}

[SpoEntity("deb41e10-4df9-4d55-99e7-a164747cce32")]
public partial class TcNote : SPOLiteObject<string>
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class TraceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [TcItem.SpoMetadata, TcLine.SpoMetadata, TcNote.SpoMetadata];
}

/// <summary>One trace call as it was when it was made: the command object changes between its start and its finish.</summary>
public sealed record TraceEntry(SpoTraceEvent Id, SpoTraceCommand? Command, int? Rows, TimeSpan Elapsed, Type? Exception, string? Message)
{
    /// <summary>Every text the event carries, for the search that proves no value is in it.</summary>
    public string AllText => string.Join(
        " | ",
        Id.ToString(),
        Command?.Operation.ToString(),
        Command?.Entity,
        Command?.Sql,
        Command is null ? null : string.Join(",", Command.Parameters.Select(p => $"{p.Name}:{p.Type?.FullName}")),
        Rows?.ToString(CultureInfo.InvariantCulture),
        Exception?.FullName,
        Message);
}

/// <summary>A trace that keeps what it was told, and throws where a test asks it to.</summary>
public sealed class RecordingTrace : ISpoTrace
{
    private readonly Lock gate = new();
    private readonly List<TraceEntry> entries = [];

    public bool IsActive { get; set; } = true;

    /// <summary>Throws from the named event; null throws nowhere.</summary>
    public Func<SpoTraceEvent, bool>? ThrowOn { get; set; }

    public IReadOnlyList<TraceEntry> Entries
    {
        get
        {
            lock (gate)
                return [.. entries];
        }
    }

    public void Clear()
    {
        lock (gate)
            entries.Clear();
    }

    public void CommandStart(SpoTraceCommand command) => Add(new TraceEntry(SpoTraceEvent.CommandStart, command, command.Rows, command.Elapsed, null, null));

    public void FirstRow(SpoTraceCommand command) => Add(new TraceEntry(SpoTraceEvent.FirstRow, command, command.Rows, command.Elapsed, null, null));

    public void CommandFinish(SpoTraceCommand command) => Add(new TraceEntry(SpoTraceEvent.CommandFinish, command, command.Rows, command.Elapsed, null, null));

    public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) =>
        Add(new TraceEntry(id, command, command?.Rows, command?.Elapsed ?? TimeSpan.Zero, exception, null));

    public void Message(SpoTraceEvent id, string message) => Add(new TraceEntry(id, null, null, TimeSpan.Zero, null, message));

    private void Add(TraceEntry entry)
    {
        // Card P1.F26.24b: in remote mode this trace is the test server's, which also traces the middle tier's request log (spo_requests) around each
        // commit; that table is the server's own, not the suite model's, so the trace keeps the model's statements only.
        if (entry.Command is { } command && (command.Entity == Frelis.SPO.Core.Schema.RequestTable.Name
            || command.Sql.Contains(Frelis.SPO.Core.Schema.RequestTable.Name, StringComparison.Ordinal)))
            return;
        if (ThrowOn?.Invoke(entry.Id) == true)
            throw new InvalidOperationException("the trace failed");
        lock (gate)
            entries.Add(entry);
    }
}

/// <summary>The trace interface (card P1.F5.9, D-105): every statement with names and types, never a value.</summary>
public abstract class TraceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    // Values that must never show in a trace: a text, a number and a text used as a key.
    private const string MarkerText = "Zq7-marker-text-Kx9";
    private const long MarkerNumber = 9_182_736_455_463_728;
    private const string MarkerKey = "Zq7-marker-key-Kx9";

    private static readonly string ItemName = typeof(TcItem).FullName!;
    private static readonly string LineName = typeof(TcLine).FullName!;
    private static readonly string NoteName = typeof(TcNote).FullName!;

    private readonly RecordingTrace _trace = new();

    private SpoModel Model(ISpoTrace? trace) =>
        trace is null
            ? new SpoModelBuilder().AddModule<TraceModule>().Build(NewProvider())
            : new SpoModelBuilder().AddModule<TraceModule>().UseTrace(trace).Build(NewProvider());

    private SpoModel Traced() => Model(_trace);

    // One item with one line; returns the item's key. The trace is cleared, so a test sees only its own statements.
    private Guid Seed(SpoModel model)
    {
        Guid id;
        using (var space = Open(model))
        {
            var item = space.CreateObject<TcItem>();
            item.Name = MarkerText;
            item.Amount = MarkerNumber;
            var line = space.CreateObject<TcLine>();
            line.Item = item;
            line.Text = MarkerText;
            space.CommitChanges();
            id = item.Id;
        }
        _trace.Clear();
        return id;
    }

    private static List<TraceEntry> Of(IReadOnlyList<TraceEntry> entries, SpoTraceOperation operation, string? entity = null) =>
        [.. entries.Where(e => e.Command is { } command && command.Operation == operation && (entity is null || command.Entity == entity))];

    // A start and a finish of the same command, in that order, with what the card asks for on each.
    private static (TraceEntry Start, TraceEntry Finish) StartAndFinish(IReadOnlyList<TraceEntry> entries, SpoTraceOperation operation, string entity, string verb)
    {
        var mine = Of(entries, operation, entity);
        var start = Assert.Single(mine, e => e.Id == SpoTraceEvent.CommandStart);
        var finish = Assert.Single(mine, e => e.Id == SpoTraceEvent.CommandFinish);
        Assert.Same(start.Command, finish.Command);
        Assert.True(mine.IndexOf(start) < mine.IndexOf(finish));
        Assert.Null(start.Rows);
        Assert.Equal(TimeSpan.Zero, start.Elapsed);
        Assert.NotNull(finish.Rows);
        Assert.True(finish.Elapsed > TimeSpan.Zero, $"elapsed {finish.Elapsed}");
        var command = finish.Command!;
        Assert.StartsWith(verb, command.Sql.TrimStart(), StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(command.Parameters);
        Assert.Equal(command.Parameters.Count, command.Parameters.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count());
        foreach (var parameter in command.Parameters)
        {
            Assert.False(string.IsNullOrWhiteSpace(parameter.Name));
            Assert.Contains(parameter.Name.TrimStart('@', ':', '$'), command.Sql, StringComparison.Ordinal);
        }
        return (start, finish);
    }

    private static void AssertNoValue(IReadOnlyList<TraceEntry> entries, params string[] more)
    {
        Assert.NotEmpty(entries);
        string[] forbidden = [MarkerText, MarkerKey, MarkerNumber.ToString(CultureInfo.InvariantCulture), .. more];
        foreach (var entry in entries)
        {
            var text = entry.AllText;
            foreach (var value in forbidden)
                Assert.DoesNotContain(value, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [ConformanceFact]
    public void AnInsertTracesStartAndFinishWithNamesAndTypes()
    {
        var model = Traced();
        Guid id;
        using (var space = Open(model))
        {
            _trace.Clear(); // the statements that created the tables
            var item = space.CreateObject<TcItem>();
            item.Name = MarkerText;
            item.Amount = MarkerNumber;
            id = item.Id;
            space.CommitChanges();
        }

        var entries = _trace.Entries;
        var (_, finish) = StartAndFinish(entries, SpoTraceOperation.Insert, ItemName, "INSERT");
        Assert.Equal(1, finish.Rows);
        // The name is sent as text and the amount as a 64-bit integer: the types are told, the values are not.
        Assert.Contains(finish.Command!.Parameters, p => p.Type == typeof(string));
        Assert.Contains(finish.Command!.Parameters, p => p.Type == typeof(long));
        Assert.DoesNotContain(entries, e => e.Id is SpoTraceEvent.CommandFailed or SpoTraceEvent.TraceFailed);
        AssertNoValue(entries, id.ToString("D"), id.ToString("N"));
    }

    [ConformanceFact]
    public void AGetByKeyTracesStartFirstRowAndFinish()
    {
        var model = Traced();
        var id = Seed(model);
        using var space = Open(model);

        Assert.NotNull(space.GetObjectByKey<TcItem>(id));

        var entries = _trace.Entries;
        var (start, finish) = StartAndFinish(entries, SpoTraceOperation.Get, ItemName, "SELECT");
        Assert.Equal(1, finish.Rows);
        var first = Assert.Single(entries, e => e.Id == SpoTraceEvent.FirstRow);
        Assert.Same(start.Command, first.Command);
        Assert.True(entries.ToList().IndexOf(start) < entries.ToList().IndexOf(first));
        Assert.True(entries.ToList().IndexOf(first) < entries.ToList().IndexOf(finish));
        Assert.True(first.Elapsed > TimeSpan.Zero);
        Assert.True(first.Elapsed <= finish.Elapsed);
        AssertNoValue(entries, id.ToString("D"), id.ToString("N"));
    }

    [ConformanceFact]
    public void AGetByKeyThatFindsNothingFinishesWithZeroRowsAndNoFirstRow()
    {
        var model = Traced();
        Seed(model);
        using var space = Open(model);

        Assert.Null(space.GetObjectByKey<TcItem>(Guid.Parse("0198a7c2-5b1e-7c3d-9a4f-0000000000f1")));

        var entries = _trace.Entries;
        var (_, finish) = StartAndFinish(entries, SpoTraceOperation.Get, ItemName, "SELECT");
        Assert.Equal(0, finish.Rows);
        Assert.DoesNotContain(entries, e => e.Id == SpoTraceEvent.FirstRow);
    }

    [ConformanceFact]
    public void AQueryTracesStartAndFinishWithTheRowsRead()
    {
        var model = Traced();
        Seed(model);
        using var space = Open(model);

        var found = space.Query<TcItem>().Where(x => x.Amount == MarkerNumber && x.Name == MarkerText).ToList();

        Assert.Single(found);
        var entries = _trace.Entries;
        var (_, finish) = StartAndFinish(entries, SpoTraceOperation.Query, ItemName, "SELECT");
        Assert.Equal(1, finish.Rows);
        Assert.Contains(finish.Command!.Parameters, p => p.Type == typeof(string));
        Assert.Contains(finish.Command!.Parameters, p => p.Type == typeof(long));
        Assert.Single(entries, e => e.Id == SpoTraceEvent.FirstRow);
        AssertNoValue(entries);
    }

    [ConformanceFact]
    public void CountAnyFindObjectAndAProjectionAreQueries()
    {
        var model = Traced();
        Seed(model);
        using var space = Open(model);

        Assert.Equal(1, space.Query<TcItem>().Count(x => x.Name == MarkerText));
        Assert.True(space.Query<TcItem>().Any(x => x.Amount == MarkerNumber));
        Assert.NotNull(space.FindObject<TcItem>(x => x.Name == MarkerText));
        Assert.Equal([MarkerNumber], space.Query<TcItem>().Where(x => x.Name == MarkerText).Select(x => x.Amount).ToList());

        var entries = _trace.Entries;
        var queries = Of(entries, SpoTraceOperation.Query, ItemName);
        Assert.Equal(4, queries.Count(e => e.Id == SpoTraceEvent.CommandStart));
        Assert.Equal(4, queries.Count(e => e.Id == SpoTraceEvent.CommandFinish));
        Assert.All(queries.Where(e => e.Id == SpoTraceEvent.CommandFinish), e => Assert.Equal(1, e.Rows));
        Assert.Equal(queries.Count, entries.Count); // nothing else ran
        AssertNoValue(entries);
    }

    [ConformanceFact]
    public void AnUpdateTracesStartAndFinishWithTheRowsAffected()
    {
        var model = Traced();
        var id = Seed(model);
        using var space = Open(model);
        var item = space.GetObjectByKey<TcItem>(id)!;
        _trace.Clear();

        item.Name = MarkerText + "-changed";
        space.CommitChanges();

        var entries = _trace.Entries;
        var (_, finish) = StartAndFinish(entries, SpoTraceOperation.Update, ItemName, "UPDATE");
        Assert.Equal(1, finish.Rows);
        Assert.Contains(finish.Command!.Parameters, p => p.Type == typeof(string));
        AssertNoValue(entries, id.ToString("D"), id.ToString("N"));
    }

    [ConformanceFact]
    public void ADeleteIsADeleteWhateverStatementItRuns()
    {
        var model = Traced();
        var id = Seed(model);
        using var space = Open(model);
        var item = space.GetObjectByKey<TcItem>(id)!;
        var line = space.Query<TcLine>().Single();
        _trace.Clear();

        // The line has no soft delete: a real DELETE. The item has: its delete is an UPDATE, and still a delete.
        space.Delete(line);
        space.Delete(item);
        space.CommitChanges();

        var entries = _trace.Entries;
        var (_, hard) = StartAndFinish(entries, SpoTraceOperation.Delete, LineName, "DELETE");
        Assert.Equal(1, hard.Rows);
        var (_, soft) = StartAndFinish(entries, SpoTraceOperation.Delete, ItemName, "UPDATE");
        Assert.Equal(1, soft.Rows);
        Assert.Empty(Of(entries, SpoTraceOperation.Update));
        AssertNoValue(entries, id.ToString("D"), id.ToString("N"));
    }

    [ConformanceFact]
    public void LoadAndAnIncludeAreLoadsOfTheLoadedClass()
    {
        var model = Traced();
        var id = Seed(model);
        using (var space = Open(model))
        {
            var item = space.GetObjectByKey<TcItem>(id)!;
            _trace.Clear();

            space.Load(item, x => x.Lines);

            Assert.Single(item.Lines);
            var entries = _trace.Entries;
            var (_, finish) = StartAndFinish(entries, SpoTraceOperation.Load, LineName, "SELECT");
            Assert.Equal(1, finish.Rows);
            Assert.Equal(Of(entries, SpoTraceOperation.Load, LineName).Count, entries.Count);
            AssertNoValue(entries, id.ToString("D"), id.ToString("N"));
        }

        _trace.Clear();
        using (var space = Open(model))
        {
            var item = space.Query<TcItem>().Include(x => x.Lines).Single();

            Assert.Single(item.Lines);
            var entries = _trace.Entries;
            StartAndFinish(entries, SpoTraceOperation.Query, ItemName, "SELECT");
            StartAndFinish(entries, SpoTraceOperation.Load, LineName, "SELECT");
        }
    }

    [ConformanceFact]
    public async Task TheAsyncCallsTraceTheSame()
    {
        var model = Traced();
        Guid id;
        await using (var space = Open(model))
        {
            _trace.Clear();
            var item = space.CreateObject<TcItem>();
            item.Name = MarkerText;
            item.Amount = MarkerNumber;
            id = item.Id;
            await space.CommitChangesAsync();
        }

        await using (var space = Open(model))
        {
            var item = await space.GetObjectByKeyAsync<TcItem>(id);
            Assert.NotNull(item);
            Assert.Single(await space.Query<TcItem>().Where(x => x.Amount == MarkerNumber).ToListAsync());
            item.Amount = MarkerNumber - 1;
            await space.CommitChangesAsync();
            space.Delete(item);
            await space.CommitChangesAsync();
        }

        var entries = _trace.Entries;
        Assert.Equal(1, StartAndFinish(entries, SpoTraceOperation.Insert, ItemName, "INSERT").Finish.Rows);
        Assert.Equal(1, StartAndFinish(entries, SpoTraceOperation.Get, ItemName, "SELECT").Finish.Rows);
        Assert.Equal(1, StartAndFinish(entries, SpoTraceOperation.Query, ItemName, "SELECT").Finish.Rows);
        Assert.Equal(1, StartAndFinish(entries, SpoTraceOperation.Update, ItemName, "UPDATE").Finish.Rows);
        Assert.Equal(1, StartAndFinish(entries, SpoTraceOperation.Delete, ItemName, "UPDATE").Finish.Rows);
        AssertNoValue(entries, id.ToString("D"), id.ToString("N"), (MarkerNumber - 1).ToString(CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void AConstraintViolationIsAnErrorEventThatCarriesNoValue()
    {
        var model = Traced();
        using (var space = Open(model))
        {
            var note = space.CreateObject<TcNote>(MarkerKey);
            note.Text = MarkerText;
            space.CommitChanges();
        }
        _trace.Clear();

        using (var space = Open(model))
        {
            // The same key again: the database refuses the row, and its own message quotes the key.
            var again = space.CreateObject<TcNote>(MarkerKey);
            again.Text = MarkerText;
            Assert.ThrowsAny<SpoConstraintViolationException>(space.CommitChanges);
        }

        var entries = _trace.Entries;
        var failed = Assert.Single(entries, e => e.Id == SpoTraceEvent.CommandFailed);
        Assert.NotNull(failed.Command);
        Assert.Equal(SpoTraceOperation.Insert, failed.Command.Operation);
        Assert.Equal(NoteName, failed.Command.Entity);
        Assert.NotNull(failed.Exception);
        Assert.True(typeof(Exception).IsAssignableFrom(failed.Exception));
        Assert.Null(failed.Rows);
        // The failed statement has a start and no finish.
        Assert.Contains(entries, e => e.Id == SpoTraceEvent.CommandStart && ReferenceEquals(e.Command, failed.Command));
        Assert.DoesNotContain(entries, e => e.Id == SpoTraceEvent.CommandFinish && ReferenceEquals(e.Command, failed.Command));
        AssertNoValue(entries);
    }

    [ConformanceFact]
    public void CreatingTheTablesIsTracedAsSchemaStatements()
    {
        var model = Traced();

        using (Open(model))
        {
        }

        var entries = _trace.Entries;
        var schema = Of(entries, SpoTraceOperation.Schema);
        Assert.Equal(entries.Count, schema.Count);
        Assert.True(schema.Count(e => e.Id == SpoTraceEvent.CommandStart) >= 3, $"{schema.Count} schema events");
        Assert.Equal(schema.Count(e => e.Id == SpoTraceEvent.CommandStart), schema.Count(e => e.Id == SpoTraceEvent.CommandFinish));
        Assert.All(schema, e => Assert.Null(e.Command!.Entity));
        Assert.Equal(3, schema.Count(e => e.Id == SpoTraceEvent.CommandStart && e.Command!.Sql.TrimStart().StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase)));

        // The second open finds the schema checked: no statement of this kind runs again.
        _trace.Clear();
        using (Open(model))
        {
        }
        Assert.Empty(_trace.Entries);
    }

    [ConformanceFact]
    public void DisposingWithUncommittedChangesTracesOneLineWithTheCountAndTheClassNames()
    {
        var model = Traced();
        var id = Seed(model);
        Guid newId;
        using (var space = Open(model))
        {
            var loaded = space.GetObjectByKey<TcItem>(id)!;
            loaded.Name = MarkerText + "-changed";
            var added = space.CreateObject<TcItem>();
            added.Name = MarkerText;
            newId = added.Id;
            space.CreateObject<TcNote>(MarkerKey).Text = MarkerText;
            space.Delete(space.Query<TcLine>().Single());
            _trace.Clear();
        }

        var entry = Assert.Single(_trace.Entries);
        Assert.Equal(SpoTraceEvent.ChangesDiscarded, entry.Id);
        Assert.Null(entry.Command);
        Assert.NotNull(entry.Message);
        // Four changes of three classes, each class named once; no key and no value.
        Assert.Contains("4", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"{ItemName}, {LineName}, {NoteName}", entry.Message, StringComparison.Ordinal);
        AssertNoValue([entry], id.ToString("D"), id.ToString("N"), newId.ToString("D"), newId.ToString("N"));
    }

    [ConformanceFact]
    public async Task DisposingWithoutChangesOrAfterACommitTracesNoLine()
    {
        var model = Traced();
        var id = Seed(model);
        using (var space = Open(model))
        {
            var item = space.GetObjectByKey<TcItem>(id)!;
            item.Amount = 5;
            space.CommitChanges();
            _trace.Clear();
        }
        Assert.Empty(_trace.Entries);

        // The async dispose traces the same line.
        await using (var space = Open(model))
        {
            space.CreateObject<TcItem>().Name = "x";
            _trace.Clear();
        }
        Assert.Equal(SpoTraceEvent.ChangesDiscarded, Assert.Single(_trace.Entries).Id);
    }

    [ConformanceFact]
    public void AThrowingTraceDoesNotFailACommitAndIsReportedOnce()
    {
        var model = Traced();
        Guid id;
        using (var space = Open(model))
        {
            _trace.Clear();
            // The trace throws from the start event of the commit's statement.
            _trace.ThrowOn = e => e == SpoTraceEvent.CommandStart;
            var item = space.CreateObject<TcItem>();
            item.Name = "kept";
            id = item.Id;
            space.CommitChanges();
            _trace.ThrowOn = null;

            // The commit went through, and the next trace call first reports the failure, once.
            Assert.False(space.IsModified);
            Assert.Equal(1, space.Query<TcItem>().Count());
            Assert.NotNull(space.FindObject<TcItem>(x => x.Name == "kept"));
        }

        var failures = _trace.Entries.Where(e => e.Id == SpoTraceEvent.TraceFailed).ToList();
        var failure = Assert.Single(failures);
        Assert.Null(failure.Command);
        Assert.Equal(typeof(InvalidOperationException), failure.Exception);
        using var check = Open(model);
        Assert.Equal("kept", check.GetObjectByKey<TcItem>(id)!.Name);
        Assert.Single(_trace.Entries, e => e.Id == SpoTraceEvent.TraceFailed);
    }

    [ConformanceFact]
    public void ATraceThatAlwaysThrowsChangesNoResult()
    {
        var model = Traced();
        _trace.ThrowOn = _ => true;

        Guid id;
        using (var space = Open(model))
        {
            var item = space.CreateObject<TcItem>();
            item.Name = "one";
            id = item.Id;
            space.CommitChanges();
            item.Name = "two";
            space.CommitChanges();
            space.CreateObject<TcItem>().Name = "discarded"; // the dispose line throws as well
        }

        using (var space = Open(model))
        {
            Assert.Equal("two", space.GetObjectByKey<TcItem>(id)!.Name);
            Assert.Equal(1, space.Query<TcItem>().Count());
            // A failing statement still fails with its own error, not the trace's.
            space.CreateObject<TcNote>(MarkerKey);
            space.CommitChanges();
        }
        using (var space = Open(model))
        {
            space.CreateObject<TcNote>(MarkerKey);
            Assert.ThrowsAny<SpoConstraintViolationException>(space.CommitChanges);
        }
        Assert.Empty(_trace.Entries);
    }

    [ConformanceFact]
    public void WhileTheTraceIsNotActiveItSeesNothingAndAStatementAllocatesNothingForIt()
    {
        // Enough rounds that the cost of an active trace, which grows with every statement, stands well clear of the driver's noise, which does not.
        const int Rounds = 50;
        long commandsInMeasure = 0;

        // The same work on a model without a trace, with a trace that is switched off, and with one that is on.
        long Measure(SpoModel model, RecordingTrace? trace, bool active)
        {
            if (trace is not null)
                trace.IsActive = true;
            Guid id;
            using (var seed = Open(model))
            {
                var seeded = seed.CreateObject<TcItem>();
                seeded.Name = "measured";
                id = seeded.Id;
                seed.CommitChanges();
            }

            using var space = Open(model);
            var item = space.GetObjectByKey<TcItem>(id)!;
            var missing = Guid.Parse("0198a7c2-5b1e-7c3d-9a4f-0000000000f2");
            if (trace is not null)
                trace.IsActive = active;

            long Run(int rounds)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < rounds; i++)
                {
                    // A get by key that reaches the database (the key is not tracked), and a one-row commit.
                    _ = space.GetObjectByKey<TcItem>(missing);
                    item.Amount++;
                    space.CommitChanges();
                }
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }

            Run(5); // warm up
            trace?.Clear();
            var created = model.Trace?.CommandsCreated ?? 0;
            // The smallest of three: a driver may allocate a little more now and then (a buffer it grows), never less.
            var bytes = Math.Min(Run(Rounds), Math.Min(Run(Rounds), Run(Rounds)));
            commandsInMeasure = (model.Trace?.CommandsCreated ?? 0) - created;
            return bytes;
        }

        var without = Measure(Model(null), null, active: false);

        // Exact part: while the trace is off, no command event is created and the trace is told nothing. (That the two calls a
        // statement makes for the trace allocate zero bytes is measured exactly, without a driver, in SpoTraceSinkTests.)
        var off = new RecordingTrace();
        var whenOff = Measure(Model(off), off, active: false);
        Assert.Equal(0, commandsInMeasure);
        Assert.Empty(off.Entries);

        // While it is on, every statement of the measured rounds has its command event: two statements per round, three runs.
        var on = new RecordingTrace();
        var whenOn = Measure(Model(on), on, active: true);
        Assert.Equal(3 * Rounds * 2, commandsInMeasure);
        Assert.NotEmpty(on.Entries);

        // Bytes: "off" is compared with "on", never with "no trace". The run without a trace comes first in the process and is
        // not a steady base: on SQLite it was 8 to 13 kilobytes above "off" in about one run of ten, which is as much as the
        // trace costs. "On" must be above "off" by at least a small object per statement (the command event alone is larger): a
        // trace that allocated per statement while it is off would bring the two together and fail here.
        // Not on PostgreSQL: its driver grows and trims buffers, so the same rounds differ by 10 to 20 kilobytes from run to run
        // (measured on the gate: 10 120 and 18 952 bytes beside trace costs of 40 184 and 28 040). No margin separates the two
        // there, so a byte rule could only pass by chance. The exact parts above hold on every provider, and they are what
        // "sees nothing" means.
        if (NewProvider().Name == "PostgreSQL")
            return;
        const int StatementsPerRun = Rounds * 2;
        const int SmallestEventBytes = 48;
        Assert.True(whenOn - whenOff >= StatementsPerRun * SmallestEventBytes,
            $"no trace {without} bytes, trace off {whenOff} bytes, trace on {whenOn} bytes (on above off by {whenOn - whenOff}, at least {StatementsPerRun * SmallestEventBytes} expected)");
    }
}
