using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Failures of batched writes (card P1.F6.10): a failed batch names its row, and the commit never goes on after a result it cannot explain.</summary>
public abstract class BatchFailureTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    /// <summary>The number of UPDATE statements a save of many versioned rows runs on this provider when one row is not found: a server batches them (1), a database in the process runs one per row until the failing one.</summary>
    protected virtual int? ExpectedUpdateStatements => null;

    private ISpoObjectSpaceFactory Factory(int? batchSize = 100)
    {
        var definition = new SpoModelBuilder().AddModule<BatchedInsertModule>().UseTrace(trace).Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.BatchSize = batchSize));
    }

    private int Statements(SpoTraceOperation operation) =>
        trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart && e.Command?.Operation == operation);

    private static void AddRows(ISpoObjectSpace space, int count, int firstKey = 1)
    {
        for (var i = 0; i < count; i++)
        {
            var row = space.CreateObject<BiRow>(firstKey + i);
            row.Name = "row " + (i + 1);
            row.Marker = i;
        }
    }

    [ConformanceFact]
    public void ADuplicateInRow57Of100NamesThatRowAndNothingIsWritten()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            AddRows(seed, 1, firstKey: 57);
            seed.CommitChanges();
        }

        using var space = factory.CreateObjectSpace();
        AddRows(space, 100);
        var error = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());

        Assert.Equal(typeof(BiRow).FullName, error.Entity);
        Assert.Equal(new SpoKeyValue(57), error.Key);
        Assert.DoesNotContain("INSERT", error.Message, StringComparison.OrdinalIgnoreCase);
        using var check = factory.CreateObjectSpace();
        Assert.Equal(1, check.Query<BiRow>().Count()); // only the seeded row
        Assert.Equal(100, space.ModifiedObjects.Count); // the objects stay tracked
    }

    [ConformanceFact]
    public void ADuplicateInsideATransactionBlockNamesItsRowAndTheBlockKeepsEarlierWrites()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            AddRows(seed, 1, firstKey: 1_057);
            seed.CommitChanges();
        }

        using var space = factory.CreateObjectSpace();
        space.ExecuteInTransaction(_ =>
        {
            AddRows(space, 10, firstKey: 2_000);
            space.CommitChanges(); // an earlier write of the block

            AddRows(space, 100, firstKey: 1_001); // row 1 057 exists: the 57th
            var error = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
            Assert.Equal(new SpoKeyValue(1_057), error.Key);

            // The block is still usable: a new commit works and the earlier write is intact.
            foreach (var row in space.ModifiedObjects.OfType<BiRow>().ToList())
                if (row.Id is >= 1_001 and < 1_101)
                    space.Delete(row);
            AddRows(space, 3, firstKey: 3_000);
            space.CommitChanges();
        });

        using var check = factory.CreateObjectSpace();
        var keys = check.Query<BiRow>().Select(r => r.Id).ToList().Order().ToList();
        Assert.Equal([.. new[] { 1_057 }.Concat(Enumerable.Range(2_000, 10)).Concat(Enumerable.Range(3_000, 3))], keys);
    }

    [ConformanceFact]
    public void AVersionConflictInABatchNamesItsRowAndNothingIsWritten()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            for (var i = 0; i < 100; i++)
                seed.CreateObject<BiNote>("note " + i).Name = "old";
            seed.CommitChanges();
        }

        using var space = factory.CreateObjectSpace();
        var notes = space.Query<BiNote>().ToList();
        Assert.Equal(100, notes.Count);
        var victim = notes.Single(n => n.Id == "note 57");
        using (var other = factory.CreateObjectSpace())
        {
            other.GetObjectByKey<BiNote>("note 57")!.Name = "changed elsewhere";
            other.CommitChanges();
        }
        foreach (var note in notes)
            note.Name = "new";
        trace.Clear();

        var conflict = Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges());

        Assert.Equal(new SpoKeyValue("note 57"), conflict.Key);
        Assert.Same(victim, conflict.Object);
        if (ExpectedUpdateStatements is { } expected)
            Assert.Equal(expected, Statements(SpoTraceOperation.Update)); // no re-run to find the row
        using var check = factory.CreateObjectSpace();
        Assert.Equal(["changed elsewhere"], check.Query<BiNote>().Select(n => n.Name).ToList().Distinct().Where(n => n != "old").ToList());
    }

    [ConformanceFact]
    public void BatchedUpdatesSoftDeletesRestoresAndPurgesGiveTheSameStateAsRowByRow()
    {
        (List<string> Updated, List<string> Remaining) Run(int batchSize, string prefix)
        {
            using var factory = Factory(batchSize);
            using (var seed = factory.CreateObjectSpace())
            {
                for (var i = 0; i < 40; i++)
                    seed.CreateObject<BiNote>(prefix + i).Name = "old";
                for (var i = 0; i < 40; i++)
                    seed.CreateObject<BiRow>(i + (prefix == "a" ? 0 : 100)).Name = "old";
                seed.CommitChanges();
            }
            using (var space = factory.CreateObjectSpace())
            {
                var notes = space.Query<BiNote>().ToList().Where(n => n.Id.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
                for (var i = 0; i < notes.Count; i++)
                {
                    if (i % 4 == 0)
                        space.Delete(notes[i]);
                    else
                        notes[i].Name = "new " + (i % 3);
                }
                var rows = space.Query<BiRow>().ToList().Where(r => r.Id >= (prefix == "a" ? 0 : 100) && r.Id < (prefix == "a" ? 40 : 140)).ToList();
                foreach (var row in rows)
                {
                    if (row.Id % 5 == 0)
                        space.Delete(row);
                    else
                        row.Marker = (row.Id % 100) * 2;
                }
                var result = space.CommitChanges();
                Assert.Equal(40 + 40, result.Updated.Count + result.Deleted.Count + result.Purged.Count);
            }
            using var check = factory.CreateObjectSpace();
            return ([.. check.Query<BiNote>().ToList().Where(n => n.Id.StartsWith(prefix, StringComparison.Ordinal)).Select(n => $"{n.Id}|{n.Name}|v{n.Version}").Order(StringComparer.Ordinal)],
                [.. check.Query<BiRow>().ToList().Where(r => r.Id >= (prefix == "a" ? 0 : 100) && r.Id < (prefix == "a" ? 40 : 140)).Select(r => $"{r.Id % 100}|{r.Marker}").Order(StringComparer.Ordinal)]);
        }

        var single = Run(1, "a");
        var batched = Run(100, "b");

        Assert.Equal(single.Updated.Select(x => x[1..]), batched.Updated.Select(x => x[1..]));
        Assert.Equal(single.Remaining, batched.Remaining);
        Assert.Equal(30, single.Updated.Count);
        Assert.Equal(32, single.Remaining.Count);
    }

    [ConformanceFact]
    public void AKeyHeldByADeletedRowStillFailsWithSpo1071InsideABatchAndInsideABlock()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            seed.CreateObject<BiNote>("held").Name = "old";
            seed.CommitChanges();
        }
        using (var seed = factory.CreateObjectSpace())
        {
            seed.Delete(seed.GetObjectByKey<BiNote>("held")!);
            seed.CommitChanges();
        }

        using var space = factory.CreateObjectSpace();
        space.ExecuteInTransaction(_ =>
        {
            space.CreateObject<BiNote>("early").Name = "kept";
            space.CommitChanges();

            for (var i = 0; i < 20; i++)
                space.CreateObject<BiNote>("fresh " + i).Name = "n" + i;
            space.CreateObject<BiNote>("held").Name = "again";
            var error = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

            Assert.Equal(SpoObjectSpaceException.IdHeldByDeletedRow, error.Code);
            Assert.Equal(new SpoKeyValue("held"), error.Key);
            // The block is still usable; its earlier write is intact.
            foreach (var note in space.ModifiedObjects.OfType<BiNote>().Where(n => n.Id is "held").ToList())
                space.Delete(note);
            space.CreateObject<BiNote>("late").Name = "ok";
            space.CommitChanges();
        });

        using var check = factory.CreateObjectSpace();
        Assert.Contains("early", check.Query<BiNote>().Select(n => n.Id).ToList());
        Assert.Contains("late", check.Query<BiNote>().Select(n => n.Id).ToList());
    }

    [ConformanceFact]
    public void AUniqueViolationInRow57OfABatchedUpdateNamesThatRowAndNothingIsWritten()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            for (var i = 1; i <= 100; i++)
                seed.CreateObject<BiWide>(i).Code = "c" + i;
            seed.CreateObject<BiWide>(500).Code = "taken";
            seed.CommitChanges();
        }

        using var space = factory.CreateObjectSpace();
        foreach (var row in space.Query<BiWide>().ToList().Where(r => r.Id <= 100))
            row.Code = row.Id == 57 ? "taken" : "n" + row.Id;

        var error = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());

        if (ExpectedUpdateStatements is not null) // a server batches the rows and names the failing one on the re-run; a database in the process stops at it
            Assert.Equal(new SpoKeyValue(57), error.Key);
        using var check = factory.CreateObjectSpace();
        Assert.Equal(Enumerable.Range(1, 100).Select(i => "c" + i).Append("taken").Order(StringComparer.Ordinal),
            check.Query<BiWide>().Select(r => r.Code).ToList().Order(StringComparer.Ordinal));
    }

    private static string Describe(BiWide r) =>
        $"{r.Id % 1000}|{r.Text}|{r.Number}|{r.Big}|{r.Money?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}|{r.Real}|{r.Flag}|{r.Other}"
        + $"|{r.When?.Ticks}|{r.WhenOffset?.UtcTicks}|{r.Day}|{r.Time?.Ticks}|{(r.Blob is null ? "null" : Convert.ToHexString(r.Blob))}";

    private List<string> UpdateWide(int batchSize, int first, Action<BiWide, int> change)
    {
        using var factory = Factory(batchSize);
        using (var seed = factory.CreateObjectSpace())
        {
            for (var i = 1; i <= 40; i++)
            {
                var r = seed.CreateObject<BiWide>(first + i);
                r.Code = "c" + (first + i);
                r.Text = "t" + i;
                r.Number = i;
                r.Big = i * 10_000_000_000L;
                r.Money = i + 0.25m;
                r.Real = i / 4.0;
                r.Flag = i % 2 == 0;
                r.Other = new Guid(i, 0, 0, [1, 2, 3, 4, 5, 6, 7, 8]);
                r.When = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(i * 10);
                r.WhenOffset = new DateTimeOffset(2026, 2, 3, 4, 5, 6, TimeSpan.Zero).AddTicks(i * 10);
                r.Day = new DateOnly(2026, 1, 1).AddDays(i);
                r.Time = new TimeOnly(1, 2, 3).Add(TimeSpan.FromTicks(i * 10));
                r.Blob = [(byte)i, 1, 2];
            }
            seed.CommitChanges();
        }
        using (var space = factory.CreateObjectSpace())
        {
            foreach (var row in space.Query<BiWide>().ToList().Where(r => r.Id > first && r.Id <= first + 40))
                change(row, row.Id - first);
            space.CommitChanges();
        }
        using var check = factory.CreateObjectSpace();
        return [.. check.Query<BiWide>().ToList().Where(r => r.Id > first && r.Id <= first + 40).OrderBy(r => r.Id).Select(Describe)];
    }

    [ConformanceFact]
    public void NullsAndValuesMixedAcrossRowsOfABatchedUpdateReadBackExactlyAndEqualRowByRow()
    {
        static void Change(BiWide r, int i)
        {
            // Each column is NULL in a different set of rows, so the arrays hold NULL elements at changing positions.
            r.Text = i % 2 == 0 ? null : "new " + i;
            r.Number = i % 3 == 0 ? null : -i;
            r.Big = i % 4 == 0 ? null : long.MaxValue - i;
            r.Money = i % 5 == 0 ? null : i + 0.5m;
            r.Real = i % 6 == 0 ? null : i * 1.5;
            r.Flag = i % 7 == 0 ? null : i % 2 == 1;
            r.Other = i % 8 == 0 ? null : new Guid(i, 1, 1, [9, 9, 9, 9, 9, 9, 9, 9]);
            r.When = i % 9 == 0 ? null : new DateTime(2027, 5, 6, 7, 8, 9, DateTimeKind.Utc).AddTicks(i * 10);
            r.WhenOffset = i % 10 == 0 ? null : new DateTimeOffset(2027, 6, 7, 8, 9, 10, TimeSpan.Zero).AddTicks(i * 10);
            r.Day = i % 11 == 0 ? null : new DateOnly(2027, 1, 1).AddDays(i);
            r.Time = i % 12 == 0 ? null : new TimeOnly(5, 6, 7).Add(TimeSpan.FromTicks(i * 10));
            r.Blob = i % 13 == 0 ? null : [(byte)i, 9];
        }

        var batched = UpdateWide(100, 1000, Change);
        var single = UpdateWide(1, 2000, Change);

        Assert.Equal(single, batched);
        Assert.Equal(40, batched.Count);
        Assert.Contains($"|{-1}|", batched[0]);
        Assert.Contains("||", batched[11]); // row 12: Number NULL, Time NULL and more
    }

    [ConformanceFact]
    public void InjectionStringsInABatchedUpdateAreStoredAndReadBackExactly()
    {
        string[] hostile =
        [
            "O'Brien", "'; DROP TABLE \"BiWide\"; --", "x' OR '1'='1", "a -- comment", "/* block */ end", "back\\slash \\' quote",
            "semi;colon;", "percent % and _ under", "\"double\" quotes", "$1 @p0 :p0 ?", "') UNION SELECT 1 --", "unicode \u00e9\u4e2d\U0001F600",
        ];

        var stored = UpdateWide(100, 1000, (r, i) => r.Text = hostile[i % hostile.Length]);

        for (var i = 1; i <= 40; i++)
            Assert.Equal(hostile[i % hostile.Length], stored[i - 1].Split('|')[1]);
    }
}
