using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A class whose version is a legacy lock counter.</summary>
[SpoLegacyColumns(LockCounter = "LockCount")]
[SpoEntity("7c2d9a10-4e8b-4f56-a1c3-6b5d0e9f2a01")]
public partial class LcDoc : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

/// <summary>A class with both legacy columns.</summary>
[SpoLegacyColumns(SoftDeleteMarker = "DeletedMark", LockCounter = "LockCount")]
[SpoEntity("7c2d9a10-4e8b-4f56-a1c3-6b5d0e9f2a02")]
public partial class LcBoth : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
}

/// <summary>A class without the attribute: the standard version column, unless the model names a counter.</summary>
[SpoEntity("7c2d9a10-4e8b-4f56-a1c3-6b5d0e9f2a03")]
public partial class LcPlain : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("7c2d9a10-4e8b-4f56-a1c3-6b5d0e9f2a04")]
public partial class LcLite : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A class with a table of its own below the counter class: the counter is on the root's table.</summary>
[SpoMapInheritance(SpoInheritance.OwnTable)]
[SpoEntity("7c2d9a10-4e8b-4f56-a1c3-6b5d0e9f2a05")]
public partial class LcLetter : LcDoc
{
    [SpoField(3)] public string? Sender { get => field; set => SetPropertyValue(nameof(Sender), ref field, value); }
}

public sealed class LcModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LcDoc.SpoMetadata, LcBoth.SpoMetadata];
}

public sealed class LcPlainModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LcPlain.SpoMetadata, LcLite.SpoMetadata, LcDoc.SpoMetadata];
}

public sealed class LcLetterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LcDoc.SpoMetadata, LcLetter.SpoMetadata];
}

/// <summary>The legacy lock counter (<c>[SpoLegacyColumns]</c>, card P1.F20.3b, D-135): a nullable integer in place of the version.</summary>
public abstract class LegacyLockCounterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<LcModule>().Build(NewProvider());

    private long? Counter(Guid id, string table = "LcDoc") =>
        Db.Scalar($"SELECT \"LockCount\" FROM \"{table}\" WHERE \"Id\" = {Db.GuidLiteral(id)}") is { } value and not DBNull
            ? Convert.ToInt64(value, CultureInfo.InvariantCulture)
            : null;

    // What the other application does: it writes the counter, or leaves it NULL, behind the ObjectSpace's back.
    private void SetCounter(Guid id, string value, string table = "LcDoc") => Db.Execute($"UPDATE \"{table}\" SET \"LockCount\" = {value} WHERE \"Id\" = {Db.GuidLiteral(id)}");

    private static LcDoc Doc(ISpoObjectSpace space, string code, int number = 0)
    {
        var doc = space.CreateObject<LcDoc>();
        (doc.Code, doc.Number) = (code, number);
        return doc;
    }

    private static async Task Commit(ISpoObjectSpace space, bool async)
    {
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
    }

    private Guid Seed(SpoModel model, string counter)
    {
        using var space = Open(model);
        var doc = Doc(space, "seed");
        space.CommitChanges();
        SetCounter(doc.Id, counter);
        return doc.Id;
    }

    [ConformanceFact]
    public void TheTableHasTheCounterAndNoStandardVersionColumn()
    {
        var table = Model().Schema.Tables.Single(static t => t.Name == "LcDoc");

        var counter = table.Columns.Single(static c => c.Name == "LockCount");
        Assert.Equal((SpoStorageType.Int32, true, true), (counter.StorageType, counter.IsNullable, counter.IsLockCounter));
        Assert.DoesNotContain(table.Columns, static c => c.Name == "Version");
        Assert.Contains(table.Columns, static c => c.Name == "IsDeleted");
        Open(Model()).Dispose();
        Open(new SpoModelBuilder().AddModule<LcModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())).Dispose();
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnInsertWritesZeroAndANullRowCountsAsZero(bool async)
    {
        var model = Model();
        Guid id;
        using (var space = Open(model))
        {
            var doc = Doc(space, "a");
            await Commit(space, async);
            id = doc.Id;
            Assert.Equal(0L, doc.Version);
            Assert.Equal(0L, Counter(id));

            doc.Number = 1;
            await Commit(space, async);
            Assert.Equal(1L, doc.Version);
            Assert.Equal(1L, Counter(id));
        }

        SetCounter(id, "NULL");
        using (var space = Open(model))
        {
            var doc = space.GetObjectByKey<LcDoc>(id)!;
            Assert.Equal(0L, doc.Version);
            doc.Number = 2;
            await Commit(space, async);
            Assert.Equal(1L, doc.Version);
            Assert.Equal(1L, Counter(id));
        }

        SetCounter(id, "5");
        using (var space = Open(model))
        {
            var doc = space.GetObjectByKey<LcDoc>(id)!;
            Assert.Equal(5L, doc.Version);
            doc.Number = 3;
            await Commit(space, async);
            Assert.Equal(6L, Counter(id));
        }
    }

    [ConformanceTheory]
    [InlineData("NULL", "1", false)]
    [InlineData("NULL", "1", true)]
    [InlineData("5", "NULL", false)]
    [InlineData("5", "NULL", true)]
    [InlineData("5", "6", false)]
    [InlineData("0", "7", true)]
    public void ACounterTheOtherApplicationMovedIsAConflictAndNothingIsWritten(string loaded, string moved, bool delete)
    {
        var model = Model();
        var id = Seed(model, loaded);
        using var space = Open(model);
        var doc = space.GetObjectByKey<LcDoc>(id)!;
        SetCounter(id, moved);
        if (delete)
            space.Delete(doc);
        else
            doc.Number = 9;

        Assert.Throws<SpoConcurrencyException>(space.CommitChanges);

        Assert.Equal(moved == "NULL" ? null : long.Parse(moved, CultureInfo.InvariantCulture), Counter(id));
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"LcDoc\" WHERE \"Number\" = 0 AND \"DeletedAt\" IS NULL"), CultureInfo.InvariantCulture));
    }

    [ConformanceTheory]
    [InlineData("NULL", "0")]
    [InlineData("0", "NULL")]
    public void NullAndZeroAreTheSameNumber(string loaded, string moved)
    {
        var model = Model();
        var id = Seed(model, loaded);
        using var space = Open(model);
        var doc = space.GetObjectByKey<LcDoc>(id)!;
        SetCounter(id, moved);
        doc.Number = 9;

        space.CommitChanges();

        Assert.Equal(1L, Counter(id));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteRestoreAndPurgeRaiseAndCheckTheCounterBesideTheMarker(bool async)
    {
        var model = Model();
        using var space = Open(model);
        var both = space.CreateObject<LcBoth>();
        both.Code = "a";
        await Commit(space, async);
        SetCounter(both.Id, "NULL", "LcBoth");

        space.Delete(both);
        await Commit(space, async);
        Assert.Equal(1L, Counter(both.Id, "LcBoth"));
        Assert.True(both.IsDeleted);

        using (var other = Open(model))
        {
            var stale = other.Query<LcBoth>().OnlyDeleted().Single();
            SetCounter(both.Id, "4", "LcBoth");
            other.Restore(stale);
            await Assert.ThrowsAsync<SpoConcurrencyException>(() => Commit(other, async));
        }

        using var again = Open(model);
        var back = again.Query<LcBoth>().OnlyDeleted().Single();
        again.Restore(back);
        await Commit(again, async);
        Assert.Equal(5L, Counter(both.Id, "LcBoth"));
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"LcBoth\" WHERE \"DeletedMark\" IS NULL"), CultureInfo.InvariantCulture));

        again.Delete(back);
        await Commit(again, async);
        var gone = again.Query<LcBoth>().OnlyDeleted().Single();
        SetCounter(both.Id, "NULL", "LcBoth");
        again.Purge(gone);
        await Assert.ThrowsAsync<SpoConcurrencyException>(() => Commit(again, async));
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"LcBoth\""), CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void ManyRowsAreInsertedUpdatedAndDeletedWithTheirOwnCounters()
    {
        var model = Model();
        using var space = Open(model);
        var docs = Enumerable.Range(0, 40).Select(i => Doc(space, "c" + i.ToString(CultureInfo.InvariantCulture))).ToList();
        space.CommitChanges();
        foreach (var doc in docs)
            doc.Number = 1;
        space.CommitChanges();
        foreach (var doc in docs.Take(10))
            space.Delete(doc);
        space.CommitChanges();

        Assert.Equal(10L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"LcDoc\" WHERE \"LockCount\" = 2"), CultureInfo.InvariantCulture));
        Assert.Equal(30L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"LcDoc\" WHERE \"LockCount\" = 1"), CultureInfo.InvariantCulture));
    }

    // Rows with NULL, 0, 2 and 5: as a value, NULL is 0 everywhere a query can name the version.
    private SpoModel WithCounters()
    {
        var model = Model();
        using var space = Open(model);
        var docs = new[] { Doc(space, "n"), Doc(space, "z"), Doc(space, "two"), Doc(space, "five") };
        space.CommitChanges();
        SetCounter(docs[0].Id, "NULL");
        SetCounter(docs[2].Id, "2");
        SetCounter(docs[3].Id, "5");
        return model;
    }

    [ConformanceFact]
    public void QueriesReadNullAsZero()
    {
        var model = WithCounters();
        using var space = Open(model);
        string[] Codes(IQueryable<LcDoc> query) => [.. query.ToList().Select(static d => d.Code).Order(StringComparer.Ordinal)];
        var listed = new long[] { 0, 5 };

        Assert.Equal(["n", "z"], Codes(space.Query<LcDoc>().Where(d => d.Version == 0)));
        Assert.Equal(["five", "two"], Codes(space.Query<LcDoc>().Where(d => d.Version != 0)));
        Assert.Equal(["n", "two", "z"], Codes(space.Query<LcDoc>().Where(d => d.Version < 5)));
        Assert.Equal(["five", "n", "z"], Codes(space.Query<LcDoc>().Where(d => listed.Contains(d.Version))));
        Assert.Equal(["two"], Codes(space.Query<LcDoc>().Where(d => !listed.Contains(d.Version))));
        Assert.Equal([0L, 0L, 2L, 5L], space.Query<LcDoc>().OrderBy(d => d.Version).Select(d => d.Version).ToList());
        Assert.Equal(0L, space.Query<LcDoc>().Min(d => d.Version));
        Assert.Equal(5L, space.Query<LcDoc>().Max(d => d.Version));
        Assert.Equal(7L, space.Query<LcDoc>().Sum(d => d.Version));
        Assert.Equal(1.75, space.Query<LcDoc>().Average(d => d.Version));
    }

    // Card P1.F18.4d: the counter reads as the long Version with NULL as 0, and the cursor holds that value, not the column's integer.
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACursorOrderedByTheCounterPagesThroughNullZeroAndLargerValues(bool descending)
    {
        var model = WithCounters();
        using var space = Open(model);
        var query = descending ? space.Query<LcDoc>().OrderByDescending(d => d.Version) : space.Query<LcDoc>().OrderBy(d => d.Version);
        var expected = query.ToList().Select(static d => d.Id).ToList();

        Assert.Equal(4, expected.Count);
        foreach (var size in new[] { 1, 2 })
            Assert.Equal(expected, KeysetWalk.Ids(query, size, static d => d.Id));
    }

    [ConformanceFact]
    public void GroupingAndDistinctOverTheCounterAreRefused()
    {
        var model = WithCounters();
        using var space = Open(model);

        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<LcDoc>().GroupBy(d => d.Version).Select(g => new { g.Key, Count = g.Count() }).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<LcDoc>().Select(d => d.Version).Distinct().ToList());
    }

    [ConformanceFact]
    public void ARowLockSeesNullAsTheLoadedZero()
    {
        var model = Model();
        var id = Seed(model, "NULL");
        using var space = Open(model);

        space.ExecuteInTransaction(_ =>
        {
            var doc = space.GetForUpdate<LcDoc>(id, SpoLockMode.Exclusive)!;
            Assert.Equal(0L, doc.Version);
            doc.Number = 3;
            space.CommitChanges();
        });

        Assert.Equal(1L, Counter(id));
    }

    [ConformanceFact]
    public void ARolledBackBlockLeavesTheVersionAsItWas()
    {
        var model = Model();
        var id = Seed(model, "NULL");
        using var space = Open(model);
        var doc = space.GetObjectByKey<LcDoc>(id)!;

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            doc.Number = 3;
            space.CommitChanges();
            throw new InvalidOperationException();
        }));

        Assert.Equal(0L, doc.Version);
        Assert.Null(Counter(id));
        space.CommitChanges();
        Assert.Equal(1L, Counter(id));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheCounterWorksAcrossAHierarchyAndInTenantMode(bool tenants)
    {
        var builder = new SpoModelBuilder().AddModule<LcLetterModule>();
        if (tenants)
            builder.UseTenantMode();
        var model = builder.Build(NewProvider());
        var tenant = Guid.CreateVersion7();
        ISpoObjectSpace Space() => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = tenants ? tenant : null));

        Guid id;
        using (var seed = Space())
        {
            var letter = seed.CreateObject<LcLetter>();
            (letter.Code, letter.Sender) = ("a", "x");
            seed.CommitChanges();
            id = letter.Id;
        }
        Assert.Equal(0L, Counter(id));
        SetCounter(id, "NULL");
        using (var space = Space())
        {
            // Only the own table changes: the root's counter still moves, and is checked.
            space.Query<LcLetter>().Single().Sender = "y";
            space.CommitChanges();
        }
        Assert.Equal(1L, Counter(id));
        using var stale = Space();
        var loaded = stale.Query<LcLetter>().Single();
        SetCounter(id, "8");
        loaded.Sender = "z";
        Assert.Throws<SpoConcurrencyException>(stale.CommitChanges);
        Assert.Equal("y", Db.Scalar("SELECT \"Sender\" FROM \"LcLetter\""));
    }

    [ConformanceFact]
    public void BulkStatementsThatWouldRaiseACounterAreRefusedAndAHardDeleteIsNot()
    {
        var model = Model();
        var id = Seed(model, "NULL");
        using var space = Open(model);

        foreach (var call in new Action[]
        {
            () => space.Query<LcDoc>().ExecuteUpdate(s => s.Set(d => d.Number, 1)),
            () => space.Query<LcDoc>().ExecuteDelete(),
        })
        {
            var error = Assert.Throws<SpoObjectSpaceException>(call);
            Assert.Equal("SPO1177", error.Code);
            Assert.Contains("legacy lock counter", error.Message, StringComparison.Ordinal);
        }
        Assert.Null(Counter(id));

        // A hard delete of rows already soft deleted raises no counter.
        space.Delete(space.GetObjectByKey<LcDoc>(id)!);
        space.CommitChanges();
        Assert.Equal(1, space.Query<LcDoc>().OnlyDeleted().ExecuteDelete(purge: true));
    }

    [ConformanceFact]
    public void TheModelWideNameAppliesToTheFullClassesAndAClassKeepsItsOwn()
    {
        var schema = new SpoModelBuilder().AddModule<LcPlainModule>().UseLegacyColumns(lockCounter: "Locks").Build(NewProvider()).Schema;
        string[] Columns(string table) => [.. schema.Tables.Single(t => t.Name == table).Columns.Where(static c => c.IsLockCounter).Select(static c => c.Name)];

        Assert.Equal(["Locks"], Columns("LcPlain"));
        Assert.Equal(["LockCount"], Columns("LcDoc"));
        Assert.Empty(Columns("LcLite"));
        Assert.DoesNotContain(schema.Tables.SelectMany(static t => t.Columns), static c => c.IsDeleteMarker);

        var off = new SpoModelBuilder().AddModule<LcPlainModule>().UseLegacyColumns(lockCounter: "Locks").UseVersioning(false).Build(NewProvider()).Schema;
        Assert.DoesNotContain(off.Tables.Single(static t => t.Name == "LcPlain").Columns, static c => c.IsLockCounter || c.Name == "Version");
        // The class's own counter is a version of its own.
        Assert.Contains(off.Tables.Single(static t => t.Name == "LcDoc").Columns, static c => c.IsLockCounter);

        // The two names can come from two calls, and neither takes the other away.
        var both = new SpoModelBuilder().AddModule<LcPlainModule>().UseLegacyColumns("Gone").UseLegacyColumns(lockCounter: "Locks").Build(NewProvider()).Schema;
        var plain = both.Tables.Single(static t => t.Name == "LcPlain");
        Assert.Contains(plain.Columns, static c => c is { Name: "Gone", IsDeleteMarker: true });
        Assert.Contains(plain.Columns, static c => c is { Name: "Locks", IsLockCounter: true });
    }
}
