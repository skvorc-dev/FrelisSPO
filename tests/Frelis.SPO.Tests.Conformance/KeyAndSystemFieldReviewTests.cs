using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

// The key-rule entities on the boxed row path (no generated row code), as hand-written metadata is.
public sealed class BoxedKeyRuleModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new KeyRuleModule().Entities.Select(m =>
        new EntityMetadata(m.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix) { Associations = m.Associations });
}

/// <summary>
/// The fixes of the step-end review of the entity model (card P1.F3.R2): system fields only a save sets, keys a new object left,
/// rows with an empty text key, and the errors of objects that are not tracked.
/// </summary>
public abstract class KeyAndSystemFieldReviewTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model(bool boxed = false, bool keepSupplied = false)
    {
        var builder = new SpoModelBuilder();
        builder = boxed ? builder.AddModule<BoxedKeyRuleModule>() : builder.AddModule<KeyRuleModule>();
        if (keepSupplied)
            builder = builder.UseBaseObject(o => o.KeepSuppliedAuditTimes());
        return builder.Build(NewProvider());
    }

    private long Number(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private void SeedCountry(SpoModel model, string id = "A", string name = "real")
    {
        using var seed = model.OpenObjectSpace(Db);
        seed.CreateObject<KrCountry>(id).Name = name;
        seed.CommitChanges();
    }

    // ---- 1. System fields only a save sets ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void SoftDeleteThroughTheSetterIsRefusedAtCommitAndNothingIsWritten(bool boxed)
    {
        var model = Model(boxed);
        SeedCountry(model);
        using var space = model.OpenObjectSpace(Db);
        var country = space.GetObjectByKey<KrCountry>("A")!;
        country.Name = "renamed";
        country.OwnIsDeleted = true;

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal(SpoObjectSpaceException.SystemFieldChanged, error.Code);
        Assert.Equal("SPO1083", error.Code);
        Assert.Equal((SpoKeyValue)"A", error.Key);
        Assert.Contains("IsDeleted", error.Message, StringComparison.Ordinal);
        Assert.Equal("real", Db.Scalar("SELECT \"Name\" FROM \"KrCountry\""));
        Assert.Equal(0L, Number("SELECT count(*) FROM \"KrCountry\" WHERE \"IsDeleted\""));
        Assert.Equal(1L, country.Version);

        // Set back, the object saves again: the other change was kept.
        country.OwnIsDeleted = false;
        space.CommitChanges();
        Assert.Equal("renamed", Db.Scalar("SELECT \"Name\" FROM \"KrCountry\""));
        Assert.Equal(0L, Number("SELECT count(*) FROM \"KrCountry\" WHERE \"IsDeleted\""));
    }

    [ConformanceFact]
    public void UndeleteThroughTheSetterIsRefused()
    {
        var model = Model();
        SeedCountry(model);
        using (var delete = model.OpenObjectSpace(Db))
        {
            delete.Delete(delete.GetObjectByKey<KrCountry>("A")!);
            delete.CommitChanges();
        }

        using var space = model.OpenObjectSpace(Db);
        var gone = space.Query<KrCountry>().IncludeDeleted().Single();
        Assert.True(gone.IsDeleted);
        gone.OwnIsDeleted = false;

        Assert.Equal("SPO1083", Assert.Throws<SpoObjectSpaceException>(space.CommitChanges).Code);
        Assert.Equal(1L, Number("SELECT count(*) FROM \"KrCountry\" WHERE \"IsDeleted\""));
    }

    [ConformanceTheory]
    [InlineData("DeletedAt")]
    [InlineData("DeletedBy")]
    [InlineData("CreatedAt")]
    [InlineData("CreatedBy")]
    public void AChangedDeleteStampOrCreatedValueOnASavedObjectIsRefused(string property)
    {
        // With the option that keeps supplied audit values: it applies at the insert only.
        var model = Model(keepSupplied: true);
        SeedCountry(model);
        var before = Db.Rows("SELECT \"CreatedAt\", \"CreatedBy\", \"DeletedAt\", \"DeletedBy\", \"Version\" FROM \"KrCountry\"")[0];
        using var space = model.OpenObjectSpace(Db);
        var country = space.GetObjectByKey<KrCountry>("A")!;
        switch (property)
        {
            case "DeletedAt": country.OwnDeletedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc); break;
            case "DeletedBy": country.OwnDeletedBy = "someone"; break;
            case "CreatedAt": country.OwnCreatedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc); break;
            default: country.OwnCreatedBy = "someone"; break;
        }

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1083", error.Code);
        Assert.Contains(property, error.Message, StringComparison.Ordinal);
        Assert.Equal(before, Db.Rows("SELECT \"CreatedAt\", \"CreatedBy\", \"DeletedAt\", \"DeletedBy\", \"Version\" FROM \"KrCountry\"")[0]);
    }

    [ConformanceFact]
    public void ANewObjectMarkedDeletedIsRefusedAndDeleteStillStampsTheFlags()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var born = space.CreateObject<KrCountry>("B");
            born.Name = "born deleted";
            born.OwnIsDeleted = true;

            Assert.Equal("SPO1083", Assert.Throws<SpoObjectSpaceException>(space.CommitChanges).Code);
            Assert.Equal(0L, Number("SELECT count(*) FROM \"KrCountry\""));

            born.OwnIsDeleted = false;
            space.CommitChanges();
            // Delete is the way: the save stamps the three fields itself, also when a setter touched them before.
            born.OwnDeletedBy = "typed by hand";
            space.Delete(born);
            space.CommitChanges();
        }

        Assert.Equal(1L, Number("SELECT count(*) FROM \"KrCountry\" WHERE \"IsDeleted\" AND \"DeletedAt\" IS NOT NULL AND \"DeletedBy\" IS NULL"));
    }

    [ConformanceFact]
    public void WithoutSoftDeleteTheFlagIsNotStoredAndRefusesNothing()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            // No SPO1079 at Add and no SPO1083 at the commit: the class has no soft delete, so the flag is not a column.
            var code = space.CreateObject<KrCode>("c");
            code.Label = "l";
            code.OwnIsDeleted = true;
            space.CommitChanges();
            code.Label = "changed";
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        var loaded = read.GetObjectByKey<KrCode>("c")!;
        Assert.Equal("changed", loaded.Label);
        Assert.False(loaded.IsDeleted);
    }

    // ---- 2. A key a new object left ----

    [ConformanceFact]
    public void AKeyANewObjectLeftBelongsToTheObjectAddedWithItAfterwards()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var moved = space.CreateObject<KrCountry>("A");
            moved.Name = "wrong code";
            moved.OwnId = "B";
            var holder = space.CreateObject<KrCountry>("A");
            holder.Name = "real A";
            var city = space.CreateObject<KrCity>();
            city.Name = "c";
            city.Country = holder;

            space.CommitChanges(); // no SPO1070: the link is to the new holder of "A"
        }

        Assert.Equal("A", Db.Scalar("SELECT \"Country\" FROM \"KrCity\""));
        Assert.Equal("real A", Db.Scalar("SELECT \"Name\" FROM \"KrCountry\" WHERE \"Id\" = 'A'"));
    }

    [ConformanceFact]
    public void AKeyANewObjectLeftBelongsToTheRowLoadedWithItAfterwards()
    {
        var model = Model();
        SeedCountry(model);
        using (var space = model.OpenObjectSpace(Db))
        {
            // A new object takes the key of a row that is not loaded yet, then moves away; the row is loaded afterwards.
            var typo = space.CreateObject<KrCountry>("A");
            typo.Name = "typo";
            typo.OwnId = "B";
            var loaded = space.GetObjectByKey<KrCountry>("A")!;
            var city = space.CreateObject<KrCity>();
            city.Name = "c";
            city.Country = loaded;
            space.CommitChanges();
        }

        Assert.Equal("A", Db.Scalar("SELECT \"Country\" FROM \"KrCity\""));
        Assert.Equal(2L, Number("SELECT count(*) FROM \"KrCountry\""));
    }

    [ConformanceFact]
    public void ALinkToAKeyThatNobodyHoldsAnyMoreIsStillRefused()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var moved = space.CreateObject<KrCountry>("A");
        moved.Name = "moved";
        var city = space.CreateObject<KrCity>();
        city.Name = "c";
        ReferenceKey.Set(city, "Country", "A");
        moved.OwnId = "B";

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal(SpoObjectSpaceException.IdLinked, error.Code);
        Assert.Equal("A", city.CountryId);
    }

    // ---- 3. A loaded row with an empty text key ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARowWithAnEmptyTextKeyLoadsAndTheObjectSpaceKeepsSaving(bool boxed)
    {
        var model = Model(boxed);
        using (var seed = model.OpenObjectSpace(Db))
        {
            seed.CreateObject<KrTag>("x").Label = "x";
            seed.CommitChanges();
        }

        Db.Execute("INSERT INTO \"KrTag\" (\"Id\", \"Label\") VALUES ('', 'blank')");
        using (var space = model.OpenObjectSpace(Db))
        {
            var all = space.Query<KrTag>().ToList();
            Assert.Equal(2, all.Count);
            all.Single(t => t.Id == "x").Label = "y";
            space.CommitChanges();

            var blank = all.Single(t => t.Id.Length == 0);
            blank.Label = "still blank";
            space.CommitChanges();
            Assert.Equal("still blank", Db.Scalar("SELECT \"Label\" FROM \"KrTag\" WHERE \"Id\" = ''"));

            space.Delete(blank);
            space.CommitChanges();
        }

        Assert.Equal(1L, Number("SELECT count(*) FROM \"KrTag\""));
        Assert.Equal("y", Db.Scalar("SELECT \"Label\" FROM \"KrTag\""));
    }

    [ConformanceFact]
    public void ANewObjectStillNeedsANonEmptyTextKey()
    {
        using var space = Model().OpenObjectSpace(Db);

        Assert.Equal(SpoObjectSpaceException.KeyRequired, Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject<KrTag>("")).Code);
        Assert.Equal(SpoObjectSpaceException.KeyRequired, Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject<KrTag>()).Code);
    }

    // ---- 6. An object of a disposed ObjectSpace ----

    [ConformanceFact]
    public void TheKeyOfANeverSavedObjectOfADisposedObjectSpaceIsFreeInANewOne()
    {
        var model = Model();
        using (var first = model.OpenObjectSpace(Db))
            first.CreateObject<KrTag>("t").Label = "l";

        using (var second = model.OpenObjectSpace(Db))
        {
            second.CreateObject<KrTag>("t").Label = "l";
            second.CommitChanges();
        }

        Assert.Equal(1L, Number("SELECT count(*) FROM \"KrTag\""));
    }

    [ConformanceFact]
    public void AnObjectOfALiveObjectSpaceIsNotTrackedByAnother()
    {
        var model = Model();
        KrTag tag;
        using var first = model.OpenObjectSpace(Db);
        tag = first.CreateObject<KrTag>("t");
        tag.Label = "l";
        using var second = model.OpenObjectSpace(Db);

        Assert.Same(first, tag.SpoOwner);
        Assert.Equal(SpoObjectSpaceException.NotTracked, Assert.Throws<SpoObjectSpaceException>(() => second.Delete(tag)).Code);
    }

    // ---- 7. Not tracked, with a null text Id ----

    [ConformanceFact]
    public void AnUntrackedObjectWithANullTextIdGetsTheNotTrackedErrors()
    {
        var model = new SpoModelBuilder().AddModule<KeyTypesModule>().Build(NewProvider());
        using var space = model.OpenObjectSpace(Db);
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        var setting = new KeySetting { Value = "v" }; // Id is null
#pragma warning restore SPO0047

        Assert.Equal(SpoObjectSpaceException.NotTracked, Assert.Throws<SpoObjectSpaceException>(() => space.Delete(setting)).Code);
        Assert.Equal(SpoObjectSpaceException.LoadNotTracked, Assert.Throws<SpoObjectSpaceException>(() => space.Load(setting, s => s.Uses)).Code);
        Assert.Equal(SpoObjectSpaceException.LoadNotTracked,
            Assert.Throws<SpoObjectSpaceException>(() => space.Query(setting, s => s.Uses)).Code);
    }

    // ---- 8. An Id set while a save runs, outside every hook ----

    [ConformanceFact]
    public void AnIdSetWhileASaveRunsOutsideAHookIsRefusedAndNotStored()
    {
        KrTag? tag = null;
        Exception? caught = null;
        // The provider wrapper calls back in the middle of the commit: the place of another thread or a driver callback.
        var provider = new CommitFaultProvider(NewProvider(), beforeCommit: () =>
        {
            try
            {
                tag!.Id = "changed";
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });
        var model = new SpoModelBuilder().AddModule<KeyRuleModule>().Build(provider);
        using var space = model.OpenObjectSpace(Db);
        tag = space.CreateObject<KrTag>("kept");
        tag.Label = "l";

        space.CommitChanges();

        Assert.Equal(SpoObjectSpaceException.ConcurrentUse, Assert.IsType<SpoObjectSpaceException>(caught).Code);
        Assert.Equal("kept", tag.Id);
        Assert.Equal("kept", Db.Scalar("SELECT \"Id\" FROM \"KrTag\""));
        Assert.Same(tag, space.GetObjectByKey<KrTag>("kept"));
    }

    // ---- 5. A text key too long for the database's index ----

    [ConformanceFact]
    public void ATextKeyTooLongForTheIndexIsATypedErrorAndOtherwiseRoundTrips()
    {
        var model = Model();
        var random = new Random(7);
        var key = string.Concat(Enumerable.Range(0, 6000).Select(_ => (char)random.Next(0x21, 0x7e)));
        using var space = model.OpenObjectSpace(Db);
        var tag = space.CreateObject<KrTag>(key);
        tag.Label = "l";

        var provider = NewProvider().Name;
        if (provider is "PostgreSQL" or "SQL Server")
        {
            // PostgreSQL: a btree entry takes about 2700 bytes; the server's refusal is mapped. SQL Server: a key column holds
            // 450 characters, which the provider checks before the statement. Either way nothing is written.
            var error = Assert.Throws<SpoValueException>(space.CommitChanges);
            Assert.Equal(provider == "PostgreSQL" ? SpoValueException.KeyTooLongCode : SpoValueException.TextTooLongCode, error.Code);
            Assert.Equal(provider == "PostgreSQL" ? "SPO1084" : "SPO1077", error.Code);
            Assert.Equal(("KrTag", "Id"), (error.Table, error.Column));
            Assert.DoesNotContain(key[..20], error.Message, StringComparison.Ordinal);
            Assert.Equal(0L, Number("SELECT count(*) FROM \"KrTag\""));

            tag.Id = "short";
            space.CommitChanges();
            Assert.Equal("short", Db.Scalar("SELECT \"Id\" FROM \"KrTag\""));
        }
        else
        {
            space.CommitChanges();
            using var read = model.OpenObjectSpace(Db);
            Assert.Equal("l", read.GetObjectByKey<KrTag>(key)!.Label);
        }
    }
}
