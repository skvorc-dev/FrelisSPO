using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The root of a three-level chain: a full object (version, soft delete) with a name in the root table.</summary>
[SpoEntity("5c1d2e30-7a4b-4f68-9c0d-1e2f3a4b5c01")]
public abstract partial class HkParty : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>The middle of the chain, with its own table.</summary>
[SpoEntity("5c1d2e30-7a4b-4f68-9c0d-1e2f3a4b5c02"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class HkOrg : HkParty
{
    [SpoField(2), SpoMaxLength(40)] public string Region { get => field; set => SetPropertyValue(nameof(Region), ref field, value); } = "";
}

/// <summary>The bottom of the chain, with its own table: a keyed write of it touches three tables.</summary>
[SpoEntity("5c1d2e30-7a4b-4f68-9c0d-1e2f3a4b5c03"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class HkFirm : HkOrg
{
    [SpoField(3)] public int Rating { get => field; set => SetPropertyValue(nameof(Rating), ref field, value); }
}

/// <summary>A lite root (no version, no soft delete): its delete removes the rows at once.</summary>
[SpoEntity("5c1d2e30-7a4b-4f68-9c0d-1e2f3a4b5c04")]
public abstract partial class HkNote : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

/// <summary>An own-table class of the lite root.</summary>
[SpoEntity("5c1d2e30-7a4b-4f68-9c0d-1e2f3a4b5c05"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class HkMemo : HkNote
{
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

public sealed class HierarchyKeyedWriteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [HkParty.SpoMetadata, HkOrg.SpoMetadata, HkFirm.SpoMetadata, HkNote.SpoMetadata, HkMemo.SpoMetadata];
}

/// <summary>
/// The keyed write of an object of a hierarchy carries the filters of its class and of every class above it (card P1.F2b.13, D-88): a row they
/// hide is not found by the write. The objects are loaded before the row is hidden by SQL of the test (the version stays, so only the filter can
/// be why the write finds nothing), the way a stale object or a key from elsewhere reaches the statement; the in-memory gate sees the
/// object's own values and lets it pass.
/// </summary>
public abstract class HierarchyKeyedWriteFilterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0b1c2d3e-0000-4000-8000-00000000000a");

    /// <summary>
    /// Names starting with "X" are hidden for every party, a closed region for every organisation, ratings of 90 and more for the firms and
    /// ranks of 90 and more for the memos. With <c>mixed</c> the firm's rule also reads the root's name in an OR.
    /// </summary>
    public sealed class Rules(SpoOperation[] operations, string closed = "closed", bool mixed = false) : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            !operations.Contains(operation) ? null : type.ClrName switch
            {
                var n when n == HkParty.SpoMetadata.ClrName => SpoFilter.FromLambda<HkParty>(x => !x.Name.StartsWith("X")),
                var n when n == HkOrg.SpoMetadata.ClrName => SpoFilter.FromLambda<HkOrg>(x => x.Region != closed),
                var n when n == HkFirm.SpoMetadata.ClrName => mixed
                    ? SpoFilter.FromLambda<HkFirm>(x => x.Name == "keep" || x.Rating < 90)
                    : SpoFilter.FromLambda<HkFirm>(x => x.Rating < 90),
                var n when n == HkMemo.SpoMetadata.ClrName => SpoFilter.FromLambda<HkMemo>(x => x.Rank < 90),
                _ => null,
            };
    }

    private SpoModel Plain(bool tenants = false)
    {
        var builder = new SpoModelBuilder().AddModule<HierarchyKeyedWriteModule>();
        return (tenants ? builder.UseTenantMode() : builder).Build(NewProvider());
    }

    private SpoModel Filtered(SpoOperation operation, string closed = "closed", bool mixed = false, bool tenants = false)
    {
        var builder = new SpoModelBuilder().AddModule<HierarchyKeyedWriteModule>().UseQueryFilter(new Rules([operation], closed, mixed));
        return (tenants ? builder.UseTenantMode() : builder).Build(NewProvider());
    }

    private ISpoObjectSpace OpenAs(SpoModel model, bool tenants) =>
        tenants ? Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = TenantA)) : Open(model);

    private sealed record Seed(Guid Firm, Guid Org, Guid Memo);

    private Seed Write(bool tenants = false)
    {
        using var space = OpenAs(Plain(tenants), tenants);
        var firm = space.CreateObject<HkFirm>();
        (firm.Name, firm.Region, firm.Rating) = ("f1", "open", 10);
        var org = space.CreateObject<HkOrg>();
        (org.Name, org.Region) = ("o1", "open");
        var memo = space.CreateObject<HkMemo>();
        (memo.Title, memo.Rank) = ("m1", 5);
        space.CommitChanges();
        return new(firm.Id, org.Id, memo.Id);
    }

    private string Row(Guid id) => $"\"Id\" = {Db.GuidLiteral(id)}";

    private object? Value(string table, string column, Guid id) => Db.Scalar($"SELECT \"{column}\" FROM \"{table}\" WHERE {Row(id)}");

    private long Count(string table, Guid id) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\" WHERE {Row(id)}"), CultureInfo.InvariantCulture);

    private bool IsDeleted(Guid id) => Convert.ToInt64(Value("HkParty", "IsDeleted", id), CultureInfo.InvariantCulture) != 0;

    // The write found no row: a versioned class reports a concurrency conflict, the others "row missing" (the same as for a row that is gone).
    private static void AssertNoRow(Action write)
    {
        var failure = Assert.ThrowsAny<Exception>(write);
        Assert.True(failure is SpoConcurrencyException || failure is SpoObjectSpaceException { Code: SpoObjectSpaceException.RowMissing }, failure.ToString());
    }

    [ConformanceFact]
    public void AnUpdateOfARowTheFilterOfTheClassHidesFindsNoRow()
    {
        var seed = Write();
        using var space = Open(Filtered(SpoOperation.Update));
        var firm = space.GetObjectByKey<HkFirm>(seed.Firm)!;
        Db.Execute($"UPDATE \"HkFirm\" SET \"Rating\" = 99 WHERE {Row(seed.Firm)}"); // hidden for the firms' rule, the version unchanged

        firm.Name = "renamed"; // the root row is written first, the filter reads the firm's own table
        AssertNoRow(() => space.CommitChanges());
        space.Rollback();
        firm.Rating = 5;
        AssertNoRow(() => space.CommitChanges());

        Assert.Equal(("f1", 99), (Value("HkParty", "Name", seed.Firm), Convert.ToInt32(Value("HkFirm", "Rating", seed.Firm), CultureInfo.InvariantCulture)));
    }

    [ConformanceFact]
    public void AnUpdateOfARowTheFilterOfAClassAboveHidesFindsNoRowWhateverTableItReads()
    {
        var seed = Write();
        using var space = Open(Filtered(SpoOperation.Update));
        var firm = space.GetObjectByKey<HkFirm>(seed.Firm)!;
        Db.Execute($"UPDATE \"HkOrg\" SET \"Region\" = 'closed' WHERE {Row(seed.Firm)}"); // the middle class's own table
        firm.Rating = 20;
        AssertNoRow(() => space.CommitChanges());
        space.Rollback();

        Db.Execute($"UPDATE \"HkOrg\" SET \"Region\" = 'open' WHERE {Row(seed.Firm)}");
        Db.Execute($"UPDATE \"HkParty\" SET \"Name\" = 'X-hidden' WHERE {Row(seed.Firm)}"); // the root's table
        firm.Rating = 20;
        AssertNoRow(() => space.CommitChanges());

        Assert.Equal(10, Convert.ToInt32(Value("HkFirm", "Rating", seed.Firm), CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void AFilterOfOneOperationDoesNotHideTheOthers()
    {
        var seed = Write();
        using var space = Open(Filtered(SpoOperation.Delete)); // an update is not restricted by a delete filter
        var firm = space.GetObjectByKey<HkFirm>(seed.Firm)!;
        Db.Execute($"UPDATE \"HkFirm\" SET \"Rating\" = 99 WHERE {Row(seed.Firm)}");
        firm.Name = "renamed";
        space.CommitChanges();
        Assert.Equal("renamed", Value("HkParty", "Name", seed.Firm));
    }

    [ConformanceFact]
    public void ARowTheFiltersLetThroughIsWrittenInEveryTable()
    {
        var seed = Write();
        using var space = Open(Filtered(SpoOperation.Update));
        var firm = space.GetObjectByKey<HkFirm>(seed.Firm)!;
        (firm.Name, firm.Region, firm.Rating) = ("renamed", "south", 20);
        space.CommitChanges();
        var org = space.GetObjectByKey<HkOrg>(seed.Org)!;
        org.Region = "west";
        space.CommitChanges();

        Assert.Equal(("renamed", "south", 20), (Value("HkParty", "Name", seed.Firm), Value("HkOrg", "Region", seed.Firm),
            Convert.ToInt32(Value("HkFirm", "Rating", seed.Firm), CultureInfo.InvariantCulture)));
        Assert.Equal("west", Value("HkOrg", "Region", seed.Org));
    }

    [ConformanceFact]
    public void AFilterThatReadsTheRootAndAnOwnColumnInOneOrIsChecked()
    {
        var seed = Write();
        using var space = Open(Filtered(SpoOperation.Update, mixed: true));
        var firm = space.GetObjectByKey<HkFirm>(seed.Firm)!;
        Db.Execute($"UPDATE \"HkFirm\" SET \"Rating\" = 99 WHERE {Row(seed.Firm)}");
        firm.Region = "south";
        AssertNoRow(() => space.CommitChanges());
        space.Rollback();

        Db.Execute($"UPDATE \"HkParty\" SET \"Name\" = 'keep' WHERE {Row(seed.Firm)}"); // the first part of the OR holds now
        space.Rollback();
        firm.Region = "south";
        space.CommitChanges();
        Assert.Equal("south", Value("HkOrg", "Region", seed.Firm));
    }

    [ConformanceFact]
    public void AnUpdateThatChangesWhatTheFilterReadsIsCheckedAgainstTheRowAsItWas()
    {
        var seed = Write();
        using var space = Open(Filtered(SpoOperation.Update));
        var firm = space.GetObjectByKey<HkFirm>(seed.Firm)!;
        // The firm's rating and the root's name change together; the write gate checks the new values, the statements the row as it is.
        (firm.Name, firm.Rating) = ("renamed", 50);
        space.CommitChanges();
        Assert.Equal(("renamed", 50), (Value("HkParty", "Name", seed.Firm), Convert.ToInt32(Value("HkFirm", "Rating", seed.Firm), CultureInfo.InvariantCulture)));
    }

    [ConformanceFact]
    public void ASoftDeleteOfAHiddenRowFindsNoRowAndARestoreAndAPurgeToo()
    {
        var seed = Write();
        using (var space = Open(Filtered(SpoOperation.Delete)))
        {
            var firm = space.GetObjectByKey<HkFirm>(seed.Firm)!;
            Db.Execute($"UPDATE \"HkFirm\" SET \"Rating\" = 99 WHERE {Row(seed.Firm)}");
            space.Delete(firm);
            AssertNoRow(() => space.CommitChanges());
            Assert.False(IsDeleted(seed.Firm));
        }
        Db.Execute($"UPDATE \"HkFirm\" SET \"Rating\" = 10 WHERE {Row(seed.Firm)}");
        using (var plain = Open(Plain()))
        {
            plain.Delete(plain.GetObjectByKey<HkFirm>(seed.Firm)!);
            plain.CommitChanges();
        }
        Assert.True(IsDeleted(seed.Firm));

        using (var space = Open(Filtered(SpoOperation.Update)))
        {
            var firm = space.Query<HkFirm>().IncludeDeleted().Single(x => x.Id == seed.Firm);
            Db.Execute($"UPDATE \"HkFirm\" SET \"Rating\" = 99 WHERE {Row(seed.Firm)}");
            space.Restore(firm);
            AssertNoRow(() => space.CommitChanges());
            Assert.True(IsDeleted(seed.Firm));
        }
        using (var space = Open(Filtered(SpoOperation.Delete)))
        {
            Db.Execute($"UPDATE \"HkFirm\" SET \"Rating\" = 10 WHERE {Row(seed.Firm)}");
            var firm = space.Query<HkFirm>().IncludeDeleted().Single(x => x.Id == seed.Firm);
            Db.Execute($"UPDATE \"HkFirm\" SET \"Rating\" = 99 WHERE {Row(seed.Firm)}");
            space.Purge(firm);
            AssertNoRow(() => space.CommitChanges());
        }
        // Nothing was removed: every table of the object still has its row.
        Assert.Equal((1L, 1L, 1L), (Count("HkParty", seed.Firm), Count("HkOrg", seed.Firm), Count("HkFirm", seed.Firm)));
    }

    [ConformanceFact]
    public void AHardDeleteOfAHiddenRowRemovesNoTableAndAVisibleOneRemovesAll()
    {
        var seed = Write();
        using (var space = Open(Filtered(SpoOperation.Delete)))
        {
            var memo = space.GetObjectByKey<HkMemo>(seed.Memo)!;
            Db.Execute($"UPDATE \"HkMemo\" SET \"Rank\" = 99 WHERE {Row(seed.Memo)}");
            space.Delete(memo);
            AssertNoRow(() => space.CommitChanges());
            Assert.Equal((1L, 1L), (Count("HkNote", seed.Memo), Count("HkMemo", seed.Memo)));
        }
        Db.Execute($"UPDATE \"HkMemo\" SET \"Rank\" = 5 WHERE {Row(seed.Memo)}");
        using (var space = Open(Filtered(SpoOperation.Delete)))
        {
            space.Delete(space.GetObjectByKey<HkMemo>(seed.Memo)!);
            space.CommitChanges();
        }
        Assert.Equal((0L, 0L), (Count("HkNote", seed.Memo), Count("HkMemo", seed.Memo)));
    }

    [ConformanceFact]
    public void AnOwnColumnOnlyUpdateOfALiteObjectIsChecked()
    {
        var seed = Write();
        using var space = Open(Filtered(SpoOperation.Update));
        var memo = space.GetObjectByKey<HkMemo>(seed.Memo)!;
        Db.Execute($"UPDATE \"HkMemo\" SET \"Rank\" = 99 WHERE {Row(seed.Memo)}");
        memo.Rank = 6; // no version, no stamp: the own table's statement is the first
        AssertNoRow(() => space.CommitChanges());
        Assert.Equal(99, Convert.ToInt32(Value("HkMemo", "Rank", seed.Memo), CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void ARowLockOfAHiddenRowFindsNoRowAndOneOfAVisibleRowLocks()
    {
        var seed = Write();
        using var space = Open(Filtered(SpoOperation.Read));
        Db.Execute($"UPDATE \"HkFirm\" SET \"Rating\" = 99 WHERE {Row(seed.Firm)}");
        space.ExecuteInTransaction(_ =>
        {
            Assert.Null(space.GetForUpdate<HkFirm>(seed.Firm, SpoLockMode.Exclusive, SpoLockWait.NoWait));
            Assert.Null(space.GetForUpdate<HkFirm>(seed.Firm, SpoLockMode.Shared, SpoLockWait.NoWait));
            Assert.Null(space.GetForUpdate<HkOrg>(seed.Firm, SpoLockMode.Exclusive, SpoLockWait.NoWait)); // asked as a class above
            Assert.NotNull(space.GetForUpdate<HkOrg>(seed.Org, SpoLockMode.Exclusive, SpoLockWait.NoWait));
        });
    }

    [ConformanceFact]
    public void TheFiltersApplyInTenantMode()
    {
        var seed = Write(tenants: true);
        using var space = OpenAs(Filtered(SpoOperation.Update, tenants: true), tenants: true);
        var firm = space.GetObjectByKey<HkFirm>(seed.Firm)!;
        firm.Rating = 20;
        space.CommitChanges();
        Db.Execute($"UPDATE \"HkFirm\" SET \"Rating\" = 99 WHERE {Row(seed.Firm)}");
        firm.Name = "renamed";
        AssertNoRow(() => space.CommitChanges());
        Assert.Equal("f1", Value("HkParty", "Name", seed.Firm));
    }

    [ConformanceFact]
    public void FilterValuesAreParametersWhateverTheyHold()
    {
        foreach (var hostile in new[] { "closed' OR '1'='1", "closed'; DROP TABLE \"HkOrg\"; --", "closed/*", "100%_[x]\\", "x' OR 1=1 --" })
        {
            var seed = Write();
            using var space = Open(Filtered(SpoOperation.Update, closed: hostile));
            var firm = space.GetObjectByKey<HkFirm>(seed.Firm)!;
            firm.Rating = 30;
            space.CommitChanges(); // the row holds "open", not the hostile text: it passes, and the table is still there
            Assert.Equal(1L, Count("HkOrg", seed.Firm));
        }
    }

    [ConformanceFact]
    public void ARowWhoseRegionEqualsTheHostileFilterValueIsHidden()
    {
        var hostile = "x' OR 1=1 --";
        var seed = Write();
        using var space = Open(Filtered(SpoOperation.Update, closed: hostile));
        var firm = space.GetObjectByKey<HkFirm>(seed.Firm)!;
        Db.Execute($"UPDATE \"HkOrg\" SET \"Region\" = '{hostile.Replace("'", "''")}' WHERE {Row(seed.Firm)}");
        firm.Rating = 30;
        AssertNoRow(() => space.CommitChanges());
    }

    [ConformanceFact]
    public void ANullCharacterInAFilterValueIsRefusedBeforeAnyStatementWhereTheProviderCannotStoreIt()
    {
        var seed = Write();
        using var space = Open(Filtered(SpoOperation.Update, closed: "ann\0"));
        var firm = space.GetObjectByKey<HkFirm>(seed.Firm)!;
        firm.Rating = 30;
        // PostgreSQL text cannot hold the null character and the SQL Server provider refuses it by design; the others compare it as data.
        if (NewProvider().Name is "PostgreSQL" or "SQL Server")
        {
            Assert.ThrowsAny<Exception>(() => space.CommitChanges()); // the value is refused while the statement is built
            Assert.Equal(10, Convert.ToInt32(Value("HkFirm", "Rating", seed.Firm), CultureInfo.InvariantCulture));
        }
        else
            space.CommitChanges();
    }

    [ConformanceFact]
    public async Task TheAsyncWriteCarriesTheFiltersToo()
    {
        var seed = Write();
        await using var space = Open(Filtered(SpoOperation.Update));
        var firm = (await space.GetObjectByKeyAsync<HkFirm>(seed.Firm))!;
        Db.Execute($"UPDATE \"HkFirm\" SET \"Rating\" = 99 WHERE {Row(seed.Firm)}");
        firm.Name = "renamed";
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => space.CommitChangesAsync());
        Assert.IsType<SpoConcurrencyException>(failure);
    }
}
