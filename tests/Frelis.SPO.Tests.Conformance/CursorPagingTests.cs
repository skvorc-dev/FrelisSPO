using System.Buffers.Text;
using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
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

[SpoEntity("0199f1d0-7a10-7b2c-9e41-3d5a6b7c8d01")]
public partial class KsRegion : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("0199f1d0-7a10-7b2c-9e41-3d5a6b7c8d02")]
public partial class KsRow : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int? Score { get => field; set => SetPropertyValue(nameof(Score), ref field, value); }
    [SpoField(3)] public int Bucket { get => field; set => SetPropertyValue(nameof(Bucket), ref field, value); }
    [SpoField(4)] public DateTime? Due { get => field; set => SetPropertyValue(nameof(Due), ref field, value); }
    [SpoField(5), SpoMaxLength(40)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(6), SpoAssociation("KsRow-Region")] public partial KsRegion? Region { get; set; }
    [SpoField(7), SpoCollation("hr-HR", IgnoreCase = true), SpoMaxLength(40)] public string Word { get => field; set => SetPropertyValue(nameof(Word), ref field, value); } = "";
    [SpoField(8), SpoCollation("hr-HR"), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(9), SpoMaxLength(2000)] public string? Long { get => field; set => SetPropertyValue(nameof(Long), ref field, value); }
}

public sealed class CursorPagingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [KsRegion.SpoMetadata, KsRow.SpoMetadata];
}

/// <summary>
/// Card P1.F18.4: <c>ToPageAfter</c>, keyset paging with a signed cursor. Every order is checked against offset paging on the same data (the same
/// sequence, no row skipped or repeated), and every refused cursor is refused before a statement runs.
/// </summary>
public abstract class CursorPagingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    private static readonly byte[] KeyA = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    private static readonly byte[] KeyB = Enumerable.Range(101, 40).Select(i => (byte)i).ToArray();

    private SpoModel Model(params byte[][] keys)
    {
        var builder = new SpoModelBuilder().AddModule<CursorPagingModule>().UseTrace(trace);
        return (keys.Length == 0 ? builder : builder.UseCursorKeys(keys.Select(k => (ReadOnlyMemory<byte>)k))).Build(NewProvider());
    }

    private int Statements() => trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart);

    private static readonly string[] Names = ["a", "A", "a ", "á", "b", "B", "b ", "c", "ab", "%", "_", "'; DROP TABLE KsRow; --"];
    private static readonly string[] Words = ["c", "č", "ć", "C", "d", "dž", "đ", "s", "š", "S", "z", "ž"];

    // Seeded rows: scores with many NULLs and ties, dates with NULLs, notes with NULLs, a region that is missing for a third of the rows.
    private void Seed(SpoModel model, int rows = 70, int seed = 7, bool allNullScore = false)
    {
        var random = new Random(seed);
        using var space = Open(model);
        var regions = new[] { "west", "north", "east" }.Select((name, i) =>
        {
            var region = space.CreateObject<KsRegion>(i + 1);
            region.Name = name;
            return region;
        }).ToArray();
        for (var i = 0; i < rows; i++)
        {
            var row = space.CreateObject<KsRow>();
            row.Name = Names[random.Next(Names.Length)];
            row.Score = allNullScore || random.Next(3) == 0 ? null : random.Next(5);
            row.Bucket = random.Next(4);
            row.Due = random.Next(3) == 0 ? null : new DateTime(2026, 1, 1 + random.Next(4), 0, 0, 0, DateTimeKind.Utc);
            row.Note = random.Next(3) == 0 ? null : Names[random.Next(Names.Length)];
            row.Region = random.Next(3) == 0 ? null : regions[random.Next(regions.Length)];
            row.Word = Words[random.Next(Words.Length)];
            row.Title = Words[random.Next(Words.Length)];
        }
        space.CommitChanges();
    }

    private static List<Guid> ViaCursor(IQueryable<KsRow> query, int size, int limit = 500)
    {
        var ids = new List<Guid>();
        string? cursor = null;
        for (var pages = 0; pages < limit; pages++)
        {
            var page = query.ToPageAfter(cursor, size);
            Assert.True(page.Items.Count <= size);
            ids.AddRange(page.Items.Select(r => r.Id));
            if ((cursor = page.NextCursor) is null)
                return ids;
            Assert.Equal(size, page.Items.Count); // a next cursor means a full page
        }
        throw new InvalidOperationException("the cursor never ended");
    }

    private static List<Guid> ViaOffset(IQueryable<KsRow> query, int size)
    {
        var ids = new List<Guid>();
        for (var number = 1; ; number++)
        {
            var page = query.ToPage(number, size, count: false);
            ids.AddRange(page.Items.Select(r => r.Id));
            if (!page.HasNext)
                return ids;
        }
    }

    private void AssertSamePages(Func<IQueryable<KsRow>, IQueryable<KsRow>> order, int rows = 70, bool allNullScore = false)
    {
        var model = Model();
        Seed(model, rows, allNullScore: allNullScore);
        using var space = Open(model);
        var query = order(space.Query<KsRow>());
        foreach (var size in new[] { 1, 3, 7, 25, 100 })
        {
            var expected = ViaOffset(query, size);
            Assert.Equal(rows, expected.Count);
            Assert.Equal(expected, ViaCursor(query, size));
        }
    }

    [ConformanceFact]
    public void CursorValuesShareATemplateAndDifferentOrdersUseDifferentShapes()
    {
        var model = Model();
        Seed(model, 12);
        using var space = Open(model);
        var cache = model.StatementCache!; // The model enables the statement cache by default.
        var rows = space.Query<KsRow>();
        var query = rows.OrderBy(r => r.Bucket).ThenByDescending(r => r.Id);
        var expected = query.Select(r => r.Id).ToList();
        var first = query.ToPageAfter(null, 2);
        var second = query.ToPageAfter(first.NextCursor, 2);
        Assert.NotNull(second.NextCursor);
        var warm = cache.RenderedWarm;
        var hits = cache.Hits;
        var third = query.ToPageAfter(second.NextCursor, 2);
        Assert.Equal(expected.Take(6), first.Items.Concat(second.Items).Concat(third.Items).Select(r => r.Id));
        Assert.Equal(warm + 1, cache.RenderedWarm);
        Assert.Equal(hits + 1, cache.Hits);

        var misses = cache.Misses;
        var descending = rows.OrderByDescending(r => r.Bucket).ThenByDescending(r => r.Id);
        var descendingFirst = descending.ToPageAfter(null, 2);
        descending.ToPageAfter(descendingFirst.NextCursor, 2);
        var byId = rows.OrderBy(r => r.Id);
        var byIdFirst = byId.ToPageAfter(null, 2);
        byId.ToPageAfter(byIdFirst.NextCursor, 2);
        Assert.Equal(misses + 2, cache.Misses); // Each new order has one definition plan and can learn both SQL forms.
    }

    [ConformanceFact]
    public void ANullableKeyAscendingGivesTheNullBucketFirstWithoutSkipsOrRepeats() => AssertSamePages(q => q.OrderBy(r => r.Score));

    [ConformanceFact]
    public void ANullableKeyDescendingGivesTheNullBucketLast() => AssertSamePages(q => q.OrderByDescending(r => r.Score));

    [ConformanceFact]
    public void AColumnThatIsNullEverywhereIsOneBucketAcrossPages() => AssertSamePages(q => q.OrderBy(r => r.Score), 30, allNullScore: true);

    [ConformanceFact]
    public void MixedDirectionsWithSeveralNullableKeysPageLikeOffsets() =>
        AssertSamePages(q => q.OrderBy(r => r.Bucket).ThenByDescending(r => r.Score).ThenBy(r => r.Name));

    [ConformanceFact]
    public void ADateAndANullableNoteDescendingAndAscending() =>
        AssertSamePages(q => q.OrderByDescending(r => r.Due).ThenBy(r => r.Note));

    [ConformanceFact]
    public void AKeyReadThroughAReferenceThatIsMissingForSomeRowsPagesLikeOffsets() =>
        AssertSamePages(q => q.OrderBy(r => r.Region!.Name).ThenByDescending(r => r.Bucket));

    [ConformanceFact]
    public void ATextKeyWithCaseAccentAndTrailingSpaceVariantsPagesLikeOffsets() =>
        AssertSamePages(q => q.OrderBy(r => r.Name));

    [ConformanceFact]
    public void TextKeysWithADeclaredCollationUseItInTheComparison() =>
        AssertSamePages(q => q.OrderBy(r => r.Word).ThenBy(r => r.Title));

    [ConformanceFact]
    public void AnExplicitCultureCollationOnTheOrderIsUsedByTheKeyset() =>
        AssertSamePages(q => q.OrderBy(r => r.Title, StringComparer.Create(CultureInfo.GetCultureInfo("hr-HR"), ignoreCase: false)).ThenByDescending(r => r.Score));

    [ConformanceFact]
    public void NonNullKeysInOneDirectionPageLikeOffsetsWhereARowValueFormIsUsed() =>
        AssertSamePages(q => q.OrderBy(r => r.Bucket).ThenBy(r => r.Id));

    [ConformanceFact]
    public void NonNullKeysDescendingPageLikeOffsets() =>
        AssertSamePages(q => q.OrderByDescending(r => r.Bucket).ThenByDescending(r => r.Id));

    [ConformanceFact]
    public void ThePrimaryKeyInTheMiddleEndsTheKeysetAndLaterKeysDoNotMatter() =>
        AssertSamePages(q => q.OrderBy(r => r.Bucket).ThenByDescending(r => r.Id).ThenBy(r => r.Name));

    [ConformanceFact]
    public void ARepeatedKeyIsLeftOutOfTheKeyset() =>
        AssertSamePages(q => q.OrderBy(r => r.Score).ThenBy(r => r.Bucket).ThenByDescending(r => r.Score).ThenBy(r => r.Bucket));

    [ConformanceFact]
    public void ARepeatedOrderKeyInAPlainQueryRunsAndKeepsTheFirstDirection()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var plain = space.Query<KsRow>().OrderBy(r => r.Bucket).ThenBy(r => r.Name).ThenByDescending(r => r.Bucket).Select(r => r.Id).ToList();
        var once = space.Query<KsRow>().OrderBy(r => r.Bucket).ThenBy(r => r.Name).Select(r => r.Id).ToList();
        Assert.Equal(once, plain);
    }

    [ConformanceFact]
    public void FiltersAndIncludeAreKeptAndTheCountIsTheWholeQuery()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var query = space.Query<KsRow>().Where(r => r.Bucket != 2).OrderBy(r => r.Score).Include(r => r.Region);
        var expected = space.Query<KsRow>().Where(r => r.Bucket != 2).OrderBy(r => r.Score).Select(r => r.Id).ToList();

        var first = query.ToPageAfter(null, 10, count: true);
        Assert.Equal(expected.Count, first.TotalCount);
        var second = query.ToPageAfter(first.NextCursor, 10, count: true);
        Assert.Equal(expected.Count, second.TotalCount); // the whole query, not what follows the cursor
        Assert.Equal(expected.Skip(10).Take(10), second.Items.Select(r => r.Id));
        Assert.All(second.Items, r => Assert.NotEqual(2, r.Bucket));
        Assert.Equal(expected.Count > 10, first.HasNext);
        Assert.Null(query.ToPageAfter(null, 10).TotalCount);
    }

    [ConformanceFact]
    public void ThePageEndsExactlyAtTheLastRowWithoutANextCursor()
    {
        var model = Model();
        Seed(model, 6);
        using var space = Open(model);
        var query = space.Query<KsRow>().OrderBy(r => r.Name);

        Assert.Null(query.ToPageAfter(null, 6).NextCursor);
        Assert.Null(query.ToPageAfter(null, 7).NextCursor);
        var five = query.ToPageAfter(null, 5);
        Assert.NotNull(five.NextCursor);
        Assert.Single(query.ToPageAfter(five.NextCursor, 5).Items);
        Assert.Null(query.ToPageAfter(five.NextCursor, 5).NextCursor);
    }

    [ConformanceFact]
    public void ACommittedChangeDoesNotMoveTheCursorOfATiedPage()
    {
        static Guid Id(byte suffix) => new(0x0199f1d0, 0x7a10, 0x7b2c, 0x9e, 0x41, 0x3d, 0x5a, 0x6b, 0x7c, 0x8d, suffix);

        static void Add(ISpoObjectSpace space, byte suffix)
        {
            var row = space.CreateObject<KsRow>(Id(suffix));
            row.Name = suffix.ToString(CultureInfo.InvariantCulture);
            row.Bucket = 1;
        }

        var model = Model();
        using (var seed = Open(model))
        {
            foreach (byte suffix in new byte[] { 10, 20, 30, 40, 50 })
                Add(seed, suffix);
            seed.CommitChanges();
        }

        string firstCursor;
        using (var read = Open(model))
        {
            var first = read.Query<KsRow>().OrderBy(r => r.Bucket).ToPageAfter(null, 2, count: true);
            Assert.Equal([Id(10), Id(20)], first.Items.Select(r => r.Id));
            Assert.Equal(5, first.TotalCount);
            firstCursor = Assert.IsType<string>(first.NextCursor);
        }

        using (var write = Open(model))
        {
            write.Delete(write.GetObjectByKey<KsRow>(Id(10))!);
            write.Delete(write.GetObjectByKey<KsRow>(Id(20))!);
            write.Delete(write.GetObjectByKey<KsRow>(Id(40))!);
            Add(write, 15);
            Add(write, 25);
            write.CommitChanges();
        }

        string secondCursor;
        using (var read = Open(model))
        {
            var query = read.Query<KsRow>().OrderBy(r => r.Bucket);
            var second = query.ToPageAfter(firstCursor, 2, count: true);
            Assert.Equal([Id(25), Id(30)], second.Items.Select(r => r.Id));
            Assert.Equal(4, second.TotalCount);
            secondCursor = Assert.IsType<string>(second.NextCursor);

            var last = query.ToPageAfter(secondCursor, 2, count: true);
            Assert.Equal(Id(50), Assert.Single(last.Items).Id);
            Assert.Equal(4, last.TotalCount);
            Assert.False(last.HasNext);
            Assert.Null(last.NextCursor);

            var offset = query.ToPage(2, 2);
            Assert.Equal([Id(30), Id(50)], offset.Items.Select(r => r.Id));
            Assert.Equal(4, offset.TotalCount);
            Assert.False(offset.HasNext);
            Assert.Empty(query.ToPage(3, 2).Items);
        }

        using (var write = Open(model))
        {
            write.Delete(write.GetObjectByKey<KsRow>(Id(50))!);
            write.CommitChanges();
        }

        using var reader = Open(model);
        var beyond = reader.Query<KsRow>().OrderBy(r => r.Bucket).ToPageAfter(secondCursor, 2, count: true);
        Assert.Empty(beyond.Items);
        Assert.Equal(3, beyond.TotalCount);
        Assert.False(beyond.HasNext);
        Assert.Null(beyond.NextCursor);
    }

    [ConformanceFact]
    public void AnEmptyTableGivesAnEmptyPage()
    {
        using var space = Open(Model());
        var page = space.Query<KsRow>().OrderBy(r => r.Name).ToPageAfter(null, 5, count: true);
        Assert.Empty(page.Items);
        Assert.Null(page.NextCursor);
        Assert.False(page.HasNext);
        Assert.Equal(0, page.TotalCount);
    }

    [ConformanceFact]
    public async Task TheAsyncTwinGivesTheSamePages()
    {
        var model = Model();
        Seed(model, 20);
        using var space = Open(model);
        var query = space.Query<KsRow>().OrderByDescending(r => r.Score);
        var sync = query.ToPageAfter(null, 8);
        var twin = await query.ToPageAfterAsync(null, 8, cancellationToken: default);
        Assert.Equal(sync.Items.Select(r => r.Id), twin.Items.Select(r => r.Id));
        Assert.Equal(sync.NextCursor, twin.NextCursor);
        await Assert.ThrowsAsync<OperationCanceledException>(() => query.ToPageAfterAsync(null, 8, cancellationToken: new CancellationToken(true)));
    }

    [ConformanceFact]
    public void ARowEditedInMemoryOrMarkedForDeleteDoesNotMoveTheCursor()
    {
        var model = Model();
        Seed(model, 30);
        using var space = Open(model);
        var query = space.Query<KsRow>().OrderBy(r => r.Name);
        var expected = ViaOffset(space.Query<KsRow>().OrderBy(r => r.Name), 5);

        var first = query.ToPageAfter(null, 5);
        var last = first.Items[^1];
        last.Name = "zzz-edited"; // its in-memory value would sort after every row
        var edited = query.ToPageAfter(null, 5);
        Assert.Equal(first.NextCursor, edited.NextCursor); // the cursor is the database row's, not the tracked instance's
        Assert.Equal(expected.Skip(5).Take(5), query.ToPageAfter(edited.NextCursor, 5).Items.Select(r => r.Id));

        space.Delete(last);
        var hidden = query.ToPageAfter(null, 5);
        Assert.Equal(4, hidden.Items.Count);
        Assert.Equal(first.NextCursor, hidden.NextCursor);
        Assert.Equal(expected.Skip(5).Take(5), query.ToPageAfter(hidden.NextCursor, 5).Items.Select(r => r.Id));
    }

    [ConformanceFact]
    public void ValuesThatLookLikeSqlStayDataInTheKeysAndTheTableSurvives()
    {
        var model = Model();
        Seed(model, 40);
        using (var space = Open(model))
        {
            var tricky = space.CreateObject<KsRow>();
            tricky.Name = "' OR '1'='1";
            tricky.Note = "x'; DELETE FROM KsRow; --";
            space.CommitChanges();
        }
        using var reader = Open(model);
        var query = reader.Query<KsRow>().OrderBy(r => r.Note).ThenBy(r => r.Name);

        Assert.Equal(ViaOffset(query, 4), ViaCursor(query, 4));
        Assert.Equal(41, reader.Query<KsRow>().Count());
    }

    // The cursor of a page of the query below, and a way to make the query "another" one.
    private (ISpoObjectSpace Space, SpoModel Model, string Cursor) FirstCursor(params byte[][] keys)
    {
        var model = Model(keys);
        Seed(model, 30);
        var space = Open(model);
        return (space, model, space.Query<KsRow>().OrderBy(r => r.Score).ToPageAfter(null, 5).NextCursor!);
    }

    private void AssertRefused(SpoCursorFailure failure, string code, Action call)
    {
        trace.Clear();
        var error = Assert.Throws<SpoCursorException>(call);
        Assert.Equal(failure, error.Failure);
        Assert.Equal(code, error.Code);
        Assert.Equal(0, Statements()); // refused before any SQL
    }

    private static string Flip(string cursor, int byteIndex, byte mask = 0x01)
    {
        var bytes = Base64Url.DecodeFromChars(cursor);
        bytes[byteIndex] ^= mask;
        return Base64Url.EncodeToString(bytes);
    }

    [ConformanceFact]
    public void ABitFlippedInAnyPartOfTheCursorIsRefusedAndTheMessageDoesNotEchoIt()
    {
        var (space, _, cursor) = FirstCursor();
        using (space)
        {
            var query = space.Query<KsRow>().OrderBy(r => r.Score);
            var length = Base64Url.DecodeFromChars(cursor).Length;
            AssertRefused(SpoCursorFailure.Invalid, "SPO1282", () => query.ToPageAfter(Flip(cursor, 0), 5)); // version
            AssertRefused(SpoCursorFailure.Expired, "SPO1283", () => query.ToPageAfter(Flip(cursor, 3), 5)); // key id: unknown
            AssertRefused(SpoCursorFailure.Invalid, "SPO1282", () => query.ToPageAfter(Flip(cursor, 12), 5)); // fingerprint: the signature covers it
            AssertRefused(SpoCursorFailure.Invalid, "SPO1282", () => query.ToPageAfter(Flip(cursor, 27), 5)); // a value
            AssertRefused(SpoCursorFailure.Invalid, "SPO1282", () => query.ToPageAfter(Flip(cursor, length - 1), 5)); // the signature
            var error = Assert.Throws<SpoCursorException>(() => query.ToPageAfter(Flip(cursor, 27), 5));
            Assert.DoesNotContain(cursor, error.ToString(), StringComparison.Ordinal);
            Assert.Null(error.InnerException);
            Assert.DoesNotContain(trace.Entries, e => e.Message?.Contains(cursor, StringComparison.Ordinal) == true);
        }
    }

    [ConformanceFact]
    public void ATruncatedOrExtendedOrMalformedCursorIsInvalid()
    {
        var (space, _, cursor) = FirstCursor();
        using (space)
        {
            var query = space.Query<KsRow>().OrderBy(r => r.Score);
            foreach (var bad in new[] { string.Empty, " ", cursor[..^4], cursor[..^1], cursor[..40], cursor + "AAAA", cursor + "A", cursor + "=", cursor.Replace('-', '+').Replace('_', '/') + "=", " " + cursor,
                cursor + "\n", cursor.Insert(10, " "), new string('A', 77), new string('A', 1025), new string('A', 2048), "!" + cursor[1..] })
            {
                if (bad == cursor.Replace('-', '+').Replace('_', '/') + "=" && !(cursor.Contains('-') || cursor.Contains('_')))
                    continue; // nothing to swap in this cursor; the padding case below covers it
                AssertRefused(SpoCursorFailure.Invalid, "SPO1282", () => query.ToPageAfter(bad, 5));
            }
            AssertRefused(SpoCursorFailure.Invalid, "SPO1282", () => query.ToPageAfter(cursor + "=", 5));
        }
    }

    [ConformanceFact]
    public void ACursorWithAChangedSpareBitIsNotCanonicalAndRefused()
    {
        var (space, _, cursor) = FirstCursor();
        using (space)
        {
            // The last character of a text whose byte count is not a multiple of 3 holds spare bits; changing them decodes to the same bytes.
            var alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
            var variants = alphabet.Select(c => cursor[..^1] + c).Where(v => v != cursor).ToList();
            var original = Base64Url.DecodeFromChars(cursor);
            var same = variants.Where(v =>
            {
                try
                {
                    return Base64Url.DecodeFromChars(v).AsSpan().SequenceEqual(original);
                }
                catch (FormatException)
                {
                    return false;
                }
            }).ToList();
            var query = space.Query<KsRow>().OrderBy(r => r.Score);
            foreach (var variant in same)
                AssertRefused(SpoCursorFailure.Invalid, "SPO1282", () => query.ToPageAfter(variant, 5));
        }
    }

    [ConformanceFact]
    public void AnOversizedCursorIsRefusedBeforeAnySignatureIsComputed()
    {
        // Keys of its own: a model without keys signs with the process-wide ring, whose MAC counter every parallel test moves.
        var (space, model, cursor) = FirstCursor(KeyA);
        using (space)
        {
            var query = space.Query<KsRow>().OrderBy(r => r.Score);
            var before = model.CursorKeys.MacComputations;
            AssertRefused(SpoCursorFailure.Invalid, "SPO1282", () => query.ToPageAfter(new string('A', 2048), 5));
            AssertRefused(SpoCursorFailure.Invalid, "SPO1282", () => query.ToPageAfter(cursor + new string('A', 1024), 5));
            Assert.Equal(before, model.CursorKeys.MacComputations);
            AssertRefused(SpoCursorFailure.Invalid, "SPO1282", () => query.ToPageAfter(Flip(cursor, 27), 5));
            Assert.True(model.CursorKeys.MacComputations > before); // a cursor of the right size is checked
        }
    }

    [ConformanceFact]
    public void ACursorOfAnotherQueryIsRefusedAsNotThisQuery()
    {
        var (space, _, cursor) = FirstCursor();
        using (space)
        {
            var rows = space.Query<KsRow>();
            AssertRefused(SpoCursorFailure.NotThisQuery, "SPO1284", () => rows.Where(r => r.Bucket != 1).OrderBy(r => r.Score).ToPageAfter(cursor, 5));
            AssertRefused(SpoCursorFailure.NotThisQuery, "SPO1284", () => rows.Where(r => r.Bucket > 1).OrderBy(r => r.Score).ToPageAfter(cursor, 5));
            AssertRefused(SpoCursorFailure.NotThisQuery, "SPO1284", () => rows.OrderByDescending(r => r.Score).ToPageAfter(cursor, 5));
            AssertRefused(SpoCursorFailure.NotThisQuery, "SPO1284", () => rows.OrderBy(r => r.Bucket).ToPageAfter(cursor, 5));
            AssertRefused(SpoCursorFailure.NotThisQuery, "SPO1284", () => rows.OrderBy(r => r.Score).ThenBy(r => r.Name).ToPageAfter(cursor, 5));
            AssertRefused(SpoCursorFailure.NotThisQuery, "SPO1284", () => rows.IncludeDeleted().OrderBy(r => r.Score).ToPageAfter(cursor, 5));
            AssertRefused(SpoCursorFailure.NotThisQuery, "SPO1284", () => rows.OnlyDeleted().OrderBy(r => r.Score).ToPageAfter(cursor, 5));
            AssertRefused(SpoCursorFailure.NotThisQuery, "SPO1284", () => space.Query<KsRegion>().OrderBy(r => r.Name).ToPageAfter(cursor, 5));
            // The same query, another page size and a count are the same query.
            Assert.NotEmpty(rows.OrderBy(r => r.Score).ToPageAfter(cursor, 3, count: true).Items);
        }
    }

    [ConformanceFact]
    public void ACursorOfAnotherKeySetIsExpiredAndAnOldKeyStillVerifiesWhileListed()
    {
        var (space, _, cursor) = FirstCursor(KeyA);
        space.Dispose();
        var model = Model(KeyB, KeyA); // rotated: new first, old kept
        using (var rotated = Open(model))
        {
            var query = rotated.Query<KsRow>().OrderBy(r => r.Score);
            var next = query.ToPageAfter(cursor, 5);
            Assert.NotNull(next.NextCursor);
            var onlyB = Model(KeyB);
            using var removed = Open(onlyB);
            AssertRefused(SpoCursorFailure.Expired, "SPO1283", () => removed.Query<KsRow>().OrderBy(r => r.Score).ToPageAfter(cursor, 5));
            // The new cursor is signed by the first key: it verifies under B alone.
            Assert.NotEmpty(removed.Query<KsRow>().OrderBy(r => r.Score).ToPageAfter(next.NextCursor, 5).Items);
        }
    }

    [ConformanceFact]
    public void ConfiguredKeysMakeTheSameCursorInAnotherModelInstance()
    {
        var (space, _, cursor) = FirstCursor(KeyA);
        using (space)
        {
            var again = Model(KeyA);
            using var other = Open(again);
            var query = other.Query<KsRow>().OrderBy(r => r.Score);
            Assert.Equal(cursor, query.ToPageAfter(null, 5).NextCursor); // same keys and query give the same text
            Assert.NotEmpty(query.ToPageAfter(cursor, 5).Items);
        }
    }

    [ConformanceFact]
    public void ShapesThatAreNotAnEntityPageAreRefusedBeforeAnyStatement()
    {
        var model = Model();
        Seed(model, 5);
        using var space = Open(model);
        var rows = space.Query<KsRow>();
        trace.Clear();

        Assert.Equal("SPO1280", Assert.Throws<SpoPagingException>(() => rows.ToPageAfter(null, 5)).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => rows.OrderBy(r => r.Name).Skip(1).ToPageAfter(null, 5)).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => rows.OrderBy(r => r.Name).Take(3).ToPageAfter(null, 5)).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => rows.OrderBy(r => r.Name).Select(r => r.Name).ToPageAfter(null, 5)).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => rows.GroupBy(r => r.Bucket).Select(g => new { g.Key }).OrderBy(g => g.Key).ToPageAfter(null, 5)).Code);
        Assert.Throws<ArgumentOutOfRangeException>(() => rows.OrderBy(r => r.Name).ToPageAfter(null, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => rows.OrderBy(r => r.Name).ToPageAfter(null, 1001));
        Assert.Throws<ArgumentNullException>(() => ((IQueryable<KsRow>)null!).ToPageAfter(null, 5));
        Assert.Equal(0, Statements());
    }

    [ConformanceFact]
    public void ATokenThatDoesNotFitThe1024CharactersIsNotIssuedAndNamesNoValue()
    {
        var model = Model();
        using (var space = Open(model))
        {
            for (var i = 0; i < 3; i++)
            {
                var row = space.CreateObject<KsRow>();
                row.Long = new string((char)('a' + i), 900) + "-secret-marker";
            }
            space.CommitChanges();
        }
        using var reader = Open(model);
        var error = Assert.Throws<SpoCursorException>(() => reader.Query<KsRow>().OrderBy(r => r.Long).ToPageAfter(null, 1));
        Assert.Equal((SpoCursorFailure.NotIssuable, "SPO1285"), (error.Failure, error.Code));
        Assert.Contains("KsRow", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-marker", error.Message, StringComparison.Ordinal);
        // The last page needs no cursor, so it is read.
        Assert.Equal(3, reader.Query<KsRow>().OrderBy(r => r.Long).ToPageAfter(null, 3).Items.Count);
    }

    [ConformanceFact]
    public void ACursorOfAnotherTenantIsNotThisQueryAndEachTenantPagesOnlyItsOwnRows()
    {
        var tenantA = new Guid("0195f3a0-0000-7000-8000-0000000000a1");
        var tenantB = new Guid("0195f3a0-0000-7000-8000-0000000000b2");
        var model = new SpoModelBuilder().AddModule<TenantIsolationModule>().UseTenantMode().UseTrace(trace)
            .UseCursorKeys([(ReadOnlyMemory<byte>)KeyA]).Build(NewProvider());
        foreach (var (tenant, prefix) in new[] { (tenantA, "a"), (tenantB, "b") })
        {
            using var writer = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = tenant));
            for (var i = 1; i <= 6; i++)
                writer.CreateObject<TiAccount>(i).Name = prefix + i;
            writer.CommitChanges();
        }
        using var ofA = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = tenantA));
        using var ofB = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = tenantB));

        var first = ofA.Query<TiAccount>().OrderBy(x => x.Name).ToPageAfter(null, 4);
        Assert.Equal(["a1", "a2", "a3", "a4"], first.Items.Select(x => x.Name));
        Assert.Equal(["a5", "a6"], ofA.Query<TiAccount>().OrderBy(x => x.Name).ToPageAfter(first.NextCursor, 4).Items.Select(x => x.Name));
        AssertRefused(SpoCursorFailure.NotThisQuery, "SPO1284", () => ofB.Query<TiAccount>().OrderBy(x => x.Name).ToPageAfter(first.NextCursor, 4));
        Assert.Equal(["b1", "b2", "b3", "b4"], ofB.Query<TiAccount>().OrderBy(x => x.Name).ToPageAfter(null, 4).Items.Select(x => x.Name));
    }

    [ConformanceFact]
    public void AClassOfAHierarchyWithOwnTablesPagesBySortKeysOfItsOwnTableAndOfTheRoot()
    {
        var model = new SpoModelBuilder().AddModule<HierarchyQueryModule>().UseCursorKeys([(ReadOnlyMemory<byte>)KeyA]).Build(NewProvider());
        using (var writer = Open(model))
        {
            string[] reasons = ["damaged", "late", "damaged", "wrong", "late", "damaged", "lost"];
            for (var i = 0; i < reasons.Length; i++)
            {
                if (i % 3 == 1)
                {
                    var refund = writer.CreateObject<HqRefund>();
                    (refund.Number, refund.Reason, refund.Bank) = ($"N-{i % 4}", reasons[i], "bank");
                }
                else
                {
                    var credit = writer.CreateObject<HqCreditNote>();
                    (credit.Number, credit.Reason) = ($"N-{i % 4}", reasons[i]);
                }
            }
            writer.CommitChanges();
        }
        using var space = Open(model);
        var query = space.Query<HqCreditNote>().OrderByDescending(x => x.Reason).ThenBy(x => x.Number);
        var expected = new List<Guid>();
        for (var number = 1; ; number++)
        {
            var page = query.ToPage(number, 2, count: false);
            expected.AddRange(page.Items.Select(x => x.Id));
            if (!page.HasNext)
                break;
        }
        var actual = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = query.ToPageAfter(cursor, 2);
            actual.AddRange(page.Items.Select(x => x.Id));
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.Equal(7, expected.Count);
        Assert.Equal(expected, actual);
    }
}
