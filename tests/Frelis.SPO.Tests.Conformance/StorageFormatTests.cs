#pragma warning disable SPO0090 // these tests commit once per pass on purpose: each pass is the commit they count, time or order
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class StorageFormatTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero));

    private static readonly DateTimeOffset Instant = new(2026, 12, 31, 23, 30, 15, 123, TimeSpan.Zero);

    private ISpoObjectSpace Open(
        SpoGuidFormat guid = SpoGuidFormat.BlobBigEndian,
        SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck,
        SpoDateTimeOffsetFormat dateTimeOffset = SpoDateTimeOffsetFormat.TextRoundTrip,
        SpoEnumFormat enumFormat = SpoEnumFormat.Integer) =>
        new SpoModelBuilder().AddModule<TransactionModule>().UseTimeProvider(_time)
            .UseStorageFormats(new SpoStorageFormats { Guid = guid, DateTimeOffset = dateTimeOffset, Enum = enumFormat }).UseSchemaMode(mode)
            .Build(NewProvider()).OpenObjectSpace(Db);

    private static Person NewPerson(ISpoObjectSpace space, string name, DateTimeOffset? joined = null)
    {
        var created = space.CreateObject<Person>();
        created.Name = name;
        created.Balance = 1m;
        created.Level = Tier.Basic;
        created.Joined = joined ?? DateTimeOffset.UnixEpoch;
        return created;
    }

    private object? Raw(string sql)
    {
        return Db.Scalar(sql);
    }

    private string IdType() => (string)Db.ColumnType("Person", "Id")!;

    // D-153: a storage format applies only where the provider has no native type. The provider that stores time as text is the
    // one without native Guid and time types; the others keep uuid / uniqueidentifier and their timestamp type whatever the format says.
    private bool FormatsApply => Db.StoresTimeAsText;

    private string JoinedType() => (string)Db.ColumnType("Person", "Joined")!;

    private string LevelType() => (string)Db.ColumnType("Person", "Level")!;

    private void Execute(string sql)
    {
        Db.Execute(Db.Ddl(sql));
    }

    [ConformanceFact]
    public void DefaultKeepsTheD44BlobFormat()
    {
        Guid id;
        using (var space = Open())
        {
            id = NewPerson(space, "ann").Id;
            space.CommitChanges();
        }

        Assert.Equal("BLOB", IdType());
        Assert.Equal(16L, Db.StoredLength("Person", "Id"));
        using var check = Open();
        Assert.Equal(id, check.GetObjectByKey<Person>(id)!.Id);
    }

    [ConformanceFact]
    public void TextLowerStoresLowerCaseHyphenatedTextAndRoundTrips()
    {
        Guid id;
        using (var space = Open(SpoGuidFormat.TextLower))
        {
            id = NewPerson(space, "ann").Id;
            space.CommitChanges();
        }

        if (FormatsApply)
        {
            Assert.Equal("TEXT", IdType());
            Assert.Equal(id.ToString("D"), Raw("SELECT \"Id\" FROM \"Person\""));
        }
        else
        {
            Assert.Equal("BLOB", IdType()); // the native uuid type, as the default gives
        }
        using var check = Open(SpoGuidFormat.TextLower);
        var loaded = check.GetObjectByKey<Person>(id)!;
        Assert.Equal(id, loaded.Id);
        Assert.Equal("ann", loaded.Name);
    }

    [ConformanceFact]
    public void TextLowerUpdatesAndWhereOnTheKeyWork()
    {
        Guid id;
        using (var space = Open(SpoGuidFormat.TextLower))
        {
            id = NewPerson(space, "ann").Id;
            space.CommitChanges();
        }

        using (var space = Open(SpoGuidFormat.TextLower))
        {
            space.GetObjectByKey<Person>(id)!.Name = "anne";
            space.CommitChanges();
        }

        using var check = Open(SpoGuidFormat.TextLower);
        Assert.Equal("anne", check.Query<Person>().Where(p => p.Id == id).Single().Name);
        Assert.Empty(check.Query<Person>().Where(p => p.Id == Guid.NewGuid()).ToList());
    }

    [ConformanceFact]
    public void TextLowerKeepsUuidV7TimeOrderInTheDatabase()
    {
        // Created in time order; across midnight and a year boundary the text order must still follow the time.
        var created = new List<Guid>();
        using (var space = Open(SpoGuidFormat.TextLower))
        {
            for (var i = 0; i < 4; i++)
            {
                created.Add(NewPerson(space, $"p{i}").Id);
                space.CommitChanges();
                _time.Now = _time.Now.AddMilliseconds(1).AddSeconds(i);
            }
        }

        // A native Guid column (PostgreSQL, SQL Server) is read back through the provider's own conversion; text is text.
        var stored = Db.Rows("SELECT \"Id\" FROM \"Person\" ORDER BY \"Id\"").Select(r => r[0] is Guid ? Db.ToGuid(r[0]!).ToString("D") : r[0]!.ToString()).ToList();

        Assert.Equal(created.Select(id => id.ToString("D")), stored);
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsTheFormatTheDatabaseWasCreatedWith()
    {
        Guid id;
        using (var space = Open(SpoGuidFormat.TextLower))
        {
            id = NewPerson(space, "ann").Id;
            space.CommitChanges();
        }

        using var check = Open(SpoGuidFormat.TextLower, SpoSchemaMode.CheckOnly);
        Assert.Equal("ann", check.GetObjectByKey<Person>(id)!.Name);
    }

    [ConformanceFact]
    public void CheckOnlyRejectsAGuidFormatThatDiffersFromTheDatabase()
    {
        using (var space = Open(SpoGuidFormat.TextLower))
        {
            NewPerson(space, "ann");
            space.CommitChanges();
        }

        if (!FormatsApply)
        {
            // Both formats are the native uuid here, so there is nothing to reject (D-153).
            using var same = Open(SpoGuidFormat.BlobBigEndian, SpoSchemaMode.CheckOnly);
            Assert.Equal("BLOB", IdType());
            return;
        }
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(SpoGuidFormat.BlobBigEndian, SpoSchemaMode.CheckOnly));
        Assert.Equal(SpoSchemaMismatchKind.ColumnDiffers, ex.Kind);
        Assert.Equal("Person", ex.Table);
        Assert.Equal("Id", ex.Column);
        Assert.Equal("TEXT", IdType()); // nothing was changed
    }

    [ConformanceFact]
    public void UnknownGuidFormatIsRejectedWhenSet()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoModelBuilder().UseStorageFormats(new SpoStorageFormats { Guid = (SpoGuidFormat)99 }));
        Assert.Throws<ArgumentNullException>(() => new SpoModelBuilder().UseStorageFormats(null!));
    }

    [ConformanceFact]
    public void DefaultKeepsTheRoundTripTextForDateTimeOffset()
    {
        using (var space = Open())
        {
            NewPerson(space, "ann", Instant);
            space.CommitChanges();
        }

        if (Db.StoresTimeAsText)
        {
            Assert.Equal("TEXT", JoinedType());
            Assert.Equal("2026-12-31T23:30:15.1230000+00:00", Raw("SELECT \"Joined\" FROM \"Person\""));
        }
        else
        {
            Assert.Equal(Instant.UtcDateTime, Db.ToUtc(Raw("SELECT \"Joined\" FROM \"Person\"")!));
        }
    }

    [ConformanceFact]
    public void TextUtcStoresTwentySevenCharactersOfUtcText()
    {
        using (var space = Open(dateTimeOffset: SpoDateTimeOffsetFormat.TextUtc))
        {
            NewPerson(space, "ann", Instant.AddTicks(4560)); // 456 microseconds
            space.CommitChanges();
        }

        if (Db.StoresTimeAsText)
        {
            Assert.Equal("TEXT", JoinedType());
            Assert.Equal("2026-12-31T23:30:15.123456Z", Raw("SELECT \"Joined\" FROM \"Person\""));
            Assert.Equal(27L, Db.StoredLength("Person", "Joined"));
        }
        else
        {
            Assert.Equal(Instant.AddTicks(4560).UtcDateTime, Db.ToUtc(Raw("SELECT \"Joined\" FROM \"Person\"")!));
        }
    }

    [ConformanceFact]
    public void TextUtcRoundTripsAnInstantWithZeroOffset()
    {
        Guid id;
        using (var space = Open(dateTimeOffset: SpoDateTimeOffsetFormat.TextUtc))
        {
            id = NewPerson(space, "ann", Instant.AddTicks(4560)).Id;
            space.CommitChanges();
        }

        using var check = Open(dateTimeOffset: SpoDateTimeOffsetFormat.TextUtc);
        var loaded = check.GetObjectByKey<Person>(id)!.Joined;
        Assert.Equal(TimeSpan.Zero, loaded.Offset);
        Assert.Equal(Instant.AddTicks(4560).UtcTicks, loaded.UtcTicks);
    }

    [ConformanceFact]
    public void TextUtcRejectsANonZeroOffsetAndWritesNothing()
    {
        using (var space = Open(dateTimeOffset: SpoDateTimeOffsetFormat.TextUtc))
        {
            NewPerson(space, "ann", new DateTimeOffset(2027, 1, 1, 1, 30, 0, TimeSpan.FromHours(2)));
            var ex = ThrowsValueError(() => space.CommitChanges());
            Assert.Equal(("SPO1018", "Person", "Joined"), (ex.Code, ex.Table, ex.Column));
        }

        Assert.Equal(0L, Raw("SELECT count(*) FROM \"Person\""));
    }

    [ConformanceFact]
    public void TextUtcRejectsSubMicrosecondTicksAndWritesNothing()
    {
        using (var space = Open(dateTimeOffset: SpoDateTimeOffsetFormat.TextUtc))
        {
            NewPerson(space, "ann", Instant.AddTicks(1));
            var ex = ThrowsValueError(() => space.CommitChanges());
            Assert.Equal("SPO1018", ex.Code);
        }

        Assert.Equal(0L, Raw("SELECT count(*) FROM \"Person\""));
    }

    [ConformanceFact]
    public void TextUtcOrdersAndFiltersByInstantAcrossMidnightAndYearBoundary()
    {
        var people = new (string Name, DateTimeOffset Joined)[]
        {
            ("late", Instant.AddTicks(0)),
            ("newYear", new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("earlier", new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero)),
            ("justAfter", new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(10)),
            ("midnight", new DateTimeOffset(2026, 12, 31, 23, 59, 59, 999, TimeSpan.Zero).AddTicks(9990)),
        };
        using (var space = Open(dateTimeOffset: SpoDateTimeOffsetFormat.TextUtc))
        {
            foreach (var (name, joined) in people)
                NewPerson(space, name, joined);
            space.CommitChanges();
        }

        using var check = Open(dateTimeOffset: SpoDateTimeOffsetFormat.TextUtc);
        var ordered = check.Query<Person>().OrderBy(p => p.Joined).ToList().Select(p => p.Name).ToList();
        Assert.Equal(people.OrderBy(p => p.Joined).Select(p => p.Name), ordered);

        // 02:00 at +02:00 is the same instant as 2027-01-01T00:00Z, so it matches by instant, not by clock text.
        var cutoff = new DateTimeOffset(2027, 1, 1, 2, 0, 0, TimeSpan.FromHours(2));
        var equal = check.Query<Person>().Where(p => p.Joined == cutoff).ToList().Select(p => p.Name).ToList();
        Assert.Equal(["newYear"], equal);

        var before = check.Query<Person>().Where(p => p.Joined < cutoff).ToList().Select(p => p.Name).Order().ToList();
        Assert.Equal(new[] { "earlier", "late", "midnight" }, before);
    }

    [ConformanceFact]
    public void TextUtcRejectsAQueryValueWithSubMicrosecondTicks()
    {
        using var space = Open(dateTimeOffset: SpoDateTimeOffsetFormat.TextUtc);
        var moment = Instant.AddTicks(1);
        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Person>().Where(p => p.Joined < moment).ToList());
        Assert.Equal("SPO1013", ex.Code);
    }

    [ConformanceFact]
    public void TextRoundTripStillRejectsDateTimeOffsetInWhereAndOrderBy()
    {
        if (NewProvider().Name is "PostgreSQL" or "SQL Server")
            return; // PostgreSQL stores DateTimeOffset as native timestamptz (D-61) and SQL Server as datetime2 in UTC: both are always queryable

        using var space = Open();
        var moment = Instant;
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Person>().Where(p => p.Joined == moment).ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Person>().OrderBy(p => p.Joined).ToList()).Code);
    }

    [ConformanceFact]
    [Trait("Provider", "PostgreSQL and SQL Server")]
    public void DateTimeOffsetIsQueryableInWhereAndOrderByOnNativeTimeColumns()
    {
        if (NewProvider().Name is not ("PostgreSQL" or "SQL Server"))
            return;

        using var space = Open();
        var p1 = NewPerson(space, "ann", Instant);
        var p2 = NewPerson(space, "bob", Instant.AddHours(1));
        space.CommitChanges();

        var moment = Instant;
        var results = space.Query<Person>().Where(p => p.Joined == moment).ToList();
        Assert.Single(results);
        Assert.Equal("ann", results[0].Name);

        var ordered = space.Query<Person>().OrderBy(p => p.Joined).Select(p => p.Name).ToList();
        Assert.Equal(["ann", "bob"], ordered);
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsTextUtcDatabases()
    {
        Guid id;
        using (var space = Open(dateTimeOffset: SpoDateTimeOffsetFormat.TextUtc))
        {
            id = NewPerson(space, "ann", Instant).Id;
            space.CommitChanges();
        }

        using var check = Open(mode: SpoSchemaMode.CheckOnly, dateTimeOffset: SpoDateTimeOffsetFormat.TextUtc);
        Assert.Equal(Instant.UtcTicks, check.GetObjectByKey<Person>(id)!.Joined.UtcTicks);
    }

    [ConformanceFact]
    public void UnknownDateTimeOffsetFormatIsRejectedWhenSet()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoModelBuilder().UseStorageFormats(new SpoStorageFormats { DateTimeOffset = (SpoDateTimeOffsetFormat)99 }));
    }

    [ConformanceFact]
    public void DefaultStoresEnumsAsTheirInteger()
    {
        using (var space = Open())
        {
            var gold = NewPerson(space, "bob");
            gold.Level = Tier.Gold;
            space.CommitChanges();
        }

        Assert.Equal("INTEGER", LevelType());
        Assert.Equal(2L, Convert.ToInt64(Raw("SELECT \"Level\" FROM \"Person\" WHERE \"Name\" = 'bob'"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void TextCamelCaseStoresTheMemberNameWithALowerCaseFirstLetter()
    {
        using (var space = Open(enumFormat: SpoEnumFormat.TextCamelCase))
        {
            var gold = NewPerson(space, "bob");
            gold.Level = Tier.Gold;
            NewPerson(space, "ann");
            space.CommitChanges();
        }

        Assert.Equal("TEXT", LevelType());
        Assert.Equal("gold", Raw("SELECT \"Level\" FROM \"Person\" WHERE \"Name\" = 'bob'"));
        Assert.Equal("basic", Raw("SELECT \"Level\" FROM \"Person\" WHERE \"Name\" = 'ann'"));
    }

    [ConformanceFact]
    public void TextCamelCaseReadsBackAndFiltersByEquality()
    {
        using (var space = Open(enumFormat: SpoEnumFormat.TextCamelCase))
        {
            var gold = NewPerson(space, "bob");
            gold.Level = Tier.Gold;
            NewPerson(space, "ann");
            space.CommitChanges();
        }

        using var check = Open(enumFormat: SpoEnumFormat.TextCamelCase);
        Assert.Equal(["bob"], check.Query<Person>().Where(p => p.Level == Tier.Gold).ToList().Select(p => p.Name));
        Assert.Equal(["ann"], check.Query<Person>().Where(p => p.Level != Tier.Gold).ToList().Select(p => p.Name));
    }

    [ConformanceFact]
    public void TextCamelCaseRejectsOrderingInWhereAndOrderBy()
    {
        using var space = Open(enumFormat: SpoEnumFormat.TextCamelCase);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Person>().Where(p => p.Level > Tier.Basic).ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Person>().OrderBy(p => p.Level).ToList()).Code);
    }

    [ConformanceFact]
    public void TextCamelCaseFailsTheReadOfAStoredNameThatIsNoMember()
    {
        Guid id;
        using (var space = Open(enumFormat: SpoEnumFormat.TextCamelCase))
        {
            id = NewPerson(space, "bob").Id;
            space.CommitChanges();
        }

        Execute("UPDATE \"Person\" SET \"Level\" = 'platinum' WHERE \"Name\" = 'bob'");
        using var check = Open(enumFormat: SpoEnumFormat.TextCamelCase);
        var ex = ThrowsValueError(() => check.GetObjectByKey<Person>(id));
        Assert.Equal(("SPO1019", "Person", "Level"), (ex.Code, ex.Table, ex.Column));
    }

    [ConformanceFact]
    public void TextCamelCaseRejectsAValueThatIsNoMemberAndWritesNothing()
    {
        Guid id;
        using (var space = Open(enumFormat: SpoEnumFormat.TextCamelCase))
        {
            id = NewPerson(space, "bob").Id;
            space.CommitChanges();
        }

        using (var space = Open(enumFormat: SpoEnumFormat.TextCamelCase))
        {
            space.GetObjectByKey<Person>(id)!.Level = (Tier)9;
            var ex = ThrowsValueError(() => space.CommitChanges());
            Assert.Equal("SPO1019", ex.Code);
        }

        Assert.Equal("basic", Raw("SELECT \"Level\" FROM \"Person\" WHERE \"Name\" = 'bob'"));
    }

    [ConformanceFact]
    public void GeneratedMetadataCarriesEachMemberNameAndValue()
    {
        var members = Person.SpoMetadata.Properties.Single(p => p.ClrName == "Level").EnumMembers;
        Assert.Equal([("Basic", 1L), ("Gold", 2L)], members!.Select(m => (m.Name, m.Value)));
    }

    [ConformanceFact]
    public void CheckOnlyRejectsAnEnumFormatThatDiffersFromTheDatabase()
    {
        using (var space = Open())
        {
            NewPerson(space, "ann");
            space.CommitChanges();
        }

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(mode: SpoSchemaMode.CheckOnly, enumFormat: SpoEnumFormat.TextCamelCase));
        Assert.Equal(SpoSchemaMismatchKind.ColumnDiffers, ex.Kind);
        Assert.Equal("Level", ex.Column);
        Assert.Equal("INTEGER", LevelType()); // nothing was changed
    }

    [ConformanceFact]
    public void TextCamelCaseRejectsTwoMembersThatWouldStoreTheSameName()
    {
        var builder = new SpoModelBuilder().AddModule<SwatchModule>()
            .UseStorageFormats(new SpoStorageFormats { Enum = SpoEnumFormat.TextCamelCase });
        var ex = Assert.Throws<SpoModelException>(() => builder.Build(NewProvider()));
        Assert.Equal("SPO1020", ex.Code);
    }

    [ConformanceFact]
    public void UnknownEnumFormatIsRejectedWhenSet()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoModelBuilder().UseStorageFormats(new SpoStorageFormats { Enum = (SpoEnumFormat)99 }));
    }
}

// Two members that differ only in the case of the first letter would store the same name in the camelCase format.
public enum Shade : byte { Gold = 1, gold = 2 }

[SpoEntity("f92e7c72-8ae4-481f-8120-8d619b545a9a")]
public partial class Swatch : SPOBaseObject
{
    [SpoField(1)] public Shade Tone { get => field; set => SetPropertyValue(nameof(Tone), ref field, value); }
}

public sealed class SwatchModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Swatch.SpoMetadata];
}
