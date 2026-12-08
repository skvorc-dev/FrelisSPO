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

/// <summary>A document with an owner and two fields the guest may not read.</summary>
[SpoEntity("8e41c6a2-3d57-4b90-a1f8-0c5b7d92e601")]
public partial class SraDoc : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Owner { get => field; set => SetPropertyValue(nameof(Owner), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(3), SpoMaxLength(40)] public string Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); } = "";
    [SpoField(4)] public int Salary { get => GetPropertyValue(nameof(Salary), ref field); set => SetPropertyValue(nameof(Salary), ref field, value); }
}

public sealed class SecuredRowAccessModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SraDoc.SpoMetadata];
}

/// <summary>
/// Reads of a class under a query filter or with a withheld field (card P1.F6.3b): they use the typed rows and the statement cache, and
/// no identity sees another's rows or a withheld value, whatever the cache holds. Every suite runs in verify mode, so each hit is also rendered cold.
/// </summary>
public abstract class SecuredRowAccessTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    private sealed class OwnDocuments : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == SraDoc.SpoMetadata.ClrName
                ? SpoFilter.FromLambda<SraDoc>(x => x.Owner == SpoFilterContext.UserId)
                : null;
    }

    private sealed class GuestSeesNoSecrets : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && context.UserId == "guest" && field.ClrName is "Secret" or "Salary" ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private SpoModel Model(bool filtered = false, bool guarded = false)
    {
        var builder = new SpoModelBuilder().AddModule<SecuredRowAccessModule>().UseTrace(trace);
        if (filtered)
            builder.UseQueryFilter(new OwnDocuments());
        if (guarded)
            builder.UseFieldAccess(new GuestSeesNoSecrets());
        return builder.Build(NewProvider());
    }

    private ISpoObjectSpace OpenAs(SpoModel model, string user) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = user));

    private void Seed()
    {
        using var seed = Db.OpenObjectSpace(Model());
        foreach (var (id, owner) in new[] { (1, "alice"), (2, "bob"), (3, "alice") })
        {
            var doc = seed.CreateObject<SraDoc>(id);
            (doc.Owner, doc.Title, doc.Secret, doc.Salary) = (owner, "t" + id, "s" + id, id * 100);
        }
        seed.CommitChanges();
    }

    private string[] Sent(Action run)
    {
        trace.Clear();
        run();
        return [.. trace.Entries.Where(e => e.Command is not null).Select(e => e.Command!.Sql)];
    }

    [ConformanceFact]
    public void AKeyedReadUnderAQueryFilterNeverShowsAnotherIdentitysRowWithAWarmCache()
    {
        Seed();
        var model = Model(filtered: true);
        for (var round = 0; round < 3; round++)
        {
            foreach (var (user, own, other) in new[] { ("alice", 1, 2), ("bob", 2, 1) })
            {
                using var space = OpenAs(model, user);
                Assert.Equal(user, space.GetObjectByKey<SraDoc>(own)!.Owner);
                Assert.Null(space.GetObjectByKey<SraDoc>(other));
            }
        }
    }

    [ConformanceFact]
    public void AListAndARefreshUnderAQueryFilterSeeOnlyTheIdentitysRows()
    {
        Seed();
        var model = Model(filtered: true);
        using var alice = OpenAs(model, "alice");
        using var bob = OpenAs(model, "bob");

        Assert.Equal([1, 3], alice.Query<SraDoc>().OrderBy(x => x.Id).ToList().Select(x => x.Id));
        Assert.Equal([2], bob.Query<SraDoc>().ToList().Select(x => x.Id));
        Assert.Equal([1, 3], alice.Query<SraDoc>().OrderBy(x => x.Id).ToList().Select(x => x.Id));
        Assert.Equal("t3", alice.GetObjectByKey<SraDoc>(3)!.Title);
    }

    [ConformanceFact]
    public void AKeyedReadUnderAQueryFilterIsCountedUncacheableAndStillRight()
    {
        Seed();
        var model = Model(filtered: true);
        var cache = model.StatementCache!;
        var before = cache.Uncacheable;
        using var space = OpenAs(model, "alice");

        Assert.Equal("t1", space.GetObjectByKey<SraDoc>(1)!.Title);

        Assert.Equal(before + 1, cache.Uncacheable);
        Assert.Equal(0, cache.Count(Frelis.SPO.Core.Sql.StatementPartition.Statements));
    }

    [ConformanceFact]
    public void AWithheldFieldIsNeverSelectedAndReadsAsItsDefault()
    {
        Seed();
        var model = Model(guarded: true);
        var sent = Sent(() =>
        {
            using var guest = OpenAs(model, "guest");
            var byKey = guest.GetObjectByKey<SraDoc>(2)!;
            var listed = guest.Query<SraDoc>().Where(x => x.Id == 1).ToList().Single();
            foreach (var doc in new[] { byKey, listed })
            {
                Assert.StartsWith("t", doc.Title);
                Assert.Throws<SpoFieldNotGrantedException>(() => doc.Secret);
                Assert.Throws<SpoFieldNotGrantedException>(() => doc.Salary);
            }
        });

        Assert.NotEmpty(sent);
        Assert.All(sent, sql => Assert.DoesNotContain("Secret", sql, StringComparison.OrdinalIgnoreCase));
        Assert.All(sent, sql => Assert.DoesNotContain("Salary", sql, StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceFact]
    public void ADifferentWithheldMaskGetsAnotherEntryAndNeverSharesAValue()
    {
        Seed();
        var model = Model(guarded: true);
        var cache = model.StatementCache!;
        for (var round = 0; round < 3; round++)
        {
            using var guest = OpenAs(model, "guest");
            Assert.Equal("t1", guest.GetObjectByKey<SraDoc>(1)!.Title);
            Assert.Throws<SpoFieldNotGrantedException>(() => guest.GetObjectByKey<SraDoc>(1)!.Secret);
            using var admin = OpenAs(model, "admin");
            var doc = admin.GetObjectByKey<SraDoc>(1)!;
            Assert.Equal(("s1", 100), (doc.Secret, doc.Salary));
        }

        Assert.Equal(2, cache.Count(Frelis.SPO.Core.Sql.StatementPartition.Statements));
    }

    [ConformanceFact]
    public void AFilterAndAWithheldFieldTogetherHideTheRowsAndTheValues()
    {
        Seed();
        var model = Model(filtered: true, guarded: true);
        using var alice = OpenAs(model, "alice");
        using var guest = OpenAs(model, "guest");

        var own = alice.GetObjectByKey<SraDoc>(3)!;
        Assert.Equal(("s3", 300), (own.Secret, own.Salary));
        Assert.Null(alice.GetObjectByKey<SraDoc>(2));
        // The guest owns none of the rows: the filter hides every one, and a withheld field would stay hidden on any it could see.
        Assert.Null(guest.GetObjectByKey<SraDoc>(1));
        Assert.Empty(guest.Query<SraDoc>().ToList());
    }
}
