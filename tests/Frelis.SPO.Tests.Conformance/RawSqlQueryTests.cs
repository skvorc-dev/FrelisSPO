using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Raw SQL reads (card P1.F21.1, D-136): values are parameters, identifiers are quoted by the provider, scalars come back through the
/// provider's storage formats, and a call runs in the open block. Result classes are card P1.F21.2; the refusals are card P1.F21.3a.
/// </summary>
public abstract class RawSqlQueryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace _trace = new();

    private SpoModel Model() => new SpoModelBuilder().AddModule<BulkStatementModule>().UseTrace(_trace).Build(NewProvider());

    // Items 1..4 (a..d, amounts 10..40); item 1 is soft-deleted afterwards.
    private SpoModel Seeded()
    {
        var model = Model();
        using (var space = Open(model))
        {
            for (var i = 1; i <= 4; i++)
            {
                var item = space.CreateObject<BkItem>(i);
                (item.Name, item.Amount) = (((char)('a' + i - 1)).ToString(), i * 10);
            }
            space.CommitChanges();
        }
        using (var space = Open(model))
        {
            space.Query<BkItem>().Where(x => x.Id == 1).ExecuteDelete();
        }
        return model;
    }

    [ConformanceFact]
    public void EveryScalarTypeRoundTripsThroughAHoleInTheProvidersStoredForm()
    {
        using var space = Open(Model());
        var guid = Guid.CreateVersion7();
        var moment = new DateTime(2026, 11, 20, 8, 30, 15, DateTimeKind.Utc).AddTicks(10);
        var offset = new DateTimeOffset(2026, 11, 20, 8, 30, 15, TimeSpan.Zero);

        Assert.Equal(["a'b"], space.Raw<string>($"SELECT {"a'b"}").ToList());
        Assert.Equal(7, space.Raw<int>($"SELECT {7}").FirstOrDefault());
        Assert.Equal(long.MaxValue, space.Raw<long>($"SELECT {long.MaxValue}").FirstOrDefault());
        Assert.Equal(guid, space.Raw<Guid>($"SELECT {guid}").FirstOrDefault());
        Assert.Equal(moment, space.Raw<DateTime>($"SELECT {moment}").FirstOrDefault());
        Assert.Equal(offset, space.Raw<DateTimeOffset>($"SELECT {offset}").FirstOrDefault());
        Assert.Equal(new DateOnly(2026, 11, 20), space.Raw<DateOnly>($"SELECT {new DateOnly(2026, 11, 20)}").FirstOrDefault());
        Assert.Equal(new TimeOnly(8, 30, 15), space.Raw<TimeOnly>($"SELECT {new TimeOnly(8, 30, 15)}").FirstOrDefault());
        Assert.Equal(1.25m, space.Raw<decimal>($"SELECT {1.25m}").FirstOrDefault());
        Assert.Equal(2.5, space.Raw<double>($"SELECT {2.5}").FirstOrDefault());
        Assert.Equal([1, 2, 3], space.Raw<byte[]>($"SELECT {new byte[] { 1, 2, 3 }}").FirstOrDefault());
        Assert.True(space.Raw<bool>($"SELECT {true}").FirstOrDefault());
    }

    [ConformanceFact]
    public void TableAndColumnIdentifiersComeFromTheModelAndRawSqlSeesSoftDeletedRows()
    {
        var model = Seeded();
        using var space = Open(model);

        var name = "b";
        var count = space.Raw<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()} WHERE {SpoSql.Column<BkItem>(x => x.Name)} = {name}").FirstOrDefault();
        Assert.Equal(1, count);
        // The built-in soft delete is no filter of raw SQL: the deleted row is there (and the docs say so).
        Assert.Equal(4, space.Raw<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()}").FirstOrDefault());
        Assert.Equal(3, space.Query<BkItem>().Count());
        Assert.Equal(["a", "b", "c", "d"],
            space.Raw<string>($"SELECT {SpoSql.Column<BkItem>(x => x.Name)} FROM {SpoSql.Table<BkItem>()} ORDER BY {SpoSql.Column<BkItem>(x => x.Id)}").ToList());
    }

    [ConformanceFact]
    public void AListHoleBecomesOneParameterPerItemAndAnEmptyListMatchesNothing()
    {
        var model = Seeded();
        using var space = Open(model);
        var table = SpoSql.Table<BkItem>();
        var id = SpoSql.Column<BkItem>(x => x.Id);

        int[] ids = [2, 3, 99];
        Assert.Equal(2, space.Raw<int>($"SELECT COUNT(*) FROM {table} WHERE {id} IN ({ids})").FirstOrDefault());
        Assert.Equal(0, space.Raw<int>($"SELECT COUNT(*) FROM {table} WHERE {id} IN ({Array.Empty<int>()})").FirstOrDefault());
        List<string> names = ["a", "d"];
        Assert.Equal(2, space.Raw<int>($"SELECT COUNT(*) FROM {table} WHERE {SpoSql.Column<BkItem>(x => x.Name)} IN ({names})").FirstOrDefault());
    }

    [ConformanceFact]
    public void NamedParametersReplaceTheMarkersOutsideOfLiteralsAndCommentsOnly()
    {
        var model = Seeded();
        using var space = Open(model);
        // Whatever the provider's quoting, the table is named by the model, not typed here.
        var query = space.Raw<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()} WHERE {SpoSql.Column<BkItem>(x => x.Amount)} > {15}");
        Assert.Equal(3, query.FirstOrDefault());

        var plain = space.Raw<string>("SELECT 'x@amount' /* @amount */ -- @amount", new SpoSqlParameters());
        Assert.Equal("x@amount", plain.FirstOrDefault());
        var withValue = space.Raw<int>("SELECT @amount /* @amount */", new SpoSqlParameters().Add("amount", 5));
        Assert.Equal(5, withValue.FirstOrDefault());
        Assert.Equal(["x", "y"], space.Raw<string>("SELECT @a UNION ALL SELECT @b", new SpoSqlParameters().Add("a", "x").Add("b", "y")).ToList().Order().ToArray());
    }

    [ConformanceFact]
    public void AMissingOrUnusedNamedParameterAndABadParameterAreTypedErrorsBeforeAnySql()
    {
        using var space = Open(Model());

        var missing = Assert.Throws<SpoObjectSpaceException>(() => space.Raw<int>("SELECT @gone", new SpoSqlParameters()));
        Assert.Equal(SpoObjectSpaceException.RawSqlInvalid, missing.Code);
        var unused = Assert.Throws<SpoObjectSpaceException>(() => space.Raw<int>("SELECT 1", new SpoSqlParameters().Add("extra", 1)));
        Assert.Equal(SpoObjectSpaceException.RawSqlInvalid, unused.Code);
        Assert.Throws<ArgumentException>(() => new SpoSqlParameters().Add("bad name", 1));
        Assert.Throws<ArgumentException>(() => new SpoSqlParameters().Add("1x", 1));
        Assert.Throws<ArgumentException>(() => new SpoSqlParameters().Add("a", 1).Add("a", 2));
        Assert.Equal(SpoObjectSpaceException.RawSqlInvalid,
            Assert.Throws<SpoObjectSpaceException>(() => space.Raw<int>($"SELECT {new object()}")).Code);
        Assert.DoesNotContain(_trace.Entries, e => e.Command is { Operation: Frelis.SPO.Core.Diagnostics.SpoTraceOperation.Raw }); // nothing reached the database
    }

    [ConformanceFact]
    public void AFormatSpecifierOrAnAlignmentInAHoleIsRefused()
    {
        using var space = Open(Model());
        var value = 5;
        Assert.Throws<ArgumentException>(() => space.Raw<string>($"SELECT {value:D4}"));
        Assert.Throws<ArgumentException>(() => space.Raw<string>($"SELECT {value,8}"));
        Assert.Throws<ArgumentException>(() => space.Raw<string>($"SELECT {value,8:D}"));
    }

    [ConformanceFact]
    public void TheResultTypeAndShapeAreChecked()
    {
        using var space = Open(Model());

        Assert.Equal(SpoObjectSpaceException.RawSqlResult, Assert.Throws<SpoObjectSpaceException>(() => space.Raw<short>($"SELECT {1}")).Code);
        Assert.Equal(SpoObjectSpaceException.RawSqlResult, Assert.Throws<SpoObjectSpaceException>(() => space.Raw<BkItem>($"SELECT {1}")).Code);
        Assert.Equal(SpoObjectSpaceException.RawSqlResult, Assert.Throws<SpoObjectSpaceException>(() => space.Raw<int>($"SELECT {1}, {2}").ToList()).Code);
        Assert.Equal(SpoObjectSpaceException.RawSqlResult, Assert.Throws<SpoObjectSpaceException>(() => space.Raw<int>($"SELECT {(string?)null}").ToList()).Code);
        Assert.Null(space.Raw<int?>($"SELECT {(string?)null}").FirstOrDefault());
        Assert.Null(space.Raw<string>($"SELECT {(string?)null}").FirstOrDefault());
    }

    [ConformanceFact]
    public async Task AsyncTerminalsReadTheSameAndACancelledTokenStopsTheCall()
    {
        var model = Seeded();
        using var space = Open(model);
        var query = space.Raw<int>($"SELECT {SpoSql.Column<BkItem>(x => x.Amount)} FROM {SpoSql.Table<BkItem>()} ORDER BY {SpoSql.Column<BkItem>(x => x.Id)}");

        Assert.Equal([10, 20, 30, 40], await query.ToListAsync());
        Assert.Equal(10, await query.FirstOrDefaultAsync());
        var streamed = new List<int>();
        await foreach (var value in query.AsAsyncEnumerable())
            streamed.Add(value);
        Assert.Equal([10, 20, 30, 40], streamed);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.ToListAsync(cancelled.Token));
    }

    [ConformanceFact]
    public void ARawReadInsideABlockSeesTheBlocksUncommittedRows()
    {
        var model = Seeded();
        using var space = Open(model);
        space.ExecuteInTransaction(_ =>
        {
            space.CreateObject<BkItem>(9).Name = "z";
            space.CommitChanges();
            Assert.Equal(5, space.Raw<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()}").FirstOrDefault());
        });
        Assert.Equal(5, space.Raw<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()}").FirstOrDefault());
    }

    [ConformanceFact]
    public void TheCommandLogHasParametersAndNoValueInTheText()
    {
        var model = Seeded();
        _trace.Clear();
        using var space = Open(model);
        const string secret = "secret-value-42";
        _ = space.Raw<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()} WHERE {SpoSql.Column<BkItem>(x => x.Name)} = {secret}").FirstOrDefault();

        var commands = _trace.Entries.Where(e => e.Id == Frelis.SPO.Core.Diagnostics.SpoTraceEvent.CommandStart && e.Command is { Operation: Frelis.SPO.Core.Diagnostics.SpoTraceOperation.Raw }).ToList();
        var command = Assert.Single(commands).Command!;
        Assert.DoesNotContain(secret, command.Sql, StringComparison.Ordinal);
        Assert.Single(command.Parameters);
        Assert.DoesNotContain(secret, string.Join('|', _trace.Entries.Select(e => e.AllText)), StringComparison.Ordinal);
    }
}
