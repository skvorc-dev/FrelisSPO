using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

// Soft delete and versioning on (the defaults).
[SpoEntity("ae4f5061-7283-4d94-8ea5-bfc6d7e8f901")]
public partial class KrCountry : SPOObject<string>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public bool OwnIsDeleted { get => IsDeleted; set => IsDeleted = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string OwnId { get => Id; set => Id = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string? OwnDeletedBy { get => DeletedBy; set => DeletedBy = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public DateTime? OwnDeletedAt { get => DeletedAt; set => DeletedAt = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string? OwnCreatedBy { get => CreatedBy; set => CreatedBy = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public DateTime OwnCreatedAt { get => CreatedAt; set => CreatedAt = value; }

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("ae4f5061-7283-4d94-8ea5-bfc6d7e8f902")]
public partial class KrCity : SPOBaseObject
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public Guid OwnId { get => Id; set => Id = value; }

    [SpoField(2)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(1), SpoAssociation("KrCity-Country")] public partial KrCountry? Country { get; set; }

    [SpoKeyOf(nameof(Country))] public partial string? CountryId { get; }
}

[SpoEntity("ae4f5061-7283-4d94-8ea5-bfc6d7e8f903")]
public partial class KrRank : SPOObject<int>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public int OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("ae4f5061-7283-4d94-8ea5-bfc6d7e8f904")]
public partial class KrBadge : SPOBaseObject
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public Guid OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

// A real DELETE without a version: soft delete and versioning off.
[SpoEntity("ae4f5061-7283-4d94-8ea5-bfc6d7e8f905")]
[SpoSoftDelete(false)]
[SpoVersioning(false)]
public partial class KrCode : SPOObject<string>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public bool OwnIsDeleted { get => IsDeleted; set => IsDeleted = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

// The lite level always deletes with a real DELETE and has no version.
[SpoEntity("ae4f5061-7283-4d94-8ea5-bfc6d7e8f906")]
public partial class KrTag : SPOLiteObject<string>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

// A table name of the longest length (63 characters): PostgreSQL cuts the table part of its primary-key name to fit.
[SpoEntity("ae4f5061-7283-4d94-8ea5-bfc6d7e8f907", Table = "kr_long_table_name_long_table_name_long_table_name_xxxxxxxxxxxx")]
public partial class KrLongName : SPOObject<string>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

// A child that links to a Guid-keyed parent.
[SpoEntity("ae4f5061-7283-4d94-8ea5-bfc6d7e8f908")]
public partial class KrStamp : SPOBaseObject
{
    [SpoField(1), SpoAssociation("KrStamp-Badge")] public partial KrBadge? Badge { get; set; }

    [SpoKeyOf(nameof(Badge))] public partial Guid? BadgeId { get; }
}

public sealed class KeyRuleModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [KrCountry.SpoMetadata, KrCity.SpoMetadata, KrRank.SpoMetadata, KrBadge.SpoMetadata, KrCode.SpoMetadata, KrTag.SpoMetadata, KrLongName.SpoMetadata, KrStamp.SpoMetadata];
}

/// <summary>
/// The key rules of D-110 (P1.F3.5, P1.F2.7): a saved <c>Id</c> never changes (SPO1072 at the setter, SPO1069 at commit as the safety net);
/// a new object's <c>Id</c> may change until the first commit and re-keys the identity map at the setter, unless another tracked object has
/// the new <c>Id</c>; at commit no tracked link may still hold an old <c>Id</c> (SPO1070); inserting over a soft-deleted row's key is SPO1071, found
/// by one probe after the rollback; a hard delete that finds no row is SPO1021. Every failure writes nothing and keeps tracking as it was.
/// </summary>
public abstract class KeyRuleTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<KeyRuleModule>().Build(NewProvider());

    private SpoModel CountingModel(Counter counter) => new SpoModelBuilder().AddModule<KeyRuleModule>().Build(new CountingProvider(NewProvider(), counter));

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), CultureInfo.InvariantCulture);

    // Each delegate creates one object through the seeding ObjectSpace.
    private static void Seed(SpoModel model, ProviderDatabase db, params Action<ISpoObjectSpace>[] create)
    {
        using var space = model.OpenObjectSpace(db);
        foreach (var one in create)
            one(space);
        space.CommitChanges();
    }

    private static void SoftDelete<T>(SpoModel model, ProviderDatabase db, SpoKeyValue key) where T : SPOLiteObject
    {
        using var space = model.OpenObjectSpace(db);
        space.Delete(space.GetObjectByKey<T>(key)!);
        space.CommitChanges();
    }

    private static KrCountry? Read(SpoModel model, ProviderDatabase db, string id)
    {
        using var space = model.OpenObjectSpace(db);
        return space.Query<KrCountry>().IncludeDeleted().SingleOrDefault(c => c.Id == id);
    }

    // ---- Immutable Id: SPO1072 at the setter, SPO1069 as the commit-time safety net ----

    [ConformanceFact]
    public void SettingTheIdOfALoadedObjectIsSpo1072AtTheSetterAndStoresNothing()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia");

        using var space = model.OpenObjectSpace(Db);
        var country = space.GetObjectByKey<KrCountry>("HR")!;
        country.Name = "Hrvatska";

        var ex = Assert.Throws<SpoObjectStateException>(() => country.OwnId = "XX");

        Assert.Equal(SpoObjectStateException.IdCommitted, ex.Code);
        Assert.Equal("SPO1072", ex.Code);
        Assert.Equal("HR", country.Id);
        Assert.Same(country, space.GetObjectByKey<KrCountry>("HR"));
        space.CommitChanges(); // the other change is still pending and saves under the unchanged key
        Assert.Equal("Hrvatska", Read(model, Db, "HR")!.Name);
    }

    [ConformanceFact]
    public void AnIdChangedPastTheSetterIsStillSpo1069AtCommitAndWritesNothing()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia");

        using var space = model.OpenObjectSpace(Db);
        var country = space.GetObjectByKey<KrCountry>("HR")!;
        var (version, modified) = (country.Version, country.ModifiedAt);
        country.Name = "Hrvatska";
        country.SystemSetId("XX"); // what the setter refuses; the commit still checks every saved key
        var added = space.CreateObject<KrCountry>("DE");
        added.Name = "Germany"; // in the same save: not written either

        var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal(SpoObjectSpaceException.IdImmutable, ex.Code);
        Assert.Equal("SPO1069", ex.Code);
        Assert.Equal(new SpoKeyValue("HR"), ex.Key);
        Assert.Equal(1L, Count("KrCountry"));
        Assert.Equal("Croatia", Read(model, Db, "HR")!.Name);
        Assert.Null(Read(model, Db, "XX"));
        // Tracking is as before: the object is still tracked under its saved key, with its values, version and times.
        Assert.Same(country, space.GetObjectByKey<KrCountry>("HR"));
        Assert.Same(added, space.GetObjectByKey<KrCountry>("DE"));
        Assert.Equal((version, modified), (country.Version, country.ModifiedAt));
        Assert.Equal("Hrvatska", country.Name);

        country.SystemSetId("HR");
        space.CommitChanges();
        Assert.Equal("Hrvatska", Read(model, Db, "HR")!.Name);
        Assert.NotNull(Read(model, Db, "DE"));
    }

    [ConformanceFact]
    public async Task SettingTheIdAfterTheFirstCommitIsSpo1072AtTheSetter()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var rank = space.CreateObject<KrRank>(1);
        rank.Label = "one";
        await space.CommitChangesAsync(CancellationToken.None);

        // After the first commit, in the same ObjectSpace.
        Assert.Equal("SPO1072", Assert.Throws<SpoObjectStateException>(() => rank.OwnId = 2).Code);

        Assert.Equal(1, rank.Id);
        rank.Label = "first";
        await space.CommitChangesAsync(CancellationToken.None);
        using var check = model.OpenObjectSpace(Db);
        Assert.Equal("first", check.GetObjectByKey<KrRank>(1)!.Label);
        Assert.Null(check.GetObjectByKey<KrRank>(2));
    }

    [ConformanceFact]
    public void ChangingTheIdOfAnObjectPendingDeleteFailsWithSpo1069AndDeletesNothing()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrTag>("a").Label = "A");

        using var space = model.OpenObjectSpace(Db);
        var tag = space.GetObjectByKey<KrTag>("a")!;
        space.Delete(tag);
        Assert.Equal("SPO1072", Assert.Throws<SpoObjectStateException>(() => tag.Id = "b").Code);
        tag.SystemSetId("b"); // past the setter, the commit refuses it

        Assert.Equal("SPO1069", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
        Assert.Equal(1L, Count("KrTag"));

        tag.SystemSetId("a");
        space.CommitChanges();
        Assert.Equal(0L, Count("KrTag"));
    }

    [ConformanceFact]
    public void ANullOrEmptyIdOnASavedObjectIsSpo1069()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia");

        foreach (var bad in new string?[] { null, "" })
        {
            using var space = model.OpenObjectSpace(Db);
            var country = space.GetObjectByKey<KrCountry>("HR")!;
            Assert.Equal("SPO1072", Assert.Throws<SpoObjectStateException>(() => country.OwnId = bad!).Code);
            country.SystemSetId(bad!); // past the setter, the commit must still refuse it
            var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());
            Assert.Equal("SPO1069", ex.Code);
            Assert.Equal(new SpoKeyValue("HR"), ex.Key);
        }
        Assert.Equal(1L, Count("KrCountry"));
    }

    // ---- An empty Id is never set on a tracked object (SPO1078) ----

    [ConformanceFact]
    public void AnEmptyStringIdOnATrackedNewObjectIsSpo1078AndChangesNothing()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var country = space.CreateObject<KrCountry>("HR");
            country.Name = "Croatia";

            var empty = Assert.Throws<SpoObjectStateException>(() => country.OwnId = "");
            var none = Assert.Throws<SpoObjectStateException>(() => country.OwnId = null!);

            Assert.Equal(SpoObjectStateException.IdEmpty, empty.Code);
            Assert.Equal("SPO1078", none.Code);
            Assert.Equal("HR", country.Id);
            Assert.Same(country, space.GetObjectByKey<KrCountry>("HR"));
            space.Delete(country); // still tracked under its key, so the delete works
            space.CommitChanges();
        }

        Assert.Equal(0L, Count("KrCountry"));
    }

    [ConformanceFact]
    public void AnEmptyGuidIdOnATrackedNewObjectIsSpo1078AndLinkingKeepsOneKey()
    {
        var model = Model();
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            var badge = space.CreateObject<KrBadge>();
            badge.Label = "b";
            id = badge.Id;

            var ex = Assert.Throws<SpoObjectStateException>(() => badge.OwnId = Guid.Empty);

            Assert.Equal("SPO1078", ex.Code);
            Assert.Equal(id, badge.Id);
            Assert.Same(badge, space.GetObjectByKey<KrBadge>(id));
            var stamp = space.CreateObject<KrStamp>();
            stamp.Badge = badge;
            Assert.Equal(id, stamp.BadgeId);
            Assert.Equal(id, badge.Id);
            Assert.Same(badge, space.GetObjectByKey<KrBadge>(id));
            space.CommitChanges();
        }

        Assert.Equal(1L, Count("KrBadge"));
        Assert.Equal(1L, Count("KrStamp"));
    }

    [ConformanceFact]
    public void AnEmptyIdOnAnObjectMadeWithNewIsAllowedAndCreateObjectKeepsItsRules()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        var country = new KrCountry { OwnId = "HR", Name = "Croatia" };
#pragma warning restore SPO0047
        country.OwnId = "";
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        var plain = new KrBadge { Label = "b" };
#pragma warning restore SPO0047
        plain.OwnId = Guid.Empty;
        var badge = space.CreateObject<KrBadge>(plain.Id);

        // An object made with new is never tracked, so its empty Id breaks no rule; a new tracked object still needs a key.
        var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject<KrCountry>(country.Id));

        Assert.Equal("SPO1065", ex.Code);
        Assert.NotEqual(Guid.Empty, badge.Id);
    }

    [ConformanceFact]
    public void AnEmptyIdOnALoadedObjectStaysSpo1072()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia");

        using var space = model.OpenObjectSpace(Db);
        var country = space.GetObjectByKey<KrCountry>("HR")!;

        Assert.Equal("SPO1072", Assert.Throws<SpoObjectStateException>(() => country.OwnId = "").Code);
        Assert.Equal("HR", country.Id);
    }

    // ---- New objects: re-key at commit, the duplicate check, SPO1070 ----

    [ConformanceFact]
    public void ANewStringKeyedObjectWhoseIdIsSetAfterAddSavesUnderTheNewId()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var country = space.CreateObject<KrCountry>("draft");
            country.Name = "Croatia";
            country.OwnId = "HR";
            space.CommitChanges();

            Assert.Same(country, space.GetObjectByKey<KrCountry>("HR"));
            Assert.Null(space.GetObjectByKey<KrCountry>("draft")); // the old key is no longer tracked, and no row has it
            country.Name = "Hrvatska"; // later saves address the new key
            space.CommitChanges();
        }

        Assert.Equal(1L, Count("KrCountry"));
        Assert.Equal("Hrvatska", Read(model, Db, "HR")!.Name);
        Assert.Null(Read(model, Db, "draft"));
    }

    [ConformanceFact]
    public void ANewIntKeyedObjectAddedWithZeroCanTakeItsIdBeforeTheCommit()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var rank = space.CreateObject<KrRank>();
            rank.Label = "seven"; // 0 is a valid key and is never filled
            rank.OwnId = 7;
            space.CommitChanges();
        }

        using var check = model.OpenObjectSpace(Db);
        Assert.Equal("seven", check.GetObjectByKey<KrRank>(7)!.Label);
        Assert.Null(check.GetObjectByKey<KrRank>(0));
    }

    [ConformanceFact]
    public void TwoNewObjectsMaySwapTheirIdsBeforeTheCommitThroughAFreeKey()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var first = space.CreateObject<KrCountry>("A");
            first.Name = "first";
            var second = space.CreateObject<KrCountry>("B");
            second.Name = "second";
            // Each set re-keys at once, so a direct swap would land on a key the other still holds; a free key in between works.
            Assert.Throws<ArgumentException>(() => first.OwnId = "B");
            (first.OwnId, second.OwnId, first.OwnId) = ("swap", "A", "B");
            space.CommitChanges();
            Assert.Same(first, space.GetObjectByKey<KrCountry>("B"));
            Assert.Same(second, space.GetObjectByKey<KrCountry>("A"));
        }

        Assert.Equal("first", Read(model, Db, "B")!.Name);
        Assert.Equal("second", Read(model, Db, "A")!.Name);
    }

    [ConformanceFact]
    public void ReKeyingOntoTheIdOfAnotherNewObjectIsTheDuplicateErrorAtTheSetter()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var first = space.CreateObject<KrCountry>("HR");
        first.Name = "first";
        var second = space.CreateObject<KrCountry>("draft");
        second.Name = "second";

        var ex = Assert.Throws<ArgumentException>(() => second.OwnId = "HR"); // at the setter, before the value is stored

        // The same exception type as Add (an ArgumentException), naming the setter's value.
        Assert.StartsWith(CoreMessages.ObjectSpaceKeyAlreadyTracked(KrCountry.SpoMetadata.ClrName), ex.Message, StringComparison.Ordinal);
        Assert.Equal("value", ex.ParamName);
        Assert.Equal("draft", second.Id);
        Assert.Equal(0L, Count("KrCountry"));
        Assert.Same(first, space.GetObjectByKey<KrCountry>("HR")); // the map is unchanged: each object keeps its old key
        Assert.Same(second, space.GetObjectByKey<KrCountry>("draft"));

        second.OwnId = "DE";
        space.CommitChanges();
        Assert.Equal(2L, Count("KrCountry"));
        Assert.Equal("second", Read(model, Db, "DE")!.Name);
    }

    [ConformanceFact]
    public void ReKeyingOntoTheIdOfALoadedObjectIsTheDuplicateErrorAtTheSetter()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia");

        using var space = model.OpenObjectSpace(Db);
        var loaded = space.GetObjectByKey<KrCountry>("HR")!;
        var added = space.CreateObject<KrCountry>("draft");
        added.Name = "copy";

        Assert.Throws<ArgumentException>(() => added.OwnId = "HR");
        Assert.Equal("draft", added.Id);
        Assert.Equal(1L, Count("KrCountry"));
        Assert.Same(loaded, space.GetObjectByKey<KrCountry>("HR"));

        added.OwnId = "SI";
        space.CommitChanges();
        Assert.Equal("copy", Read(model, Db, "SI")!.Name);
    }

    [ConformanceFact]
    public void ReKeyingToANullOrEmptyIdIsRefusedAtTheSetterWithSpo1078AndSavesUnderTheOldKey()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var country = space.CreateObject<KrCountry>("draft");
        country.Name = "Croatia";

        foreach (var bad in new string?[] { null, "" })
        {
            Assert.Equal("SPO1078", Assert.Throws<SpoObjectStateException>(() => country.OwnId = bad!).Code);
            Assert.Equal("draft", country.Id);
        }
        Assert.Equal(0L, Count("KrCountry"));

        country.OwnId = "HR";
        space.CommitChanges();
        Assert.Equal(1L, Count("KrCountry"));
    }

    [ConformanceFact]
    public void SettingTheIdAfterAReferenceLinkIsSpo1073AtTheSetterAndStoresNothing()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var country = space.CreateObject<KrCountry>("draft");
        country.Name = "Croatia";
        var city = space.CreateObject<KrCity>();
        city.Name = "Zagreb";
        city.Country = country; // the reference setter links the country (D-110)

        var ex = Assert.Throws<SpoObjectStateException>(() => country.OwnId = "HR");

        Assert.Equal(SpoObjectStateException.IdLinked, ex.Code);
        Assert.Equal("SPO1073", ex.Code);
        Assert.Equal("draft", country.Id);
        space.CommitChanges();
        using var check = model.OpenObjectSpace(Db);
        Assert.Equal("draft", check.GetObjectByKey<KrCity>(city.Id)!.CountryId);
        Assert.NotNull(check.GetObjectByKey<KrCountry>("draft"));
    }

    [ConformanceFact]
    public void ChangingTheIdOfANewObjectUnderACopiedForeignKeyIsSpo1070AndWritesNothing()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var country = space.CreateObject<KrCountry>("draft");
        country.Name = "Croatia";
        var city = space.CreateObject<KrCity>();
        city.Name = "Zagreb";
        ReferenceKey.Set(city, "Country", "draft"); // the key is copied without the reference setter, so nothing is linked
        country.OwnId = "HR";

        var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal(SpoObjectSpaceException.IdLinked, ex.Code);
        Assert.Equal("SPO1070", ex.Code);
        Assert.Equal(new SpoKeyValue("draft"), ex.Key);
        Assert.Equal(0L, Count("KrCountry"));
        Assert.Equal(0L, Count("KrCity"));
        Assert.Same(country, space.GetObjectByKey<KrCountry>("HR")); // the setter re-keyed it at once; the failed commit changes nothing

        ReferenceKey.Set(city, "Country", "HR");
        space.CommitChanges();
        using var check = model.OpenObjectSpace(Db);
        Assert.Equal("HR", check.GetObjectByKey<KrCity>(city.Id)!.CountryId);
    }

    [ConformanceFact]
    public void AForeignKeyOfALoadedObjectThatHoldsTheOldIdIsSpo1070()
    {
        var model = Model();
        var cityId = Guid.CreateVersion7();
        Seed(model, Db, s => s.CreateObject<KrCity>(cityId).Name = "Zagreb");

        using var space = model.OpenObjectSpace(Db);
        var country = space.CreateObject<KrCountry>("draft");
        country.Name = "Croatia";
        var city = space.GetObjectByKey<KrCity>(cityId)!;
        ReferenceKey.Set(city, "Country", "draft"); // linked by the foreign key property, not the navigation
        country.OwnId = "HR";

        Assert.Equal("SPO1070", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
        Assert.Equal(0L, Count("KrCountry"));

        country.OwnId = "draft"; // or put the Id back
        space.CommitChanges();
        using var check = model.OpenObjectSpace(Db);
        Assert.Equal("draft", check.GetObjectByKey<KrCity>(cityId)!.CountryId);
    }

    [ConformanceFact]
    public void SettingTheIdBeforeLinkingSaves()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var country = space.CreateObject<KrCountry>("draft");
            country.Name = "Croatia";
            country.OwnId = "HR";
            var krCity = space.CreateObject<KrCity>();
            krCity.Name = "Zagreb";
            krCity.Country = country;
            space.CommitChanges();
        }

        Assert.Equal(1L, Count("KrCity"));
        using var check = model.OpenObjectSpace(Db);
        Assert.Equal("HR", Assert.Single(check.Query<KrCity>().ToList()).CountryId);
    }

    // ---- Insert over a soft-deleted key (SPO1071) ----

    [ConformanceFact]
    public void AddingAnObjectWithTheIdOfASoftDeletedRowFailsWithSpo1071NamingTheRow()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia");
        SoftDelete<KrCountry>(model, Db, "HR");

        using var space = model.OpenObjectSpace(Db);
        var other = space.CreateObject<KrCountry>("DE");
        other.Name = "Germany"; // inserted first, then rolled back
        var again = space.CreateObject<KrCountry>("HR");
        again.Name = "Croatia again";

        var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal(SpoObjectSpaceException.IdHeldByDeletedRow, ex.Code);
        Assert.Equal("SPO1071", ex.Code);
        Assert.Equal(new SpoKeyValue("HR"), ex.Key);
        Assert.Contains(nameof(KrCountry), ex.Message, StringComparison.Ordinal);
        Assert.IsType<SpoUniqueViolationException>(ex.InnerException);
        // Rolled back: the deleted row is untouched and the other insert is gone.
        Assert.Equal(1L, Count("KrCountry"));
        var deleted = Read(model, Db, "HR")!;
        Assert.True(deleted.IsDeleted);
        Assert.Equal("Croatia", deleted.Name);
        // Tracking as after any failed save: both objects are still new, with the times the save stamped put back.
        Assert.Same(again, space.GetObjectByKey<KrCountry>("HR"));
        Assert.Same(other, space.GetObjectByKey<KrCountry>("DE"));
        Assert.Equal(default, again.CreatedAt);
        Assert.Equal(default, other.CreatedAt);

        again.OwnId = "HR2";
        space.CommitChanges();
        Assert.Equal(3L, Count("KrCountry"));
        Assert.False(Read(model, Db, "HR2")!.IsDeleted);
        Assert.NotNull(Read(model, Db, "DE"));
    }

    [ConformanceFact]
    public async Task AddingAnObjectWithTheIdOfASoftDeletedRowFailsWithSpo1071WhenSavingAsync()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrRank>(5).Label = "five");
        SoftDelete<KrRank>(model, Db, 5);

        await using var space = model.OpenObjectSpace(Db);
        var again = space.CreateObject<KrRank>(5);
        again.Label = "again";

        var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync(CancellationToken.None));

        Assert.Equal("SPO1071", ex.Code);
        Assert.Equal(new SpoKeyValue(5), ex.Key);
        Assert.Equal(1L, Count("KrRank"));
        again.OwnId = 6;
        await space.CommitChangesAsync(CancellationToken.None);
        Assert.Equal(2L, Count("KrRank"));
    }

    [ConformanceFact]
    public void AGuidIdOfASoftDeletedRowIsSpo1071()
    {
        var model = Model();
        var id = Guid.CreateVersion7();
        Seed(model, Db, s => s.CreateObject<KrBadge>(id).Label = "gold");
        SoftDelete<KrBadge>(model, Db, id);

        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<KrBadge>(id).Label = "again";

        var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());
        Assert.Equal("SPO1071", ex.Code);
        Assert.Equal(new SpoKeyValue(id), ex.Key);
    }

    [ConformanceFact]
    public void AReKeyedObjectThatLandsOnASoftDeletedRowIsSpo1071AndKeepsItsNewKey()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia");
        SoftDelete<KrCountry>(model, Db, "HR");

        using var space = model.OpenObjectSpace(Db);
        var country = space.CreateObject<KrCountry>("draft");
        country.Name = "again";
        country.OwnId = "HR";

        var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal("SPO1071", ex.Code);
        Assert.Equal(new SpoKeyValue("HR"), ex.Key);
        Assert.Same(country, space.GetObjectByKey<KrCountry>("HR")); // tracked under the Id it has, which is the user's value (D-30)
        country.OwnId = "SI";
        space.CommitChanges();
        Assert.Equal("again", Read(model, Db, "SI")!.Name);
    }

    [ConformanceFact]
    public void AddingAnObjectWithTheIdOfALiveRowIsStillTheUniqueViolation()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia");

        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<KrCountry>("HR").Name = "copy";

        var ex = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
        Assert.Equal("SPO1028", ex.Code);
        Assert.Equal(["Id"], ex.Columns); // the provider names the key column, so the violation is known to be on Id
        Assert.Equal("Croatia", Read(model, Db, "HR")!.Name);
    }

    [ConformanceFact]
    public void OnATableWithTheLongestNameTheKeyViolationIsStillKnownAndADeletedKeyIsSpo1071()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrLongName>("live"), s => s.CreateObject<KrLongName>("gone"));
        SoftDelete<KrLongName>(model, Db, "gone");

        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<KrLongName>("live");
            Assert.Equal(["Id"], Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges()).Columns);
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<KrLongName>("gone");
            Assert.Equal("SPO1071", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
        }
    }

    [ConformanceFact]
    public void TwoObjectSpacesAddingTheSameNewIdGiveTheSecondTheUniqueViolation()
    {
        var model = Model();
        using var first = model.OpenObjectSpace(Db);
        using var second = model.OpenObjectSpace(Db);
        first.CreateObject<KrCountry>("HR").Name = "first";
        second.CreateObject<KrCountry>("HR").Name = "second";
        first.CommitChanges();

        Assert.Equal("SPO1028", Assert.Throws<SpoUniqueViolationException>(() => second.CommitChanges()).Code);
        Assert.Equal("first", Read(model, Db, "HR")!.Name);
    }

    [ConformanceFact]
    public void WithoutSoftDeleteADuplicateIdIsTheUniqueViolationAndNothingIsProbed()
    {
        var counter = new Counter();
        var model = CountingModel(counter);
        Seed(model, Db, s => s.CreateObject<KrCode>("x").Label = "code", s => s.CreateObject<KrTag>("x").Label = "tag");

        foreach (var create in new Action<ISpoObjectSpace>[] { s => s.CreateObject<KrCode>("x"), s => s.CreateObject<KrTag>("x") })
        {
            using var space = model.OpenObjectSpace(Db);
            create(space);
            counter.Reset();
            Assert.Equal("SPO1028", Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges()).Code);
            Assert.Equal((1, 0), (counter.Inserts, counter.Reads));
        }
    }

    [ConformanceFact]
    public void ANormalInsertRunsNoProbe()
    {
        var counter = new Counter();
        var model = CountingModel(counter);
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<KrCountry>("HR").Name = "Croatia";
        space.CreateObject<KrRank>(1).Label = "one";
        counter.Reset();

        space.CommitChanges();

        Assert.Equal(2, counter.Inserts);
        Assert.Equal(0, counter.Reads);
        Assert.Equal(2, counter.Statements);
    }

    [ConformanceFact]
    public void TheProbeRunsOnceAfterTheUniqueViolationOnly()
    {
        var counter = new Counter();
        var model = CountingModel(counter);
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia", s => s.CreateObject<KrCountry>("SI").Name = "Slovenia");
        SoftDelete<KrCountry>(model, Db, "HR");

        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<KrCountry>("HR").Name = "again";
            counter.Reset();
            Assert.Equal("SPO1071", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
            Assert.Equal((1, 1, 2), (counter.Inserts, counter.Reads, counter.Statements));
            Assert.Equal(1, counter.ReadsOutsideTransaction); // after the rollback, never inside the failed transaction
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<KrCountry>("SI").Name = "again";
            counter.Reset();
            Assert.Equal("SPO1028", Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges()).Code);
            Assert.Equal((1, 1), (counter.Inserts, counter.Reads)); // a live row: probed once, the original error stays
        }
    }

    [ConformanceFact]
    public void AProbeThatFailsKeepsTheUniqueViolation()
    {
        var counter = new Counter();
        var model = CountingModel(counter);
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia");
        SoftDelete<KrCountry>(model, Db, "HR");

        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<KrCountry>("HR").Name = "again";
        counter.Reset();
        counter.OnRead = () => throw new InvalidOperationException("the probe failed");

        Assert.Equal("SPO1028", Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges()).Code);
        Assert.Equal(1, counter.Reads);
    }

    [ConformanceFact]
    public void ARowPurgedBeforeTheProbeLeavesTheUniqueViolationAndARetrySucceeds()
    {
        var counter = new Counter();
        var model = CountingModel(counter);
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia");
        SoftDelete<KrCountry>(model, Db, "HR");

        using var space = model.OpenObjectSpace(Db);
        var again = space.CreateObject<KrCountry>("HR");
        again.Name = "again";
        // Between the rollback and the probe another session removes the deleted row: the probe reads what is there then.
        counter.OnRead = () => Db.Execute("DELETE FROM \"KrCountry\"");

        Assert.Equal("SPO1028", Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges()).Code);

        counter.OnRead = null;
        space.CommitChanges();
        Assert.Equal("again", Read(model, Db, "HR")!.Name);
        Assert.Same(again, space.GetObjectByKey<KrCountry>("HR"));
    }

    [ConformanceTheory]
    [InlineData("O'Brien")]
    [InlineData("x'; DROP TABLE \"KrCountry\"; --")]
    [InlineData("a/* comment */b")]
    [InlineData("-- line comment")]
    [InlineData("x' OR '1'='1")]
    [InlineData("1; DELETE FROM \"KrCountry\"")]
    public void AProbeKeyStaysData(string key)
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrCountry>(key).Name = "deleted", s => s.CreateObject<KrCountry>("keep").Name = "live");
        SoftDelete<KrCountry>(model, Db, key);

        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<KrCountry>(key).Name = "again";

        var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal("SPO1071", ex.Code);
        Assert.Equal(new SpoKeyValue(key), ex.Key);
        Assert.Equal(2L, Count("KrCountry"));
        Assert.False(Read(model, Db, "keep")!.IsDeleted);
        Assert.DoesNotContain(key, ex.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ATautologyKeyOfALiveRowIsNotMistakenForAnotherDeletedRow()
    {
        // If the probe key were SQL text, "x' OR '1'='1" would match the deleted row "A" and report SPO1071.
        const string tautology = "x' OR '1'='1";
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrCountry>("A").Name = "deleted", s => s.CreateObject<KrCountry>(tautology).Name = "live");
        SoftDelete<KrCountry>(model, Db, "A");

        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<KrCountry>(tautology).Name = "again";

        Assert.Equal("SPO1028", Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges()).Code);
        Assert.Equal(2L, Count("KrCountry"));
    }

    [ConformanceFact]
    public void OnTheApplicationsTransactionTheProbeRunsAfterTheRollbackAndTheTransactionStaysUsable()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrCountry>("HR").Name = "Croatia");
        SoftDelete<KrCountry>(model, Db, "HR");
        CheckSchemaOnApplicationConnection(model);

        using var app = Db.OpenApplicationConnection();
        app.Begin();
        app.Execute("UPDATE \"KrCountry\" SET \"Name\" = 'changed by the application' WHERE \"Id\" = 'HR'");
        using (var space = app.OpenObjectSpace(model, inTransaction: true))
        {
            var again = space.CreateObject<KrCountry>("HR");
            again.Name = "again";
            Assert.Equal("SPO1071", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);

            again.OwnId = "SI";
            space.CommitChanges();
        }

        // The application's own work before the failed save survives, and its transaction still commits.
        Assert.Equal("changed by the application", app.Scalar("SELECT \"Name\" FROM \"KrCountry\" WHERE \"Id\" = 'HR'"));
        app.Commit();
        Assert.Equal(2L, Count("KrCountry"));
        Assert.Equal("again", Read(model, Db, "SI")!.Name);
    }

    // ---- Row missing (SPO1021) ----

    [ConformanceFact]
    public void AHardDeleteThatFindsNoRowIsSpo1021AndTheObjectStaysTracked()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrTag>("t").Label = "tag", s => s.CreateObject<KrCode>("c").Label = "code");

        using var space = model.OpenObjectSpace(Db);
        var tag = space.GetObjectByKey<KrTag>("t")!;
        var code = space.GetObjectByKey<KrCode>("c")!;
        space.Delete(tag);
        space.Delete(code);
        space.CreateObject<KrCountry>("HR").Name = "Croatia"; // in the same save: not written
        Db.Execute("DELETE FROM \"KrTag\"");
        Db.Execute("DELETE FROM \"KrCode\"");

        var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal(SpoObjectSpaceException.RowMissing, ex.Code);
        Assert.Equal("SPO1021", ex.Code);
        Assert.Contains(ex.Key, new[] { new SpoKeyValue("t"), new SpoKeyValue("c") });
        Assert.Equal(0L, Count("KrCountry"));

        // The cause is fixed when the rows exist again; the pending deletes are still tracked, so the retry deletes them.
        Seed(model, Db, s => s.CreateObject<KrTag>("t").Label = "back", s => s.CreateObject<KrCode>("c").Label = "back");
        space.CommitChanges();
        Assert.Equal(0L, Count("KrTag"));
        Assert.Equal(0L, Count("KrCode"));
        Assert.Equal(1L, Count("KrCountry"));
    }

    [ConformanceFact]
    public void AnUpdateWithoutAVersionThatFindsNoRowIsSpo1021()
    {
        var model = Model();
        Seed(model, Db, s => s.CreateObject<KrTag>("t").Label = "tag");

        using var space = model.OpenObjectSpace(Db);
        var tag = space.GetObjectByKey<KrTag>("t")!;
        tag.Label = "changed";
        Db.Execute("DELETE FROM \"KrTag\"");

        var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());
        Assert.Equal("SPO1021", ex.Code);
        Assert.Equal(new SpoKeyValue("t"), ex.Key);
        Assert.Equal(0L, Count("KrTag"));
    }

    /// <summary>What the counting provider saw.</summary>
    private sealed class Counter
    {
        public int Inserts { get; private set; }
        public int Updates { get; private set; }
        public int Deletes { get; private set; }
        public int Reads { get; private set; }
        public int ReadsOutsideTransaction { get; private set; }
        public int Statements => Inserts + Updates + Deletes + Reads;
        public bool InTransaction { get; set; }
        public Action? OnRead { get; set; }

        public void Reset() => (Inserts, Updates, Deletes, Reads, ReadsOutsideTransaction) = (0, 0, 0, 0, 0);

        public void Insert() => Inserts++;
        public void Update() => Updates++;
        public void Delete() => Deletes++;

        public void Read(SchemaTable table)
        {
            // The request log of a middle-tier server (spo_requests) is the served model's own table, read before a commit is applied; the suite
            // counts and fails the reads of its own model only, so a remote run sees the same probe (card P1.F26.24).
            if (table.Name.EndsWith(Frelis.SPO.Core.Schema.RequestTable.Name, StringComparison.Ordinal))
                return;
            Reads++;
            if (!InTransaction)
                ReadsOutsideTransaction++;
            OnRead?.Invoke();
        }
    }

    /// <summary>Counts the row statements a provider runs; keeps the dialect, so constraint violations are still mapped.</summary>
    private sealed class CountingProvider(ISpoProvider inner, Counter counter) : ISpoProvider, IMicrosecondTimestamps
    {
        public string Name => inner.Name;
        public IReadOnlySet<SpoCapability> Capabilities => inner.Capabilities;
        public int MaxIdentifierLength => inner.MaxIdentifierLength;
        public int MaxParameters => inner.MaxParameters;
        public bool HasConnectionSource => inner.HasConnectionSource;
        public ISpoConnection Open() => new Connection(inner.Open(), counter);
        public ISpoConnection Open(string connectionString) => new Connection(inner.Open(connectionString), counter);

        private sealed class Connection(ISpoConnection inner, Counter counter) : ISpoConnection, ISqlDialectProvider
        {
            public ISqlDialect Dialect => ((ISqlDialectProvider)inner).Dialect;

            public void EnsureSchema(SchemaModel model, SpoSchemaMode mode) => inner.EnsureSchema(model, mode);

            public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken) =>
                inner.EnsureSchemaAsync(model, mode, cancellationToken);

            public ISpoTransaction BeginTransaction()
            {
                counter.InTransaction = true;
                return new Transaction(inner.BeginTransaction(), counter);
            }

            public async Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
            {
                counter.InTransaction = true;
                return new Transaction(await inner.BeginTransactionAsync(cancellationToken), counter);
            }

            public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key)
            {
                counter.Read(table);
                return inner.ReadRow(table, key);
            }

            public Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken cancellationToken)
            {
                counter.Read(table);
                return inner.ReadRowAsync(table, key, cancellationToken);
            }

            public IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values)
            {
                counter.Insert();
                return inner.Insert(Transaction.Unwrap(transaction), table, values);
            }

            public Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, CancellationToken cancellationToken)
            {
                counter.Insert();
                return inner.InsertAsync(Transaction.Unwrap(transaction), table, values, cancellationToken);
            }

            public int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion)
            {
                counter.Update();
                return inner.Update(Transaction.Unwrap(transaction), table, key, changes, versionColumn, expectedVersion);
            }

            public Task<int> UpdateAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken)
            {
                counter.Update();
                return inner.UpdateAsync(Transaction.Unwrap(transaction), table, key, changes, versionColumn, expectedVersion, cancellationToken);
            }

            public int Delete(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null, long? expectedVersion = null)
            {
                counter.Delete();
                return inner.Delete(Transaction.Unwrap(transaction), table, key, versionColumn, expectedVersion);
            }

            public Task<int> DeleteAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken)
            {
                counter.Delete();
                return inner.DeleteAsync(Transaction.Unwrap(transaction), table, key, versionColumn, expectedVersion, cancellationToken);
            }

            public IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query) => inner.Query(query);

            public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken) => inner.QueryAsync(query, cancellationToken);

            public long Count(SpoQuery query) => inner.Count(query);

            public Task<long> CountAsync(SpoQuery query, CancellationToken cancellationToken) => inner.CountAsync(query, cancellationToken);

            public object? Aggregate(SpoQuery query, SpoAggregate aggregate, string column) => inner.Aggregate(query, aggregate, column);

            public Task<object?> AggregateAsync(SpoQuery query, SpoAggregate aggregate, string column, CancellationToken cancellationToken) =>
                inner.AggregateAsync(query, aggregate, column, cancellationToken);

            public bool Any(SpoQuery query) => inner.Any(query);

            public Task<bool> AnyAsync(SpoQuery query, CancellationToken cancellationToken) => inner.AnyAsync(query, cancellationToken);

            public void Dispose() => inner.Dispose();

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }

        private sealed class Transaction(ISpoTransaction inner, Counter counter) : ISpoTransaction
        {
            private ISpoTransaction Inner => inner;

            public static ISpoTransaction Unwrap(ISpoTransaction transaction) => ((Transaction)transaction).Inner;

            public void Commit() => inner.Commit();

            public Task CommitAsync(CancellationToken cancellationToken) => inner.CommitAsync(cancellationToken);

            public void Rollback() => inner.Rollback();

            public Task RollbackAsync(CancellationToken cancellationToken) => inner.RollbackAsync(cancellationToken);

            public void Dispose()
            {
                inner.Dispose();
                counter.InTransaction = false;
            }

            public async ValueTask DisposeAsync()
            {
                await inner.DisposeAsync();
                counter.InTransaction = false;
            }
        }
    }
}
