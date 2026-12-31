using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("3b9e5d10-7c2a-4f6b-8e41-5a0d9c7f2b61")]
public partial class Dispatch : SPOBaseObject
{
    [SpoField(1)] public DateTime Due { get => field; set => SetPropertyValue(nameof(Due), ref field, value); }
}

public sealed class DispatchModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Dispatch.SpoMetadata];
}

public abstract class DateTimeTextUtcTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly DateTime Instant = new(2026, 12, 31, 23, 30, 15, DateTimeKind.Utc);
    private readonly bool remote = fixture.IsRemote;
    private readonly FakeTime _time = new(new DateTimeOffset(Instant.AddTicks(123_4560), TimeSpan.Zero));

    private ISpoObjectSpace Open(
        SpoDateTimeFormat format = SpoDateTimeFormat.TextUtc,
        SpoNamingConvention convention = SpoNamingConvention.None,
        SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck,
        TimeProvider? clock = null) =>
        new SpoModelBuilder().AddModule<DispatchModule>().UseTimeProvider(clock ?? _time).UseNamingConvention(convention)
            .UseStorageFormats(new SpoStorageFormats { DateTime = format }).UseSchemaMode(mode)
            .Build(NewProvider()).OpenObjectSpace(Db);

    private object? Raw(string sql)
    {
        return Db.Scalar(sql);
    }

    private void Execute(string sql)
    {
        Db.Execute(Db.Ddl(sql));
    }

    [ConformanceFact]
    public void UtcTextIsTwentySevenCharactersAndTheBaseAuditColumnsFollowIt()
    {
        using (var space = Open())
        {
            space.CreateObject<Dispatch>().Due = Instant.AddTicks(4560);
            space.CommitChanges();
        }

        if (!Db.StoresTimeAsText)
        {
            Assert.Equal(Instant.AddTicks(4560), Db.ToUtc(Raw("SELECT \"Due\" FROM \"Dispatch\"")!));
            return;
        }

        Assert.Equal("2026-12-31T23:30:15.000456Z", Raw("SELECT \"Due\" FROM \"Dispatch\""));
        Assert.Equal("TEXT", Db.ColumnType("Dispatch", "Due"));
        Assert.Equal(27L, Raw("SELECT length(\"CreatedAt\") FROM \"Dispatch\""));
        Assert.Equal(27L, Raw("SELECT length(\"ModifiedAt\") FROM \"Dispatch\""));
        Assert.Equal("TEXT", Db.ColumnType("Dispatch", "CreatedAt"));
    }

    [ConformanceFact]
    public void ValuesReadBackAsUtcKindWithTheSameTicks()
    {
        Guid id;
        using (var space = Open())
        {
            var dispatch = space.CreateObject<Dispatch>();
            dispatch.Due = Instant.AddTicks(4560);
            id = dispatch.Id;
            space.CommitChanges();
        }

        using var check = Open();
        var loaded = check.GetObjectByKey<Dispatch>(id)!;
        Assert.Equal(DateTimeKind.Utc, loaded.Due.Kind);
        Assert.Equal(Instant.AddTicks(4560).Ticks, loaded.Due.Ticks);
        Assert.Equal(Instant.AddTicks(123_4560).Ticks, loaded.CreatedAt.Ticks);
    }

    [ConformanceFact]
    public void ANonUtcValueIsRejectedWithSpo1007AndNothingIsWritten()
    {
        using (var space = Open())
        {
            space.CreateObject<Dispatch>().Due = new DateTime(2027, 1, 1, 1, 30, 0, DateTimeKind.Local);
            var ex = ThrowsValueError(() => space.CommitChanges());
            Assert.Equal(("SPO1007", "Dispatch", "Due"), (ex.Code, ex.Table, ex.Column));
        }

        Assert.Equal(0L, Raw("SELECT count(*) FROM \"Dispatch\""));
    }

    [ConformanceFact]
    public void SubMicrosecondTicksAreRejectedWithSpo1022AndNothingIsWritten()
    {
        using (var space = Open())
        {
            space.CreateObject<Dispatch>().Due = Instant.AddTicks(1);
            var ex = ThrowsValueError(() => space.CommitChanges());
            Assert.Equal("SPO1022", ex.Code);
        }

        Assert.Equal(0L, Raw("SELECT count(*) FROM \"Dispatch\""));
    }

    [ConformanceFact]
    public void WhereAndOrderByCompareByInstantAcrossMidnightAndTheYearBoundary()
    {
        using (var seed = Open())
        {
            seed.CreateObject<Dispatch>().Due = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            seed.CreateObject<Dispatch>().Due = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc).AddTicks(9_999_990);
            seed.CreateObject<Dispatch>().Due = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
            seed.CommitChanges();
        }

        using var space = Open();
        var cutoff = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);
        var later = space.Query<Dispatch>().Where(d => d.Due > cutoff).OrderBy(d => d.Due).Select(d => d.Due).ToList();
        Assert.Equal(new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc).AddTicks(9_999_990), later[0]);
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), later[1]);
        Assert.Equal(2, later.Count);
    }

    [ConformanceTheory]
    [InlineData(SpoDateTimeFormat.Ticks)]
    [InlineData(SpoDateTimeFormat.TextUtc)]
    public void ALocalTimeInASavedFilterMatchesThePlainQuery(SpoDateTimeFormat format)
    {
        var zone = TimeZoneInfo.Local;
        var (firstUtc, repeatedMinutes) = zone.Id switch
        {
            "Europe/Berlin" => (new DateTime(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc), 60),
            "Australia/Lord_Howe" => (new DateTime(2026, 4, 4, 14, 45, 0, DateTimeKind.Utc), 30),
            "America/St_Johns" => (new DateTime(2026, 11, 1, 4, 0, 0, DateTimeKind.Utc), 60),
            _ => (new DateTime(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc), 0),
        };
        var secondUtc = firstUtc.AddMinutes(repeatedMinutes == 0 ? 60 : repeatedMinutes);
        if (repeatedMinutes != 0)
        {
            var firstLocal = firstUtc.ToLocalTime();
            Assert.Equal(firstLocal.Ticks, secondUtc.ToLocalTime().Ticks);
            Assert.True(zone.IsAmbiguousTime(DateTime.SpecifyKind(firstLocal, DateTimeKind.Unspecified)));
        }
        Guid firstId;
        Guid secondId;
        using (var seed = Open(format))
        {
            var first = seed.CreateObject<Dispatch>();
            first.Due = firstUtc;
            firstId = first.Id;
            var second = seed.CreateObject<Dispatch>();
            second.Due = secondUtc;
            secondId = second.Id;
            seed.CommitChanges();
        }

        using var space = Open(format);
        var cutoff = firstUtc;
        Expression<Func<Dispatch, bool>> predicate = dispatch => dispatch.Due == cutoff;
        Guid Read() => Assert.Single(space.Query<Dispatch>().Where(predicate).Select(dispatch => dispatch.Id));
        Assert.Equal(firstId, Read());
        Assert.Equal(firstId, space.FindObject(predicate)!.Id);
        var ordered = space.Query<Dispatch>().Where(dispatch => dispatch.Due >= cutoff).OrderBy(dispatch => dispatch.Due);
        var page = ordered.ToPageAfter(null, 1);
        Assert.Equal(firstId, Assert.Single(page.Items).Id);
        Assert.NotNull(page.NextCursor);
        cutoff = firstUtc.ToLocalTime();
        Assert.Equal(secondId, Assert.Single(ordered.ToPageAfter(page.NextCursor, 1).Items).Id);

        foreach (var (instant, expectedId) in new[] { (secondUtc, secondId), (firstUtc, firstId) })
        {
            cutoff = instant.ToLocalTime();
            Assert.Equal(expectedId, Read());
            Assert.Equal(expectedId, space.FindObject(predicate)!.Id);
            var saved = SpoFilter.FromJson<Dispatch>(SpoFilter.FromLambda(predicate).ToJson());
            Assert.Equal(expectedId, Assert.Single(space.Query<Dispatch>().Where(saved).Select(dispatch => dispatch.Id)));
            var list = new[] { cutoff };
            Assert.Equal(expectedId, Assert.Single(space.Query<Dispatch>().Where(dispatch => list.Contains(dispatch.Due)).Select(dispatch => dispatch.Id)));
        }

        if (!remote)
        {
            var replacement = secondUtc.AddMinutes(1);
            Assert.Equal(1, space.Query<Dispatch>().Where(predicate).ExecuteUpdate(set => set.Set(dispatch => dispatch.Due, replacement)));
            Assert.Equal(firstId, Assert.Single(space.Query<Dispatch>().Where(dispatch => dispatch.Due == replacement).Select(dispatch => dispatch.Id)));
        }
    }

    [ConformanceTheory]
    [InlineData(SpoDateTimeFormat.Ticks)]
    [InlineData(SpoDateTimeFormat.TextUtc)]
    public void LocalWallTimeUsesClrConversionForQueriesAndIsRejectedOnSave(SpoDateTimeFormat format)
    {
        var zone = TimeZoneInfo.Local;
        var missingWallTime = zone.Id switch
        {
            "Europe/Berlin" => new DateTime(2026, 3, 29, 2, 30, 0),
            "Australia/Lord_Howe" => new DateTime(2026, 10, 4, 2, 15, 0),
            "America/St_Johns" => new DateTime(2026, 3, 8, 2, 30, 0),
            _ => (DateTime?)null,
        };
        if (missingWallTime is { } gap)
            Assert.True(zone.IsInvalidTime(gap));

        var local = missingWallTime is { } wallTime ? DateTime.SpecifyKind(wallTime, DateTimeKind.Local) : Instant.ToLocalTime();
        var utc = local.ToUniversalTime();
        Guid expectedId;
        using (var seed = Open(format))
        {
            var expected = seed.CreateObject<Dispatch>();
            expected.Due = utc;
            expectedId = expected.Id;
            seed.CreateObject<Dispatch>().Due = utc.AddMinutes(30);
            seed.CommitChanges();
        }

        using (var space = Open(format))
        {
            Expression<Func<Dispatch, bool>> predicate = dispatch => dispatch.Due == local;
            Assert.Equal(expectedId, Assert.Single(space.Query<Dispatch>().Where(predicate)).Id);
            var saved = SpoFilter.FromJson<Dispatch>(SpoFilter.FromLambda(predicate).ToJson());
            Assert.Equal(expectedId, Assert.Single(space.Query<Dispatch>().Where(saved)).Id);

            space.CreateObject<Dispatch>().Due = local;
            var error = ThrowsValueError(() => space.CommitChanges());
            Assert.Equal(("SPO1007", "Dispatch", "Due"), (error.Code, error.Table, error.Column));
        }

        using var fresh = Open(format);
        Assert.Equal(2, fresh.Query<Dispatch>().Count());
    }

    [ConformanceTheory]
    [InlineData(SpoDateTimeFormat.Ticks)]
    [InlineData(SpoDateTimeFormat.TextUtc)]
    public void AnUnspecifiedTimeIsRefusedWhenReboundToAQueryOrFind(SpoDateTimeFormat format)
    {
        using var space = Open(format);
        var cutoff = Instant;
        Expression<Func<Dispatch, bool>> predicate = dispatch => dispatch.Due == cutoff;
        var query = space.Query<Dispatch>().Where(predicate);
        Assert.Empty(query.ToList());
        Assert.Null(space.FindObject(predicate));

        cutoff = DateTime.SpecifyKind(Instant, DateTimeKind.Unspecified);
        var queryError = Assert.Throws<SpoQueryNotSupportedException>(() => query.ToList());
        var findError = Assert.Throws<SpoQueryNotSupportedException>(() => space.FindObject(predicate));
        Assert.Equal(("SPO1013", nameof(Dispatch.Due)), (queryError.Code, queryError.Operator));
        Assert.Equal(("SPO1013", nameof(Dispatch.Due)), (findError.Code, findError.Operator));
    }

    [ConformanceTheory]
    [InlineData(SpoDateTimeFormat.Ticks)]
    [InlineData(SpoDateTimeFormat.TextUtc)]
    public void DateTimeMembershipNormalizesBeforeRemovingEqualTicks(SpoDateTimeFormat format)
    {
        var local = DateTime.SpecifyKind(Instant, DateTimeKind.Local);
        var expected = new[] { Instant, local.ToUniversalTime() }.Distinct().Order().ToArray();
        using (var seed = Open(format))
        {
            foreach (var due in expected.Append(Instant.AddDays(2)))
                seed.CreateObject<Dispatch>().Due = due;
            seed.CommitChanges();
        }

        using var space = Open(format);
        DateTime[] values = [Instant, local];
        var query = space.Query<Dispatch>().Where(dispatch => values.Contains(dispatch.Due)).OrderBy(dispatch => dispatch.Due);
        Assert.Equal(expected, query.Select(dispatch => dispatch.Due).ToList());

        values = [Instant, DateTime.SpecifyKind(Instant, DateTimeKind.Unspecified)];
        var error = Assert.Throws<SpoQueryNotSupportedException>(() => query.ToList());
        Assert.Equal(("SPO1013", nameof(Dispatch.Due)), (error.Code, error.Operator));
    }

    [ConformanceFact]
    public void AQueryConstantWithSubMicrosecondTicksFailsWithSpo1013()
    {
        using var space = Open();
        var moment = Instant.AddTicks(1);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Dispatch>().Where(d => d.Due == moment).ToList()).Code);
    }

    [ConformanceFact]
    public void AuditTimesFromAClockWithFinerTicksAreCutToTheMicrosecond()
    {
        var fine = new FakeTime(new DateTimeOffset(Instant.AddTicks(7), TimeSpan.Zero));
        Guid id;
        using (var space = Open(clock: fine))
        {
            var dispatch = space.CreateObject<Dispatch>();
            dispatch.Due = Instant;
            id = dispatch.Id;
            space.CommitChanges();
        }

        if (Db.StoresTimeAsText)
            Assert.Equal("2026-12-31T23:30:15.000000Z", Raw("SELECT \"CreatedAt\" FROM \"Dispatch\""));
        else
            Assert.Equal(Instant, Db.ToUtc(Raw("SELECT \"CreatedAt\" FROM \"Dispatch\"")!));
        using var check = Open();
        Assert.Equal(Instant.Ticks, check.GetObjectByKey<Dispatch>(id)!.CreatedAt.Ticks);
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsHandWrittenTextAuditColumns()
    {
        Execute("""
            CREATE TABLE "dispatch" ("id" BLOB NOT NULL, "created_at" UTCTEXT NOT NULL, "modified_at" UTCTEXT NOT NULL,
            "is_deleted" BOOL NOT NULL, "deleted_at" UTCTEXT, "version" INTEGER NOT NULL, "created_by" TEXT250, "modified_by" TEXT250, "deleted_by" TEXT250, "due" UTCTEXT NOT NULL, PRIMARY KEY ("id"))
            """);

        using var space = Open(convention: SpoNamingConvention.SnakeCase, mode: SpoSchemaMode.CheckOnly);
        Assert.Empty(space.Query<Dispatch>().ToList());
    }

    [ConformanceFact]
    public void CheckOnlyRejectsAnIntegerAuditColumnWhereTextIsStored()
    {
        Execute("""
            CREATE TABLE "dispatch" ("id" BLOB NOT NULL, "created_at" INTEGER NOT NULL, "modified_at" UTCTEXT NOT NULL,
            "is_deleted" BOOL NOT NULL, "deleted_at" UTCTEXT, "version" INTEGER NOT NULL, "created_by" TEXT250, "modified_by" TEXT250, "deleted_by" TEXT250, "due" UTCTEXT NOT NULL, PRIMARY KEY ("id"))
            """);

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(convention: SpoNamingConvention.SnakeCase, mode: SpoSchemaMode.CheckOnly));
        Assert.Equal(SpoSchemaMismatchKind.ColumnDiffers, ex.Kind);
        Assert.Equal("created_at", ex.Column);
    }

    [ConformanceFact]
    public void TheDefaultTicksFormatStillStoresAnIntegerAndAcceptsSubMicrosecondTicks()
    {
        if (!Db.StoresTimeAsText)
        {
            // timestamptz keeps microseconds only, whatever the format: finer ticks are rejected, never rounded.
            using var rejecting = Open(format: SpoDateTimeFormat.Ticks);
            rejecting.CreateObject<Dispatch>().Due = Instant.AddTicks(1);
            Assert.Equal("SPO1022", ThrowsValueError(() => rejecting.CommitChanges()).Code);
            return;
        }

        using (var space = Open(format: SpoDateTimeFormat.Ticks))
        {
            space.CreateObject<Dispatch>().Due = Instant.AddTicks(1);
            space.CommitChanges();
        }

        Assert.Equal("INTEGER", Db.ColumnType("Dispatch", "Due"));
        Assert.Equal(Instant.AddTicks(1).Ticks, Convert.ToInt64(Raw("SELECT \"Due\" FROM \"Dispatch\"")));
    }
}
