using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7b1c2d3e-4f50-4a61-9b72-8c93a4b5c6d1")]
public partial class BkCountry : SPOObject<string>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string OwnId { get => Id; set => Id = value; }

    [SpoField(2)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("7b1c2d3e-4f50-4a61-9b72-8c93a4b5c6d2")]
public partial class BkRank : SPOObject<int>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public int OwnId { get => Id; set => Id = value; }

    [SpoField(2)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("7b1c2d3e-4f50-4a61-9b72-8c93a4b5c6d3")]
public partial class BkLedger : SPOObject<long>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public long OwnId { get => Id; set => Id = value; }

    [SpoField(2)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("7b1c2d3e-4f50-4a61-9b72-8c93a4b5c6d4")]
public partial class BkCity : SPOBaseObject
{
    [SpoField(2)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(1), SpoAssociation("BkCity-Country")] public partial BkCountry? Country { get; set; }

    [SpoKeyOf(nameof(Country))] public partial string? CountryCode { get; }
}

[SpoEntity("7b1c2d3e-4f50-4a61-9b72-8c93a4b5c6d5")]
[SpoBaseObject(IdColumn = "row_id")]
public partial class BkRenamedId : SPOObject<string>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

public sealed class BaseKeyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BkCountry.SpoMetadata, BkRank.SpoMetadata, BkLedger.SpoMetadata, BkCity.SpoMetadata];
}

public sealed class BaseKeyIdColumnModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BkRenamedId.SpoMetadata];
}

/// <summary>
/// A base-class entity keyed by a <c>string</c>, <c>int</c> or <c>long</c> <c>Id</c>: <c>Id</c> is always the key and keeps its column
/// (D-71, D-110). These cases replace the earlier design where a key attribute replaced <c>Id</c> (D-75, P1.F3.2).
/// </summary>
public abstract class BaseKeyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<BaseKeyModule>().Build(NewProvider());

    [ConformanceFact]
    public void AStringKeyedEntityInsertsGetsUpdatesAndDeletesByItsId()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var country = space.CreateObject<BkCountry>("HR");
            country.Name = "Croatia";
            space.CommitChanges();
            Assert.Equal("HR", country.Id);
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            var country = space.GetObjectByKey<BkCountry>("HR")!;
            Assert.Equal("Croatia", country.Name);
            Assert.Equal("HR", country.Id);
            Assert.Equal(1, country.Version);
            country.Name = "Hrvatska";
            space.CommitChanges();
            Assert.Equal(2, country.Version);
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            space.Delete(space.GetObjectByKey<BkCountry>("HR")!);
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
            Assert.Null(space.GetObjectByKey<BkCountry>("HR")); // soft deleted: the filter hides it
    }

    [ConformanceFact]
    public void AnIntKeyedEntityRoundTripsIncludingZeroAndNegativeKeys()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            foreach (var number in new[] { 0, -5, 42 })
                space.CreateObject<BkRank>(number).Label = $"n{number}";
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            Assert.Equal($"n{-5}", space.GetObjectByKey<BkRank>(-5)!.Label);
            space.GetObjectByKey<BkRank>(42)!.Label = "changed";
            space.Delete(space.GetObjectByKey<BkRank>(0)!);
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("changed", read.GetObjectByKey<BkRank>(42)!.Label);
        Assert.Equal([-5, 42], read.Query<BkRank>().OrderBy(r => r.Id).Select(r => r.Id).ToList());
    }

    [ConformanceFact]
    public void ALongKeyedEntityRoundTripsBeyondTheIntRange()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<BkLedger>(9_000_000_000L).Label = "big";
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("big", read.GetObjectByKey<BkLedger>(9_000_000_000L)!.Label);
        Assert.Throws<ArgumentException>(() => read.GetObjectByKey<BkLedger>(5)); // an int is not a long key
    }

    [ConformanceFact]
    public void StringKeysAreComparedOrdinally()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            foreach (var key in OrdinalKeys())
                space.CreateObject<BkCountry>(key).Name = "v:" + key;
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("v:A", read.GetObjectByKey<BkCountry>("A")!.Name);
        if (OrdinalKeys().Contains("a "))
            Assert.Equal("v:a ", read.GetObjectByKey<BkCountry>("a ")!.Name);
        Assert.Null(read.GetObjectByKey<BkCountry>("b"));
        Assert.Equal(OrdinalKeys().Length, read.Query<BkCountry>().Count());
    }

    [ConformanceTheory]
    [InlineData("")]
    [InlineData(null)]
    public void ANullOrEmptyStringKeyIsRefusedWithItsCode(string? key)
    {
        using var space = Model().OpenObjectSpace(Db);

        var ex = Assert.Throws<SpoObjectSpaceException>(() => key is null ? space.CreateObject<BkCountry>() : space.CreateObject<BkCountry>(key));

        Assert.Equal("SPO1065", ex.Code);
    }

    [ConformanceFact]
    public void AReferenceCarriesTheKeysTypeAndLoadsThroughInclude()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var city = space.CreateObject<BkCity>();
            city.Name = "Zagreb";
            var bkCountry = space.CreateObject<BkCountry>("HR");
            bkCountry.Name = "Croatia";
            city.Country = bkCountry;
            space.CreateObject<BkCity>().Name = "Nowhere";
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        var cities = read.Query<BkCity>().Include(c => c.Country).OrderBy(c => c.Name).ToList();
        Assert.Null(cities[0].Country);
        Assert.Equal("HR", cities[1].CountryCode);
        Assert.Equal("Croatia", cities[1].Country!.Name);
    }

    [ConformanceFact]
    public void AForeignKeyToAMissingKeyViolatesTheConstraint()
    {
        using var space = Model().OpenObjectSpace(Db);
        var bkCity = space.CreateObject<BkCity>();
        bkCity.Name = "Dangling";
        ReferenceKey.Set(bkCity, "Country", "XX");

        Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges());
    }

    // Was IdHasNoColumnAndTheKeyIsThePrimaryKey: Id now keeps its column, first, and is the only key column.
    [ConformanceFact]
    public void IdIsTheFirstColumnAndThePrimaryKeyStoredByTheKeyType()
    {
        Model().OpenObjectSpace(Db).Dispose();

        Assert.Equal("Id", Db.ColumnNames("BkCountry")[0]);
        Assert.Equal("Id", Db.PrimaryKeyColumn("BkCountry"));
        Assert.Equal("TEXT", Db.ColumnType("BkCountry", "Id"));
        Assert.Equal("Id", Db.PrimaryKeyColumn("BkRank"));
        Assert.Equal("INTEGER", Db.ColumnType("BkRank", "Id"));
        Assert.Equal("INTEGER", Db.ColumnType("BkLedger", "Id"));
        Assert.Contains("Version", Db.ColumnNames("BkCountry"));
    }

    // Was AQueryOnIdOfAKeyedEntityFailsWithItsCode (SPO1067, retired): Id has a column, so a query on it works.
    [ConformanceFact]
    public void AQueryFiltersOrdersAndSelectsOnAStringId()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            foreach (var key in new[] { "SI", "HR", "AT" })
                space.CreateObject<BkCountry>(key).Name = "n:" + key;
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("n:HR", Assert.Single(read.Query<BkCountry>().Where(c => c.Id == "HR").ToList()).Name);
        Assert.Equal(["AT", "HR", "SI"], read.Query<BkCountry>().OrderBy(c => c.Id).Select(c => c.Id).ToList());
    }

    [ConformanceFact]
    public void AGuidLookupOnAStringKeyIsTheKeyMismatchError()
    {
        using var space = Model().OpenObjectSpace(Db);

        Assert.Throws<ArgumentException>(() => space.GetObjectByKey<BkCountry>(Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => space.GetObjectByKey<BkRank>("5"));
    }

    // Was IdColumnOnAKeyedEntityFailsAtActivationWithItsCode (SPO1068, retired): IdColumn now renames the key column.
    [ConformanceFact]
    public void IdColumnOnTheClassRenamesTheKeyColumnOfAStringKeyedEntity()
    {
        var model = new SpoModelBuilder().AddModule<BaseKeyIdColumnModule>().Build(NewProvider());
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<BkRenamedId>("k1").Label = "one";
            space.CommitChanges();
        }

        Assert.Equal("row_id", Db.PrimaryKeyColumn("BkRenamedId"));
        Assert.DoesNotContain("Id", Db.ColumnNames("BkRenamedId"));
        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("one", read.GetObjectByKey<BkRenamedId>("k1")!.Label);
    }

    // Was AModelWideIdColumnNameIsIgnoredForKeyedEntities: the model-wide name now applies to every key type.
    [ConformanceFact]
    public void AModelWideIdColumnNameRenamesTheKeyColumnOfEveryKeyType()
    {
        var model = new SpoModelBuilder().AddModule<BaseKeyModule>()
            .UseBaseObject(o => o.Column(SpoBaseColumn.Id, "row_id")).Build(NewProvider());

        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<BkCountry>("HR").Name = "Croatia";
            space.CommitChanges();
        }

        Assert.Equal("row_id", Db.PrimaryKeyColumn("BkCountry"));
        Assert.Equal("row_id", Db.PrimaryKeyColumn("BkRank"));
        Assert.Equal("row_id", Db.PrimaryKeyColumn("BkLedger"));
        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("Croatia", read.GetObjectByKey<BkCountry>("HR")!.Name);
    }

    // Was TheSnapshotsPrimaryKeyIsTheKeysFieldNumber (field 1): the key is now always field 1000001.
    [ConformanceFact]
    public void TheSnapshotsPrimaryKeyIsTheIdFieldNumber()
    {
        var snapshot = Model().ExportSchemaSnapshot();

        using var json = System.Text.Json.JsonDocument.Parse(snapshot);
        var entity = json.RootElement.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("table").GetString() == "BkCountry");
        Assert.Equal([1000001], entity.GetProperty("primaryKey").EnumerateArray().Select(n => n.GetInt32()));
    }

    // Was CheckOnlyAcceptsATableWithoutIdAndRejectsOneWithAnExtraIdColumn: a table in the earlier shape (key column, no Id) is now refused.
    [ConformanceFact]
    public void CheckOnlyAcceptsTheCreatedTableAndRejectsOneWithoutId()
    {
        var created = Model();
        created.OpenObjectSpace(Db).Dispose();
        var checkOnly = new SpoModelBuilder().AddModule<BaseKeyModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        checkOnly.OpenObjectSpace(Db).Dispose();

        Db.Execute(Db.Ddl("DROP TABLE \"BkCity\""));
        Db.Execute(Db.Ddl("DROP TABLE \"BkCountry\""));
        Db.Execute(Db.Ddl("CREATE TABLE \"BkCountry\" (\"Code\" TEXT NOT NULL, \"CreatedAt\" TICKS NOT NULL, \"ModifiedAt\" TICKS NOT NULL, " +
            "\"IsDeleted\" BOOL NOT NULL, \"DeletedAt\" TICKS, \"Version\" INTEGER NOT NULL, \"CreatedBy\" TEXT250, \"ModifiedBy\" TEXT250, \"DeletedBy\" TEXT250, \"Name\" TEXT NOT NULL, PRIMARY KEY (\"Code\"))"));

        // A model checks a database at its first open only (D-122), so the changed tables are checked by a new model, as after a restart.
        var restarted = new SpoModelBuilder().AddModule<BaseKeyModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => restarted.OpenObjectSpace(Db));
        Assert.Contains(ex.Differences, d => d.Table == "BkCountry" && d.Column == "Id");
    }
}
