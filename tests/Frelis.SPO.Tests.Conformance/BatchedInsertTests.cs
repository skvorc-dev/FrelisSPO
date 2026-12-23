using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("f30e3c01-f1ff-4e60-84e1-4dbcb8084ca7")]
public partial class BiRow : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Marker { get => field; set => SetPropertyValue(nameof(Marker), ref field, value); }
}

[SpoEntity("9c5b7701-f8d3-4747-b134-a8f63ea53eb1")]
public partial class BiParent : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("7d84c5ed-d9e4-4cc6-9280-f0ef2bc7e6e0")]
public partial class BiChild : SPOLiteObject<Guid>
{
    [SpoField(2), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(1), SpoAssociation("BiChild-Parent")] public partial BiParent Parent { get; set; }

    [SpoKeyOf(nameof(Parent))] public partial Guid ParentId { get; }
}

// Soft delete and versioning on (the defaults).
[SpoEntity("6f915c21-7fd8-4a29-bdaa-5281ed77a8d4")]
public partial class BiNote : SPOObject<string>
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    // D-125: only the entity's own code sets these; the tests use them where an application would have its own method.
    public string OwnId { get => Id; set => Id = value; }
}

// Versioned, with a unique code and one nullable field of each storage type, for the batched updates of BatchFailureTests.
[SpoEntity("3e8a1b52-6c47-4d09-a7f1-5b2d9c0e4a63")]
[SpoIndex(nameof(Code), Unique = true)]
public partial class BiWide : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(20)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(200)] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
    [SpoField(3)] public int? Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(4)] public long? Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }
    [SpoField(5)][SpoPrecision(18, 2)] public decimal? Money { get => field; set => SetPropertyValue(nameof(Money), ref field, value); }
    [SpoField(6)] public double? Real { get => field; set => SetPropertyValue(nameof(Real), ref field, value); }
    [SpoField(7)] public bool? Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    [SpoField(8)] public Guid? Other { get => field; set => SetPropertyValue(nameof(Other), ref field, value); }
    [SpoField(9)] public DateTime? When { get => field; set => SetPropertyValue(nameof(When), ref field, value); }
    [SpoField(10)] public DateTimeOffset? WhenOffset { get => field; set => SetPropertyValue(nameof(WhenOffset), ref field, value); }
    [SpoField(11)] public DateOnly? Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(12)] public TimeOnly? Time { get => field; set => SetPropertyValue(nameof(Time), ref field, value); }
    [SpoField(13)] public byte[]? Blob { get => field; set => SetPropertyValue(nameof(Blob), ref field, value); }
}

public sealed class BatchedInsertModule : ISpoModule
{
    // The hierarchy of HierarchySaveTests and the item, plain row and tag with their link tables of BulkStatementTests serve the tests of card P1.F6.9b.
    public IEnumerable<EntityMetadata> Entities =>
        [BiRow.SpoMetadata, BiParent.SpoMetadata, BiChild.SpoMetadata, BiNote.SpoMetadata, BiWide.SpoMetadata,
         HsDocument.SpoMetadata, HsInvoice.SpoMetadata, HsReceipt.SpoMetadata, HsCreditNote.SpoMetadata, HsPartialCredit.SpoMetadata,
         BkItem.SpoMetadata, BkRaw.SpoMetadata, BkTag.SpoMetadata];
}

/// <summary>Batched inserts (card P1.F6.9, D-96): runs of new rows go in multi-row statements, with the same result as row by row.</summary>
public abstract class BatchedInsertTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    private ISpoObjectSpaceFactory Factory(int? batchSize = 100)
    {
        var definition = new SpoModelBuilder().AddModule<BatchedInsertModule>().UseTrace(trace).Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.BatchSize = batchSize));
    }

    private int InsertStatements() => trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart && e.Command?.Operation == SpoTraceOperation.Insert);

    private static void AddRows(ISpoObjectSpace space, int count, int firstKey = 1)
    {
        for (var i = 0; i < count; i++)
        {
            var row = space.CreateObject<BiRow>(firstKey + i);
            row.Name = "row " + (i + 1);
            row.Marker = (i + 1) * 3;
        }
    }

    [ConformanceFact]
    public void ABatchSizeBelowOneIsRefusedAndNullTakesTheDefault()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoDataLayerOptions().BatchSize = 0);
        Assert.Null(new SpoDataLayerOptions().BatchSize);
    }

    [ConformanceFact]
    public void ThousandInsertsInOneCommitGoInTheBucketStatementsNotThousand()
    {
        using var factory = Factory();
        using (var space = factory.CreateObjectSpace())
        {
            AddRows(space, 1_000);
            trace.Clear();
            Assert.Equal(1_000, space.CommitChanges().Inserted.Count);
        }

        Assert.Equal(10, InsertStatements()); // 10 × 100 rows
        using var check = factory.CreateObjectSpace();
        var rows = check.Query<BiRow>().ToList();
        Assert.Equal(1_000, rows.Count);
        // Every row kept its own values: a marker that follows the key.
        Assert.All(rows, r => Assert.Equal(r.Id * 3, r.Marker));
        Assert.All(rows, r => Assert.Equal("row " + r.Id, r.Name));
    }

    [ConformanceFact]
    public void WithoutABatchSizeTheProviderDefaultAppliesOneOnSqliteAndBucketsOnTheServers()
    {
        using var factory = Factory(batchSize: null);
        using var space = factory.CreateObjectSpace();
        AddRows(space, 30);
        trace.Clear();
        space.CommitChanges();

        // In the process there is no round trip to save (measured), so SQLite writes row by row unless asked.
        Assert.Equal(NewProvider().Name == "SQLite" ? 30 : 4, InsertStatements()); // 16 + 8 + 4 + 2
        Assert.Equal(30, space.Query<BiRow>().Count());
    }

    [ConformanceFact]
    public void ARunIsSplitIntoTheLargestBucketsThatFit()
    {
        using var factory = Factory();
        using var space = factory.CreateObjectSpace();
        AddRows(space, 57);
        trace.Clear();
        space.CommitChanges();

        Assert.Equal(4, InsertStatements()); // 32 + 16 + 8 + 1
        Assert.Equal(57, space.Query<BiRow>().Count());
    }

    [ConformanceFact]
    public void ABatchSizeCapsTheRowsOfAStatementAndOneWritesRowByRow()
    {
        using (var factory = Factory(batchSize: 10))
        using (var space = factory.CreateObjectSpace())
        {
            AddRows(space, 30);
            trace.Clear();
            space.CommitChanges();
            Assert.Equal(5, InsertStatements()); // 8 + 8 + 8 + 4 + 2: no statement above the size
        }
        trace.Clear();
        using (var factory = Factory(batchSize: 1))
        using (var space = factory.CreateObjectSpace())
        {
            AddRows(space, 30, firstKey: 100);
            trace.Clear();
            space.CommitChanges();
            Assert.Equal(30, InsertStatements());
            Assert.Equal(60, space.Query<BiRow>().Count());
        }
    }

    [ConformanceFact]
    public void ObjectsOfTwoEntitiesCreatedInterleavedAreWrittenInRunsAfterTheirParents()
    {
        using var factory = Factory();
        using var space = factory.CreateObjectSpace();
        for (var i = 0; i < 20; i++)
        {
            var parent = space.CreateObject<BiParent>();
            parent.Name = "p" + i;
            var child = space.CreateObject<BiChild>();
            child.Name = "c" + i;
            child.Parent = parent;
        }
        trace.Clear();
        space.CommitChanges();

        Assert.Equal(4, InsertStatements()); // 20 parents: 16 + 4, then 20 children: 16 + 4
        Assert.Equal(20, space.Query<BiChild>().Count());
        Assert.All(space.Query<BiChild>().ToList(), c => Assert.Equal("p" + c.Name[1..], c.Parent.Name));
    }

    [ConformanceFact]
    public void ABatchSizeOfOneGivesTheSameContentAndResultAsTheDefaultForAMixedCommit()
    {
        var injection = "'); DROP TABLE BiRow; --";
        (int Inserted, List<string> Content) Run(int? batchSize, int firstKey)
        {
            using var factory = Factory(batchSize);
            using var space = factory.CreateObjectSpace();
            AddRows(space, 45, firstKey);
            space.CreateObject<BiRow>(firstKey + 1_000).Name = injection;
            for (var i = 0; i < 12; i++)
            {
                var parent = space.CreateObject<BiParent>();
                parent.Name = $"parent {firstKey} {i}";
                var child = space.CreateObject<BiChild>();
                child.Name = $"child {firstKey} {i}";
                child.Parent = parent;
                space.CreateObject<BiNote>($"note {firstKey} {i}").Name = "n" + i;
            }
            var result = space.CommitChanges();
            using var check = factory.CreateObjectSpace();
            var content = check.Query<BiRow>().ToList().Where(r => r.Id >= firstKey && r.Id <= firstKey + 1_000).Select(r => $"{r.Id - firstKey}|{r.Name}|{r.Marker}")
                .Concat(check.Query<BiChild>().ToList().Where(c => c.Name.StartsWith("child " + firstKey + " ", StringComparison.Ordinal))
                    .Select(c => $"{c.Name.Replace(" " + firstKey + " ", " ", StringComparison.Ordinal)}|{c.Parent.Name.Replace(" " + firstKey + " ", " ", StringComparison.Ordinal)}"))
                .Concat(check.Query<BiNote>().ToList().Where(n => n.Id.StartsWith("note " + firstKey + " ", StringComparison.Ordinal))
                    .Select(n => $"{n.Id.Replace(" " + firstKey + " ", " ", StringComparison.Ordinal)}|{n.Name}|v{n.Version}|{n.IsDeleted}"))
                .Order(StringComparer.Ordinal).ToList();
            return (result.Inserted.Count, content);
        }

        var single = Run(1, 100);
        var batched = Run(100, 5_000);

        Assert.Equal(single.Inserted, batched.Inserted);
        Assert.Equal(single.Content, batched.Content);
        Assert.Contains(single.Content, c => c.Contains(injection, StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void AKeyHeldByADeletedRowInsideABatchStillFailsWithSpo1071NamingThatKey()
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
        for (var i = 0; i < 20; i++)
            space.CreateObject<BiNote>("fresh " + i).Name = "n" + i;
        space.CreateObject<BiNote>("held").Name = "again";
        for (var i = 20; i < 30; i++)
            space.CreateObject<BiNote>("fresh " + i).Name = "n" + i;

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal(SpoObjectSpaceException.IdHeldByDeletedRow, error.Code);
        Assert.Equal(new SpoKeyValue("held"), error.Key);
        // Nothing of the failed commit stayed.
        using var check = factory.CreateObjectSpace();
        Assert.Equal(0, check.Query<BiNote>().Count()); // the held row is deleted, so it is hidden too
    }

    [ConformanceFact]
    public void ADuplicateOfALiveRowInsideABatchIsTheUsualUniqueViolationAndNothingIsWritten()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            AddRows(seed, 1, firstKey: 57);
            seed.CommitChanges();
        }

        using var space = factory.CreateObjectSpace();
        AddRows(space, 100, firstKey: 1); // row 57 exists
        var error = Assert.ThrowsAny<Exception>(() => space.CommitChanges());

        Assert.IsAssignableFrom<Frelis.SPO.Abstractions.Exceptions.SpoUniqueViolationException>(error);
        using var check = factory.CreateObjectSpace();
        Assert.Equal(1, check.Query<BiRow>().Count());
    }

    // ---- Hierarchy classes and link tables (card P1.F6.9b)

    private static void AddCreditNotes(ISpoObjectSpace space, string prefix, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var note = space.CreateObject<HsCreditNote>();
            (note.Number, note.Reason) = ($"{prefix}-n{i}", "reason " + i);
        }
    }

    [ConformanceFact]
    public void ObjectsOfAHierarchyClassGoInBucketStatementsLevelByLevel()
    {
        using var factory = Factory();
        using (var space = factory.CreateObjectSpace())
        {
            AddCreditNotes(space, "a", 20); // two tables: root and own
            for (var i = 0; i < 10; i++)
            {
                var invoice = space.CreateObject<HsInvoice>(); // one table: the root's
                (invoice.Number, invoice.Customer, invoice.Total) = ("a-i" + i, "customer " + i, i);
            }
            for (var i = 0; i < 20; i++)
            {
                var part = space.CreateObject<HsPartialCredit>(); // root and the credit note's table
                (part.Number, part.Reason, part.Share) = ("a-p" + i, "partial " + i, i * 2);
            }
            trace.Clear();
            Assert.Equal(50, space.CommitChanges().Inserted.Count);
        }

        // Credit notes 16 + 4 for the root rows and again for the own table, invoices 8 + 2, partial credits 16 + 4 twice.
        Assert.Equal(4 + 2 + 4, InsertStatements());
        using var check = factory.CreateObjectSpace();
        Assert.Equal(50, check.Query<HsDocument>().Count());
        var notes = check.Query<HsCreditNote>().ToList();
        Assert.Equal(40, notes.Count); // credit notes and their partial classes
        Assert.All(notes.OfType<HsPartialCredit>(), p => Assert.Equal(int.Parse(p.Number[3..], System.Globalization.CultureInfo.InvariantCulture) * 2, p.Share));
        Assert.All(notes.Where(n => n is not HsPartialCredit), n => Assert.Equal("reason " + n.Number[3..], n.Reason));
        Assert.All(check.Query<HsInvoice>().ToList(), i => Assert.Equal("customer " + i.Number[3..], i.Customer));
    }

    [ConformanceFact]
    public void ADuplicateInARunOfHierarchyObjectsIsTheUsualUniqueViolationAndNothingIsWritten()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            var note = seed.CreateObject<HsCreditNote>();
            (note.Number, note.Reason) = ("a-n7", "taken");
            seed.CommitChanges();
        }

        using var space = factory.CreateObjectSpace();
        AddCreditNotes(space, "a", 20); // the number a-n7 exists
        var error = Assert.ThrowsAny<Exception>(() => space.CommitChanges());

        Assert.IsAssignableFrom<Frelis.SPO.Abstractions.Exceptions.SpoUniqueViolationException>(error);
        using var check = factory.CreateObjectSpace();
        Assert.Equal(["taken"], check.Query<HsCreditNote>().ToList().Select(n => n.Reason));
    }

    [ConformanceFact]
    public void AddedLinksGoInBucketStatements()
    {
        using var factory = Factory();
        using (var space = factory.CreateObjectSpace())
        {
            var tags = new List<BkTag>();
            for (var i = 0; i < 20; i++)
            {
                var tag = space.CreateObject<BkTag>("t" + i);
                tag.Name = "tag " + i;
                tags.Add(tag);
                var item = space.CreateObject<BkItem>(i + 1);
                (item.Name, item.Amount) = ("item " + i, i);
                item.Tags.Add(tag);
                if (i > 0 && i % 2 == 0)
                    item.Tags.Add(tags[0]);
            }
            trace.Clear();
            space.CommitChanges();
        }

        // 20 tags and 20 items: 16 + 4 each; 29 link rows (every second item from the third on also links tag t0): 16 + 8 + 4 + 1.
        Assert.Equal(2 + 2 + 4, InsertStatements());
        using var check = factory.CreateObjectSpace();
        var items = check.Query<BkItem>().ToList();
        Assert.Equal(20, items.Count);
        Assert.All(items, i => Assert.Contains("t" + (i.Id - 1), i.Tags.Select(t => t.Id)));
        Assert.Equal(10, check.GetObjectByKey<BkTag>("t0")!.Items.Count);
    }

    [ConformanceFact]
    public void ABatchSizeOfOneGivesTheSameHierarchyAndLinkRowsAsTheDefault()
    {
        var hostile = "'); DROP TABLE HsDocument; --";
        (int Inserted, List<string> Content) Run(int? batchSize, string prefix)
        {
            using var factory = Factory(batchSize);
            using var space = factory.CreateObjectSpace();
            AddCreditNotes(space, prefix, 21);
            var odd = space.CreateObject<HsCreditNote>();
            (odd.Number, odd.Reason) = (prefix + "-odd", hostile);
            for (var i = 0; i < 9; i++)
            {
                var receipt = space.CreateObject<HsReceipt>();
                (receipt.Number, receipt.Amount) = ($"{prefix}-r{i}", i + 100);
                var tag = space.CreateObject<BkTag>($"{prefix}t{i}");
                tag.Name = "tag " + i;
                var item = space.CreateObject<BkItem>(i + 1 + (batchSize == 1 ? 0 : 100));
                (item.Name, item.Amount) = ("item " + i, i);
                item.Tags.Add(tag);
            }
            var result = space.CommitChanges();
            using var check = factory.CreateObjectSpace();
            var content = check.Query<HsCreditNote>().ToList().Where(n => n.Number.StartsWith(prefix, StringComparison.Ordinal)).Select(n => $"{n.Number[prefix.Length..]}|{n.Reason}|v{n.Version}")
                .Concat(check.Query<HsReceipt>().ToList().Where(r => r.Number.StartsWith(prefix, StringComparison.Ordinal)).Select(r => $"{r.Number[prefix.Length..]}|{r.Amount}"))
                .Concat(check.Query<BkItem>().ToList().Where(i => i.Tags.Any(t => t.Id.StartsWith(prefix, StringComparison.Ordinal))).Select(i => $"{i.Name}|{string.Join(",", i.Tags.Select(t => t.Id[prefix.Length..]))}"))
                .Order(StringComparer.Ordinal).ToList();
            return (result.Inserted.Count, content);
        }

        var single = Run(1, "s");
        var batched = Run(100, "b");

        Assert.Equal(single.Inserted, batched.Inserted);
        Assert.Equal(single.Content, batched.Content);
        Assert.Contains(batched.Content, c => c.Contains(hostile, StringComparison.Ordinal));
    }

    private static string Describe(BiWide r) =>
        $"{r.Id % 1000}|{r.Code}|{r.Text}|{r.Number}|{r.Big}|{r.Money?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}|{r.Real}|{r.Flag}|{r.Other}"
        + $"|{r.When?.Ticks}|{r.WhenOffset?.UtcTicks}|{r.Day}|{r.Time?.Ticks}|{(r.Blob is null ? "null" : Convert.ToHexString(r.Blob))}";

    private List<string> InsertWide(int batchSize, int first, Action<BiWide, int> populate)
    {
        using var factory = Factory(batchSize);
        using (var space = factory.CreateObjectSpace())
        {
            for (var i = 1; i <= 40; i++)
            {
                var r = space.CreateObject<BiWide>(first + i);
                r.Code = "c" + (first + i);
                populate(r, i);
            }
            space.CommitChanges();
        }
        using var check = factory.CreateObjectSpace();
        return [.. check.Query<BiWide>().ToList().Where(r => r.Id > first && r.Id <= first + 40).OrderBy(r => r.Id).Select(Describe)];
    }

    [ConformanceFact]
    public void NullsAndValuesMixedAcrossRowsOfABatchedInsertReadBackExactlyAndEqualRowByRow()
    {
        static void Populate(BiWide r, int i)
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

        var batched = InsertWide(100, 1000, Populate);
        var single = InsertWide(1, 2000, Populate);

        Assert.Equal(
            single.Select(s => s.Replace("|c2", "|c1", StringComparison.Ordinal)),
            batched);
        Assert.Equal(40, batched.Count);
        Assert.Contains($"|{-1}|", batched[0]);
        Assert.Contains("||", batched[11]); // row 12: Number NULL, Time NULL and more
    }

    [ConformanceFact]
    public void InjectionStringsInABatchedInsertAreStoredAndReadBackExactly()
    {
        string[] hostile =
        [
            "O'Brien", "'; DROP TABLE \"BiWide\"; --", "x' OR '1'='1", "a -- comment", "/* block */ end", "back\\slash \\' quote",
            "semi;colon;", "percent % and _ under", "\"double\" quotes", "$1 @p0 :p0 ?", "') UNION SELECT 1 --", "unicode \u00e9\u4e2d\U0001F600",
        ];

        var stored = InsertWide(100, 1000, (r, i) => r.Text = hostile[i % hostile.Length]);

        for (var i = 1; i <= 40; i++)
            Assert.Equal(hostile[i % hostile.Length], stored[i - 1].Split('|')[2]);
    }
}
