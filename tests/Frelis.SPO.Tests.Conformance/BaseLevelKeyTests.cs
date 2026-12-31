using System.Text.Json;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("8c2d3e4f-5061-4b72-8c83-9da4b5c6d7e1")]
public partial class BlCountry : SPOObject<string>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("BlCity-Country")] public partial SpoCollection<BlCity> Cities { get; }
}

[SpoEntity("8c2d3e4f-5061-4b72-8c83-9da4b5c6d7e2")]
public partial class BlRank : SPOObject<int>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public int OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("8c2d3e4f-5061-4b72-8c83-9da4b5c6d7e3")]
public partial class BlLedger : SPOObject<long>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public long OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("8c2d3e4f-5061-4b72-8c83-9da4b5c6d7e4")]
public partial class BlInvoice : SPOObject<Guid>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public Guid OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

[SpoEntity("8c2d3e4f-5061-4b72-8c83-9da4b5c6d7e5")]
public partial class BlCity : SPOBaseObject
{
    [SpoField(2)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(1), SpoAssociation("BlCity-Country")] public partial BlCountry? Country { get; set; }

    [SpoKeyOf(nameof(Country))] public partial string? CountryId { get; }
}

[SpoEntity("8c2d3e4f-5061-4b72-8c83-9da4b5c6d7e6")]
public partial class BlEntry : SPOObject<long>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public long OwnId { get => Id; set => Id = value; }

    [SpoField(3)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoField(1), SpoAssociation("BlEntry-Rank")] public partial BlRank? Rank { get; set; }

    [SpoKeyOf(nameof(Rank))] public partial int? RankId { get; }
    [SpoField(2), SpoAssociation("BlEntry-Ledger")] public partial BlLedger Ledger { get; set; }

    [SpoKeyOf(nameof(Ledger))] public partial long LedgerId { get; }
}

public sealed class BaseLevelKeyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [BlCountry.SpoMetadata, BlRank.SpoMetadata, BlLedger.SpoMetadata, BlInvoice.SpoMetadata, BlCity.SpoMetadata, BlEntry.SpoMetadata];
}

// The four key types without references, for the replay test (a replayed CREATE TABLE declares no foreign keys).
public sealed class BaseLevelKeyTablesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BlCountry.SpoMetadata, BlRank.SpoMetadata, BlLedger.SpoMetadata, BlInvoice.SpoMetadata];
}

/// <summary>
/// <c>SPOObject&lt;TKey&gt;</c> for each key type end to end (D-71, D-110, P1.F3.1): <c>Id</c> is the key, typed by the base class,
/// stored by its type, with the audit, soft-delete and version columns of the full level.
/// </summary>
public abstract class BaseLevelKeyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<BaseLevelKeyModule>().Build(NewProvider());

    // D-125: an application-chosen key of a full-level entity goes through CreateObject<T>(key); nothing outside the entity sets Id.
    [ConformanceFact]
    public void CreateObjectWithAKeyGivesAFullLevelEntityThatKeyAndTheRowMatchesAfterAReload()
    {
        var model = Model();
        var guid = Guid.CreateVersion7();
        using (var space = model.OpenObjectSpace(Db))
        {
            var country = space.CreateObject<BlCountry>("HR");
            country.Name = "Croatia";
            var rank = space.CreateObject<BlRank>(7);
            rank.Label = "seven";
            var ledger = space.CreateObject<BlLedger>(9_000_000_000L);
            ledger.Label = "big";
            var invoice = space.CreateObject<BlInvoice>(guid);
            invoice.Number = "I-1";
            Assert.Equal(("HR", 7, 9_000_000_000L, guid), (country.Id, rank.Id, ledger.Id, invoice.Id));

            space.CommitChanges();

            Assert.Equal((1L, 1L, 1L, 1L), (country.Version, rank.Version, ledger.Version, invoice.Version));
        }

        using var reloaded = model.OpenObjectSpace(Db);
        Assert.Equal(("HR", "Croatia"), (reloaded.GetObjectByKey<BlCountry>("HR")!.Id, reloaded.GetObjectByKey<BlCountry>("HR")!.Name));
        Assert.Equal((7, "seven"), (reloaded.GetObjectByKey<BlRank>(7)!.Id, reloaded.GetObjectByKey<BlRank>(7)!.Label));
        Assert.Equal((9_000_000_000L, "big"), (reloaded.GetObjectByKey<BlLedger>(9_000_000_000L)!.Id, reloaded.GetObjectByKey<BlLedger>(9_000_000_000L)!.Label));
        Assert.Equal((guid, "I-1"), (reloaded.GetObjectByKey<BlInvoice>(guid)!.Id, reloaded.GetObjectByKey<BlInvoice>(guid)!.Number));
        // The generated Guid key needs nothing from the application.
        var generated = reloaded.CreateObject<BlInvoice>();
        Assert.NotEqual(Guid.Empty, generated.Id);
    }

    [ConformanceFact]
    public void AQueryByTheIdOfAFullLevelEntityStillFindsTheRow()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<BlCountry>("HR").Name = "Croatia";
            space.CreateObject<BlCountry>("SI").Name = "Slovenia";
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        // The Id the query names is the one SPOObject<TKey> declares; it is the same column.
        Assert.Equal(["Slovenia"], read.Query<BlCountry>().Where(c => c.Id == "SI").ToList().Select(c => c.Name));
        Assert.Equal(["HR", "SI"], read.Query<BlCountry>().OrderBy(c => c.Id).Select(c => c.Id).ToList());
    }

    [ConformanceFact]
    public void AStringKeyedObjectInsertsGetsUpdatesAndSoftDeletes()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var country = space.CreateObject<BlCountry>("HR");
            country.Name = "Croatia";
            space.CommitChanges();
            Assert.Equal("HR", country.Id);
            Assert.Equal(1, country.Version);
            Assert.NotEqual(default, country.CreatedAt);
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            var country = space.GetObjectByKey<BlCountry>("HR")!;
            Assert.Equal("Croatia", country.Name);
            country.Name = "Hrvatska";
            space.CommitChanges();
            Assert.Equal(2, country.Version);
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            Assert.Equal("Hrvatska", space.GetObjectByKey<BlCountry>("HR")!.Name);
            space.Delete(space.GetObjectByKey<BlCountry>("HR")!);
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            Assert.Null(space.GetObjectByKey<BlCountry>("HR")); // soft deleted: the filter hides it
            var deleted = Assert.Single(space.Query<BlCountry>().IncludeDeleted().ToList());
            Assert.True(deleted.IsDeleted);
            Assert.NotNull(deleted.DeletedAt);
            Assert.Equal("HR", deleted.Id);
        }
    }

    [ConformanceFact]
    public void AnIntKeyedObjectRoundTripsAndZeroIsAValidKeyThatIsNeverFilled()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            foreach (var number in new[] { 0, -5, 42, int.MaxValue })
                space.CreateObject<BlRank>(number).Label = $"n{number}";
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            Assert.Equal("n0", space.GetObjectByKey<BlRank>(0)!.Label);
            Assert.Equal($"n{-5}", space.GetObjectByKey<BlRank>(-5)!.Label);
            space.GetObjectByKey<BlRank>(42)!.Label = "changed";
            space.Delete(space.GetObjectByKey<BlRank>(int.MaxValue)!);
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("changed", read.GetObjectByKey<BlRank>(42)!.Label);
        Assert.Null(read.GetObjectByKey<BlRank>(int.MaxValue));
        Assert.Equal([-5, 0, 42], read.Query<BlRank>().OrderBy(r => r.Id).Select(r => r.Id).ToList());
    }

    [ConformanceFact]
    public void ALongKeyedObjectRoundTripsBeyondTheIntRangeAndTheClrTypeOfTheKeyCounts()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<BlLedger>(9_000_000_000L).Label = "big";
            space.CreateObject<BlLedger>(long.MinValue).Label = "min";
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            space.GetObjectByKey<BlLedger>(9_000_000_000L)!.Label = "bigger";
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("bigger", read.GetObjectByKey<BlLedger>(9_000_000_000L)!.Label);
        Assert.Equal("min", read.GetObjectByKey<BlLedger>(long.MinValue)!.Label);
        Assert.Throws<ArgumentException>(() => read.GetObjectByKey<BlLedger>(5)); // an int is not a long key
        Assert.Throws<ArgumentException>(() => read.GetObjectByKey<BlLedger>("5"));
        Assert.Null(read.GetObjectByKey<BlLedger>(5L));
    }

    [ConformanceFact]
    public void AGuidKeyedObjectOnSPOObjectOfGuidIsFilledWithAUuidV7WhenEmptyAndKeptWhenSupplied()
    {
        var model = Model();
        var supplied = Guid.NewGuid();
        Guid filled;
        using (var space = model.OpenObjectSpace(Db))
        {
            var generated = space.CreateObject<BlInvoice>();
            generated.Number = "A-1";
            space.CreateObject<BlInvoice>(supplied).Number = "A-2";
            filled = generated.Id;
            Assert.NotEqual(Guid.Empty, filled);
            Assert.Equal(7, filled.Version);
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("A-1", read.GetObjectByKey<BlInvoice>(filled)!.Number);
        Assert.Equal("A-2", read.GetObjectByKey<BlInvoice>(supplied)!.Number);
        Assert.Throws<ArgumentException>(() => read.GetObjectByKey<BlInvoice>("A-1"));
    }

    [ConformanceFact]
    public void AQueryOnIdWorksForEveryKeyType()
    {
        var model = Model();
        var invoice = Guid.NewGuid();
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<BlCountry>("HR").Name = "Croatia";
            space.CreateObject<BlCountry>("AT").Name = "Austria";
            space.CreateObject<BlRank>(1).Label = "one";
            space.CreateObject<BlRank>(2).Label = "two";
            space.CreateObject<BlLedger>(10_000_000_000L).Label = "big";
            space.CreateObject<BlLedger>(3L).Label = "small";
            space.CreateObject<BlInvoice>(invoice).Number = "X";
            space.CreateObject<BlInvoice>().Number = "Y";
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        var code = "HR";
        Assert.Equal("Croatia", read.Query<BlCountry>().Single(c => c.Id == code).Name);
        Assert.Equal(["AT", "HR"], read.Query<BlCountry>().OrderBy(c => c.Id).Select(c => c.Id).ToList());
        Assert.Equal("two", read.Query<BlRank>().Single(r => r.Id > 1).Label);
        Assert.Equal("big", read.Query<BlLedger>().Single(l => l.Id >= 5_000_000_000L).Label);
        Assert.Equal("X", read.Query<BlInvoice>().Single(i => i.Id == invoice).Number);
        Assert.Equal(2, read.Query<BlInvoice>().Count(i => i.Id != Guid.Empty));
    }

    [ConformanceFact]
    public void StringKeysAreComparedOrdinallySoCaseAndAccentsAndSpacesDiffer()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            foreach (var key in OrdinalKeys())
                space.CreateObject<BlCountry>(key).Name = "v:" + key;
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("v:A", read.GetObjectByKey<BlCountry>("A")!.Name);
        Assert.Equal("v:á", read.GetObjectByKey<BlCountry>("á")!.Name);
        if (OrdinalKeys().Contains("a "))
            Assert.Equal("v:a ", read.GetObjectByKey<BlCountry>("a ")!.Name);
        Assert.Null(read.GetObjectByKey<BlCountry>("b"));
        Assert.Equal(OrdinalKeys().Length, read.Query<BlCountry>().Count());
        Assert.Equal("v:a", read.Query<BlCountry>().Single(c => c.Id == "a").Name);
    }

    [ConformanceTheory]
    [InlineData("x'; DROP TABLE \"BlCountry\"; --")]
    [InlineData("' OR '1'='1")]
    [InlineData("a/* comment */b")]
    [InlineData("50%_\\")]
    public void AStringIdIsAlwaysDataInInsertGetUpdateDeleteAndQuery(string key)
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<BlCountry>("other").Name = "other";
            space.CreateObject<BlCountry>(key).Name = "evil";
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            Assert.Equal("evil", space.GetObjectByKey<BlCountry>(key)!.Name);
            Assert.Equal(key, space.Query<BlCountry>().Single(c => c.Id == key).Id);
            Assert.Equal(key, space.Query<BlCountry>().Single(c => c.Id.StartsWith(key)).Id);
            space.GetObjectByKey<BlCountry>(key)!.Name = "still data";
            space.CommitChanges();
            space.Delete(space.GetObjectByKey<BlCountry>(key)!);
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Contains("BlCountry", Db.TableNames());
        Assert.Equal("other", read.Query<BlCountry>().Single().Id);
        Assert.Equal("still data", read.Query<BlCountry>().IncludeDeleted().Single(c => c.Id == key).Name);
    }

    [ConformanceTheory]
    [InlineData("")]
    [InlineData(null)]
    public void ANullOrEmptyStringIdIsRefusedWithItsCodeAndNothingIsTracked(string? key)
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);

        // An empty key is refused when it is passed; without a key the Id is still empty after construction.
        var ex = Assert.Throws<SpoObjectSpaceException>(() => key is null ? space.CreateObject<BlCountry>() : space.CreateObject<BlCountry>(key));

        Assert.Equal("SPO1065", ex.Code);
        Assert.Contains(nameof(BlCountry), ex.Message);
        space.CommitChanges();
        Assert.Equal(0, space.Query<BlCountry>().IncludeDeleted().Count());
    }

    [ConformanceFact]
    public void TheSameIdTwiceIsRefusedInMemoryAndByTheDatabase()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<BlRank>(0).Label = "first";
            // 0 is a key like any other: a second new object with 0 is the existing "key already tracked" error.
            Assert.Throws<ArgumentException>(() => space.CreateObject<BlRank>(0));
            space.CommitChanges();
        }

        using var other = model.OpenObjectSpace(Db);
        other.CreateObject<BlRank>(0).Label = "again";
        Assert.Throws<SpoUniqueViolationException>(() => other.CommitChanges());
    }

    [ConformanceFact]
    public void ReferencesUseTheTargetsKeyTypeSaveInOrderAndLoadThroughInclude()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            // Referrers are added first; the save writes the targets first (A-08).
            var city = space.CreateObject<BlCity>();
            city.Name = "Zagreb";
            var entry = space.CreateObject<BlEntry>(1L);
            entry.Text = "ranked";
            var unranked = space.CreateObject<BlEntry>(2L);
            unranked.Text = "unranked";
            var country = space.CreateObject<BlCountry>("HR");
            country.Name = "Croatia";
            var rank = space.CreateObject<BlRank>(0);
            rank.Label = "zero";
            var ledger = space.CreateObject<BlLedger>(9_000_000_000L);
            ledger.Label = "big";
            city.Country = country;
            entry.Rank = rank;
            entry.Ledger = ledger;
            unranked.Ledger = ledger;
            Assert.Equal(("HR", 0, 9_000_000_000L), (city.CountryId, entry.RankId, entry.LedgerId)); // the setter writes value.Id
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        var loadedCity = read.Query<BlCity>().Include(c => c.Country).Single();
        Assert.Equal("Croatia", loadedCity.Country!.Name);
        var entries = read.Query<BlEntry>().Include(e => e.Rank).Include(e => e.Ledger).OrderBy(e => e.Id).ToList();
        Assert.Equal("zero", entries[0].Rank!.Label);
        Assert.Null(entries[1].Rank);
        Assert.Same(entries[0].Ledger, entries[1].Ledger);
        Assert.Equal(9_000_000_000L, entries[1].Ledger.Id);

        var country2 = read.GetObjectByKey<BlCountry>("HR")!;
        read.Load(country2, c => c.Cities);
        Assert.Equal("Zagreb", Assert.Single(country2.Cities).Name);
        Assert.Single(read.Query<BlCountry>().Include(c => c.Cities).Single().Cities);
    }

    [ConformanceFact]
    public void IncludedTextReferencesPreserveTheExactTargetKey()
    {
        var model = Model();
        var ordinalKeys = OrdinalKeys();
        string[] keys = [.. ordinalKeys, "č's / 50%_"];
        using (var space = model.OpenObjectSpace(Db))
        {
            foreach (var key in keys)
            {
                var country = space.CreateObject<BlCountry>(key);
                country.Name = "country:" + key;
                var city = space.CreateObject<BlCity>();
                city.Name = key;
                city.Country = country;
            }
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        var cities = read.Query<BlCity>().Include(c => c.Country).ToList();
        Assert.Equal(keys.Order(StringComparer.Ordinal), cities.Select(static city => city.Name).Order(StringComparer.Ordinal));
        foreach (var city in cities)
        {
            var country = Assert.IsType<BlCountry>(city.Country);
            Assert.Equal(city.Name, city.CountryId);
            Assert.Equal(city.Name, country.Id);
            Assert.Equal("country:" + city.Name, country.Name);
            Assert.Same(country, read.GetObjectByKey<BlCountry>(city.Name));
        }

        if (!ordinalKeys.Contains("a "))
            Assert.Null(read.GetObjectByKey<BlCountry>("a "));
    }

    [ConformanceTheory]
    [InlineData("string")]
    [InlineData("int")]
    [InlineData("long")]
    public void AForeignKeyToAMissingKeyOfEachTypeViolatesTheConstraint(string keyType)
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        if (keyType == "string")
            {
                var blCity = space.CreateObject<BlCity>();
                blCity.Name = "dangling";
                ReferenceKey.Set(blCity, "Country", "XX");
            }
        else
        {
            space.CreateObject<BlLedger>(1L).Label = "ledger";
            var blEntry = space.CreateObject<BlEntry>(1L);
            blEntry.Text = "dangling";
            ReferenceKey.Set(blEntry, "Ledger", keyType == "long" ? 404L : 1L);
            ReferenceKey.Set(blEntry, "Rank", keyType == "int" ? 404 : null);
        }

        Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges());
    }

    [ConformanceFact]
    public void ThePrimaryKeyIsTheIdColumnStoredByTheKeyType()
    {
        var model = Model();
        model.OpenObjectSpace(Db).Dispose();

        foreach (var table in new[] { "BlCountry", "BlRank", "BlLedger", "BlInvoice" })
            Assert.Equal("Id", Db.PrimaryKeyColumn(table));
        Assert.Equal("TEXT", Db.ColumnType("BlCountry", "Id"));
        Assert.Equal("INTEGER", Db.ColumnType("BlRank", "Id"));
        Assert.Equal("INTEGER", Db.ColumnType("BlLedger", "Id"));

        var id = (string table) => model.Schema.Tables.Single(t => t.Name == table).Columns.Single(c => c.Name == "Id");
        Assert.Equal(
            [SpoStorageType.String, SpoStorageType.Int32, SpoStorageType.Int64, SpoStorageType.Guid],
            new[] { "BlCountry", "BlRank", "BlLedger", "BlInvoice" }.Select(t => id(t).StorageType));
        Assert.All(new[] { "BlCountry", "BlRank", "BlLedger", "BlInvoice" }, t => Assert.False(id(t).IsNullable));
    }

    [ConformanceFact]
    public void TheSnapshotRecordsTheKeyTypeOfEachTableAndCheckOnlyAcceptsTheTables()
    {
        var model = Model();
        model.OpenObjectSpace(Db).Dispose();

        new SpoModelBuilder().AddModule<BaseLevelKeyModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider()).OpenObjectSpace(Db).Dispose();

        using var snapshot = JsonDocument.Parse(model.ExportSchemaSnapshot());
        var keyTypes = snapshot.RootElement.GetProperty("entities").EnumerateArray().ToDictionary(
            e => e.GetProperty("table").GetString()!,
            e =>
            {
                Assert.Equal([1000001], e.GetProperty("primaryKey").EnumerateArray().Select(n => n.GetInt32()));
                return e.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("number").GetInt32() == 1000001).GetProperty("type").GetString();
            });
        Assert.Equal("String", keyTypes["BlCountry"]);
        Assert.Equal("Int32", keyTypes["BlRank"]);
        Assert.Equal("Int64", keyTypes["BlLedger"]);
        Assert.Equal("Guid", keyTypes["BlInvoice"]);
        Assert.Equal("Guid", keyTypes["BlCity"]);
        Assert.Equal("Int64", keyTypes["BlEntry"]);
    }

    [ConformanceFact]
    public void AMigrationThatCreatesTheTablesOfEveryKeyTypeReplaysToTheModel()
    {
        var plain = new SpoModelBuilder().AddModule<BaseLevelKeyTablesModule>().Build(NewProvider());
        var registrations = plain.Schema.Tables.Select((table, i) => new SpoMigrationRegistration(
            "app", i + 1, "Create" + table.Name, new CreateTableMigration(table), null, false)).ToArray();
        var model = new SpoModelBuilder().AddModule<BaseLevelKeyTablesModule>().UseMigrations(registrations)
            .UseSchemaMode(SpoSchemaMode.Migrate).Build(NewProvider());

        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);

        Assert.Contains("BlRank", Db.TableNames());
    }

    [ConformanceFact]
    public void AConcurrencyConflictNamesTheNonGuidKey()
    {
        var model = Model();
        using (var seed = model.OpenObjectSpace(Db))
        {
            seed.CreateObject<BlCountry>("HR").Name = "Croatia";
            seed.CreateObject<BlRank>(7).Label = "seven";
            seed.CommitChanges();
        }

        using var first = model.OpenObjectSpace(Db);
        using var second = model.OpenObjectSpace(Db);
        first.GetObjectByKey<BlCountry>("HR")!.Name = "first";
        first.GetObjectByKey<BlRank>(7)!.Label = "first";
        second.GetObjectByKey<BlCountry>("HR")!.Name = "second";
        second.CommitChanges();

        var ex = Assert.Throws<SpoConcurrencyException>(() => first.CommitChanges());

        Assert.Equal("SPO1017", ex.Code);
        Assert.Equal(typeof(BlCountry).FullName, ex.Entity);
        Assert.Equal(new SpoKeyValue("HR"), ex.Key);
    }

    [ConformanceFact]
    public void AnUncertainCommitSummarizesNonGuidKeysByKey()
    {
        // A whole-second clock: the wrapping provider does not round audit times to what every provider stores.
        var model = new SpoModelBuilder().AddModule<BaseLevelKeyModule>().UseTimeProvider(new FakeTime(new DateTimeOffset(2026, 11, 8, 9, 0, 0, TimeSpan.Zero)))
            .Build(new CommitFaultProvider(NewProvider(), beforeCommit: () => throw new IOException("disk gone")));
        var space = model.OpenObjectSpace(Db);
        space.CreateObject<BlCountry>("HR").Name = "Croatia";
        space.CreateObject<BlRank>(0).Label = "zero";
        space.CreateObject<BlLedger>(9_000_000_000L).Label = "big";
        var invoice = space.CreateObject<BlInvoice>();
        invoice.Number = "A-1";

        var ex = Assert.Throws<SpoCommitUncertainException>(space.CommitChanges);

        var byEntity = ex.Changes.ToDictionary(c => c.Entity);
        Assert.Equal(new SpoKeyValue("HR"), byEntity[typeof(BlCountry).FullName!].Key);
        Assert.Equal(new SpoKeyValue(0), byEntity[typeof(BlRank).FullName!].Key);
        Assert.Equal(new SpoKeyValue(9_000_000_000L), byEntity[typeof(BlLedger).FullName!].Key);
        Assert.Equal(new SpoKeyValue(invoice.Id), byEntity[typeof(BlInvoice).FullName!].Key);
        Assert.All(ex.Changes, c => Assert.Equal(SpoChangeOperation.Added, c.Operation));
        space.Dispose();
    }

    private sealed class CreateTableMigration(SchemaTable table) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) =>
            m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
            {
                MaxLength = c.MaxLength,
                Format = c.StorageType switch
                {
                    SpoStorageType.Guid => c.GuidFormat.ToString(),
                    SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
                    _ => null,
                },
            }), table.PrimaryKey);
    }
}
