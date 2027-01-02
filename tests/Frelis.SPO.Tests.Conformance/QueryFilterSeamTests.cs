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

/// <summary>A folder; notes refer to it.</summary>
[SpoEntity("5c0f7d2e-91b4-4a3e-8d6f-2b7a4c9e1f01")]
public partial class QfFolder : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("QfNote-Folder")] public partial SpoCollection<QfNote> Notes { get; }
}

/// <summary>A note with an amount, a folder and tags.</summary>
[SpoEntity("5c0f7d2e-91b4-4a3e-8d6f-2b7a4c9e1f02")]
public partial class QfNote : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3), SpoAssociation("QfNote-Folder")] public partial QfFolder? Folder { get; set; }

    [SpoAssociation("QfNote-Tags")] public partial SpoCollection<QfTag> Tags { get; }
}

/// <summary>A tag of notes (many-to-many), without the "by" columns.</summary>
[SpoEntity("5c0f7d2e-91b4-4a3e-8d6f-2b7a4c9e1f03")]
[SpoMaxLength(40)]
public partial class QfTag : SPOLiteObject<string>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("QfNote-Tags")] public partial SpoCollection<QfNote> Notes { get; }
}

/// <summary>An order with a sequential number.</summary>
[SpoEntity("5c0f7d2e-91b4-4a3e-8d6f-2b7a4c9e1f04")]
public partial class QfOrder : SPOObject<int>
{
    [SpoField(1), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

public sealed class QueryFilterSeamModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [QfFolder.SpoMetadata, QfNote.SpoMetadata, QfTag.SpoMetadata, QfOrder.SpoMetadata];
}

/// <summary>
/// The query-filter seam in every path (card P1.F10.7, D-88): a filter "created by the current user" hides the rows of other users from
/// every read, count, aggregate, load, reload, lock, update and delete of an ObjectSpace; a hidden reference target loads as null and a
/// hidden child is not in its collection. Rows are seeded through a model without filters on the same database.
/// </summary>
public abstract class QueryFilterSeamTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly bool _remote = fixture.IsRemote;
    private const string Alice = "alice";
    private const string Bob = "bob";

    private readonly RecordingTrace _trace = new();

    /// <summary>"Created by the current user" on folders, notes and orders; tags whose name starts with "hidden" are hidden. Counts what it is asked.</summary>
    private sealed class CreatedByCurrentUser(params SpoOperation[] operations) : ISpoQueryFilter
    {
        private readonly SpoOperation[] _operations = operations.Length == 0 ? [SpoOperation.Read, SpoOperation.Update, SpoOperation.Delete] : operations;

        public List<(string Type, SpoOperation Operation)> Asked { get; } = [];

        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context)
        {
            lock (Asked)
                Asked.Add((type.ClrName, operation));
            if (!_operations.Contains(operation))
                return null;
            return type.ClrName switch
            {
                var n when n == QfNote.SpoMetadata.ClrName => SpoFilter.FromLambda<QfNote>(x => x.CreatedBy == SpoFilterContext.UserId),
                var n when n == QfFolder.SpoMetadata.ClrName => SpoFilter.FromLambda<QfFolder>(x => x.CreatedBy == SpoFilterContext.UserId),
                var n when n == QfOrder.SpoMetadata.ClrName => SpoFilter.FromLambda<QfOrder>(x => x.CreatedBy == SpoFilterContext.UserId),
                var n when n == QfTag.SpoMetadata.ClrName => SpoFilter.FromLambda<QfTag>(x => !x.Name.StartsWith("hidden", StringComparison.Ordinal)),
                _ => null,
            };
        }
    }

    /// <summary>Answers with a fixed filter for one type (or for every type) and null otherwise.</summary>
    private sealed class Fixed(string? type, SpoFilter? filter) : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata metadata, SpoOperation operation, ISpoExecutionContext context) =>
            type is null || metadata.ClrName == type ? filter : null;
    }

    /// <summary>A filter that restricts no rows and grants no read of the tags at all (D-178 (1), card P1.F14.6b).</summary>
    private sealed class NoReadOfTags : ISpoSpaceQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) => null;

        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context, ISpoObjectSpace space) => null;

        public bool GrantsRead(EntityMetadata type, ISpoExecutionContext context, ISpoObjectSpace space) => type.ClrName != QfTag.SpoMetadata.ClrName;
    }

    private SpoModel Plain() => new SpoModelBuilder().AddModule<QueryFilterSeamModule>().UseTrace(_trace).Build(NewProvider());

    private SpoModel Filtered(params ISpoQueryFilter[] filters)
    {
        var builder = new SpoModelBuilder().AddModule<QueryFilterSeamModule>().UseTrace(_trace);
        foreach (var filter in filters)
            builder.UseQueryFilter(filter);
        return builder.Build(NewProvider());
    }

    private ISpoObjectSpace Open(SpoModel model, string user) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = user));

    // Alice's folder 1 holds alice's notes 1 (10) and 2 (20) and bob's note 3 (100); bob's folder 2 holds alice's note 4 (40) and bob's
    // note 5 (500). Note 1 has tags "red" and "hidden-x"; note 2 has "red".
    private void Seed()
    {
        var plain = Plain();
        using (var alice = Open(plain, Alice))
        {
            alice.CreateObject<QfFolder>(1).Name = "fa";
            alice.CommitChanges();
        }
        using (var bob = Open(plain, Bob))
        {
            bob.CreateObject<QfFolder>(2).Name = "fb";
            bob.CommitChanges();
        }
        foreach (var (user, id, amount, folder) in new[] { (Alice, 1, 10, 1), (Alice, 2, 20, 1), (Bob, 3, 100, 1), (Alice, 4, 40, 2), (Bob, 5, 500, 2) })
        {
            using var space = Open(plain, user);
            var note = space.CreateObject<QfNote>(id);
            note.Text = user[0] + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            note.Amount = amount;
            note.Folder = space.GetObjectByKey<QfFolder>(folder);
            space.CommitChanges();
        }
        using (var tags = Open(plain, Alice))
        {
            var red = tags.CreateObject<QfTag>("red");
            red.Name = "red";
            var hidden = tags.CreateObject<QfTag>("hidden-x");
            hidden.Name = "hidden-x";
            tags.GetObjectByKey<QfNote>(1)!.Tags.Add(red);
            tags.GetObjectByKey<QfNote>(1)!.Tags.Add(hidden);
            tags.GetObjectByKey<QfNote>(2)!.Tags.Add(red);
            tags.CommitChanges();
        }
    }

    private SpoModel Seeded(params ISpoQueryFilter[] filters)
    {
        Seed();
        return Filtered(filters.Length == 0 ? [new CreatedByCurrentUser()] : filters);
    }

    // Card P1.F14.22: the probe behind SPO1071 reads the row with the caller's read filter, so it is no oracle for a hidden deleted row.
    // Alice's note 7781 and bob's note 7782 are soft-deleted; alice may read only her own.
    private SpoModel SeededDeleted()
    {
        Seed();
        var plain = Plain();
        foreach (var (user, id) in new[] { (Alice, 7781), (Bob, 7782) })
        {
            using var space = Open(plain, user);
            space.CreateObject<QfNote>(id).Text = "gone";
            space.CommitChanges();
        }
        foreach (var (user, id) in new[] { (Alice, 7781), (Bob, 7782) })
        {
            using var space = Open(plain, user);
            space.Delete(space.GetObjectByKey<QfNote>(id)!);
            space.CommitChanges();
        }
        return Filtered(new CreatedByCurrentUser());
    }

    private static void AssertNothingHidden(SpoUniqueViolationException ex)
    {
        Assert.Equal("SPO1028", ex.Code);
        Assert.IsNotType<SpoObjectSpaceException>(ex);
        // SPO1028's own text and properties do not name the key. The provider's inner exception is not checked for it: some
        // databases (SQL Server) quote the duplicate value, which is the key the caller itself supplied, never the hidden row's data.
        foreach (var text in new[] { ex.Message, ex.Entity ?? "", ex.Table ?? "", ex.Constraint ?? "", string.Join(' ', ex.Columns) })
            Assert.DoesNotContain("7782", text, StringComparison.Ordinal);
        Assert.DoesNotContain("gone", ex.ToString(), StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ADeletedRowTheCallerMayReadIsNamedBySpo1071()
    {
        using var alice = Open(SeededDeleted(), Alice);
        alice.CreateObject<QfNote>(7781).Text = "again";

        var ex = Assert.Throws<SpoObjectSpaceException>(alice.CommitChanges);

        Assert.Equal("SPO1071", ex.Code);
        Assert.Equal(new SpoKeyValue(7781), ex.Key);
    }

    [ConformanceFact]
    public async Task ADeletedRowTheCallerMayReadIsNamedBySpo1071Async()
    {
        using var alice = Open(SeededDeleted(), Alice);
        alice.CreateObject<QfNote>(7781).Text = "again";

        var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => alice.CommitChangesAsync());

        Assert.Equal("SPO1071", ex.Code);
        Assert.Equal(new SpoKeyValue(7781), ex.Key);
    }

    [ConformanceFact]
    public void ADeletedRowTheCallerMayNotReadStaysAPlainUniqueViolation()
    {
        using var alice = Open(SeededDeleted(), Alice);
        alice.CreateObject<QfNote>(7782).Text = "probe";

        var ex = Assert.Throws<SpoUniqueViolationException>(alice.CommitChanges);

        AssertNothingHidden(ex);
    }

    [ConformanceFact]
    public async Task ADeletedRowTheCallerMayNotReadStaysAPlainUniqueViolationAsync()
    {
        using var alice = Open(SeededDeleted(), Alice);
        alice.CreateObject<QfNote>(7782).Text = "probe";

        var ex = await Assert.ThrowsAsync<SpoUniqueViolationException>(() => alice.CommitChangesAsync());

        AssertNothingHidden(ex);
    }

    [ConformanceFact]
    public void QueriesAndFindObjectReturnOnlyVisibleRows()
    {
        using var alice = Open(Seeded(), Alice);

        Assert.Equal([1, 2, 4], alice.Query<QfNote>().OrderBy(x => x.Id).Select(x => x.Id).ToList());
        Assert.Equal([1, 2, 4], alice.Query<QfNote>().Where(x => x.Amount > 0 || x.Text == "b3").OrderBy(x => x.Id).ToList().Select(x => x.Id));
        Assert.Null(alice.FindObject<QfNote>(x => x.Text == "b3"));
        Assert.Equal(4, alice.FindObject<QfNote>(x => x.Amount == 40)!.Id);
    }

    [ConformanceFact]
    public void GetObjectByKeyReturnsNullForAHiddenRow()
    {
        using var alice = Open(Seeded(), Alice);

        Assert.Equal("a1", alice.GetObjectByKey<QfNote>(1)!.Text);
        Assert.Null(alice.GetObjectByKey<QfNote>(3));
        Assert.Null(alice.GetObjectByKey<QfFolder>(2));
    }

    [ConformanceFact]
    public void CountAndAnyCountOnlyVisibleRows()
    {
        using var alice = Open(Seeded(), Alice);

        Assert.Equal(3, alice.Query<QfNote>().Count());
        Assert.Equal(3L, alice.Query<QfNote>().LongCount());
        Assert.False(alice.Query<QfNote>().Any(x => x.Amount >= 100));
    }

    [ConformanceFact]
    public void SumAndOtherAggregatesSeeOnlyVisibleRows()
    {
        using var alice = Open(Seeded(), Alice);

        Assert.Equal(70, alice.Query<QfNote>().Sum(x => x.Amount));
        Assert.Equal(40, alice.Query<QfNote>().Max(x => x.Amount));
        Assert.Equal(10, alice.Query<QfNote>().Min(x => x.Amount));
    }

    [ConformanceFact]
    public void GroupByGroupsOnlyVisibleRows()
    {
        using var alice = Open(Seeded(), Alice);

        var groups = alice.Query<QfNote>().GroupBy(x => x.CreatedBy).Select(g => new { g.Key, Count = g.Count(), Sum = g.Sum(x => x.Amount) })
            .ToList().Select(g => (g.Key, g.Count, g.Sum)).ToList();
        Assert.Equal([(Alice, 3, 70)], groups);
    }

    [ConformanceFact]
    public void PagingPagesOverVisibleRows()
    {
        using var alice = Open(Seeded(), Alice);

        Assert.Equal([2, 4], alice.Query<QfNote>().OrderBy(x => x.Id).Skip(1).Take(5).Select(x => x.Id).ToList());
    }

    [ConformanceFact]
    public void AHiddenReferenceTargetLoadsAsNullLazily()
    {
        using var alice = Open(Seeded(), Alice);

        var note = alice.GetObjectByKey<QfNote>(4)!;
        Assert.Null(note.Folder);
        Assert.Equal("fa", alice.GetObjectByKey<QfNote>(1)!.Folder!.Name);
    }

    [ConformanceFact]
    public void AHiddenReferenceTargetLoadsAsNullThroughInclude()
    {
        using var alice = Open(Seeded(), Alice);

        var notes = alice.Query<QfNote>().Include(x => x.Folder).OrderBy(x => x.Id).ToList();
        Assert.Equal(["fa", "fa", null], notes.Select(x => x.Folder?.Name));
    }

    [ConformanceFact]
    public void AHiddenReferenceTargetLoadsAsNullThroughLoad()
    {
        var model = Seeded();
        using var alice = Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = Alice), ExplicitLoading = true });

        var notes = alice.Query<QfNote>().OrderBy(x => x.Id).ToList();
        alice.Load(notes, x => x.Folder);
        Assert.Equal(["fa", "fa", null], notes.Select(x => x.Folder?.Name));
    }

    [ConformanceFact]
    public void AHiddenChildIsNotInTheCollection()
    {
        var model = Seeded();
        using (var lazy = Open(model, Alice))
            Assert.Equal([1, 2], lazy.GetObjectByKey<QfFolder>(1)!.Notes.Select(x => x.Id).Order());
        using (var included = Open(model, Alice))
            Assert.Equal([1, 2], included.Query<QfFolder>().Include(x => x.Notes).Single().Notes.Select(x => x.Id).Order());
        using (var loaded = Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = Alice), ExplicitLoading = true }))
        {
            var folder = loaded.GetObjectByKey<QfFolder>(1)!;
            loaded.Load(folder, x => x.Notes);
            Assert.Equal([1, 2], folder.Notes.Select(x => x.Id).Order());
        }
        using var queried = Open(model, Alice);
        var parent = queried.GetObjectByKey<QfFolder>(1)!;
        Assert.Equal([1, 2], queried.Query(parent, x => x.Notes).Select(x => x.Id).ToList().Order());
        Assert.Equal(2, queried.Query(parent, x => x.Notes).Count());
    }

    [ConformanceFact]
    public void ADeepIncludeKeepsRowFiltersAndReusesLoadedObjects()
    {
        // Explicit loading: a level the include skipped fails here instead of being loaded by the assertions.
        using var alice = Db.OpenObjectSpace(Seeded(), new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = Alice), ExplicitLoading = true });

        var notes = alice.Query<QfNote>().OrderBy(n => n.Id)
            .Include(n => n.Folder).ThenInclude(f => f!.Notes).ThenInclude(n => n.Tags).ToList();

        Assert.Equal([1, 2, 4], notes.Select(n => n.Id));
        var folder = Assert.IsType<QfFolder>(notes[0].Folder);
        Assert.Equal(1, folder.Id);
        Assert.Same(folder, notes[1].Folder);
        Assert.Null(notes[2].Folder);

        var children = folder.Notes.OrderBy(n => n.Id).ToList();
        Assert.Equal([1, 2], children.Select(n => n.Id));
        Assert.Same(notes[0], children[0]);
        Assert.Same(notes[1], children[1]);

        var red = Assert.Single(children[0].Tags);
        Assert.Equal("red", red.Id);
        Assert.Same(red, Assert.Single(children[1].Tags));
    }

    [ConformanceFact]
    public void BatchedLazyLoadsLeaveHiddenRowsOut()
    {
        using var alice = Open(Seeded(), Alice);

        // The three notes are one load group: the first folder read loads the folders of all of them in one statement.
        var notes = alice.Query<QfNote>().OrderBy(x => x.Id).ToList();
        Assert.Equal(["fa", "fa", null], notes.Select(x => x.Folder?.Name));
    }

    [ConformanceFact]
    public void ManyToManyCollectionsLeaveHiddenTargetsOut()
    {
        using var alice = Open(Seeded(), Alice);

        Assert.Equal(["red"], alice.GetObjectByKey<QfNote>(1)!.Tags.Select(t => t.Id));
        Assert.Equal([1, 2], alice.GetObjectByKey<QfTag>("red")!.Notes.Select(n => n.Id).Order());
        Assert.Null(alice.GetObjectByKey<QfTag>("hidden-x"));
    }

    [ConformanceFact]
    public void ReloadAndRefreshTreatARowThatBecameHiddenAsGone()
    {
        using var alice = Open(Seeded(), Alice);
        var one = alice.GetObjectByKey<QfNote>(1)!;
        var two = alice.GetObjectByKey<QfNote>(2)!;
        // Forged: both rows now belong to bob.
        Db.Execute("UPDATE \"QfNote\" SET \"CreatedBy\" = 'bob' WHERE \"Id\" IN (1, 2)");

        Assert.Equal(SpoObjectSpaceException.ReloadRowGone, Assert.Throws<SpoObjectSpaceException>(() => alice.ReloadObject(one)).Code);
        alice.Refresh();
        // The refresh found no row for note 2: it left the ObjectSpace, and reading it by key reads the (hidden) row again.
        Assert.Null(alice.GetObjectByKey<QfNote>(2));
        Assert.NotNull(two);
    }

    [ConformanceFact]
    public void GetForUpdateDoesNotReadOrLockAHiddenRow()
    {
        using var alice = Open(Seeded(), Alice);

        alice.ExecuteInTransaction(_ =>
        {
            Assert.Null(alice.GetForUpdate<QfNote>(3, SpoLockMode.Exclusive));
            Assert.Equal("a1", alice.GetForUpdate<QfNote>(1, SpoLockMode.Exclusive)!.Text);
        });
    }

    [ConformanceFact]
    public void AnUpdateOutsideTheFilterIsDeniedAndARowThatBecameHiddenIsTheConcurrencyError()
    {
        // Reads are free; updates only of the own rows.
        using var alice = Open(Seeded(new CreatedByCurrentUser(SpoOperation.Update)), Alice);
        var bobs = alice.GetObjectByKey<QfNote>(3)!;
        bobs.Text = "stolen";

        // The write gate (card P1.F10.8) judges the loaded values in memory, before any statement.
        var denied = Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoAccessDeniedException>(alice.CommitChanges);
        Assert.Equal(Frelis.SPO.Abstractions.Exceptions.SpoAccessDeniedException.RowFilter, denied.ReasonCode);
        Assert.Equal("b3", Db.Scalar("SELECT \"Text\" FROM \"QfNote\" WHERE \"Id\" = 3"));
        alice.Rollback();

        // A row that left the filter after it was loaded passes the gate on its loaded values; the filtered UPDATE changes no row.
        var mine = alice.GetObjectByKey<QfNote>(2)!;
        Db.Execute("UPDATE \"QfNote\" SET \"CreatedBy\" = 'bob' WHERE \"Id\" = 2");
        mine.Text = "late";
        Assert.Throws<SpoConcurrencyException>(alice.CommitChanges);
        Assert.Equal("a2", Db.Scalar("SELECT \"Text\" FROM \"QfNote\" WHERE \"Id\" = 2"));
        alice.Rollback();

        alice.GetObjectByKey<QfNote>(1)!.Text = "mine";
        alice.CommitChanges();
        Assert.Equal("mine", Db.Scalar("SELECT \"Text\" FROM \"QfNote\" WHERE \"Id\" = 1"));
    }

    [ConformanceFact]
    public void ASoftDeleteOrPurgeOutsideTheFilterIsDeniedAndChangesNoRow()
    {
        // Reads and updates are free; deletes only of the own rows.
        using var alice = Open(Seeded(new CreatedByCurrentUser(SpoOperation.Delete)), Alice);
        var bobs = alice.GetObjectByKey<QfNote>(5)!;

        alice.Delete(bobs);
        Assert.Equal(Frelis.SPO.Abstractions.ObjectSpace.SpoWriteOperation.Delete,
            Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoAccessDeniedException>(alice.CommitChanges).Operation);
        alice.Rollback();
        alice.Delete(bobs);
        alice.Purge(bobs);
        Assert.Equal(Frelis.SPO.Abstractions.ObjectSpace.SpoWriteOperation.Purge,
            Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoAccessDeniedException>(alice.CommitChanges).Operation);
        alice.Rollback();
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM \"QfNote\" WHERE \"Id\" = 5 AND \"IsDeleted\" = " + (NewProvider().Name == "PostgreSQL" ? "false" : "0")),
            System.Globalization.CultureInfo.InvariantCulture));

        // Bob's note 3 is still in alice's folder; her own note 4 goes.
        var own = alice.GetObjectByKey<QfNote>(4)!;
        alice.Delete(own);
        alice.Purge(own);
        alice.CommitChanges();
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM \"QfNote\" WHERE \"Id\" = 4"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void TheDeleteGuardNamesReadableReferrersAndCountsTheHiddenOnes()
    {
        Seed();
        var plain = Plain();
        using (var bob = Open(plain, Bob))
        {
            var folder = bob.GetObjectByKey<QfFolder>(1)!;
            foreach (var id in new[] { 6, 7 })
            {
                var note = bob.CreateObject<QfNote>(id);
                note.Text = "b" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                note.Folder = folder;
            }
            bob.CommitChanges();
        }
        using (var alice = Open(plain, Alice))
        {
            var two = alice.GetObjectByKey<QfNote>(2)!;
            alice.Delete(two);
            alice.Purge(two);
            alice.CommitChanges();
        }
        // Folder 1 is referred to by alice's note 1 and bob's notes 3, 6 and 7.
        using var space = Open(Filtered(new CreatedByCurrentUser()), Alice);
        var target = space.GetObjectByKey<QfFolder>(1)!;
        space.Delete(target);
        space.Purge(target);

        var error = Assert.Throws<SpoReferencedObjectException>(space.CommitChanges);
        var referrers = Assert.Single(error.Referrers);
        Assert.Equal([1], referrers.Keys.Select(k => (int)k.ValueAt(0)));
        Assert.Equal(3, referrers.HiddenCount);
        Assert.DoesNotContain("3", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void TheSeedingMaxOfANumberSeriesIsNotFiltered()
    {
        var plain = Plain();
        using (var bob = Open(plain, Bob))
        {
            for (var i = 1; i <= 3; i++)
                bob.CreateObject<QfOrder>(i);
            bob.CommitChanges();
        }
        // Forged: the counter row is gone, so the next number is seeded from the highest stored one, which is bob's.
        Db.Execute("DELETE FROM \"spo_sequence\"");
        using var alice = Open(Filtered(new CreatedByCurrentUser()), Alice);
        var order = alice.CreateObject<QfOrder>(4);
        alice.CommitChanges();

        Assert.Equal(4L, order.Number);
        Assert.Empty(alice.Query<QfOrder>().Where(x => x.Id < 4).ToList());
    }

    [ConformanceFact]
    public void TwoFiltersAreAnded()
    {
        var model = Seeded(new CreatedByCurrentUser(), new Fixed(QfNote.SpoMetadata.ClrName, SpoFilter.FromLambda<QfNote>(x => x.Amount < 30)));
        using var alice = Open(model, Alice);

        Assert.Equal([1, 2], alice.Query<QfNote>().OrderBy(x => x.Id).Select(x => x.Id).ToList());
        Assert.Null(alice.GetObjectByKey<QfNote>(4));
    }

    [ConformanceFact]
    public void ANullFilterAddsNothing()
    {
        Seed();
        string[] Run(SpoModel model)
        {
            _trace.Clear();
            using var alice = Open(model, Alice);
            _ = alice.Query<QfNote>().Where(x => x.Amount > 0).OrderBy(x => x.Id).ToList();
            _ = alice.GetObjectByKey<QfFolder>(2);
            _ = alice.Query<QfNote>().Count();
            return [.. _trace.Entries.Where(e => e.Command is not null).Select(e => e.Command!.Sql)];
        }

        var plain = Run(Plain());
        var withNull = Run(Filtered(new Fixed(null, null)));
        Assert.NotEmpty(plain);
        Assert.Equal(plain, withNull);
    }

    [ConformanceFact]
    public void AnUntranslatableFilterFailsTheQueryAndNothingIsEvaluatedInMemory()
    {
        // A rule over the "by" columns of SPOObject<int> fits the tags' entity, which has none: SPO1013 when the query is rendered.
        var model = Seeded(new Fixed(QfTag.SpoMetadata.ClrName, SpoFilter.FromLambda<SPOObject<int>>(x => x.CreatedBy == SpoFilterContext.UserId)));
        var created = new System.Runtime.CompilerServices.StrongBox<int>();
        FilterEvaluator.Watch.Value = created;
        try
        {
            using var alice = Open(model, Alice);
            Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => alice.Query<QfTag>().ToList()).Code);
            Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => alice.GetObjectByKey<QfTag>("red")).Code);
            Assert.Equal(3, alice.Query<QfNote>().Count(x => x.CreatedBy == Alice));
        }
        finally
        {
            FilterEvaluator.Watch.Value = null;
        }
        Assert.Equal(0, created.Value);
    }

    [ConformanceFact]
    public void AFilterBuiltForAnotherEntityIsRefused()
    {
        var model = Seeded(new Fixed(QfFolder.SpoMetadata.ClrName, SpoFilter.FromLambda<QfNote>(x => x.Amount > 0)));
        using var alice = Open(model, Alice);

        var error = Assert.Throws<SpoObjectSpaceException>(() => alice.Query<QfFolder>().ToList());
        Assert.Equal(SpoObjectSpaceException.QueryFilterEntityMismatch, error.Code);
        // The wire names one class: a remote message names the class queried; the filter's own class and name are server rules (D-164).
        if (!_remote)
            Assert.Contains(nameof(QfNote), error.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(QfFolder), error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void TheFilterIsAskedOncePerObjectSpaceTypeAndOperation()
    {
        var filter = new CreatedByCurrentUser();
        var model = Seeded(filter);
        using (var alice = Open(model, Alice))
        {
            for (var i = 0; i < 3; i++)
            {
                _ = alice.Query<QfNote>().ToList();
                _ = alice.GetObjectByKey<QfNote>(1)!.Folder;
                _ = alice.Query<QfNote>().Count();
            }
            var note = alice.GetObjectByKey<QfNote>(1)!;
            note.Text = "x1";
            alice.CommitChanges();
            note.Text = "x2";
            alice.CommitChanges();
        }
        Assert.Equal(filter.Asked.Count, filter.Asked.Distinct().Count());
        Assert.Contains((QfNote.SpoMetadata.ClrName, SpoOperation.Read), filter.Asked);
        Assert.Contains((QfNote.SpoMetadata.ClrName, SpoOperation.Update), filter.Asked);

        // A new ObjectSpace asks again.
        var before = filter.Asked.Count;
        using (var again = Open(model, Alice))
            _ = again.Query<QfNote>().ToList();
        Assert.True(filter.Asked.Count > before);
    }

    [ConformanceFact]
    public void ContextValuesOfAFilterStayParameters()
    {
        Seed();
        var hostile = "x' OR '1'='1' --; DROP TABLE \"QfNote\"";
        using var space = Open(Filtered(new CreatedByCurrentUser()), hostile);
        _trace.Clear();

        Assert.Empty(space.Query<QfNote>().ToList());
        Assert.Null(space.GetObjectByKey<QfNote>(1));
        Assert.Equal(0, space.Query<QfNote>().Count());
        var commands = _trace.Entries.Where(e => e.Command is not null).Select(e => e.Command!.Sql).ToList();
        Assert.NotEmpty(commands);
        Assert.DoesNotContain(commands, sql => sql.Contains("DROP", StringComparison.Ordinal) || sql.Contains("'1'", StringComparison.Ordinal));
        Assert.Equal(5L, Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM \"QfNote\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    // ---- Links (card P1.F26.25): a link or unlink is an update of both ends ----

    /// <summary>Notes are updated only by their creator; tags whose name starts with "locked" are never updated. Reads are free.</summary>
    private sealed class LinkRules : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context)
        {
            if (operation != SpoOperation.Update)
                return null;
            if (type.ClrName == QfNote.SpoMetadata.ClrName)
                return SpoFilter.FromLambda<QfNote>(x => x.CreatedBy == SpoFilterContext.UserId);
            if (type.ClrName == QfTag.SpoMetadata.ClrName)
                return SpoFilter.FromLambda<QfTag>(x => !x.Name.StartsWith("locked", StringComparison.Ordinal));
            return null;
        }
    }

    /// <summary>Denies every update of a tag; sees the links as changes of the tag and of the note.</summary>
    private sealed class NoTagUpdates : ISpoWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) =>
            change.Operation == SpoWriteOperation.Update && change.Type.ClrName == QfTag.SpoMetadata.ClrName ? SpoGateResult.Deny("tag-locked") : SpoGateResult.Allow;
    }

    // Seed plus the tag "locked-t" and "green"; note 1 (alice's) is linked to "locked-t".
    private SpoModel LinkSeeded(Action<SpoModelBuilder> configure)
    {
        Seed();
        var plain = Plain();
        using (var alice = Open(plain, Alice))
        {
            alice.CreateObject<QfTag>("locked-t").Name = "locked-t";
            alice.CreateObject<QfTag>("green").Name = "green";
            alice.CommitChanges();
            alice.GetObjectByKey<QfNote>(1)!.Tags.Add(alice.GetObjectByKey<QfTag>("locked-t")!);
            alice.CommitChanges();
        }
        var builder = new SpoModelBuilder().AddModule<QueryFilterSeamModule>().UseTrace(_trace);
        configure(builder);
        return builder.Build(NewProvider());
    }

    private object? Links(string note, string tag) =>
        Db.Scalar($"SELECT COUNT(*) FROM \"QfNoteTags\" WHERE \"QfNote\" = {note} AND \"QfTag\" = '{tag}'");

    private void Refused(ISpoObjectSpace space, string reason)
    {
        if (_remote)
            Assert.ThrowsAny<Exception>(space.CommitChanges);
        else
            Assert.Equal(reason, Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoAccessDeniedException>(space.CommitChanges).ReasonCode);
        space.Rollback();
    }

    [ConformanceFact]
    public void ALinkOrUnlinkOfAnEndTheUpdateFilterDeniesIsRefusedFromEitherSideAndWritesNothing()
    {
        var model = LinkSeeded(b => b.UseQueryFilter(new LinkRules()));
        var rowFilter = Frelis.SPO.Abstractions.Exceptions.SpoAccessDeniedException.RowFilter;
        using var alice = Open(model, Alice);
        var note1 = alice.GetObjectByKey<QfNote>(1)!;
        var locked = alice.GetObjectByKey<QfTag>("locked-t")!;
        var green = alice.GetObjectByKey<QfTag>("green")!;
        var bobs = alice.GetObjectByKey<QfNote>(3)!;

        // The tag end is locked: add from the note side, add from the tag side, remove from either side.
        note1.Tags.Add(green);
        locked.Notes.Add(alice.GetObjectByKey<QfNote>(2)!);
        Refused(alice, rowFilter);
        note1.Tags.Remove(locked);
        Refused(alice, rowFilter);
        locked.Notes.Remove(alice.GetObjectByKey<QfNote>(1)!);
        Refused(alice, rowFilter);
        // The note end is bob's: add from the tag side, add from the note side.
        green.Notes.Add(bobs);
        Refused(alice, rowFilter);
        bobs.Tags.Add(green);
        Refused(alice, rowFilter);

        Assert.Equal(1L, Convert.ToInt64(Links("1", "locked-t"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0L, Convert.ToInt64(Links("1", "green"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0L, Convert.ToInt64(Links("3", "green"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0L, Convert.ToInt64(Links("2", "locked-t"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void ALinkBetweenEndsTheUpdateFilterAllowsSavesAndWritesNoRowUpdate()
    {
        var model = LinkSeeded(b => b.UseQueryFilter(new LinkRules()));
        var before = Db.Scalar("SELECT \"ModifiedBy\" FROM \"QfNote\" WHERE \"Id\" = 2");
        using (var alice = Open(model, Alice))
        {
            alice.GetObjectByKey<QfNote>(2)!.Tags.Add(alice.GetObjectByKey<QfTag>("green")!);
            alice.CommitChanges();
            alice.GetObjectByKey<QfTag>("green")!.Notes.Add(alice.GetObjectByKey<QfNote>(1)!);
            alice.CommitChanges();
        }
        using var again = Open(model, Alice);
        Assert.Equal(1L, Convert.ToInt64(Links("2", "green"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1L, Convert.ToInt64(Links("1", "green"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(before, Db.Scalar("SELECT \"ModifiedBy\" FROM \"QfNote\" WHERE \"Id\" = 2")); // the link wrote no UPDATE of the note row
    }

    [ConformanceFact]
    public void AWriteGateThatDeniesTheUpdateRefusesALinkOrUnlinkFromEitherSide()
    {
        var model = LinkSeeded(b => b.UseWriteGate(new NoTagUpdates()));
        using var alice = Open(model, Alice);
        var note2 = alice.GetObjectByKey<QfNote>(2)!;
        var green = alice.GetObjectByKey<QfTag>("green")!;
        var locked = alice.GetObjectByKey<QfTag>("locked-t")!;

        note2.Tags.Add(green);
        Refused(alice, "tag-locked");
        green.Notes.Add(note2);
        Refused(alice, "tag-locked");
        alice.GetObjectByKey<QfNote>(1)!.Tags.Remove(locked);
        Refused(alice, "tag-locked");
        locked.Notes.Remove(alice.GetObjectByKey<QfNote>(1)!);
        Refused(alice, "tag-locked");

        Assert.Equal(0L, Convert.ToInt64(Links("2", "green"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1L, Convert.ToInt64(Links("1", "locked-t"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void AWriteGateThatAllowsTheUpdateLetsALinkSaveAndSeesBothEnds()
    {
        var seen = new List<(string, SpoWriteOperation)>();
        var model = LinkSeeded(b => b.UseWriteGate(new Recorder(seen)));
        seen.Clear();
        using (var alice = Open(model, Alice))
        {
            alice.GetObjectByKey<QfNote>(2)!.Tags.Add(alice.GetObjectByKey<QfTag>("green")!);
            alice.CommitChanges();
        }
        Assert.Equal(1L, Convert.ToInt64(Links("2", "green"), System.Globalization.CultureInfo.InvariantCulture));
        if (!_remote) // the gate runs on the server in remote mode
            Assert.Equal([(nameof(QfNote), SpoWriteOperation.Update), (nameof(QfTag), SpoWriteOperation.Update)],
                seen.Select(x => (x.Item1.Split('.')[^1], x.Item2)).Order().ToList());
    }

    private sealed class Recorder(List<(string, SpoWriteOperation)> seen) : ISpoWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context)
        {
            seen.Add((change.Type.ClrName, change.Operation));
            return SpoGateResult.Allow;
        }
    }

    [ConformanceFact]
    public void EveryDirectReadOfAClassWithoutAReadGrantIsRefusedLocallyAndRemotely()
    {
        Seed();
        using var space = Open(Filtered(new NoReadOfTags()), Alice);
        Assert.Equal(5, space.Query<QfNote>().Count()); // a class with a grant still reads

        var reads = new Dictionary<string, Action>
        {
            ["list"] = () => space.Query<QfTag>().ToList(),
            ["count"] = () => space.Query<QfTag>().Count(),
            ["any"] = () => space.Query<QfTag>().Any(),
            ["long count"] = () => space.Query<QfTag>().LongCount(),
            ["by key"] = () => space.GetObjectByKey<QfTag>("red"),
            ["find"] = () => space.FindObject<QfTag>(t => t.Name == "red"),
        };
        if (!_remote)
        {
            // Row locks stay on the server (SPO1216 remotely): the locked read of a class without a read grant is refused before its statement.
            reads["locked read"] = () => space.ExecuteInTransaction(_ => space.GetForUpdate<QfTag>("red", SpoLockMode.None));
        }
        foreach (var (name, read) in reads)
        {
            var denied = Assert.Throws<SpoAccessDeniedException>(read);
            Assert.True(SpoAccessDeniedException.TypeNotGranted == denied.ReasonCode, name);
            Assert.Equal(SpoWriteOperation.Read, denied.Operation);
        }
    }

    // ---- Card P1.F14.17: soft delete with changed fields & restore reference checks ----

    /// <summary>Allows Delete on every note, but Update only while Amount is below 100.</summary>
    private sealed class UpdateSmallNotesOnly : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Update && type.ClrName == QfNote.SpoMetadata.ClrName
                ? SpoFilter.FromLambda<QfNote>(n => n.Amount < 100)
                : null;
    }

    /// <summary>Allows Delete on notes, denies Update on notes with a fixed reason code.</summary>
    private sealed class DenyNoteUpdates : ISpoWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) =>
            change.Operation == SpoWriteOperation.Update && change.Type.ClrName == QfNote.SpoMetadata.ClrName
                ? SpoGateResult.Deny("no-note-update")
                : SpoGateResult.Allow;
    }

    [ConformanceFact]
    public void ASoftDeleteThatChangesFieldsIsCheckedAgainstTheUpdateFilterOnOldAndNewValues()
    {
        Seed();
        var model = Filtered(new UpdateSmallNotesOnly());

        // 1. New value violates Update filter (10 -> 500) during soft delete -> refused (SPO1168, RowFilter).
        using (var alice = Open(model, Alice))
        {
            var small = alice.GetObjectByKey<QfNote>(1)!;
            Assert.Equal(10, small.Amount);
            small.Amount = 500;
            alice.Delete(small);
            var denied = Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);
            Assert.Equal("SPO1168", denied.Code);
            if (!_remote)
                Assert.Equal(SpoAccessDeniedException.RowFilter, denied.ReasonCode);
        }
        Assert.Equal(10L, Convert.ToInt64(Db.Scalar("SELECT \"Amount\" FROM \"QfNote\" WHERE \"Id\" = 1"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT \"IsDeleted\" FROM \"QfNote\" WHERE \"Id\" = 1"), System.Globalization.CultureInfo.InvariantCulture));

        // 2. Old value violates Update filter (seed note 2 with Amount = 500, then soft-delete while changing Text) -> refused (SPO1168).
        Db.Execute("UPDATE \"QfNote\" SET \"Amount\" = 500 WHERE \"Id\" = 2");
        using (var alice = Open(model, Alice))
        {
            var big = alice.GetObjectByKey<QfNote>(2)!;
            big.Text = "changed-on-delete";
            alice.Delete(big);
            var denied = Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);
            Assert.Equal("SPO1168", denied.Code);
            if (!_remote)
                Assert.Equal(SpoAccessDeniedException.RowFilter, denied.ReasonCode);
        }
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT \"IsDeleted\" FROM \"QfNote\" WHERE \"Id\" = 2"), System.Globalization.CultureInfo.InvariantCulture));

        // 3. Plain soft delete without changing any field on the big note -> allowed (only Delete filter applies).
        using (var alice = Open(model, Alice))
        {
            var big = alice.GetObjectByKey<QfNote>(2)!;
            alice.Delete(big);
            alice.CommitChanges();
        }
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT \"IsDeleted\" FROM \"QfNote\" WHERE \"Id\" = 2"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void ASoftDeleteThatChangesFieldsRunsWriteGatesWithUpdate()
    {
        Seed();
        var model = new SpoModelBuilder().AddModule<QueryFilterSeamModule>().UseWriteGate(new DenyNoteUpdates()).UseTrace(_trace).Build(NewProvider());

        // Soft delete with a changed field invokes the write gate with Update -> refused (SPO1168).
        using (var alice = Open(model, Alice))
        {
            var note = alice.GetObjectByKey<QfNote>(1)!;
            note.Text = "mutated";
            alice.Delete(note);
            var denied = Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);
            Assert.Equal("SPO1168", denied.Code);
            if (!_remote)
                Assert.Equal("no-note-update", denied.ReasonCode);
        }
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT \"IsDeleted\" FROM \"QfNote\" WHERE \"Id\" = 1"), System.Globalization.CultureInfo.InvariantCulture));

        // Plain soft delete without field changes does not invoke the gate with Update -> allowed.
        using (var alice = Open(model, Alice))
        {
            var note = alice.GetObjectByKey<QfNote>(1)!;
            alice.Delete(note);
            alice.CommitChanges();
        }
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT \"IsDeleted\" FROM \"QfNote\" WHERE \"Id\" = 1"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void ASoftDeleteThatPointsAReferenceAtAHiddenRowIsRefusedWithSpo1168()
    {
        Seed();
        var model = Filtered(new CreatedByCurrentUser());

        // Alice loads her own folder 1 and her own note 4 (whose current folder is 2, not 1), then folder 1 is reassigned to Bob
        // in the database (now unreadable to Alice). Pointing note 4 at folder 1 while soft-deleting must fail with SPO1168.
        using (var alice = Open(model, Alice))
        {
            var folder1 = alice.GetObjectByKey<QfFolder>(1)!;
            var note4 = alice.GetObjectByKey<QfNote>(4)!;
            Db.Execute("UPDATE \"QfFolder\" SET \"CreatedBy\" = 'bob' WHERE \"Id\" = 1");
            note4.Folder = folder1;
            alice.Delete(note4);
            var denied = Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);
            Assert.Equal("SPO1168", denied.Code);
            if (!_remote)
                Assert.Equal(SpoAccessDeniedException.ReferenceNotReadable, denied.ReasonCode);
        }
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT \"IsDeleted\" FROM \"QfNote\" WHERE \"Id\" = 4"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void ARestoreChecksEveryNonNullReferenceAndRefusesAHiddenTargetWithSpo1168()
    {
        Seed();
        // Soft-delete Alice's note 1 (which points to folder 1), then transfer folder 1 to Bob so Alice cannot read it.
        // Restoring note 1 without changing Folder must still check Folder and refuse with SPO1168 (blocks delete-then-restore link).
        using (var plain = Open(Plain(), Alice))
        {
            var note1 = plain.GetObjectByKey<QfNote>(1)!;
            plain.Delete(note1);
            plain.CommitChanges();
        }
        Db.Execute("UPDATE \"QfFolder\" SET \"CreatedBy\" = 'bob' WHERE \"Id\" = 1");

        using (var alice = Open(Filtered(new CreatedByCurrentUser()), Alice))
        {
            var note1 = alice.Query<QfNote>().IncludeDeleted().Single(n => n.Id == 1);
            alice.Restore(note1);
            var denied = Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);
            Assert.Equal("SPO1168", denied.Code);
            if (!_remote)
                Assert.Equal(SpoAccessDeniedException.ReferenceNotReadable, denied.ReasonCode);
        }
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT \"IsDeleted\" FROM \"QfNote\" WHERE \"Id\" = 1"), System.Globalization.CultureInfo.InvariantCulture));
    }
}
